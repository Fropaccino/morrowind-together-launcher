using System.Diagnostics;

namespace TesVoice;

/// <summary>
/// Every OpenMW setting from TES3MP's defaults, grouped by section, with the help text from the
/// defaults file and a search box. Only changed values are written to settings.cfg.
/// </summary>
sealed class AllSettingsDialog : Form
{
    // Window positions and sizes: hundreds of numbers nobody edits by hand.
    static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase) { "Windows" };

    // Game rules the TES3MP server sends to every player when they join (config.difficulty and
    // config.gameSettings in server\scripts\config.lua), so changing them here does nothing.
    static readonly HashSet<string> ServerEnforced = new(StringComparer.OrdinalIgnoreCase)
    {
        "Game|difficulty", "Game|best attack", "Game|prevent merchant equipping", "Game|enchanted weapons are magical",
        "Game|rebalance soul gem values", "Game|barter disposition change is permanent", "Game|strength influences hand to hand",
        "Game|use magic item animations", "Game|normalise race speed", "Game|uncapped damage fatigue", "Game|NPCs avoid collisions",
        "Game|swim upward correction", "Game|trainers training skills based on base skill", "Game|always allow stealing from knocked out actors",
    };

    readonly GraphicsConfig cfg;
    readonly Dictionary<string, string> edits = new(StringComparer.OrdinalIgnoreCase);   // "section|key" -> value
    readonly ListBox sections = new() { Width = 170, BorderStyle = BorderStyle.None, IntegralHeight = false };
    readonly TextBox search = new() { Width = 170, PlaceholderText = "Search settings..." };
    readonly Panel rows = new() { AutoScroll = true, BackColor = Theme.Bg };
    readonly Label status = Theme.Label("", Theme.Body, Theme.Muted);
    readonly ToolTip tip = new() { AutoPopDelay = 30000, InitialDelay = 300 };

    static string K(string s, string k) => s + "|" + k;

    public AllSettingsDialog(GraphicsConfig cfg, Icon? icon)
    {
        this.cfg = cfg;
        Text = "All OpenMW settings";
        Icon = icon;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
        ClientSize = new Size(940, 640);
        MinimumSize = new Size(700, 420);
        Padding = new Padding(16);

        sections.BackColor = Theme.Panel; sections.ForeColor = Theme.Text; sections.Font = Theme.Big; sections.ItemHeight = 26;
        sections.DrawMode = DrawMode.OwnerDrawFixed;
        sections.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(sel ? Theme.Ember : Theme.Panel)) e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, sections.Items[e.Index].ToString(), sections.Font,
                new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter);
        };
        foreach (var s in cfg.All.Select(a => a.Section).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!Hidden.Contains(s)) sections.Items.Add(s);
        sections.SelectedIndexChanged += (_, _) => { if (sections.SelectedIndex >= 0) { search.Text = ""; Show(sections.SelectedItem!.ToString()!, null); } };
        Theme.StyleInput(search);
        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            if (q.Length >= 2) { sections.ClearSelected(); Show(null, q); }
            else if (q.Length == 0 && sections.SelectedIndex < 0 && sections.Items.Count > 0) sections.SelectedIndex = 0;
        };

        var left = new Panel { Dock = DockStyle.Left, Width = 186, BackColor = Theme.Bg, Padding = new Padding(0, 0, 16, 0) };
        search.Dock = DockStyle.Top;
        sections.Dock = DockStyle.Fill;
        left.Controls.Add(sections);
        left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Theme.Bg });
        left.Controls.Add(search);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 52, BackColor = Theme.Bg };
        var save = new ThemedButton { Text = "Save", Width = 110, Height = 32, Primary = true, Font = Theme.BodyBold, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
        var cancel = new ThemedButton { Text = "Cancel", Width = 90, Height = 32, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
        var reset = new ThemedButton { Text = "Reset this page to defaults", Width = 210, Height = 32, Anchor = AnchorStyles.Left | AnchorStyles.Bottom };
        bottom.Controls.AddRange(new Control[] { status, reset, save, cancel });
        bottom.Resize += (_, _) =>
        {
            cancel.Location = new Point(bottom.Width - cancel.Width, bottom.Height - cancel.Height);
            save.Location = new Point(cancel.Left - save.Width - 8, cancel.Top);
            reset.Location = new Point(0, cancel.Top);
            status.Location = new Point(reset.Right + 14, cancel.Top + 7);
            status.MaximumSize = new Size(Math.Max(100, save.Left - status.Left - 10), 0);
        };
        save.Click += (_, _) => Save();
        reset.Click += (_, _) => ResetPage();
        status.AutoSize = true;
        status.Text = "Hover a name for more. Changes apply the next time you start the game.";

        rows.Dock = DockStyle.Fill;
        DarkScroll.Apply(rows);
        Controls.Add(rows);
        Controls.Add(bottom);
        Controls.Add(left);
        CancelButton = cancel;
        rows.Resize += (_, _) => { foreach (Control r in rows.Controls) r.Width = RowWidth; };
        Shown += (_, _) => { if (sections.Items.Count > 0) sections.SelectedIndex = 0; };
    }

    int RowWidth => Math.Max(300, rows.ClientSize.Width - 24);

    string Current(string section, string key) =>
        edits.TryGetValue(K(section, key), out var v) ? v : cfg.Get(section, key);

    List<(string Section, string Key, string Default, string Help)> shown = new();

    void Show(string? section, string? query)
    {
        shown = cfg.All.Where(a => !Hidden.Contains(a.Section) &&
            (section != null ? a.Section.Equals(section, StringComparison.OrdinalIgnoreCase)
                             : (a.Key.Contains(query!, StringComparison.OrdinalIgnoreCase) || a.Help.Contains(query!, StringComparison.OrdinalIgnoreCase))))
            .Take(120).ToList();
        rows.SuspendLayout();
        foreach (Control c in rows.Controls.Cast<Control>().ToList()) c.Dispose();
        rows.Controls.Clear();
        int y = 0;
        if (shown.Count == 0)
        {
            var none = Theme.Label("No settings match.", Theme.Body, Theme.Muted);
            none.Location = new Point(0, 4);
            rows.Controls.Add(none);
        }
        foreach (var s in shown)
        {
            var row = MakeRow(s.Section, s.Key, s.Default, s.Help, section == null);
            row.Location = new Point(0, y);
            rows.Controls.Add(row);
            y += row.Height;
        }
        rows.AutoScrollPosition = Point.Empty;
        rows.ResumeLayout();
    }

    Control MakeRow(string section, string key, string def, string help, bool showSection)
    {
        var row = new Panel { Width = RowWidth, Height = 34, BackColor = Theme.Bg };
        var name = Theme.Label((showSection ? section + " › " : "") + key, Theme.Body, Theme.Text);
        name.AutoSize = false; name.Size = new Size(330, 30); name.Location = new Point(0, 2);
        name.TextAlign = ContentAlignment.MiddleLeft; name.AutoEllipsis = true;
        bool enforced = ServerEnforced.Contains(K(section, key));
        var tipText = (help.Length > 0 ? help + "\n\n" : "") + (enforced ? "Set by the server for everyone: changing it here has no effect." : "Default: " + def);
        if (enforced) name.ForeColor = Theme.Muted;
        tip.SetToolTip(name, tipText);
        row.Controls.Add(name);

        var value = Current(section, key);
        bool isBool = def.Equals("true", StringComparison.OrdinalIgnoreCase) || def.Equals("false", StringComparison.OrdinalIgnoreCase);
        Control editor;
        if (isBool)
        {
            var cb = new CheckBox { Checked = value.Equals("true", StringComparison.OrdinalIgnoreCase), AutoSize = true, BackColor = Theme.Bg, FlatStyle = FlatStyle.Flat };
            cb.CheckedChanged += (_, _) => Edit(section, key, cb.Checked ? "true" : "false");
            editor = cb;
            editor.Location = new Point(340, 8);
        }
        else
        {
            var tb = new TextBox { Text = value, Width = 220 };
            Theme.StyleInput(tb);
            tb.TextChanged += (_, _) => Edit(section, key, tb.Text.Trim());
            editor = tb;
            editor.Location = new Point(340, 5);
        }
        tip.SetToolTip(editor, tipText);
        editor.Enabled = !enforced;
        row.Controls.Add(editor);
        var hint = Theme.Label(enforced ? "set by the server" : value.Equals(def, StringComparison.OrdinalIgnoreCase) ? "" : "default: " + def,
            Theme.Body, enforced ? Theme.GoldDim : Theme.Muted);
        hint.Location = new Point(574, 9); hint.Tag = "hint";
        hint.AutoEllipsis = true; hint.AutoSize = false; hint.Size = new Size(Math.Max(60, RowWidth - 580), 20);
        hint.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        row.Controls.Add(hint);
        return row;
    }

    void Edit(string section, string key, string value)
    {
        edits[K(section, key)] = value;
        status.Text = edits.Count + (edits.Count == 1 ? " change" : " changes") + " not saved yet.";
        status.ForeColor = Theme.Muted;
    }

    void ResetPage()
    {
        foreach (var s in shown) if (!ServerEnforced.Contains(K(s.Section, s.Key))) edits[K(s.Section, s.Key)] = s.Default;
        if (sections.SelectedIndex >= 0) Show(sections.SelectedItem!.ToString()!, null);
        else Show(null, search.Text.Trim());
        status.Text = "Reset to defaults. Press Save to keep it.";
    }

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
            foreach (var (k, v) in edits)
            {
                var i = k.IndexOf('|');
                var section = k[..i]; var key = k[(i + 1)..];
                if (!string.Equals(cfg.Get(section, key), v, StringComparison.Ordinal)) cfg.Set(section, key, v);
            }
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
