using LibOrbisPkg.PKG;
using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

/// <summary>
/// Regression test for "Playgo Chunk hash file was not allocated enough space": the PKG builder must
/// reserve enough room for playgo-chunk.sha even when the package's header area ends right at a
/// 512 KiB boundary (happens with big games and games with many sce_sys files).
/// </summary>
public class PlayGoSizeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ps4playgo").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public async Task BuildsPkgsWhoseHeaderAreaEndsNearA512KiBBoundary()
    {
        // Probe: where does the last sce_sys entry (pic1.png) start, and how much room did playgo-chunk.sha get?
        var probe = Build(16);
        Pkg pkg;
        using (var fs = File.OpenRead(probe)) pkg = new PkgReader(fs).ReadPkg();
        var pic1 = pkg.Metas.Metas.First(m => m.id == EntryId.PIC1_PNG);
        var sha = pkg.Metas.Metas.First(m => m.id == EntryId.PLAYGO_CHUNK_SHA);
        long fixedBeforePic1 = pic1.DataOffset - ((sha.DataSize + 15) & ~15);
        const long Boundary = 0x80000;
        var nextBoundary = (fixedBeforePic1 / Boundary + 1) * Boundary;

        // Sweep pic1.png sizes so the header area (without the hash table) ends from 400 bytes before
        // to 64 bytes after a 512 KiB boundary — every one of these must build.
        var failures = new List<string>();
        for (var end = nextBoundary - 400; end <= nextBoundary + 64; end += 16)
        {
            var size = (int)(end - fixedBeforePic1);
            try
            {
                var (path, report) = BuildVerified(size);
                Assert.True(PkgInspector.Inspect(path).IsFakePkg);
                if (!report.Ok) failures.Add($"pic1.png {size} bytes: {string.Join("; ", report.Problems)}");
                File.Delete(path);
            }
            catch (Exception ex) { failures.Add($"pic1.png {size} bytes: {ex.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(5)));
        await Task.CompletedTask;
    }

    private int _n;
    private string Build(int pic1Size) => Build(pic1Size, verify: false).Path;

    private (string Path, VerifyReport Report) BuildVerified(int pic1Size)
    {
        var (path, report) = Build(pic1Size, verify: true);
        return (path, report!);
    }

    private (string Path, VerifyReport? Report) Build(int pic1Size, bool verify)
    {
        var dump = TestPkgFactory.BuildFolder(Path.Combine(_dir, $"d{_n++}"), "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = [0x4F, 0x15, 0x3D, 0x1D, 1, 2, 3],
            ["sce_sys/pic1.png"] = new byte[pic1Size],
        });
        var merger = new PkgMerger { Verify = verify };
        var path = merger.BuildPkgFromDumpAsync(dump, Path.Combine(_dir, "out")).GetAwaiter().GetResult();
        return (path, merger.LastReport);
    }
}
