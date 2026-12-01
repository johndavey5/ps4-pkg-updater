using System.IO.MemoryMappedFiles;
using LibOrbisPkg.PFS;
using LibOrbisPkg.PKG;
using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

public class MergeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ps4pkgtest").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static byte[] Bytes(string s, int repeat = 1) =>
        System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(s, repeat)));

    [Fact]
    public void Inspect_ReadsSfoAndDetectsPro()
    {
        var game = TestPkgFactory.Build(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Bytes("base") });
        var patch = TestPkgFactory.Build(_dir, "gp", "01.05", (int)SfoAttributes.SupportsNeoMode, new() { ["eboot.bin"] = Bytes("patched") });

        var g = PkgInspector.Inspect(game);
        Assert.Equal("TEST00001", g.TitleId);
        Assert.Equal("Updater Test Game", g.Title);
        Assert.True(g.IsApplication);
        Assert.True(g.IsFakePkg);
        Assert.False(g.IsPs4ProEnhanced);
        Assert.NotNull(g.Icon);
        Assert.Equal("5.05", g.SystemVersionText);

        var p = PkgInspector.Inspect(patch);
        Assert.True(p.IsPatch);
        Assert.True(p.IsPs4ProEnhanced);
        Assert.Equal("01.05", p.AppVersion);
    }

    [Fact]
    public void FindEntry_LocatesParamSfoFromHeaderBytes()
    {
        var patch = TestPkgFactory.Build(_dir, "gp", "01.05", (int)SfoAttributes.SupportsNeoMode, new() { ["eboot.bin"] = Bytes("x") });
        var bytes = File.ReadAllBytes(patch);
        var loc = PkgInspector.FindEntry(bytes.AsSpan(0, 0x10000), 0x1000);
        Assert.NotNull(loc);
        var (attrs, ver) = PkgInspector.ParseSfo(bytes.AsSpan((int)loc!.Value.Offset, loc.Value.Size).ToArray());
        Assert.True(attrs.HasFlag(SfoAttributes.SupportsNeoMode));
        Assert.Equal("01.05", ver);
    }

    [Fact]
    public async Task Merge_ProducesGameWithPatchApplied()
    {
        var game = TestPkgFactory.Build(_dir, "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = Bytes("base eboot", 5000),
            ["data/level1.bin"] = Bytes("level one", 3000),
            ["data/keep.txt"] = Bytes("unchanged"),
        });
        var patch = TestPkgFactory.Build(_dir, "gp", "01.05", (int)SfoAttributes.SupportsNeoMode, new()
        {
            ["eboot.bin"] = Bytes("PATCHED eboot", 6000),
            ["data/level1.bin"] = Bytes("level one v2", 2000),
            ["data/pro/textures4k.bin"] = Bytes("4k", 10000),
        });

        var outDir = Path.Combine(_dir, "out");
        var result = await new PkgMerger().MergeAsync(game, patch, outDir);

        var merged = PkgInspector.Inspect(result);
        Assert.Equal("gd", merged.Category);
        Assert.Equal("01.05", merged.AppVersion);
        Assert.True(merged.IsPs4ProEnhanced);
        Assert.True(merged.IsFakePkg);
        Assert.Equal(TestPkgFactory.ContentId, merged.ContentId);

        var files = ReadAllFiles(result);
        Assert.Equal(Bytes("PATCHED eboot", 6000), files["eboot.bin"]);
        Assert.Equal(Bytes("level one v2", 2000), files["data/level1.bin"]);
        Assert.Equal(Bytes("unchanged"), files["data/keep.txt"]);
        Assert.Equal(Bytes("4k", 10000), files["data/pro/textures4k.bin"]);
        Assert.Empty(Directory.GetDirectories(outDir)); // work dir cleaned up
    }

    [Fact]
    public async Task PkgWithUnknownKeys_IsReportedAsNotDecryptable()
    {
        var game = TestPkgFactory.Build(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Bytes("base") });
        var patch = TestPkgFactory.Build(_dir, "gp", "01.05", 0, new() { ["eboot.bin"] = Bytes("patched") });

        // Simulate a retail PKG: scramble the image key and the passcode digest so the fake keys no longer work.
        Pkg pkg;
        using (var fs = File.OpenRead(patch)) pkg = new PkgReader(fs).ReadPkg();
        var imageKey = pkg.Metas.Metas.First(m => m.id == EntryId.IMAGE_KEY);
        var entryKeys = pkg.Metas.Metas.First(m => m.id == EntryId.ENTRY_KEYS);
        using (var fs = File.OpenWrite(patch))
        {
            var junk = new byte[imageKey.DataSize];
            new Random(1).NextBytes(junk);
            fs.Position = imageKey.DataOffset;
            fs.Write(junk);
            fs.Position = entryKeys.DataOffset + 0x20; // digest of derived key 0 (passcode check)
            fs.Write(junk, 0, 32);
        }

        var info = PkgInspector.Inspect(patch);
        Assert.False(info.IsFakePkg);
        var ex = await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().MergeAsync(game, patch, Path.Combine(_dir, "out")));
        Assert.Contains("retail", ex.Message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Merge_SupportsDecryptedDumpFolders(bool gameIsFolder, bool updateIsFolder)
    {
        var baseFiles = new Dictionary<string, byte[]> { ["eboot.bin"] = Bytes("disc eboot", 100), ["data/a.bin"] = Bytes("a") };
        var patchFiles = new Dictionary<string, byte[]> { ["eboot.bin"] = Bytes("patched eboot", 100), ["data/b.bin"] = Bytes("b") };
        var game = gameIsFolder
            ? TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, baseFiles)
            : TestPkgFactory.Build(_dir, "gd", "01.00", 0, baseFiles);
        var patch = updateIsFolder
            ? TestPkgFactory.BuildFolder(_dir, "gp", "01.02", (int)SfoAttributes.SupportsNeoMode, patchFiles)
            : TestPkgFactory.Build(_dir, "gp", "01.02", (int)SfoAttributes.SupportsNeoMode, patchFiles);

        var g = PkgInspector.Inspect(game);
        Assert.Equal(gameIsFolder, g.IsFolder);
        Assert.True(g.IsReadable);
        Assert.Equal("TEST00001", g.TitleId);

        var result = await new PkgMerger().MergeAsync(game, patch, Path.Combine(_dir, "out"));
        var merged = PkgInspector.Inspect(result);
        Assert.Equal("01.02", merged.AppVersion);
        Assert.True(merged.IsPs4ProEnhanced);
        var files = ReadAllFiles(result);
        Assert.Equal(Bytes("patched eboot", 100), files["eboot.bin"]);
        Assert.Equal(Bytes("a"), files["data/a.bin"]);
        Assert.Equal(Bytes("b"), files["data/b.bin"]);
    }

    [Fact]
    public void InspectFolder_FindsDumpRootFromParentSceSysOrParamSfo()
    {
        var parent = Path.Combine(_dir, "My Dumps");
        Directory.CreateDirectory(parent);
        var dump = TestPkgFactory.BuildFolder(parent, "gp", "01.02", 0, new() { ["eboot.bin"] = Bytes("x") });

        foreach (var pick in new[] { dump, parent, _dir, Path.Combine(dump, "sce_sys"), Path.Combine(dump, "sce_sys", "param.sfo"), dump + "\\" })
        {
            var info = PkgInspector.Inspect(pick.Replace('\\', Path.DirectorySeparatorChar));
            Assert.True(info.IsFolder);
            Assert.Equal(Path.GetFullPath(dump), info.FilePath);
            Assert.True(info.IsPatch);
        }
    }

    [Fact]
    public void InspectFolder_AsksToChooseWhenSeveralDumps()
    {
        TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Bytes("a") });
        TestPkgFactory.BuildFolder(_dir, "gp", "01.02", 0, new() { ["eboot.bin"] = Bytes("b") });
        var ex = Assert.Throws<PkgFormatException>(() => PkgInspector.Inspect(_dir));
        Assert.Contains("several dumps", ex.Message);
    }

    [Fact]
    public void Validate_ExplainsSwappedInputs()
    {
        var game = new PkgInfo { FilePath = "a", ContentId = "x", TitleId = "CUSA00001", Category = "gd", IsFolder = true };
        var patch = new PkgInfo { FilePath = "b", ContentId = "x", TitleId = "CUSA00001", Category = "gp", IsFolder = true };
        Assert.Null(PkgMerger.Validate(game, patch));
        Assert.Contains("is a game, not an update", PkgMerger.Validate(game, game));
        Assert.Contains("contains an update", PkgMerger.Validate(patch, patch));
    }

    [Theory]
    [InlineData(false, false)] // game folder + update folder -> new folder
    [InlineData(false, true)]  // game folder + update fPKG   -> new folder
    [InlineData(true, false)]  // game folder + update folder -> in place
    [InlineData(true, true)]   // game folder + update fPKG   -> in place
    public async Task UpdateDump_AppliesUpdateToDumpFolder(bool inPlace, bool updateIsPkg)
    {
        var game = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = Bytes("disc eboot", 50),
            ["data/keep.bin"] = Bytes("keep"),
            ["sce_sys/keystone"] = Bytes("GAME KEYSTONE"),
        });
        var patchFiles = new Dictionary<string, byte[]>
        {
            ["eboot.bin"] = Bytes("patched eboot", 50),
            ["data/new.bin"] = Bytes("new"),
            ["sce_sys/changeinfo/changeinfo.xml"] = Bytes("<changeinfo/>"),
        };
        string update;
        if (updateIsPkg) update = TestPkgFactory.Build(_dir, "gp", "01.02", (int)SfoAttributes.SupportsNeoMode, patchFiles);
        else
        {
            patchFiles["sce_sys/keystone"] = Bytes("PATCH KEYSTONE");
            update = TestPkgFactory.BuildFolder(_dir, "gp", "01.02", (int)SfoAttributes.SupportsNeoMode, patchFiles);
            File.WriteAllBytes(Path.Combine(update, "sce_sys", "playgo-chunk.dat"), Bytes("PATCH PLAYGO"));
        }
        var gamePlaygo = File.ReadAllBytes(Path.Combine(game, "sce_sys", "playgo-chunk.dat"));

        var outDir = Path.Combine(_dir, "out");
        var result = await new PkgMerger().UpdateDumpAsync(game, update, outDir, inPlace);

        if (inPlace) Assert.Equal(Path.GetFullPath(game), result);
        else
        {
            Assert.StartsWith(outDir, result);
            Assert.Equal(Bytes("disc eboot", 50), File.ReadAllBytes(Path.Combine(game, "eboot.bin"))); // original untouched
        }
        Assert.Equal(Bytes("patched eboot", 50), File.ReadAllBytes(Path.Combine(result, "eboot.bin")));
        Assert.Equal(Bytes("keep"), File.ReadAllBytes(Path.Combine(result, "data", "keep.bin")));
        Assert.Equal(Bytes("new"), File.ReadAllBytes(Path.Combine(result, "data", "new.bin")));
        Assert.True(File.Exists(Path.Combine(result, "sce_sys", "changeinfo", "changeinfo.xml")));
        Assert.Equal(Bytes("GAME KEYSTONE"), File.ReadAllBytes(Path.Combine(result, "sce_sys", "keystone")));
        Assert.Equal(gamePlaygo, File.ReadAllBytes(Path.Combine(result, "sce_sys", "playgo-chunk.dat")));

        var info = PkgInspector.Inspect(result);
        Assert.True(info.IsFolder);
        Assert.True(info.IsApplication);
        Assert.Equal("01.02", info.AppVersion);
        Assert.True(info.IsPs4ProEnhanced);
    }

    [Fact]
    public async Task UpdateDump_FromFakePkgGame_WritesNewFolder()
    {
        var game = TestPkgFactory.Build(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Bytes("a", 10) });
        var update = TestPkgFactory.BuildFolder(_dir, "gp", "01.02", 0, new() { ["data/x.bin"] = Bytes("x") });
        var result = await new PkgMerger().UpdateDumpAsync(game, update, Path.Combine(_dir, "out"), inPlace: false);
        Assert.Equal(Bytes("a", 10), File.ReadAllBytes(Path.Combine(result, "eboot.bin")));
        Assert.Equal(Bytes("x"), File.ReadAllBytes(Path.Combine(result, "data", "x.bin")));
        Assert.Equal("01.02", PkgInspector.Inspect(result).AppVersion);
        await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().UpdateDumpAsync(game, update, _dir, inPlace: true));
    }

    [Fact]
    public async Task BuildPkgFromDump_CreatesDecryptablePkgWithAllFiles()
    {
        var dump = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", (int)SfoAttributes.SupportsNeoMode, new()
        {
            ["eboot.bin"] = Bytes("disc eboot", 500),
            ["data/level.pak"] = Bytes("level", 3000),
            ["sce_sys/keystone"] = Bytes("RETAIL KEYSTONE FROM THE CONSOLE"),
        });
        var before = Directory.GetFiles(dump, "*", SearchOption.AllDirectories).Length;

        var pkg = await new PkgMerger().BuildPkgFromDumpAsync(dump, Path.Combine(_dir, "out"));

        Assert.EndsWith("UP0000-TEST00001_00-PS4PKGUPDATER000-A0100-V0100.pkg", pkg);
        var info = PkgInspector.Inspect(pkg);
        Assert.True(info.IsFakePkg);
        Assert.True(info.IsApplication);
        Assert.True(info.IsPs4ProEnhanced);
        Assert.Equal("01.00", info.AppVersion);
        var files = ReadAllFiles(pkg);
        Assert.Equal(Bytes("disc eboot", 500), files["eboot.bin"]);
        Assert.Equal(Bytes("level", 3000), files["data/level.pak"]);
        Assert.Equal(before, Directory.GetFiles(dump, "*", SearchOption.AllDirectories).Length); // dump untouched
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "out"), "*.tmp"));
    }

    [Fact]
    public async Task ContentIdOverride_IsUsedForPackageAndParamSfo()
    {
        const string newId = "EP0000-TEST00001_00-MYCUSTOMID000000";
        var dump = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, new() { ["eboot.bin"] = Bytes("e") });
        var sfoBefore = File.ReadAllBytes(Path.Combine(dump, "sce_sys", "param.sfo"));
        var pkg = await new PkgMerger().BuildPkgFromDumpAsync(dump, Path.Combine(_dir, "out1"), contentIdOverride: newId);
        var info = PkgInspector.Inspect(pkg);
        Assert.Equal(newId, info.ContentId);
        Assert.Equal("Europe", info.Region);
        Assert.StartsWith(newId, Path.GetFileName(pkg));
        Assert.Equal(sfoBefore, File.ReadAllBytes(Path.Combine(dump, "sce_sys", "param.sfo"))); // dump untouched

        var patch = TestPkgFactory.BuildFolder(_dir, "gp", "01.02", 0, new() { ["eboot.bin"] = Bytes("p") });
        var merged = await new PkgMerger().MergeAsync(dump, patch, Path.Combine(_dir, "out2"), contentIdOverride: newId);
        Assert.Equal(newId, PkgInspector.Inspect(merged).ContentId);

        await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().BuildPkgFromDumpAsync(dump, _dir, contentIdOverride: "bad"));
    }

    [Fact]
    public async Task BuildPkgFromDump_RejectsUpdateDumps()
    {
        var patch = TestPkgFactory.BuildFolder(_dir, "gp", "01.02", 0, new() { ["eboot.bin"] = Bytes("p") });
        var ex = await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().BuildPkgFromDumpAsync(patch, _dir));
        Assert.Contains("update", ex.Message);
    }

    [Fact]
    public void InspectFolder_RejectsNonDumpFolder()
    {
        var empty = Path.Combine(_dir, "empty");
        Directory.CreateDirectory(empty);
        var ex = Assert.Throws<PkgFormatException>(() => PkgInspector.Inspect(empty));
        Assert.Contains("sce_sys", ex.Message);
    }

    [Fact]
    public async Task Merge_DecompressesCompressedFiles()
    {
        // Many real PKGs store files PFSC-compressed inside the PFS. They must come out decompressed,
        // otherwise the merged game contains compressed blobs where the game expects real files.
        var big = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
        var game = TestPkgFactory.BuildWithCompressedFiles(_dir, "gd", "01.00", new()
        {
            ["eboot.bin"] = Bytes("eboot", 100),
            ["data/big.bin"] = big,
        }, "data/big.bin");
        Assert.NotEqual(big.Length, RawStoredSize(game, "data/big.bin")); // really stored compressed
        var patch = TestPkgFactory.Build(_dir, "gp", "01.01", 0, new() { ["eboot.bin"] = Bytes("patched", 100) });

        var merged = await new PkgMerger().MergeAsync(game, patch, Path.Combine(_dir, "out"));
        var files = ReadAllFiles(merged);
        Assert.Equal(big, files["data/big.bin"]);
        Assert.Equal(Bytes("patched", 100), files["eboot.bin"]);

        var dump = await new PkgMerger().UpdateDumpAsync(game, patch, Path.Combine(_dir, "out2"), inPlace: false);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(dump, "data", "big.bin")));
    }

    private static long RawStoredSize(string pkgPath, string rel)
    {
        using var mmf = MemoryMappedFile.CreateFromFile(pkgPath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        Pkg pkg;
        using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read)) pkg = new PkgReader(s).ReadPkg();
        using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
        var outer = new PfsReader(va, pkg.Header.pfs_flags, pkg.GetEkpfs());
        using var view = outer.GetFile("pfs_image.dat").GetView();
        var inner = new PfsReader(new PFSCReader(view));
        return inner.GetURoot().GetAllFiles().First(f => f.FullName == "/uroot/" + rel).size;
    }

    [Fact]
    public void Validate_RejectsMismatchedTitles()
    {
        var game = new PkgInfo { FilePath = "a", ContentId = "x", TitleId = "CUSA00001", Category = "gd", IsFakePkg = true };
        var upd = new PkgInfo { FilePath = "b", ContentId = "y", TitleId = "CUSA00002", Category = "gp", IsFakePkg = true };
        Assert.Contains("do not match", PkgMerger.Validate(game, upd));
        var retail = new PkgInfo { FilePath = "b", ContentId = "y", TitleId = "CUSA00001", Category = "gp", IsFakePkg = false };
        Assert.Contains("retail", PkgMerger.Validate(game, retail));
    }

    private static Dictionary<string, byte[]> ReadAllFiles(string pkgPath)
    {
        using var mmf = MemoryMappedFile.CreateFromFile(pkgPath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        Pkg pkg;
        using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read)) pkg = new PkgReader(s).ReadPkg();
        using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
        var outer = new PfsReader(va, pkg.Header.pfs_flags, pkg.GetEkpfs() ?? LibOrbisPkg.Util.Crypto.ComputeKeys(pkg.Header.content_id, PkgInspector.ZeroPasscode, 1));
        using var view = outer.GetFile("pfs_image.dat").GetView();
        var inner = new PfsReader(new PFSCReader(view));
        var result = new Dictionary<string, byte[]>();
        var tmp = Path.GetTempFileName();
        foreach (var f in inner.GetURoot().GetAllFiles())
        {
            PfsFiles.Save(f, tmp);
            result[f.FullName[7..]] = File.ReadAllBytes(tmp);
        }
        File.Delete(tmp);
        return result;
    }
}
