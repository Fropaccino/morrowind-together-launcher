using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TesVoice;

/// <summary>
/// The "Install game" logic: downloads the official TES3MP 0.8.1 and our occlusion culling build (which only
/// holds the client files that go over it), puts them in the folder the player picked, brings over the mods
/// of an earlier install and points OpenMW at the player's own copy of Morrowind.
/// </summary>
public static class GameInstaller
{
    const string StockUrl = "https://github.com/TES3MP/TES3MP/releases/download/tes3mp-0.8.1/tes3mp.Win64.release.0.8.1.zip";
    const string StockSha = "72d35d574689e698196855c80e27bf79a86a591c2a7d42dddd03de0c597e2bad";
    const string BuildRepo = "https://github.com/Fropaccino/tes3mp-occlusion/releases/";
    const string LatestBuildApi = "https://api.github.com/repos/Fropaccino/tes3mp-occlusion/releases/latest";

    // Used when GitHub's API can't be asked which build is the newest (it limits how often one address may ask).
    static readonly Build KnownBuild = new("build-5", BuildRepo + "download/build-5/TES3MP-0.8.1-occlusion-win64.zip",
        "22080eedec9ef8c742f134b3102a188940628f29b644ad37bcaf595cd8a15e2e");

    const string MarkerName = "launcher-install.json";
    const string StagingName = "_installing";
    public const string FolderName = "Morrowind Together";
    const long NeededBytes = 700L * 1024 * 1024; // both downloads plus the unpacked files

    public sealed record Build(string Tag, string Url, string? Sha256);
    sealed record Marker(string Build);

    /// <summary>A problem to show to the player as it is.</summary>
    public sealed class InstallException(string message) : Exception(message);

    public sealed record Options(string Target, string MorrowindData, string? OldInstall, bool OcclusionCulling, bool Reinstall);

    internal static HttpClient NewHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MorrowindTogetherLauncher", LauncherUpdater.Current.ToString()));
        return http;
    }

    // ---- Folders ----

    /// <summary>The build this launcher installed in the folder, "" for an unfinished install, null if it isn't one of ours.</summary>
    public static string? InstalledBuild(string folder)
    {
        try
        {
            var path = Path.Combine(folder, MarkerName);
            if (!File.Exists(path)) return null;
            var tag = JsonSerializer.Deserialize<Marker>(File.ReadAllText(path))?.Build ?? "";
            return File.Exists(Path.Combine(folder, "tes3mp.exe")) ? tag : "";
        }
        catch { return ""; }
    }

    static bool IsFree(string folder) =>
        !Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(folder).All(e => Path.GetFileName(e) == StagingName);

    /// <summary>
    /// Where the game goes for a picked folder: the folder itself when it's empty or already our install,
    /// otherwise a new "Morrowind Together" folder inside it, so other files are never mixed in.
    /// </summary>
    public static string ResolveTarget(string picked)
    {
        if (!Path.IsPathFullyQualified(picked)) throw new InstallException("Pick a folder to install to, for example C:\\Games\\" + FolderName + ".");
        picked = Path.GetFullPath(picked);
        if (InstalledBuild(picked) != null || (IsFree(picked) && Path.GetPathRoot(picked) != picked)) return picked;
        var inside = Path.Combine(picked, FolderName);
        if (InstalledBuild(inside) != null || IsFree(inside)) return inside;
        throw new InstallException($"{picked} already has other files in it. Pick an empty folder, or a new name.");
    }

    public static string DefaultTarget()
    {
        var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        return Path.Combine(string.IsNullOrEmpty(root) ? "C:\\" : root, "Games", FolderName);
    }

    /// <summary>The other TES3MP folder has mods that can be brought over.</summary>
    public static bool HasMods(string? folder)
    {
        try { return !string.IsNullOrWhiteSpace(folder) && ModFolders(folder).Any(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any(f => !f.EndsWith(".url", StringComparison.OrdinalIgnoreCase))); }
        catch { return false; }
    }

    // mods\_GetMods and mods\_BookartFix are the launcher's own and are made again when needed.
    static IEnumerable<string> ModFolders(string tes3mpFolder)
    {
        var mods = Path.Combine(tes3mpFolder, "mods");
        return Directory.Exists(mods) ? Directory.EnumerateDirectories(mods).Where(d => !Path.GetFileName(d).StartsWith('_')) : [];
    }

    static bool SameDir(string a, string b) =>
        Path.GetFullPath(a).TrimEnd('\\', '/').Equals(Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // ---- Install ----

    /// <summary>The newest build on GitHub, or the one this launcher knows about when GitHub can't say.</summary>
    public static async Task<Build> LatestBuild(CancellationToken ct)
    {
        try
        {
            using var http = NewHttp();
            http.Timeout = TimeSpan.FromSeconds(15);
            using var doc = JsonDocument.Parse(await http.GetStringAsync(LatestBuildApi, ct));
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!name.EndsWith("win64.zip", StringComparison.OrdinalIgnoreCase) || !url.StartsWith(BuildRepo, StringComparison.OrdinalIgnoreCase)) continue;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                return new(doc.RootElement.GetProperty("tag_name").GetString() ?? "", url,
                    digest?.StartsWith("sha256:") == true ? digest[7..] : null);
            }
        }
        catch when (!ct.IsCancellationRequested) { }
        return KnownBuild;
    }

    /// <summary>Does the whole install. Reports a line and a percentage; throws InstallException with a message for the player.</summary>
    public static async Task Install(Options o, Action<string, int> report, CancellationToken ct)
    {
        var target = o.Target;
        if (Process.GetProcessesByName("tes3mp").Length > 0) throw new InstallException("Close the game first, then try again.");
        report("Looking up the newest build...", 0);
        var build = await LatestBuild(ct);
        var installed = InstalledBuild(target);
        if (installed != build.Tag || o.Reinstall) await InstallFiles(target, build, installed, report, ct);

        if (o.OldInstall != null && !SameDir(o.OldInstall, target))
            await Task.Run(() => BringMods(o.OldInstall, target, s => report(s, 92), ct), ct);
        report("Setting up Morrowind...", 97);
        await Task.Run(() => SetUpMorrowind(target, o.MorrowindData), ct);

        try
        {
            var cfg = new GraphicsConfig(target);
            if (cfg.GetBool("Camera", "occlusion culling") != o.OcclusionCulling)
            {
                cfg.Set("Camera", "occlusion culling", o.OcclusionCulling);
                cfg.Save();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it can be changed in Graphics
        report("Done.", 100);
    }

    static async Task InstallFiles(string target, Build build, string? installed, Action<string, int> report, CancellationToken ct)
    {
        var staging = Path.Combine(target, StagingName);
        try
        {
            Directory.CreateDirectory(target);
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallException($"Windows didn't allow writing in {target}. Pick a folder outside Program Files, for example C:\\Games\\{FolderName}.");
        }
        CheckSpace(target, NeededBytes);
        try
        {
            using var http = NewHttp();
            var stockZip = Path.Combine(staging, "tes3mp.zip");
            var buildZip = Path.Combine(staging, "build.zip");
            await Download(http, StockUrl, StockSha, stockZip, p => report($"Downloading TES3MP 0.8.1... {p}%", p * 50 / 100), ct);
            await Download(http, build.Url, build.Sha256, buildZip, p => report($"Downloading the occlusion culling build ({build.Tag})... {p}%", 50 + p * 25 / 100), ct);

            var files = Path.Combine(staging, "files");
            report("Unpacking...", 76);
            await Task.Run(() => { Unpack(stockZip, files, ct); Unpack(buildZip, files, ct); }, ct); // our build goes over TES3MP's files
            if (!File.Exists(Path.Combine(files, "tes3mp.exe"))) throw new InstallException("The download doesn't have tes3mp.exe in it. Tell the staff on Discord.");

            report("Copying the game files...", 85);
            await Task.Run(() =>
            {
                // Marked as unfinished until every file is in place, so a stopped install can be run again.
                WriteMarker(target, "");
                foreach (var src in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(files, src);
                    var dest = Path.Combine(target, rel);
                    // Keep what someone changed in the server folder of an install that's only being updated.
                    if (installed != null && rel.StartsWith("server" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Move(src, dest, true);
                }
                WriteMarker(target, build.Tag);
            }, ct);
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch { }
            // Leave nothing behind when it was stopped before any file was put in place.
            try { if (!Directory.EnumerateFileSystemEntries(target).Any()) Directory.Delete(target); } catch { }
        }
    }

    static void WriteMarker(string target, string tag) =>
        File.WriteAllText(Path.Combine(target, MarkerName), JsonSerializer.Serialize(new Marker(tag)));

    static void CheckSpace(string folder, long needed)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch { return; } // network folders can't always be asked
        if (free < needed) throw new InstallException($"There isn't enough room on {Path.GetPathRoot(folder)}: it needs {needed / 1048576:N0} MB and has {free / 1048576:N0} MB free.");
    }

    internal static async Task Download(HttpClient http, string url, string? sha256, string path, Action<int> progress, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            string problem;
            try
            {
                progress(0);
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long done = 0;
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = File.Create(path))
                {
                    var buf = new byte[1 << 17];
                    int n, last = 0;
                    while (true)
                    {
                        // A connection that stops sending counts as lost after a minute.
                        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        stall.CancelAfter(TimeSpan.FromMinutes(1));
                        if ((n = await src.ReadAsync(buf, stall.Token)) == 0) break;
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        sha.AppendData(buf, 0, n);
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : 0;
                        if (pct != last) { last = pct; progress(pct); }
                    }
                }
                var hash = Convert.ToHexString(sha.GetHashAndReset());
                if ((total == 0 || done == total) && (sha256 == null || hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))) return;
                problem = "the file arrived damaged";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                problem = ex is OperationCanceledException ? "the download stopped" : ex.Message;
            }
            if (attempt == 3) throw new InstallException($"Couldn't download from GitHub ({problem}). Check your internet connection and try again.");
            await Task.Delay(2000 * attempt, ct);
        }
    }

    /// <summary>Unpacks the folder of the zip that holds tes3mp.exe over dest.</summary>
    static void Unpack(string zip, string dest, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zip);
        static string Key(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');
        var exe = archive.Entries.Select(Key).Where(k => k == "tes3mp.exe" || k.EndsWith("/tes3mp.exe")).OrderBy(k => k.Length).FirstOrDefault()
            ?? throw new InstallException("The download doesn't have tes3mp.exe in it. Tell the staff on Discord.");
        var prefix = exe[..^"tes3mp.exe".Length];
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(entry);
            if (key.EndsWith('/') || !key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = Path.GetFullPath(Path.Combine(dest, key[prefix.Length..]));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, true);
        }
    }

    // ---- Mods of an earlier install ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr security);

    /// <summary>
    /// Puts the mods of another TES3MP folder in this one. On the same drive both folders share the files
    /// (hard links: no extra room, and either folder can be deleted); otherwise they are copied.
    /// </summary>
    public static void BringMods(string oldInstall, string target, Action<string> report, CancellationToken ct)
    {
        report("Bringing over your mods...");
        var oldMods = Path.GetFullPath(Path.Combine(oldInstall, "mods"));
        var newMods = Path.GetFullPath(Path.Combine(target, "mods"));
        var todo = ModFolders(oldInstall).SelectMany(d => new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories)).ToList();
        if (!Path.GetPathRoot(oldMods)!.Equals(Path.GetPathRoot(newMods), StringComparison.OrdinalIgnoreCase))
            CheckSpace(target, todo.Sum(f => f.Length));
        int done = 0;
        foreach (var file in todo)
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(newMods, Path.GetRelativePath(oldMods, file.FullName));
            if (!File.Exists(dest))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (!CreateHardLinkW(dest, file.FullName, IntPtr.Zero))
                {
                    // Copied under another name first, so a stopped copy is never taken for the whole file.
                    var part = dest + ".part";
                    file.CopyTo(part, true);
                    File.Move(part, dest, true);
                }
            }
            if (++done % 200 == 0 || done == todo.Count) report($"Bringing over your mods: {done:N0} of {todo.Count:N0} files");
        }
        RepointMods(oldMods, newMods);
    }

    // openmw.cfg is shared by every TES3MP folder: make its lines for the old mods folder use the new one.
    static void RepointMods(string oldMods, string newMods)
    {
        var cfg = AddonInstaller.UserConfigPath;
        if (!File.Exists(cfg)) return;
        var lines = File.ReadAllLines(cfg);
        var result = new List<string>();
        foreach (var line in lines)
        {
            string? rel = null;
            if (ContentSetup.IsData(line))
                try
                {
                    var dir = Path.GetFullPath(ContentSetup.Unquote(line[(line.IndexOf('=') + 1)..]));
                    if (dir.StartsWith(oldMods + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) rel = dir[(oldMods.Length + 1)..];
                }
                catch { }
            if (rel == null) { result.Add(line); continue; }
            if (rel.StartsWith('_')) continue; // Play adds the launcher's own folders again
            var moved = Path.Combine(newMods, rel);
            result.Add(Directory.Exists(moved) ? DataLine(moved) : line);
        }
        if (result.SequenceEqual(lines)) return;
        File.Copy(cfg, cfg + ".launcher-backup", true);
        File.WriteAllLines(cfg, result);
    }

    static string DataLine(string dir) => $"data=\"{dir.Replace('\\', '/').Replace("&", "&&")}\"";

    // ---- Morrowind ----

    static readonly string[] Masters = { "Morrowind.esm", "Tribunal.esm", "Bloodmoon.esm" };

    /// <summary>The Data Files folder for a picked Morrowind folder (or Data Files itself), or null.</summary>
    public static string? DataFilesIn(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            foreach (var dir in new[] { folder, Path.Combine(folder, "Data Files") })
                if (File.Exists(Path.Combine(dir, Masters[0]))) return Path.GetFullPath(dir);
        }
        catch { }
        return null;
    }

    /// <summary>Finds the player's Morrowind: what OpenMW already uses, then Steam, GOG, the disc version and usual folders.</summary>
    public static string? FindMorrowind()
    {
        var places = new List<string?>(ConfiguredDataDirs());
        static string? Reg(RegistryKey root, string key, string value)
        {
            try { using var k = root.OpenSubKey(key); return k?.GetValue(value) as string; } catch { return null; }
        }
        var steam = Reg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath") ?? Reg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (steam != null)
        {
            var libraries = new List<string> { steam };
            try
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf")), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            catch { }
            places.AddRange(libraries.Select(l => Path.Combine(l, "steamapps", "common", "Morrowind")));
        }
        places.Add(Reg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games\1435828767", "path"));
        places.Add(Reg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Bethesda Softworks\Morrowind", "Installed Path"));
        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                foreach (var rel in new[] { @"SteamLibrary\steamapps\common\Morrowind", @"GOG Games\Morrowind", @"Games\Morrowind", "Morrowind", @"Program Files (x86)\Bethesda Softworks\Morrowind" })
                    places.Add(Path.Combine(drive.RootDirectory.FullName, rel));
        }
        catch { }
        return places.Select(DataFilesIn).FirstOrDefault(d => d != null);
    }

    static List<string> ConfiguredDataDirs()
    {
        try
        {
            var cfg = AddonInstaller.UserConfigPath;
            if (File.Exists(cfg)) return File.ReadAllLines(cfg).Where(ContentSetup.IsData).Select(l => ContentSetup.Unquote(l[(l.IndexOf('=') + 1)..])).ToList();
        }
        catch { }
        return new();
    }

    /// <summary>
    /// Does what openmw-launcher's first-run wizard does: imports Morrowind.ini and writes the player's
    /// openmw.cfg. Left alone when OpenMW already uses this copy of Morrowind.
    /// </summary>
    public static void SetUpMorrowind(string tes3mpFolder, string dataFiles)
    {
        var missing = Masters.Where(m => !File.Exists(Path.Combine(dataFiles, m))).ToList();
        if (missing.Count > 0) throw new InstallException($"{string.Join(" and ", missing)} isn't in {dataFiles}. The server needs Morrowind with both expansions (Tribunal and Bloodmoon).");
        var cfg = AddonInstaller.UserConfigPath;
        var configured = ConfiguredDataDirs();
        if (configured.Any(d => { try { return SameDir(d, dataFiles); } catch { return false; } })) return;

        var lines = File.Exists(cfg) ? File.ReadAllLines(cfg).ToList() : new List<string>();
        // Another copy of Morrowind was set up before: the picked one takes its place.
        lines.RemoveAll(l => ContentSetup.IsData(l) && File.Exists(Path.Combine(ContentSetup.Unquote(l[(l.IndexOf('=') + 1)..]), Masters[0])));

        var ini = Path.Combine(Path.GetDirectoryName(dataFiles.TrimEnd('\\', '/')) ?? dataFiles, "Morrowind.ini");
        if (File.Exists(ini)) lines = ImportIni(tes3mpFolder, ini, lines);

        foreach (var bsa in Masters.Select(m => Path.ChangeExtension(m, ".bsa")))
            if (File.Exists(Path.Combine(dataFiles, bsa)) && !lines.Any(l => l.Trim().Equals("fallback-archive=" + bsa, StringComparison.OrdinalIgnoreCase)))
                lines.Add("fallback-archive=" + bsa);
        if (!lines.Any(l => l.TrimStart().StartsWith("encoding=", StringComparison.OrdinalIgnoreCase))) lines.Add("encoding=win1252");
        // Before the other data folders, so mods still win over it.
        int at = lines.FindIndex(ContentSetup.IsData);
        lines.Insert(at < 0 ? lines.Count : at, DataLine(dataFiles));
        foreach (var m in Masters)
            if (!lines.Any(l => l.Trim().Equals("content=" + m, StringComparison.OrdinalIgnoreCase))) lines.Add("content=" + m);

        Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
        if (File.Exists(cfg)) File.Copy(cfg, cfg + ".launcher-backup", true);
        File.WriteAllLines(cfg, lines);
    }

    // openmw-iniimporter turns Morrowind.ini into openmw.cfg lines (fonts, weather, menu texts, archives).
    // It works on copies in a folder of its own, so odd characters in the player's paths can't trip it.
    static List<string> ImportIni(string tes3mpFolder, string ini, List<string> lines)
    {
        var work = Path.Combine(tes3mpFolder, StagingName);
        try
        {
            Directory.CreateDirectory(work);
            File.Copy(ini, Path.Combine(work, "Morrowind.ini"), true);
            var cfg = Path.Combine(work, "openmw.cfg");
            File.WriteAllLines(cfg, lines);
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(tes3mpFolder, "openmw-iniimporter.exe"), "--ini Morrowind.ini --cfg openmw.cfg --output result.cfg")
            { WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true })!;
            if (!p.WaitForExit(60_000)) { p.Kill(); return lines; }
            var result = Path.Combine(work, "result.cfg");
            if (p.ExitCode == 0 && File.Exists(result)) return File.ReadAllLines(result).ToList();
        }
        catch { } // the game still starts with TES3MP's own defaults
        finally { try { Directory.Delete(work, true); } catch { } }
        return lines;
    }
}
