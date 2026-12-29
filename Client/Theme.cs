using System.Drawing.Drawing2D;

namespace TesVoice;

/// <summary>Morrowind Together look: dark ash and leather, gold trim, ember red.</summary>
static class Theme
{
    public static readonly Color Bg = Color.FromArgb(20, 15, 12);
    public static readonly Color Panel = Color.FromArgb(32, 24, 19);
    public static readonly Color Field = Color.FromArgb(44, 34, 27);
    public static readonly Color FieldHover = Color.FromArgb(58, 45, 35);
    public static readonly Color Gold = Color.FromArgb(214, 174, 98);
    public static readonly Color GoldDim = Color.FromArgb(128, 101, 58);
    public static readonly Color Text = Color.FromArgb(236, 226, 206);
    public static readonly Color Muted = Color.FromArgb(158, 143, 122);
    public static readonly Color Ember = Color.FromArgb(160, 48, 22);
    public static readonly Color EmberHi = Color.FromArgb(214, 92, 38);
    public static readonly Color Good = Color.FromArgb(132, 196, 104);
    public static readonly Color Bad = Color.FromArgb(232, 112, 86);

    static string Serif => FontExists("Palatino Linotype") ? "Palatino Linotype" : "Georgia";
    public static readonly Font Title = new(Serif, 21f, FontStyle.Bold);
    public static readonly Font Caption = new("Segoe UI", 8f, FontStyle.Bold);
    public static readonly Font Body = new("Segoe UI", 9.75f);
    public static readonly Font BodyBold = new("Segoe UI", 9.75f, FontStyle.Bold);
    public static readonly Font Big = new("Segoe UI", 11f);
    public static readonly Font PlayFont = new(Serif, 20f, FontStyle.Bold);

    static bool FontExists(string name)
    {
        using var f = new Font(name, 10f);
        return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Label Label(string text, Font? font = null, Color? color = null) =>
        new() { Text = text, AutoSize = true, Font = font ?? Body, ForeColor = color ?? Text, BackColor = Color.Transparent };

    public static Label CaptionLabel(string text) => Label(text.ToUpperInvariant(), Caption, GoldDim);

    public static void StyleInput(Control c)
    {
        c.BackColor = Field;
        c.ForeColor = Text;
        c.Font = Body;
        if (c is TextBox tb) tb.BorderStyle = BorderStyle.FixedSingle;
        if (c is NumericUpDown nud) nud.BorderStyle = BorderStyle.FixedSingle;
    }

    /// <summary>Dark drop-down list.</summary>
    public static ComboBox Combo(int width)
    {
        var cb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = width,
            DrawMode = DrawMode.OwnerDrawFixed, BackColor = Field, ForeColor = Text, Font = Big, ItemHeight = 24
        };
        cb.DrawItem += (_, e) =>
        {
            bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using var bg = new SolidBrush(selected ? Ember : Field);
            e.Graphics.FillRectangle(bg, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, cb.GetItemText(cb.Items[e.Index]), cb.Font,
                    new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        return cb;
    }
}

/// <summary>Flat rounded button with gold trim. Primary = ember gradient (the Play button).</summary>
sealed class ThemedButton : Button
{
    public bool Primary { get; set; }
    bool hover, down;

    public ThemedButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Font = Theme.BodyBold;
        Cursor = Cursors.Hand;
        Height = 30;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var parentBg = new SolidBrush(Parent?.BackColor ?? Theme.Bg)) g.FillRectangle(parentBg, ClientRectangle);
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        float radius = Primary ? 8 : 5;
        using var path = Theme.Rounded(r, radius);

        Color top, bottom;
        if (!Enabled) { top = Theme.Field; bottom = Theme.Panel; }
        else if (Primary)
        {
            top = down ? Theme.Ember : hover ? Color.FromArgb(236, 112, 50) : Theme.EmberHi;
            bottom = down ? Color.FromArgb(110, 30, 14) : Theme.Ember;
        }
        else { top = down ? Theme.Field : hover ? Theme.FieldHover : Theme.Field; bottom = down ? Theme.Panel : Theme.Field; }

        using (var fill = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), top, bottom, LinearGradientMode.Vertical))
            g.FillPath(fill, path);
        using (var pen = new Pen(Enabled ? (hover || Primary ? Theme.Gold : Theme.GoldDim) : Theme.Field, Primary ? 2f : 1f))
            g.DrawPath(pen, path);

        var textColor = !Enabled ? Theme.Muted : Primary ? Color.FromArgb(255, 241, 214) : Theme.Text;
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>A check box that can still be read when it's greyed out: Windows writes that text darker than our background.</summary>
sealed class ThemedCheckBox : CheckBox
{
    public ThemedCheckBox()
    {
        AutoSize = true;
        ForeColor = Theme.Text;
        BackColor = Theme.Bg;
        Font = Theme.Body;
        FlatStyle = FlatStyle.Flat;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Enabled) return;
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding;
        int width = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, flags).Width;
        var text = new Rectangle(Width - width - LogicalToDeviceUnits(2), 0, width + LogicalToDeviceUnits(2), Height);
        using var bg = new SolidBrush(BackColor);
        e.Graphics.FillRectangle(bg, text);
        TextRenderer.DrawText(e.Graphics, Text, Font, text, Theme.Muted, flags);
    }
}

/// <summary>Simple level meter (mic input).</summary>
sealed class MeterBar : Control
{
    int level;
    public int Value { get => level; set { var v = Math.Clamp(value, 0, 100); if (v != level) { level = v; Invalidate(); } } }

    public MeterBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Height = 8;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Parent?.BackColor ?? Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var track = Theme.Rounded(r, 3)) using (var b = new SolidBrush(Theme.Field)) g.FillPath(b, track);
        float w = (Width - 1) * level / 100f;
        if (w >= 6)
            using (var bar = Theme.Rounded(new RectangleF(0, 0, w, Height - 1), 3))
            using (var b = new LinearGradientBrush(r, Theme.Good, Theme.EmberHi, LinearGradientMode.Horizontal))
                g.FillPath(b, bar);
    }
}

/// <summary>Banner: volcanic glow behind the Red Mountain emblem and the title.</summary>
sealed class HeaderPanel : Panel
{
    readonly Image? emblem;
    public string Subtitle { get; set; } = "LAUNCHER";

    public HeaderPanel(Image? emblem)
    {
        this.emblem = emblem;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var rect = ClientRectangle;
        using (var sky = new LinearGradientBrush(rect, Color.FromArgb(58, 18, 10), Theme.Bg, LinearGradientMode.Vertical))
            g.FillRectangle(sky, rect);

        int size = (int)(Height * 0.68);
        var emblemRect = new Rectangle((int)(Height * 0.17), (Height - size) / 2, size, size);
        // Ember glow behind the emblem.
        using (var glowPath = new GraphicsPath())
        {
            var glowRect = Rectangle.Inflate(emblemRect, size / 2, size / 2);
            glowPath.AddEllipse(glowRect);
            using var glow = new PathGradientBrush(glowPath)
            {
                CenterColor = Color.FromArgb(110, 214, 92, 38),
                SurroundColors = new[] { Color.FromArgb(0, 214, 92, 38) }
            };
            g.FillEllipse(glow, glowRect);
        }
        if (emblem != null) g.DrawImage(emblem, emblemRect);

        float x = emblemRect.Right + Height * 0.14f;
        var titleSize = TextRenderer.MeasureText(g, "Morrowind Together", Theme.Title);
        float titleY = Height / 2f - titleSize.Height + 4;
        TextRenderer.DrawText(g, "Morrowind Together", Theme.Title, new Point((int)x, (int)titleY), Theme.Gold, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, SpacedOut(Subtitle), Theme.Caption, new Point((int)x + 2, (int)(titleY + titleSize.Height + 4)), Theme.Muted, TextFormatFlags.NoPadding);

        using var line = new LinearGradientBrush(new Rectangle(0, Height - 2, Width, 2), Theme.GoldDim, Color.FromArgb(0, Theme.GoldDim), LinearGradientMode.Horizontal);
        g.FillRectangle(line, 0, Height - 2, Width, 1);
    }

    static string SpacedOut(string s) => string.Join(" ", s.ToCharArray());
}

/// <summary>Rounded card with a thin gold edge; put content inside with Theme.Panel backgrounds.</summary>
sealed class CardPanel : Panel
{
    public CardPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
        Padding = new Padding(16, 14, 16, 14);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Parent?.BackColor ?? Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
        var r = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using var path = Theme.Rounded(r, 10);
        using (var fill = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Color.FromArgb(38, 29, 23), Theme.Panel, LinearGradientMode.Vertical))
            g.FillPath(fill, path);
        using (var pen = new Pen(Color.FromArgb(90, Theme.GoldDim), 1f)) g.DrawPath(pen, path);
    }
}

/// <summary>Small shield drawn next to staff names: blue = moderator, orange = admin, gold = owner.</summary>
static class StaffBadge
{
    public const int Width = 14;

    public static Color ColorOf(int rank) => rank >= 3 ? Color.FromArgb(242, 193, 78) : rank == 2 ? Color.FromArgb(255, 140, 66) : Color.FromArgb(111, 168, 220);
    public static string NameOf(int rank) => rank >= 3 ? "Owner" : rank == 2 ? "Admin" : rank == 1 ? "Moderator" : "";

    /// <summary>Draws the shield with its left edge at x, centred on cy. Does nothing for rank 0.</summary>
    public static void Draw(Graphics g, float x, float cy, int rank)
    {
        if (rank <= 0) return;
        float w = 12, h = 14, top = cy - h / 2;
        using var path = new GraphicsPath();
        path.AddLine(x, top + 2, x + w / 2, top);
        path.AddLine(x + w / 2, top, x + w, top + 2);
        path.AddLine(x + w, top + 2, x + w, top + h * 0.5f);
        path.AddBezier(x + w, top + h * 0.5f, x + w, top + h * 0.8f, x + w * 0.75f, top + h * 0.9f, x + w / 2, top + h);
        path.AddBezier(x + w / 2, top + h, x + w * 0.25f, top + h * 0.9f, x, top + h * 0.8f, x, top + h * 0.5f);
        path.CloseFigure();
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(ColorOf(rank))) g.FillPath(fill, path);
        using (var pen = new Pen(Color.FromArgb(120, 0, 0, 0))) g.DrawPath(pen, path);
        // A notch in the middle: one bar for mods, two for admins, a star-ish dot for the owner.
        using var mark = new SolidBrush(Color.FromArgb(200, 20, 16, 12));
        if (rank >= 3) g.FillEllipse(mark, x + w / 2 - 2.5f, top + h * 0.38f, 5, 5);
        else if (rank == 2) { g.FillRectangle(mark, x + 3, top + h * 0.32f, w - 6, 2); g.FillRectangle(mark, x + 3, top + h * 0.56f, w - 6, 2); }
        else g.FillRectangle(mark, x + 3, top + h * 0.44f, w - 6, 2);
        g.SmoothingMode = old;
    }
}

/// <summary>Names drawn as rounded pills (green dot = in voice chat, shield = staff).</summary>
sealed class PlayerChips : Control
{
    List<(string Name, bool Voice, int Rank)> players = new();
    public string EmptyText { get; set; } = "";

    public PlayerChips()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
    }

    public void SetPlayers(IEnumerable<(string Name, bool Voice, int Rank)> list)
    {
        var l = list.ToList();
        if (l.SequenceEqual(players)) return;
        players = l;
        Invalidate();
    }

    public void SetEmpty(string text) { players = new(); EmptyText = text; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Parent?.BackColor ?? Theme.Panel)) g.FillRectangle(bg, ClientRectangle);
        if (players.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Font, new Point(0, 4), Theme.Muted, TextFormatFlags.NoPadding);
            return;
        }
        int x = 0, y = 0, h = 28, gap = 8;
        foreach (var (name, voice, rank) in players)
        {
            var size = TextRenderer.MeasureText(g, name, Font, Size.Empty, TextFormatFlags.NoPadding);
            int badge = rank > 0 ? StaffBadge.Width + 4 : 0;
            int w = size.Width + 34 + badge;
            if (x > 0 && x + w > Width) { x = 0; y += h + gap; }
            if (y + h > Height) break;
            using (var path = Theme.Rounded(new RectangleF(x, y, w, h), h / 2f))
            {
                using var fill = new SolidBrush(Theme.Field);
                g.FillPath(fill, path);
                using var pen = new Pen(Color.FromArgb(110, Theme.GoldDim));
                g.DrawPath(pen, path);
            }
            using (var dot = new SolidBrush(voice ? Theme.Good : Theme.Muted)) g.FillEllipse(dot, x + 11, y + h / 2f - 4, 8, 8);
            StaffBadge.Draw(g, x + 25, y + h / 2f, rank);
            TextRenderer.DrawText(g, name, Font, new Point(x + 25 + badge, y + (h - size.Height) / 2), Theme.Text, TextFormatFlags.NoPadding);
            x += w + gap;
        }
    }
}

/// <summary>Formats plain news.txt text: first line = title, ALL CAPS lines = headings,
/// "/command  description" lines = gold command + muted description.</summary>
static class NewsFormatter
{
    static readonly Font TitleFont = new(Theme.Title.FontFamily, 15f, FontStyle.Bold);
    static readonly Font Heading = new("Segoe UI", 9f, FontStyle.Bold);
    static readonly Font Command = new("Segoe UI Semibold", 10f);
    static readonly Font Body = new("Segoe UI", 10f);

    public static void Render(RichTextBox box, string text)
    {
        box.SuspendLayout();
        box.Clear();
        bool first = true;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (first && line.Length == 0) continue;
            if (first) { Add(box, line + "\n", TitleFont, Theme.Gold); first = false; continue; }
            if (line.Length == 0) { Add(box, "\n", Body, Theme.Text); continue; }
            bool caps = line.Any(char.IsLetter) && !line.Any(char.IsLower) && line.Length >= 3;
            if (caps) { Add(box, SpacedCaps(line) + "\n", Heading, Theme.GoldDim); continue; }
            if (line.StartsWith('/') || line.StartsWith('(') || line.StartsWith('!'))
            {
                int split = line.IndexOf("  ", StringComparison.Ordinal);
                if (split > 0)
                {
                    Add(box, line[..split], Command, Theme.Gold);
                    Add(box, "   " + line[split..].Trim() + "\n", Body, Theme.Muted);
                }
                else Add(box, line + "\n", Command, Theme.Gold);
                continue;
            }
            Add(box, line + "\n", Body, Theme.Text);
        }
        box.SelectionStart = 0;
        box.ScrollToCaret();
        box.ResumeLayout();
    }

    static string SpacedCaps(string s) => string.Join(" ", s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => string.Join(" ", w.ToCharArray())));

    static void Add(RichTextBox box, string text, Font font, Color color)
    {
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionFont = font;
        box.SelectionColor = color;
        box.AppendText(text);
    }
}

/// <summary>Dark Windows scrollbars for text boxes and lists (Windows 10 1809+; ignored elsewhere).</summary>
static class DarkScroll
{
    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hWnd, string? appName, string? idList);

    public static void Apply(Control c)
    {
        void Set() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
        c.HandleCreated += (_, _) => Set();
        if (c.IsHandleCreated) Set();
    }
}
