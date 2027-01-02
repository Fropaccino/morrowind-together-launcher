using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace TesVoice;

/// <summary>
/// Reads and writes the graphics options in Documents\My Games\OpenMW\settings.cfg.
/// Unset options fall back to TES3MP's defaults (defaults.bin in the TES3MP folder).
/// Only the keys we change are touched; everything else in the file is kept as it is.
/// </summary>
sealed class GraphicsConfig
{
    public static string UserSettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "OpenMW", "settings.cfg");

    readonly Dictionary<string, string> defaults = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> user = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (string Section, string Key, string Value)> changes = new(StringComparer.OrdinalIgnoreCase);
    readonly string path;

    static string K(string section, string key) => section + "|" + key;

    public GraphicsConfig(string tes3mpFolder, string? settingsPath = null)
    {
        path = settingsPath ?? UserSettingsPath;
        try
        {
            var bin = Path.Combine(tes3mpFolder, "defaults.bin");
            if (File.Exists(bin))
            {
                var text = Encoding.UTF8.GetString(Convert.FromBase64String(File.ReadAllText(bin).Trim()));
                Parse(text, defaults);
                ParseDocumented(text);
            }
        }
        catch { }
        try { if (File.Exists(path)) Parse(File.ReadAllText(path), user); } catch { }
    }

    static void Parse(string text, Dictionary<string, string> into)
    {
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            if (line.StartsWith("[") && line.EndsWith("]")) { section = line[1..^1].Trim(); continue; }
            int eq = line.IndexOf('=');
            if (eq > 0) into[K(section, line[..eq].Trim())] = line[(eq + 1)..].Trim();
        }
    }

    /// <summary>Every setting TES3MP knows, in file order, with its default and the comment above it.</summary>
    public List<(string Section, string Key, string Default, string Help)> All { get; } = new();

    void ParseDocumented(string text)
    {
        string section = "";
        var comment = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { comment.Clear(); continue; }
            if (line.StartsWith("#")) { comment.Append(line.TrimStart('#').Trim()).Append(' '); continue; }
            if (line.StartsWith("[") && line.EndsWith("]")) { section = line[1..^1].Trim(); comment.Clear(); continue; }
            int eq = line.IndexOf('=');
            if (eq > 0) All.Add((section, line[..eq].Trim(), line[(eq + 1)..].Trim(), comment.ToString().Trim()));
            comment.Clear();
        }
    }

    public string Get(string section, string key, string fallback = "")
    {
        var k = K(section, key);
        if (changes.TryGetValue(k, out var c)) return c.Value;
        if (user.TryGetValue(k, out var u)) return u;
        if (defaults.TryGetValue(k, out var d)) return d;
        return fallback;
    }

    public bool GetBool(string section, string key) => Get(section, key, "false").Equals("true", StringComparison.OrdinalIgnoreCase);
    public double GetNumber(string section, string key, double fallback) =>
        double.TryParse(Get(section, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public void Set(string section, string key, string value) => changes[K(section, key)] = (section, key, value);
    public void Set(string section, string key, bool value) => Set(section, key, value ? "true" : "false");
    public void Set(string section, string key, double value) => Set(section, key, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Drop a change that isn't saved yet.</summary>
    public void Forget(string section, string key) => changes.Remove(K(section, key));

    /// <summary>
    /// The settings new players start with: picked on the server, for about 60 FPS in its big towns with a
    /// view of 5 cells. Only what matters for looks and speed: resolution, camera, sound and controls stay the player's own.
    /// </summary>
    public static readonly (string Section, string Key, string Value)[] Recommended =
    {
        ("Camera", "viewing distance", "40960"),
        ("Camera", "occlusion culling", "true"),
        ("Terrain", "distant terrain", "true"),
        ("Terrain", "object paging", "true"),
        ("Terrain", "object paging min size", "0.02"),
        ("Fog", "use distant fog", "true"),
        ("Shadows", "enable shadows", "true"),
        ("Shadows", "actor shadows", "true"),
        ("Shadows", "player shadows", "true"),
        ("Shadows", "terrain shadows", "true"),
        ("Shadows", "object shadows", "true"),
        ("Shadows", "enable indoor shadows", "true"),
        ("Shadows", "shadow map resolution", "1024"),
        ("Shadows", "maximum shadow map distance", "4096"),
        ("Shadows", "number of shadow maps", "2"),
        ("Water", "shader", "true"),
        ("Water", "refraction", "false"),
        ("Water", "reflection detail", "2"),
        ("Water", "rtt size", "512"),
        ("Shaders", "lighting method", "legacy"),
        ("Shaders", "force shaders", "true"),
        ("Shaders", "force per pixel lighting", "true"),
        ("Shaders", "clamp lighting", "false"),
        ("Shaders", "radial fog", "true"),
        ("Shaders", "auto use object normal maps", "true"),
        ("Shaders", "auto use object specular maps", "true"),
        ("Shaders", "auto use terrain normal maps", "true"),
        ("Shaders", "auto use terrain specular maps", "true"),
        ("Video", "antialiasing", "4"),
        ("Video", "framerate limit", "65"),
        ("General", "anisotropy", "16"),
        ("Game", "actors processing range", "3584"),
    };

    public void SetRecommended()
    {
        foreach (var (section, key, value) in Recommended) Set(section, key, value);
    }

    /// <summary>
    /// Gives somebody who never played the recommended settings. Call it before anything else writes settings.cfg:
    /// once that file is there (also from OpenMW itself), its settings are the player's own and stay as they are.
    /// </summary>
    public static void SetUpNewPlayer(string tes3mpFolder, string? settingsPath = null)
    {
        try
        {
            if (File.Exists(settingsPath ?? UserSettingsPath)) return;
            var cfg = new GraphicsConfig(tes3mpFolder, settingsPath);
            cfg.SetRecommended();
            cfg.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the game's own defaults work too
    }

    /// <summary>Write the changes into settings.cfg, keeping every other line.</summary>
    public void Save()
    {
        if (changes.Count == 0) return;
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        if (File.Exists(path) && !File.Exists(path + ".launcher-backup")) File.Copy(path, path + ".launcher-backup");
        var pending = new Dictionary<string, (string Section, string Key, string Value)>(changes, StringComparer.OrdinalIgnoreCase);
        var lastLineOfSection = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("[") && line.EndsWith("]")) { section = line[1..^1].Trim(); lastLineOfSection[section] = i; continue; }
            if (line.Length > 0) lastLineOfSection[section] = i;
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith("#")) continue;
            var k = K(section, line[..eq].Trim());
            if (pending.TryGetValue(k, out var c)) { lines[i] = $"{c.Key} = {c.Value}"; pending.Remove(k); }
        }
        // Keys not in the file yet: add them at the end of their section (or a new section).
        foreach (var group in pending.Values.GroupBy(c => c.Section, StringComparer.OrdinalIgnoreCase))
        {
            var newLines = group.Select(c => $"{c.Key} = {c.Value}").ToList();
            if (lastLineOfSection.TryGetValue(group.Key, out var at))
            {
                lines.InsertRange(at + 1, newLines);
                foreach (var s in lastLineOfSection.Keys.ToList()) if (lastLineOfSection[s] > at) lastLineOfSection[s] += newLines.Count;
                lastLineOfSection[group.Key] = at + newLines.Count;
            }
            else
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add($"[{group.Key}]");
                lines.AddRange(newLines);
                lastLineOfSection[group.Key] = lines.Count - 1;
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
        foreach (var c in changes.Values) user[K(c.Section, c.Key)] = c.Value;
        changes.Clear();
    }
}

/// <summary>The Graphics window: presets plus toggles for OpenMW 0.47's built-in effects.</summary>
sealed class GraphicsDialog : Form
{
    readonly GraphicsConfig cfg;
    readonly List<Action> loaders = new();
    readonly List<Action> savers = new();

    readonly CheckBox shadows = Check("Shadows");
    readonly ComboBox shadowQuality = Theme.Combo(170);
    readonly ComboBox shadowDistance = Theme.Combo(170);
    readonly CheckBox indoorShadows = Check("Shadows indoors too");
    readonly CheckBox distantLand = Check("Distant land (see far-away mountains and towns)");
    readonly CheckBox objectPaging = Check("Distant objects (buildings and trees in the distance)");
    readonly CheckBox farBoost = Check("Faster far view (skip small far-away objects, lighter shadows)");
    readonly TrackBar viewDistance = Track(1, 12);
    readonly Label viewDistanceLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly CheckBox waterShader = Check("Shader water (reflections)");
    readonly CheckBox waterRefraction = Check("Refraction (see under the surface)");
    readonly ComboBox waterReflections = Theme.Combo(170);
    readonly ComboBox waterQuality = Theme.Combo(170);
    readonly ComboBox lightingMethod = Theme.Combo(170);
    readonly CheckBox perPixel = Check("Per-pixel lighting (smoother light)");
    readonly CheckBox unclampedLights = Check("Brighter lights (don't clamp lighting)");
    readonly CheckBox radialFog = Check("Round fog (no fog shifting as you turn)");
    readonly CheckBox normalMaps = Check("Use normal and specular maps from texture mods");
    readonly CheckBox grass = Check("Grass (needs a grass mod)");
    readonly ComboBox antialiasing = Theme.Combo(170);
    readonly ComboBox anisotropy = Theme.Combo(170);
    readonly TrackBar fov = Track(55, 110);
    readonly Label fovLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly CheckBox vsync = Check("VSync");
    readonly NumericUpDown fpsLimit = new() { Minimum = 0, Maximum = 1000, Width = 70 };
    readonly TrackBar guiScale = Track(50, 200);      // percent; [GUI] scaling factor
    readonly Label guiScaleLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly TrackBar fontSize = Track(12, 20);       // [GUI] font size (game text, menus and chat)
    readonly Label fontSizeLabel = Theme.Label("", Theme.Body, Theme.Muted);
    readonly Label status = Theme.Label("", Theme.Body, Theme.Muted);

    static CheckBox Check(string text) => new ThemedCheckBox { Text = text, Margin = new Padding(0, 3, 0, 3) };

    static TrackBar Track(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Width = 220, TickStyle = TickStyle.None, BackColor = Theme.Bg, AutoSize = false, Height = 30
    };

    // View distance steps in cells (1 cell = 8192 units).
    static readonly double[] ViewSteps = { 0.875, 1, 1.5, 2, 3, 4, 5, 6, 8, 10, 12, 16 };

    public GraphicsDialog(string tes3mpFolder, Icon? icon)
    {
        cfg = new GraphicsConfig(tes3mpFolder);
        Text = "Graphics";
        Icon = icon;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        foreach (var c in new Control[] { fpsLimit }) Theme.StyleInput(c);

        Options(shadowQuality, ("Low (1024)", "1024"), ("Medium (2048)", "2048"), ("High (4096)", "4096"));
        Options(shadowDistance, ("Near (4096)", "4096"), ("Medium (8192)", "8192"), ("Far (16384)", "16384"));
        Options(waterReflections, ("Sky only", "0"), ("+ Land", "1"), ("+ Buildings", "2"), ("+ Characters", "3"), ("Everything", "4"));
        Options(waterQuality, ("Low (512)", "512"), ("Medium (1024)", "1024"), ("High (2048)", "2048"));
        Options(lightingMethod, ("Classic", "legacy"), ("Compatible", "shaders compatibility"), ("Modern (more lights)", "shaders"));
        Options(antialiasing, ("Off", "0"), ("2x", "2"), ("4x", "4"), ("8x", "8"));
        Options(anisotropy, ("Off", "0"), ("2x", "2"), ("4x", "4"), ("8x", "8"), ("16x", "16"));

        Bind(shadows, () => cfg.GetBool("Shadows", "enable shadows"), v =>
        {
            cfg.Set("Shadows", "enable shadows", v);
            foreach (var k in new[] { "actor shadows", "player shadows", "terrain shadows", "object shadows" }) cfg.Set("Shadows", k, v);
        });
        BindCombo(shadowQuality, "Shadows", "shadow map resolution");
        BindCombo(shadowDistance, "Shadows", "maximum shadow map distance");
        Bind(indoorShadows, () => cfg.GetBool("Shadows", "enable indoor shadows"), v => cfg.Set("Shadows", "enable indoor shadows", v));
        Bind(distantLand, () => cfg.GetBool("Terrain", "distant terrain"), v =>
        {
            cfg.Set("Terrain", "distant terrain", v);
            cfg.Set("Fog", "use distant fog", v);   // fog that matches the longer view
        });
        Bind(objectPaging, () => cfg.GetBool("Terrain", "object paging"), v => cfg.Set("Terrain", "object paging", v));
        Bind(farBoost, () => IsFarBoost(cfg), v => SetFarBoost(cfg, v));
        loaders.Add(() =>
        {
            var cells = cfg.GetNumber("Camera", "viewing distance", 7168) / 8192.0;
            int best = 0;
            for (int i = 0; i < ViewSteps.Length; i++) if (Math.Abs(ViewSteps[i] - cells) < Math.Abs(ViewSteps[best] - cells)) best = i;
            viewDistance.Value = best + 1;
        });
        savers.Add(() => cfg.Set("Camera", "viewing distance", Math.Round(ViewSteps[viewDistance.Value - 1] * 8192)));
        viewDistance.ValueChanged += (_, _) => viewDistanceLabel.Text = ViewText();
        Bind(waterShader, () => cfg.GetBool("Water", "shader"), v => cfg.Set("Water", "shader", v));
        Bind(waterRefraction, () => cfg.GetBool("Water", "refraction"), v => cfg.Set("Water", "refraction", v));
        BindCombo(waterReflections, "Water", "reflection detail");
        BindCombo(waterQuality, "Water", "rtt size");
        BindCombo(lightingMethod, "Shaders", "lighting method");
        Bind(perPixel, () => cfg.GetBool("Shaders", "force per pixel lighting"), v =>
        {
            cfg.Set("Shaders", "force per pixel lighting", v);
            cfg.Set("Shaders", "force shaders", v);
        });
        Bind(unclampedLights, () => !cfg.GetBool("Shaders", "clamp lighting"), v => cfg.Set("Shaders", "clamp lighting", !v));
        Bind(radialFog, () => cfg.GetBool("Shaders", "radial fog"), v => cfg.Set("Shaders", "radial fog", v));
        Bind(normalMaps, () => cfg.GetBool("Shaders", "auto use object normal maps"), v =>
        {
            foreach (var k in new[] { "auto use object normal maps", "auto use object specular maps", "auto use terrain normal maps", "auto use terrain specular maps" })
                cfg.Set("Shaders", k, v);
        });
        Bind(grass, () => cfg.GetBool("Groundcover", "enabled"), v => cfg.Set("Groundcover", "enabled", v));
        BindCombo(antialiasing, "Video", "antialiasing");
        BindCombo(anisotropy, "General", "anisotropy");
        loaders.Add(() => fov.Value = (int)Math.Clamp(Math.Round(cfg.GetNumber("Camera", "field of view", 60)), fov.Minimum, fov.Maximum));
        savers.Add(() => cfg.Set("Camera", "field of view", fov.Value));
        fov.ValueChanged += (_, _) => fovLabel.Text = fov.Value + "°";
        Bind(vsync, () => cfg.GetBool("Video", "vsync"), v => cfg.Set("Video", "vsync", v));
        loaders.Add(() => fpsLimit.Value = (decimal)Math.Clamp(cfg.GetNumber("Video", "framerate limit", 300), 0, 1000));
        savers.Add(() => cfg.Set("Video", "framerate limit", (double)fpsLimit.Value));

        guiScale.SmallChange = 5; guiScale.LargeChange = 25;
        loaders.Add(() => guiScale.Value = (int)Math.Clamp(Math.Round(cfg.GetNumber("GUI", "scaling factor", 1.0) * 100), guiScale.Minimum, guiScale.Maximum));
        savers.Add(() => cfg.Set("GUI", "scaling factor", Math.Round(guiScale.Value / 5.0) * 5 / 100.0));
        guiScale.ValueChanged += (_, _) => guiScaleLabel.Text = GuiScaleText();
        loaders.Add(() => fontSize.Value = (int)Math.Clamp(Math.Round(cfg.GetNumber("GUI", "font size", 16)), fontSize.Minimum, fontSize.Maximum));
        savers.Add(() => cfg.Set("GUI", "font size", fontSize.Value));
        fontSize.ValueChanged += (_, _) => fontSizeLabel.Text = fontSize.Value + (fontSize.Value == 16 ? " (default)" : "");

        Layout_();
        foreach (var l in loaders) l();
        guiScaleLabel.Text = GuiScaleText();
        fontSizeLabel.Text = fontSize.Value + (fontSize.Value == 16 ? " (default)" : "");
        viewDistanceLabel.Text = ViewText();
        fovLabel.Text = fov.Value + "°";
        UpdateEnabled();
        foreach (var cb in new[] { shadows, waterShader, distantLand }) cb.CheckedChanged += (_, _) => UpdateEnabled();
    }

    string GuiScaleText()
    {
        var pct = (int)(Math.Round(guiScale.Value / 5.0) * 5);
        return pct + "%" + (pct == 100 ? " (default)" : "");
    }

    string ViewText()
    {
        var cells = ViewSteps[viewDistance.Value - 1];
        return cells < 1 ? "Default (under 1 cell)" : $"{cells:0.#} cells" + (cells >= 6 && !distantLand.Checked ? " (turn on distant land)" : "");
    }

    void UpdateEnabled()
    {
        shadowQuality.Enabled = shadowDistance.Enabled = indoorShadows.Enabled = shadows.Checked;
        waterRefraction.Enabled = waterReflections.Enabled = waterQuality.Enabled = waterShader.Checked;
        viewDistanceLabel.Text = ViewText();
    }

    static void Options(ComboBox box, params (string Label, string Value)[] options)
    {
        box.Tag = options;
        foreach (var o in options) box.Items.Add(o.Label);
    }

    void Bind(CheckBox box, Func<bool> load, Action<bool> save)
    {
        loaders.Add(() => box.Checked = load());
        savers.Add(() => save(box.Checked));
    }

    void BindCombo(ComboBox box, string section, string key)
    {
        var options = ((string Label, string Value)[])box.Tag!;
        loaders.Add(() =>
        {
            var current = cfg.Get(section, key);
            int index = Array.FindIndex(options, o => o.Value.Equals(current, StringComparison.OrdinalIgnoreCase));
            if (index < 0 && double.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            {
                // Pick the nearest numeric option.
                double bestDiff = double.MaxValue;
                for (int i = 0; i < options.Length; i++)
                    if (double.TryParse(options[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ov) && Math.Abs(ov - num) < bestDiff)
                    { bestDiff = Math.Abs(ov - num); index = i; }
            }
            box.SelectedIndex = Math.Max(0, index);
        });
        savers.Add(() => { if (box.SelectedIndex >= 0) cfg.Set(section, key, options[box.SelectedIndex].Value); });
    }

    // "Faster far view": distant objects are dropped at twice the default size, and shadows use two maps
    // instead of three. Turning it off puts TES3MP's defaults back.
    internal static bool IsFarBoost(GraphicsConfig cfg) => cfg.GetNumber("Terrain", "object paging min size", 0.01) > 0.0149;

    internal static void SetFarBoost(GraphicsConfig cfg, bool on)
    {
        if (on == IsFarBoost(cfg)) return;   // keeps values set by hand in All OpenMW settings
        cfg.Set("Terrain", "object paging min size", on ? 0.02 : 0.01);
        cfg.Set("Shadows", "number of shadow maps", on ? 2 : 3);
    }

    void SetCombo(ComboBox box, string value)
    {
        var options = ((string Label, string Value)[])box.Tag!;
        int i = Array.FindIndex(options, o => o.Value == value);
        if (i >= 0) box.SelectedIndex = i;
    }

    void ApplyRecommended()
    {
        foreach (var s in savers) s();   // keeps what was picked here for the other settings
        cfg.SetRecommended();
        foreach (var l in loaders) l();
        UpdateEnabled();
        status.ForeColor = Theme.Muted;
        status.Text = "Recommended preset picked: the server's own settings for big towns. Press Save to keep it.";
    }

    void ApplyPreset(int level)
    {
        cfg.Forget("Game", "actors processing range");   // only the recommended preset changes it
        // 0 low, 1 medium, 2 high, 3 ultra
        shadows.Checked = level >= 1;
        SetCombo(shadowQuality, new[] { "1024", "1024", "2048", "4096" }[level]);
        SetCombo(shadowDistance, new[] { "4096", "4096", "8192", "16384" }[level]);
        indoorShadows.Checked = level >= 2;
        distantLand.Checked = level >= 1;
        objectPaging.Checked = true;
        viewDistance.Value = new[] { 1, 4, 7, 10 }[level];
        waterShader.Checked = level >= 1;
        waterRefraction.Checked = level >= 2;
        SetCombo(waterReflections, new[] { "0", "1", "2", "3" }[level]);
        SetCombo(waterQuality, new[] { "512", "512", "1024", "2048" }[level]);
        SetCombo(lightingMethod, level >= 2 ? "shaders" : "shaders compatibility");
        perPixel.Checked = level >= 1;
        radialFog.Checked = level >= 1;
        normalMaps.Checked = level >= 1;
        SetCombo(antialiasing, new[] { "0", "2", "4", "8" }[level]);
        SetCombo(anisotropy, new[] { "4", "8", "16", "16" }[level]);
        status.Text = new[] { "Low", "Medium", "High", "Ultra" }[level] + " preset picked. Press Save to keep it.";
    }

    void Layout_()
    {
        TableLayoutPanel grid = null!;
        TableLayoutPanel NewGrid() => new() { ColumnCount = 2, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, 0, 24, 0) };
        void Section(string title)
        {
            var l = Theme.CaptionLabel(title);
            l.Margin = new Padding(0, grid.Controls.Count == 0 ? 0 : 12, 0, 4);
            grid.Controls.Add(l); grid.SetColumnSpan(l, 2);
        }
        void Full(Control c) { grid.Controls.Add(c); grid.SetColumnSpan(c, 2); }
        void Row(string label, Control c)
        {
            var l = Theme.Label(label, Theme.Body, Theme.Muted);
            l.Anchor = AnchorStyles.Left; l.Margin = new Padding(18, 6, 14, 4);
            c.Margin = new Padding(0, 3, 0, 3);
            grid.Controls.Add(l); grid.Controls.Add(c);
        }
        FlowLayoutPanel Flow(params Control[] cs) { var p = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false, BackColor = Theme.Bg }; p.Controls.AddRange(cs); return p; }

        // The form's own Padding doesn't apply to an undocked child, so the margin goes on this panel.
        var outer = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, BackColor = Theme.Bg, Padding = new Padding(26, 20, 26, 16) };

        // Top row: presets.
        grid = NewGrid();
        var presets = new List<Control>();
        var recommended = new ThemedButton { Text = "Recommended", Width = 124, Height = 30, Margin = new Padding(0, 0, 8, 0) };
        recommended.Click += (_, _) => ApplyRecommended();
        presets.Add(recommended);
        string[] names = { "Low", "Medium", "High", "Ultra" };
        for (int i = 0; i < names.Length; i++)
        {
            int level = i;
            var b = new ThemedButton { Text = names[i], Width = 84, Height = 30, Margin = new Padding(0, 0, 8, 0) };
            b.Click += (_, _) => ApplyPreset(level);
            presets.Add(b);
        }
        Section("Presets");
        Full(Flow(presets.ToArray()));
        grid.Margin = new Padding(0, 0, 24, 12);
        outer.Controls.Add(grid); outer.SetColumnSpan(grid, 2);

        // Left column.
        grid = NewGrid();
        Section("Shadows");
        Full(shadows);
        Row("Quality", shadowQuality);
        Row("Distance", shadowDistance);
        Full(Indent(indoorShadows));
        Section("View distance");
        Full(distantLand);
        Full(objectPaging);
        Full(farBoost);
        viewDistance.Width = 150;
        viewDistanceLabel.Margin = new Padding(6, 6, 0, 0);
        Row("How far", Flow(viewDistance, viewDistanceLabel));
        Section("Water");
        Full(waterShader);
        Full(Indent(waterRefraction));
        Row("Reflections", waterReflections);
        Row("Quality", waterQuality);
        Section("Interface");
        guiScale.Width = 150; guiScaleLabel.Margin = new Padding(6, 6, 0, 0);
        Row("GUI scale", Flow(guiScale, guiScaleLabel));
        fontSize.Width = 150; fontSizeLabel.Margin = new Padding(6, 6, 0, 0);
        Row("Text size", Flow(fontSize, fontSizeLabel));
        var left = grid;

        // Right column.
        grid = NewGrid();
        Section("Lighting");
        Row("Lighting", lightingMethod);
        Full(perPixel);
        Full(unclampedLights);
        Full(radialFog);
        Full(normalMaps);
        Full(grass);
        Section("Display");
        Row("Anti-aliasing", antialiasing);
        Row("Texture filtering", anisotropy);
        fov.Width = 150;
        fovLabel.Margin = new Padding(6, 6, 0, 0);
        Row("Field of view", Flow(fov, fovLabel));
        var fpsNote = Theme.Label("0 = no limit", Theme.Body, Theme.Muted); fpsNote.Margin = new Padding(6, 6, 0, 0);
        Row("FPS limit", Flow(fpsLimit, fpsNote));
        Full(vsync);
        var right = grid;
        left.Anchor = right.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        outer.Controls.Add(left);
        outer.Controls.Add(right);

        status.MaximumSize = new Size(760, 0);
        status.Margin = new Padding(0, 12, 0, 0);
        status.Text = "Changes apply the next time you start the game. Your old settings.cfg is backed up the first time.";
        outer.Controls.Add(status); outer.SetColumnSpan(status, 2);

        var all = new ThemedButton { Text = "All OpenMW settings...", Width = 190, Height = 32, Margin = new Padding(0, 0, 24, 0) };
        all.Click += (_, _) =>
        {
            foreach (var sv in savers) sv();          // so the full list shows what's picked here
            using var dlg = new AllSettingsDialog(cfg, Icon);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                foreach (var l in loaders) l();       // the full list may have changed some of these
                guiScaleLabel.Text = GuiScaleText(); viewDistanceLabel.Text = ViewText(); fovLabel.Text = fov.Value + "°";
                status.Text = "Saved. Changes apply the next time you start the game.";
                status.ForeColor = Theme.Good;
            }
        };
        var save = new ThemedButton { Text = "Save", Width = 110, Height = 32, Primary = true, Font = Theme.BodyBold };
        var cancel = new ThemedButton { Text = "Cancel", Width = 90, Height = 32, DialogResult = DialogResult.Cancel, Margin = new Padding(8, 0, 0, 0) };
        save.Click += (_, _) => Save();
        var buttons = Flow(all, save, cancel); buttons.Anchor = AnchorStyles.Right; buttons.Margin = new Padding(0, 12, 0, 0);
        outer.Controls.Add(buttons); outer.SetColumnSpan(buttons, 2);
        Controls.Add(outer);
        CancelButton = cancel;
    }

    static Control Indent(Control c) { c.Margin = new Padding(18, 3, 0, 3); return c; }

    void Save()
    {
        if (Process.GetProcessesByName("tes3mp").Length > 0)
        {
            status.Text = "Close the game first: it writes its own settings when it closes and would undo these.";
            status.ForeColor = Theme.Bad;
            return;
        }
        try
        {
            foreach (var s in savers) s();
            cfg.Save();
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            status.Text = "Couldn't save settings.cfg: " + ex.Message;
            status.ForeColor = Theme.Bad;
        }
    }
}
