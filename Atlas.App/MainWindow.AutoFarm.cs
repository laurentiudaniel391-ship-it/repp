using Atlas.Core.Memory;
using Avalonia.Interactivity;

namespace Atlas.App;

public partial class MainWindow
{
    private async void AutoFarmStart_Click(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(AutoFarmX.Text, out int mx) || !int.TryParse(AutoFarmY.Text, out int my) ||
            mx < 0 || mx >= 1920 || my < 0 || my >= 1080)
        {
            AutoFarmResult.Text = "Auto Farm refused: Fallback X/Y must be inside the 1920x1080 client.";
            return;
        }
        await StartLiveLoopAsync(continuousFarmMode: true, mx, my);
    }

    private void AutoFarmStop_Click(object? sender, RoutedEventArgs e) =>
        StopLiveLoop("Auto Farm stopped by user");

    private async void AutoFarmScanLevel_Click(object? sender, RoutedEventArgs e)
    {
        string? offsetsPath = ResolveOffsetsPath();
        if (offsetsPath is null || Shell?.Settings.Model is not { } settings)
        {
            AutoFarmResult.Text = "Scan Lvl refused: data/offsets.json not found.";
            return;
        }
        int? expected = settings.CharacterLevel > 0 ? settings.CharacterLevel : null;
        AutoFarmScanLevel.IsEnabled = false;
        AutoFarmLiveLevel.Text = "Scanning…";
        try
        {
            var (memLevel, candidates) = await Task.Run(() =>
            {
                using var session = LiveReadSession.Open(offsetsPath);
                int lvl = session.InitialSnapshot.PlayerLevel;
                var list = session.ScanPlayerLevelCandidates(expected);
                return (lvl, list);
            });
            if (memLevel > 0)
            {
                AutoFarmLiveLevel.Text = $"Mem lvl: {memLevel} (auto)";
                Shell!.Settings.CharacterLevel = memLevel;
                AutoFarmResult.Text = $"Memory Character Level active: {memLevel}";
                return;
            }
            var exclusive = candidates.Where(c => c.IsPlayerExclusive).ToList();
            if (expected is >= 2 && exclusive.Count == 1)
            {
                var hit = exclusive[0];
                var updated = OffsetsFile.Load(offsetsPath) with
                {
                    PlayerLevelComponentVtableRva = hit.ComponentVtableRva,
                    PlayerLevelOffset = hit.Offset,
                    PlayerLevelIsByte = hit.IsByte,
                };
                OffsetsFile.Save(offsetsPath, updated);
                string exeOffsets = Path.Combine(Atlas.Core.AppPaths.ExeDirectory(), "data", "offsets.json");
                if (File.Exists(exeOffsets) && !string.Equals(exeOffsets, offsetsPath, StringComparison.OrdinalIgnoreCase))
                    OffsetsFile.Save(exeOffsets, updated);
                AutoFarmLiveLevel.Text = $"Mem lvl: {hit.Value} (pinned)";
                Shell!.Settings.CharacterLevel = hit.Value;
                AutoFarmResult.Text = $"Pinned PlayerLevel to {hit.SourceNote} and saved offsets.json.";
                return;
            }
            AutoFarmLiveLevel.Text = "Mem lvl: --";
            string header = expected is null
                ? "Enter current Char lvl (>0) then click Scan Lvl again to filter matches. Player-only candidates:"
                : $"Found {exclusive.Count} player-exclusive candidate(s) for level {expected}:";
            AutoFarmResult.Text = header + Environment.NewLine +
                string.Join(Environment.NewLine, (exclusive.Count > 0 ? exclusive : candidates).Take(20).Select(c => "  " + c.SourceNote));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException)
        {
            AutoFarmLiveLevel.Text = "Mem lvl: --";
            AutoFarmResult.Text = $"Scan Lvl failed: {ex.Message}";
        }
        finally
        {
            AutoFarmScanLevel.IsEnabled = true;
        }
    }
}
