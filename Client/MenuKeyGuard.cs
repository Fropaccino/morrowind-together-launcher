using System.Runtime.InteropServices;

namespace TesVoice;

/// <summary>
/// The player menu opens with a letter key (H, unless the player picks another), so the launcher has to know when the player is typing. The game can't
/// tell it, but it can be seen from outside: a menu is open when the game shows the mouse cursor, and the chat line is
/// open from the chat key until Enter, Escape or a click.
/// </summary>
public sealed class MenuKeyGuard
{
    const int LeftButton = 0x01, RightButton = 0x02, Enter = 0x0D, Escape = 0x1B;

    readonly HashSet<int> down = new();
    bool wasInFront;

    public int ChatKey { get; set; } = 'Y';
    public bool ChatOpen { get; private set; }

    /// <summary>A new game starts with the chat line closed.</summary>
    public void Reset() { ChatOpen = false; wasInFront = false; down.Clear(); }

    /// <summary>
    /// Call on every tick. True when menuKey was just pressed while playing, so not in chat or a menu.
    /// keyState gives what GetAsyncKeyState does: the low bit catches a tap that fell between two ticks.
    /// </summary>
    public bool Pressed(int menuKey, bool gameInFront, bool cursorVisible, Func<int, int> keyState)
    {
        // Read every key each time, so that nothing pressed in another window counts later.
        bool chat = Edge(ChatKey, keyState), enter = Edge(Enter, keyState), escape = Edge(Escape, keyState);
        bool click = Edge(LeftButton, keyState) | Edge(RightButton, keyState);
        bool menu = Edge(menuKey, keyState);
        bool settled = gameInFront && wasInFront; // the click that brings the game to the front doesn't reach it
        wasInFront = gameInFront;
        if (!settled) return false;

        if (enter || escape || click) ChatOpen = false;
        else if (chat && !cursorVisible) ChatOpen = true; // the chat key does nothing while a menu is open
        return menu && !ChatOpen && !cursorVisible;
    }

    bool Edge(int vk, Func<int, int> keyState)
    {
        int state = keyState(vk);
        bool now = (state & 0x8000) != 0, before = !down.Add(vk);
        if (!now) down.Remove(vk);
        return !before && (now || (state & 1) != 0);
    }

    // ---- What Windows shows ----

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern bool GetClipCursor(out Rect rect);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

    /// <summary>
    /// Does the game show the mouse cursor? While playing it hides the cursor and holds it in a spot of a few pixels.
    /// </summary>
    public static bool IsCursorVisible()
    {
        if (GetClipCursor(out var clip) && clip.Right - clip.Left <= 4 && clip.Bottom - clip.Top <= 4) return false;
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref info) && (info.Flags & 1) != 0 && info.Cursor != IntPtr.Zero;
    }

    /// <summary>The game's chat key: keySay in the player's tes3mp-client.cfg, or else in the game folder's defaults.</summary>
    public static int ReadChatKey(string gameFolder, string userConfigFolder)
    {
        foreach (var path in new[] { Path.Combine(userConfigFolder, "tes3mp-client.cfg"), Path.Combine(gameFolder, "tes3mp-client-default.cfg") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                foreach (var line in File.ReadLines(path))
                {
                    var parts = line.Split('=', 2);
                    if (parts.Length == 2 && parts[0].Trim() == "keySay" && KeyFromName(parts[1].Trim()) is int vk) return vk;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return KeyFromName("Y") ?? 'Y';
    }

    // The config names a place on a US keyboard, so ask Windows which key is there on this one (Y and Z swap in German).
    static int? KeyFromName(string name)
    {
        name = name.ToUpperInvariant();
        if (name.Length > 1 && name[0] == 'F' && int.TryParse(name[1..], out var n) && n is >= 1 and <= 12) return 0x6F + n;
        if (name.Length != 1) return null;
        foreach (var (first, row) in new[] { (0x02, "1234567890-="), (0x10, "QWERTYUIOP[]"), (0x1E, "ASDFGHJKL;'`"), (0x2B, "\\ZXCVBNM,./") })
        {
            int i = row.IndexOf(name[0]);
            if (i >= 0 && MapVirtualKey((uint)(first + i), 1) is var vk and not 0) return (int)vk;
        }
        return null;
    }
}
