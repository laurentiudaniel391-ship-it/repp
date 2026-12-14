using Atlas.Core.Data;
using Atlas.Core.Ggpk;
using Atlas.Core.Localization;
using Atlas.Core.Settings;
using Atlas.Core.Steam;

namespace Atlas.Core.Diagnostics;

public enum DoctorStatus
{
    Pass,
    Warn,
    Fail,
}

public sealed record DoctorCheck(string Name, DoctorStatus Status, string Detail);

/// <summary>
/// Read-only environment diagnostics: settings load, data catalogs,
/// language pack coverage, Steam install discovery, GGPK readability,
/// and live-input gate configuration. Never modifies anything.
/// </summary>
public static class Doctor
{
    public static IReadOnlyList<DoctorCheck> Run(
        AppSettings settings,
        string settingsPath,
        string? steamRootOverride = null,
        string? processPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var checks = new List<DoctorCheck>();

        checks.Add(CheckSettings(settingsPath));
        checks.AddRange(CheckData(settings, processPath));
        checks.Add(CheckLanguage(settings));
        checks.Add(CheckSteam(settings, steamRootOverride));
        checks.Add(CheckGgpk(settings));
        checks.Add(CheckLiveInput(settings));
        checks.Add(new DoctorCheck(
            "exe-dir",
            Directory.Exists(AppPaths.ExeDirectory(processPath)) ? DoctorStatus.Pass : DoctorStatus.Fail,
            AppPaths.ExeDirectory(processPath)));

        return checks;
    }

    public static bool HasFailures(IEnumerable<DoctorCheck> checks) =>
        checks.Any(c => c.Status == DoctorStatus.Fail);

    private static DoctorCheck CheckSettings(string settingsPath)
    {
        if (!File.Exists(settingsPath))
            return new DoctorCheck("settings", DoctorStatus.Warn, $"not found at {settingsPath} (defaults in use)");
        try
        {
            _ = SettingsStore.Load(settingsPath);
            return new DoctorCheck("settings", DoctorStatus.Pass, $"loaded {settingsPath}");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            return new DoctorCheck("settings", DoctorStatus.Fail, ex.Message);
        }
    }

    private static IEnumerable<DoctorCheck> CheckData(AppSettings settings, string? processPath)
    {
        string? dir = AppPaths.ResolveDataDirectory(settings.DataDirectory, processPath);
        if (dir is null)
        {
            yield return new DoctorCheck("data", DoctorStatus.Warn,
                "no data directory (set DataDirectory or ship data/ beside the exe)");
            yield break;
        }

        yield return CatalogCheck("data:drops", Path.Combine(dir, "drops.json"),
            () => $"{DropCatalog.Load(Path.Combine(dir, "drops.json")).Count} item(s)");
        yield return CatalogCheck("data:currency", Path.Combine(dir, "currency.json"),
            () => $"{CurrencyTracker.Load(Path.Combine(dir, "currency.json")).Entries.Count} entries");
        yield return CatalogCheck("data:rules", Path.Combine(dir, "shader-rules.json"),
            () => $"{ShaderRuleLoader.Load(Path.Combine(dir, "shader-rules.json")).Count} rule(s)");
        yield return CatalogCheck("data:banks", Path.Combine(dir, "sound-banks.json"),
            () => $"{SoundBankCatalog.Load(Path.Combine(dir, "sound-banks.json")).Count} bank(s)");
        yield return CatalogCheck("data:silent-skills", Path.Combine(dir, "silent-skills.json"),
            () => $"{SoundBankCatalog.Load(Path.Combine(dir, "silent-skills.json")).Count} bank(s)");
        yield return CatalogCheck("data:silent-monsters", Path.Combine(dir, "silent-monsters.json"),
            () => $"{SoundBankCatalog.Load(Path.Combine(dir, "silent-monsters.json")).Count} bank(s)");
    }

    private static DoctorCheck CatalogCheck(string name, string path, Func<string> describe)
    {
        if (!File.Exists(path))
            return new DoctorCheck(name, DoctorStatus.Warn, $"missing {Path.GetFileName(path)}");
        try
        {
            return new DoctorCheck(name, DoctorStatus.Pass, describe());
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new DoctorCheck(name, DoctorStatus.Fail, ex.Message);
        }
    }

    private static DoctorCheck CheckLanguage(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.LanguageFile))
            return new DoctorCheck("language", DoctorStatus.Pass, "embedded English reference");
        if (!File.Exists(settings.LanguageFile))
            return new DoctorCheck("language", DoctorStatus.Warn, $"language file not found: {settings.LanguageFile}");
        try
        {
            LocalizationPack reference = LocalizationService.LoadEmbeddedReferencePack();
            LocalizationPack current = LocalizationService.LoadPackFile(settings.LanguageFile);
            var loc = new LocalizationService(reference, current);
            return new DoctorCheck("language", DoctorStatus.Pass,
                $"{current.Name}: {current.Strings.Count} keys, {loc.MissingVsReferenceCount} fall back to English");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new DoctorCheck("language", DoctorStatus.Fail, ex.Message);
        }
    }

    private static DoctorCheck CheckSteam(AppSettings settings, string? steamRootOverride)
    {
        var roots = new List<string>();
        void Add(string? root)
        {
            if (!string.IsNullOrWhiteSpace(root) && !roots.Contains(root))
                roots.Add(root);
        }
        Add(steamRootOverride);
        Add(settings.SteamIndexPath);
        Add(@"C:\Program Files (x86)\Steam");
        Add(@"C:\Program Files\Steam");

        string? install = null;
        foreach (string root in roots)
        {
            // Expand steamapps/libraryfolders.vdf first (handles Steam installs with external libraries),
            // then fall back to checking the candidate directly as a library root.
            install = SteamLocator.FindGameInstall(root)
                ?? SteamLocator.FindGameInstall(new[] { root });
            if (install is not null)
                break;
        }
        if (install is null)
            return new DoctorCheck("steam", DoctorStatus.Warn,
                "Path of Exile 2 install not found in Steam libraries (checked: " + string.Join(", ", roots) + ")");

        string retailIndex = Path.Combine(install, "Bundles2", RetailBundleReader.IndexFileName);
        string detail = File.Exists(retailIndex)
            ? $"{install} (unpacked Bundles2\\_.index.bin detected)"
            : install;
        return new DoctorCheck("steam", DoctorStatus.Pass, detail);
    }

    private static DoctorCheck CheckGgpk(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.GgpkPath))
            return new DoctorCheck("ggpk", DoctorStatus.Warn, "settings ggpkPath not set");

        // Support unpacked retail Bundles2 directory, PoE2 install root, or _.index.bin path.
        string? retailIndexPath = ResolveRetailIndexPath(settings.GgpkPath);
        if (retailIndexPath is not null)
        {
            try
            {
                (RetailBundleHeader header, _) = RetailBundleContainer.Parse(retailIndexPath);
                return new DoctorCheck("ggpk", DoctorStatus.Pass,
                    $"retail Bundles2 index {retailIndexPath}: {header.ChunkCount} chunks, {header.UncompressedSize} uncompressed bytes (encoder {header.EncoderType})");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return new DoctorCheck("ggpk", DoctorStatus.Fail, ex.Message);
            }
        }

        if (!File.Exists(settings.GgpkPath))
            return new DoctorCheck("ggpk", DoctorStatus.Fail, $"not found: {settings.GgpkPath}");
        try
        {
            using var archive = GgpkReader.Open(settings.GgpkPath);
            return new DoctorCheck("ggpk", DoctorStatus.Pass,
                $"{archive.Files.Count} files, root directory at offset {archive.RootDirectoryOffset}");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new DoctorCheck("ggpk", DoctorStatus.Fail, ex.Message);
        }
    }

    private static string? ResolveRetailIndexPath(string configuredPath)
    {
        if (File.Exists(configuredPath) &&
            Path.GetFileName(configuredPath).Equals(RetailBundleReader.IndexFileName, StringComparison.OrdinalIgnoreCase))
        {
            return configuredPath;
        }
        if (Directory.Exists(configuredPath))
        {
            string direct = Path.Combine(configuredPath, RetailBundleReader.IndexFileName);
            if (File.Exists(direct))
                return direct;
            string nested = Path.Combine(configuredPath, "Bundles2", RetailBundleReader.IndexFileName);
            if (File.Exists(nested))
                return nested;
        }
        return null;
    }

    private static DoctorCheck CheckLiveInput(AppSettings settings)
    {
        if (!settings.LiveInputEnabled)
            return new DoctorCheck("live-input", DoctorStatus.Warn,
                "disabled (enable only for supervised test phases)");
        if (string.IsNullOrWhiteSpace(settings.InputTargetWindowTitle))
            return new DoctorCheck("live-input", DoctorStatus.Fail,
                "enabled but InputTargetWindowTitle is not set");
        return new DoctorCheck("live-input", DoctorStatus.Pass,
            $"target '{settings.InputTargetWindowTitle}' (foreground must match; hold Escape to abort)");
    }
}
