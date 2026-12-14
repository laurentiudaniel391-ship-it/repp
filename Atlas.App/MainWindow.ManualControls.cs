using System.Diagnostics;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Atlas.Core;
using Atlas.Core.Input;
using Atlas.Core.Memory;
using Atlas.Core.Runtime;

namespace Atlas.App;

public partial class MainWindow
{
    private bool _manualBusy;
    private LiveGameplayHost? _liveHost;
    private LiveReadSession? _liveSession;
    private AutoRunFileLog? _liveLog;
    private bool _liveIsAutoFarm;

    private void InitializeManualControls()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "tools", "click_at.py"))) continue;
            ManualWorkspace.Text = dir.FullName;
            break;
        }
    }

    private async void LiveLoopStart_Click(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ManualX.Text, out int mx) || !int.TryParse(ManualY.Text, out int my) ||
            mx < 0 || mx >= 1920 || my < 0 || my >= 1080)
        {
            ManualResult.Text = "Live loop refused: movement point (Client X/Y) must be inside the 1920x1080 client.";
            return;
        }
        await StartLiveLoopAsync(continuousFarmMode: false, mx, my);
    }

    private async Task StartLiveLoopAsync(bool continuousFarmMode, int mx, int my)
    {
        if (_liveHost is not null || _closed) return;
        Action<string> setBanner = text =>
        {
            if (continuousFarmMode) AutoFarmResult.Text = text;
            else ManualResult.Text = text;
        };
        if (Shell?.Settings.Model is not { } settings)
        {
            setBanner("No settings available.");
            return;
        }
        if (!settings.LiveInputEnabled || string.IsNullOrWhiteSpace(settings.InputTargetWindowTitle))
        {
            setBanner("Refused: enable Live input and set Target window ('Path of Exile 2') first.");
            return;
        }
        string? offsetsPath = ResolveOffsetsPath();
        if (offsetsPath is null)
        {
            setBanner("Refused: data/offsets.json not found (set the agent workspace on Manual controls tab).");
            return;
        }

        _liveIsAutoFarm = continuousFarmMode;
        SetLoopUiRunning(running: true, attaching: true);
        setBanner("Attaching to the game…");
        try
        {
            var session = await Task.Run(() => LiveReadSession.OpenGameplay(offsetsPath));
            if (_closed) { session.Dispose(); return; }
            var backend = new Win32SendInputBackend(settings);
            _liveSession = session;
            int memLvl = session.InitialSnapshot.PlayerLevel;
            AutoFarmLiveLevel.Text = memLvl > 0
                ? $"Mem lvl: {memLvl} (auto)"
                : settings.CharacterLevel > 0 ? $"Mem lvl: -- (manual {settings.CharacterLevel})" : "Mem lvl: --";
            if (memLvl > 0)
                Shell!.Settings.CharacterLevel = memLvl;
            Atlas.Core.Data.DropCatalog? drops = null;
            try
            {
                string dropsPath = Path.Combine(Path.GetDirectoryName(offsetsPath) ?? ".", "drops.json");
                if (File.Exists(dropsPath))
                    drops = Atlas.Core.Data.DropCatalog.Load(dropsPath);
            }
            catch (InvalidDataException) { drops = null; }
            string workspace = ManualWorkspace.Text?.Trim() ?? "";
            string logBase = Directory.Exists(workspace) ? workspace : AppPaths.ExeDirectory();
            try { _liveLog = AutoRunFileLog.CreateInDirectory(logBase, continuousFarmMode ? "autofarm" : "autorun"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _liveLog = null; }
            LiveGameplayHost? createdHost = null;
            createdHost = new LiveGameplayHost(session.Provider, backend, settings, mx, my,
                log: line => Dispatcher.UIThread.Post(() => AppendLiveLog(line)),
                onStopped: reason => Dispatcher.UIThread.Post(() => HandleHostStopped(createdHost, reason)),
                autoSeekAndUnstick: true,
                drops: drops,
                continuousFarmMode: continuousFarmMode);
            _liveHost = createdHost;
            _liveHost.Start();
            SetLoopUiRunning(running: true, attaching: false);
            if (_liveLog is not null)
                AppendLiveLog($"{(continuousFarmMode ? "auto-farm" : "auto-run")} log: {_liveLog.Path}");
            string lvlNote = memLvl > 0 ? $" memLvl={memLvl}" : "";
            AppendLiveLog($"started (move fallback {mx},{my}); grid=({session.InitialSnapshot.PlayerGridX},{session.InitialSnapshot.PlayerGridY}) hp={session.InitialSnapshot.PlayerHealthPercent:F0}% mp={session.InitialSnapshot.PlayerManaPercent:F0}%{lvlNote}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or PlatformNotSupportedException)
        {
            _liveSession?.Dispose(); _liveSession = null; _liveHost = null;
            _liveLog?.Dispose(); _liveLog = null;
            SetLoopUiRunning(running: false, attaching: false);
            setBanner("Refused: " + ex.Message);
        }
    }

    private string? ResolveOffsetsPath()
    {
        string workspace = ManualWorkspace.Text?.Trim() ?? "";
        foreach (string candidate in new[]
        {
            Path.Combine(workspace, "data", "offsets.json"),
            Path.Combine(AppPaths.ExeDirectory(), "data", "offsets.json"),
        })
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private void LiveLoopStop_Click(object? sender, RoutedEventArgs e) => StopLiveLoop("Stopped by user");

    private void HandleHostStopped(LiveGameplayHost? host, string reason)
    {
        if (host is null || !ReferenceEquals(_liveHost, host))
            return;
        _liveHost = null;
        host.Dispose();
        _liveSession?.Dispose();
        _liveSession = null;
        SetLoopUiRunning(running: false, attaching: false);
        AppendLiveLog(reason + ".");
        _liveLog?.Dispose(); _liveLog = null;
    }

    private void StopLiveLoop(string reason)
    {
        if (_liveHost is { } host)
        {
            _liveHost = null;
            host.Stop(reason);
            host.Shutdown();
            host.Dispose();
        }
        _liveSession?.Dispose();
        _liveSession = null;
        SetLoopUiRunning(running: false, attaching: false);
        AppendLiveLog(reason + ".");
        _liveLog?.Dispose(); _liveLog = null;
    }

    private void SetLoopUiRunning(bool running, bool attaching)
    {
        LiveLoopStart.IsEnabled = !running;
        LiveLoopStop.IsEnabled = running && !attaching && !_liveIsAutoFarm;
        AutoFarmStart.IsEnabled = !running;
        AutoFarmStop.IsEnabled = running && !attaching && _liveIsAutoFarm;
        AutoFarmStatus.Text = attaching
            ? "Attaching…"
            : running && _liveIsAutoFarm
                ? "Farming (running)"
                : running
                    ? "Busy (Manual loop active)"
                    : "Stopped";
    }

    private void AppendLiveLog(string line)
    {
        try { _liveLog?.WriteLine(line); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        Avalonia.Controls.TextBox target = _liveIsAutoFarm ? AutoFarmResult : ManualResult;
        string current = target.Text ?? "";
        string[] lines = current.Split('\n');
        var kept = lines.Length > 35 ? lines[^35..] : lines;
        target.Text = string.Join("\n", kept.Append(line));
        target.CaretIndex = target.Text.Length;
    }

    private async void ManualMove_Click(object? sender, RoutedEventArgs e) => await SendManualClickAsync(false);
    private async void ManualAttack_Click(object? sender, RoutedEventArgs e) => await SendManualClickAsync(true);

    private async Task SendManualClickAsync(bool attack)
    {
        if (_manualBusy || _closed) return;
        if (ManualReviewed.IsChecked != true)
        {
            ManualResult.Text = "No input sent: review the screenshot and confirm the coordinate first.";
            return;
        }
        if (!int.TryParse(ManualX.Text, out int x) || !int.TryParse(ManualY.Text, out int y) ||
            x < 0 || x >= 1920 || y < 0 || y >= 1080)
        {
            ManualResult.Text = "No input sent: coordinates must be inside the 1920×1080 client.";
            return;
        }
        string target = ManualTarget.Text?.Trim() ?? "";
        if (attack && (ManualHostile.IsChecked != true || string.IsNullOrWhiteSpace(target) ||
                       target.Contains("Player", StringComparison.OrdinalIgnoreCase)))
        {
            ManualResult.Text = "No input sent: confirm a named hostile; names containing Player are excluded.";
            return;
        }
        string workspace = ManualWorkspace.Text?.Trim() ?? "";
        string helper = Path.Combine(workspace, "tools", "click_at.py");
        string capture = ManualCapture.Text?.Trim() ?? "";
        if (!File.Exists(helper) || !File.Exists(capture))
        {
            ManualResult.Text = "No input sent: agent workspace or screenshot path does not exist.";
            return;
        }
        _manualBusy = true;
        ManualMove.IsEnabled = ManualAttack.IsEnabled = false;
        ManualReviewed.IsChecked = ManualHostile.IsChecked = false;
        ManualResult.Text = "Validating live state and focusing Path of Exile 2…";
        try
        {
            var start = new ProcessStartInfo("python")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetFullPath(workspace),
            };
            foreach (string arg in new[] { Path.GetFullPath(helper), x.ToString(), y.ToString(),
                         "--action", attack ? "attack" : "move", "--capture", Path.GetFullPath(capture), "--confirm" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch click helper.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string output = (await stdout + "\n" + await stderr).Trim();
            ManualResult.Text = $"Helper exit code {process.ExitCode}\n{output}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            ManualResult.Text = "Click helper failed; outcome not verified: " + ex.Message;
        }
        finally
        {
            _manualBusy = false;
            ManualMove.IsEnabled = ManualAttack.IsEnabled = true;
        }
    }
}
