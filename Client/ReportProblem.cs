using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace TesVoice;

/// <summary>"Report a problem": a text for the staff, with the log of the last game when there is one.</summary>
static class ReportProblem
{
    const int KeepStart = 512 * 1024, KeepEnd = 4 * 1024 * 1024;   // a long session's log: the start (setup) and the end

    /// <summary>The newest log the game wrote, or null.</summary>
    public static FileInfo? NewestLog()
    {
        try
        {
            var dir = new DirectoryInfo(NameTyper.LogDir);
            return dir.Exists ? dir.GetFiles("tes3mp-client-*.log").OrderByDescending(f => f.CreationTime).FirstOrDefault() : null;
        }
        catch { return null; }
    }

    /// <summary>The log as it is sent: gzip, without addresses and without the name of the Windows account.</summary>
    public static byte[] Pack(FileInfo log)
    {
        var text = new StringBuilder();
        text.AppendLine($"Launcher {LauncherUpdater.Current}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {log.Name}, game started {log.CreationTime:yyyy-MM-dd HH:mm}");
        text.AppendLine();
        using (var fs = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long length = fs.Length;
            if (length <= KeepStart + KeepEnd) text.Append(Read(fs, length));
            else
            {
                text.Append(Read(fs, KeepStart));
                text.AppendLine().AppendLine($"... {(length - KeepStart - KeepEnd) / 1024} KB left out ...");
                fs.Seek(length - KeepEnd, SeekOrigin.Begin);
                text.Append(Read(fs, KeepEnd));
            }
        }
        var clean = Regex.Replace(text.ToString(), @"\b\d{1,3}(\.\d{1,3}){3}\b", "(address)");
        clean = Regex.Replace(clean, @"([A-Za-z]:[\\/]Users[\\/])[^\\/\r\n""]+", "$1(name)", RegexOptions.IgnoreCase);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal)) gz.Write(Encoding.UTF8.GetBytes(clean));
        return ms.ToArray();
    }

    static string Read(Stream s, long count)
    {
        var buffer = new byte[count];
        int n = s.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, n);
    }

    /// <summary>Shows the window. True once the report was sent.</summary>
    public static bool Show(Form owner, string? character, Func<string, byte[]?, Task<string?>> send)
    {
        using var dlg = new Form
        {
            Text = "Report a problem", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18), Icon = owner.Icon, ShowInTaskbar = false, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.Body,
            AutoScaleDimensions = new SizeF(96f, 96f), AutoScaleMode = AutoScaleMode.Dpi
        };
        var title = Theme.Label("What went wrong?", Theme.Title, Theme.Gold);
        title.Font = new Font(Theme.Title.FontFamily, 15f, FontStyle.Bold);
        var info = Theme.Label("This goes to the server's staff" + (string.IsNullOrEmpty(character) ? "." : $", from {character}.") +
            " Say where you were and what you were doing.", Theme.Body, Theme.Muted);
        info.MaximumSize = new Size(440, 0);
        info.Margin = new Padding(0, 6, 0, 10);
        var box = new TextBox { Multiline = true, AcceptsReturn = true, Width = 440, Height = 130, MaxLength = 1500, ScrollBars = ScrollBars.Vertical };
        Theme.StyleInput(box);
        var log = NewestLog();
        var withLog = new CheckBox
        {
            Text = log == null ? "No game log found on this PC" : $"Send the log of my last game ({log.CreationTime:MMM d, h:mm tt})",
            Checked = log != null, Enabled = log != null, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 10, 0, 0)
        };
        var note = Theme.Label("The log is what the game wrote down while it ran: places, errors and mods. It helps to find crashes.", Theme.Body, Theme.Muted);
        note.MaximumSize = new Size(440, 0);
        note.Margin = new Padding(0, 4, 0, 0);
        var error = Theme.Label("", Theme.Body, Theme.Bad);
        error.MaximumSize = new Size(440, 0);
        error.Margin = new Padding(0, 8, 0, 0);
        var ok = new ThemedButton { Text = "Send", Width = 120, Height = 32, Primary = true, Enabled = false };
        var cancel = new ThemedButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 32 };
        box.TextChanged += (_, _) => ok.Enabled = box.Text.Trim().Length > 0;
        ok.Click += async (_, _) =>
        {
            ok.Enabled = false; ok.Text = "Sending..."; error.Text = "";
            string? problem;
            try
            {
                var packed = withLog.Checked && log != null ? await Task.Run(() => Pack(log)) : null;
                problem = await send(box.Text.Trim(), packed);
            }
            catch (Exception ex) { problem = "Couldn't read the game log: " + ex.Message + ". Untick it to send only your text."; }
            if (dlg.IsDisposed) return;
            if (problem == null) { dlg.DialogResult = DialogResult.OK; return; }
            error.Text = problem;
            ok.Text = "Send"; ok.Enabled = true;
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, BackColor = Theme.Bg, Location = new Point(18, 14) };
        layout.Controls.AddRange(new Control[] { title, info, box, withLog, note, error, buttons });
        dlg.Controls.Add(layout);
        dlg.CancelButton = cancel;
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }
}
