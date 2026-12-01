using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using LibOrbisPkg.PFS;
using LibOrbisPkg.PKG;
using PS4PkgUpdater.Core;
using Xunit;

namespace PS4PkgUpdater.Tests;

/// <summary>
/// PKGs made with the official tools list every block of a file in the unsigned inner PFS, and blocks
/// can be out of order. Reading them must work (was: "Unsigned PFS images probably shouldn't have
/// noncontiguous blocks").
/// </summary>
public class PfsBlockListTests : IDisposable
{
    private const int BlockSize = 0x10000;
    private const int DinodeSize = 0xA8, BlocksField = 0x60, DirectField = 0x64, IndirectField = 0x94;
    private readonly string _dir = Directory.CreateTempSubdirectory("ps4pfsblocks").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>Data whose every 64 KiB block is different, so any block mix-up is visible.</summary>
    private static byte[] Blocks(int count) =>
        Enumerable.Range(0, count * BlockSize).Select(i => (byte)(i / BlockSize * 37 + i % 251)).ToArray();

    private (byte[] Image, string Path) BuildInnerPfs(Dictionary<string, byte[]> files)
    {
        var src = Path.Combine(_dir, "src" + Guid.NewGuid().ToString("N")[..6]);
        TestPkgFactory.WriteSource(src, "gd", "01.00", 0, files);
        var props = PkgProperties.FromGp4(TestPkgFactory.MakeProject(src), src);
        var builder = new PfsBuilder(PfsProperties.MakeInnerPFSProps(props), _ => { });
        using var ms = new MemoryStream();
        builder.WriteImage(ms);
        return (ms.ToArray(), Path.Combine(_dir, "inner.pfs"));
    }

    private static (PfsReader.File File, Dictionary<string, byte[]> All) Read(string path, string rel)
    {
        using var mmf = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        using var va = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        var pfs = new PfsReader(va);
        var all = new Dictionary<string, byte[]>();
        PfsReader.File? target = null;
        foreach (var f in pfs.GetAllFiles())
        {
            var name = f.FullName[7..];
            using var ms = new MemoryStream();
            PfsFiles.ReadAll(f, (b, n) => ms.Write(b, 0, n));
            all[name] = ms.ToArray();
            if (name == rel) target = f;
        }
        return (target!, all);
    }

    private static int DinodePos(uint ino) => BlockSize * (1 + (int)(ino / (BlockSize / DinodeSize))) + (int)(ino % (BlockSize / DinodeSize)) * DinodeSize;

    private static void SwapBlocks(byte[] img, int a, int b)
    {
        var tmp = img.AsSpan(a * BlockSize, BlockSize).ToArray();
        img.AsSpan(b * BlockSize, BlockSize).CopyTo(img.AsSpan(a * BlockSize));
        tmp.CopyTo(img.AsSpan(b * BlockSize));
    }

    [Fact]
    public void ReadsUnsignedPfsWithExplicitOutOfOrderDirectBlocks()
    {
        var data = Blocks(3);
        var (img, path) = BuildInnerPfs(new() { ["eboot.bin"] = [1, 2, 3], ["data/big.bin"] = data });
        File.WriteAllBytes(path, img);
        var (f, before) = Read(path, "data/big.bin");
        var start = (int)(f.offset / BlockSize);

        // Store blocks 1 and 2 the other way round and list them explicitly, like the official tools can.
        SwapBlocks(img, start + 1, start + 2);
        var d = DinodePos(f.ino);
        BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(d + DirectField + 4), start + 2);
        BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(d + DirectField + 8), start + 1);
        File.WriteAllBytes(path, img);

        var (_, after) = Read(path, "data/big.bin");
        Assert.Equal(data, after["data/big.bin"]);
        Assert.Equal(before["eboot.bin"], after["eboot.bin"]);
    }

    [Fact]
    public void ReadsUnsignedPfsFileWithSingleIndirectBlockList()
    {
        const int count = 20; // > 12 direct blocks: needs the single-indirect table
        var data = Blocks(count);
        var (img, path) = BuildInnerPfs(new() { ["eboot.bin"] = [1], ["data/huge.bin"] = data });
        File.WriteAllBytes(path, img);
        var (f, _) = Read(path, "data/huge.bin");
        var start = (int)(f.offset / BlockSize);

        // Block list: start..start+19, with the last two blocks stored swapped.
        var list = Enumerable.Range(start, count).ToArray();
        (list[18], list[19]) = (list[19], list[18]);
        SwapBlocks(img, start + 18, start + 19);

        // Append one block holding the indirect table (plain 4-byte block numbers in unsigned images).
        var tableBlock = img.Length / BlockSize;
        Array.Resize(ref img, img.Length + BlockSize);
        for (var i = 12; i < count; i++)
            BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(tableBlock * BlockSize + (i - 12) * 4), list[i]);

        var d = DinodePos(f.ino);
        for (var i = 0; i < 12; i++) BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(d + DirectField + i * 4), list[i]);
        BinaryPrimitives.WriteInt32LittleEndian(img.AsSpan(d + IndirectField), tableBlock);
        Assert.Equal((uint)count, BinaryPrimitives.ReadUInt32LittleEndian(img.AsSpan(d + BlocksField)));
        File.WriteAllBytes(path, img);

        var (_, after) = Read(path, "data/huge.bin");
        Assert.Equal(data, after["data/huge.bin"]);
    }
}
