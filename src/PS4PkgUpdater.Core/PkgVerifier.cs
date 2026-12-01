using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using LibOrbisPkg.PFS;
using LibOrbisPkg.PKG;
using LibOrbisPkg.SFO;
using LibOrbisPkg.Util;

namespace PS4PkgUpdater.Core;

/// <summary>Result of verifying a built PKG or an updated dump folder.</summary>
public sealed class VerifyReport
{
    public List<string> Passed { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Problems { get; } = new();
    public int FilesChecked { get; set; }
    public long BytesChecked { get; set; }

    /// <summary>True when nothing was found that would stop the package from installing or the game from starting.</summary>
    public bool Ok => Problems.Count == 0;

    public string Summary => Ok
        ? $"Verified: {FilesChecked} files ({Format.Bytes(BytesChecked)}) match, {Passed.Count} checks passed" +
          (Warnings.Count > 0 ? $", {Warnings.Count} warning(s)" : "")
        : $"Verification found {Problems.Count} problem(s)";
}

/// <summary>
/// Checks a merged / built PKG (or an updated dump folder) for the things that stop merged games from
/// installing or booting: broken digests, wrong keys, a bad param.sfo, missing or unsigned executables,
/// and files that differ from what was meant to go in. It cannot run the game — that needs a console.
/// </summary>
public static class PkgVerifier
{
    private const uint SelfMagic = 0x4F153D1D; // PS4 SELF / fake SELF ("fSELF")
    private const uint ElfMagic = 0x7F454C46;

    /// <summary>
    /// Verifies a PKG built from <paramref name="sourceDir"/>: every file in the folder (except those
    /// <paramref name="skip"/> says the builder replaces) must be in the PKG with identical contents.
    /// </summary>
    public static VerifyReport VerifyPkg(string pkgPath, string sourceDir, Func<string, bool> skip,
        string? expectedAppVer = null, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var r = new VerifyReport();
        using var mmf = MemoryMappedFile.CreateFromFile(pkgPath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        Pkg pkg;
        using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read))
            pkg = new PkgReader(s).ReadPkg();

        // 1. Package structure: digests and signatures.
        progress?.Report(new("Verifying package digests", 0.01));
        using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read))
        {
            int ok = 0, fail = 0;
            foreach (var v in new PkgValidator(pkg).Validations(s))
            {
                ct.ThrowIfCancellationRequested();
                switch (v.Validate())
                {
                    case PkgValidator.ValidationResult.Ok: ok++; break;
                    case PkgValidator.ValidationResult.Fail: fail++; r.Problems.Add($"Package {v.Type.ToString().ToLowerInvariant()} '{v.Name}' is invalid."); break;
                }
            }
            if (fail == 0) r.Passed.Add($"All {ok} package digests and signatures are valid.");
        }
        if (pkg.Header.content_type != ContentType.GD)
            r.Problems.Add($"The package type is {pkg.Header.content_type}, not a game (GD).");

        // 2. Keys: a fake PKG must open with the zero passcode / fake keys.
        var ekpfs = PkgInspector.GetEkpfs(pkg);
        if (ekpfs == null) { r.Problems.Add("The package can't be decrypted with the fake-PKG keys."); return r; }
        r.Passed.Add("Decrypts with the fake-PKG keys (installs on consoles that accept fake PKGs).");

        // 3. param.sfo
        var sfo = pkg.ParamSfo?.ParamSfo;
        if (sfo == null) r.Problems.Add("The package has no param.sfo.");
        else CheckParamSfo(r, sfo, pkg.Header.content_id, expectedAppVer);

        // 4. Files inside the PFS.
        using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
        var outer = new PfsReader(va, pkg.Header.pfs_flags, ekpfs);
        using var innerView = outer.GetFile("pfs_image.dat").GetView();
        var inner = new PfsReader(new PFSCReader(innerView));
        var pfsFiles = inner.GetURoot().GetAllFiles()
            .ToDictionary(f => f.FullName.StartsWith("/uroot/") ? f.FullName[7..] : f.FullName.TrimStart('/'), StringComparer.Ordinal);

        if (pfsFiles.TryGetValue("sce_sys/keystone", out var keystone))
        {
            var ks = ReadAll(keystone);
            if (ks.SequenceEqual(Crypto.CreateKeystone(PkgInspector.ZeroPasscode))) r.Passed.Add("sce_sys/keystone matches the package passcode.");
            else r.Problems.Add("sce_sys/keystone does not match the package passcode — the game would not start.");
        }
        else r.Problems.Add("sce_sys/keystone is missing — the game would not start.");

        CheckExecutables(r, pfsFiles.ToDictionary(kv => kv.Key, kv => (Func<byte[]>)(() => ReadHead(kv.Value))));

        var expected = Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Select(f => (Path: f, Rel: Path.GetRelativePath(sourceDir, f).Replace('\\', '/')))
            .Where(x => !skip(x.Rel) && !IsPkgEntry(x.Rel))
            .ToList();
        long total = Math.Max(1, expected.Sum(x => new FileInfo(x.Path).Length)), done = 0;
        var mismatches = 0;
        foreach (var (path, rel) in expected)
        {
            ct.ThrowIfCancellationRequested();
            var len = new FileInfo(path).Length;
            if (!pfsFiles.TryGetValue(rel, out var f))
            {
                if (++mismatches <= 20) r.Problems.Add($"{rel} is missing from the package.");
            }
            else if (PfsFiles.Length(f) != len)
            {
                if (++mismatches <= 20) r.Problems.Add($"{rel} has the wrong size ({PfsFiles.Length(f)} bytes, expected {len}).");
            }
            else if (!HashFile(path).AsSpan().SequenceEqual(HashPfs(f)))
            {
                if (++mismatches <= 20) r.Problems.Add($"{rel} differs from the source file.");
            }
            else
            {
                r.FilesChecked++;
                r.BytesChecked += len;
            }
            done += len;
            progress?.Report(new("Verifying files", 0.05 + 0.95 * done / total, rel, done, total));
        }
        if (mismatches > 20) r.Problems.Add($"…and {mismatches - 20} more files differ.");
        if (mismatches == 0) r.Passed.Add($"All {r.FilesChecked} game files are in the package and match byte for byte (SHA-256).");
        return r;
    }

    /// <summary>
    /// Verifies a dump folder that an update was applied to: the update's files must be in it with identical
    /// contents, param.sfo must describe the updated game, and the executables must be signed.
    /// </summary>
    public static VerifyReport VerifyDump(string dumpDir, PkgInfo update, Func<string, bool> skip,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var r = new VerifyReport();
        var sfoPath = Path.Combine(dumpDir, "sce_sys", "param.sfo");
        if (!File.Exists(sfoPath)) { r.Problems.Add("sce_sys/param.sfo is missing."); return r; }
        ParamSfo sfo;
        using (var f = File.OpenRead(sfoPath)) sfo = ParamSfo.FromStream(f);
        CheckParamSfo(r, sfo, PkgInspector.Str(sfo, "CONTENT_ID"), update.AppVersion);
        if (!File.Exists(Path.Combine(dumpDir, "sce_sys", "keystone")))
            r.Warnings.Add("sce_sys/keystone is missing (it is generated when the dump is turned into a PKG).");

        var dumpFiles = Directory.EnumerateFiles(dumpDir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dumpDir, f).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        CheckExecutables(r, dumpFiles.ToDictionary(kv => kv.Key, kv => (Func<byte[]>)(() => ReadHead(kv.Value))));

        // Expected: every file of the update.
        var mismatches = 0;
        void Check(string rel, long len, Func<byte[]> hash)
        {
            // param.sfo is deliberately changed (CATEGORY gp → gd) and is checked above.
            if (skip(rel) || rel.Equals("sce_sys/param.sfo", StringComparison.OrdinalIgnoreCase)) return;
            if (!dumpFiles.TryGetValue(rel, out var path)) { if (++mismatches <= 20) r.Problems.Add($"{rel} from the update is missing."); return; }
            if (new FileInfo(path).Length != len || !HashFile(path).AsSpan().SequenceEqual(hash()))
            { if (++mismatches <= 20) r.Problems.Add($"{rel} differs from the update's file."); return; }
            r.FilesChecked++;
            r.BytesChecked += len;
        }

        progress?.Report(new("Verifying files", 0.05));
        if (update.IsFolder)
        {
            foreach (var path in Directory.EnumerateFiles(update.FilePath, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(update.FilePath, path).Replace('\\', '/');
                Check(rel, new FileInfo(path).Length, () => HashFile(path));
            }
        }
        else
        {
            using var mmf = MemoryMappedFile.CreateFromFile(update.FilePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            Pkg pkg;
            using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read)) pkg = new PkgReader(s).ReadPkg();
            using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
            var outer = new PfsReader(va, pkg.Header.pfs_flags, PkgInspector.GetEkpfs(pkg));
            using var view = outer.GetFile("pfs_image.dat").GetView();
            var inner = new PfsReader(new PFSCReader(view));
            foreach (var f in inner.GetURoot().GetAllFiles())
            {
                ct.ThrowIfCancellationRequested();
                var rel = f.FullName.StartsWith("/uroot/") ? f.FullName[7..] : f.FullName.TrimStart('/');
                Check(rel, PfsFiles.Length(f), () => HashPfs(f));
            }
        }
        if (mismatches > 20) r.Problems.Add($"…and {mismatches - 20} more files differ.");
        if (mismatches == 0) r.Passed.Add($"All {r.FilesChecked} files from the update are in the dump and match byte for byte (SHA-256).");
        return r;
    }

    private static void CheckParamSfo(VerifyReport r, ParamSfo sfo, string contentId, string? expectedAppVer)
    {
        var before = r.Problems.Count;
        var category = PkgInspector.Str(sfo, "CATEGORY");
        var sfoContentId = PkgInspector.Str(sfo, "CONTENT_ID");
        var titleId = PkgInspector.Str(sfo, "TITLE_ID");
        var appVer = PkgInspector.Str(sfo, "APP_VER");
        if (category != "gd") r.Problems.Add($"param.sfo CATEGORY is '{category}' — it must be 'gd' for the game to show up and start.");
        if (sfoContentId != contentId) r.Problems.Add($"param.sfo CONTENT_ID ({sfoContentId}) doesn't match the package ({contentId}).");
        if (contentId.Length >= 16 && titleId != contentId.Substring(7, 9)) r.Problems.Add($"param.sfo TITLE_ID ({titleId}) doesn't match the Content ID.");
        if (expectedAppVer != null && appVer != expectedAppVer) r.Problems.Add($"param.sfo APP_VER is {appVer}, expected {expectedAppVer}.");
        if (r.Problems.Count == before) r.Passed.Add($"param.sfo is valid: game (gd), {titleId}, APP_VER {appVer}.");
        var sys = (uint)PkgInspector.Int(sfo, "SYSTEM_VER");
        if (sys != 0)
            r.Passed.Add($"Needs PS4 system software {PkgInfo.FormatSystemVersion(sys)} or newer — on an older console the game won't start.");
    }

    /// <summary>eboot.bin and the game's modules must be signed SELF / fake-signed fSELF files to run on a console.</summary>
    private static void CheckExecutables(VerifyReport r, Dictionary<string, Func<byte[]>> files)
    {
        if (!files.TryGetValue("eboot.bin", out var eboot))
        {
            r.Problems.Add("eboot.bin is missing — there is nothing to start.");
            return;
        }
        var kind = Kind(eboot());
        if (kind == "SELF") r.Passed.Add("eboot.bin is a signed SELF / fSELF.");
        else r.Warnings.Add(kind == "ELF"
            ? "eboot.bin is a decrypted ELF, not a (fake-)signed SELF — it won't start on a console until it's fake-signed."
            : "eboot.bin is not a SELF file — check that the game dump is complete.");

        var modules = files.Where(kv => kv.Key.EndsWith(".sprx", StringComparison.OrdinalIgnoreCase) || kv.Key.EndsWith(".prx", StringComparison.OrdinalIgnoreCase)).ToList();
        var elfModules = modules.Where(kv => Kind(kv.Value()) == "ELF").Select(kv => kv.Key).ToList();
        if (elfModules.Count > 0)
            r.Warnings.Add($"{elfModules.Count} module(s) are decrypted ELF, not fSELF (e.g. {elfModules[0]}) — they must be fake-signed to load.");
        else if (modules.Count > 0) r.Passed.Add($"All {modules.Count} modules (.prx/.sprx) are SELF files.");
    }

    private static string Kind(byte[] head)
    {
        if (head.Length < 4) return "?";
        var magic = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
        return magic == SelfMagic ? "SELF" : magic == ElfMagic ? "ELF" : "?";
    }

    private static bool IsPkgEntry(string rel) =>
        rel.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase) && EntryNames.NameToId.ContainsKey(rel[8..]);

    private static byte[] HashFile(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return SHA256.HashData(s);
    }

    private static byte[] HashPfs(PfsReader.File f)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        PfsFiles.ReadAll(f, (buf, n) => h.AppendData(buf, 0, n));
        return h.GetHashAndReset();
    }

    private static byte[] ReadAll(PfsReader.File f)
    {
        using var ms = new MemoryStream();
        PfsFiles.ReadAll(f, (buf, n) => ms.Write(buf, 0, n));
        return ms.ToArray();
    }

    private static byte[] ReadHead(PfsReader.File f)
    {
        var len = (int)Math.Min(4, PfsFiles.Length(f));
        var buf = new byte[len];
        if (len > 0) { using var r = PfsFiles.Open(f); r.Read(0, buf, 0, len); }
        return buf;
    }

    private static byte[] ReadHead(string path)
    {
        using var s = File.OpenRead(path);
        var buf = new byte[4];
        return s.Read(buf, 0, 4) == 4 ? buf : Array.Empty<byte>();
    }
}
