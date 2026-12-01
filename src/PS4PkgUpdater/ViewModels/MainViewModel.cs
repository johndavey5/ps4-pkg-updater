using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PS4PkgUpdater.Core;

namespace PS4PkgUpdater.ViewModels;

public enum ProStatus { Unknown, Checking, NotSupported, Native, ViaUpdate }

/// <summary>What the big Build button makes.</summary>
public enum BuildMode
{
    /// <summary>Merge the update into the game and build one PKG.</summary>
    MergeToPkg,
    /// <summary>Apply the update to the game's dump files; no PKG.</summary>
    UpdateDumpFiles,
    /// <summary>Build a PKG from a game dump folder as it is; no update.</summary>
    DumpToPkg,
}

/// <summary>Colour of the status dot.</summary>
public enum StatusKind { Idle, Ready, Busy, Done, Warning, Error }

/// <summary>An entry of the Source drop-down (recently used games).</summary>
public sealed record SourceItem(string Path, bool IsFolder)
{
    public override string ToString() => $"{(IsFolder ? "Dump" : "PKG")}  ·  {Path}";
}

public sealed class MainViewModel : ObservableObject
{
    private readonly PsnUpdateClient _client = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private CancellationTokenSource? _cts;
    private DateTime _progressStarted;

    public MainViewModel()
    {
        _outputFolder = _settings.OutputFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PS4 PKG Updater");
        _mode = Enum.TryParse<BuildMode>(_settings.Mode, out var m) ? m : _settings.DumpFolderOutput ? BuildMode.UpdateDumpFiles : BuildMode.MergeToPkg;
        foreach (var path in _settings.RecentSources.Where(p => File.Exists(p) || Directory.Exists(p)).Take(10))
            RecentSources.Add(new SourceItem(path, Directory.Exists(path)));

        BrowseGameCommand = new RelayCommand(async () => { if (PickPkg("Select a PS4 game PKG") is { } p) await LoadGameAsync(p); }, () => !IsBusy);
        BrowseGameFolderCommand = new RelayCommand(async () => { if (PickFolder("Select a game dump folder (the folder that contains sce_sys)") is { } p) await LoadGameAsync(p); }, () => !IsBusy);
        CheckUpdatesCommand = new RelayCommand(CheckUpdatesAsync, () => Game != null && !IsBusy);
        DownloadCommand = new RelayCommand(DownloadAsync, () => LatestUpdate is { Pieces.Count: > 0 } && !IsBusy);
        BrowseUpdateCommand = new RelayCommand(async () => { if (PickPkg("Select the update (patch) PKG") is { } p) await LoadUpdatePkgAsync(p); }, () => Game != null && !IsBusy);
        BrowseUpdateFolderCommand = new RelayCommand(async () => { if (PickFolder("Select an update dump folder (contains sce_sys)") is { } p) await LoadUpdatePkgAsync(p); }, () => Game != null && !IsBusy);
        BrowseOutputCommand = new RelayCommand(() => { BrowseOutput(); return Task.CompletedTask; }, () => !IsBusy);
        RunCommand = new RelayCommand(RunAsync, () => CanRun && !IsBusy);
        MergeCommand = RunCommand;
        CancelCommand = new RelayCommand(() => { _cts?.Cancel(); return Task.CompletedTask; }, () => IsBusy);
        OpenOutputCommand = new RelayCommand(() => { OpenInExplorer(LastOutputFile, OutputFolder); return Task.CompletedTask; });
        BuildPkgFromDumpCommand = new RelayCommand(BuildPkgFromDumpAsync, () => IsGameDump && !IsBusy);
        ClearCommand = new RelayCommand(() => { Reset(); return Task.CompletedTask; }, () => !IsBusy);
        ToggleAdvancedCommand = new RelayCommand(() => { ShowAdvanced = !ShowAdvanced; return Task.CompletedTask; });
        SetModeCommand = new RelayCommandOf<string>(s => { if (Enum.TryParse<BuildMode>(s, out var mode)) Mode = mode; });

        RefreshStatus();
        Log("Ready. Drop a PS4 game PKG or game dump folder onto the window, or use PKG / Dump folder.");
    }

    public static string AppVersion =>
        "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0");

    // ---------- Commands ----------
    public ICommand BrowseGameCommand { get; }
    public ICommand BrowseGameFolderCommand { get; }
    public ICommand BuildPkgFromDumpCommand { get; }
    public ICommand BrowseUpdateFolderCommand { get; }
    public ICommand CheckUpdatesCommand { get; }
    public ICommand DownloadCommand { get; }
    public ICommand BrowseUpdateCommand { get; }
    public ICommand BrowseOutputCommand { get; }
    /// <summary>The big gradient button: does whatever <see cref="Mode"/> says.</summary>
    public ICommand RunCommand { get; }
    public ICommand MergeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ToggleAdvancedCommand { get; }
    public ICommand SetModeCommand { get; }

    /// <summary>Shows a message to the user (title, text, icon). Replaceable for automation / screenshots.</summary>
    public Action<string, string, MessageBoxImage> ShowMessage { get; set; } = (title, text, icon) =>
        MessageBox.Show(Application.Current.MainWindow, text, title, MessageBoxButton.OK, icon);

    /// <summary>Asks a yes/no question (title, text). Replaceable for automation.</summary>
    public Func<string, string, bool> Confirm { get; set; } = (title, text) =>
        MessageBox.Show(Application.Current.MainWindow, text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    // ---------- 1 · Source ----------
    public ObservableCollection<SourceItem> RecentSources { get; } = new();

    private SourceItem? _selectedSource;
    public SourceItem? SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (!Set(ref _selectedSource, value) || value == null || _suppressSourceLoad) return;
            if (Game == null || !SamePath(Game.FilePath, value.Path)) _ = LoadAnyAsync(value.Path);
        }
    }
    private bool _suppressSourceLoad;

    private void RememberSource(PkgInfo info)
    {
        var item = RecentSources.FirstOrDefault(s => SamePath(s.Path, info.FilePath)) ?? new SourceItem(info.FilePath, info.IsFolder);
        _suppressSourceLoad = true;
        RecentSources.Remove(item);
        RecentSources.Insert(0, item);
        while (RecentSources.Count > 10) RecentSources.RemoveAt(RecentSources.Count - 1);
        SelectedSource = item;
        _suppressSourceLoad = false;
        _settings.RecentSources = RecentSources.Select(s => s.Path).ToList();
        _settings.Save();
    }

    // ---------- 2 · Game ----------
    private PkgInfo? _game;
    public PkgInfo? Game
    {
        get => _game;
        private set
        {
            if (!Set(ref _game, value)) return;
            OnPropertyChanged(nameof(HasGame));
            OnPropertyChanged(nameof(IsGameDump));
            OnPropertyChanged(nameof(GameSizeText));
            UpdateProStatus();
            RefreshStatus();
        }
    }
    public bool HasGame => Game != null;
    /// <summary>The loaded game is a dump folder that can be turned into a PKG on its own.</summary>
    public bool IsGameDump => Game is { IsFolder: true, IsApplication: true };
    public string GameSizeText => Game == null ? "" : Format.Bytes(Game.FileSize);

    private BitmapImage? _gameIcon;
    public BitmapImage? GameIcon { get => _gameIcon; private set => Set(ref _gameIcon, value); }

    private BitmapImage? _gameBackground;
    public BitmapImage? GameBackground { get => _gameBackground; private set => Set(ref _gameBackground, value); }

    private UpdateInfo? _updateInfo;
    public UpdateInfo? UpdateInfo { get => _updateInfo; private set => Set(ref _updateInfo, value); }

    private UpdatePackage? _latestUpdate;
    public UpdatePackage? LatestUpdate
    {
        get => _latestUpdate;
        private set
        {
            if (!Set(ref _latestUpdate, value)) return;
            OnPropertyChanged(nameof(HasLatestUpdate));
            OnPropertyChanged(nameof(UpdateChipText));
            OnPropertyChanged(nameof(UpdateAddsPro));
            OnPropertyChanged(nameof(UpdateHasNoPro));
            UpdateProStatus();
        }
    }
    public bool HasLatestUpdate => LatestUpdate != null;
    public bool UpdateAddsPro => LatestUpdate?.AddsPs4ProSupport == true;

    /// <summary>Chip next to "2 · GAME", e.g. "v01.11 available · 352.13 MB · needs FW 7.55".</summary>
    public string? UpdateChipText => LatestUpdate is { } u
        ? $"v{u.Version} {(Game != null && !IsNewer(u.Version, Game.AppVersion) ? "is the latest" : "available")} · {Format.Bytes(u.Size)} · needs FW {u.SystemVersionText}"
        : _updatesChecked ? "No updates" : null;
    private bool _updatesChecked;

    private string _updateStatus = "Load a game to check for updates.";
    public string UpdateStatus { get => _updateStatus; private set => Set(ref _updateStatus, value); }

    private ProStatus _proStatus;
    public ProStatus ProStatus
    {
        get => _proStatus;
        private set
        {
            if (!Set(ref _proStatus, value)) return;
            OnPropertyChanged(nameof(ProStatusText));
            OnPropertyChanged(nameof(IsProReady));
            OnPropertyChanged(nameof(IsStandardPs4));
        }
    }
    /// <summary>Gold "PS4 PRO READY": the game or its latest update has the PS4 Pro (NEO) flag.</summary>
    public bool IsProReady => ProStatus is ProStatus.Native or ProStatus.ViaUpdate;
    /// <summary>Grey "STANDARD PS4": neither the game nor its latest update supports PS4 Pro.</summary>
    public bool IsStandardPs4 => ProStatus == ProStatus.NotSupported;
    /// <summary>The latest update was checked and does not add PS4 Pro enhancements.</summary>
    public bool UpdateHasNoPro => LatestUpdate?.AddsPs4ProSupport == false;
    public string ProStatusText => ProStatus switch
    {
        ProStatus.Native => "This game supports PS4 Pro enhanced mode.",
        ProStatus.ViaUpdate => $"PS4 Pro enhancements are added by update v{(UpdatePkg?.IsPs4ProEnhanced == true ? UpdatePkg.AppVersion : LatestUpdate?.AppVersion ?? LatestUpdate?.Version)}.",
        ProStatus.Checking => "Checking for PS4 Pro support…",
        ProStatus.NotSupported => LatestUpdate == null
            ? "Standard PS4 game: no PS4 Pro enhancements (and no update that adds them)."
            : $"Standard PS4 game: no PS4 Pro enhancements, also not in update v{LatestUpdate.Version}.",
        ProStatus.Unknown when Game != null => "No PS4 Pro flag in this game. Check for updates to see whether an update adds PS4 Pro enhancements.",
        _ => "",
    };

    // ---------- 3 · Build ----------
    private BuildMode _mode;
    public BuildMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            _settings.Mode = value.ToString();
            _settings.Save();
            OnPropertyChanged(nameof(IsMergeMode));
            OnPropertyChanged(nameof(IsUpdateDumpMode));
            OnPropertyChanged(nameof(IsDumpToPkgMode));
            OnPropertyChanged(nameof(OutputDumpFolder));
            OnPropertyChanged(nameof(NeedsUpdateInput));
            RefreshStatus();
        }
    }
    public bool IsMergeMode { get => Mode == BuildMode.MergeToPkg; set { if (value) Mode = BuildMode.MergeToPkg; } }
    public bool IsUpdateDumpMode { get => Mode == BuildMode.UpdateDumpFiles; set { if (value) Mode = BuildMode.UpdateDumpFiles; } }
    public bool IsDumpToPkgMode { get => Mode == BuildMode.DumpToPkg; set { if (value) Mode = BuildMode.DumpToPkg; } }
    public bool NeedsUpdateInput => Mode != BuildMode.DumpToPkg;

    /// <summary>Kept for compatibility: true = "Update dump files" mode.</summary>
    public bool OutputDumpFolder
    {
        get => Mode == BuildMode.UpdateDumpFiles;
        set => Mode = value ? BuildMode.UpdateDumpFiles : BuildMode.MergeToPkg;
    }

    public string RunButtonText => Mode switch
    {
        BuildMode.UpdateDumpFiles => UpdatesInPlace ? "Update the game dump folder" : "Write an updated copy",
        BuildMode.DumpToPkg => "Build PKG from dump",
        _ => "Merge update → PKG",
    };

    private PkgInfo? _updatePkg;
    public PkgInfo? UpdatePkg
    {
        get => _updatePkg;
        private set
        {
            if (!Set(ref _updatePkg, value)) return;
            OnPropertyChanged(nameof(UpdatePkgPath));
            OnPropertyChanged(nameof(HasUpdatePkg));
            UpdateProStatus();
            RefreshStatus();
        }
    }
    public bool HasUpdatePkg => UpdatePkg != null;
    public string UpdatePkgPath => UpdatePkg == null
        ? "No update selected — download it or choose an update PKG / dump folder"
        : $"{UpdatePkg.SourceKind}  ·  v{UpdatePkg.AppVersion}  ·  {UpdatePkg.FilePath}";

    /// <summary>Why the Build button can't run right now, or null when it can.</summary>
    public string? RunProblem
    {
        get
        {
            if (Game == null) return "Load a PS4 game PKG or game dump folder.";
            if (Mode == BuildMode.DumpToPkg)
            {
                if (!Game.IsFolder) return "\"Dump → PKG\" needs a game dump folder. Use \"Dump folder\" to load one.";
                if (!Game.IsApplication) return "Only game dumps can be turned into a PKG.";
                return ContentIdProblem;
            }
            if (UpdatePkg == null) return "Choose an update: download it, or pick an update PKG / dump folder.";
            if (PkgMerger.Validate(Game, UpdatePkg) is { } problem) return problem;
            return Mode == BuildMode.MergeToPkg ? ContentIdProblem : null;
        }
    }
    private bool CanRun => Game != null && (Mode == BuildMode.DumpToPkg ? IsGameDump : UpdatePkg != null);

    /// <summary>Old name, still used by the screenshot tool.</summary>
    public string MergeHint => RunProblem is { } p ? "⚠ " + p : StatusText;
    public bool CanMergeCleanly => RunProblem == null;
    public bool HasMergeProblem => Game != null && RunProblem != null;

    private StatusKind _statusKind;
    public StatusKind StatusKind { get => _statusKind; private set => Set(ref _statusKind, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    /// <summary>Recomputes the status chip of the Build card when nothing is running.</summary>
    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(RunButtonText));
        OnPropertyChanged(nameof(RunProblem));
        OnPropertyChanged(nameof(MergeHint));
        OnPropertyChanged(nameof(CanMergeCleanly));
        OnPropertyChanged(nameof(HasMergeProblem));
        CommandManager.InvalidateRequerySuggested();
        if (IsBusy) return;
        if (RunProblem is { } problem)
        {
            StatusKind = Game == null || (UpdatePkg == null && NeedsUpdateInput) ? StatusKind.Idle : StatusKind.Warning;
            StatusText = problem;
        }
        else
        {
            StatusKind = StatusKind.Ready;
            StatusText = Mode switch
            {
                BuildMode.DumpToPkg => $"Ready: {Game!.TitleId} v{Game.AppVersion} dump → PKG",
                BuildMode.UpdateDumpFiles => $"Ready: {Game!.TitleId} v{Game.AppVersion} + update v{UpdatePkg!.AppVersion} → {(UpdatesInPlace ? $"game dump folder updated{(BackupReplacedFiles ? " (backup kept)" : "")}" : "updated copy")}",
                _ => $"Ready: {Game!.TitleId} v{Game.AppVersion} + update v{UpdatePkg!.AppVersion} → PKG v{UpdatePkg.AppVersion}",
            };
        }
    }

    // ---------- Progress ----------
    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) { OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); } } }
    public bool IsIdle => !IsBusy;

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private bool _isIndeterminate;
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }

    private string _progressText = "";
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    private string _speedText = "";
    public string SpeedText { get => _speedText; private set => Set(ref _speedText, value); }

    private string _currentDetail = "";
    public string CurrentDetail { get => _currentDetail; private set => Set(ref _currentDetail, value); }

    private string? _lastOutputFile;
    public string? LastOutputFile { get => _lastOutputFile; private set { if (Set(ref _lastOutputFile, value)) OnPropertyChanged(nameof(HasOutput)); } }
    public bool HasOutput => LastOutputFile != null;

    public ObservableCollection<string> LogLines { get; } = new();

    // ---------- Output & advanced options ----------
    private string _outputFolder;
    public string OutputFolder { get => _outputFolder; set { if (Set(ref _outputFolder, value)) { _settings.OutputFolder = value; _settings.Save(); } } }

    public bool ShowAdvanced
    {
        get => _settings.ShowAdvanced;
        set { if (_settings.ShowAdvanced == value) return; _settings.ShowAdvanced = value; _settings.Save(); OnPropertyChanged(); }
    }

    private string _contentId = "";
    /// <summary>Content ID used for built PKGs. Filled in from the game; edit it to override.</summary>
    public string ContentId { get => _contentId; set { if (Set(ref _contentId, value)) RefreshStatus(); } }
    private string? ContentIdOverride => Game != null && !string.IsNullOrWhiteSpace(ContentId) && ContentId.Trim() != Game.ContentId ? ContentId.Trim() : null;
    private string? ContentIdProblem => ContentIdOverride is { } id && !PkgInspector.IsValidContentId(id)
        ? "The Content ID in Advanced options is not valid (example: UP9000-CUSA00552_00-ABCDEFGHIJKLMNOP)." : null;

    /// <summary>Dump-files mode: update the game dump folder itself (default) instead of writing a copy.</summary>
    public bool UpdateInPlace
    {
        get => _settings.UpdateInPlace;
        set { if (_settings.UpdateInPlace == value) return; _settings.UpdateInPlace = value; _settings.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(WriteCopy)); RefreshStatus(); }
    }
    /// <summary>Inverse of <see cref="UpdateInPlace"/> for the "write a copy instead" tick box.</summary>
    public bool WriteCopy { get => !UpdateInPlace; set => UpdateInPlace = !value; }

    /// <summary>In-place only works on a dump folder; for a game PKG an updated copy is written.</summary>
    private bool UpdatesInPlace => UpdateInPlace && Game?.IsFolder == true;

    /// <summary>Keep the game files an in-place update replaces, so the update can be undone.</summary>
    public bool BackupReplacedFiles
    {
        get => _settings.BackupReplacedFiles;
        set { if (_settings.BackupReplacedFiles == value) return; _settings.BackupReplacedFiles = value; _settings.Save(); OnPropertyChanged(); RefreshStatus(); }
    }

    public bool AutoCheckUpdates
    {
        get => _settings.AutoCheckUpdates;
        set { if (_settings.AutoCheckUpdates == value) return; _settings.AutoCheckUpdates = value; _settings.Save(); OnPropertyChanged(); }
    }

    public bool CheckProSupport
    {
        get => _settings.CheckProSupport;
        set { if (_settings.CheckProSupport == value) return; _settings.CheckProSupport = value; _settings.Save(); OnPropertyChanged(); }
    }

    /// <summary>Check the result after building (digests, keys, param.sfo, executables, every file's SHA-256).</summary>
    public bool VerifyOutput
    {
        get => _settings.VerifyOutput;
        set { if (_settings.VerifyOutput == value) return; _settings.VerifyOutput = value; _settings.Save(); OnPropertyChanged(); }
    }

    public bool SaveIconWithOutput
    {
        get => _settings.SaveIconWithOutput;
        set { if (_settings.SaveIconWithOutput == value) return; _settings.SaveIconWithOutput = value; _settings.Save(); OnPropertyChanged(); }
    }

    // ---------- Loading ----------
    /// <summary>
    /// Loads a dropped / opened PKG or dump folder. Updates are routed to the update slot automatically
    /// when a game is already loaded; games replace the current game.
    /// </summary>
    public async Task LoadAnyAsync(string path)
    {
        PkgInfo? info = null;
        await RunBusyAsync("Reading…", indeterminate: true, async ct => info = await Task.Run(() => PkgInspector.Inspect(path), ct));
        if (info == null) return;
        if (info.IsPatch && Game != null)
        {
            SetUpdate(info);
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
                "then drop this update onto the window or choose it with PKG… / Folder… next to \"Update\".",
                MessageBoxImage.Information);
            return;
        }
        Reset();
        Game = info;
        ContentId = info.ContentId;
        GameIcon = ToImage(info.Icon);
        GameBackground = ToImage(info.Background ?? info.Icon);
        RememberSource(info);
        if (!info.IsFolder && Mode == BuildMode.DumpToPkg) Mode = BuildMode.MergeToPkg;
        Log($"Loaded {info.Title} [{info.TitleId}] v{info.AppVersion} ({Describe(info)}) from {info.FilePath}.");
        Log(info.IsPs4ProEnhanced ? "✔ Game param.sfo has the PS4 Pro (NEO) flag." : "Game param.sfo has no PS4 Pro flag.");
        if (AutoCheckUpdates) await CheckUpdatesAsync();
        else UpdateProStatus();
    }

    public async Task CheckUpdatesAsync()
    {
        if (Game == null) return;
        LatestUpdate = null;
        UpdateInfo = null;
        _updatesChecked = false;
        OnPropertyChanged(nameof(UpdateChipText));
        if (!Game.IsPs4ProEnhanced) ProStatus = ProStatus.Checking;
        UpdateStatus = "Contacting PlayStation update server…";
        var game = Game;
        await RunBusyAsync("Checking for updates…", indeterminate: true, async ct =>
        {
            try
            {
                var info = await _client.GetUpdatesAsync(game.TitleId, ct);
                UpdateInfo = info;
                _updatesChecked = true;
                var latest = info.Latest;
                if (latest == null)
                {
                    UpdateStatus = "No updates are available for this title.";
                    Log($"No updates found for {game.TitleId}.");
                    OnPropertyChanged(nameof(UpdateChipText));
                    return;
                }
                Log($"Latest update for {game.TitleId}: v{latest.Version}, {Format.Bytes(latest.Size)}, {latest.Pieces.Count} part(s), needs FW {latest.SystemVersionText}.");
                if (CheckProSupport)
                {
                    ProgressText = "Checking update for PS4 Pro support…";
                    if (await _client.ProbeAsync(latest, ct))
                        Log(latest.AddsPs4ProSupport == true ? $"✔ Update v{latest.Version} enables PS4 Pro enhancements." : $"Update v{latest.Version} does not set the PS4 Pro flag.");
                    else
                        Log("Could not read the update's param.sfo (PS4 Pro check skipped).");
                }
                LatestUpdate = latest;
                UpdateStatus = IsNewer(latest.Version, game.AppVersion)
                    ? $"Update v{latest.Version} is available."
                    : $"Your game is already v{game.AppVersion}; the latest update is v{latest.Version}.";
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
        var update = LatestUpdate;
        var folder = Path.Combine(OutputFolder, "Updates");
        await RunBusyAsync("Downloading update…", indeterminate: false, async ct =>
        {
            Log($"Downloading update v{update.Version} ({Format.Bytes(update.Size)}) to {folder}");
            var path = await _client.DownloadAsync(update, folder, MakeProgress(), ct);
            Log($"✔ Downloaded {Path.GetFileName(path)}");
            var info = await Task.Run(() => PkgInspector.Inspect(path), ct);
            SetUpdate(info);
        });
    }

    public Task LoadUpdatePkgAsync(string path) =>
        RunBusyAsync("Reading update…", indeterminate: true, async ct => SetUpdate(await Task.Run(() => PkgInspector.Inspect(path), ct)));

    private void SetUpdate(PkgInfo info)
    {
        UpdatePkg = info;
        if (!info.IsPatch && info.IsApplication) Log($"⚠ {Path.GetFileName(info.FilePath)} is a game, not an update.");
        Log($"Update: {info.Title} [{info.TitleId}] v{info.AppVersion}, {Describe(info)}{(info.IsPs4ProEnhanced ? ", PS4 Pro enhanced" : "")} — {info.FilePath}");
        if (Game != null && PkgMerger.Validate(Game, info) is { } problem) Log("⚠ " + problem);
        else if (Game != null) Log("✔ Ready to merge.");
        if (Mode == BuildMode.DumpToPkg) Mode = BuildMode.MergeToPkg;
    }

    // ---------- Build ----------
    /// <summary>Runs the selected build mode (the big button).</summary>
    public async Task RunAsync()
    {
        if (RunProblem is { } problem)
        {
            ShowMessage("Can't build yet", problem, MessageBoxImage.Warning);
            return;
        }
        switch (Mode)
        {
            case BuildMode.DumpToPkg: await BuildPkgFromDumpAsync(); break;
            case BuildMode.UpdateDumpFiles: await UpdateDumpAsync(Game!, UpdatePkg!); break;
            default: await MergeToPkgAsync(Game!, UpdatePkg!); break;
        }
    }

    /// <summary>Old entry point: runs the selected mode.</summary>
    public Task MergeAsync() => RunAsync();

    private async Task MergeToPkgAsync(PkgInfo game, PkgInfo update)
    {
        var contentId = ContentIdOverride;
        await RunBusyAsync("Merging…", indeterminate: false, async ct =>
        {
            WarnIfLowDiskSpace(OutputFolder, (game.FileSize + update.FileSize) * 2);
            Log($"Merging {Path.GetFileName(game.FilePath)} + {Path.GetFileName(update.FilePath)}{(contentId != null ? $" as {contentId}" : "")}…");
            var merger = new PkgMerger { Verify = VerifyOutput };
            var output = await merger.MergeAsync(game.FilePath, update.FilePath, OutputFolder, MakeProgress(), ct, contentId);
            Finished(output, update.Icon ?? game.Icon, $"Merged PKG created:\n\n{output}", "Merge complete", merger.LastReport);
        });
    }

    /// <summary>Builds a fake PKG from the loaded game dump folder as it is, without any update.</summary>
    public async Task BuildPkgFromDumpAsync()
    {
        if (Game is not { IsFolder: true } dump) return;
        var contentId = ContentIdOverride;
        await RunBusyAsync("Building PKG from dump…", indeterminate: false, async ct =>
        {
            WarnIfLowDiskSpace(OutputFolder, dump.FileSize + (64L << 20));
            Log($"Building a PKG from {dump.FilePath} (v{dump.AppVersion}, no update){(contentId != null ? $" as {contentId}" : "")}…");
            var merger = new PkgMerger { Verify = VerifyOutput };
            var output = await merger.BuildPkgFromDumpAsync(dump.FilePath, OutputFolder, MakeProgress(), ct, contentId);
            Finished(output, dump.Icon, $"PKG built from the dump folder:\n\n{output}", "PKG created", merger.LastReport);
        });
    }

    /// <summary>Applies the update to the game's dump files only (no PKG is built).</summary>
    private async Task UpdateDumpAsync(PkgInfo game, PkgInfo update)
    {
        var inPlace = UpdateInPlace && game.IsFolder;
        var backup = BackupReplacedFiles;
        if (inPlace && !Confirm("Update the game dump folder?",
                $"Update v{update.AppVersion} will be applied to the game dump folder\n\n{game.FilePath}\n\n" +
                "The game's files stay in place: files the update changes are replaced, new files are added, nothing is deleted. " +
                (backup
                    ? "The game files that get replaced are kept in a backup folder next to the dump, so you can undo it."
                    : "Backups are turned off, so replaced game files can't be restored.") +
                "\n\nContinue?"))
            return;

        LastOutputFile = null;
        await RunBusyAsync("Updating dump files…", indeterminate: false, async ct =>
        {
            WarnIfLowDiskSpace(inPlace ? game.FilePath : OutputFolder, inPlace ? update.FileSize : game.FileSize + update.FileSize);
            Log(inPlace
                ? $"Applying update v{update.AppVersion} to {game.FilePath} (in place)…"
                : $"Applying update v{update.AppVersion} to a copy of {Path.GetFileName(game.FilePath)} in {OutputFolder}…");
            var merger = new PkgMerger { Verify = VerifyOutput };
            var output = await merger.UpdateDumpAsync(game.FilePath, update.FilePath, OutputFolder, inPlace, MakeProgress(), ct, backup);
            var text = inPlace
                ? $"The game dump folder was updated to v{update.AppVersion}:\n\n{output}" +
                  (merger.BackupFolder != null ? $"\n\nThe game files the update replaced are backed up in:\n{merger.BackupFolder}" : "")
                : $"An updated copy of the game (v{update.AppVersion}) was written to:\n\n{output}\n\nThe original game dump was not changed.";
            if (merger.BackupFolder != null) Log($"Backup of replaced game files: {merger.BackupFolder}");
            Finished(output, update.Icon ?? game.Icon, text, inPlace ? "Game dump updated" : "Updated copy written", merger.LastReport);
        });
        // Re-read the game so the card shows the new version (and PS4 Pro flag), keeping the result shown.
        if (inPlace && LastOutputFile == game.FilePath)
        {
            var (kind, status, report, progressText) = (StatusKind, StatusText, LastReport, ProgressText);
            await LoadAnyAsync(game.FilePath);
            LastOutputFile = game.FilePath;
            LastReport = report;
            StatusKind = kind;
            StatusText = status;
            ProgressText = progressText;
            Progress = 100;
        }
    }

    private void Finished(string output, byte[]? icon, string message, string title, VerifyReport? report = null)
    {
        LastOutputFile = output;
        Log($"✔ {title}: {output}");
        LastReport = report;
        if (report != null)
        {
            foreach (var p in report.Passed) Log("  ✔ " + p);
            foreach (var w in report.Warnings) Log("  ⚠ " + w);
            foreach (var p in report.Problems) Log("  ✖ " + p);
            Log((report.Ok ? "✔ " : "✖ ") + report.Summary + ".");
            var details = string.Join("\n", report.Problems.Select(p => "✖ " + p).Concat(report.Warnings.Select(w => "⚠ " + w)));
            message += "\n\n" + report.Summary + "." + (details.Length > 0 ? "\n\n" + details : "");
            if (!report.Ok) title = "Built — but verification found problems";
        }
        if (SaveIconWithOutput && icon != null)
        {
            try
            {
                var iconPath = Directory.Exists(output) ? Path.Combine(output, "..", Path.GetFileName(output) + ".png") : Path.ChangeExtension(output, ".png");
                File.WriteAllBytes(Path.GetFullPath(iconPath), icon);
                Log($"Saved icon {Path.GetFullPath(iconPath)}");
            }
            catch (Exception ex) { Log("Could not save the icon: " + ex.Message); }
        }
        _done = report == null ? (StatusKind.Done, title)
            : !report.Ok ? (StatusKind.Error, report.Summary)
            : report.Warnings.Count > 0 ? (StatusKind.Warning, $"{title} · verified with {report.Warnings.Count} warning(s)")
            : (StatusKind.Done, $"{title} · verified ✔");
        ShowMessage(title, message, report is { Ok: false } ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private VerifyReport? _lastReport;
    /// <summary>Verification result of the last build (null when verification was off).</summary>
    public VerifyReport? LastReport { get => _lastReport; private set => Set(ref _lastReport, value); }
    private (StatusKind Kind, string Text)? _done;

    // ---------- Helpers ----------
    private async Task RunBusyAsync(string status, bool indeterminate, Func<CancellationToken, Task> work)
    {
        _cts = new CancellationTokenSource();
        _done = null;
        IsBusy = true;
        IsIndeterminate = indeterminate;
        Progress = 0;
        ProgressText = status;
        SpeedText = "";
        CurrentDetail = "";
        StatusKind = StatusKind.Busy;
        StatusText = status;
        _progressStarted = DateTime.UtcNow;
        (StatusKind, string)? result = null;
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            result = (StatusKind.Warning, "Cancelled");
            Log("Operation cancelled.");
        }
        catch (Exception ex)
        {
            result = (StatusKind.Error, ex.Message);
            Log("Error: " + ex.Message);
            ShowMessage("PS4 PKG Updater", ex.Message, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            IsIndeterminate = false;
            _cts.Dispose();
            _cts = null;
            if (!indeterminate && result == null && _done != null) Progress = 100;
            if (indeterminate) { ProgressText = ""; Progress = 0; }
            RefreshStatus();
            if ((result ?? _done) is { } r)
            {
                StatusKind = r.Item1;
                StatusText = r.Item2;
                if (!indeterminate) ProgressText = r.Item2;
            }
        }
    }

    private IProgress<OperationProgress> MakeProgress() => new Progress<OperationProgress>(p =>
    {
        Progress = p.Fraction * 100;
        var pct = (int)Math.Round(p.Fraction * 100);
        if (p.BytesTotal > 0)
        {
            ProgressText = $"{Format.Bytes(p.BytesDone)} of {Format.Bytes(p.BytesTotal)}  ({pct}%)";
            var remaining = p.BytesPerSecond > 0 ? TimeSpan.FromSeconds((p.BytesTotal - p.BytesDone) / p.BytesPerSecond) : (TimeSpan?)null;
            SpeedText = $"{Format.Bytes((long)p.BytesPerSecond)}/s" + (remaining is { } r ? $"  •  {r:hh\\:mm\\:ss} remaining" : "");
        }
        else
        {
            ProgressText = $"{p.Stage}  ({pct}%)";
            var elapsed = DateTime.UtcNow - _progressStarted;
            SpeedText = $"{elapsed:hh\\:mm\\:ss} elapsed";
        }
        StatusText = p.Stage + "…";
        var building = p.Stage is "Building merged PKG" or "Building PKG";
        if (p.Detail is { Length: > 0 } d)
        {
            CurrentDetail = d;
            if (building) Log("  " + d);
        }
    });

    /// <summary>
    /// PS4 PRO READY when the game or its latest update has the NEO flag; STANDARD PS4 only when that is
    /// known to be false (updates checked: there is none, or its param.sfo was read and has no flag);
    /// otherwise unknown — no badge is shown rather than a wrong one.
    /// </summary>
    private void UpdateProStatus()
    {
        if (Game == null) ProStatus = ProStatus.Unknown;
        else if (Game.IsPs4ProEnhanced) ProStatus = ProStatus.Native;
        else if (UpdatePkg?.IsPs4ProEnhanced == true || LatestUpdate?.AddsPs4ProSupport == true) ProStatus = ProStatus.ViaUpdate;
        else if (_updatesChecked && (LatestUpdate == null || LatestUpdate.AddsPs4ProSupport == false)) ProStatus = ProStatus.NotSupported;
        else ProStatus = ProStatus.Unknown;
        OnPropertyChanged(nameof(ProStatusText));
        OnPropertyChanged(nameof(UpdateHasNoPro));
    }

    private void Reset()
    {
        Game = null;
        GameIcon = null;
        GameBackground = null;
        UpdateInfo = null;
        LatestUpdate = null;
        UpdatePkg = null;
        LastOutputFile = null;
        _updatesChecked = false;
        OnPropertyChanged(nameof(UpdateChipText));
        ProStatus = ProStatus.Unknown;
        UpdateStatus = "Load a game to check for updates.";
        Progress = 0;
        ProgressText = SpeedText = CurrentDetail = "";
        RefreshStatus();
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

    private static string Describe(PkgInfo i) => i.IsFolder ? "dump folder" : i.IsFakePkg ? "fake PKG" : "retail-encrypted PKG";

    public void Cancel() => _cts?.Cancel();

    public void Log(string line) => LogLines.Add($"[{DateTime.Now:HH:mm:ss}] {line}");

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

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
        var dlg = new OpenFolderDialog { Title = "Choose where PKGs and dump folders are saved" };
        if (Directory.Exists(OutputFolder)) dlg.InitialDirectory = OutputFolder;
        if (dlg.ShowDialog() == true) OutputFolder = dlg.FolderName;
    }

    /// <summary>Shows the output in Explorer (selected), or opens the output folder.</summary>
    private static void OpenInExplorer(string? output, string folder)
    {
        try
        {
            if (output != null && (File.Exists(output) || Directory.Exists(output)))
                Process.Start("explorer.exe", $"/select,\"{output}\"");
            else
            {
                Directory.CreateDirectory(folder);
                Process.Start("explorer.exe", $"\"{folder}\"");
            }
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
