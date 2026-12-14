namespace Atlas.Core.Settings;

/// <summary>Input backend selection (mirrors the documented Original/Steam split).</summary>
public enum InputMethod
{
    Original = 0,
    Steam = 1,
}

/// <summary>
/// Local application settings. Plain JSON, user-owned file — there is
/// deliberately no license key, HWID, or activation state in this model.
/// Field set mirrors the schema documented in REPORT.md §6.
/// </summary>
public sealed class AppSettings
{
    // Game / patcher paths
    public string GgpkPath { get; set; } = "";
    public string SteamIndexPath { get; set; } = "";
    public string GameExecutable { get; set; } = "";
    public string OutputPath { get; set; } = "";

    // Smoother toggles
    public bool DisableSounds { get; set; }
    public bool SilentSkills { get; set; }
    public bool SilentMonsters { get; set; }
    public bool ZeroEffects { get; set; }
    public bool RemoveMtx { get; set; }
    public bool ImprovedShadows { get; set; }
    public bool RemoveDarkness { get; set; }
    public bool BetterLights { get; set; }
    public bool MinimapReveal { get; set; }
    public bool MonsterHp { get; set; }
    public bool ShowIcons { get; set; }
    public bool CameraZoom { get; set; }

    // Overlays
    public bool KillShowNormal { get; set; } = true;
    public bool KillShowMagic { get; set; } = true;
    public bool KillShowRare { get; set; } = true;
    public bool KillShowUnique { get; set; } = true;
    public int KillOverlayX { get; set; }
    public int KillOverlayY { get; set; }
    public int TimerOverlayX { get; set; }
    public int TimerOverlayY { get; set; }
    public int TimerEntryCount { get; set; } = 5;
    public bool TimerHideNames { get; set; }

    // Flask automation
    public bool FlaskEnabled { get; set; }
    public string HealthKey { get; set; } = "1";
    public int HealthIntervalMinMs { get; set; } = 300;
    public int HealthIntervalMaxMs { get; set; } = 800;
    public string ManaKey { get; set; } = "2";
    public int ManaThresholdPercent { get; set; } = 30;
    public int ManaIntervalMinMs { get; set; } = 300;
    public int ManaIntervalMaxMs { get; set; } = 800;

    // Combat skills (Q, W, E, R, T) & Dodge (Space)
    public bool SkillQEnabled { get; set; }
    public int SkillQCooldownMs { get; set; } = 1200;
    public bool SkillWEnabled { get; set; }
    public int SkillWCooldownMs { get; set; } = 2500;
    public bool SkillEEnabled { get; set; }
    public int SkillECooldownMs { get; set; } = 4000;
    public bool SkillREnabled { get; set; }
    public int SkillRCooldownMs { get; set; } = 5000;
    public bool SkillTEnabled { get; set; }
    public int SkillTCooldownMs { get; set; } = 8000;
    public int SkillMinManaPercent { get; set; } = 10;
    public bool DodgeEnabled { get; set; } = true;
    public int DodgeCooldownMs { get; set; } = 1800;

    // Buffs / autoloot
    public InputMethod BuffInputMethod { get; set; } = InputMethod.Original;
    public bool AutolootOn { get; set; }
    public int AutolootRadius { get; set; } = 50;
    public bool AutolootSkipOn { get; set; }

    /// <summary>Automatically cast a Town Portal, travel to town, sell non-currency items
    /// via Ctrl+Click, and return through the portal when inventory is full.</summary>
    public bool AutoSellFullInventory { get; set; } = true;

    /// <summary>Key used to cast Town Portal (default ".").</summary>
    public string PortalKey { get; set; } = ".";

    /// <summary>Zone level guard: when the current zone's monsters outlevel the character,
    /// travel back to the previous zone via Ctrl+Click (new instance). Fail-closed: never
    /// triggers while character/monster levels are unknown. (JSON: "zoneLevelGuardEnabled")</summary>
    public bool ZoneLevelGuardEnabled { get; set; } = true;

    /// <summary>Fallback character level for the zone guard when the live memory field is
    /// not configured (0 = unknown, guard inert). JSON: "characterLevel".</summary>
    public int CharacterLevel { get; set; }

    public string LastProcessName { get; set; } = "";

    // Local data files directory (drops/currency/shader-rules/sound-banks JSON)
    public string DataDirectory { get; set; } = "";

    // UI localisation: optional subset language pack file (empty = English reference)
    public string LanguageFile { get; set; } = "";

    // Live input (opt-in; both must be set before any SendInput call is made)
    public bool LiveInputEnabled { get; set; }
    public string InputTargetWindowTitle { get; set; } = "";
}
