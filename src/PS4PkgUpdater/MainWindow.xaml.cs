using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PS4PkgUpdater.ViewModels;

namespace PS4PkgUpdater;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow() : this(new MainViewModel(), processCommandLine: true) { }

    public MainViewModel ViewModel => _vm;

    public MainWindow(MainViewModel vm, bool processCommandLine)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = _vm;
        _vm.LogLines.CollectionChanged += (_, e) =>
        {
            // Scroll after the ListBox has processed the change; doing it inside the CollectionChanged
            // event makes WPF measure an items generator that hasn't seen the new item yet (crash).
            if (e.Action == NotifyCollectionChangedAction.Add)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
                });
        };
        SourceInitialized += (_, _) => EnableDarkTitleBar();
        if (processCommandLine) Loaded += async (_, _) =>
        {
            // Allow "PS4PkgUpdater.exe game.pkg" and drag-onto-exe.
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && (System.IO.File.Exists(args[1]) || System.IO.Directory.Exists(args[1]))) await _vm.LoadGameAsync(args[1]);
        };
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_vm.IsBusy && GetPkg(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_vm.IsBusy || GetPkg(e) is not { } path) return;
        await _vm.LoadAnyAsync(path);
    }

    private void OnDropZoneClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.BrowseGameCommand.CanExecute(null)) _vm.BrowseGameCommand.Execute(null);
    }

    private static string? GetPkg(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
        (files[0].EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) || files[0].EndsWith("param.sfo", StringComparison.OrdinalIgnoreCase) || System.IO.Directory.Exists(files[0])) ? files[0] : null;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0) // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));        // pre-20H1 builds
        }
        catch { /* older Windows: ignore */ }
    }
}
