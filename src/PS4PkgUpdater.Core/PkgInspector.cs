using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using LibOrbisPkg.PFS;
using LibOrbisPkg.PKG;
using LibOrbisPkg.SFO;
using LibOrbisPkg.Util;

namespace PS4PkgUpdater.Core;

public sealed class PkgFormatException(string message) : Exception(message);

/// <summary>
/// Reads PS4 PKG metadata (header, param.sfo, icon) without extracting the whole package.
/// </summary>
public static class PkgInspector
{
    public const uint PkgMagic = 0x7F434E54; // "\x7FCNT"
    public const string ZeroPasscode = "00000000000000000000000000000000";

    /// <summary>Inspects a PKG file or a decrypted dump folder.</summary>
    public static PkgInfo Inspect(string path)
    {
        if (Directory.Exists(path) || Path.GetFileName(path).Equals("param.sfo", StringComparison.OrdinalIgnoreCase))
            return InspectFolder(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckMagic(fs);
        fs.Position = 0;

        Pkg pkg;
        try { pkg = new PkgReader(fs).ReadPkg(); }
        catch (Exception ex) { throw new PkgFormatException($"Could not read PKG header: {ex.Message}"); }

        var sfo = pkg.ParamSfo?.ParamSfo ?? throw new PkgFormatException("PKG does not contain a param.sfo.");
        var contentId = pkg.Header.content_id ?? Str(sfo, "CONTENT_ID");

        return new PkgInfo
        {
            FilePath = path,
            FileSize = fs.Length,
            ContentId = contentId,
            TitleId = TitleIdFrom(contentId, Str(sfo, "TITLE_ID")),
            Title = Str(sfo, "TITLE"),
            Category = Str(sfo, "CATEGORY"),
            AppVersion = Str(sfo, "APP_VER"),
            Version = Str(sfo, "VERSION"),
            SystemVersion = (uint)Int(sfo, "SYSTEM_VER"),
            Attributes = (SfoAttributes)(uint)Int(sfo, "ATTRIBUTE"),
            Icon = ReadEntry(fs, pkg, EntryId.ICON0_PNG),
            Background = ReadEntry(fs, pkg, EntryId.PIC1_PNG),
            IsFakePkg = CanDecrypt(path),
        };
    }

    /// <summary>
    /// Reads a decrypted game/patch dump folder, i.e. a folder that contains sce_sys/param.sfo next to the
    /// game files (eboot.bin, ...). This is what PS4 dumpers produce from a game installed from your own disc.
    /// </summary>
    public static PkgInfo InspectFolder(string path)
    {
        var dir = ResolveDumpRoot(path);
        var sfoPath = Path.Combine(dir, "sce_sys", "param.sfo");
        ParamSfo sfo;
        using (var f = File.OpenRead(sfoPath)) sfo = ParamSfo.FromStream(f);
        var contentId = Str(sfo, "CONTENT_ID");
        var icon = Path.Combine(dir, "sce_sys", "icon0.png");
        var pic1 = Path.Combine(dir, "sce_sys", "pic1.png");
        return new PkgInfo
        {
            FilePath = dir,
            FileSize = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length),
            ContentId = contentId,
            TitleId = TitleIdFrom(contentId, Str(sfo, "TITLE_ID")),
            Title = Str(sfo, "TITLE"),
            Category = Str(sfo, "CATEGORY"),
            AppVersion = Str(sfo, "APP_VER"),
            Version = Str(sfo, "VERSION"),
            SystemVersion = (uint)Int(sfo, "SYSTEM_VER"),
            Attributes = (SfoAttributes)(uint)Int(sfo, "ATTRIBUTE"),
            Icon = File.Exists(icon) ? File.ReadAllBytes(icon) : null,
            Background = File.Exists(pic1) && new FileInfo(pic1).Length < 32 << 20 ? File.ReadAllBytes(pic1) : null,
            IsFolder = true,
        };
    }

    /// <summary>
    /// Finds the root of a dump (the folder that contains sce_sys\\param.sfo). Accepts the root itself, its
    /// sce_sys folder, the param.sfo file, or a parent folder up to two levels above the dump.
    /// </summary>
    public static string ResolveDumpRoot(string path)
    {
        path = Path.GetFullPath(path.TrimEnd('\\', '/'));
        if (File.Exists(path) && Path.GetFileName(path).Equals("param.sfo", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path)!;
        if (Path.GetFileName(path).Equals("sce_sys", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(path, "param.sfo")))
            path = Path.GetDirectoryName(path)!;
        if (File.Exists(Path.Combine(path, "sce_sys", "param.sfo"))) return path;

        var found = new List<string>();
        void Search(string d, int depth)
        {
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(d).ToList(); } catch { return; }
            foreach (var sub in subs)
            {
                if (File.Exists(Path.Combine(sub, "sce_sys", "param.sfo"))) found.Add(sub);
                else if (depth > 1) Search(sub, depth - 1);
            }
        }
        if (Directory.Exists(path)) Search(path, 2);

        return found.Count switch
        {
            1 => found[0],
            0 => throw new PkgFormatException(
                $"No PS4 dump was found in \"{path}\". Select the dump folder that contains the \"sce_sys\" folder " +
                "(for example CUSA00552-app for the game or CUSA00552-patch for the update)."),
            _ => throw new PkgFormatException(
                "This folder contains several dumps. Please select one of them:\n" + string.Join("\n", found.Select(f => "  • " + f))),
        };
    }

    /// <summary>Returns true if the PKG's PFS can be opened with the fake-PKG keys / zero passcode.</summary>
    public static bool CanDecrypt(string path)
    {
        try
        {
            using var mmf = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            Pkg pkg;
            using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read))
                pkg = new PkgReader(s).ReadPkg();
            var ekpfs = GetEkpfs(pkg);
            if (ekpfs == null) return false;
            using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
            var outer = new PfsReader(va, pkg.Header.pfs_flags, ekpfs);
            return outer.GetFile("pfs_image.dat") != null;
        }
        catch
        {
            return false;
        }
    }

    internal static byte[]? GetEkpfs(Pkg pkg)
    {
        if (pkg.CheckPasscode(ZeroPasscode))
            return Crypto.ComputeKeys(pkg.Header.content_id, ZeroPasscode, 1);
        return pkg.GetEkpfs();
    }

    /// <summary>True for a well-formed PS4 Content ID, e.g. UP9000-CUSA00552_00-THELASTOFUSREMAS.</summary>
    public static bool IsValidContentId(string? id) =>
        id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Z]{2}[0-9A-Z]{4}-[A-Z]{4}[0-9]{5}_[0-9]{2}-[0-9A-Z]{16}$");

    public static string TitleIdFrom(string contentId, string fallback = "")
    {
        // Content ID format: UP9000-CUSA00900_00-XXXXXXXXXXXXXXXX
        if (contentId.Length >= 16 && contentId[6] == '-') return contentId.Substring(7, 9);
        return fallback;
    }

    internal static string Str(ParamSfo sfo, string key) => sfo[key] switch
    {
        Utf8Value u => u.Value.TrimEnd('\0'),
        Utf8SpecialValue s => s.Value.TrimEnd('\0'),
        IntegerValue i => i.Value.ToString(),
        _ => "",
    };

    internal static int Int(ParamSfo sfo, string key) => sfo[key] is IntegerValue i ? i.Value : 0;

    private static void CheckMagic(Stream s)
    {
        Span<byte> magic = stackalloc byte[4];
        if (s.Read(magic) != 4 || BinaryPrimitives.ReadUInt32BigEndian(magic) != PkgMagic)
            throw new PkgFormatException("This is not a PS4 PKG file (bad magic).");
    }

    private static byte[]? ReadEntry(Stream s, Pkg pkg, EntryId id)
    {
        var meta = pkg.Metas.Metas.FirstOrDefault(m => m.id == id);
        if (meta == null || meta.Encrypted || meta.DataSize == 0 || meta.DataSize > 16 * 1024 * 1024) return null;
        var buf = new byte[meta.DataSize];
        s.Position = meta.DataOffset;
        s.ReadExactly(buf);
        return buf;
    }

    // ---- Minimal header parsing used for remote (HTTP range) probing ----

    /// <summary>Finds the location of an entry in the PKG entry table, given the first bytes of a PKG.</summary>
    public static (long Offset, int Size)? FindEntry(ReadOnlySpan<byte> head, uint entryId)
    {
        if (head.Length < 0x20 || BinaryPrimitives.ReadUInt32BigEndian(head) != PkgMagic) return null;
        var count = BinaryPrimitives.ReadUInt32BigEndian(head[0x10..]);
        var tableOffset = BinaryPrimitives.ReadUInt32BigEndian(head[0x18..]);
        for (var i = 0; i < count; i++)
        {
            var o = (int)tableOffset + i * 0x20;
            if (o + 0x20 > head.Length) return null;
            var e = head.Slice(o, 0x20);
            if (BinaryPrimitives.ReadUInt32BigEndian(e) == entryId)
            {
                var flags1 = BinaryPrimitives.ReadUInt32BigEndian(e[8..]);
                if ((flags1 & 0x80000000) != 0) return null; // encrypted entry
                return (BinaryPrimitives.ReadUInt32BigEndian(e[0x10..]), (int)BinaryPrimitives.ReadUInt32BigEndian(e[0x14..]));
            }
        }
        return null;
    }

    public static (SfoAttributes Attributes, string AppVersion) ParseSfo(byte[] sfoBytes)
    {
        using var ms = new MemoryStream(sfoBytes);
        var sfo = ParamSfo.FromStream(ms);
        return ((SfoAttributes)(uint)Int(sfo, "ATTRIBUTE"), Str(sfo, "APP_VER"));
    }
}
