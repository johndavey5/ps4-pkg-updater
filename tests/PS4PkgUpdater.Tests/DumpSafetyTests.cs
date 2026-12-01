using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

/// <summary>Updating a game dump must update it — never delete or damage the game's files.</summary>
public class DumpSafetyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ps4dumpsafety").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static byte[] Bytes(string s, int repeat = 1) =>
        System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(s, repeat)));

    private (string Game, Dictionary<string, byte[]> Before) MakeGame()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["eboot.bin"] = Bytes("disc eboot", 100),
            ["data/level1.pak"] = Bytes("level1", 5000),
            ["data/level2.pak"] = Bytes("level2", 5000),
            ["data/movies/intro.mp4"] = Bytes("intro", 3000),
            ["sce_module/libc.prx"] = Bytes("libc", 200),
        };
        var game = TestPkgFactory.BuildFolder(_dir, "gd", "01.00", 0, files);
        var before = Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(game, f).Replace('\\', '/'), File.ReadAllBytes);
        return (game, before);
    }

    private string MakeUpdate(bool asPkg) => asPkg
        ? TestPkgFactory.Build(_dir, "gp", "01.05", 0, new() { ["eboot.bin"] = Bytes("patched eboot", 100), ["data/level1.pak"] = Bytes("LEVEL1 v2", 4000), ["data/dlc/new.pak"] = Bytes("new") })
        : TestPkgFactory.BuildFolder(_dir, "gp", "01.05", 0, new() { ["eboot.bin"] = Bytes("patched eboot", 100), ["data/level1.pak"] = Bytes("LEVEL1 v2", 4000), ["data/dlc/new.pak"] = Bytes("new") });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InPlaceUpdate_UpdatesGameFolder_KeepsEveryGameFile_AndBacksUpReplacedOnes(bool updateIsPkg)
    {
        var (game, before) = MakeGame();
        var update = MakeUpdate(updateIsPkg);

        var merger = new PkgMerger();
        var result = await merger.UpdateDumpAsync(game, update, Path.Combine(_dir, "out"), inPlace: true);

        Assert.Equal(Path.GetFullPath(game), result);
        // Updated…
        Assert.Equal(Bytes("patched eboot", 100), File.ReadAllBytes(Path.Combine(game, "eboot.bin")));
        Assert.Equal(Bytes("LEVEL1 v2", 4000), File.ReadAllBytes(Path.Combine(game, "data", "level1.pak")));
        Assert.Equal(Bytes("new"), File.ReadAllBytes(Path.Combine(game, "data", "dlc", "new.pak")));
        Assert.Equal("01.05", PkgInspector.Inspect(game).AppVersion);
        // …and nothing the update doesn't touch is gone or changed.
        foreach (var (rel, data) in before)
        {
            var path = Path.Combine(game, rel);
            Assert.True(File.Exists(path), $"{rel} was deleted");
            if (rel is not ("eboot.bin" or "data/level1.pak") && !rel.StartsWith("sce_sys/"))
                Assert.Equal(data, File.ReadAllBytes(path));
        }
        Assert.Empty(Directory.GetFiles(game, "*.ps4upd-tmp", SearchOption.AllDirectories));

        // The replaced originals are in the backup, unchanged.
        var backup = merger.BackupFolder!;
        Assert.True(Directory.Exists(backup));
        Assert.Equal(before["eboot.bin"], File.ReadAllBytes(Path.Combine(backup, "eboot.bin")));
        Assert.Equal(before["data/level1.pak"], File.ReadAllBytes(Path.Combine(backup, "data", "level1.pak")));
        Assert.False(File.Exists(Path.Combine(backup, "data", "level2.pak")));

        Assert.True(merger.LastReport!.Ok, string.Join("\n", merger.LastReport.Problems));
        Assert.Contains(merger.LastReport.Passed, p => p.Contains($"All {before.Count} original game files are still there"));
    }

    [Fact]
    public async Task InPlaceUpdate_ReplacesReadOnlyGameFiles()
    {
        var (game, _) = MakeGame();
        foreach (var f in Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.ReadOnly);
        await new PkgMerger().UpdateDumpAsync(game, MakeUpdate(false), Path.Combine(_dir, "out"), inPlace: true);
        Assert.Equal(Bytes("patched eboot", 100), File.ReadAllBytes(Path.Combine(game, "eboot.bin")));
    }

    [Fact]
    public async Task CancelledInPlaceUpdate_NeverLosesOrEmptiesGameFiles()
    {
        var (game, before) = MakeGame();
        var update = MakeUpdate(false);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p => { if (p.Stage == "Applying update" && p.Fraction > 0) cts.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PkgMerger().UpdateDumpAsync(game, update, Path.Combine(_dir, "out"), inPlace: true, progress, cts.Token));

        foreach (var rel in before.Keys)
        {
            var path = Path.Combine(game, rel);
            Assert.True(File.Exists(path), $"{rel} was deleted");
            Assert.True(new FileInfo(path).Length > 0, $"{rel} was emptied");
        }
        Assert.True(Directory.Exists(game));
        Assert.Empty(Directory.GetFiles(game, "*.ps4upd-tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RefusesFolderLayoutsThatWouldWriteIntoTheGame()
    {
        var (game, _) = MakeGame();
        var update = MakeUpdate(false);
        // Output inside the game dump.
        var ex = await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().UpdateDumpAsync(game, update, Path.Combine(game, "out"), inPlace: false));
        Assert.Contains("inside the game dump", ex.Message);
        await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().BuildPkgFromDumpAsync(game, Path.Combine(game, "out")));
        // Update dump inside the game dump.
        var nested = TestPkgFactory.BuildFolder(game, "gp", "01.05", 0, new() { ["eboot.bin"] = Bytes("p") });
        ex = await Assert.ThrowsAsync<MergeException>(() => new PkgMerger().UpdateDumpAsync(game, nested, Path.Combine(_dir, "out"), inPlace: true));
        Assert.Contains("same folder, or one is inside the other", ex.Message);
    }

    [Fact]
    public async Task CopyMode_LeavesGameDumpUntouched()
    {
        var (game, before) = MakeGame();
        var result = await new PkgMerger().UpdateDumpAsync(game, MakeUpdate(true), Path.Combine(_dir, "out"), inPlace: false);
        Assert.NotEqual(Path.GetFullPath(game), result);
        foreach (var (rel, data) in before) Assert.Equal(data, File.ReadAllBytes(Path.Combine(game, rel)));
    }

    private sealed class SyncProgress(Action<OperationProgress> a) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => a(value);
    }
}
