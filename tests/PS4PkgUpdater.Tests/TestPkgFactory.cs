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

    private static void WriteSource(string src, string category, string appVer, int attribute, Dictionary<string, byte[]> files)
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

    public static string BuildFromFolder(string src, string outPath)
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
        new PkgBuilder(PkgProperties.FromGp4(project, src)).Write(outPath, _ => { });
        return outPath;
    }
}
