using System.Diagnostics;
using System.Text.Json;

namespace TesVoice;

/// <summary>
/// Updates the launcher. The server only says which launcher it expects (a SHA-256, used as a hint to look for
/// an update). When the server can't be reached the launcher looks on GitHub by itself, because the server may
/// have moved to an address that only a newer launcher knows. The new exe itself always comes from this repository's GitHub releases over HTTPS, never from
/// the game server: it's downloaded next to this exe, checked, swapped in (a running exe can be renamed on
/// Windows) and started.
/// </summary>
public static class LauncherUpdater
{
    public static Version Current => typeof(LauncherUpdater).Assembly.GetName().Version ?? new Version(0, 0);

    static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Morrowind Together Launcher.exe");

    /// <summary>Remove the previous exe left behind by an update.</summary>
    public static void CleanUp()
    {
        var old = ExePath + ".old";
        for (int i = 0; i < 10 && File.Exists(old); i++)
        {
            try { File.Delete(old); } catch { Thread.Sleep(300); }
        }
    }

    static string? ownHash;
    /// <summary>SHA-256 of this exe; the server compares it with the launcher it hands out.</summary>
    public static string OwnHash
    {
        get
        {
            if (ownHash != null) return ownHash;
            try { using var f = File.OpenRead(ExePath); ownHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)); }
            catch { ownHash = ""; }
            return ownHash;
        }
    }

    const string Releases = "https://github.com/Fropaccino/morrowind-together-launcher/releases/";
    public const string DownloadPage = Releases + "latest";
    const string AssetName = "Morrowind.Together.Launcher.exe"; // GitHub turns spaces into dots

    /// <summary>launcher.json, attached to every release next to the exe.</summary>
    sealed record Release(string Version, string Sha256);

    public enum Result { Restarting, AlreadyNewest, Failed }

    /// <summary>The server expects another launcher than this one.</summary>
    public static bool NeedsUpdate(string? serverHash) =>
        !string.IsNullOrEmpty(serverHash) && !string.IsNullOrEmpty(OwnHash) && !string.Equals(serverHash, OwnHash, StringComparison.OrdinalIgnoreCase);

    static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    static async Task<Release?> NewestRelease(HttpClient http)
    {
        using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        return JsonSerializer.Deserialize<Release>(await http.GetStringAsync(Releases + "latest/download/launcher.json", quick.Token), JsonOpts);
    }

    /// <summary>Is there a higher version on GitHub? For when the server can't be asked.</summary>
    public static async Task<bool> NewerOnGitHub()
    {
        try
        {
            using var http = GameInstaller.NewHttp();
            var release = await NewestRelease(http);
            return release != null && Version.TryParse(release.Version, out var version) && version.Build >= 0 &&
                version > new Version(Current.Major, Current.Minor, Current.Build);
        }
        catch { return false; }
    }

    /// <summary>Downloads the newest release from GitHub, checks it and starts it. Error is a message for the player.</summary>
    public static async Task<(Result Result, string Error)> Update(Action<int> progress)
    {
        var exe = ExePath;
        var download = exe + ".download";
        try
        {
            using var http = GameInstaller.NewHttp();
            var release = await NewestRelease(http);
            if (release == null || !Version.TryParse(release.Version, out var version) || version.Build < 0 || release.Sha256?.Length != 64)
                return (Result.Failed, "Couldn't update the launcher: the release on GitHub is incomplete.");

            // Never go back to an older launcher, whatever the server asks for.
            var current = new Version(Current.Major, Current.Minor, Current.Build);
            if (version < current || string.Equals(release.Sha256, OwnHash, StringComparison.OrdinalIgnoreCase))
                return (Result.AlreadyNewest, "");

            await GameInstaller.Download(http, $"{Releases}download/v{version}/{AssetName}", release.Sha256, download, progress, CancellationToken.None);
            File.Move(exe, exe + ".old", true);
            try { File.Move(download, exe, true); }
            catch { File.Move(exe + ".old", exe, true); throw; }
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory });
            return (Result.Restarting, "");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(download)) File.Delete(download); } catch { }
            return (Result.Failed, ex switch
            {
                GameInstaller.InstallException => ex.Message,
                HttpRequestException or OperationCanceledException => "Couldn't reach GitHub to update the launcher.",
                _ => "Couldn't update the launcher: " + ex.Message
            });
        }
    }
}
