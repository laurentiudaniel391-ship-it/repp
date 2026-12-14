using Atlas.Core.Localization;

namespace Atlas.Core.ViewModels;

/// <summary>
/// UI strings resolved through a <see cref="LocalizationService"/>
/// (subset packs fall back to the English reference). Assigning
/// <see cref="Service"/> raises change notifications for every string
/// property, enabling live language reload without restart.
/// </summary>
public sealed class UiStringsViewModel : ObservableObject
{
    private LocalizationService _loc;

    public UiStringsViewModel(LocalizationService localization)
    {
        _loc = localization ?? throw new ArgumentNullException(nameof(localization));
    }

    /// <summary>Active localization service; setting it notifies all string properties.</summary>
    public LocalizationService Service
    {
        get => _loc;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_loc, value))
                return;
            _loc = value;
            foreach (string name in AllPropertyNames)
                OnPropertyChanged(name);
        }
    }

    private string S(string key) => _loc.Get(key);

    public string AppName => S("app.name");
    public string TabSmoother => S("tab.smoother");
    public string TabAutopilot => S("tab.autopilot");
    public string TabFlask => S("tab.flask");
    public string TabBuffs => S("tab.buffs");
    public string TabAutoloot => S("tab.autoloot");
    public string TabOverlay => S("tab.overlay");

    public string Save => S("common.save");

    public string SmootherGamePath => S("smoother.gamePath");
    public string SmootherLocateSteam => S("smoother.locateSteam");
    public string SmootherSteamRoot => S("smoother.steamRoot");
    public string SmootherMinimap => S("smoother.minimap");
    public string SmootherDarkness => S("smoother.darkness");
    public string SmootherLights => S("smoother.lights");
    public string SmootherShadows => S("smoother.shadows");
    public string SmootherMonsterHp => S("smoother.monsterHp");
    public string SmootherZoom => S("smoother.zoom");
    public string SmootherZeroFx => S("smoother.zeroFx");
    public string SmootherMtx => S("smoother.mtx");
    public string SmootherIcons => S("smoother.icons");
    public string SmootherSoundsOff => S("smoother.soundsOff");
    public string SmootherSilentSkills => S("smoother.silentSkills");
    public string SmootherSilentMonsters => S("smoother.silentMonsters");

    public string AutopilotKillCategories => S("autopilot.killCategories");
    public string AutopilotKillNormal => S("autopilot.killNormal");
    public string AutopilotKillMagic => S("autopilot.killMagic");
    public string AutopilotKillRare => S("autopilot.killRare");
    public string AutopilotKillUnique => S("autopilot.killUnique");
    public string AutopilotEngineNote => S("autopilot.engineNote");
    public string AutopilotStart => S("autopilot.start");
    public string AutopilotStop => S("autopilot.stop");
    public string AutopilotStep => S("autopilot.step");
    public string AutopilotActionLog => S("autopilot.actionLog");
    public string SmootherApply => S("smoother.apply");
    public string SmootherRestore => S("smoother.restore");
    public string SmootherPlanButton => S("smoother.planButton");
    public string SmootherPlanPreview => S("smoother.planPreview");

    public string FlaskEnable => S("flask.enable");
    public string FlaskHealthKey => S("flask.healthKey");
    public string FlaskHealthMin => S("flask.healthMin");
    public string FlaskHealthMax => S("flask.healthMax");
    public string FlaskManaKey => S("flask.manaKey");
    public string FlaskManaThreshold => S("flask.manaThreshold");
    public string FlaskManaMin => S("flask.manaMin");

    public string BuffsInputMethod => S("buffs.inputMethod");
    public string BuffsMethodOriginal => S("buffs.methodOriginal");
    public string BuffsMethodSteam => S("buffs.methodSteam");
    public string BuffsNote => S("buffs.note");

    public string AutolootEnable => S("autoloot.enable");
    public string AutolootRadius => S("autoloot.radius");
    public string AutolootSkipOn => S("autoloot.skipOn");
    public string AutolootNote => S("autoloot.note");

    public string OverlayTitle => S("overlay.title");
    public string OverlayCurrency => S("overlay.currency");
    public string OverlayKill => S("overlay.kill");
    public string OverlayTimer => S("overlay.timer");
    public string OverlayKillPos => S("overlay.killPos");
    public string OverlayTimerPos => S("overlay.timerPos");
    public string OverlayTimerEntries => S("overlay.timerEntries");
    public string OverlayHideNames => S("overlay.hideNames");
    public string OverlayLiveInput => S("overlay.liveInput");
    public string OverlayLiveEnable => S("overlay.liveEnable");
    public string OverlayLiveTarget => S("overlay.liveTarget");
    public string OverlayLiveNote => S("overlay.liveNote");
    public string OverlayLanguageFile => S("overlay.languageFile");
    public string OverlayDataDir => S("overlay.dataDir");
    public string OverlayCurrencyTitle => S("overlay.currencyTitle");
    public string OverlayKillTitle => S("overlay.killTitle");
    public string OverlayTimerTitle => S("overlay.timerTitle");
    public string OverlayReloadLang => S("overlay.reloadLang");

    public string SmootherBundleTitle => S("smoother.bundleTitle");
    public string SmootherBundleCodec => S("smoother.bundleCodec");
    public string SmootherBundlePlan => S("smoother.bundlePlan");
    public string SmootherBundleApply => S("smoother.bundleApply");
    public string SmootherBundleRestore => S("smoother.bundleRestore");
    public string SmootherBundlePreview => S("smoother.bundlePreview");

    private static readonly string[] AllPropertyNames =
    {
        nameof(AppName), nameof(TabSmoother), nameof(TabAutopilot), nameof(TabFlask),
        nameof(TabBuffs), nameof(TabAutoloot), nameof(TabOverlay), nameof(Save),
        nameof(SmootherGamePath), nameof(SmootherLocateSteam), nameof(SmootherSteamRoot),
        nameof(SmootherMinimap), nameof(SmootherDarkness), nameof(SmootherLights),
        nameof(SmootherShadows), nameof(SmootherMonsterHp), nameof(SmootherZoom),
        nameof(SmootherZeroFx), nameof(SmootherMtx), nameof(SmootherIcons),
        nameof(SmootherSoundsOff), nameof(SmootherSilentSkills), nameof(SmootherSilentMonsters),
        nameof(AutopilotKillCategories), nameof(AutopilotKillNormal), nameof(AutopilotKillMagic),
        nameof(AutopilotKillRare), nameof(AutopilotKillUnique), nameof(AutopilotEngineNote),
        nameof(AutopilotStart), nameof(AutopilotStop), nameof(AutopilotStep), nameof(AutopilotActionLog),
        nameof(SmootherPlanButton), nameof(SmootherPlanPreview), nameof(SmootherApply), nameof(SmootherRestore),
        nameof(FlaskEnable), nameof(FlaskHealthKey), nameof(FlaskHealthMin), nameof(FlaskHealthMax),
        nameof(FlaskManaKey), nameof(FlaskManaThreshold), nameof(FlaskManaMin),
        nameof(BuffsInputMethod), nameof(BuffsMethodOriginal), nameof(BuffsMethodSteam), nameof(BuffsNote),
        nameof(AutolootEnable), nameof(AutolootRadius), nameof(AutolootSkipOn), nameof(AutolootNote),
        nameof(OverlayTitle), nameof(OverlayCurrency), nameof(OverlayKill), nameof(OverlayTimer),
        nameof(OverlayKillPos), nameof(OverlayTimerPos), nameof(OverlayTimerEntries), nameof(OverlayHideNames),
        nameof(OverlayLiveInput), nameof(OverlayLiveEnable), nameof(OverlayLiveTarget), nameof(OverlayLiveNote),
        nameof(OverlayLanguageFile), nameof(OverlayDataDir),
        nameof(OverlayCurrencyTitle), nameof(OverlayKillTitle), nameof(OverlayTimerTitle), nameof(OverlayReloadLang),
        nameof(SmootherBundleTitle), nameof(SmootherBundleCodec), nameof(SmootherBundlePlan),
        nameof(SmootherBundleApply), nameof(SmootherBundleRestore), nameof(SmootherBundlePreview),
    };
}

/// <summary>Root shell view-model: settings editor + resolved UI strings + agent run.</summary>
public sealed class ShellViewModel
{
    public ShellViewModel(SettingsViewModel settings, UiStringsViewModel strings, AgentRunViewModel? run = null)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Strings = strings ?? throw new ArgumentNullException(nameof(strings));
        Run = run ?? new AgentRunViewModel(settings.Model);
    }

    public SettingsViewModel Settings { get; }
    public UiStringsViewModel Strings { get; }
    public AgentRunViewModel Run { get; }

    /// <summary>Reloads localization from the configured LanguageFile (live, no restart).</summary>
    public void ReloadLocalization()
    {
        LocalizationPack reference = LocalizationService.LoadEmbeddedReferencePack();
        LocalizationPack? current = null;
        if (!string.IsNullOrWhiteSpace(Settings.LanguageFile) && File.Exists(Settings.LanguageFile))
            current = LocalizationService.LoadPackFile(Settings.LanguageFile);

        Strings.Service = new LocalizationService(reference, current);
        Settings.StatusMessage = current is null
            ? "Language: English (reference)."
            : $"Language: {current.Name}.";
    }
}
