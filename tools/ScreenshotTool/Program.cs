using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PS4PkgUpdater;
using PS4PkgUpdater.Core;
using PS4PkgUpdater.ViewModels;

namespace ScreenshotTool;

/// <summary>
/// Runs the real app window through its features and saves screenshots:
///   ScreenshotTool.exe &lt;output-dir&gt; [TITLEID ...]
/// The game/update content is a small generated demo (clearly labelled "Demo Game"); the update
/// information, PS4 Pro probe and download come live from Sony's update server for a real title ID.
/// </summary>
public static class Program
{
    private static readonly string[] DefaultCandidates =
    [
        "CUSA00552", // The Last of Us Remastered (US)
        "CUSA00341", // Uncharted 4 (US)
        "CUSA00004", // inFAMOUS Second Son (US)
        "CUSA02299", // Marvel's Spider-Man (US)
        "CUSA07408", // God of War (US)
        "CUSA00900", // Bloodborne (US)
    ];

    [STAThread]
    public static int Main(string[] args)
    {
        _out = Path.GetFullPath(args.Length > 0 ? args[0] : "screenshots");
        Directory.CreateDirectory(_out);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PS4PkgUpdater;component/Theme.xaml"),
            });
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(_out, "screenshots-log.txt"), "FATAL loading Theme.xaml: " + ex);
            return 1;
        }
        var exit = 0;
        app.Startup += async (_, _) =>
        {
            try { await RunAsync(args); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Log("FATAL: " + ex); exit = 1; }
            finally { File.WriteAllText(Path.Combine(_out, "screenshots-log.txt"), _log.ToString()); app.Shutdown(exit); }
        };
        app.Run();
        return exit;
    }

    private static string _out = "screenshots";
    private static readonly StringBuilder _log = new();
    private static MainWindow _win = null!;

    private static void Log(string s)
    {
        Console.WriteLine(s);
        _log.AppendLine(s);
    }

    private static async Task RunAsync(string[] args)
    {
        _out = Path.GetFullPath(args.Length > 0 ? args[0] : "screenshots");
        Directory.CreateDirectory(_out);
        var candidates = args.Length > 1 ? args[1..] : DefaultCandidates;
        var work = Path.Combine(Path.GetTempPath(), "ps4pkg-shots-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);

        // 1. Pick a real title whose latest update (ideally) enables PS4 Pro mode.
        string titleId = candidates[0];
        UpdatePackage? latest = null;
        using (var client = new PsnUpdateClient())
        {
            foreach (var id in candidates)
            {
                try
                {
                    var info = await client.GetUpdatesAsync(id);
                    if (info.Latest is not { } l) { Log($"{id}: no updates"); continue; }
                    await client.ProbeAsync(l);
                    Log($"{id}: '{info.Title}' latest v{l.Version} {Format.Bytes(l.Size)} pro={l.AddsPs4ProSupport}");
                    if (latest == null || (l.AddsPs4ProSupport == true && latest.AddsPs4ProSupport != true)) { titleId = id; latest = l; }
                    if (l.AddsPs4ProSupport == true) break;
                }
                catch (Exception ex) { Log($"{id}: {ex.Message}"); }
            }
        }
        Log($"Using title ID {titleId} for the demo (latest update v{latest?.Version ?? "?"}).");
        var patchVer = latest?.Version ?? "01.05";

        // 2. Generate demo content: a base game (dump folder + fPKG) and an update (dump folder + fPKG).
        var baseDir = Path.Combine(work, $"{titleId}-app");
        DemoContent.WriteFolder(baseDir, titleId, "Demo Game", "gd", "01.00", 0, new()
        {
            ["eboot.bin"] = 16 << 20,
            ["sce_module/libc.prx"] = 2 << 20,
            ["data/level1.pak"] = 160 << 20,
            ["data/level2.pak"] = 160 << 20,
        }, Color.FromRgb(0x00, 0x70, 0xD1), Color.FromRgb(0x10, 0x1C, 0x3A));
        var patchDir = Path.Combine(work, $"{titleId}-patch");
        DemoContent.WriteFolder(patchDir, titleId, "Demo Game", "gp", patchVer, (int)SfoAttributes.SupportsNeoMode, new()
        {
            ["eboot.bin"] = 17 << 20,
            ["data/level1.pak"] = 120 << 20,
            ["data/pro/textures_4k.pak"] = 90 << 20,
        }, Color.FromRgb(0xE0, 0x8A, 0x1E), Color.FromRgb(0x3A, 0x1C, 0x10));
        var basePkg = DemoContent.BuildPkg(baseDir, Path.Combine(work, $"{DemoContent.ContentIdFor(titleId)}-A0100.pkg"));
        var patchPkg = DemoContent.BuildPkg(patchDir, Path.Combine(work, $"{DemoContent.ContentIdFor(titleId)}-A{patchVer.Replace(".", "")}-patch.pkg"));
        Log("Demo content generated.");

        // 3. Show the real window.
        AppSettings.InMemoryOnly = true; // never touch the real settings file
        MainViewModel vm = null!;
        vm = new MainViewModel
        {
            ShowMessage = (t, m, _) => vm.Log($"[dialog] {t}: {m.Replace("\n", " ")}"),
            Confirm = (_, _) => true,
        };
        vm.OutputFolder = Path.Combine(work, "output");
        _win = new MainWindow(vm, processCommandLine: false)
        {
            Width = 1100, Height = 770, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
        };
        _win.Show();
        await Settle();
        await Shot("01-start");

        // 4. Load the game PKG -> metadata, live update check, PS4 Pro probe.
        await vm.LoadGameAsync(basePkg);
        await Settle();
        await Shot("02-game-loaded-update-check");

        // 5. Download the official update from Sony (cancelled after a few seconds).
        if (vm.LatestUpdate != null)
        {
            var dl = vm.DownloadAsync();
            await WaitUntil(() => vm.Progress is > 10 and < 85 || !vm.IsBusy, TimeSpan.FromSeconds(60));
            await Shot("03-downloading-official-update");
            await dl; // let it finish: the complete official update is used for the next screenshot

            // Load the downloaded official update to show the retail-encryption check.
            var partial = Path.Combine(vm.OutputFolder, "Updates", vm.LatestUpdate.SuggestedFileName);
            if (File.Exists(partial))
            {
                if (vm.UpdatePkg == null) await vm.LoadUpdatePkgAsync(partial);
                await Settle();
                if (vm.UpdatePkg != null) await Shot("04-official-update-is-retail-encrypted");
                try { File.Delete(partial); File.Delete(partial + ".progress"); } catch { }
            }
        }

        // 6. Select a readable update (fPKG) -> ready to merge.
        await vm.LoadUpdatePkgAsync(patchPkg);
        await Settle();
        await Shot("05-ready-to-merge");

        // 7. Merge.
        var merge = vm.MergeAsync();
        await WaitUntil(() => vm.Progress is > 12 and < 90 || !vm.IsBusy, TimeSpan.FromMinutes(5));
        await Shot("06-merging");
        await merge;
        await Settle();
        await Shot("07-merge-complete");

        // 8. Open the merged PKG: now v{patch} with PS4 Pro support built in.
        if (vm.LastOutputFile is { } merged)
        {
            Log("Merged: " + merged + " " + Format.Bytes(new FileInfo(merged).Length));
            await vm.LoadGameAsync(merged);
            await Settle();
            await Shot("08-merged-pkg-loaded");
        }

        // 9. Decrypted dump folders (e.g. a disc game dumped from your own PS4).
        await vm.LoadGameAsync(baseDir);
        await vm.LoadUpdatePkgAsync(patchDir);
        await Settle();
        await Shot("09-dump-folders");

        // 10. "Update dump files" mode: apply the update to the dump folder without building a PKG.
        vm.Mode = BuildMode.UpdateDumpFiles;
        await Settle();
        await Shot("10-update-dump-files-option");
        await vm.RunAsync();
        await Settle();
        await Shot("11-dump-files-updated");
        if (vm.LastOutputFile is { } updatedDump)
        {
            var info = PkgInspector.Inspect(updatedDump);
            Log($"Updated dump: {updatedDump} v{info.AppVersion} pro={info.IsPs4ProEnhanced} cat={info.Category}");
        }

        // 12. "Dump → PKG" mode: build a PKG straight from a game dump folder (no update merged).
        await vm.LoadGameAsync(baseDir);
        vm.Mode = BuildMode.DumpToPkg;
        await Settle();
        await Shot("12-build-pkg-from-dump");
        await vm.RunAsync();
        await Settle();
        await Shot("13-pkg-built-from-dump");
        if (vm.LastOutputFile is { } built && File.Exists(built))
        {
            var info = PkgInspector.Inspect(built);
            Log($"Built from dump: {built} {Format.Bytes(info.FileSize)} v{info.AppVersion} fake={info.IsFakePkg} cat={info.Category}");
        }

        // 14. Advanced options (same settings panel as PS3 Disc to PKG).
        vm.Mode = BuildMode.MergeToPkg;
        await vm.LoadGameAsync(basePkg);
        vm.ShowAdvanced = true;
        await Settle();
        await Shot("14-advanced-options");

        // 15. A game with no PS4 Pro enhancements (Bloodborne, CUSA00900): STANDARD PS4 instead of PS4 PRO READY.
        vm.ShowAdvanced = false;
        const string standardId = "CUSA00900";
        var stdDir = Path.Combine(work, $"{standardId}-app");
        DemoContent.WriteFolder(stdDir, standardId, "Standard Demo", "gd", "01.00", 0, new() { ["eboot.bin"] = 1 << 20 },
            Color.FromRgb(0x3E, 0x46, 0x60), Color.FromRgb(0x12, 0x14, 0x22));
        var stdPkg = DemoContent.BuildPkg(stdDir, Path.Combine(work, $"{DemoContent.ContentIdFor(standardId)}-A0100.pkg"));
        await vm.LoadGameAsync(stdPkg);
        await Settle();
        Log($"Standard game: pro={vm.IsProReady} standard={vm.IsStandardPs4} latest={vm.LatestUpdate?.Version} updatePro={vm.LatestUpdate?.AddsPs4ProSupport}");
        await Shot("15-standard-ps4-no-pro");

        // 16–18. Dumps made with ShadPs4Plus-PkgExtractor (if the workflow downloaded it).
        if (Environment.GetEnvironmentVariable("PKG_EXTRACTOR") is { Length: > 0 } extractor && File.Exists(extractor))
            await ExtractorDemoAsync(vm, extractor, basePkg, patchPkg, work);
        else Log("PKG_EXTRACTOR not set: skipping the ShadPs4Plus-PkgExtractor screenshots.");

        _win.Close();
        try { Directory.Delete(work, true); } catch { }
    }

    /// <summary>
    /// Runs the real ShadPs4Plus-PkgExtractor CLI on the demo game PKG and update PKG, then loads the two
    /// extracted dump folders into the app and merges them.
    /// </summary>
    private static async Task ExtractorDemoAsync(MainViewModel vm, string extractor, string gamePkg, string updatePkg, string work)
    {
        Log($"ShadPs4Plus-PkgExtractor: {extractor} ({Environment.GetEnvironmentVariable("PKG_EXTRACTOR_VERSION")})");
        var dumps = Path.Combine(work, "PS4 Dumps");
        var transcript = new StringBuilder();
        string? Run(string pkg, string output)
        {
            var type = RunProcess(extractor, $"\"{pkg}\" --print-type", work, transcript);
            var outText = RunProcess(extractor, $"\"{pkg}\" \"{output}\" --no-pause", work, transcript);
            Log($"  {Path.GetFileName(pkg)} → type '{type?.Trim()}'");
            return outText;
        }
        // LibOrbisPkg can't build real update PKGs, so the demo update is a game-type package with update
        // metadata. Real update PKGs from Sony carry patch flags in the PKG header (content_flags at 0x78,
        // e.g. CUMULATIVE_PATCH = 0x60000000), which is what the extractor uses to recognise an update.
        // Give a copy of the demo update the same flags so it is extracted exactly like a real one.
        var flaggedUpdate = Path.Combine(work, Path.GetFileNameWithoutExtension(updatePkg) + "-update.pkg");
        File.Copy(updatePkg, flaggedUpdate, overwrite: true);
        using (var fs = new FileStream(flaggedUpdate, FileMode.Open, FileAccess.ReadWrite))
        {
            var buf = new byte[4];
            fs.Position = 0x78;
            fs.ReadExactly(buf);
            var flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(buf) | 0x60000000u;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf, flags);
            fs.Position = 0x78;
            fs.Write(buf);
        }
        // Both PKGs are extracted into one folder, like you would do it: <title-id> and <title-id>-patch.
        var gameOut = dumps;
        var updateOut = dumps;
        Run(gamePkg, gameOut);
        Run(flaggedUpdate, updateOut);
        File.WriteAllText(Path.Combine(_out, "extractor-transcript.txt"), transcript.ToString());

        string? FindDump(string root) => Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "param.sfo", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "sce_sys")
                .Select(f => Path.GetDirectoryName(Path.GetDirectoryName(f))!).FirstOrDefault()
            : null;
        var titleId = PkgInspector.Inspect(gamePkg).TitleId;
        var gameDump = FindDump(Path.Combine(dumps, titleId));
        var updateDump = FindDump(Path.Combine(dumps, titleId + "-patch"));
        Log($"  game dump: {gameDump}");
        Log($"  update dump: {updateDump}");
        foreach (var d in new[] { gameDump, updateDump })
            if (d != null)
                foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Take(30))
                    Log($"    {Path.GetRelativePath(dumps, f)}  ({new FileInfo(f).Length} bytes)");
        if (gameDump == null || updateDump == null) { Log("Extractor did not produce both dumps; skipping."); return; }

        vm.Mode = BuildMode.MergeToPkg;
        await vm.LoadGameAsync(gameDump);
        await vm.LoadUpdatePkgAsync(updateDump);
        await Settle();
        await Shot("16-extractor-dumps-loaded");

        var merge = vm.RunAsync();
        await WaitUntil(() => vm.Progress is > 12 and < 90 || !vm.IsBusy, TimeSpan.FromMinutes(5));
        await Shot("17-merging-extracted-dumps");
        await merge;
        await Settle();
        await Shot("18-merged-from-extracted-dumps");
        if (vm.LastOutputFile is { } merged && File.Exists(merged))
        {
            var info = PkgInspector.Inspect(merged);
            Log($"Merged from extracted dumps: {merged} {Format.Bytes(info.FileSize)} v{info.AppVersion} pro={info.IsPs4ProEnhanced} verified={vm.LastReport?.Ok}");
        }
    }

    private static string? RunProcess(string exe, string args, string cwd, StringBuilder transcript)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(600_000)) { p.Kill(); Log($"  {Path.GetFileName(exe)} {args}: timed out"); }
        transcript.AppendLine($"> {Path.GetFileName(exe)} {args}");
        transcript.AppendLine(stdout.Result.TrimEnd());
        if (stderr.Result.Trim().Length > 0) transcript.AppendLine(stderr.Result.TrimEnd());
        transcript.AppendLine($"(exit code {p.ExitCode})");
        transcript.AppendLine();
        Log($"  {Path.GetFileName(exe)} {args} → exit {p.ExitCode}");
        return stdout.Result;
    }

    private static async Task WaitUntil(Func<bool> cond, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!cond() && DateTime.UtcNow < end) await Task.Delay(50);
    }

    private static async Task Settle()
    {
        await Task.Delay(600);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        _win.UpdateLayout();
    }

    private static async Task Shot(string name)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)_win.Content;
        root.UpdateLayout();
        // Render the window's client area: background + content at its margin offset.
        // (Rendering the element directly would apply its offset and crop the right/bottom edges.)
        var m = root.Margin;
        var width = root.ActualWidth + m.Left + m.Right;
        var height = root.ActualHeight + m.Top + m.Bottom;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(_win.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root)
                {
                    Stretch = Stretch.Fill,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(VisualTreeHelper.GetOffset(root).X, VisualTreeHelper.GetOffset(root).Y, root.ActualWidth, root.ActualHeight),
                },
                null, new Rect(m.Left, m.Top, root.ActualWidth, root.ActualHeight));
        }
        const double scale = 2.0;
        var w = (int)Math.Ceiling(width * scale);
        var h = (int)Math.Ceiling(height * scale);
        var bmp = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var path = Path.Combine(_out, name + ".png");
        using (var f = File.Create(path)) enc.Save(f);
        Log($"Saved {name}.png ({w}x{h}, window {_win.ActualWidth}x{_win.ActualHeight})");
    }
}
