using LibOrbisPkg.PFS;
using LibOrbisPkg.Util;

namespace PS4PkgUpdater.Core;

/// <summary>
/// Reads files from a PS4 PFS image correctly, including files stored PFSC-compressed.
/// (LibOrbisPkg names are inverted: <c>size</c> is the stored size, <c>compressed_size</c> the real size.
/// Its own File.Save() writes compressed files as-is by default and sizes the output by the stored size.)
/// </summary>
public static class PfsFiles
{
    /// <summary>True when the file is stored PFSC-compressed.</summary>
    public static bool IsCompressed(PfsReader.File f) => f.compressed_size != 0 && f.compressed_size != f.size;

    /// <summary>The file's real (decompressed) length.</summary>
    public static long Length(PfsReader.File f) => IsCompressed(f) ? f.compressed_size : f.size;

    /// <summary>Opens the file's real (decompressed) contents.</summary>
    public static IMemoryReader Open(PfsReader.File f)
    {
        var view = f.GetView();
        return IsCompressed(f) ? new PFSCReader(view) : view;
    }

    /// <summary>Writes the file's real contents to <paramref name="path"/> (replacing any existing file).</summary>
    public static void Save(PfsReader.File f, string path)
    {
        using var reader = Open(f);
        var length = Length(f);
        var buf = new byte[1 << 20];
        using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        output.SetLength(length);
        for (long pos = 0; pos < length;)
        {
            var n = (int)Math.Min(buf.Length, length - pos);
            reader.Read(pos, buf, 0, n);
            output.Write(buf, 0, n);
            pos += n;
        }
    }

    /// <summary>Streams the file's real contents into <paramref name="sink"/> (e.g. a hash).</summary>
    public static void ReadAll(PfsReader.File f, Action<byte[], int> sink)
    {
        using var reader = Open(f);
        var length = Length(f);
        var buf = new byte[1 << 20];
        for (long pos = 0; pos < length;)
        {
            var n = (int)Math.Min(buf.Length, length - pos);
            reader.Read(pos, buf, 0, n);
            sink(buf, n);
            pos += n;
        }
    }
}
