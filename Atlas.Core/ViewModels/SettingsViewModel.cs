using Atlas.Core.Data;
using Atlas.Core.Ggpk;
using Atlas.Core.Settings;
using Atlas.Core.Steam;

namespace Atlas.Core.ViewModels;

/// <summary>
/// Settings editor view-model (UI-framework independent). Wraps
/// <see cref="AppSettings"/> with change notification; persistence via
/// <see cref="SettingsStore"/>. No license/activation state exists.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private string _statusMessage = "";

    public SettingsViewModel(AppSettings settings, string settingsPath)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        SettingsPath = settingsPath ?? throw new ArgumentNullException(nameof(settingsPath));
        SaveCommand = new RelayCommand(Save);
    }

    public string SettingsPath { get; }

    /// <summary>Optional sound-bank catalogs (loaded by the host from the data directory).</summary>
    public SoundBankCatalog? SilentSkillsCatalog { get; set; }
    public SoundBankCatalog? SilentMonstersCatalog { get; set; }

    /// <summary>The wrapped settings model.</summary>
    public AppSettings Model => _settings;

    private string _planPreview = "";

    /// <summary>Latest dry-run patch-plan manifest (not persisted).</summary>
    public string PlanPreview
    {
        get => _planPreview;
        set => SetProperty(ref _planPreview, value);
    }

    /// <summary>Plans (dry-run) archive patches with current toggles; fills PlanPreview.</summary>
    public bool BuildPlanPreview(string archivePath)
    {
        try
        {
            using var archive = GgpkReader.Open(archivePath);
            PatchPlan plan = PatchPlanner.PlanFromSettings(archive, _settings, silentSkills: SilentSkillsCatalog, silentMonsters: SilentMonstersCatalog);
            PlanPreview = PatchPlanner.ToManifestJson(plan);
            StatusMessage = plan.HasChanges
                ? $"Plan: {plan.BackupEntries.Count} file(s) would change (dry-run, nothing written)."
                : "Plan: no changes.";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            PlanPreview = "";
            StatusMessage = $"Plan failed: {ex.Message}";
            return false;
        }
    }

    public RelayCommand SaveCommand { get; }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public void Save()
    {
        SettingsStore.Save(SettingsPath, _settings);
        StatusMessage = $"Saved to {SettingsPath}";
    }

    /// <summary>Applies planned patches: writes patched copy + backup archive + manifest. Source untouched.</summary>
    public bool ApplyPatch(string sourcePath, string patchedPath, string backupPath, string manifestPath)
    {
        try
        {
            ApplyResult result = GgpkApplier.Apply(sourcePath, _settings, patchedPath, backupPath, manifestPath,
                silentSkills: SilentSkillsCatalog, silentMonsters: SilentMonstersCatalog);
            StatusMessage = $"Applied {result.Plan.BackupEntries.Count} file change(s) (source untouched).";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            StatusMessage = $"Apply failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Restores originals from a backup archive + manifest into a new archive.</summary>
    public bool RestorePatch(string patchedPath, string backupPath, string manifestPath, string restoredPath)
    {
        try
        {
            PatchPlan plan = PatchPlanner.FromManifestJson(File.ReadAllText(manifestPath));
            GgpkApplier.Restore(patchedPath, backupPath, plan, restoredPath);
            StatusMessage = "Restored originals from backup.";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            StatusMessage = $"Restore failed: {ex.Message}";
            return false;
        }
    }

    private string _bundlePlanPreview = "";

    /// <summary>Latest dry-run bundle patch-plan manifest (not persisted).</summary>
    public string BundlePlanPreview
    {
        get => _bundlePlanPreview;
        set => SetProperty(ref _bundlePlanPreview, value);
    }

    private int _bundleCodecIndex;

    /// <summary>Bundle codec selection: 0 = identity, 1 = lzss, 2 = oodle (not persisted).</summary>
    public int BundleCodecIndex
    {
        get => _bundleCodecIndex;
        set => SetProperty(ref _bundleCodecIndex, Math.Clamp(value, 0, 2));
    }

    private IBundleCodec SelectedCodec() =>
        BundleCodecIndex switch
        {
            1 => new LzssBundleCodec(),
            2 => new OodleBundleCodec(),
            _ => new IdentityBundleCodec(),
        };

    /// <summary>
    /// Virtual paths common to the GGPK listing and the bundle index
    /// (the index alone keys files by hash, so names come from GGPK).
    /// </summary>
    private static List<string> DeriveCommonPaths(string ggpkPath, BundlePayloadReader reader)
    {
        using var archive = GgpkReader.Open(ggpkPath);
        return archive.Files.Select(f => f.Path).Where(p => reader.Find(p) is not null).ToList();
    }

    /// <summary>Dry-run bundle plan preview; fills BundlePlanPreview.</summary>
    public bool BuildBundlePlanPreview(string bundlesDir, string indexPath, string ggpkPathForPaths)
    {
        try
        {
            BundleIndex index = BundleIndex.Read(indexPath);
            var reader = new BundlePayloadReader(bundlesDir, index, SelectedCodec());
            List<string> paths = DeriveCommonPaths(ggpkPathForPaths, reader);
            PatchPlan plan = PatchPlanner.PlanBundles(reader, paths, _settings,
                silentSkills: SilentSkillsCatalog, silentMonsters: SilentMonstersCatalog);
            BundlePlanPreview = PatchPlanner.ToManifestJson(plan);
            StatusMessage = plan.HasChanges
                ? $"Bundle plan: {plan.BackupEntries.Count} file(s) would change (dry-run)."
                : "Bundle plan: no changes.";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            BundlePlanPreview = "";
            StatusMessage = $"Bundle plan failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Applies bundle patches into a new bundle set (sources untouched).</summary>
    public bool ApplyBundles(string bundlesDir, string indexPath, string ggpkPathForPaths, string outDir, string backupDir, string manifestPath)
    {
        try
        {
            BundleIndex index = BundleIndex.Read(indexPath);
            var reader = new BundlePayloadReader(bundlesDir, index, SelectedCodec());
            List<string> paths = DeriveCommonPaths(ggpkPathForPaths, reader);
            BundleApplyResult result = BundleApplier.Apply(
                bundlesDir, indexPath, paths, _settings, outDir, backupDir, manifestPath,
                codec: SelectedCodec(), silentSkills: SilentSkillsCatalog, silentMonsters: SilentMonstersCatalog);
            StatusMessage = $"Applied {result.Plan.BackupEntries.Count} bundle file change(s) (sources untouched).";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            StatusMessage = $"Bundle apply failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Restores a patched bundle set from its backup set + manifest.</summary>
    public bool RestoreBundles(string patchedDir, string backupDir, string manifestPath, string restoredDir)
    {
        try
        {
            PatchPlan plan = PatchPlanner.FromManifestJson(File.ReadAllText(manifestPath));
            BundleApplier.Restore(patchedDir, backupDir, plan, restoredDir, SelectedCodec());
            StatusMessage = "Restored bundle originals from backup.";
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            StatusMessage = $"Bundle restore failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Locates Content.ggpk via Steam libraries; sets GgpkPath on success.</summary>
    public bool LocateGgpkViaSteam()
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(SteamIndexPath))
            roots.Add(SteamIndexPath);
        roots.Add(@"C:\Program Files (x86)\Steam");
        roots.Add(@"C:\Program Files\Steam");

        string? install = SteamLocator.FindGameInstall(roots);
        if (install is null)
        {
            StatusMessage = "Path of Exile 2 install not found under Steam libraries.";
            return false;
        }

        GgpkPath = Path.Combine(install, "Content.ggpk");
        StatusMessage = $"Found: {GgpkPath}";
        return true;
    }

    private void Set<T>(T value, Action<T> setter, T current, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
            return;
        setter(value);
        OnPropertyChanged(propertyName);
    }

    // ---- Paths ----
    public string GgpkPath { get => _settings.GgpkPath; set => Set(value, v => _settings.GgpkPath = v, _settings.GgpkPath, nameof(GgpkPath)); }
    public string SteamIndexPath { get => _settings.SteamIndexPath; set => Set(value, v => _settings.SteamIndexPath = v, _settings.SteamIndexPath, nameof(SteamIndexPath)); }
    public string GameExecutable { get => _settings.GameExecutable; set => Set(value, v => _settings.GameExecutable = v, _settings.GameExecutable, nameof(GameExecutable)); }

    // ---- Smoother ----
    public bool DisableSounds { get => _settings.DisableSounds; set => Set(value, v => _settings.DisableSounds = v, _settings.DisableSounds, nameof(DisableSounds)); }
    public bool SilentSkills { get => _settings.SilentSkills; set => Set(value, v => _settings.SilentSkills = v, _settings.SilentSkills, nameof(SilentSkills)); }
    public bool SilentMonsters { get => _settings.SilentMonsters; set => Set(value, v => _settings.SilentMonsters = v, _settings.SilentMonsters, nameof(SilentMonsters)); }
    public bool ZeroEffects { get => _settings.ZeroEffects; set => Set(value, v => _settings.ZeroEffects = v, _settings.ZeroEffects, nameof(ZeroEffects)); }
    public bool RemoveMtx { get => _settings.RemoveMtx; set => Set(value, v => _settings.RemoveMtx = v, _settings.RemoveMtx, nameof(RemoveMtx)); }
    public bool ImprovedShadows { get => _settings.ImprovedShadows; set => Set(value, v => _settings.ImprovedShadows = v, _settings.ImprovedShadows, nameof(ImprovedShadows)); }
    public bool RemoveDarkness { get => _settings.RemoveDarkness; set => Set(value, v => _settings.RemoveDarkness = v, _settings.RemoveDarkness, nameof(RemoveDarkness)); }
    public bool BetterLights { get => _settings.BetterLights; set => Set(value, v => _settings.BetterLights = v, _settings.BetterLights, nameof(BetterLights)); }
    public bool MinimapReveal { get => _settings.MinimapReveal; set => Set(value, v => _settings.MinimapReveal = v, _settings.MinimapReveal, nameof(MinimapReveal)); }
    public bool MonsterHp { get => _settings.MonsterHp; set => Set(value, v => _settings.MonsterHp = v, _settings.MonsterHp, nameof(MonsterHp)); }
    public bool ShowIcons { get => _settings.ShowIcons; set => Set(value, v => _settings.ShowIcons = v, _settings.ShowIcons, nameof(ShowIcons)); }
    public bool CameraZoom { get => _settings.CameraZoom; set => Set(value, v => _settings.CameraZoom = v, _settings.CameraZoom, nameof(CameraZoom)); }

    // ---- Autopilot / kill overlay ----
    public bool KillShowNormal { get => _settings.KillShowNormal; set => Set(value, v => _settings.KillShowNormal = v, _settings.KillShowNormal, nameof(KillShowNormal)); }
    public bool KillShowMagic { get => _settings.KillShowMagic; set => Set(value, v => _settings.KillShowMagic = v, _settings.KillShowMagic, nameof(KillShowMagic)); }
    public bool KillShowRare { get => _settings.KillShowRare; set => Set(value, v => _settings.KillShowRare = v, _settings.KillShowRare, nameof(KillShowRare)); }
    public bool KillShowUnique { get => _settings.KillShowUnique; set => Set(value, v => _settings.KillShowUnique = v, _settings.KillShowUnique, nameof(KillShowUnique)); }

    // ---- Overlays ----
    public int KillOverlayX { get => _settings.KillOverlayX; set => Set(value, v => _settings.KillOverlayX = v, _settings.KillOverlayX, nameof(KillOverlayX)); }
    public int KillOverlayY { get => _settings.KillOverlayY; set => Set(value, v => _settings.KillOverlayY = v, _settings.KillOverlayY, nameof(KillOverlayY)); }
    public int TimerOverlayX { get => _settings.TimerOverlayX; set => Set(value, v => _settings.TimerOverlayX = v, _settings.TimerOverlayX, nameof(TimerOverlayX)); }
    public int TimerOverlayY { get => _settings.TimerOverlayY; set => Set(value, v => _settings.TimerOverlayY = v, _settings.TimerOverlayY, nameof(TimerOverlayY)); }
    public int TimerEntryCount { get => _settings.TimerEntryCount; set => Set(value, v => _settings.TimerEntryCount = v, _settings.TimerEntryCount, nameof(TimerEntryCount)); }
    public bool TimerHideNames { get => _settings.TimerHideNames; set => Set(value, v => _settings.TimerHideNames = v, _settings.TimerHideNames, nameof(TimerHideNames)); }

    // ---- Flask ----
    public bool FlaskEnabled { get => _settings.FlaskEnabled; set => Set(value, v => _settings.FlaskEnabled = v, _settings.FlaskEnabled, nameof(FlaskEnabled)); }
    public string HealthKey { get => _settings.HealthKey; set => Set(value, v => _settings.HealthKey = v, _settings.HealthKey, nameof(HealthKey)); }
    public int HealthIntervalMinMs { get => _settings.HealthIntervalMinMs; set => Set(value, v => _settings.HealthIntervalMinMs = v, _settings.HealthIntervalMinMs, nameof(HealthIntervalMinMs)); }
    public int HealthIntervalMaxMs { get => _settings.HealthIntervalMaxMs; set => Set(value, v => _settings.HealthIntervalMaxMs = v, _settings.HealthIntervalMaxMs, nameof(HealthIntervalMaxMs)); }
    public string ManaKey { get => _settings.ManaKey; set => Set(value, v => _settings.ManaKey = v, _settings.ManaKey, nameof(ManaKey)); }
    public int ManaThresholdPercent { get => _settings.ManaThresholdPercent; set => Set(value, v => _settings.ManaThresholdPercent = v, _settings.ManaThresholdPercent, nameof(ManaThresholdPercent)); }
    public int ManaIntervalMinMs { get => _settings.ManaIntervalMinMs; set => Set(value, v => _settings.ManaIntervalMinMs = v, _settings.ManaIntervalMinMs, nameof(ManaIntervalMinMs)); }
    public int ManaIntervalMaxMs { get => _settings.ManaIntervalMaxMs; set => Set(value, v => _settings.ManaIntervalMaxMs = v, _settings.ManaIntervalMaxMs, nameof(ManaIntervalMaxMs)); }

    // ---- Combat skills (Q,W,E,R,T) & Dodge ----
    public bool SkillQEnabled { get => _settings.SkillQEnabled; set => Set(value, v => _settings.SkillQEnabled = v, _settings.SkillQEnabled, nameof(SkillQEnabled)); }
    public int SkillQCooldownMs { get => _settings.SkillQCooldownMs; set => Set(value, v => _settings.SkillQCooldownMs = v, _settings.SkillQCooldownMs, nameof(SkillQCooldownMs)); }
    public bool SkillWEnabled { get => _settings.SkillWEnabled; set => Set(value, v => _settings.SkillWEnabled = v, _settings.SkillWEnabled, nameof(SkillWEnabled)); }
    public int SkillWCooldownMs { get => _settings.SkillWCooldownMs; set => Set(value, v => _settings.SkillWCooldownMs = v, _settings.SkillWCooldownMs, nameof(SkillWCooldownMs)); }
    public bool SkillEEnabled { get => _settings.SkillEEnabled; set => Set(value, v => _settings.SkillEEnabled = v, _settings.SkillEEnabled, nameof(SkillEEnabled)); }
    public int SkillECooldownMs { get => _settings.SkillECooldownMs; set => Set(value, v => _settings.SkillECooldownMs = v, _settings.SkillECooldownMs, nameof(SkillECooldownMs)); }
    public bool SkillREnabled { get => _settings.SkillREnabled; set => Set(value, v => _settings.SkillREnabled = v, _settings.SkillREnabled, nameof(SkillREnabled)); }
    public int SkillRCooldownMs { get => _settings.SkillRCooldownMs; set => Set(value, v => _settings.SkillRCooldownMs = v, _settings.SkillRCooldownMs, nameof(SkillRCooldownMs)); }
    public bool SkillTEnabled { get => _settings.SkillTEnabled; set => Set(value, v => _settings.SkillTEnabled = v, _settings.SkillTEnabled, nameof(SkillTEnabled)); }
    public int SkillTCooldownMs { get => _settings.SkillTCooldownMs; set => Set(value, v => _settings.SkillTCooldownMs = v, _settings.SkillTCooldownMs, nameof(SkillTCooldownMs)); }
    public int SkillMinManaPercent { get => _settings.SkillMinManaPercent; set => Set(value, v => _settings.SkillMinManaPercent = v, _settings.SkillMinManaPercent, nameof(SkillMinManaPercent)); }
    public bool DodgeEnabled { get => _settings.DodgeEnabled; set => Set(value, v => _settings.DodgeEnabled = v, _settings.DodgeEnabled, nameof(DodgeEnabled)); }
    public int DodgeCooldownMs { get => _settings.DodgeCooldownMs; set => Set(value, v => _settings.DodgeCooldownMs = v, _settings.DodgeCooldownMs, nameof(DodgeCooldownMs)); }

    // ---- Buffs ----
    public int BuffInputMethodIndex
    {
        get => (int)_settings.BuffInputMethod;
        set => Set((InputMethod)Math.Clamp(value, 0, 1), v => _settings.BuffInputMethod = v, _settings.BuffInputMethod, nameof(BuffInputMethodIndex));
    }

    // ---- Autoloot ----
    public bool AutolootOn { get => _settings.AutolootOn; set => Set(value, v => _settings.AutolootOn = v, _settings.AutolootOn, nameof(AutolootOn)); }
    public int AutolootRadius { get => _settings.AutolootRadius; set => Set(value, v => _settings.AutolootRadius = v, _settings.AutolootRadius, nameof(AutolootRadius)); }
    public bool AutolootSkipOn { get => _settings.AutolootSkipOn; set => Set(value, v => _settings.AutolootSkipOn = v, _settings.AutolootSkipOn, nameof(AutolootSkipOn)); }
    public bool AutoSellFullInventory { get => _settings.AutoSellFullInventory; set => Set(value, v => _settings.AutoSellFullInventory = v, _settings.AutoSellFullInventory, nameof(AutoSellFullInventory)); }
    public string PortalKey { get => _settings.PortalKey; set => Set(value, v => _settings.PortalKey = v, _settings.PortalKey, nameof(PortalKey)); }

    // ---- Zone guard ----
    public bool ZoneLevelGuardEnabled { get => _settings.ZoneLevelGuardEnabled; set => Set(value, v => _settings.ZoneLevelGuardEnabled = v, _settings.ZoneLevelGuardEnabled, nameof(ZoneLevelGuardEnabled)); }
    public int CharacterLevel { get => _settings.CharacterLevel; set => Set(value, v => _settings.CharacterLevel = v, _settings.CharacterLevel, nameof(CharacterLevel)); }

    // ---- Local data ----
    public string DataDirectory { get => _settings.DataDirectory; set => Set(value, v => _settings.DataDirectory = v, _settings.DataDirectory, nameof(DataDirectory)); }

    // ---- Localisation ----
    public string LanguageFile { get => _settings.LanguageFile; set => Set(value, v => _settings.LanguageFile = v, _settings.LanguageFile, nameof(LanguageFile)); }

    // ---- Live input (opt-in) ----
    public bool LiveInputEnabled { get => _settings.LiveInputEnabled; set => Set(value, v => _settings.LiveInputEnabled = v, _settings.LiveInputEnabled, nameof(LiveInputEnabled)); }
    public string InputTargetWindowTitle { get => _settings.InputTargetWindowTitle; set => Set(value, v => _settings.InputTargetWindowTitle = v, _settings.InputTargetWindowTitle, nameof(InputTargetWindowTitle)); }
}
