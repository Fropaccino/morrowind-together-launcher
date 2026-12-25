namespace TesVoice;

/// <summary>
/// "Install game": the player picks where the game goes, and the launcher downloads TES3MP (with our occlusion
/// culling build when that's offered), brings over the mods of the TES3MP folder used until now and sets up Morrowind.
/// </summary>
sealed class InstallGameDialog : Form
{
    readonly string? current;
    readonly TextBox targetBox = new() { Width = 470 };
    readonly TextBox morrowindBox = new() { Width = 470 };
    readonly Label targetHint = Theme.Label("", Theme.Body, Theme.Muted);
    readonly CheckBox bringMods = Check("Bring over the mods from my current TES3MP folder");
    readonly CheckBox occlusion = Check("Turn on occlusion culling (skips drawing what's hidden behind buildings and hills)");
    readonly MeterBar bar = new() { Width = 564 };
    readonly Label status = Theme.Label("", Theme.Body, Theme.Muted);
    readonly ThemedButton install = new() { Text = "Install", Primary = true, Width = 130, Height = 34, Font = Theme.BodyBold };
    readonly ThemedButton close = new() { Text = "Cancel", Width = 100, Height = 34 };
    readonly Task<(bool Known, GameInstaller.OcclusionBuild? Build)> offered = GameInstaller.OfferedBuild();
    CancellationTokenSource? running;
    bool closeWhenStopped;

    /// <summary>The folder the game was installed in, once it's done.</summary>
    public string? InstalledFolder { get; private set; }

    static CheckBox Check(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg, Checked = true };

    public InstallGameDialog(string? currentFolder, Icon? icon)
    {
        current = !string.IsNullOrWhiteSpace(currentFolder) && File.Exists(Path.Combine(currentFolder, "tes3mp.exe")) ? currentFolder : null;
        Text = "Install game";
        Icon = icon;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
        ClientSize = new Size(604, 460);

        void Add(Control c, int x, int y) { c.Location = new Point(x, y); Controls.Add(c); }
        static string Intro(string what) => $"Downloads {what} and sets it up. You need your own copy of Morrowind with Tribunal and Bloodmoon.";
        var intro = Theme.Label(Intro("TES3MP 0.8.1 from GitHub (about 62 MB)"), Theme.Body, Theme.Text);
        intro.MaximumSize = new Size(564, 0);
        Add(intro, 20, 16);

        Add(Theme.CaptionLabel("Install to"), 20, 70);
        Theme.StyleInput(targetBox); Add(targetBox, 20, 92);
        Add(Browse(targetBox, "Pick where to install the game"), 500, 91);
        targetHint.AutoSize = false; targetHint.AutoEllipsis = true; targetHint.Size = new Size(564, 22);
        Add(targetHint, 20, 122);

        Add(Theme.CaptionLabel("Your Morrowind folder"), 20, 158);
        Theme.StyleInput(morrowindBox); Add(morrowindBox, 20, 180);
        Add(Browse(morrowindBox, "Pick your Morrowind folder (the one with Morrowind.exe)"), 500, 179);

        Add(bringMods, 20, 222);
        Add(occlusion, 20, 250);
        occlusion.Visible = false;
        Add(bar, 20, 300);
        status.AutoSize = false; status.Size = new Size(564, 72);
        Add(status, 20, 324);
        Add(close, 484, 408);
        Add(install, 344, 408);

        targetBox.Text = current != null && GameInstaller.InstalledBuild(current) != null ? current : GameInstaller.DefaultTarget(current);
        targetBox.TextChanged += (_, _) => ShowTarget();
        install.Click += async (_, _) => await Run();
        close.Click += (_, _) => Close();
        FormClosing += (_, e) =>
        {
            if (running == null) return;
            e.Cancel = true;
            if (MessageBox.Show(this, "Stop installing?", "Install game", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            if (running == null) { BeginInvoke(Close); return; }
            closeWhenStopped = true;
            running.Cancel();
        };
        Shown += async (_, _) =>
        {
            ShowTarget();
            bringMods.Visible = bringMods.Checked = false;
            var found = await Task.Run(GameInstaller.FindMorrowind);
            if (morrowindBox.Text.Length == 0)
            {
                if (found != null) morrowindBox.Text = found;
                else SetStatus("Couldn't find Morrowind on this PC. Pick its folder with Browse.", Theme.Gold);
            }
            if (await Task.Run(() => GameInstaller.HasMods(current))) { hasMods = true; bringMods.Checked = true; ShowTarget(); }
            if ((await offered).Build != null && !IsDisposed)
            {
                intro.Text = Intro("TES3MP 0.8.1 with our occlusion culling build from GitHub (about 95 MB)");
                occlusion.Visible = true;
            }
        };
    }

    bool hasMods;

    ThemedButton Browse(TextBox box, string title)
    {
        var b = new ThemedButton { Text = "Browse", Width = 84, Height = 26 };
        b.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, InitialDirectory = Directory.Exists(box.Text) ? box.Text : "" };
            if (dlg.ShowDialog(this) == DialogResult.OK) box.Text = dlg.SelectedPath;
        };
        return b;
    }

    // Says where the files will really go, and turns Install into Update for a folder we installed before.
    void ShowTarget()
    {
        try
        {
            var target = GameInstaller.ResolveTarget(targetBox.Text.Trim());
            var build = GameInstaller.InstalledBuild(target);
            targetHint.Text = string.IsNullOrEmpty(build) ? $"The game goes in {target}" : $"Already installed here ({(build == GameInstaller.RegularTag ? "TES3MP " + build : build)}). Update puts the current files in.";
            targetHint.ForeColor = Theme.Muted;
            install.Text = string.IsNullOrEmpty(build) ? "Install" : "Update";
            bringMods.Visible = hasMods && !target.Equals(current?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            targetHint.Text = ex is GameInstaller.InstallException ? ex.Message : "That isn't a folder the game can go in.";
            targetHint.ForeColor = Theme.Bad;
        }
    }

    void SetBusy(bool busy)
    {
        foreach (Control c in Controls)
        {
            // Windows draws a disabled checkbox's text too dark to read here, so those are only locked.
            if (c is CheckBox box) box.AutoCheck = !busy;
            else if (c is TextBox or ThemedButton && c != close) c.Enabled = !busy;
        }
    }

    void SetStatus(string text, Color color) { status.Text = text; status.ForeColor = color; }

    async Task Run()
    {
        SetBusy(true);
        var build = (await offered).Build;
        SetBusy(false);
        if (IsDisposed) return;
        GameInstaller.Options options;
        try
        {
            var target = GameInstaller.ResolveTarget(targetBox.Text.Trim());
            var data = GameInstaller.DataFilesIn(morrowindBox.Text.Trim())
                ?? throw new GameInstaller.InstallException("Pick your Morrowind folder first (the one with Morrowind.exe in it). Morrowind.esm wasn't found there.");
            bool isCurrent = current != null && target.Equals(Path.GetFullPath(current).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            options = new(target, data, bringMods.Visible && bringMods.Checked ? current : null, build, occlusion.Checked, Reinstall: isCurrent);
        }
        catch (GameInstaller.InstallException ex) { SetStatus(ex.Message, Theme.Bad); return; }
        catch (Exception ex) { SetStatus("That folder can't be used: " + ex.Message, Theme.Bad); return; }

        SetBusy(true);
        using var cts = new CancellationTokenSource();
        running = cts;
        bool done = false;
        try
        {
            void Report(string text, int percent)
            {
                try { BeginInvoke(() => { if (running == cts) { SetStatus(text, Theme.Muted); bar.Value = percent; } }); } catch { }
            }
            await Task.Run(() => GameInstaller.Install(options, Report, cts.Token));
            done = true;
        }
        catch (OperationCanceledException) { SetStatus("Stopped.", Theme.Muted); }
        catch (GameInstaller.InstallException ex) { SetStatus(ex.Message, Theme.Bad); }
        catch (Exception ex) { SetStatus("Couldn't install the game: " + ex.Message, Theme.Bad); }
        running = null;
        if (done)
        {
            InstalledFolder = options.Target;
            DialogResult = DialogResult.OK;
            return;
        }
        if (closeWhenStopped) { Close(); return; }
        bar.Value = 0;
        SetBusy(false);
        ShowTarget();
    }
}
