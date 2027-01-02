using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TesVoice;

public sealed class MainForm : Form
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    const int AdminMenuKey = 0x76;                 // F7: staff menu in game (the server checks the rank)
    readonly MenuKeyGuard menuKeyGuard = new();
    bool adminKeyWasDown;
    Process? gameProcess;
    string? playingCharacter;

    readonly Settings settings = Settings.Load();
    readonly AudioEngine audio = new();
    VoiceConnection? voice;
    VoiceSurroundings? surroundings;
    readonly DiscordPresence discordProfile = new();
    AuthClient.ServerConfig? serverCfg;
    volatile bool talking;
    int capturingKey;              // 0 none, 1 push-to-talk, 2 voice range, 3 player menu, 4 party ping, 5 quest menu
    bool rangeKeyWasDown;
    readonly GameKeyRow pingKey, questKey;
    DateTime nextGameKeyTry = DateTime.MinValue;

    /// <summary>A key that the game keeps itself, with its button in Settings.</summary>
    sealed class GameKeyRow
    {
        public required GameKey Key { get; init; }
        public required int Capture { get; init; }          // its number in capturingKey
        public required Func<int> Waiting { get; init; }    // picked while the game was open, or 0
        public required Action<int> SetWaiting { get; init; }
        public ThemedButton Button { get; } = new() { Width = 320 };
        public int Current = GameKey.NoKey;                 // as in the game's own file, or the one that is waiting to go in there
    }
    GameKeyRow[] GameKeys => new[] { pingKey, questKey };
    DateTime lastStatusPoll = DateTime.MinValue;
    DateTime lastAudioRetry = DateTime.UtcNow;
    bool pollingStatus;
    string launchStatus = "";
    CancellationTokenSource? typerCts;
    bool updating;
    bool updateReady;                              // the server has a newer launcher: PLAY becomes UPDATE
    DateTime lastUpdateCheck = DateTime.MinValue;
    DateTime lastGitHubCheck = DateTime.UtcNow;    // when the server can't be reached; the first look is at the start
    bool started;                                  // the first RefreshServer is done, which may update the launcher itself
    bool checkingBuild, updatingGame;
    DateTime nextBuildCheck = DateTime.MinValue;
    string? toldAboutBuild;                        // the new build the player heard about while the game was open

    // Main window
    readonly Label discordLabel = Theme.Label("", Theme.Big);
    readonly ThemedButton discordButton = new() { Width = 150 };
    readonly ComboBox characterBox = Theme.Combo(196);
    readonly ThemedButton newCharButton = new() { Text = "+ New", Width = 88, Height = 32 };
    readonly ThemedButton deleteCharButton = new() { Text = "Delete", Width = 88, Height = 32 };
    readonly Label characterInfo = Theme.Label("", Theme.Body, Theme.Muted);
    List<string> ownedCharacters = new();
    Dictionary<string, AuthClient.CharacterDetails> characterDetails = new(StringComparer.OrdinalIgnoreCase);
    readonly ThemedButton playButton = new() { Text = "PLAY", Primary = true, Width = 384, Height = 64, Font = Theme.PlayFont };
    readonly Label launchLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly Label statusLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly Label talkLabel = Theme.Label("", Theme.BodyBold);
    readonly Label pttHint = Theme.Label("", Theme.Body, Theme.Muted);
    readonly ThemedButton settingsButton = new() { Text = "Settings", Width = 96, Height = 28 };
    readonly ThemedButton graphicsButton = new() { Text = "Graphics", Width = 96, Height = 28 };
    readonly ThemedButton getModsButton = new() { Text = "Get mods", Width = 96, Height = 28 };
    readonly ThemedButton installButton = new() { Text = "Install game", Width = 106, Height = 28 };
    readonly ThemedButton reportButton = new() { Text = "Report a problem", Width = 130, Height = 28 };
    readonly Label onlineCaption = Theme.CaptionLabel("Online now");
    readonly Label pingLabel = Theme.Label("", Theme.BodyBold);
    bool pinging;
    DateTime nextPing = DateTime.MinValue;
    readonly PlayerChips onlineChips = new();
    readonly RichTextBox newsBox = new() { ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical, BorderStyle = BorderStyle.None, TabStop = false, DetectUrls = true };
    string shownNews = "";

    // Settings window
    readonly Form settingsForm = new();
    ThemedButton? settingsDone;
    readonly TextBox hostBox = new() { Width = 240 };
    readonly NumericUpDown gamePortBox = new() { Minimum = 1, Maximum = 65535, Width = 70 };
    readonly NumericUpDown voicePortBox = new() { Minimum = 1, Maximum = 65535, Width = 70 };
    readonly NumericUpDown authPortBox = new() { Minimum = 1, Maximum = 65535, Width = 70 };
    readonly TextBox passwordBox = new() { Width = 240, UseSystemPasswordChar = true };
    readonly TextBox folderBox = new() { Width = 240 };
    readonly ComboBox micBox = Theme.Combo(320);
    readonly ThemedButton pttButton = new() { Width = 320 };
    readonly ThemedButton rangeButton = new() { Width = 320 };
    readonly ThemedButton menuKeyButton = new() { Width = 320 };
    readonly TrackBar volumeBar = new() { Minimum = 0, Maximum = 200, TickFrequency = 25, Width = 320, TickStyle = TickStyle.None };
    readonly CheckBox profileBox = new() { Text = "Show that I'm playing, and where", AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg };
    readonly MeterBar micMeter = new() { Width = 320 };
    readonly System.Windows.Forms.Timer uiTimer = new() { Interval = 30 };

    public MainForm()
    {
        pingKey = new() { Key = GameKey.PartyPing, Capture = 4, Waiting = () => settings.NewPingKey, SetWaiting = vk => settings.NewPingKey = vk };
        questKey = new() { Key = GameKey.QuestMenu, Capture = 5, Waiting = () => settings.NewQuestKey, SetWaiting = vk => settings.NewQuestKey = vk };
        Text = "Morrowind Together Launcher";
        Image? emblem = null;
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"))
            if (iconStream != null)
            {
                Icon = new Icon(iconStream);
                iconStream.Position = 0;
                using var big = new Icon(iconStream, 256, 256);
                emblem = big.ToBitmap();
            }
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        ClientSize = new Size(980, 620);
        DoubleBuffered = true;

        var header = new HeaderPanel(emblem) { Bounds = new Rectangle(0, 0, 980, 140) };
        Controls.Add(header);

        void Add(Control c, int x, int y) { c.Location = new Point(x, y); Controls.Add(c); }
        Add(Theme.CaptionLabel("Discord account"), 28, 158);
        Add(discordLabel, 26, 182);
        Add(discordButton, 262, 176);
        Controls.Add(new Panel { Bounds = new Rectangle(28, 222, 384, 1), BackColor = Theme.Field });
        Add(Theme.CaptionLabel("Character"), 28, 236);
        Add(characterBox, 28, 259);
        Add(newCharButton, 230, 258);
        Add(deleteCharButton, 324, 258);
        Add(characterInfo, 28, 294);
        characterInfo.AutoSize = false; characterInfo.AutoEllipsis = true; characterInfo.Size = new Size(384, 20);
        // The open list is as wide as the row, with the details next to each name.
        characterBox.DropDownWidth = 384;
        characterBox.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || (e.State & DrawItemState.ComboBoxEdit) != 0 || characterBox.Items[e.Index] is not string n) return;
            if (!characterDetails.TryGetValue(n, out var d) || d.Level < 1) return;
            int name = TextRenderer.MeasureText(n, characterBox.Font).Width + 14;
            TextRenderer.DrawText(e.Graphics, $"Level {d.Level} {d.Race}" + (d.Played >= 60 ? $", {PlayTime(d.Played)}" : ""), Theme.Body,
                new Rectangle(e.Bounds.X + name, e.Bounds.Y, e.Bounds.Width - name - 8, e.Bounds.Height),
                (e.State & DrawItemState.Selected) != 0 ? Theme.Text : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        };
        Add(playButton, 28, 322);
        var statusFlow = new FlowLayoutPanel
        {
            Bounds = new Rectangle(28, 396, 384, 164), FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Bg
        };
        foreach (var l in new[] { launchLabel, statusLabel, talkLabel })
        {
            l.MaximumSize = new Size(384, 0);
            l.Margin = new Padding(0, 0, 0, 6);
            statusFlow.Controls.Add(l);
        }
        Controls.Add(statusFlow);
        // Right column: who's online and the server news.
        var side = new CardPanel { Bounds = new Rectangle(440, 156, 516, 404) };
        Controls.Add(side);
        onlineCaption.Location = new Point(18, 16); side.Controls.Add(onlineCaption);
        pingLabel.AutoSize = false; pingLabel.TextAlign = ContentAlignment.MiddleRight;
        pingLabel.Bounds = new Rectangle(358, 12, 140, 22); side.Controls.Add(pingLabel);
        onlineChips.Bounds = new Rectangle(18, 38, 480, 64); side.Controls.Add(onlineChips);
        onlineChips.SetEmpty("Checking...");
        side.Controls.Add(new Panel { Bounds = new Rectangle(18, 112, 480, 1), BackColor = Theme.Field });
        var newsCaption = Theme.CaptionLabel("Server news"); newsCaption.Location = new Point(18, 126); side.Controls.Add(newsCaption);
        newsBox.Bounds = new Rectangle(18, 150, 486, 240);
        newsBox.BackColor = Theme.Panel; newsBox.ForeColor = Theme.Text; newsBox.Font = Theme.Body;
        newsBox.LinkClicked += (_, e) => { try { Process.Start(new ProcessStartInfo(e.LinkText!) { UseShellExecute = true }); } catch { } };
        side.Controls.Add(newsBox);
        DarkScroll.Apply(newsBox);
        Controls.Add(new Panel { Bounds = new Rectangle(0, 574, 980, 1), BackColor = Theme.Panel });
        Add(pttHint, 26, 588);
        Add(settingsButton, 860, 583);
        Add(graphicsButton, 756, 583);
        Add(getModsButton, 652, 583);
        Add(installButton, 538, 583);
        Add(reportButton, 400, 583);
        pttHint.AutoSize = false; pttHint.AutoEllipsis = true; pttHint.Size = new Size(366, 22);
        discordLabel.AutoEllipsis = true;
        discordLabel.AutoSize = false;
        discordLabel.Size = new Size(230, 24);

        BuildSettingsForm();

        hostBox.Text = settings.ServerHost;
        gamePortBox.Value = settings.GamePort;
        voicePortBox.Value = settings.VoicePort;
        authPortBox.Value = settings.AuthPort;
        passwordBox.Text = settings.GamePassword;
        folderBox.Text = settings.Tes3mpFolder;
        var mics = AudioEngine.InputDevices();
        micBox.Items.AddRange(mics.Count > 0 ? mics.ToArray() : new object[] { "(no microphone found)" });
        micBox.SelectedIndex = Math.Clamp(settings.MicDevice, 0, micBox.Items.Count - 1);
        volumeBar.Value = Math.Clamp(settings.VolumePercent, 0, 200);
        profileBox.Checked = settings.DiscordProfile;
        SetCharacterList(new List<string>());
        ReadGameKeys();
        UpdatePttText();
        UpdateDiscordRow();

        micBox.SelectedIndexChanged += (_, _) => { SaveSettings(); audio.Start(micBox.SelectedIndex, volumeBar.Value / 100f); };
        profileBox.CheckedChanged += (_, _) => SaveSettings();
        volumeBar.ValueChanged += (_, _) => audio.Volume = volumeBar.Value / 100f;
        pttButton.Click += (_, _) => CaptureKey(1, pttButton);
        rangeButton.Click += (_, _) => CaptureKey(2, rangeButton);
        menuKeyButton.Click += (_, _) => CaptureKey(3, menuKeyButton);
        foreach (var row in GameKeys) row.Button.Click += (_, _) => CaptureKey(row.Capture, row.Button);
        discordButton.Click += async (_, _) => await DiscordButtonClicked();
        playButton.Click += async (_, _) => { if (updateReady) await UpdateLauncher(); else await Play(); };
        newCharButton.Click += (_, _) => NewCharacter();
        deleteCharButton.Click += async (_, _) => await DeleteCharacter();
        characterBox.SelectedIndexChanged += (_, _) => { SaveSettings(); UpdateCharacterHint(); };
        graphicsButton.Click += (_, _) =>
        {
            SaveSettings();
            if (string.IsNullOrWhiteSpace(settings.Tes3mpFolder) || !File.Exists(Path.Combine(settings.Tes3mpFolder, "tes3mp.exe")))
            {
                MessageBox.Show(this, "Set your TES3MP folder in Settings first.", "Morrowind Together");
                return;
            }
            GraphicsConfig.SetUpNewPlayer(settings.Tes3mpFolder);
            using var dlg = new GraphicsDialog(settings.Tes3mpFolder, Icon);
            if (dlg.ShowDialog(this) == DialogResult.OK) launchStatus = "Graphics saved. They apply the next time the game starts.";
        };
        reportButton.Click += (_, _) => SendReport();
        installButton.Click += async (_, _) => await ShowInstallGame();
        getModsButton.Click += async (_, _) => await ShowGetMods();
        settingsButton.Click += async (_, _) =>
        {
            ReadGameKeys(); // they can also be changed in the game
            UpdatePttText();
            settingsForm.ShowDialog(this);
            capturingKey = 0; UpdatePttText(); // closed while waiting for a key
            SaveSettings();
            await RefreshServer();
            lastStatusPoll = DateTime.MinValue;
        };

        audio.IsTalking = () => talking && voice != null;
        audio.FrameEncoded += opus => voice?.SendVoice(opus);
        audio.Start(micBox.SelectedIndex, volumeBar.Value / 100f);

        uiTimer.Tick += (_, _) => Tick();
        uiTimer.Start();
        Shown += async (_, _) =>
        {
            try { await RefreshServer(); }
            finally { started = true; }
        };
        FormClosing += (_, _) => { SaveSettings(); typerCts?.Cancel(); voice?.Dispose(); surroundings?.Dispose(); discordProfile.Dispose(); audio.Dispose(); };
    }

    void BuildSettingsForm()
    {
        var f = settingsForm;
        f.Text = "Settings";
        f.Icon = Icon;
        f.AutoScaleDimensions = new SizeF(96f, 96f);
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
        f.StartPosition = FormStartPosition.CenterParent;
        f.BackColor = Theme.Bg; f.ForeColor = Theme.Text; f.Font = Theme.Body;
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.Padding = new Padding(18);

        foreach (var c in new Control[] { hostBox, gamePortBox, voicePortBox, authPortBox, passwordBox, folderBox }) Theme.StyleInput(c);
        volumeBar.BackColor = Theme.Bg;

        var grid = new TableLayoutPanel { Location = new Point(f.Padding.Left, f.Padding.Top), ColumnCount = 2, AutoSize = true, BackColor = Theme.Bg };
        void Section(string title)
        {
            var l = Theme.CaptionLabel(title);
            l.Margin = new Padding(0, grid.Controls.Count == 0 ? 0 : 14, 0, 6);
            grid.Controls.Add(l); grid.SetColumnSpan(l, 2);
        }
        void Row(string label, Control c)
        {
            var l = Theme.Label(label, Theme.Body, Theme.Muted);
            l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 6, 14, 6);
            c.Margin = new Padding(0, 4, 0, 4);
            grid.Controls.Add(l); grid.Controls.Add(c);
        }
        FlowLayoutPanel Flow(params Control[] cs) { var p = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false, BackColor = Theme.Bg }; p.Controls.AddRange(cs); return p; }
        Label Small(string t) { var l = Theme.Label(t, Theme.Body, Theme.Muted); l.Margin = new Padding(6, 7, 4, 0); return l; }

        var browse = new ThemedButton { Text = "Browse", Width = 76, Height = 26, Margin = new Padding(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "Pick your TES3MP folder (the one with tes3mp.exe)" };
            if (dlg.ShowDialog(f) == DialogResult.OK) folderBox.Text = dlg.SelectedPath;
        };

        Section("Server");
        Row("Address", hostBox);
        Row("Ports", Flow(Small("game"), gamePortBox, Small("voice"), voicePortBox, Small("login"), authPortBox));
        Row("Password", Flow(passwordBox, Small("only if the server has one")));
        Section("Game");
        Row("TES3MP folder", Flow(folderBox, browse));
        var makeFolders = new ThemedButton { Text = "Make mod folders", Width = 150, Height = 26 };
        makeFolders.Click += async (_, _) =>
        {
            makeFolders.Enabled = false;
            SaveSettings();
            serverCfg ??= await Auth.GetConfig();
            var result = await PrepareFolders(fromButton: true);
            SaveSettings();
            makeFolders.Enabled = true;
            MessageBox.Show(f, result, "Mod folders");
        };
        Row("", Flow(makeFolders, Small("one folder per mod the server needs, with a download link")));
        Section("Voice");
        Row("Microphone", micBox);
        Row("Mic level", micMeter);
        Row("Push-to-talk", pttButton);
        Row("Voice range key", rangeButton);
        Row("Voice volume", volumeBar);
        var effects = new CheckBox { Text = "Echo in caves and tombs, muffled through walls and under water", Checked = settings.VoiceEffects, AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bg };
        effects.CheckedChanged += (_, _) => settings.VoiceEffects = effects.Checked;
        Row("Voice effects", effects);
        Section("In game");
        Row("Player menu key", menuKeyButton);
        Row("Party ping key", pingKey.Button);
        Row("Quest menu key", questKey.Button);
        Row("Discord profile", profileBox);

        var done = new ThemedButton { Text = "Done", Width = 110, Height = 32, Primary = true, DialogResult = DialogResult.OK, Font = Theme.BodyBold };
        var doneRow = Flow(done); doneRow.Anchor = AnchorStyles.Right; doneRow.Margin = new Padding(0, 16, 0, 0);
        grid.Controls.Add(doneRow); grid.SetColumnSpan(doneRow, 2);
        f.Controls.Add(grid);
        settingsDone = done;
        f.AcceptButton = done;
        f.CancelButton = done;
        // Taller than the screen (a small laptop, or Windows set to 150%): scroll instead of losing the Done button.
        f.Load += (_, _) =>
        {
            var room = Screen.FromControl(this).WorkingArea;
            if (f.AutoScroll || f.Height <= room.Height) return;
            var width = f.Width + SystemInformation.VerticalScrollBarWidth;
            f.AutoSize = false;
            f.AutoScroll = true;
            f.Size = new Size(width, room.Height);
            f.Top = room.Top;
        };
    }

    AuthClient? auth;
    (string Host, int Port) authServer;
    AuthClient Auth
    {
        get
        {
            var (host, port) = (settings.ServerHost, settings.AuthPort);
            if (auth == null || authServer != (host, port))
            {
                auth = new AuthClient(host, port, pin => settings.CheckPin(host, port, pin));
                authServer = (host, port);
            }
            return auth;
        }
    }

    const string WrongIdentityText = "This isn't the server the launcher knows at that address, so it didn't sign in. Ask the server's staff before you go on.";
    bool DiscordRequired => serverCfg?.Enabled == true;
    bool SignedIn => !string.IsNullOrEmpty(settings.AuthToken);

    void UpdateDiscordRow()
    {
        if (serverCfg != null && !serverCfg.Enabled)
        {
            discordLabel.Text = "Not needed on this server";
            discordLabel.ForeColor = Theme.Muted;
            discordButton.Visible = false;
            return;
        }
        discordButton.Visible = true;
        discordLabel.Text = SignedIn ? settings.DiscordName : "Not signed in";
        discordLabel.ForeColor = SignedIn ? Theme.Text : Theme.Muted;
        discordButton.Text = SignedIn ? "Sign out" : "Sign in with Discord";
    }

    async Task RefreshServer()
    {
        if (string.IsNullOrWhiteSpace(settings.ServerHost)) return;
        serverCfg = await Auth.GetConfig();
        if (serverCfg == null && Auth.WrongIdentity) launchStatus = "Can't reach the server safely. " + WrongIdentityText;
        else if (serverCfg == null) launchStatus = "Can't reach the server. Check that it's running, and the server address in Settings.";
        else if (launchStatus.StartsWith("Can't reach")) launchStatus = "";
        // On start (or when the server comes back) update straight away; later updates turn PLAY into UPDATE.
        // No server? It may have moved: a newer launcher on GitHub knows the new address.
        if (!updating && (serverCfg != null ? LauncherUpdater.NeedsUpdate(serverCfg.LauncherHash) : await LauncherUpdater.NewerOnGitHub()) && !updating)
        {
            await UpdateLauncher();
            if (updating) return;
        }
        if (serverCfg?.Enabled == true && SignedIn)
        {
            try
            {
                var me = await Auth.GetMe(settings.AuthToken);
                if (me == null) { settings.AuthToken = ""; launchStatus = "Your Discord sign-in expired. Please sign in again."; }
                else
                {
                    settings.DiscordName = me.DiscordName;
                    characterDetails = (me.Details ?? new()).GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    SetCharacterList(me.Characters);
                }
            }
            catch { }
        }
        // First run (and after the server adds a mod): make the mods\<Folder> folders with download links.
        if (serverCfg != null) await PrepareFolders();
        SaveSettings();
        UpdateDiscordRow();
    }

    // Finds the TES3MP folder if it isn't set (or is the folder above it), then makes the mods\<Folder>
    // folders and says what happened in the status line.
    async Task<string> PrepareFolders(bool fromButton = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(settings.Tes3mpFolder) || !File.Exists(Path.Combine(settings.Tes3mpFolder, "tes3mp.exe")))
            {
                var hint = settings.Tes3mpFolder;
                var found = await Task.Run(() => ContentSetup.FindTes3mp(hint));
                if (found != null) { settings.Tes3mpFolder = found; folderBox.Text = found; }
            }
            var content = await Auth.GetContent();
            if (content == null) return "Can't reach the server to get its mod list. Check the server address, and that the server is running.";
            var folder = settings.Tes3mpFolder;
            var report = await Task.Run(() => ContentSetup.PrepareModFolders(folder, content));
            if (report.Message != null && (launchStatus == "" || launchStatus.StartsWith("Made ") || launchStatus.StartsWith("Couldn't make") || launchStatus.StartsWith("Set your TES3MP")))
                launchStatus = report.Message;
            bool ok = report.Failed == 0 && File.Exists(Path.Combine(folder, "tes3mp.exe"));
            if (ok && (report.Created > 0 || fromButton))
                try { Process.Start(new ProcessStartInfo(Path.Combine(folder, "mods")) { UseShellExecute = true }); } catch { }
            return report.Message ?? $"All the mod folders are already there, in {Path.Combine(folder, "mods")}. Each one has a download link inside until you put the mod in it.";
        }
        catch (Exception ex) { return "Couldn't make the mod folders: " + ex.Message; }
    }

    // The Get mods window: opens the missing mods' pages and unpacks the downloads into mods\<Folder>.
    async Task ShowGetMods(AuthClient.ContentInfo? content = null)
    {
        SaveSettings();
        if (string.IsNullOrWhiteSpace(settings.Tes3mpFolder) || !File.Exists(Path.Combine(settings.Tes3mpFolder, "tes3mp.exe")))
        {
            var hint = settings.Tes3mpFolder;
            var found = await Task.Run(() => ContentSetup.FindTes3mp(hint));
            if (found != null) { settings.Tes3mpFolder = found; folderBox.Text = found; SaveSettings(); }
            else { await OfferInstall(); return; }
        }
        getModsButton.Enabled = false;
        try
        {
            content ??= await Auth.GetContent();
            if (content == null) { MessageBox.Show(this, "Can't reach the server to get its mod list. Check the server address in Settings, and that the server is running.", "Get mods"); return; }
            using var dlg = new GetModsDialog(settings.Tes3mpFolder, content, settings.CrcCache, Icon, settings.DownloadWatchFolder,
                dir => { settings.DownloadWatchFolder = dir; SaveSettings(); });
            dlg.ShowDialog(this);
            SaveSettings();
            if (dlg.AllInstalled) launchStatus = "All the server's mods are installed. Press Play.";
        }
        finally { getModsButton.Enabled = true; }
    }

    async Task OfferInstall()
    {
        if (MessageBox.Show(this, "The launcher doesn't know where TES3MP is on this PC.\n\nInstall the game now? If you already have it, pick No and set its folder in Settings.",
                "Morrowind Together", MessageBoxButtons.YesNo) == DialogResult.Yes) await ShowInstallGame();
    }

    // The Install game window: downloads the game to a folder of the player's choice, then goes on to the mods.
    async Task ShowInstallGame()
    {
        SaveSettings();
        installButton.Enabled = false;
        try
        {
            using (var dlg = new InstallGameDialog(settings.Tes3mpFolder, Icon))
            {
                dlg.ShowDialog(this);
                if (dlg.InstalledFolder == null) return;
                folderBox.Text = dlg.InstalledFolder;
            }
            SaveSettings();
            launchStatus = $"The game is installed in {settings.Tes3mpFolder}.";
            var content = await Auth.GetContent();
            if (content == null) { launchStatus += " Can't reach the server for its mod list right now: press Get mods later."; return; }
            var folder = settings.Tes3mpFolder;
            bool complete = await Task.Run(() =>
            {
                ContentSetup.PrepareModFolders(folder, content);
                return ModInstaller.Mods(content).All(m => ModInstaller.Check(folder, m, settings.CrcCache).State == ModInstaller.State.Installed);
            });
            SaveSettings();
            if (complete) launchStatus += " You have all the server's mods. Press Play.";
            else await ShowGetMods(content);
        }
        finally { installButton.Enabled = true; }
    }

    // Nothing else is using the game folder: no Play, no install, and no window of the launcher open.
    bool GameFolderFree => !updating && !updatingGame && playButton.Enabled && installButton.Enabled && getModsButton.Enabled && CanFocus;

    // A new game build installs by itself: when the launcher starts, and while it's open. During a game it waits
    // until the game is closed. Play still checks it too, for when this didn't work out.
    async Task CheckGameBuild()
    {
        if (checkingBuild || !started || !GameFolderFree) return;
        checkingBuild = true;
        nextBuildCheck = DateTime.UtcNow.AddMinutes(5);
        try
        {
            var update = await GameInstaller.FindUpdate(settings.Tes3mpFolder);
            if (update == null)
            {
                if (launchStatus.StartsWith(UpdateFailed)) launchStatus = ""; // another launcher window did it
                return;
            }
            if (GameInstaller.GameRunning)
            {
                nextBuildCheck = DateTime.UtcNow.AddSeconds(30);
                if (toldAboutBuild == update.Tag) return;
                toldAboutBuild = update.Tag;
                launchStatus = $"A new version of the game is out ({update.Tag}). It installs by itself after you close the game.";
                return;
            }
            // Something may have started while GitHub was asked.
            if (!GameFolderFree || update.Folder != settings.Tes3mpFolder) { nextBuildCheck = DateTime.UtcNow.AddSeconds(10); return; }
            await UpdateGame(update);
        }
        catch { } // the next check tries again
        finally { checkingBuild = false; }
    }

    const string UpdateFailed = "Couldn't update the game by itself. ";

    async Task UpdateGame(GameInstaller.PendingUpdate update)
    {
        updatingGame = true;
        playButton.Enabled = installButton.Enabled = graphicsButton.Enabled = false;
        playButton.Text = "UPDATING GAME...";
        try
        {
            await GameInstaller.Update(update, s => launchStatus = s);
            launchStatus = $"The game is up to date ({update.Tag}). Press Play.";
        }
        catch (Exception ex)
        {
            launchStatus = UpdateFailed + ex.Message;
            nextBuildCheck = DateTime.UtcNow.AddMinutes(15);
        }
        finally
        {
            updatingGame = false;
            playButton.Enabled = installButton.Enabled = graphicsButton.Enabled = true;
            playButton.Text = updateReady ? "UPDATE" : "PLAY";
        }
    }

    void SetUpdateReady(bool ready)
    {
        if (ready == updateReady) return;
        updateReady = ready;
        if (playButton.Enabled) playButton.Text = ready ? "UPDATE" : "PLAY";
        if (ready) launchStatus = "A new version of the launcher is out. Press UPDATE: it downloads it and restarts the launcher.";
    }

    /// <summary>Gets the newest launcher from GitHub, swaps it in and restarts. Leaves updating = true when it restarts.</summary>
    async Task UpdateLauncher()
    {
        if (updating || updatingGame) return; // PLAY becomes UPDATE after the game's update
        updating = true;
        playButton.Enabled = false;
        playButton.Text = "UPDATING...";
        var progress = new Progress<int>(p => { if (updating) launchStatus = $"Downloading the new launcher from GitHub... {p}%"; });
        var (result, error) = await LauncherUpdater.Update(((IProgress<int>)progress).Report);
        if (result == LauncherUpdater.Result.Restarting) { Close(); return; }
        updating = false;
        launchStatus = result == LauncherUpdater.Result.AlreadyNewest
            ? "This is the newest launcher on GitHub, but the server expects a different one. Try again in a few minutes."
            : error + " You can also download it from " + LauncherUpdater.DownloadPage;
        playButton.Enabled = true;
        playButton.Text = updateReady ? "UPDATE" : "PLAY";
    }

    async Task DiscordButtonClicked()
    {
        if (SignedIn)
        {
            settings.AuthToken = ""; settings.DiscordName = "";
            SetCharacterList(new List<string>());
            SaveSettings(); UpdateDiscordRow();
            return;
        }
        SaveSettings();
        serverCfg ??= await Auth.GetConfig();
        if (serverCfg == null || !serverCfg.Enabled) { MessageBox.Show(this, "This server doesn't use Discord sign-in, or it can't be reached.", "Morrowind Together"); return; }
        discordButton.Enabled = false;
        launchStatus = "Finish signing in in your browser...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var (token, name) = await Auth.SignIn(serverCfg, cts.Token);
            settings.AuthToken = token; settings.DiscordName = name;
            launchStatus = "";
            await RefreshServer();
        }
        catch (Exception ex) { launchStatus = "Sign-in failed: " + ex.Message; }
        finally { discordButton.Enabled = true; UpdateDiscordRow(); Activate(); }
    }

    static readonly System.Text.RegularExpressions.Regex ValidName = new(@"^[A-Za-z0-9' \-_.]{1,31}$");

    // Fills the character list with the characters this Discord account owns, plus a
    // freshly named new character that hasn't been played yet.
    void SetCharacterList(List<string> owned)
    {
        ownedCharacters = owned;
        var wanted = settings.CharacterName;
        characterBox.BeginUpdate();
        characterBox.Items.Clear();
        characterBox.Items.AddRange(owned.ToArray());
        if (!string.IsNullOrWhiteSpace(wanted) && !owned.Any(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
        {
            // Keep a pending new character, but drop names that belong to an old sign-in.
            if (!DiscordRequired || !SignedIn || IsPendingNew) characterBox.Items.Add(wanted);
        }
        int idx = characterBox.Items.Cast<string>().ToList().FindIndex(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        characterBox.SelectedIndex = idx >= 0 ? idx : (characterBox.Items.Count > 0 ? 0 : -1);
        characterBox.EndUpdate();
        SaveSettings();
        UpdateCharacterHint();
    }

    bool IsPendingNew => settings.PendingNewCharacter;

    bool SelectedIsNew => characterBox.SelectedItem is string n &&
        !ownedCharacters.Any(o => o.Equals(n, StringComparison.OrdinalIgnoreCase));

    static string PlayTime(long seconds) => seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h";

    static string DaysAgo(long time)
    {
        int days = (DateTime.Today - DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.Date).Days;
        return days <= 0 ? "today" : days == 1 ? "yesterday" : $"{days} days ago";
    }

    // "Level 12 Dark Elf Nightblade, 34 h, played yesterday"
    void UpdateCharacterInfo()
    {
        if (characterBox.SelectedItem is not string name) { characterInfo.Text = ""; return; }
        if (SignedIn && characterDetails.TryGetValue(name, out var d) && d.Level > 0)
            characterInfo.Text = $"Level {d.Level} {d.Race} {d.Class}".TrimEnd() + (d.Played >= 60 ? $", {PlayTime(d.Played)}" : "") +
                (d.LastPlayed > 0 ? $", played {DaysAgo(d.LastPlayed)}" : "");
        else characterInfo.Text = SelectedIsNew && IsPendingNew ? "New character" : "";
    }

    void SendReport()
    {
        if (DiscordRequired && !SignedIn) { MessageBox.Show(this, "Sign in with Discord first, so the staff can answer you.", "Report a problem"); return; }
        var auth = Auth;
        var (token, who) = (settings.AuthToken, playingCharacter ?? (SelectedIsNew ? "" : characterBox.SelectedItem as string ?? ""));
        if (ReportProblem.Show(this, who, (text, log) => auth.SendReport(token, who, text, log)))
            launchStatus = "Your report was sent to the staff. Thank you.";
    }

    void UpdateCharacterHint()
    {
        UpdateCharacterInfo();
        if (launchStatus.Length > 0 && !launchStatus.StartsWith("Tip:")) return;
        if (DiscordRequired && !SignedIn) launchStatus = "Tip: Sign in with Discord to see your characters.";
        else if (characterBox.Items.Count == 0) launchStatus = "Tip: Click New character to make your first character.";
        else if (SelectedIsNew) launchStatus = $"Tip: Press Play to create {characterBox.SelectedItem}. You'll pick race, class and birthsign in game, once.";
        else launchStatus = "";
    }

    async Task DeleteCharacter()
    {
        if (characterBox.SelectedItem is not string name) { MessageBox.Show(this, "Pick the character to delete first.", "Morrowind Together"); return; }
        if (SelectedIsNew)
        {
            // Never played, so it only exists in this launcher.
            settings.PendingNewCharacter = false;
            settings.CharacterName = "";
            SetCharacterList(ownedCharacters);
            launchStatus = $"{name} was removed.";
            return;
        }
        if (DiscordRequired && !SignedIn) { MessageBox.Show(this, "Sign in with Discord first.", "Morrowind Together"); return; }

        using var dlg = new Form
        {
            Text = "Delete character", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18), Icon = Icon, ShowInTaskbar = false, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Body,
            AutoScaleDimensions = new SizeF(96f, 96f), AutoScaleMode = AutoScaleMode.Dpi
        };
        var title = Theme.Label($"Delete {name}?", Theme.Title, Theme.Bad);
        title.Font = new Font(Theme.Title.FontFamily, 15f, FontStyle.Bold);
        var info = Theme.Label(
            $"{name}'s level, items, quests and claimed house will be gone, and the name becomes free for anyone.\n\n" +
            "Type the name below to confirm.", Theme.Body, Theme.Muted);
        info.MaximumSize = new Size(340, 0);
        info.Margin = new Padding(0, 6, 0, 12);
        var nameBox = new TextBox { Width = 340, MaxLength = 31 };
        Theme.StyleInput(nameBox); nameBox.Font = Theme.Big;
        var ok = new ThemedButton { Text = "Delete forever", DialogResult = DialogResult.OK, Width = 140, Height = 32, Primary = true, Enabled = false };
        var cancel = new ThemedButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 32 };
        nameBox.TextChanged += (_, _) => ok.Enabled = nameBox.Text.Trim().Equals(name, StringComparison.OrdinalIgnoreCase);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, BackColor = Theme.Bg };
        layout.Controls.Add(title); layout.Controls.Add(info); layout.Controls.Add(nameBox); layout.Controls.Add(buttons);
        dlg.Controls.Add(layout);
        dlg.CancelButton = cancel;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        deleteCharButton.Enabled = false;
        launchStatus = $"Deleting {name}...";
        var error = await Auth.DeleteCharacter(settings.AuthToken, name);
        deleteCharButton.Enabled = true;
        if (error != null) { launchStatus = "Couldn't delete: " + error; return; }
        ownedCharacters = ownedCharacters.Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (settings.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase)) settings.CharacterName = "";
        SetCharacterList(ownedCharacters);
        launchStatus = $"{name} was deleted.";
    }

    void NewCharacter()
    {
        if (DiscordRequired && !SignedIn) { MessageBox.Show(this, "Sign in with Discord first.", "Morrowind Together"); return; }
        using var dlg = new Form
        {
            Text = "New character", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18), Icon = Icon, ShowInTaskbar = false, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Body,
            AutoScaleDimensions = new SizeF(96f, 96f), AutoScaleMode = AutoScaleMode.Dpi
        };
        var title = Theme.Label("Name your character", Theme.Title, Theme.Gold);
        title.Font = new Font(Theme.Title.FontFamily, 15f, FontStyle.Bold);
        var info = Theme.Label(
            "This is the name other players see. Only your Discord account can play it.\n\n" +
            "The first time you press Play you'll choose race, face, class and birthsign in game. After that it's just Play.",
            Theme.Body, Theme.Muted);
        info.MaximumSize = new Size(340, 0);
        info.Margin = new Padding(0, 6, 0, 12);
        var nameBox = new TextBox { Width = 340, MaxLength = 31, Font = Theme.Big };
        Theme.StyleInput(nameBox); nameBox.Font = Theme.Big;
        var ok = new ThemedButton { Text = "Create", DialogResult = DialogResult.OK, Width = 110, Height = 32, Primary = true };
        var cancel = new ThemedButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 32 };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, BackColor = Theme.Bg };
        layout.Controls.Add(title); layout.Controls.Add(info); layout.Controls.Add(nameBox); layout.Controls.Add(buttons);
        dlg.Controls.Add(layout);
        dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        while (dlg.ShowDialog(this) == DialogResult.OK)
        {
            var name = System.Text.RegularExpressions.Regex.Replace(nameBox.Text.Trim(), @"\s+", " ");
            if (!ValidName.IsMatch(name))
            {
                MessageBox.Show(dlg, "Use 1 to 31 letters, numbers, spaces, or ' - _ .", "New character");
                continue;
            }
            var existing = ownedCharacters.FirstOrDefault(o => o.Equals(name, StringComparison.OrdinalIgnoreCase));
            settings.CharacterName = existing ?? name;
            settings.PendingNewCharacter = existing == null;
            launchStatus = "";
            SetCharacterList(ownedCharacters);
            return;
        }
    }

    void CaptureKey(int which, ThemedButton button)
    {
        UpdatePttText(); // if another button was still waiting for a key
        capturingKey = which;
        button.Text = "Press a key or mouse button...";
        settingsForm.ActiveControl = null; // or Space would click the button again
        settingsForm.AcceptButton = settingsForm.CancelButton = null; // or Enter and Escape would close the window
    }

    // Why this key can't open the player menu, or null when it can.
    string? MenuKeyProblem(int vk) => vk switch
    {
        0x02 or 0x0D => "the game uses it",
        AdminMenuKey => "it's for the staff menu",
        _ when vk == settings.PushToTalkKey || vk == settings.RangeKey => "it's used for voice",
        _ when vk == MenuKeyGuard.ReadChatKey(settings.Tes3mpFolder, GameConfigFolder) => "it opens the chat",
        _ when GameKeys.FirstOrDefault(row => row.Current == vk) is { } row => $"it's the {row.Key.Name}",
        _ => null
    };

    static string GameConfigFolder => Path.GetDirectoryName(AddonInstaller.UserConfigPath)!;

    // Why the game can't use this key for a row, or null when it can.
    string? GameKeyProblem(GameKeyRow row, int vk) => vk switch
    {
        AdminMenuKey => "it's for the staff menu",
        _ when vk == settings.PushToTalkKey || vk == settings.RangeKey => "it's used for voice",
        _ when vk == settings.PlayerMenuKey => "it opens the player menu",
        0x71 => "it's for the chat", // F2 hides the chat
        _ when vk == MenuKeyGuard.ReadChatKey(settings.Tes3mpFolder, GameConfigFolder) => "it opens the chat",
        _ when GameKeys.FirstOrDefault(other => other != row && other.Current == vk) is { } other => $"it's the {other.Key.Name}",
        _ => row.Key.Problem(GameConfigFolder, vk)
    };

    void ReadGameKeys()
    {
        foreach (var row in GameKeys) row.Current = row.Waiting() != 0 ? row.Waiting() : row.Key.Read(GameConfigFolder);
    }

    void SetGameKey(GameKeyRow row, int vk)
    {
        row.SetWaiting(vk);
        SaveGameKeys();
        ReadGameKeys();
    }

    // The game writes its keys when it closes, so a key that was picked while it's open waits here until then.
    void SaveGameKeys()
    {
        if (GameKeys.All(row => row.Waiting() == 0) || GameKey.GameIsOpen()) return;
        foreach (var row in GameKeys)
        {
            int vk = row.Waiting();
            if (vk == 0) continue;
            try
            {
                if (row.Key.Problem(GameConfigFolder, vk) is string problem) // since then, the player gave it to something else in the game
                    launchStatus = $"The {row.Key.Name} wasn't changed to {KeyName(vk)}: {problem}.";
                else row.Key.Write(GameConfigFolder, vk);
                row.SetWaiting(0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // tried again later
            catch (Exception ex) when (ex is System.Xml.XmlException or FormatException)
            {
                row.SetWaiting(0);
                launchStatus = $"Couldn't change the {row.Key.Name}: the game's file with its keys is damaged.";
            }
        }
        ReadGameKeys();
        if (capturingKey == 0) UpdatePttText();
        SaveSettings();
    }

    void UpdatePttText()
    {
        bool taken = settings.PlayerMenuKey == settings.PushToTalkKey || settings.PlayerMenuKey == settings.RangeKey;
        menuKeyButton.Text = $"{KeyName(settings.PlayerMenuKey)}  ({(taken ? "used for voice, click to change" : "click to change")})";
        foreach (var row in GameKeys)
        {
            int key = row.Current;
            bool keyTaken = key == settings.PushToTalkKey || key == settings.RangeKey || key == settings.PlayerMenuKey;
            var name = key switch { GameKey.NoKey => "None", GameKey.Other => "Set in the game", _ => KeyName(key) };
            row.Button.Text = $"{name}  ({(row.Waiting() != 0 ? GameKey.GameIsOpen() ? "after you close the game" : "couldn't save it, trying again" : keyTaken ? "used for something else, click to change" : "click to change")})";
        }
        pttButton.Text = $"{KeyName(settings.PushToTalkKey)}  (click to change)";
        rangeButton.Text = $"{KeyName(settings.RangeKey)}  (click to change)";
        static string Short(int vk) => KeyName(vk).Replace("Mouse button", "Mouse"); // there's little room next to the buttons
        pttHint.Text = $"Hold {Short(settings.PushToTalkKey)} to talk.   Range: {Protocol.RangeName(settings.VoiceRange)} ({Short(settings.RangeKey)})";
    }

    // Whisper -> normal -> shout -> whisper.
    void CycleRange()
    {
        settings.VoiceRange = (settings.VoiceRange + 1) % 3;
        if (voice != null) voice.Range = (byte)settings.VoiceRange;
        UpdatePttText();
        SaveSettings();
    }

    // The connection to the server, every 5 seconds.
    async Task UpdatePing()
    {
        if (pinging || string.IsNullOrWhiteSpace(settings.ServerHost)) return;
        pinging = true;
        try
        {
            var ms = await ServerPing.Measure(settings.ServerHost, settings.AuthPort);
            if (IsDisposed) return;
            SetText(pingLabel, ms == null ? "" : $"Ping: {ms} ms");
            pingLabel.ForeColor = ms < 100 ? Theme.Good : ms < 200 ? Theme.Gold : Theme.Bad;
        }
        finally { pinging = false; nextPing = DateTime.UtcNow.AddSeconds(5); }
    }

    async Task PollStatus()
    {
        if (pollingStatus || string.IsNullOrWhiteSpace(settings.ServerHost)) return;
        pollingStatus = true;
        lastStatusPoll = DateTime.UtcNow;
        try
        {
            var st = await Auth.GetStatus();
            if (st == null)
            {
                onlineCaption.Text = "ONLINE NOW";
                onlineChips.SetEmpty("Can't reach the server.");
                if (!updating && !updateReady && DateTime.UtcNow - lastGitHubCheck > TimeSpan.FromMinutes(5))
                {
                    lastGitHubCheck = DateTime.UtcNow;
                    if (await LauncherUpdater.NewerOnGitHub()) SetUpdateReady(true);
                }
                return;
            }
            // Reached it: drop a stale "can't reach" message and load the sign-in/characters.
            if (launchStatus.StartsWith("Can't reach")) { launchStatus = ""; _ = RefreshServer(); }
            onlineCaption.Text = $"ONLINE NOW  ·  {st.Players.Count}" + (st.Players.Any(p => p.Voice) ? "      ● = in voice chat" : "");
            if (st.Players.Count == 0) onlineChips.SetEmpty("Nobody yet. Be the first!");
            else onlineChips.SetPlayers(st.Players.Select(p => (p.Name, p.Voice, p.Rank)));
            var news = st.News ?? "";
            if (news != shownNews) { shownNews = news; NewsFormatter.Render(newsBox, news); }
            // Look for a new launcher once a minute while the window is open.
            if (!updating && DateTime.UtcNow - lastUpdateCheck > TimeSpan.FromSeconds(60))
            {
                lastUpdateCheck = DateTime.UtcNow;
                var cfg = await Auth.GetConfig();
                if (cfg != null) { serverCfg = cfg; SetUpdateReady(LauncherUpdater.NeedsUpdate(cfg.LauncherHash)); }
            }
        }
        finally { pollingStatus = false; }
    }

    bool GameInFront()
    {
        try
        {
            if (gameProcess == null || gameProcess.HasExited) return false;
            GetWindowThreadProcessId(GetForegroundWindow(), out var fg);
            return fg == (uint)gameProcess.Id;
        }
        catch { return false; }
    }

    // The player menu key or F7 while the game window is in front: ask the server to open the player menu or the staff menu.
    void RequestMenu(bool staff)
    {
        try
        {
            if (playingCharacter == null || !SignedIn || !GameInFront()) return;
            var auth = Auth;
            var token = settings.AuthToken;
            var who = playingCharacter;
            _ = Task.Run(() => staff ? auth.RequestAdminMenu(token, who) : auth.RequestPlayerMenu(token, who));
        }
        catch { }
    }

    static string KeyName(int vk) => vk switch
    {
        0x04 => "Middle mouse", 0x05 => "Mouse button 4", 0x06 => "Mouse button 5",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        0x02 => "Right mouse", 0x0D => "Enter", 0x20 => "Space",
        0xA0 => "Left Shift", 0xA1 => "Right Shift", 0xA2 => "Left Ctrl", 0xA3 => "Right Ctrl", 0xA4 => "Left Alt", 0xA5 => "Right Alt",
        >= 0xBA and <= 0xE2 when (MapVirtualKey((uint)vk, 2) & 0x7FFF) is var c and > 32 => ((char)c).ToString(),
        _ => ((Keys)vk).ToString()
    };

    void Tick()
    {
        if (capturingKey != 0)
        {
            for (int vk = 2; vk < 255; vk++)
            {
                if (!IsKeyDown(vk)) continue;
                if (vk != 0x1B) // Escape keeps the old key
                {
                    var gameKey = GameKeys.FirstOrDefault(row => row.Capture == capturingKey);
                    if (gameKey != null && vk is >= 0x10 and <= 0x12) continue; // Shift, Ctrl or Alt: the left or right one follows
                    if ((capturingKey == 3 ? MenuKeyProblem(vk) : gameKey != null ? GameKeyProblem(gameKey, vk) : null) is string problem)
                    {
                        (gameKey?.Button ?? menuKeyButton).Text = $"Not {KeyName(vk)}, {problem}. Press another...";
                        break;
                    }
                    if (capturingKey == 1) settings.PushToTalkKey = vk;
                    else if (capturingKey == 2) settings.RangeKey = vk;
                    else if (capturingKey == 3) settings.PlayerMenuKey = vk;
                    else SetGameKey(gameKey!, vk);
                }
                capturingKey = 0;
                rangeKeyWasDown = true; // don't count the key that was just picked as a press
                UpdatePttText();
                SaveSettings();
                break;
            }
            return;
        }
        if (settingsForm.AcceptButton == null && !IsKeyDown(0x0D) && !IsKeyDown(0x1B)) settingsForm.AcceptButton = settingsForm.CancelButton = settingsDone;

        talking = IsKeyDown(settings.PushToTalkKey);
        bool rangeDown = settings.RangeKey != settings.PushToTalkKey && IsKeyDown(settings.RangeKey);
        if (rangeDown && !rangeKeyWasDown) CycleRange();
        rangeKeyWasDown = rangeDown;
        bool adminDown = IsKeyDown(AdminMenuKey);
        if (adminDown && !adminKeyWasDown) RequestMenu(staff: true);
        adminKeyWasDown = adminDown;
        // Not when the player talks or changes the voice range with that key.
        bool menuPressed = menuKeyGuard.Pressed(settings.PlayerMenuKey, GameInFront(), MenuKeyGuard.IsCursorVisible(), vk => (ushort)GetAsyncKeyState(vk));
        if (menuPressed && settings.PushToTalkKey != settings.PlayerMenuKey && settings.RangeKey != settings.PlayerMenuKey) RequestMenu(staff: false);
        if (DateTime.UtcNow - lastStatusPoll > TimeSpan.FromSeconds(15)) _ = PollStatus();
        if (DateTime.UtcNow > nextPing) _ = UpdatePing();
        if (DateTime.UtcNow > nextBuildCheck) _ = CheckGameBuild();
        if (GameKeys.Any(row => row.Waiting() != 0) && DateTime.UtcNow > nextGameKeyTry)
        {
            nextGameKeyTry = DateTime.UtcNow.AddSeconds(2);
            SaveGameKeys();
        }
        // A headset that was unplugged, or a microphone that was busy: try again every 10 seconds.
        if (audio.NeedsRestart && DateTime.UtcNow - lastAudioRetry > TimeSpan.FromSeconds(10))
        {
            lastAudioRetry = DateTime.UtcNow;
            audio.Start(micBox.SelectedIndex, volumeBar.Value / 100f);
        }
        micMeter.Value = (int)Math.Clamp(audio.InputLevel * 100, 0, 100);
        SetText(launchLabel, launchStatus.StartsWith("Tip: ") ? launchStatus[5..] : launchStatus);

        launchLabel.ForeColor = launchStatus.StartsWith("Can't") || launchStatus.StartsWith("Couldn't") || launchStatus.Contains("failed") || launchStatus.Contains("expired") ? Theme.Bad : Theme.Muted;

        if (voice == null) { SetText(statusLabel, ""); SetText(talkLabel, ""); return; }
        var voiceText = audio.Problem ?? (!voice.Connected ? "connecting..."
            : !voice.MatchedInGame ? $"connected, waiting for you to enter the game. {Players(voice.PlayersInGame)} online."
            : $"linked to {voice.LinkedName}. {Players(voice.PlayersInGame)} online.");
        SetText(statusLabel, "Voice: " + voiceText);
        statusLabel.ForeColor = audio.Problem != null ? Theme.Bad : voice.MatchedInGame ? Theme.Good : Theme.Muted;

        int others = audio.ActiveSpeakers;
        SetText(talkLabel, (talking ? $"● You are talking ({Protocol.RangeName(settings.VoiceRange).ToLowerInvariant()})" : "") + (others > 0 ? (talking ? "     " : "") + $"{others} nearby speaking" : ""));
        talkLabel.ForeColor = talking ? Theme.EmberHi : Theme.Gold;
    }

    static string Players(int n) => n == 1 ? "1 player" : $"{n} players";
    static void SetText(Label l, string t) { if (l.Text != t) l.Text = t; }

    void SaveSettings()
    {
        settings.ServerHost = hostBox.Text.Trim();
        settings.GamePort = (int)gamePortBox.Value;
        settings.VoicePort = (int)voicePortBox.Value;
        settings.AuthPort = (int)authPortBox.Value;
        settings.GamePassword = passwordBox.Text;
        if (characterBox.SelectedItem is string sel) settings.CharacterName = sel;
        settings.Tes3mpFolder = folderBox.Text.Trim();
        settings.MicDevice = Math.Max(0, micBox.SelectedIndex);
        settings.VolumePercent = volumeBar.Value;
        settings.DiscordProfile = profileBox.Checked;
        try { settings.Save(); } catch { }
    }

    async Task Play()
    {
        SaveSettings();
        var character = settings.CharacterName;
        if (string.IsNullOrWhiteSpace(character) || characterBox.SelectedItem == null) { MessageBox.Show(this, "Pick a character, or click New character to make one.", "Morrowind Together"); return; }
        bool isNew = SelectedIsNew;
        var exe = Path.Combine(settings.Tes3mpFolder, "tes3mp.exe");
        if (!File.Exists(exe)) { await OfferInstall(); return; }
        if (Process.GetProcessesByName("tes3mp").Length > 0 &&
            MessageBox.Show(this, "The game is already running. Start another copy?", "Morrowind Together", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        playButton.Enabled = false;
        playButton.Text = "LAUNCHING...";
        try
        {
            launchStatus = "Checking game files...";
            installButton.Enabled = false;
            bool rightBuild;
            try { rightBuild = await GameInstaller.EnsureBuild(settings.Tes3mpFolder, s => launchStatus = s); }
            catch (GameInstaller.InstallException ex) { launchStatus = ""; MessageBox.Show(this, ex.Message, "Morrowind Together"); return; }
            finally { installButton.Enabled = true; }
            if (!rightBuild)
            {
                launchStatus = "";
                if (MessageBox.Show(this, "Morrowind Together now needs its own version of the game. It adds things like names and titles above players' heads.\n\n" +
                        $"Your game folder doesn't have that version:\n{settings.Tes3mpFolder}\n\n" +
                        "Install it now? It goes in a new folder and can bring your mods over. Your current folder isn't changed.",
                        "Morrowind Together", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) await ShowInstallGame();
                return;
            }
            launchStatus = "Checking game files...";
            ChatStyle.Ensure(settings.Tes3mpFolder);
            var addonError = AddonInstaller.Ensure(settings.Tes3mpFolder);
            if (addonError != null) { MessageBox.Show(this, addonError, "Morrowind Together"); return; }

            serverCfg ??= await Auth.GetConfig();
            if (serverCfg == null && Auth.WrongIdentity) { MessageBox.Show(this, WrongIdentityText, "Morrowind Together"); return; }
            if (serverCfg == null) { MessageBox.Show(this, "Can't reach the server. Check the address and ports, and that the server is running.", "Morrowind Together"); return; }

            // Match the server's mods (e.g. Tamriel Rebuilt) and plugin order.
            var content = await Auth.GetContent();
            if (content != null)
            {
                var folder = settings.Tes3mpFolder;
                var problem = await Task.Run(() => ContentSetup.Ensure(folder, content, settings.CrcCache, s => launchStatus = s));
                SaveSettings();
                if (problem != null)
                {
                    launchStatus = "";
                    if (problem.FolderToCreate != null) try { Directory.CreateDirectory(problem.FolderToCreate); } catch { }
                    if (problem.Url != null)
                    {
                        if (MessageBox.Show(this, problem.Message + "\n\nOpen Get mods now? It opens the download pages and unpacks the downloads for you.", "Morrowind Together", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                            await ShowGetMods(content);
                    }
                    else MessageBox.Show(this, problem.Message, "Morrowind Together");
                    return;
                }
                launchStatus = "";
            }
            if (serverCfg.Enabled)
            {
                if (!SignedIn) { MessageBox.Show(this, "Sign in with Discord first.", "Morrowind Together"); return; }
                var err = await Auth.AuthorisePlay(settings.AuthToken, character);
                if (err != null)
                {
                    if (err.Contains("expired")) { settings.AuthToken = ""; UpdateDiscordRow(); }
                    if (err.Contains("out of date", StringComparison.OrdinalIgnoreCase))
                    {
                        SetUpdateReady(true);
                        MessageBox.Show(this, "This launcher is out of date. Press UPDATE to get the new one (it restarts by itself).", "Morrowind Together");
                        return;
                    }
                    MessageBox.Show(this, err, "Morrowind Together"); return;
                }
            }

            voice?.Dispose();
            voice = new VoiceConnection(settings.ServerHost, settings.VoicePort, character, (byte)Math.Clamp(settings.VoiceRange, 0, 2));
            surroundings?.Dispose();
            surroundings = null;
            try { surroundings = new VoiceSurroundings(); } catch (System.Net.Sockets.SocketException) { } // voice works without it
            var (link, places) = (voice, surroundings);
            link.VoiceReceived += (spk, gain, pan, opus) =>
            {
                var here = settings.VoiceEffects ? places : null;
                audio.SetRoom(here?.Room ?? default);
                audio.PlayVoice(spk, gain, pan, opus, here?.PathTo(link.NameOf(spk)) ?? default);
            };

            SaveGameKeys();
            var args = $"--connect={settings.ServerHost}:{settings.GamePort}";
            if (!string.IsNullOrEmpty(settings.GamePassword)) args += $" --password={settings.GamePassword}";
            var start = new ProcessStartInfo(exe, args) { WorkingDirectory = settings.Tes3mpFolder, UseShellExecute = false };
            start.Environment[NameTyper.NameVariable] = character; // our game logs in with this and shows no name box
            if (places != null) start.Environment[VoiceSurroundings.PortVariable] = places.Port.ToString();
            var game = Process.Start(start)!;
            menuKeyGuard.Reset();
            menuKeyGuard.ChatKey = MenuKeyGuard.ReadChatKey(settings.Tes3mpFolder, GameConfigFolder);
            gameProcess = game;
            playingCharacter = character;
            if (serverCfg.Enabled)
            {
                var (server, token) = (Auth, settings.AuthToken);
                _ = discordProfile.Follow(serverCfg.DiscordClientId, game, () => settings.DiscordProfile, () => server.GetProfileLines(token, character));
            }

            try { Clipboard.SetText(character); } catch { }
            if (isNew) settings.PendingNewCharacter = false; // the server now knows it's yours
            typerCts?.Cancel();
            typerCts = new CancellationTokenSource();
            var ct = typerCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await NameTyper.Run(game, character, s => launchStatus = s, ct);
                    if (isNew && launchStatus.EndsWith(NameTyper.LoggingIn)) launchStatus = $"Creating {character}: choose race, class and birthsign in game. You only do this once.";
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { launchStatus = "Couldn't enter your name automatically (" + ex.Message + "). Type it in the game."; }
            });
            await RefreshServer(); // new characters now show in the list
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't start: " + ex.Message, "Morrowind Together"); }
        finally { playButton.Enabled = true; playButton.Text = updateReady ? "UPDATE" : "PLAY"; }
    }
}
