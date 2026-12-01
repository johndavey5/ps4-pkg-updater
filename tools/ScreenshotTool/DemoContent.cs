using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibOrbisPkg.GP4;
using LibOrbisPkg.PKG;
using LibOrbisPkg.SFO;

namespace ScreenshotTool;

/// <summary>Creates small, clearly-labelled demo packages / dump folders for the screenshots.</summary>
internal static class DemoContent
{
    public static string ContentIdFor(string titleId) => $"UP0000-{titleId}_00-PKGUPDATERDEMO00";

    public static void WriteFolder(string dir, string titleId, string title, string category, string appVer,
        int attribute, Dictionary<string, long> randomFiles, Color c1, Color c2)
    {
        Directory.CreateDirectory(Path.Combine(dir, "sce_sys"));
        var sfo = new ParamSfo
        {
            Values =
            [
                new IntegerValue("APP_TYPE", 1),
                new Utf8Value("APP_VER", appVer, 8),
                new IntegerValue("ATTRIBUTE", attribute),
                new Utf8Value("CATEGORY", category, 4),
                new Utf8Value("CONTENT_ID", ContentIdFor(titleId), 48),
                new IntegerValue("DOWNLOAD_DATA_SIZE", 0),
                new Utf8Value("FORMAT", "obs", 4),
                new IntegerValue("PARENTAL_LEVEL", 1),
                new Utf8Value("TITLE", title, 128),
                new Utf8Value("TITLE_ID", titleId, 12),
                new IntegerValue("SYSTEM_VER", 0x05050000),
                new Utf8Value("VERSION", "01.00", 8),
            ],
        };
        sfo.Values.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        File.WriteAllBytes(Path.Combine(dir, "sce_sys", "param.sfo"), sfo.Serialize());
        File.WriteAllBytes(Path.Combine(dir, "sce_sys", "icon0.png"), MakeIcon(title, category == "gp" ? "UPDATE " + appVer : "DEMO", c1, c2));
        File.WriteAllBytes(Path.Combine(dir, "sce_sys", "pic1.png"), MakeBackground(title, c1, c2));
        // Real game dumps contain the game's keystone (the update's one is never copied over it).
        if (category == "gd")
            File.WriteAllBytes(Path.Combine(dir, "sce_sys", "keystone"), LibOrbisPkg.Util.Crypto.CreateKeystone("00000000000000000000000000000000"));
        var rnd = new Random(titleId.GetHashCode() ^ appVer.GetHashCode());
        foreach (var (rel, size) in randomFiles)
        {
            var p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            using var f = File.Create(p);
            var buf = new byte[1 << 20];
            var first = true;
            for (long left = size; left > 0; left -= buf.Length)
            {
                rnd.NextBytes(buf);
                // Executables in a real dump are (fake-)signed SELF files: give them the SELF header.
                if (first && (rel.EndsWith("eboot.bin") || rel.EndsWith(".prx") || rel.EndsWith(".sprx")))
                    new byte[] { 0x4F, 0x15, 0x3D, 0x1D }.CopyTo(buf, 0);
                first = false;
                f.Write(buf, 0, (int)Math.Min(buf.Length, left));
            }
        }
    }

    public static string BuildPkg(string srcDir, string outPath)
    {
        var sfo = ParamSfo.FromStream(File.OpenRead(Path.Combine(srcDir, "sce_sys", "param.sfo")));
        var project = Gp4Project.Create(VolumeType.pkg_ps4_app);
        project.volume.Package.ContentId = ((Utf8Value)sfo["CONTENT_ID"]).Value;
        foreach (var f in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcDir, f).Replace('\\', '/');
            Dir? parent = null;
            var parts = rel.Split('/');
            for (var i = 0; i < parts.Length - 1; i++) parent = project.AddDir(parent, parts[i]);
            project.files.Items.Add(new Gp4File { OrigPath = rel, TargetPath = rel });
        }
        new PkgBuilder(PkgProperties.FromGp4(project, srcDir)).Write(outPath, _ => { });
        return outPath;
    }

    /// <summary>1920x1080 background art (pic1.png) with diagonal stripes and the title.</summary>
    private static byte[] MakeBackground(string title, Color c1, Color c2)
    {
        const int W = 1920, H = 1080;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(c1, c2, 30), null, new Rect(0, 0, W, H));
            var stripe = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 3);
            for (var x = -H; x < W; x += 36) dc.DrawLine(stripe, new Point(x, H), new Point(x + H, 0));
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
            var t = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 260,
                new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1);
            dc.DrawText(t, new Point(80, H / 2.0 - t.Height / 2 - 120));
        }
        var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] MakeIcon(string title, string tag, Color c1, Color c2)
    {
        const int S = 512;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(c1, c2, 45), null, new Rect(0, 0, S, S));
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var t = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 54, Brushes.White, 1)
            { MaxTextWidth = S - 60, TextAlignment = TextAlignment.Center };
            dc.DrawText(t, new Point(30, S / 2.0 - t.Height / 2 - 30));
            var tg = new FormattedText(tag, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 30,
                new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 1) { MaxTextWidth = S - 60, TextAlignment = TextAlignment.Center };
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), null, new Rect(S / 2.0 - 150, S - 130, 300, 60), 30, 30);
            dc.DrawText(tg, new Point(30, S - 130 + (60 - tg.Height) / 2));
        }
        var bmp = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
