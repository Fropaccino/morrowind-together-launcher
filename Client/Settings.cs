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
    public int RangeKey { get; set; } = 0x06; // Mouse button 5 (XButton2): cycles whisper / normal / shout
    public int VoiceRange { get; set; } = Protocol.RangeNormal;
    public string DownloadWatchFolder { get; set; } = ""; // Get mods: watched instead of Downloads when set
    public Dictionary<string, string> CrcCache { get; set; } = new();

    /// <summary>The server a fresh install points at: set with -p:DefaultServerHost=... when building, blank otherwise.</summary>
    static string BuiltInServerHost => typeof(Settings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "DefaultServerHost")?.Value ?? "";

    static string PathOnDisk => Path.Combine(AppContext.BaseDirectory, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Settings Load()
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
