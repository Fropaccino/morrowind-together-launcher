using System.Buffers.Binary;
using System.Globalization;

namespace TesVoice;

/// <summary>
/// Makes people take up less room, so an NPC in a doorway blocks it less often. The game reads the collision box
/// of every NPC and player from its skeleton meshes. This writes a copy of the player's own skeletons with a
/// narrower box to mods\_SlimCharacters. The size comes from the server, because everyone needs the same one.
/// </summary>
public static class SlimCharacters
{
    public const string FolderName = "_SlimCharacters";
    /// <summary>In the server's mod settings: "Launcher|character width=22". Half the width in game units; the game's own is about 29.</summary>
    public const string SettingPrefix = "Launcher|character width=";

    static readonly string[] Skeletons = { "xbase_anim.nif", "xbase_anim_female.nif", "xbase_animkna.nif" };

    /// <summary>The width the server asks for, or null for the game's own.</summary>
    public static float? Width(IEnumerable<string> settings)
    {
        var s = settings.LastOrDefault(x => x.StartsWith(SettingPrefix, StringComparison.OrdinalIgnoreCase));
        return s != null && float.TryParse(s[SettingPrefix.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w is >= 12 and <= 29 ? w : null;
    }

    /// <summary>Writes the skeletons. True when all of them are in place; dataDirs and archives are in the game's order (later ones win).</summary>
    public static bool Build(string fixDir, List<string> dataDirs, List<string> archives, float width)
    {
        var made = new List<(string Path, byte[] Data)>();
        foreach (var name in Skeletons)
        {
            var data = Read(name, dataDirs, archives);
            if (data == null || !Narrow(data, width)) return false;
            made.Add((Path.Combine(fixDir, "meshes", name), data));
        }
        Directory.CreateDirectory(Path.Combine(fixDir, "meshes"));
        foreach (var (path, data) in made)
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) File.WriteAllBytes(path, data);
        return true;
    }

    static byte[]? Read(string name, List<string> dataDirs, List<string> archives)
    {
        var loose = dataDirs.Select(d => Path.Combine(d, "meshes", name)).LastOrDefault(File.Exists);
        if (loose != null) return File.ReadAllBytes(loose);
        foreach (var archive in Enumerable.Reverse(archives))
        {
            var bsa = dataDirs.Select(d => Path.Combine(d, archive)).LastOrDefault(File.Exists);
            if (bsa == null) continue;
            try
            {
                foreach (var (rel, offset, size) in BookartFix.ReadBsa(bsa, "meshes\\"))
                {
                    if (!rel.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    using var fs = File.OpenRead(bsa);
                    fs.Seek(offset, SeekOrigin.Begin);
                    var data = new byte[size];
                    fs.ReadExactly(data);
                    return data;
                }
            }
            catch { } // an archive the game can't read either, like the ones for archive invalidation
        }
        return null;
    }

    /// <summary>
    /// Changes the box of the mesh's "Bounding Box" node (NIF 4.0.0.2). After the name come: extra data, controller (4 bytes
    /// each), flags (2), position, rotation, scale, velocity (64), the property list, "has bounds" (4), the type (4, 1 = box),
    /// then the box: center (3 floats), axes (9) and half sizes (3).
    /// </summary>
    internal static bool Narrow(byte[] nif, float width)
    {
        var name = "Bounding Box"u8;
        int at = nif.AsSpan().IndexOf(name);
        if (at < 0) return false;
        int p = at + name.Length + 4 + 4 + 2 + 64;
        if (p + 4 > nif.Length) return false;
        int properties = BinaryPrimitives.ReadInt32LittleEndian(nif.AsSpan(p));
        if (properties is < 0 or > 16) return false;
        p += 4 + 4 * properties;
        if (p + 8 + 60 > nif.Length) return false;
        if (BinaryPrimitives.ReadInt32LittleEndian(nif.AsSpan(p)) == 0 || BinaryPrimitives.ReadInt32LittleEndian(nif.AsSpan(p + 4)) != 1) return false;
        p += 8;
        float Get(int i) => BinaryPrimitives.ReadSingleLittleEndian(nif.AsSpan(p + 4 * i));
        void Set(int i, float v) => BinaryPrimitives.WriteSingleLittleEndian(nif.AsSpan(p + 4 * i), v);
        if (!(Get(14) is > 30 and < 200)) return false; // half the height; anything else means the file is laid out differently
        Set(0, 0); Set(1, 0);
        Set(12, width); Set(13, width);
        return true;
    }
}
