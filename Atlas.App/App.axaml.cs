using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Atlas.Core;
using Atlas.Core.Data;
using Atlas.Core.Localization;
using Atlas.Core.Settings;
using Atlas.Core.ViewModels;

namespace Atlas.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string settingsPath = AppPaths.SettingsPath();
            AppSettings settings = SettingsStore.Load(settingsPath);

            LocalizationPack reference = LocalizationService.LoadEmbeddedReferencePack();
            LocalizationPack? current = null;
            if (!string.IsNullOrWhiteSpace(settings.LanguageFile) && File.Exists(settings.LanguageFile))
                current = LocalizationService.LoadPackFile(settings.LanguageFile);

            var localization = new LocalizationService(reference, current);

            DropCatalog? drops = null;
            CurrencyTracker? tracker = null;
            SoundBankCatalog? silentSkills = null;
            SoundBankCatalog? silentMonsters = null;
            string? dataDir = ResolveDataDirectory(settings);
            if (dataDir is not null)
            {
                drops = DropCatalog.Load(Path.Combine(dataDir, "drops.json"));
                tracker = CurrencyTracker.Load(Path.Combine(dataDir, "currency.json"));
                silentSkills = SoundBankCatalog.Load(Path.Combine(dataDir, "silent-skills.json"));
                silentMonsters = SoundBankCatalog.Load(Path.Combine(dataDir, "silent-monsters.json"));
            }

            var settingsViewModel = new SettingsViewModel(settings, settingsPath)
            {
                SilentSkillsCatalog = silentSkills,
                SilentMonstersCatalog = silentMonsters,
            };
            var shell = new ShellViewModel(
                settingsViewModel,
                new UiStringsViewModel(localization),
                new AgentRunViewModel(settings, drops, tracker));

            var main = new MainWindow { DataContext = shell };
            desktop.MainWindow = main;
            main.Show();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Configured DataDirectory, else the shipped exe-relative data probe, else null.</summary>
    private static string? ResolveDataDirectory(AppSettings settings) =>
        AppPaths.ResolveDataDirectory(settings.DataDirectory);
}
