using System.IO.MemoryMappedFiles;
using LibOrbisPkg.GP4;
using LibOrbisPkg.PFS;
using LibOrbisPkg.PKG;
using LibOrbisPkg.SFO;

namespace PS4PkgUpdater.Core;

public sealed class MergeException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Merges a game PKG and an update (patch) PKG into a single new game PKG whose content is the
/// game with the update applied: patch files replace / add to base files, and the patch's
/// param.sfo (new APP_VER, PS4 Pro flags, ...) becomes the game's param.sfo.
///
/// Each input can be a fake PKG (fPKG, decryptable with the publicly known fake keys / zero passcode)
/// or an already-decrypted dump folder (e.g. dumped from your own console from a retail disc).
/// Retail packages encrypted with Sony's console keys cannot be opened by this tool.
/// The output is a fake PKG built with LibOrbisPkg.
/// </summary>
public sealed class PkgMerger
{
    private static readonly HashSet<EntryId> GeneratedEntries =
    [
        EntryId.DIGESTS, EntryId.ENTRY_KEYS, EntryId.IMAGE_KEY, EntryId.GENERAL_DIGESTS, EntryId.METAS,
        EntryId.ENTRY_NAMES, EntryId.LICENSE_DAT, EntryId.LICENSE_INFO, EntryId.PSRESERVED_DAT,
        EntryId.PLAYGO_CHUNK_DAT, EntryId.PLAYGO_CHUNK_SHA, EntryId.PLAYGO_MANIFEST_XML,
    ];

    public string? TempRoot { get; init; }

    /// <summary>Check the result after building (digests, keys, param.sfo, executables, every file's SHA-256).</summary>
    public bool Verify { get; init; } = true;

    /// <summary>The verification report of the last build, when <see cref="Verify"/> is on.</summary>
    public VerifyReport? LastReport { get; private set; }

    /// <summary>Maps a sub-step's 0..1 progress into [start, start+span] of the whole operation.</summary>
    private static IProgress<OperationProgress>? Scale(IProgress<OperationProgress>? p, double start, double span) =>
        p == null ? null : new SyncProgress(x => p.Report(x with { Fraction = start + span * x.Fraction }));

    private sealed class SyncProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }
    public bool KeepWorkDirectory { get; init; }

    private static void SetContentId(ParamSfo sfo, string contentId)
    {
        sfo["CONTENT_ID"] = new Utf8Value("CONTENT_ID", contentId, 48);
        sfo["TITLE_ID"] = new Utf8Value("TITLE_ID", contentId.Substring(7, 9), 12);
    }

    private static void CheckContentIdOverride(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && !PkgInspector.IsValidContentId(id.Trim()))
            throw new MergeException($"The Content ID '{id}' is not valid. It must look like UP9000-CUSA00552_00-ABCDEFGHIJKLMNOP (36 characters).");
    }

    /// <summary>Checks that the two packages can be merged. Returns null when OK, otherwise a reason.</summary>
    public static string? Validate(PkgInfo game, PkgInfo update)
    {
        if (!game.IsApplication)
            return game.IsPatch
                ? "The game slot contains an update. Load the base game (e.g. the CUSAxxxxx-app dump) as the game."
                : $"The game is not a game/application (param.sfo CATEGORY is '{game.Category}', expected 'gd').";
        if (!update.IsPatch)
            return update.IsApplication
                ? "The selected update is a game, not an update. Select the update dump (usually named CUSAxxxxx-patch) or update PKG."
                : $"The selected update is not a game patch (param.sfo CATEGORY is '{update.Category}', expected 'gp').";
        if (!string.Equals(game.TitleId, update.TitleId, StringComparison.OrdinalIgnoreCase))
            return $"Title IDs do not match: the game is {game.TitleId} but the update is for {update.TitleId}. " +
                   "Updates only work with the same region/version of the game.";
        if (game.IsRetailPkg) return "The game PKG is retail-encrypted (Sony console keys). Use a fake PKG or a decrypted dump folder of the game instead.";
        if (update.IsRetailPkg) return "The update PKG is retail-encrypted (official updates from Sony's servers are). Use a fake PKG or a decrypted dump folder of the update instead.";
        return null;
    }

    public async Task<string> MergeAsync(string gamePkgPath, string updatePkgPath, string outputDirectory,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default, string? contentIdOverride = null)
    {
        CheckContentIdOverride(contentIdOverride);
        var game = PkgInspector.Inspect(gamePkgPath);
        var update = PkgInspector.Inspect(updatePkgPath);
        if (Validate(game, update) is { } problem) throw new MergeException(problem);
        CheckFolders(game, update, outputDirectory, inPlace: false);

        Directory.CreateDirectory(outputDirectory);
        var work = Path.Combine(TempRoot ?? outputDirectory, $".merge-{game.TitleId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            return await Task.Run(() =>
            {
                progress?.Report(new("Extracting game", 0, Path.GetFileName(gamePkgPath)));
                var baseInfo = Extract(game, work, f => progress?.Report(new("Extracting game", f * 0.35)), ct);

                progress?.Report(new("Applying update", 0.35, Path.GetFileName(updatePkgPath)));
                var patchInfo = Extract(update, work, f => progress?.Report(new("Applying update", 0.35 + f * 0.25)), ct);

                ct.ThrowIfCancellationRequested();
                progress?.Report(new("Preparing package", 0.6));
                // The patch's keystone was made for the patch; let the builder regenerate one for the new package.
                File.Delete(Path.Combine(work, "sce_sys", "keystone"));
                var creationDate = FixParamSfo(Path.Combine(work, "sce_sys", "param.sfo"));
                if (!string.IsNullOrWhiteSpace(contentIdOverride))
                {
                    var sfoPath = Path.Combine(work, "sce_sys", "param.sfo");
                    ParamSfo sfo;
                    using (var f = File.OpenRead(sfoPath)) sfo = ParamSfo.FromStream(f);
                    SetContentId(sfo, contentIdOverride.Trim());
                    using (var f = File.Create(sfoPath)) sfo.Write(f);
                }

                var project = Gp4Project.Create(VolumeType.pkg_ps4_app);
                var contentId = string.IsNullOrWhiteSpace(contentIdOverride) ? game.ContentId : contentIdOverride.Trim();
                project.volume.Package.ContentId = contentId;
                project.volume.Package.Passcode = PkgInspector.ZeroPasscode;
                project.volume.Package.CreationDate = creationDate ?? "";
                project.volume.TimeStamp = patchInfo.Timestamp > baseInfo.Timestamp ? patchInfo.Timestamp : baseInfo.Timestamp;
                AddDirectoryToProject(project, work);

                var outName = $"{contentId}-A{update.AppVersion.Replace(".", "")}-V{update.Version.Replace(".", "")}-merged.pkg";
                var outPath = Path.Combine(outputDirectory, outName);
                var tmpOut = outPath + ".tmp";
                progress?.Report(new("Building merged PKG", Verify ? 0.62 : 0.65, outName));
                var props = PkgProperties.FromGp4(project, work);
                new PkgBuilder(props).Write(tmpOut, msg => progress?.Report(new("Building merged PKG", Verify ? 0.7 : 0.8, msg)));
                ct.ThrowIfCancellationRequested();
                if (Verify)
                {
                    progress?.Report(new("Verifying", 0.75, outName));
                    LastReport = PkgVerifier.VerifyPkg(tmpOut, work, rel => IsUpdateOnlySysFile(rel), update.AppVersion, Scale(progress, 0.75, 0.25), ct);
                }
                File.Move(tmpOut, outPath, overwrite: true);
                progress?.Report(new("Done", 1, outName));
                return outPath;
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (MergeException or OperationCanceledException))
        {
            throw new MergeException($"Merge failed: {ex.Message}", ex);
        }
        finally
        {
            if (!KeepWorkDirectory)
            {
                // The temporary ".merge-…" folder this method created is the only thing ever deleted here.
                if (Path.GetFileName(work).StartsWith(".merge-", StringComparison.Ordinal) &&
                    !IsSameOrInside(game.FilePath, work) && !IsSameOrInside(update.FilePath, work))
                {
                    try { Directory.Delete(work, recursive: true); } catch { /* best effort */ }
                }
            }
        }
    }

    private sealed record ExtractResult(DateTime Timestamp);

    /// <summary>
    /// Builds a fake PKG straight from a game dump folder, without applying any update.
    /// The dump is used in place (nothing is copied); its keystone and PlayGo/licence files are left out
    /// because the PKG builder generates new ones that match the fake-PKG passcode.
    /// Only game (application) dumps are supported — LibOrbisPkg cannot build update (patch) PKGs.
    /// </summary>
    public async Task<string> BuildPkgFromDumpAsync(string dumpPath, string outputDirectory,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default, string? contentIdOverride = null)
    {
        CheckContentIdOverride(contentIdOverride);
        var dump = PkgInspector.Inspect(dumpPath);
        if (!dump.IsFolder) throw new MergeException("Select a dump folder (one that contains sce_sys\\param.sfo).");
        if (dump.IsPatch)
            throw new MergeException("This dump is an update (patch). Only game dumps can be turned into a PKG; " +
                                     "to use an update, merge it into the game with \"Merge & build PKG\".");
        if (!dump.IsApplication)
            throw new MergeException($"Only game dumps can be turned into a PKG (param.sfo CATEGORY is '{dump.Category}', expected 'gd').");
        if (!PkgInspector.IsValidContentId(dump.ContentId) && string.IsNullOrWhiteSpace(contentIdOverride))
            throw new MergeException($"The dump's param.sfo has an invalid CONTENT_ID ('{dump.ContentId}'). Set a Content ID in Advanced options.");

        if (IsSameOrInside(outputDirectory, dump.FilePath))
            throw new MergeException("The output folder is inside the game dump folder. Choose an output folder outside the game dump.");
        var contentId = string.IsNullOrWhiteSpace(contentIdOverride) ? dump.ContentId : contentIdOverride.Trim();
        Directory.CreateDirectory(outputDirectory);
        var outName = $"{contentId}-A{dump.AppVersion.Replace(".", "")}-V{dump.Version.Replace(".", "")}.pkg";
        var outPath = Path.Combine(outputDirectory, outName);
        var tmpOut = outPath + ".tmp";
        string? sfoCopy = null;
        try
        {
            await Task.Run(() =>
            {
                progress?.Report(new("Preparing package", 0.02, dump.FilePath));
                ParamSfo sfo;
                using (var f = File.OpenRead(Path.Combine(dump.FilePath, "sce_sys", "param.sfo"))) sfo = ParamSfo.FromStream(f);

                var project = Gp4Project.Create(VolumeType.pkg_ps4_app);
                project.volume.Package.ContentId = contentId;
                project.volume.Package.Passcode = PkgInspector.ZeroPasscode;
                project.volume.Package.CreationDate = ReadCreationDate(sfo) ?? "";
                project.volume.TimeStamp = DateTime.UtcNow;
                AddDirectoryToProject(project, dump.FilePath, IsUpdateOnlySysFile);
                if (contentId != dump.ContentId)
                {
                    // Don't touch the dump: build from a copy of param.sfo with the new CONTENT_ID.
                    sfoCopy = Path.Combine(Path.GetTempPath(), $"ps4pkg-{Guid.NewGuid():N}-param.sfo");
                    SetContentId(sfo, contentId);
                    using (var f = File.Create(sfoCopy)) sfo.Write(f);
                    project.files.Items.First(x => x.TargetPath == "sce_sys/param.sfo").OrigPath = sfoCopy;
                }
                ct.ThrowIfCancellationRequested();

                progress?.Report(new("Building PKG", 0.1, outName));
                var props = PkgProperties.FromGp4(project, dump.FilePath);
                new PkgBuilder(props).Write(tmpOut, msg => progress?.Report(new("Building PKG", Verify ? 0.3 : 0.5, msg)));
                ct.ThrowIfCancellationRequested();
                if (Verify)
                {
                    progress?.Report(new("Verifying", 0.55, outName));
                    LastReport = PkgVerifier.VerifyPkg(tmpOut, dump.FilePath, IsUpdateOnlySysFile, dump.AppVersion, Scale(progress, 0.55, 0.45), ct);
                }
                File.Move(tmpOut, outPath, overwrite: true);
                progress?.Report(new("Done", 1, outName));
            }, ct).ConfigureAwait(false);
            return outPath;
        }
        catch (Exception ex) when (ex is not (MergeException or OperationCanceledException))
        {
            throw new MergeException($"Building the PKG failed: {ex.Message}", ex);
        }
        finally
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { /* best effort */ }
            try { if (sfoCopy != null) File.Delete(sfoCopy); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Applies an update to a game and writes the result as a decrypted dump folder instead of a PKG.
    /// With <paramref name="inPlace"/> the game dump folder itself is updated (the game must be a dump folder);
    /// otherwise a new folder "&lt;TITLEID&gt;-app-A&lt;appver&gt;-updated" is created in <paramref name="outputDirectory"/>.
    /// The update's files replace / add to the game's; the game's keystone and PlayGo/licence files are kept;
    /// param.sfo comes from the update with CATEGORY set back to "gd".
    /// </summary>
    public async Task<string> UpdateDumpAsync(string gamePath, string updatePath, string outputDirectory, bool inPlace,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default, bool backup = true)
    {
        var game = PkgInspector.Inspect(gamePath);
        var update = PkgInspector.Inspect(updatePath);
        if (Validate(game, update) is { } problem) throw new MergeException(problem);
        if (inPlace && !game.IsFolder) throw new MergeException("Updating in place needs the game to be a dump folder.");
        CheckFolders(game, update, outputDirectory, inPlace);

        string target;
        string? backupRoot = null;
        var createdTarget = false;
        if (inPlace)
        {
            target = game.FilePath;
            if (backup)
            {
                // Next to the game dump (same drive), so replaced files are moved there instantly.
                var name = $"{Path.GetFileName(target)}.backup-before-A{update.AppVersion.Replace(".", "")}";
                backupRoot = Path.Combine(Path.GetDirectoryName(target)!, name);
                for (var i = 2; Directory.Exists(backupRoot); i++) backupRoot = Path.Combine(Path.GetDirectoryName(target)!, $"{name} ({i})");
            }
        }
        else
        {
            Directory.CreateDirectory(outputDirectory);
            var name = $"{game.TitleId}-app-A{update.AppVersion.Replace(".", "")}-updated";
            target = Path.Combine(outputDirectory, name);
            for (var i = 2; Directory.Exists(target); i++) target = Path.Combine(outputDirectory, $"{name} ({i})");
            createdTarget = true;
        }

        // Every file the game dump has before the update: none of them may go missing.
        var gameFilesBefore = game.IsFolder
            ? Directory.EnumerateFiles(game.FilePath, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(game.FilePath, f).Replace('\\', '/')).ToList()
            : null;

        var writer = new TargetWriter(target, backupRoot);
        try
        {
            await Task.Run(() =>
            {
                double start = 0;
                if (!inPlace)
                {
                    progress?.Report(new("Copying game", 0, Path.GetFileName(game.FilePath)));
                    Extract(game, target, _ => false, f => progress?.Report(new("Copying game", f * 0.6)), ct);
                    start = 0.6;
                }
                progress?.Report(new("Applying update", start, Path.GetFileName(update.FilePath)));
                Extract(update, writer, IsUpdateOnlySysFile, f => progress?.Report(new("Applying update", start + f * ((Verify ? 0.9 : 0.99) - start))), ct);
                FixParamSfo(Path.Combine(target, "sce_sys", "param.sfo"), stripPubToolInfo: false);

                LastReport = Verify
                    ? PkgVerifier.VerifyDump(target, update, IsUpdateOnlySysFile, Scale(progress, 0.9, 0.1), ct)
                    : new VerifyReport();
                if (gameFilesBefore != null)
                {
                    var missing = gameFilesBefore.Where(rel => !File.Exists(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)))).ToList();
                    if (missing.Count == 0)
                        LastReport.Passed.Add($"All {gameFilesBefore.Count} original game files are still there ({writer.Replaced} replaced by the update, {writer.Added} added).");
                    else
                        LastReport.Problems.Add($"{missing.Count} game file(s) are missing after the update, e.g. {missing[0]}.");
                }
                if (backupRoot != null && Directory.Exists(backupRoot))
                    LastReport.Passed.Add($"The {writer.Replaced} game files the update replaced were backed up to {backupRoot}.");
                progress?.Report(new("Done", 1, target));
            }, ct).ConfigureAwait(false);
            BackupFolder = backupRoot != null && Directory.Exists(backupRoot) ? backupRoot : null;
            return target;
        }
        catch (Exception ex) when (ex is not (MergeException or OperationCanceledException))
        {
            throw new MergeException($"Updating the dump failed: {ex.Message}" +
                (inPlace ? " The game files that were already replaced are in the backup folder; nothing was deleted." : ""), ex);
        }
        catch (OperationCanceledException) when (createdTarget && !IsSameOrInside(target, game.FilePath))
        {
            // Only ever delete the new folder this method created — never the game dump.
            try { Directory.Delete(target, recursive: true); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Where an in-place update put the game files it replaced (null when there was no backup).</summary>
    public string? BackupFolder { get; private set; }

    private static ExtractResult Extract(PkgInfo source, string dir, Action<double> onProgress, CancellationToken ct) =>
        Extract(source, new TargetWriter(dir, null), IsGeneratedSysFile, onProgress, ct);

    private static ExtractResult Extract(PkgInfo source, string dir, Func<string, bool> skip, Action<double> onProgress, CancellationToken ct) =>
        Extract(source, new TargetWriter(dir, null), skip, onProgress, ct);

    private static ExtractResult Extract(PkgInfo source, TargetWriter writer, Func<string, bool> skip, Action<double> onProgress, CancellationToken ct) =>
        source.IsFolder ? CopyFolder(source.FilePath, writer, skip, onProgress, ct) : ExtractPkg(source.FilePath, writer, skip, onProgress, ct);

    /// <summary>
    /// Writes files into a folder safely: each file is written to a temporary file next to it and only then
    /// swapped in, so an error or Cancel never leaves a game file empty or cut short. Read-only files are
    /// handled, and with a backup folder every file that gets replaced is moved there first (same drive,
    /// so it's instant), which makes an in-place update undoable.
    /// </summary>
    internal sealed class TargetWriter(string root, string? backupRoot)
    {
        public const string TempSuffix = ".ps4upd-tmp";
        public string Root => root;
        public string? BackupRoot => backupRoot;
        public int Replaced { get; private set; }
        public int Added { get; private set; }

        public void Write(string rel, Action<string> writeTo)
        {
            var target = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var tmp = target + TempSuffix;
            try { writeTo(tmp); }
            catch { TryDelete(tmp); throw; }
            ClearReadOnly(tmp);

            if (!File.Exists(target))
            {
                File.Move(tmp, target);
                Added++;
                return;
            }
            ClearReadOnly(target);
            string? backup = null;
            if (backupRoot != null)
            {
                backup = Path.Combine(backupRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Move(target, backup, overwrite: true);
            }
            try { File.Move(tmp, target, overwrite: true); }
            catch
            {
                // Put the original back so the game file is never lost.
                if (backup != null && !File.Exists(target)) File.Move(backup, target);
                TryDelete(tmp);
                throw;
            }
            Replaced++;
        }

        private static void ClearReadOnly(string path)
        {
            var a = File.GetAttributes(path);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
        }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    internal static bool IsSameOrInside(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return p.StartsWith(f, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Rejects folder layouts that would make the app write into its own inputs.</summary>
    private static void CheckFolders(PkgInfo game, PkgInfo? update, string outputDirectory, bool inPlace)
    {
        if (game.IsFolder && update is { IsFolder: true } &&
            (IsSameOrInside(update.FilePath, game.FilePath) || IsSameOrInside(game.FilePath, update.FilePath)))
            throw new MergeException("The update dump and the game dump are the same folder, or one is inside the other. Keep them in separate folders (e.g. CUSAxxxxx-app and CUSAxxxxx-patch).");
        if (!inPlace && game.IsFolder && IsSameOrInside(outputDirectory, game.FilePath))
            throw new MergeException("The output folder is inside the game dump folder. Choose an output folder outside the game dump.");
        if (update is { IsFolder: true } && IsSameOrInside(outputDirectory, update.FilePath))
            throw new MergeException("The output folder is inside the update dump folder. Choose an output folder outside the update dump.");
    }

    /// <summary>Package-level metadata (PlayGo, license, ...) that the PKG builder regenerates.</summary>
    private static bool IsGeneratedSysFile(string rel) =>
        rel.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase) && GeneratedSysNames.Contains(rel[8..]);

    /// <summary>Files of an update that must not replace the game's own copy in a dump folder.</summary>
    private static bool IsUpdateOnlySysFile(string rel) =>
        IsGeneratedSysFile(rel) || rel.Equals("sce_sys/keystone", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> GeneratedSysNames = GeneratedEntries
        .Where(EntryNames.IdToName.ContainsKey)
        .Select(id => EntryNames.IdToName[id])
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Copies a decrypted dump folder into dir, overwriting existing files.</summary>
    private static ExtractResult CopyFolder(string source, TargetWriter writer, Func<string, bool> skip, Action<double> onProgress, CancellationToken ct)
    {
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList();
        long total = Math.Max(1, files.Sum(f => new FileInfo(f).Length)), done = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (skip(rel) || rel.EndsWith(TargetWriter.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            writer.Write(rel, tmp => File.Copy(file, tmp, overwrite: true));
            done += new FileInfo(file).Length;
            onProgress((double)done / total);
        }
        return new ExtractResult(DateTime.UtcNow);
    }

    /// <summary>Extracts sce_sys entries and all PFS files of a PKG into dir, overwriting existing files.</summary>
    private static ExtractResult ExtractPkg(string pkgPath, TargetWriter writer, Func<string, bool> skip, Action<double> onProgress, CancellationToken ct)
    {
        using var mmf = MemoryMappedFile.CreateFromFile(pkgPath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        Pkg pkg;
        using (var s = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read))
            pkg = new PkgReader(s).ReadPkg();
        var ekpfs = PkgInspector.GetEkpfs(pkg) ?? throw new MergeException($"{Path.GetFileName(pkgPath)} cannot be decrypted.");

        // 1. sce_sys entries stored in the PKG header area (param.sfo, icon0.png, changeinfo, trophies, ...)
        foreach (var meta in pkg.Metas.Metas)
        {
            if (GeneratedEntries.Contains(meta.id) || !EntryNames.IdToName.TryGetValue(meta.id, out var name) || skip("sce_sys/" + name)) continue;
            byte[] data;
            using (var view = mmf.CreateViewStream(meta.DataOffset, meta.Encrypted ? (meta.DataSize + 15) & ~15u : meta.DataSize, MemoryMappedFileAccess.Read))
            {
                data = new byte[view.Length];
                view.ReadExactly(data);
            }
            if (meta.Encrypted)
            {
                if (meta.KeyIndex != 3) continue; // can't decrypt; keep whatever the base had
                data = Entry.Decrypt(data, pkg, meta);
                Array.Resize(ref data, (int)meta.DataSize);
            }
            else if (data.Length != meta.DataSize) Array.Resize(ref data, (int)meta.DataSize);
            writer.Write("sce_sys/" + name, tmp => File.WriteAllBytes(tmp, data));
        }

        // 2. Files inside the (encrypted, compressed) PFS image
        using var va = mmf.CreateViewAccessor((long)pkg.Header.pfs_image_offset, (long)pkg.Header.pfs_image_size, MemoryMappedFileAccess.Read);
        var outer = new PfsReader(va, pkg.Header.pfs_flags, ekpfs);
        var innerFile = outer.GetFile("pfs_image.dat") ?? throw new MergeException("PFS image not found in PKG.");
        using var innerView = innerFile.GetView();
        var inner = new PfsReader(new PFSCReader(innerView));
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(inner.Header.InodeBlockSig.Time1_sec).UtcDateTime;
        var files = inner.GetURoot().GetAllFiles().ToList();
        long total = Math.Max(1, files.Sum(f => f.size)), done = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = f.FullName.StartsWith("/uroot/") ? f.FullName[7..] : f.FullName.TrimStart('/');
            if (skip(rel)) { done += f.size; continue; }
            writer.Write(rel, tmp => PfsFiles.Save(f, tmp));
            done += f.size;
            onProgress((double)done / total);
        }
        return new ExtractResult(timestamp);
    }

    /// <summary>Turns the patch's param.sfo into a game param.sfo. Returns the GP4 creation date.</summary>
    private static string? FixParamSfo(string path, bool stripPubToolInfo = true)
    {
        if (!File.Exists(path)) throw new MergeException("Merged content has no param.sfo.");
        ParamSfo sfo;
        using (var f = File.OpenRead(path)) sfo = ParamSfo.FromStream(f);
        var date = ReadCreationDate(sfo);
        sfo["CATEGORY"] = new Utf8Value("CATEGORY", "gd", 4);
        if (stripPubToolInfo)
        {
            sfo["PUBTOOLINFO"] = null;
            sfo["PUBTOOLVER"] = null;
        }
        var tmp = path + TargetWriter.TempSuffix;
        using (var f = File.Create(tmp)) sfo.Write(f);
        File.Move(tmp, path, overwrite: true);
        return date;
    }

    /// <summary>Reads c_date / c_time from PUBTOOLINFO as a GP4 creation date ("yyyy-MM-dd[ HH:mm:ss]").</summary>
    private static string? ReadCreationDate(ParamSfo sfo)
    {
        string? date = null;
        if (sfo["PUBTOOLINFO"] is Utf8Value info)
        {
            string d = "", t = "";
            foreach (var kv in info.Value.Split(','))
            {
                var p = kv.Split('=');
                if (p.Length != 2) continue;
                if (p[0] == "c_date" && p[1].Length >= 8) d = $"{p[1][..4]}-{p[1][4..6]}-{p[1][6..8]}";
                if (p[0] == "c_time" && p[1].Length >= 6) t = $" {p[1][..2]}:{p[1][2..4]}:{p[1][4..6]}";
            }
            if (d != "") date = d + t;
        }
        return date;
    }

    private static void AddDirectoryToProject(Gp4Project project, string root, Func<string, bool>? skip = null)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (skip?.Invoke(rel) == true) continue;
            var parts = rel.Split('/');
            Dir? parent = null;
            for (var i = 0; i < parts.Length - 1; i++) parent = project.AddDir(parent, parts[i]);
            project.files.Items.Add(new Gp4File { OrigPath = rel, TargetPath = rel });
        }
    }
}
