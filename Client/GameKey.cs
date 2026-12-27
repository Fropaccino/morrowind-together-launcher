using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace TesVoice;

/// <summary>
/// A key for something that only our build of the game has. The game itself keeps it, with its other keys, in
/// input_tes3mp.xml next to openmw.cfg, and it can also be changed in the game (Options > Controls). So the launcher
/// reads and writes that file instead of keeping a key of its own. The game writes the file when it closes, so a change
/// has to wait until then.
/// </summary>
public sealed class GameKey
{
    // The numbers are the ones in the game's actions.hpp.
    public static readonly GameKey PartyPing = new(FirstOwnAction, "party ping key");
    public static readonly GameKey QuestMenu = new(52, "quest menu key");

    const int FirstOwnAction = 50; // numbers from here on are the multiplayer actions
    public const int NoKey = 0;  // nothing set
    public const int Other = -1; // something that isn't a key or a mouse button, like the mouse wheel

    readonly int action;
    public string Name { get; }

    GameKey(int action, string name) { this.action = action; Name = name; }

    // What each action uses when the file doesn't say: scancode, or minus the mouse button.
    static readonly Dictionary<int, int> Defaults = new()
    {
        [0] = 41, [2] = 69, [3] = -3, [4] = 53, [5] = 4, [6] = 7, [7] = 26, [8] = 22, [9] = 44, [10] = -1, [11] = 8, [12] = 20, [13] = 23, [14] = 13,
        [17] = 225, [18] = 45, [19] = 46, [20] = 47, [21] = 48, [23] = 57, [24] = 224, [25] = 62, [26] = 66, [28] = 9, [29] = 21, [30] = 43,
        [31] = 30, [32] = 31, [33] = 32, [34] = 33, [35] = 34, [36] = 35, [37] = 36, [38] = 37, [39] = 38, [40] = 39, [41] = 58, [42] = 68, [43] = 67,
        [50] = 10, [51] = 5, [52] = 15
    };

    static readonly Dictionary<int, string> ActionNames = new()
    {
        [0] = "the game menu", [2] = "screenshots", [3] = "the inventory", [4] = "the console", [5] = "walking left", [6] = "walking right",
        [7] = "walking forward", [8] = "walking back", [9] = "activating things", [10] = "attacking", [11] = "jumping", [12] = "auto run",
        [13] = "resting", [14] = "the journal", [17] = "running", [18] = "the previous spell", [19] = "the next spell", [20] = "the previous weapon",
        [21] = "the next weapon", [23] = "always run", [24] = "sneaking", [25] = "quick save", [26] = "quick load", [28] = "drawing your weapon",
        [29] = "readying magic", [30] = "changing the view", [41] = "the quick key menu", [42] = "hiding the HUD", [43] = "the debug window",
        [44] = "looking around", [45] = "looking around", [50] = "party pings", [51] = "the emote wheel", [52] = "the quest menu"
    };

    // ---- The game's file ----

    /// <summary>The key as a Windows key code, or NoKey or Other. Its default when the game hasn't saved its keys yet.</summary>
    public int Read(string folder)
    {
        var bound = Bindings(OwnFile(folder));
        if (bound.TryGetValue(action, out var codes)) return ToWindows(codes[0]);
        // The game gives the action its default key when that's free.
        return bound.Any(b => b.Value.Contains(Defaults[action])) ? NoKey : ToWindows(Defaults[action]);
    }

    /// <summary>Why the game can't use this key for it, or null when it can.</summary>
    public string? Problem(string folder, int vk)
    {
        int code = ToGame(vk);
        if (code == 0) return "the game can't use it";
        if (code is 41 or 60 or 61 or 67 or 227 or 231) return "the game uses it"; // Escape, F3, F4, F10 and the Windows keys
        var bound = Bindings(Source(folder));
        if (bound.TryGetValue(action, out var now) && now.Contains(code)) return null; // it is that key already
        foreach (var (other, codes) in Defaults)
            if (!bound.ContainsKey(other)) bound[other] = new() { codes };
        foreach (var (other, codes) in bound)
            if (other != action && codes.Contains(code))
                return "it's for " + ActionNames.GetValueOrDefault(other, other is >= 31 and <= 40 ? "a quick key" : "something else");
        return null;
    }

    /// <summary>Puts the key in the game's file. Only while the game is closed: see GameIsOpen.</summary>
    public void Write(string folder, int vk)
    {
        int code = ToGame(vk);
        if (code == 0) return;
        var source = Source(folder);
        XDocument doc;
        if (source == null) doc = new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("Controller"));
        else
        {
            doc = XDocument.Load(source);
            // The game's first start does the same: newer versions of OpenMW use these numbers for something else.
            if (source != OwnFile(folder)) doc.Root!.Elements("Control").Where(c => ActionOf(c) >= FirstOwnAction).Remove();
        }

        var control = doc.Root!.Elements("Control").FirstOrDefault(c => ActionOf(c) == action);
        if (control == null)
        {
            control = new XElement("Control", new XAttribute("name", action), new XAttribute("autoChangeDirectionOnLimitsAfterStop", "false"),
                new XAttribute("autoReverseToInitialValue", "true"), new XAttribute("initialValue", "0"), new XAttribute("stepSize", "MAX"),
                new XAttribute("stepsPerSeconds", "MAX"),
                new XElement("Channel", new XAttribute("number", action), new XAttribute("direction", "DIRECT"), new XAttribute("percentage", "1")));
            doc.Root.Add(control);
        }
        control.Elements().Where(e => e.Name.LocalName is "KeyBinder" or "MouseButtonBinder" or "MouseWheelBinder").Remove(); // a controller button stays
        control.AddFirst(code > 0
            ? new XElement("KeyBinder", new XAttribute("key", code), new XAttribute("direction", "INCREASE"))
            : new XElement("MouseButtonBinder", new XAttribute("button", code == -2 ? "MIDDLE" : (-code).ToString()), new XAttribute("direction", "INCREASE")));

        Directory.CreateDirectory(folder);
        var temp = OwnFile(folder) + ".new";
        var options = new System.Xml.XmlWriterSettings { Indent = true, IndentChars = "\t", Encoding = new UTF8Encoding(false) };
        using (var writer = System.Xml.XmlWriter.Create(temp, options)) doc.Save(writer);
        try { File.Move(temp, OwnFile(folder), overwrite: true); }
        catch { File.Delete(temp); throw; }
    }

    /// <summary>Is a game running that will write its keys when it closes?</summary>
    public static bool GameIsOpen()
    {
        var games = Process.GetProcessesByName("tes3mp");
        foreach (var game in games) game.Dispose();
        return games.Length > 0;
    }

    static string OwnFile(string folder) => Path.Combine(folder, "input_tes3mp.xml");

    // The first time, the game starts with the keys from the file that it shares with OpenMW.
    static string? Source(string folder) =>
        new[] { OwnFile(folder), Path.Combine(folder, "input_v3.xml") }.FirstOrDefault(File.Exists);

    static int ActionOf(XElement control) => (int?)control.Element("Channel")?.Attribute("number") ?? -1;

    // Action -> what it's bound to: scancodes, minus the mouse button, or int.MaxValue for the mouse wheel.
    static Dictionary<int, List<int>> Bindings(string? file)
    {
        var result = new Dictionary<int, List<int>>();
        if (file == null || !File.Exists(file)) return result;
        bool shared = !file.EndsWith("input_tes3mp.xml", StringComparison.OrdinalIgnoreCase);
        try
        {
            foreach (var control in XDocument.Load(file).Root!.Elements("Control"))
            {
                int action = ActionOf(control);
                if (shared && action >= FirstOwnAction) continue;
                var codes = new List<int>();
                foreach (var e in control.Elements())
                {
                    if (e.Name == "KeyBinder") codes.Add((int)e.Attribute("key")!);
                    else if (e.Name == "MouseWheelBinder") codes.Add(int.MaxValue);
                    else if (e.Name == "MouseButtonBinder")
                        codes.Add((string?)e.Attribute("button") switch { "LEFT" => -1, "MIDDLE" => -2, "RIGHT" => -3, var n => -int.Parse(n!) });
                }
                if (codes.Count > 0) result[action] = codes;
            }
        }
        catch { } // being written, or damaged: the game falls back to its own keys too
        return result;
    }

    // ---- Windows key codes and the game's (SDL scancodes, which name a place on the keyboard) ----

    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);

    // Keys that are the same on every keyboard.
    static readonly (int Vk, int Scancode)[] Fixed = MakeFixed().ToArray();
    static IEnumerable<(int, int)> MakeFixed()
    {
        yield return (0x04, -2); yield return (0x05, -4); yield return (0x06, -5); // mouse; -1 and -3 are attack and inventory
        yield return (0x01, -1); yield return (0x02, -3);
        yield return (0x0D, 40); yield return (0x1B, 41); yield return (0x08, 42); yield return (0x09, 43); yield return (0x20, 44); yield return (0x14, 57);
        for (int i = 0; i < 12; i++) yield return (0x70 + i, 58 + i);   // F1 to F12
        for (int i = 0; i < 12; i++) yield return (0x7C + i, 104 + i);  // F13 to F24
        yield return (0x2C, 70); yield return (0x91, 71); yield return (0x13, 72); yield return (0x2D, 73); yield return (0x24, 74); yield return (0x21, 75);
        yield return (0x2E, 76); yield return (0x23, 77); yield return (0x22, 78); yield return (0x27, 79); yield return (0x25, 80); yield return (0x28, 81); yield return (0x26, 82);
        yield return (0x90, 83); yield return (0x6F, 84); yield return (0x6A, 85); yield return (0x6D, 86); yield return (0x6B, 87);
        for (int i = 1; i <= 9; i++) yield return (0x60 + i, 88 + i);   // number pad 1 to 9
        yield return (0x60, 98); yield return (0x6E, 99); yield return (0x5D, 101);
        yield return (0xA2, 224); yield return (0xA0, 225); yield return (0xA4, 226); yield return (0x5B, 227);
        yield return (0xA3, 228); yield return (0xA1, 229); yield return (0xA5, 230); yield return (0x5C, 231);
    }

    // Letters, digits and signs move with the keyboard layout: keyboard scan code (set 1) -> SDL scancode.
    static readonly Dictionary<int, int> Places = MakePlaces();
    static Dictionary<int, int> MakePlaces()
    {
        var places = new Dictionary<int, int> { [0x2B] = 49, [0x56] = 100 };
        void Row(int first, params int[] codes) { for (int i = 0; i < codes.Length; i++) places[first + i] = codes[i]; }
        int[] Letters(string s) => s.Select(c => c - 'A' + 4).ToArray();
        Row(0x02, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 45, 46);
        Row(0x10, Letters("QWERTYUIOP")); Row(0x1A, 47, 48);
        Row(0x1E, Letters("ASDFGHJKL")); Row(0x27, 51, 52, 53);
        Row(0x2C, Letters("ZXCVBNM")); Row(0x33, 54, 55, 56);
        return places;
    }

    static int ToGame(int vk)
    {
        foreach (var f in Fixed) if (f.Vk == vk) return f.Scancode;
        bool moves = vk is >= 0x30 and <= 0x5A or >= 0xBA and <= 0xE2;
        return moves && Places.TryGetValue((int)MapVirtualKey((uint)vk, 0), out var code) ? code : 0;
    }

    static int ToWindows(int code)
    {
        foreach (var f in Fixed) if (f.Scancode == code) return f.Vk;
        foreach (var (place, scancode) in Places)
            if (scancode == code) return MapVirtualKey((uint)place, 1) is var vk and not 0 ? (int)vk : Other;
        return Other;
    }
}
