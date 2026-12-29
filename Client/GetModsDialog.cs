using System.Diagnostics;

namespace TesVoice;

/// <summary>
/// "Get mods": lists the server's mods with what's installed, opens the download pages of the missing
/// ones, and watches the Downloads folder. Each archive that lands there (or is dropped on the window)
/// is recognised and unpacked into the right mods\&lt;Folder&gt; by itself.
/// </summary>
sealed class GetModsDialog : Form
{
    readonly string tes3mp;
    readonly Dictionary<string, string> crcCache;
    readonly List<ModInstaller.Mod> mods;
    readonly Dictionary<ModInstaller.Mod, (ModInstaller.State State, string Detail)> states = new();
    readonly Dictionary<ModInstaller.Mod, string> working = new();
    string? downloads;
    readonly Action<string> saveWatchFolder;
    readonly DateTime openedAt = DateTime.Now;
    readonly Dictionary<string, long> sizes = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> handled = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<(string Path, ModInstaller.Mod Mod, bool Quiet)> queue = new();
    readonly CancellationTokenSource cts = new();
    readonly System.Windows.Forms.Timer poll = new() { Interval = 1500 };
    readonly TableLayoutPanel rows = new() { ColumnCount = 3, AutoSize = true, BackColor = Theme.Panel };
    readonly Label status = Theme.Label("", Theme.Body, Theme.Muted);
    readonly ThemedButton openPages = new() { Text = "Open download pages", Primary = true, Width = 200, Height = 36 };
    bool busy;

    /// <summary>True when every mod ended up installed (so Play can go ahead).</summary>
    public bool AllInstalled => mods.All(m => states.TryGetValue(m, out var s) && s.State == ModInstaller.State.Installed);

    public GetModsDialog(string tes3mpFolder, AuthClient.ContentInfo info, Dictionary<string, string> crcCache, Icon? icon, string? watchFolder, Action<string> saveWatchFolder)
    {
        tes3mp = tes3mpFolder;
        this.crcCache = crcCache;
        mods = ModInstaller.Mods(info);
        downloads = !string.IsNullOrWhiteSpace(watchFolder) && Directory.Exists(watchFolder) ? watchFolder : ModInstaller.DownloadsFolder();
        this.saveWatchFolder = saveWatchFolder;

        Text = "Get mods";
        Icon = icon;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = true; ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
        ClientSize = new Size(720, 600);
        AllowDrop = true;

        var intro = Theme.Label(
            "1. Click Open download pages. You need a free Nexus account.\n" +
            "2. On each page, click Manual download next to the main file (then Slow download if Nexus asks).\n" +
            "3. Leave this window open. Each download is unpacked into the right mods folder by itself.",
            Theme.Body, Theme.Text);
        intro.MaximumSize = new Size(680, 0);
        intro.Location = new Point(20, 12);
        Controls.Add(intro);
        var watchLabel = Theme.Label("", Theme.Body, Theme.Gold);
        watchLabel.AutoSize = false; watchLabel.AutoEllipsis = true;
        watchLabel.Bounds = new Rectangle(20, 84, 560, 22);
        void ShowWatch() => watchLabel.Text = downloads != null ? $"Watching for downloads in {downloads}" : "No Downloads folder found: pick the folder your browser saves to.";
        ShowWatch();
        var change = new ThemedButton { Text = "Change folder", Width = 116, Height = 26, Location = new Point(584, 80) };
        change.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Pick the folder your browser saves downloads to", InitialDirectory = downloads ?? "" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            downloads = dlg.SelectedPath;
            saveWatchFolder(downloads);
            ShowWatch();
            // Files already there from the mods' pages are picked up too.
            ScanExisting();
        };
        Controls.Add(watchLabel);
        Controls.Add(change);

        var list = new Panel { Bounds = new Rectangle(20, 116, 680, 380), AutoScroll = true, BackColor = Theme.Panel };
        rows.Location = new Point(0, 0);
        rows.Padding = new Padding(12, 8, 12, 8);
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        list.Controls.Add(rows);
        Controls.Add(list);

        status.AutoSize = false; status.AutoEllipsis = true;
        status.Bounds = new Rectangle(20, 504, 680, 40);
        Controls.Add(status);

        var addFile = new ThemedButton { Text = "Add a file...", Width = 120, Height = 32 };
        var openMods = new ThemedButton { Text = "Open mods folder", Width = 150, Height = 32 };
        var close = new ThemedButton { Text = "Close", Width = 100, Height = 32, DialogResult = DialogResult.Cancel };
        openPages.Location = new Point(20, 550);
        addFile.Location = new Point(232, 552);
        openMods.Location = new Point(362, 552);
        close.Location = new Point(600, 552);
        Controls.AddRange(new Control[] { openPages, addFile, openMods, close });
        CancelButton = close;

        openPages.Click += async (_, _) => await OpenPages();
        addFile.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Pick the mod downloads", Multiselect = true,
                Filter = "Mod archives (*.7z;*.zip;*.rar)|*.7z;*.zip;*.rar|All files|*.*",
                InitialDirectory = downloads ?? "",
            };
            if (dlg.ShowDialog(this) == DialogResult.OK) foreach (var f in dlg.FileNames) AddFile(f, picked: true);
        };
        openMods.Click += (_, _) =>
        {
            var dir = Path.Combine(tes3mp, "mods");
            try { Directory.CreateDirectory(dir); Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); } catch { }
        };
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Any(ModInstaller.IsArchive)) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var f in files.Where(ModInstaller.IsArchive)) AddFile(f, picked: true);
        };
        poll.Tick += (_, _) => Poll();
        FormClosing += (_, e) =>
        {
            if (busy && e.CloseReason == CloseReason.UserClosing &&
                MessageBox.Show(this, "A mod is still being unpacked. Stop it and close?", "Get mods", MessageBoxButtons.YesNo) != DialogResult.Yes)
            { e.Cancel = true; return; }
            cts.Cancel();
            poll.Stop();
        };
        Shown += async (_, _) =>
        {
            await RefreshStates();
            ScanExisting();
            poll.Start();
            _ = Worker();
        };
    }

    async Task RefreshStates()
    {
        status.Text = "Checking which mods you have...";
        var result = await Task.Run(() => mods.ToDictionary(m => m, m => ModInstaller.Check(tes3mp, m, crcCache)));
        foreach (var (m, s) in result) states[m] = s;
        RenderRows();
        int missing = mods.Count(m => states[m].State != ModInstaller.State.Installed);
        openPages.Enabled = missing > 0;
        if (!busy) status.Text = missing == 0 ? "You have every mod the server needs. You can close this and press Play." : $"{missing} {(missing == 1 ? "mod" : "mods")} to get.";
    }

    void RenderRows()
    {
        rows.SuspendLayout();
        rows.Controls.Clear();
        rows.RowStyles.Clear();
        foreach (var m in mods)
        {
            var (state, detail) = states.TryGetValue(m, out var s) ? s : (ModInstaller.State.Missing, "...");
            var name = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.Panel, Margin = new Padding(0, 6, 8, 6) };
            name.Controls.Add(Theme.Label(m.Title, Theme.BodyBold, Theme.Text));
            if (!string.IsNullOrWhiteSpace(m.Note) && state != ModInstaller.State.Installed)
            {
                var note = Theme.Label(m.Note, Theme.Body, Theme.Muted);
                note.MaximumSize = new Size(320, 0);
                name.Controls.Add(note);
            }
            string text = working.TryGetValue(m, out var w) ? w : detail;
            var color = working.ContainsKey(m) ? Theme.Gold : state == ModInstaller.State.Installed ? Theme.Good : Theme.Bad;
            var st = Theme.Label(state == ModInstaller.State.Installed && !working.ContainsKey(m) ? "✓ " + text : text, Theme.Body, color);
            st.MaximumSize = new Size(216, 0);
            st.Margin = new Padding(0, 8, 4, 6);
            var page = new ThemedButton { Text = "Page", Width = 70, Height = 26, Margin = new Padding(0, 4, 0, 4) };
            var url = m.Url;
            page.Click += (_, _) => Open(url);
            rows.Controls.Add(name);
            rows.Controls.Add(st);
            rows.Controls.Add(page);
        }
        rows.ResumeLayout();
    }

    static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    async Task OpenPages()
    {
        var todo = mods.Where(m => states.TryGetValue(m, out var s) && s.State != ModInstaller.State.Installed)
            .Select(m => m.Url).Distinct().ToList();
        foreach (var url in todo)
        {
            Open(url);
            await Task.Delay(600);
        }
        if (!busy) status.Text = todo.Count == 1 ? "Opened its page. Click Manual download there; this window picks up the file."
            : $"Opened {todo.Count} pages. Click Manual download on each; this window picks up the files.";
    }

    // Archives already in Downloads whose name carries the Nexus number of a mod that's still missing.
    void ScanExisting()
    {
        if (downloads == null) return;
        try
        {
            var files = new DirectoryInfo(downloads).EnumerateFiles().Where(f => ModInstaller.IsArchive(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var f in files)
            {
                if (!handled.Add(f.FullName)) continue;
                var mod = ModInstaller.Identify(f.FullName, mods.Where(m => m.NexusId != null && f.Name.Contains("-" + m.NexusId + "-")).ToList());
                if (mod == null || (states.TryGetValue(mod, out var st) && st.State == ModInstaller.State.Installed)) continue;
                Enqueue(f.FullName, mod, quiet: true);
            }
        }
        catch { }
    }

    // New files in Downloads: wait until the browser has finished writing them, then queue them.
    void Poll()
    {
        if (downloads == null) return;
        try
        {
            foreach (var f in new DirectoryInfo(downloads).EnumerateFiles())
            {
                if (!ModInstaller.IsArchive(f.Name) || handled.Contains(f.FullName)) continue;
                if (f.LastWriteTime < openedAt.AddSeconds(-5) && f.CreationTime < openedAt.AddSeconds(-5)) { handled.Add(f.FullName); continue; }
                if (!sizes.TryGetValue(f.FullName, out var last) || last != f.Length) { sizes[f.FullName] = f.Length; continue; }
                try { using var _ = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read); }
                catch { continue; } // still being written
                handled.Add(f.FullName);
                AddFile(f.FullName, picked: false);
            }
        }
        catch { }
    }

    void AddFile(string path, bool picked)
    {
        handled.Add(path);
        var mod = ModInstaller.Identify(path, mods);
        if (mod == null && picked) mod = AskWhich(path);
        if (mod == null)
        {
            if (picked || !busy) status.Text = $"{Path.GetFileName(path)} isn't one of the server's mods, so it was left alone.";
            return;
        }
        Enqueue(path, mod, quiet: false);
    }

    void Enqueue(string path, ModInstaller.Mod mod, bool quiet)
    {
        queue.Enqueue((path, mod, quiet));
        working[mod] = "Waiting to unpack...";
        RenderRows();
    }

    ModInstaller.Mod? AskWhich(string path)
    {
        using var dlg = new Form
        {
            Text = "Which mod is this?", Icon = Icon, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Body,
            ClientSize = new Size(440, 150), AutoScaleDimensions = new SizeF(96f, 96f), AutoScaleMode = AutoScaleMode.Dpi,
        };
        var label = Theme.Label($"Which mod is {Path.GetFileName(path)}?", Theme.Body, Theme.Text);
        label.MaximumSize = new Size(400, 0); label.Location = new Point(18, 16);
        var combo = Theme.Combo(400); combo.Location = new Point(18, 54);
        foreach (var m in mods) combo.Items.Add(m.Title);
        combo.SelectedIndex = 0;
        var ok = new ThemedButton { Text = "Unpack", Primary = true, Width = 100, Height = 32, DialogResult = DialogResult.OK, Location = new Point(216, 102) };
        var cancel = new ThemedButton { Text = "Cancel", Width = 100, Height = 32, DialogResult = DialogResult.Cancel, Location = new Point(320, 102) };
        dlg.Controls.AddRange(new Control[] { label, combo, ok, cancel });
        dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        return dlg.ShowDialog(this) == DialogResult.OK && combo.SelectedIndex >= 0 ? mods[combo.SelectedIndex] : null;
    }

    async Task Worker()
    {
        var ct = cts.Token;
        while (!ct.IsCancellationRequested)
        {
            if (queue.Count == 0) { try { await Task.Delay(500, ct); } catch { return; } continue; }
            var (path, mod, quiet) = queue.Dequeue();
            // Older copies found in Downloads are only tried until one works (newest first).
            if (quiet && states.TryGetValue(mod, out var now) && now.State == ModInstaller.State.Installed)
            {
                if (!queue.Any(q => q.Mod == mod)) working.Remove(mod);
                continue;
            }
            busy = true;
            working[mod] = "Unpacking...";
            RenderRows();
            string message;
            bool ok = false;
            try
            {
                message = await Task.Run(() => ModInstaller.Install(path, mod, tes3mp, crcCache, s =>
                {
                    try
                    {
                        BeginInvoke(() =>
                        {
                            if (IsDisposed) return;
                            status.ForeColor = Theme.Muted;
                            status.Text = s;
                        });
                    }
                    catch { }
                }, ct), ct);
                ok = true;
            }
            catch (OperationCanceledException) { return; }
            catch (InvalidOperationException ex) { message = ex.Message; }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            { message = $"Couldn't write {mod.Title} into the mods folder: {ex.Message}"; }
            catch (Exception ex) { message = $"Couldn't unpack {Path.GetFileName(path)}: {ex.Message}"; }
            busy = queue.Count > 0;
            if (IsDisposed) return;
            if (!queue.Any(q => q.Mod == mod)) working.Remove(mod);
            await RefreshStates();
            status.ForeColor = ok ? Theme.Good : Theme.Bad;
            status.Text = message;
            if (!ok && quiet) status.Text = $"{Path.GetFileName(path)} (already in Downloads): {message}";
            if (!ok && !quiet) MessageBox.Show(this, message, mod.Title);
            else if (AllInstalled)
            {
                status.Text = message + " That's every mod. You can close this and press Play.";
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { poll.Dispose(); cts.Dispose(); }
        base.Dispose(disposing);
    }
}
