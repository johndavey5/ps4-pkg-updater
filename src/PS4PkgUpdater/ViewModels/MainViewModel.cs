using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PS4PkgUpdater.Core;

namespace PS4PkgUpdater.ViewModels;

public enum ProStatus { Unknown, Checking, NotSupported, Native, ViaUpdate }

public sealed class MainViewModel : ObservableObject
{
    private readonly PsnUpdateClient _client = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private CancellationTokenSource? _cts;

    public MainViewModel()
    {
        OutputFolder = _settings.OutputFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PS4 PKG Updater");
        BrowseGameCommand = new RelayCommand(async () => { if (PickPkg("Select a PS4 game PKG") is { } p) await LoadGameAsync(p); }, () => !IsBusy);
        BrowseGameFolderCommand = new RelayCommand(async () => { if (PickFolder("Select a decrypted game dump folder (contains sce_sys)") is { } p) await LoadGameAsync(p); }, () => !IsBusy);
        CheckUpdatesCommand = new RelayCommand(CheckUpdatesAsync, () => Game != null && !IsBusy);
        DownloadCommand = new RelayCommand(DownloadAsync, () => LatestUpdate is { Pieces.Count: > 0 } && !IsBusy);
        BrowseUpdateCommand = new RelayCommand(async () => { if (PickPkg("Select the update (patch) PKG") is { } p) await LoadUpdatePkgAsync(p); }, () => Game != null && !IsBusy);
        BrowseUpdateFolderCommand = new RelayCommand(async () => { if (PickFolder("Select a decrypted update dump folder (contains sce_sys)") is { } p) await LoadUpdatePkgAsync(p); }, () => Game != null && !IsBusy);
        BrowseOutputCommand = new RelayCommand(() => { BrowseOutput(); return Task.CompletedTask; }, () => !IsBusy);
        // Enabled whenever both inputs are chosen; if they can't be merged, clicking explains why.
        MergeCommand = new RelayCommand(MergeAsync, () => Game != null && UpdatePkg != null && !IsBusy);
        CancelCommand = new RelayCommand(() => { _cts?.Cancel(); return Task.CompletedTask; }, () => IsBusy);
        OpenOutputCommand = new RelayCommand(() => { OpenFolder(LastOutputFile ?? OutputFolder); return Task.CompletedTask; });
        BuildPkgFromDumpCommand = new RelayCommand(BuildPkgFromDumpAsync, () => IsGameDump && !IsBusy);
        ClearCommand = new RelayCommand(() => { Reset(); return Task.CompletedTask; }, () => !IsBusy);
        Log("Ready. Drop a PS4 game PKG or dump folder onto the window, or click Open.");
    }

    // ---------- Commands ----------
    public ICommand BrowseGameCommand { get; }
    public ICommand BrowseGameFolderCommand { get; }
    public ICommand BuildPkgFromDumpCommand { get; }
    public ICommand BrowseUpdateFolderCommand { get; }

    /// <summary>Shows a message to the user (title, text, icon). Replaceable for automation / screenshots.</summary>
    public Action<string, string, MessageBoxImage> ShowMessage { get; set; } = (title, text, icon) =>
        MessageBox.Show(Application.Current.MainWindow, text, title, MessageBoxButton.OK, icon);
    public ICommand CheckUpdatesCommand { get; }
    public ICommand DownloadCommand { get; }
    public ICommand BrowseUpdateCommand { get; }
    public ICommand BrowseOutputCommand { get; }
    public ICommand MergeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand ClearCommand { get; }

    // ---------- State ----------
    private PkgInfo? _game;
    public PkgInfo? Game { get => _game; private set { if (Set(ref _game, value)) { OnPropertyChanged(nameof(HasGame)); OnPropertyChanged(nameof(IsGameDump)); UpdateProStatus(); } } }
    public bool HasGame => Game != null;
    /// <summary>The loaded game is a dump folder that can be turned into a PKG on its own.</summary>
    public bool IsGameDump => Game is { IsFolder: true, IsApplication: true };

    private BitmapImage? _gameIcon;
    public BitmapImage? GameIcon { get => _gameIcon; private set => Set(ref _gameIcon, value); }

    private UpdateInfo? _updateInfo;
    public UpdateInfo? UpdateInfo { get => _updateInfo; private set => Set(ref _updateInfo, value); }

    private UpdatePackage? _latestUpdate;
    public UpdatePackage? LatestUpdate { get => _latestUpdate; private set { if (Set(ref _latestUpdate, value)) { OnPropertyChanged(nameof(HasLatestUpdate)); UpdateProStatus(); } } }
    public bool HasLatestUpdate => LatestUpdate != null;

    private string _updateStatus = "Load a game to check for updates.";
    public string UpdateStatus { get => _updateStatus; private set => Set(ref _updateStatus, value); }

    private PkgInfo? _updatePkg;
    public PkgInfo? UpdatePkg { get => _updatePkg; private set { if (Set(ref _updatePkg, value)) { OnPropertyChanged(nameof(UpdatePkgPath)); OnPropertyChanged(nameof(MergeHint)); OnPropertyChanged(nameof(HasMergeProblem)); OnPropertyChanged(nameof(CanMergeCleanly)); UpdateProStatus(); } } }
    public string UpdatePkgPath => UpdatePkg == null ? "No update selected" : $"{UpdatePkg.FilePath}   ({UpdatePkg.SourceKind}, v{UpdatePkg.AppVersion})";

    public string MergeHint
    {
        get
        {
            if (Game == null) return "Load a game first.";
            if (UpdatePkg == null) return "Download the latest update, or browse for an update PKG / dump folder.";
            if (PkgMerger.Validate(Game, UpdatePkg) is { } problem) return "⚠ " + problem;
            if (OutputDumpFolder && UpdateInPlace && !Game.IsFolder)
                return "⚠ \"Update the game dump itself\" needs the game to be a dump folder.";
            var result = !OutputDumpFolder ? $"merged PKG v{UpdatePkg.AppVersion}"
                : UpdateInPlace ? $"game dump folder updated in place to v{UpdatePkg.AppVersion}"
                : $"new dump folder v{UpdatePkg.AppVersion}";
            return $"Ready: {Game.TitleId} v{Game.AppVersion} + update v{UpdatePkg.AppVersion} → {result}";
        }
    }
    public bool CanMergeCleanly => Game != null && UpdatePkg != null && PkgMerger.Validate(Game, UpdatePkg) == null
        && !(OutputDumpFolder && UpdateInPlace && !Game.IsFolder);

    // ---------- Output mode ----------
    /// <summary>False = build a merged PKG; true = only update the dump files (no PKG is built).</summary>
    public bool OutputDumpFolder
    {
        get => _settings.DumpFolderOutput;
        set
        {
            if (_settings.DumpFolderOutput == value) return;
            _settings.DumpFolderOutput = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(OutputPkg));
            RefreshMergeState();
        }
    }
    public bool OutputPkg { get => !OutputDumpFolder; set => OutputDumpFolder = !value; }

    private bool _updateInPlace;
    /// <summary>Dump-folder mode: write the update straight into the game dump folder instead of a copy.</summary>
    public bool UpdateInPlace { get => _updateInPlace; set { if (Set(ref _updateInPlace, value)) RefreshMergeState(); } }

    public string MergeButtonText => OutputDumpFolder ? "⚙  Update dump files" : "⚙  Merge & build PKG";

    private void RefreshMergeState()
    {
        OnPropertyChanged(nameof(MergeHint));
        OnPropertyChanged(nameof(CanMergeCleanly));
        OnPropertyChanged(nameof(HasMergeProblem));
        OnPropertyChanged(nameof(MergeButtonText));
    }

    /// <summary>Asks a yes/no question (title, text). Replaceable for automation.</summary>
    public Func<string, string, bool> Confirm { get; set; } = (title, text) =>
        MessageBox.Show(Application.Current.MainWindow, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    public bool HasMergeProblem => Game != null && UpdatePkg != null && !CanMergeCleanly;

    private string _outputFolder = "";
    public string OutputFolder { get => _outputFolder; set { if (Set(ref _outputFolder, value)) { _settings.OutputFolder = value; _settings.Save(); } } }

    private string? _lastOutputFile;
    public string? LastOutputFile { get => _lastOutputFile; private set => Set(ref _lastOutputFile, value); }

    private ProStatus _proStatus;
    public ProStatus ProStatus { get => _proStatus; private set { if (Set(ref _proStatus, value)) { OnPropertyChanged(nameof(ProStatusText)); OnPropertyChanged(nameof(IsProReady)); } } }
    public bool IsProReady => ProStatus is ProStatus.Native or ProStatus.ViaUpdate;
    public string ProStatusText => ProStatus switch
    {
        ProStatus.Native => "This game supports PS4 Pro enhanced mode.",
        ProStatus.ViaUpdate => $"PS4 Pro enhancements are added by update v{(UpdatePkg?.IsPs4ProEnhanced == true ? UpdatePkg.AppVersion : LatestUpdate?.AppVersion ?? LatestUpdate?.Version)}.",
        ProStatus.Checking => "Checking for PS4 Pro support…",
        ProStatus.NotSupported => "No PS4 Pro enhancements found for this game.",
        _ => "",
    };

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private bool _isIndeterminate;
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }

    private string _statusText = "Ready";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    public ObservableCollection<string> LogLines { get; } = new();

    // ---------- Actions ----------
    /// <summary>
    /// Loads a dropped / opened PKG or dump folder. Updates are routed to the update slot automatically
    /// when a game is already loaded; games replace the current game.
    /// </summary>
    public async Task LoadAnyAsync(string path)
    {
        PkgInfo? info = null;
        await RunAsync("Reading…", indeterminate: true, async ct => info = await Task.Run(() => PkgInspector.Inspect(path), ct));
        if (info == null) return;
        if (info.IsPatch && Game != null)
        {
            await RunAsync("Reading update…", indeterminate: true, ct => SetUpdateAsync(info));
            return;
        }
        await LoadGameAsync(info);
    }

    public Task LoadGameAsync(string path) => LoadAnyAsync(path);

    private async Task LoadGameAsync(PkgInfo info)
    {
        if (info.IsPatch)
        {
            Log($"{Path.GetFileName(info.FilePath)} is an update (v{info.AppVersion}). Load the base game first, then select this as the update.");
            ShowMessage("Update detected",
                "That is an update (patch), not a game. Please load the base game first (PKG or dump folder, e.g. CUSAxxxxx-app); " +
                "then drop this update onto the window or select it with the update PKG… / Folder… buttons.",
                MessageBoxImage.Information);
            return;
        }
        Reset();
        Game = info;
        GameIcon = ToImage(info.Icon);
        Log($"Loaded {info.Title} [{info.TitleId}] v{info.AppVersion} ({Describe(info)}) from {info.FilePath}.");
        Log(info.IsPs4ProEnhanced ? "✔ Game param.sfo has the PS4 Pro (NEO) flag." : "Game param.sfo has no PS4 Pro flag; checking updates…");
        await CheckUpdatesAsync();
    }

    public async Task CheckUpdatesAsync()
    {
        if (Game == null) return;
        LatestUpdate = null;
        UpdateInfo = null;
        if (!Game.IsPs4ProEnhanced) ProStatus = ProStatus.Checking;
        UpdateStatus = "Contacting PlayStation update server…";
        await RunAsync("Checking for updates…", indeterminate: true, async ct =>
        {
            try
            {
                var info = await _client.GetUpdatesAsync(Game.TitleId, ct);
                UpdateInfo = info;
                var latest = info.Latest;
                if (latest == null)
                {
                    UpdateStatus = "No updates are available for this title.";
                    Log($"No updates found for {Game.TitleId}.");
                    return;
                }
                Log($"Latest update for {Game.TitleId}: v{latest.Version}, {Format.Bytes(latest.Size)}, {latest.Pieces.Count} part(s).");
                StatusText = "Checking update for PS4 Pro support…";
                if (await _client.ProbeAsync(latest, ct))
                    Log(latest.AddsPs4ProSupport == true ? $"✔ Update v{latest.Version} enables PS4 Pro enhancements." : $"Update v{latest.Version} does not set the PS4 Pro flag.");
                else
                    Log("Could not read the update's param.sfo (PS4 Pro check skipped).");
                LatestUpdate = latest;
                UpdateStatus = IsNewer(latest.Version, Game.AppVersion)
                    ? $"Update v{latest.Version} is available."
                    : $"Your PKG is already v{Game.AppVersion}; the latest update is v{latest.Version}.";
            }
            catch (Exception ex) when (ex is UpdateServerException or HttpRequestException)
            {
                UpdateStatus = "Could not reach the update server.";
                Log("Error: " + ex.Message);
            }
            finally
            {
                UpdateProStatus();
            }
        });
    }

    public async Task DownloadAsync()
    {
        if (LatestUpdate == null || Game == null) return;
        var folder = Path.Combine(OutputFolder, "Updates");
        await RunAsync("Downloading update…", indeterminate: false, async ct =>
        {
            Log($"Downloading update v{LatestUpdate.Version} ({Format.Bytes(LatestUpdate.Size)}) to {folder}");
            var path = await _client.DownloadAsync(LatestUpdate, folder, MakeProgress(), ct);
            Log($"✔ Downloaded {Path.GetFileName(path)}");
            await LoadUpdatePkgCoreAsync(path, ct);
        });
    }

    public Task LoadUpdatePkgAsync(string path) =>
        RunAsync("Reading update PKG…", indeterminate: true, ct => LoadUpdatePkgCoreAsync(path, ct));

    private async Task LoadUpdatePkgCoreAsync(string path, CancellationToken ct)
    {
        var info = await Task.Run(() => PkgInspector.Inspect(path), ct);
        await SetUpdateAsync(info);
    }

    private Task SetUpdateAsync(PkgInfo info)
    {
        UpdatePkg = info;
        Log($"Update: {info.Title} [{info.TitleId}] v{info.AppVersion}, {Describe(info)}{(info.IsPs4ProEnhanced ? ", PS4 Pro enhanced" : "")} — {info.FilePath}");
        if (Game != null && PkgMerger.Validate(Game, info) is { } problem) Log("⚠ " + problem);
        else if (Game != null) Log("✔ Ready to merge.");
        return Task.CompletedTask;
    }

    public async Task MergeAsync()
    {
        if (Game == null || UpdatePkg == null) return;
        if (PkgMerger.Validate(Game, UpdatePkg) is { } problem)
        {
            ShowMessage("Cannot merge", problem, MessageBoxImage.Warning);
            return;
        }
        if (OutputDumpFolder)
        {
            await UpdateDumpAsync(Game, UpdatePkg);
            return;
        }
        var need = (Game.FileSize + UpdatePkg.FileSize) * 2;
        await RunAsync("Merging…", indeterminate: false, async ct =>
        {
            WarnIfLowDiskSpace(OutputFolder, need);
            Log($"Merging {Path.GetFileName(Game.FilePath)} + {Path.GetFileName(UpdatePkg.FilePath)}…");
            var output = await new PkgMerger().MergeAsync(Game.FilePath, UpdatePkg.FilePath, OutputFolder, MakeProgress(), ct);
            LastOutputFile = output;
            Log($"✔ Created {output}");
            ShowMessage("Merge complete", $"Merged PKG created:\n\n{output}", MessageBoxImage.Information);
        });
    }

    /// <summary>Builds a fake PKG from the loaded game dump folder as it is, without any update.</summary>
    public async Task BuildPkgFromDumpAsync()
    {
        if (Game is not { IsFolder: true } dump) return;
        await RunAsync("Building PKG from dump…", indeterminate: true, async ct =>
        {
            WarnIfLowDiskSpace(OutputFolder, dump.FileSize + (64L << 20));
            Log($"Building a PKG from {dump.FilePath} (v{dump.AppVersion}, no update)…");
            var output = await new PkgMerger().BuildPkgFromDumpAsync(dump.FilePath, OutputFolder, MakeProgress(), ct);
            LastOutputFile = output;
            Log($"✔ Created {output}");
            ShowMessage("PKG created", $"PKG built from the dump folder:\n\n{output}", MessageBoxImage.Information);
        });
    }

    /// <summary>Applies the update to the game's dump files only (no PKG is built).</summary>
    private async Task UpdateDumpAsync(PkgInfo game, PkgInfo update)
    {
        var inPlace = UpdateInPlace;
        if (inPlace && !game.IsFolder)
        {
            ShowMessage("Cannot update in place", "Updating in place needs the game to be a dump folder. Untick \"Update the game dump itself\" to write a new folder instead.", MessageBoxImage.Warning);
            return;
        }
        if (inPlace && !Confirm("Update the game dump itself?",
                $"The files in\n\n{game.FilePath}\n\nwill be overwritten with the files from update v{update.AppVersion}. " +
                "This cannot be undone, and if it is interrupted the dump may be left half-updated.\n\nContinue?"))
            return;

        LastOutputFile = null;
        await RunAsync("Updating dump files…", indeterminate: false, async ct =>
        {
            var target = inPlace ? game.FilePath : OutputFolder;
            WarnIfLowDiskSpace(target, inPlace ? update.FileSize : game.FileSize + update.FileSize);
            Log(inPlace
                ? $"Applying update v{update.AppVersion} to {game.FilePath} (in place)…"
                : $"Applying update v{update.AppVersion} to a copy of {Path.GetFileName(game.FilePath)} in {OutputFolder}…");
            var output = await new PkgMerger().UpdateDumpAsync(game.FilePath, update.FilePath, OutputFolder, inPlace, MakeProgress(), ct);
            LastOutputFile = output;
            Log($"✔ Updated dump folder: {output}");
            ShowMessage("Dump updated", $"The dump files were updated to v{update.AppVersion}:\n\n{output}", MessageBoxImage.Information);
        });
        // Re-read the game so the card shows the new version (and PS4 Pro flag).
        if (inPlace && LastOutputFile == game.FilePath) await LoadAnyAsync(game.FilePath);
    }

    private void WarnIfLowDiskSpace(string path, long need)
    {
        try
        {
            Directory.CreateDirectory(path);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
            if (free < need) Log($"⚠ Low disk space: about {Format.Bytes(need)} may be needed, {Format.Bytes(free)} free.");
        }
        catch { /* not critical */ }
    }

    // ---------- Helpers ----------
    private async Task RunAsync(string status, bool indeterminate, Func<CancellationToken, Task> work)
    {
        _cts = new CancellationTokenSource();
        IsBusy = true;
        IsIndeterminate = indeterminate;
        Progress = 0;
        StatusText = status;
        try
        {
            await work(_cts.Token);
            StatusText = "Ready";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled";
            Log("Operation cancelled.");
        }
        catch (Exception ex)
        {
            StatusText = "Error";
            Log("Error: " + ex.Message);
            ShowMessage("PS4 PKG Updater", ex.Message, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            IsIndeterminate = false;
            _cts.Dispose();
            _cts = null;
            OnPropertyChanged(nameof(MergeHint));
            OnPropertyChanged(nameof(CanMergeCleanly));
            OnPropertyChanged(nameof(HasMergeProblem));
        }
    }

    private IProgress<OperationProgress> MakeProgress() => new Progress<OperationProgress>(p =>
    {
        Progress = p.Fraction * 100;
        var building = p.Stage is "Building merged PKG" or "Building PKG";
        StatusText = p.Detail is { Length: > 0 } d && !building ? $"{p.Stage} — {d}" : p.Stage;
        if (building && p.Detail != null) Log("  " + p.Detail);
    });

    private void UpdateProStatus()
    {
        if (Game == null) { ProStatus = ProStatus.Unknown; return; }
        if (Game.IsPs4ProEnhanced) ProStatus = ProStatus.Native;
        else if (UpdatePkg?.IsPs4ProEnhanced == true || LatestUpdate?.AddsPs4ProSupport == true) ProStatus = ProStatus.ViaUpdate;
        else ProStatus = ProStatus.NotSupported;
        OnPropertyChanged(nameof(ProStatusText));
    }

    private void Reset()
    {
        Game = null;
        GameIcon = null;
        UpdateInfo = null;
        LatestUpdate = null;
        UpdatePkg = null;
        LastOutputFile = null;
        ProStatus = ProStatus.Unknown;
        UpdateStatus = "Load a game to check for updates.";
        OnPropertyChanged(nameof(MergeHint));
    }

    private static string Describe(PkgInfo i) => i.IsFolder ? "decrypted dump folder" : i.IsFakePkg ? "fake PKG" : "retail-encrypted PKG";

    public void Cancel() => _cts?.Cancel();

    public void Log(string line) => LogLines.Add($"[{DateTime.Now:HH:mm:ss}] {line}");

    private static bool IsNewer(string a, string b) =>
        Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) ? va > vb : !string.Equals(a, b);

    private static string? PickPkg(string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = "PS4 packages (*.pkg)|*.pkg|All files (*.*)|*.*" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private static string? PickFolder(string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    private void BrowseOutput()
    {
        var dlg = new OpenFolderDialog { Title = "Choose where merged PKGs are saved" };
        if (Directory.Exists(OutputFolder)) dlg.InitialDirectory = OutputFolder;
        if (dlg.ShowDialog() == true) OutputFolder = dlg.FolderName;
    }

    private static void OpenFolder(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else { Directory.CreateDirectory(path); Process.Start("explorer.exe", $"\"{path}\""); }
        }
        catch { /* ignore */ }
    }

    private static BitmapImage? ToImage(byte[]? bytes)
    {
        if (bytes == null) return null;
        try
        {
            var img = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }
}
