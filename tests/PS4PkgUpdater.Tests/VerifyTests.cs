using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

public class VerifyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ps4verify").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static byte[] Bytes(string s, int repeat = 1) =>
        System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(s, repeat)));

    // A fake "SELF": the PS4 SELF magic followed by data.
    private static byte[] Self(string body) => [0x4F, 0x15, 0x3D, 0x1D, .. Bytes(body, 50)];
    private static byte[] Elf(string body) => [0x7F, (byte)'E', (byte)'L', (byte)'F', .. Bytes(body, 50)];

    [Fact]
    public async Task Merge_IsVerified_AndReportsPass()
    {
        var game = TestPkgFactory.Build(_dir, "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = Self("base"),
            ["sce_module/libc.prx"] = Self("libc"),
            ["data/a.bin"] = Bytes("a", 5000),
        });
        var patch = TestPkgFactory.Build(_dir, "gp", "01.05", (int)SfoAttributes.SupportsNeoMode, new()
        {
            ["eboot.bin"] = Self("patched"),
            ["data/b.bin"] = Bytes("b", 3000),
        });
        var merger = new PkgMerger();
        await merger.MergeAsync(game, patch, Path.Combine(_dir, "out"));

        var r = merger.LastReport!;
        Assert.True(r.Ok, string.Join("\n", r.Problems));
        Assert.Contains(r.Passed, p => p.Contains("digests and signatures are valid"));
        Assert.Contains(r.Passed, p => p.Contains("fake-PKG keys"));
        Assert.Contains(r.Passed, p => p.Contains("keystone matches"));
        Assert.Contains(r.Passed, p => p.Contains("APP_VER 01.05"));
        Assert.Contains(r.Passed, p => p.Contains("eboot.bin is a signed SELF"));
        Assert.Contains(r.Passed, p => p.Contains("modules"));
        Assert.Contains(r.Passed, w => w.Contains("system software 5.05"));
        Assert.Empty(r.Warnings);
        Assert.True(r.FilesChecked >= 4);
    }

    [Fact]
    public async Task Verify_DetectsChangedFile_AndCorruptPackage()
    {
        var dump = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = Self("e"),
            ["data/level.pak"] = Bytes("level", 20000),
        });
        var merger = new PkgMerger();
        var pkg = await merger.BuildPkgFromDumpAsync(dump, Path.Combine(_dir, "out"));
        Assert.True(merger.LastReport!.Ok, string.Join("\n", merger.LastReport.Problems));

        // A file that differs from the package is reported.
        File.WriteAllBytes(Path.Combine(dump, "data", "level.pak"), Bytes("LEVEL", 20000));
        var r = PkgVerifier.VerifyPkg(pkg, dump, _ => false);
        Assert.Contains(r.Problems, p => p.Contains("data/level.pak differs"));

        // A damaged package (one byte flipped in the encrypted game data) is reported.
        var bytes = File.ReadAllBytes(pkg);
        bytes[^5000] ^= 0xFF;
        File.WriteAllBytes(pkg, bytes);
        File.WriteAllBytes(Path.Combine(dump, "data", "level.pak"), Bytes("level", 20000));
        var r2 = PkgVerifier.VerifyPkg(pkg, dump, _ => false);
        Assert.False(r2.Ok);
    }

    [Fact]
    public async Task Verify_WarnsAboutUnsignedElfExecutables()
    {
        var game = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Elf("e"), ["sce_module/a.prx"] = Elf("m") });
        var merger = new PkgMerger();
        await merger.BuildPkgFromDumpAsync(game, Path.Combine(_dir, "out"));
        var r = merger.LastReport!;
        Assert.True(r.Ok);
        Assert.Contains(r.Warnings, w => w.Contains("eboot.bin is a decrypted ELF"));
        Assert.Contains(r.Warnings, w => w.Contains("module(s) are decrypted ELF"));
    }

    [Fact]
    public async Task UpdateDump_IsVerified()
    {
        var game = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Self("a"), ["data/x.bin"] = Bytes("x") });
        var patch = TestPkgFactory.Build(_dir, "gp", "01.02", 0, new() { ["eboot.bin"] = Self("b"), ["data/y.bin"] = Bytes("y", 999) });
        var merger = new PkgMerger();
        var result = await merger.UpdateDumpAsync(game, patch, Path.Combine(_dir, "out"), inPlace: false);
        Assert.True(merger.LastReport!.Ok, string.Join("\n", merger.LastReport.Problems));
        Assert.Contains(merger.LastReport.Passed, p => p.Contains("files from the update are in the dump"));

        File.Delete(Path.Combine(result, "data", "y.bin"));
        var r = PkgVerifier.VerifyDump(result, PkgInspector.Inspect(patch), _ => false);
        Assert.Contains(r.Problems, p => p.Contains("data/y.bin from the update is missing"));
    }
}
