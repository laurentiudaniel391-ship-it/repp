using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Atlas.App.Overlays;
using Atlas.Core.ViewModels;
using Atlas.Core.Memory;

namespace Atlas.App;

public partial class MainWindow : Window
{
    private readonly List<Window> _overlays = new();
    private readonly DispatcherTimer _runTimer;
    private Window? _currencyWindow;
    private string _currencyTitle = "Atlas Currency";
    private bool _connecting;
    private bool _discardConnection;
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();
        InitializeManualControls();

        _runTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(1),
            DispatcherPriority.Normal,
            (_, _) =>
            {
                if (Shell?.Run.IsRunning == true)
                {
                    Shell.Run.TickOnce();
                    RefreshCurrencyOverlay();
                }
            });
        _runTimer.Start();

        Closing += (_, _) =>
        {
            _closed = true;
            _runTimer.Stop();
            StopLiveLoop("Window closed");
            if (Shell is { } shell)
            {
                shell.Run.Dispose();
                shell.Settings.Save();
            }
        };
    }

    private ShellViewModel? Shell => DataContext as ShellViewModel;

    private async void ConnectLive_Click(object? sender, RoutedEventArgs e)
    {
        if (_connecting || Shell is not { } shell) return;
        _connecting = true;
        _discardConnection = false;
        shell.Run.IsRunning = false;
        if (sender is Button button) button.IsEnabled = false;
        try
        {
            string offsets = Path.Combine(AppContext.BaseDirectory, "data", "offsets.json");
            var session = await Task.Run(() => LiveReadSession.Open(offsets));
            if (_closed || _discardConnection) { session.Dispose(); return; }
            shell.Run.UseLive(session.Provider, session, session.InitialSnapshot);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            if (!_closed && !_discardConnection) shell.Run.ReportConnectionFailure(ex.Message);
        }
        finally
        {
            _connecting = false;
            if (sender is Button source) source.IsEnabled = true;
        }
    }

    private void UseMock_Click(object? sender, RoutedEventArgs e)
    {
        _discardConnection = true;
        Shell?.Run.UseMock();
    }

    private void LocateSteam_Click(object? sender, RoutedEventArgs e) => Shell?.Settings.LocateGgpkViaSteam();

    private async void PlanDryRun_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select a GGPK archive (read-only plan)",
            FileTypeFilter = new[]
            {
                new FilePickerFileType("GGPK archive") { Patterns = new[] { "*.ggpk" } },
            },
        });
        if (files.Count > 0 && files[0].Path.LocalPath is { } path)
            Shell?.Settings.BuildPlanPreview(path);
    }

    private static FilePickerOpenOptions GgpkOpenOptions(string title) => new()
    {
        AllowMultiple = false,
        Title = title,
        FileTypeFilter = new[] { new FilePickerFileType("GGPK archive") { Patterns = new[] { "*.ggpk" } } },
    };

    private async Task<string?> PickOpenAsync(FilePickerOpenOptions options)
    {
        var files = await StorageProvider.OpenFilePickerAsync(options);
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    private async void ApplyPatch_Click(object? sender, RoutedEventArgs e)
    {
        string? source = await PickOpenAsync(GgpkOpenOptions("Select source GGPK archive"));
        if (source is null || Shell is null)
            return;

        string dir = Path.GetDirectoryName(source) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(source);
        Shell.Settings.ApplyPatch(
            source,
            Path.Combine(dir, stem + ".patched.ggpk"),
            Path.Combine(dir, stem + ".backup.ggpk"),
            Path.Combine(dir, stem + ".manifest.json"));
    }

    private async void RestorePatch_Click(object? sender, RoutedEventArgs e)
    {
        if (Shell is null)
            return;

        string? patched = await PickOpenAsync(GgpkOpenOptions("Select patched GGPK archive"));
        if (patched is null) return;
        string? backup = await PickOpenAsync(GgpkOpenOptions("Select backup GGPK archive"));
        if (backup is null) return;

        var manifests = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select patch manifest (.json)",
            FileTypeFilter = new[] { new FilePickerFileType("JSON manifest") { Patterns = new[] { "*.json" } } },
        });
        if (manifests.Count == 0) return;

        IStorageFile? restored = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save restored archive as",
            SuggestedFileName = "Content.restored.ggpk",
            DefaultExtension = "ggpk",
            FileTypeChoices = new[] { new FilePickerFileType("GGPK archive") { Patterns = new[] { "*.ggpk" } } },
        });
        if (restored?.Path.LocalPath is not { } restoredPath)
            return;

        Shell.Settings.RestorePatch(patched, backup, manifests[0].Path.LocalPath!, restoredPath);
    }

    private void ReloadLanguage_Click(object? sender, RoutedEventArgs e) => Shell?.ReloadLocalization();

    private void RefreshCurrencyOverlay()
    {
        if (_currencyWindow is not null)
        {
            _currencyWindow.Content =
                OverlayWindows.BuildCurrencyPanel(_currencyTitle, Shell?.Run.Currency?.Entries);
        }
    }

    private void OpenCurrency_Click(object? sender, RoutedEventArgs e)
    {
        _currencyTitle = Shell?.Strings.OverlayCurrencyTitle ?? "Atlas Currency";
        _currencyWindow = OverlayWindows.CreateCurrency(_currencyTitle, Shell?.Run.Currency?.Entries);
        _currencyWindow.Closed += (_, _) => _currencyWindow = null;
        ShowOverlay(_currencyWindow);
    }

    private async Task<(string BundlesDir, string IndexPath, string GgpkPath)?> PickBundleInputsAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select bundles directory",
        });
        if (folders.Count == 0)
            return null;

        string bundlesDir = folders[0].Path.LocalPath!;
        string? indexPath = await PickOpenAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select bundle index (_.index.bin)",
            FileTypeFilter = new[] { new FilePickerFileType("Bundle index") { Patterns = new[] { "*.bin" } } },
        });
        if (indexPath is null)
            return null;

        string? ggpkPath = await PickOpenAsync(GgpkOpenOptions("Select Content.ggpk (for virtual paths)"));
        return ggpkPath is null ? null : (bundlesDir, indexPath, ggpkPath);
    }

    private async void BundlePlan_Click(object? sender, RoutedEventArgs e)
    {
        if (Shell is null)
            return;
        var picked = await PickBundleInputsAsync();
        if (picked is { } p)
            Shell.Settings.BuildBundlePlanPreview(p.BundlesDir, p.IndexPath, p.GgpkPath);
    }

    private async void BundleApply_Click(object? sender, RoutedEventArgs e)
    {
        if (Shell is null)
            return;
        var picked = await PickBundleInputsAsync();
        if (picked is not { } p)
            return;

        string indexDir = Path.GetDirectoryName(p.IndexPath) ?? ".";
        Shell.Settings.ApplyBundles(
            p.BundlesDir, p.IndexPath, p.GgpkPath,
            Path.Combine(indexDir, "patched"),
            Path.Combine(indexDir, "backup"),
            Path.Combine(indexDir, "manifest.json"));
    }

    private async void BundleRestore_Click(object? sender, RoutedEventArgs e)
    {
        if (Shell is null)
            return;
        var patchedFolders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select patched bundle set directory",
        });
        if (patchedFolders.Count == 0) return;
        var backupFolders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select backup bundle set directory",
        });
        if (backupFolders.Count == 0) return;

        var manifests = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select patch manifest (.json)",
            FileTypeFilter = new[] { new FilePickerFileType("JSON manifest") { Patterns = new[] { "*.json" } } },
        });
        if (manifests.Count == 0) return;

        var parentFolders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "Select parent folder for restored set",
        });
        if (parentFolders.Count == 0) return;

        string restoredDir = Path.Combine(parentFolders[0].Path.LocalPath!, "restored");
        Shell.Settings.RestoreBundles(
            patchedFolders[0].Path.LocalPath!,
            backupFolders[0].Path.LocalPath!,
            manifests[0].Path.LocalPath!,
            restoredDir);
    }

    private void OpenKill_Click(object? sender, RoutedEventArgs e) =>
        ShowOverlay(OverlayWindows.CreateKill(Shell?.Strings.OverlayKillTitle ?? "Atlas Kill"));

    private void OpenTimer_Click(object? sender, RoutedEventArgs e) =>
        ShowOverlay(OverlayWindows.CreateTimer(Shell?.Strings.OverlayTimerTitle ?? "Atlas Timer"));

    private void ShowOverlay(Window overlay)
    {
        overlay.Closed += (_, _) => _overlays.Remove(overlay);
        _overlays.Add(overlay);
        overlay.Show(this);
    }
}
