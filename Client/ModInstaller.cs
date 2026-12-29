using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SharpCompress.Archives;

namespace TesVoice;

/// <summary>
/// The "Get mods" logic: works out which of the server's mods are missing, recognises a downloaded
/// archive (.7z/.zip/.rar) as one of them, and unpacks the right part of it into mods\&lt;Folder&gt;.
/// </summary>
public static class ModInstaller
{
    public sealed record Mod(string Title, string Url, string Folder, string? Plugin, List<string> Crcs, List<string> Needs, string? Note, List<string>? Parts = null)
    {
        public bool IsAsset => Plugin == null;
        /// <summary>The Nexus mod number from the page link (nexusmods.com/morrowind/mods/44537), or null.</summary>
        public string? NexusId
        {
            get
            {
                var m = Regex.Match(Url, @"nexusmods\.com/[^/]+/mods/(\d+)", RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value : null;
            }
        }
    }

    public enum State { Installed, Missing, WrongVersion, Incomplete }

    public static readonly string[] ArchiveExtensions = { ".7z", ".zip", ".rar" };

    // Folders OpenMW reads from a data folder. A folder in an archive that holds one of these is a candidate root.
    static readonly HashSet<string> DataFolders = new(StringComparer.OrdinalIgnoreCase)
        { "meshes", "textures", "icons", "bookart", "sound", "music", "fonts", "splash", "animations", "video" };

    public static List<Mod> Mods(AuthClient.ContentInfo info)
    {
        var list = new List<Mod>();
        foreach (var (plugin, dl) in info.Downloads)
        {
            var file = info.Files.FirstOrDefault(f => f.Name.Equals(plugin, StringComparison.OrdinalIgnoreCase));
            if (file == null) continue; // a leftover download entry for a mod the server no longer loads
            list.Add(new Mod(dl.Title, dl.Url, dl.Folder, file.Name, file.Crcs, new(), dl.Note));
        }
        foreach (var a in info.Assets ?? new())
            if (a.Required) list.Add(new Mod(a.Title, a.Url, a.Folder, null, new(), a.Needs ?? new(), a.Note, a.Parts));
        return list;
    }

    public static (State State, string Detail) Check(string tes3mpFolder, Mod mod, Dictionary<string, string> crcCache)
    {
        var mods = Path.Combine(tes3mpFolder, "mods");
        if (mod.IsAsset)
        {
            var root = ContentSetup.FindAssetRoot(Path.Combine(mods, mod.Folder), 2);
            if (root == null) return (State.Missing, "Not installed");
            var missing = ContentSetup.MissingParts(root, ToAsset(mod));
            return missing == null ? (State.Installed, "Installed") : (State.Incomplete, $"Needs its {missing} too");
        }
        var copies = new List<string>();
        foreach (var dir in DataDirs(tes3mpFolder))
        {
            var p = Path.Combine(dir, mod.Plugin!);
            if (File.Exists(p)) copies.Add(p);
        }
        if (Directory.Exists(mods)) copies.AddRange(ContentSetup.FindAllUnder(mods, mod.Plugin!, 4));
        if (copies.Count == 0) return (State.Missing, "Not installed");
        if (mod.Crcs.Count == 0) return (State.Installed, "Installed");
        foreach (var c in copies.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { if (mod.Crcs.Any(x => x.Equals(ContentSetup.Crc(c, crcCache), StringComparison.OrdinalIgnoreCase))) return (State.Installed, "Installed"); }
            catch { }
        }
        return (State.WrongVersion, "Different version from the server's");
    }

    static AuthClient.AssetMod ToAsset(Mod m) => new(m.Title, m.Url, m.Folder, true, null, m.Needs, m.Note);

    static List<string> DataDirs(string tes3mpFolder)
    {
        var dirs = new List<string> { Path.Combine(tes3mpFolder, "data") };
        try
        {
            var cfg = AddonInstaller.UserConfigPath;
            if (File.Exists(cfg))
                foreach (var l in File.ReadAllLines(cfg))
                    if (ContentSetup.IsData(l)) dirs.Add(ContentSetup.Unquote(l.Substring(l.IndexOf('=') + 1)));
        }
        catch { }
        return dirs;
    }

    public static bool IsArchive(string path) =>
        ArchiveExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Which mod a downloaded archive belongs to. Nexus names downloads "Name-44537-1-0-1700000000.7z",
    /// so the mod number is tried first; otherwise the archive is matched by the plugin it contains.
    /// </summary>
    public static Mod? Identify(string archivePath, List<Mod> mods)
    {
        var name = Path.GetFileNameWithoutExtension(archivePath);
        foreach (var m in mods)
        {
            var id = m.NexusId;
            if (id != null && Regex.IsMatch(name, $@"-{id}-\d")) return m;
        }
        try
        {
            var files = ListFiles(archivePath);
            foreach (var m in mods.Where(m => !m.IsAsset))
                if (files.Any(f => FileName(f).Equals(m.Plugin, StringComparison.OrdinalIgnoreCase))) return m;
        }
        catch { }
        return null;
    }

    static string FileName(string key) { int i = key.LastIndexOf('/'); return i < 0 ? key : key[(i + 1)..]; }
    static string DirOf(string key) { int i = key.LastIndexOf('/'); return i < 0 ? "" : key[..i]; }

    static string Normalize(string key)
    {
        key = key.Replace('\\', '/').Trim('/');
        while (key.StartsWith("./")) key = key[2..];
        return key;
    }

    static bool Safe(string key) =>
        key.Length > 0 && !key.Contains(':') && !key.Split('/').Any(p => p == ".." || p == ".");

    static List<string> ListFiles(string archivePath)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        return archive.Entries.Where(e => !e.IsDirectory && e.Key != null).Select(e => Normalize(e.Key!)).Where(Safe).ToList();
    }

    /// <summary>
    /// Picks the folder(s) inside the archive whose contents go straight into mods\&lt;Folder&gt;: the one
    /// with the plugin, or for meshes/textures mods the best "data folder" (00 Core over 01 Optional...).
    /// When the server lists Parts, every matching option folder is used, in that order.
    /// </summary>
    static List<string> PickRoots(List<string> files, Mod mod)
    {
        if (!mod.IsAsset)
        {
            var hit = files.Where(f => FileName(f).Equals(mod.Plugin, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Count(c => c == '/')).FirstOrDefault();
            if (hit == null)
                throw new InvalidOperationException($"This download doesn't have {mod.Plugin} in it, so it isn't the main file of {mod.Title}. On the mod's page, download the main file.");
            return new() { DirOf(hit) };
        }
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var parts = f.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!DataFolders.Contains(parts[i])) continue;
                var root = string.Join('/', parts.Take(i));
                counts[root] = counts.GetValueOrDefault(root) + 1;
                break;
            }
        }
        if (counts.Count == 0)
            throw new InvalidOperationException($"This download has no meshes or textures folder, so it doesn't look like the main file of {mod.Title}.");
        if (mod.Parts is { Count: > 0 })
        {
            var picked = new List<string>();
            foreach (var pattern in mod.Parts)
            {
                Regex re;
                try { re = new Regex(pattern, RegexOptions.IgnoreCase); } catch { continue; }
                var match = counts.Keys.Where(r => re.IsMatch(LastSegment(r)) && !picked.Contains(r, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(r => r.Count(c => c == '/')).ThenByDescending(r => counts[r]).FirstOrDefault();
                if (match == null)
                    throw new InvalidOperationException($"This download of {mod.Title} doesn't have the folder the server needs (matching \"{pattern}\"). " +
                        $"It has: {string.Join(", ", counts.Keys.Select(LastSegment).Where(n => n.Length > 0))}. Make sure it's the main file, or tell the staff.");
                picked.Add(match);
            }
            return picked;
        }
        return new()
        {
            counts.Keys
                .OrderByDescending(Score)
                .ThenBy(r => r.Length == 0 ? 0 : r.Count(c => c == '/') + 1)
                .ThenByDescending(r => counts[r])
                .First()
        };
    }

    static string LastSegment(string root) => root.Contains('/') ? root[(root.LastIndexOf('/') + 1)..] : root;

    static int Score(string root)
    {
        var r = root.ToLowerInvariant();
        int s = 0;
        var last = r.Contains('/') ? r[(r.LastIndexOf('/') + 1)..] : r;
        if (Regex.IsMatch(last, @"^0+\b|^0+[ _.-]")) s += 3;
        if (r.Contains("core")) s += 3;
        if (r.Contains("openmw")) s += 2;
        if (r.Contains("main")) s += 1;
        foreach (var bad in new[] { "optional", "mwse", "patch", "alternat", "replacer", "extra", "addon", "add-on", "compat" })
            if (r.Contains(bad)) s -= 3;
        return s;
    }

    /// <summary>
    /// Unpacks the mod's part of the archive into mods\&lt;Folder&gt;. It's unpacked to a temporary
    /// folder first, and a plugin's version is checked before anything in the real folder is replaced.
    /// Returns a line for the status, or throws with a message for the player.
    /// </summary>
    public static string Install(string archivePath, Mod mod, string tes3mpFolder, Dictionary<string, string> crcCache, Action<string> progress, CancellationToken ct)
    {
        var mods = Path.Combine(tes3mpFolder, "mods");
        var target = Path.Combine(mods, mod.Folder);
        var staging = Path.GetFullPath(Path.Combine(mods, "_GetMods", mod.Folder));
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        try
        {
            progress($"Reading {Path.GetFileName(archivePath)}...");
            using var archive = ArchiveFactory.OpenArchive(archivePath);
            var files = archive.Entries.Where(e => !e.IsDirectory && e.Key != null).Select(e => Normalize(e.Key!)).Where(Safe).ToList();
            var roots = PickRoots(files, mod);
            var prefixes = roots.Select(r => r.Length == 0 ? "" : r + "/").ToList();
            // Which part an entry belongs to: the longest matching prefix (parts don't normally nest).
            int PartOf(string key)
            {
                int best = -1;
                for (int i = 0; i < prefixes.Count; i++)
                    if (key.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase) && key.Length > prefixes[i].Length &&
                        (best < 0 || prefixes[i].Length > prefixes[best].Length)) best = i;
                return best;
            }
            int total = files.Count(f => PartOf(f) >= 0), done = 0;
            if (total == 0) throw new InvalidOperationException("Nothing to unpack in this download.");

            void Write(string key, int part, Stream data)
            {
                var rel = key[prefixes[part].Length..];
                var partDir = Path.Combine(staging, part.ToString());
                var dest = Path.GetFullPath(Path.Combine(partDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(partDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                    data.CopyTo(fs);
                done++;
                if (done % 25 == 0 || done == total) progress($"Unpacking {mod.Title}: {done} of {total} files");
            }

            bool Wanted(string? rawKey, out string key, out int part)
            {
                key = rawKey == null ? "" : Normalize(rawKey);
                part = Safe(key) ? PartOf(key) : -1;
                return part >= 0;
            }

            if (archive.IsSolid || archive.Type == SharpCompress.Common.ArchiveType.SevenZip)
            {
                // Solid archives (most .7z files) have to be read front to back in one pass.
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry())
                {
                    ct.ThrowIfCancellationRequested();
                    if (reader.Entry.IsDirectory || !Wanted(reader.Entry.Key, out var key, out var part)) continue;
                    using var s = reader.OpenEntryStream();
                    Write(key, part, s);
                }
            }
            else
            {
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.IsDirectory || !Wanted(entry.Key, out var key, out var part)) continue;
                    using var s = entry.OpenEntryStream();
                    Write(key, part, s);
                }
            }

            if (!mod.IsAsset && mod.Crcs.Count > 0)
            {
                var staged = Path.Combine(staging, "0", mod.Plugin!);
                var crc = File.Exists(staged) ? ContentSetup.Crc(staged, crcCache) : "";
                if (!mod.Crcs.Any(c => c.Equals(crc, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"This {mod.Title} is a different version from the one the server uses, so it wasn't installed. Ask the staff on Discord which version to get (Nexus keeps older ones under \"Old files\").");
            }

            progress($"Moving {mod.Title} into place...");
            for (int part = 0; part < prefixes.Count; part++)
            {
                var partDir = Path.Combine(staging, part.ToString());
                if (!Directory.Exists(partDir)) continue;
                foreach (var src in Directory.EnumerateFiles(partDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(partDir, src);
                    var dest = Path.Combine(target, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Move(src, dest, true);
                }
            }
            return $"{mod.Title} installed in {target} ({(done == 1 ? "1 file" : $"{done} files")}).";
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch { }
            try
            {
                var parent = Path.Combine(mods, "_GetMods");
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            }
            catch { }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

    /// <summary>The user's Downloads folder (wherever they moved it), or null.</summary>
    public static string? DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0)
            {
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(s) && Directory.Exists(s)) return s;
            }
        }
        catch { }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(fallback) ? fallback : null;
    }
}
