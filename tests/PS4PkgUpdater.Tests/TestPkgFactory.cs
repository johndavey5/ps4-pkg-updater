using LibOrbisPkg.GP4;
using LibOrbisPkg.PKG;
using LibOrbisPkg.SFO;

namespace PS4PkgUpdater.Tests;

/// <summary>Builds small fake PKGs with LibOrbisPkg for tests.</summary>
internal static class TestPkgFactory
{
    public const string ContentId = "UP0000-TEST00001_00-PS4PKGUPDATER000";

    /// <summary>Creates a decrypted "dump folder" (sce_sys + files) like a PS4 dumper produces.</summary>
    public static string BuildFolder(string dir, string category, string appVer, int attribute, Dictionary<string, byte[]> files)
    {
        var src = Path.Combine(dir, $"dump-{category}{appVer}");
        WriteSource(src, category, appVer, attribute, files);
        File.WriteAllBytes(Path.Combine(src, "sce_sys", "playgo-chunk.dat"), [1, 2, 3]); // must be ignored
        return src;
    }

    public static string Build(string dir, string category, string appVer, int attribute, Dictionary<string, byte[]> files)
    {
        var src = Path.Combine(dir, "src-" + category + appVer);
        WriteSource(src, category, appVer, attribute, files);
        return BuildFromFolder(src, Path.Combine(dir, $"{category}-{appVer}.pkg"));
    }

    internal static void WriteSource(string src, string category, string appVer, int attribute, Dictionary<string, byte[]> files)
    {
        Directory.CreateDirectory(Path.Combine(src, "sce_sys"));
        var sfo = new ParamSfo
        {
            Values =
            [
                new IntegerValue("APP_TYPE", 1),
                new Utf8Value("APP_VER", appVer, 8),
                new IntegerValue("ATTRIBUTE", attribute),
                new Utf8Value("CATEGORY", category, 4),
                new Utf8Value("CONTENT_ID", ContentId, 48),
                new IntegerValue("DOWNLOAD_DATA_SIZE", 0),
                new Utf8Value("FORMAT", "obs", 4),
                new IntegerValue("PARENTAL_LEVEL", 1),
                new Utf8Value("TITLE", "Updater Test Game", 128),
                new Utf8Value("TITLE_ID", "TEST00001", 12),
                new IntegerValue("SYSTEM_VER", 0x05050000),
                new Utf8Value("VERSION", "01.00", 8),
            ],
        };
        sfo.Values.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        File.WriteAllBytes(Path.Combine(src, "sce_sys", "param.sfo"), sfo.Serialize());
        File.WriteAllBytes(Path.Combine(src, "sce_sys", "icon0.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3]);
        foreach (var (path, data) in files)
        {
            var p = Path.Combine(src, path);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data);
        }
    }

    /// <summary>
    /// A file stored PFSC-compressed in the PFS (the container PS4 uses for compressed files).
    /// Size is the stored size (header + blocks); CompressedSize is LibOrbisPkg's name for the real (logical) size.
    /// </summary>
    private sealed class PfscFile : LibOrbisPkg.PFS.FSFile
    {
        private readonly long _logical;
        public PfscFile(byte[] data, string name, LibOrbisPkg.PFS.FSDir parent)
            : base(MakeWriter(data, out var stored), name, stored)
        {
            _logical = data.Length;
            Compress = true;
            Parent = parent;
        }
        public override long CompressedSize => _logical;

        private static Action<Stream> MakeWriter(byte[] data, out long stored)
        {
            // Pad to whole 64 KiB blocks, like a PFS image wrapped in pfs_image.dat.
            var padded = new byte[(data.Length + 0xFFFF) & ~0xFFFF];
            Buffer.BlockCopy(data, 0, padded, 0, data.Length);
            var pfsc = new LibOrbisPkg.PFS.PFSCWriter(padded.Length);
            stored = pfsc.HeaderSize + padded.Length;
            return s => { pfsc.WritePFSCHeader(s); s.Write(padded, 0, padded.Length); };
        }
    }

    /// <summary>Builds a PKG in which the given files are stored PFSC-compressed.</summary>
    public static string BuildWithCompressedFiles(string dir, string category, string appVer, Dictionary<string, byte[]> files, params string[] compressed)
    {
        var src = Path.Combine(dir, "srcc-" + category + appVer);
        WriteSource(src, category, appVer, 0, files);
        var project = MakeProject(src);
        var props = PkgProperties.FromGp4(project, src);
        foreach (var rel in compressed)
        {
            var parts = rel.Split('/');
            var d = props.RootDir;
            for (var i = 0; i < parts.Length - 1; i++) d = d.Dirs.First(x => x.name == parts[i]);
            var old = d.Files.First(f => f.name == parts[^1]);
            d.Files[d.Files.IndexOf(old)] = new PfscFile(files[rel], parts[^1], d);
        }
        var outPath = Path.Combine(dir, $"{category}-{appVer}-compressed.pkg");
        new PkgBuilder(props).Write(outPath, _ => { });
        return outPath;
    }

    public static string BuildFromFolder(string src, string outPath)
    {
        new PkgBuilder(PkgProperties.FromGp4(MakeProject(src), src)).Write(outPath, _ => { });
        return outPath;
    }

    internal static Gp4Project MakeProject(string src)
    {
        var project = Gp4Project.Create(VolumeType.pkg_ps4_app);
        project.volume.Package.ContentId = ContentId;
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f).Replace('\\', '/');
            Dir? parent = null;
            var parts = rel.Split('/');
            for (var i = 0; i < parts.Length - 1; i++) parent = project.AddDir(parent, parts[i]);
            project.files.Items.Add(new Gp4File { OrigPath = rel, TargetPath = rel });
        }
        return project;
    }
}
