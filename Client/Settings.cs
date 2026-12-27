using System.Reflection;
using System.Text.Json;

namespace TesVoice;

public class Settings
{
    public string ServerHost { get; set; } = BuiltInServerHost;
    public int GamePort { get; set; } = 25565;
    public int VoicePort { get; set; } = Protocol.DefaultVoicePort;
    public int AuthPort { get; set; } = 25567;
    public string AuthToken { get; set; } = "";
    public string DiscordName { get; set; } = "";
    public string GamePassword { get; set; } = "";
    public string CharacterName { get; set; } = "";
    public bool PendingNewCharacter { get; set; }
    public string Tes3mpFolder { get; set; } = "";
    public int MicDevice { get; set; } = 0;
    public int PushToTalkKey { get; set; } = 0x05; // Mouse button 4 (XButton1)
    public int VolumePercent { get; set; } = 100;
    public bool VoiceEffects { get; set; } = true; // echo in caves, muffled through walls and under water
    public int RangeKey { get; set; } = 0x06; // Mouse button 5 (XButton2): cycles whisper / normal / shout
    public int PlayerMenuKey { get; set; } = 0x48; // H: opens the player menu in game
    public int NewPingKey { get; set; } // picked while the game was open: goes into the game's own file once it's closed (see GameKey)
    public int NewQuestKey { get; set; } // the same for the quest menu
    public int VoiceRange { get; set; } = Protocol.RangeNormal;
    public bool DiscordProfile { get; set; } = true; // show on the player's Discord profile where they are in the game
    public string DownloadWatchFolder { get; set; } = ""; // Get mods: watched instead of Downloads when set
    public Dictionary<string, string> CrcCache { get; set; } = new();

    /// <summary>Servers this launcher has connected to: "host:port" and the SHA-256 of their public key.</summary>
    public Dictionary<string, string> ServerPins { get; set; } = new();

    /// <summary>
    /// Is this the server we know? The built-in server must have the key set with -p:DefaultServerPin=... when
    /// building. Any other address is remembered the first time, and must have the same key from then on.
    /// </summary>
    public bool CheckPin(string host, int port, string pin)
    {
        var builtIn = BuildValue("DefaultServerPin");
        if (builtIn != "")
        {
            if (pin.Equals(builtIn, StringComparison.OrdinalIgnoreCase)) return true;
            if (host.Equals(BuiltInServerHost, StringComparison.OrdinalIgnoreCase)) return false;
        }
        var key = $"{host.ToLowerInvariant()}:{port}";
        if (ServerPins.TryGetValue(key, out var known)) return pin.Equals(known, StringComparison.OrdinalIgnoreCase);
        ServerPins = new(ServerPins) { [key] = pin }; // a new dictionary: this runs on a network thread
        return true;
    }

    /// <summary>The server a fresh install points at: set with -p:DefaultServerHost=... when building, blank otherwise.</summary>
    static string BuiltInServerHost => BuildValue("DefaultServerHost");

    static string BuildValue(string key) => typeof(Settings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == key)?.Value ?? "";

    static string PathOnDisk => Path.Combine(AppContext.BaseDirectory, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    /// <summary>The built-in address this launcher last ran with, to notice when a new version has another one.</summary>
    public string LastBuiltInHost { get; set; } = "";

    /// <summary>
    /// The server moved to another address: use the new one, unless the player typed in a server of their own.
    /// The server's key stays the same, so CheckPin still makes sure that it is the same server.
    /// </summary>
    internal void FollowServer(string builtIn, string oldHosts)
    {
        if (builtIn == "") return;
        bool wasBuiltIn = LastBuiltInHost != "" && ServerHost.Trim().Equals(LastBuiltInHost, StringComparison.OrdinalIgnoreCase);
        bool wasOld = oldHosts.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(ServerHost.Trim(), StringComparer.OrdinalIgnoreCase);
        if (wasBuiltIn || wasOld || string.IsNullOrWhiteSpace(ServerHost)) ServerHost = builtIn;
        LastBuiltInHost = builtIn;
    }

    public static Settings Load()
    {
        var s = Read();
        s.FollowServer(BuiltInServerHost, BuildValue("OldServerHosts"));
        return s;
    }

    static Settings Read()
    {
        try
        {
            if (File.Exists(PathOnDisk))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathOnDisk)) ?? new Settings();
        }
        catch { }
        var s = new Settings();
        // If the app sits inside (or next to) a TES3MP install, find it automatically.
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd('\\', '/')) })
            if (dir != null && File.Exists(Path.Combine(dir, "tes3mp.exe"))) { s.Tes3mpFolder = dir; break; }
        return s;
    }

    public void Save() => File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(this, Opts));
}
