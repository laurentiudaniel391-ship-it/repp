using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Runtime;

/// <summary>
/// Start/stop movement and combat decisions for fresh, verified snapshots.
/// The host owns scheduling and guarded input delivery. This class never reads memory or sends OS input.
/// </summary>
public sealed class MovementCombatSession
{
    private static readonly (int X, int Y)[] UnstickHeadings =
    {
        (1240, 470),
        (680, 470),
        (960, 260),
        (960, 680),
        (1180, 320),
        (740, 620),
    };

    private readonly IActionSink _sink;
    private readonly int _x;
    private readonly int _y;
    private readonly int _intervalTicks;
    private readonly bool _autoSeekAndUnstick;
    private readonly AppSettings? _settings;
    private readonly DropCatalog? _drops;
    private readonly bool _continuousFarmMode;
    private const int ExploreChunkSize = 10;
    private const int LoopEscapeTicks = 40;
    private const int LootClickCooldownTicks = 8;
    private const int LootWaitTicks = 6;
    private const int ChestClickCooldownTicks = 12;
    private const int ChestWaitTicks = 10;
    private const int InteractClickCooldownTicks = 12;
    private const int InteractWaitTicks = 8;
    private const int TargetBlacklistTicks = 600;
    private const int VisitedInteractTicks = 10_000;
    private int _lastTick = -1;
    private long _lastAction = long.MinValue / 2;
    private (int X, int Y)? _lastMoveGrid;
    private (int X, int Y)? _prevPlayerGrid;
    private int _blockedStreak;
    private long _lastAreaInstance;
    private long _areaEnteredTick;
    private (int X, int Y)? _exploreGoal;
    private (double Dx, double Dy)? _exploreMomentum;
    private readonly HashSet<(int X, int Y)> _visitedExploreChunks = new();

    // Multi-step loop (ping-pong) detection over click emissions: player grid at each
    // emitted click paired with the emitted destination. The blocked streak only sees
    // per-move displacement, so A<->B oscillation with >=2-cell legs bypasses it.
    private readonly List<(int X, int Y)> _clickGridHistory = new();
    private readonly List<(int X, int Y)> _clickDestHistory = new();
    private (double Dx, double Dy)? _escapeDir;
    private (int X, int Y) _loopCenter;
    private long _escapeUntilTick = long.MinValue / 2;

    private readonly InteractTargetTracker _lootTracker = new();
    private readonly InteractTargetTracker _chestTracker = new();
    private readonly InteractTargetTracker _interactTracker = new();
    private readonly Dictionary<string, long> _transitionBlacklistUntil = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AreaTransitionInfo> _rememberedTransitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _stalledMonsterUntil = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _monsterStallStrikes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _unreachableMonsterUntil = new(StringComparer.Ordinal);

    // Zone level guard / farm zone travel: spawn grid of the current area, pending click
    // awaiting the area change, and cooldown after a timed-out attempt.
    private (int X, int Y)? _areaSpawnGrid;
    private long _travelPendingSinceTick = -1;
    private string? _travelPendingKey;
    private long _travelCooldownUntilTick = long.MinValue / 2;
    private string? _travelApproachKey;
    private int _travelApproachBestDist = int.MaxValue;
    private int _travelApproachTicks;
    private int _travelApproachStagnantTicks;
    private string? _seekTargetKey;
    private int _seekBestDist = int.MaxValue;
    private int _seekStallTicks;
    private int _areaMaxMonsterLevel = -1;
    private long _lastDodgeTick = long.MinValue / 2;
    private int _stationaryNearMonsters;
    private (int X, int Y)? _prevCombatStepGrid;
    private readonly long[] _lastSkillTick =
    {
        long.MinValue / 2, long.MinValue / 2, long.MinValue / 2, long.MinValue / 2, long.MinValue / 2,
    };
    private bool _farmForceChangeZone;
    private int _farmUnstickCount;
    private (int X, int Y)? _stuckAnchorGrid;
    private int _zeroMoveEscalations;
    private long _lastAutoDismissTick = long.MinValue / 2;
    private (string Key, long EffectiveHealth, int PlayerX, int PlayerY)? _lastAttackState;
    private int _attackStallCount;
    private int _attackBypassTicks;
    private long _deadSinceTick = -1;
    private long _lastResurrectClickTick = long.MinValue / 2;
    private long _postResurrectSettleUntilTick = long.MinValue / 2;
    private long _postTransitionSettleUntilTick = long.MinValue / 2;
    private (long EmitAtTick, string ActionKind, string Detail)? _pendingPostInteract;

    // Auto Town Portal & vendor sell state machine (Inventory Full -> '.' -> Town -> Vendor Sell -> Return Portal).
    private enum VendorRunPhase
    {
        None = 0,
        CastingPortal,
        EnteringPortal,
        InTownSelling,
        ClosingPanelsForReturn,
        ReturningToFarmZone,
    }

    private VendorRunPhase _vendorPhase;
    private long _vendorPhaseStartedTick;
    private long _vendorCooldownUntilTick = long.MinValue / 2;
    private long _portalCastAtTick = long.MinValue / 2;
    private int _portalCastAttempts;
    private long _portalClickAtTick = long.MinValue / 2;
    private PortalInfo? _rememberedPortal;
    private readonly Dictionary<string, TownNpcInfo> _rememberedTownNpcs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nonVendorNpcsThisRun = new(StringComparer.Ordinal);
    private readonly HashSet<(int X, int Y)> _unsellableSlotsThisRun = new();
    private string? _activeVendorNpcMeta;
    private long _lastVendorClickTick = long.MinValue / 2;
    private int _vendorNpcClicks;
    private long _lastSellOptionClickTick = long.MinValue / 2;
    private int _sellOptionClicks;
    private long _lastSellClickTick = long.MinValue / 2;
    private long _lastVendorDismissTick = long.MinValue / 2;
    private string? _lastSellSlotKey;
    private int _sameSlotSellAttempts;

    public MovementCombatSession(IActionSink sink, int movementX, int movementY, int intervalTicks = 3,
        bool autoSeekAndUnstick = false, AppSettings? settings = null, DropCatalog? drops = null,
        bool continuousFarmMode = false)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (movementX < 0 || movementX >= 1920) throw new ArgumentOutOfRangeException(nameof(movementX));
        if (movementY < 0 || movementY >= 1080) throw new ArgumentOutOfRangeException(nameof(movementY));
        if (intervalTicks < 1) throw new ArgumentOutOfRangeException(nameof(intervalTicks));
        _sink = sink;
        _x = movementX;
        _y = movementY;
        _intervalTicks = intervalTicks;
        _autoSeekAndUnstick = autoSeekAndUnstick || continuousFarmMode;
        _settings = settings;
        _drops = drops;
        _continuousFarmMode = continuousFarmMode;
    }

    /// <summary>True while a detected movement loop is being escaped with a locked heading.</summary>
    public bool LoopEscapeActive => _escapeDir is not null;

    /// <summary>Number of movement-loop escapes engaged since Start (0 in healthy roaming).</summary>
    public int LoopDetections { get; private set; }

    public bool IsRunning { get; private set; }
    public string Status { get; private set; } = "Stopped";
    /// <summary>Detailed intent explanation for the latest emitted or pending decision.</summary>
    public string LastIntentReason { get; private set; } = "";
    public void Start()
    {
        IsRunning = true;
        _lastTick = -1;
        _lastAction = long.MinValue / 2;
        _lastMoveGrid = null;
        _prevPlayerGrid = null;
        _blockedStreak = 0;
        _lastAreaInstance = 0;
        _areaEnteredTick = 0;
        _exploreGoal = null;
        _exploreMomentum = null;
        _visitedExploreChunks.Clear();
        ClearLoopState();
        _lootTracker.Clear();
        _chestTracker.Clear();
        _interactTracker.Clear();
        _transitionBlacklistUntil.Clear();
        _rememberedTransitions.Clear();
        _stalledMonsterUntil.Clear();
        _monsterStallStrikes.Clear();
        _unreachableMonsterUntil.Clear();
        _areaSpawnGrid = null;
        _travelPendingSinceTick = -1;
        _travelPendingKey = null;
        _travelCooldownUntilTick = long.MinValue / 2;
        _travelApproachKey = null;
        _travelApproachBestDist = int.MaxValue;
        _travelApproachTicks = 0;
        _travelApproachStagnantTicks = 0;
        _seekTargetKey = null;
        _seekBestDist = int.MaxValue;
        _seekStallTicks = 0;
        _areaMaxMonsterLevel = -1;
        _lastDodgeTick = long.MinValue / 2;
        _stationaryNearMonsters = 0;
        _prevCombatStepGrid = null;
        Array.Fill(_lastSkillTick, long.MinValue / 2);
        _farmForceChangeZone = false;
        _farmUnstickCount = 0;
        _stuckAnchorGrid = null;
        _zeroMoveEscalations = 0;
        _lastAutoDismissTick = long.MinValue / 2;
        _lastAttackState = null;
        _attackStallCount = 0;
        _attackBypassTicks = 0;
        _deadSinceTick = -1;
        _lastResurrectClickTick = long.MinValue / 2;
        _postResurrectSettleUntilTick = long.MinValue / 2;
        _postTransitionSettleUntilTick = long.MinValue / 2;
        _pendingPostInteract = null;
        ResetVendorRunState(clearCooldown: true);
        LoopDetections = 0;
        LastIntentReason = "";
        Status = "Started; awaiting fresh snapshot";
    }
    public void Stop() { IsRunning = false; Status = "Stopped"; }
    public void ResetBlockedStreak()
    {
        _lastMoveGrid = null;
        _blockedStreak = 0;
        _exploreGoal = null;
        _zeroMoveEscalations = 0;
        ClearLoopState();
    }

    /// <summary>Called by continuous farm host when stuck or movement loop occurs instead of halting:
    /// blacklists the currently chased interactable/loot, resets explore heading, and emits
    /// Escape if pinned at exact zero movement across multiple directions (open overlay map).</summary>
    public void NotifyHostStuckOrLoop(long tick = -1, int gridX = -1, int gridY = -1, bool zeroDisplacement = false)
    {
        if (tick >= 0)
        {
            _lootTracker.BlacklistActive(tick + TargetBlacklistTicks);
            _chestTracker.BlacklistActive(tick + TargetBlacklistTicks);
            _interactTracker.BlacklistActive(tick + VisitedInteractTicks);
        }
        _exploreGoal = null;
        _exploreMomentum = null;
        _blockedStreak = Math.Max(_blockedStreak + 1, 2);
        ClearLoopState();
        if (_continuousFarmMode)
        {
            if (_vendorPhase == VendorRunPhase.None)
            {
                _farmUnstickCount++;
                if (_farmUnstickCount >= 4)
                    _farmForceChangeZone = true;
            }

            if (zeroDisplacement && tick >= 0 && gridX >= 0 && gridY >= 0)
            {
                bool sameSpot = _stuckAnchorGrid is { } anchor &&
                    Math.Abs(gridX - anchor.X) + Math.Abs(gridY - anchor.Y) <= 2;
                if (sameSpot)
                    _zeroMoveEscalations++;
                else
                {
                    _stuckAnchorGrid = (gridX, gridY);
                    _zeroMoveEscalations = 1;
                }
                if (_zeroMoveEscalations >= 2 && tick >= _lastAutoDismissTick + 60)
                {
                    _pendingPostInteract = (tick + 6, "DismissPanel", "OverlayMap");
                    _lastAutoDismissTick = tick;
                    _zeroMoveEscalations = 0;
                    _attackBypassTicks = 0;
                    LastIntentReason = "Zero movement across repeated headings (overlay map open?) — pressing ESC";
                    Status = LastIntentReason;
                }
                else
                {
                    LastIntentReason = $"Pinned at ({gridX},{gridY}) escalation {_zeroMoveEscalations}/2 — trying alternate heading before ESC";
                    Status = LastIntentReason;
                }
            }
            else if (!zeroDisplacement)
            {
                _zeroMoveEscalations = 0;
            }
        }
    }

    private void ClearLoopState()
    {
        _clickGridHistory.Clear();
        _clickDestHistory.Clear();
        _escapeDir = null;
        _escapeUntilTick = long.MinValue / 2;
    }

    public bool Step(GameSnapshot snapshot)
    {
        if (!IsRunning || snapshot.Tick <= _lastTick) return false;
        _lastTick = snapshot.Tick;
        if (snapshot.AreaInstance != 0 && snapshot.AreaInstance != _lastAreaInstance)
        {
            bool changedArea = _lastAreaInstance != 0;
            _lastAreaInstance = snapshot.AreaInstance;
            _areaEnteredTick = snapshot.Tick;
            _exploreGoal = null;
            _exploreMomentum = null;
            _prevPlayerGrid = null;
            _visitedExploreChunks.Clear();
            ClearLoopState();
            _lootTracker.Clear();
            _chestTracker.Clear();
            _interactTracker.Clear();
            _transitionBlacklistUntil.Clear();
            _rememberedTransitions.Clear();
            _stalledMonsterUntil.Clear();
            _monsterStallStrikes.Clear();
            _unreachableMonsterUntil.Clear();
            _areaSpawnGrid = snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0
                ? (snapshot.PlayerGridX, snapshot.PlayerGridY)
                : null;
            _travelPendingSinceTick = -1;
            _travelPendingKey = null;
            _travelCooldownUntilTick = changedArea ? (long)snapshot.Tick + 25 : long.MinValue / 2;
            _travelApproachKey = null;
            _travelApproachBestDist = int.MaxValue;
            _travelApproachTicks = 0;
            _travelApproachStagnantTicks = 0;
            _seekTargetKey = null;
            _seekBestDist = int.MaxValue;
            _seekStallTicks = 0;
            _areaMaxMonsterLevel = -1;
            _stationaryNearMonsters = 0;
            _prevCombatStepGrid = null;
            _farmForceChangeZone = false;
            _farmUnstickCount = 0;
            _lastAttackState = null;
            _attackStallCount = 0;
            _attackBypassTicks = 0;
            if (changedArea)
            {
                _postTransitionSettleUntilTick = snapshot.Tick + 6;
                _lastMoveGrid = null;
                _blockedStreak = 0;
                _stuckAnchorGrid = null;
                _zeroMoveEscalations = 0;
                _lastAutoDismissTick = long.MinValue / 2;
                _pendingPostInteract = null;
                _rememberedPortal = null;
                _rememberedTownNpcs.Clear();
                _nonVendorNpcsThisRun.Clear();
                _unsellableSlotsThisRun.Clear();
                if (snapshot.InTown && _vendorPhase is VendorRunPhase.EnteringPortal or VendorRunPhase.CastingPortal)
                {
                    SetVendorPhase(VendorRunPhase.InTownSelling, snapshot.Tick);
                    _portalCastAttempts = 0;
                }
                else if (!snapshot.InTown && _vendorPhase is VendorRunPhase.ReturningToFarmZone or
                         VendorRunPhase.ClosingPanelsForReturn or VendorRunPhase.InTownSelling)
                {
                    ResetVendorRunState(clearCooldown: false);
                    _vendorCooldownUntilTick = snapshot.Tick + 60;
                }
                else if (_vendorPhase != VendorRunPhase.None)
                {
                    ResetVendorRunState(clearCooldown: false);
                }
            }
        }
        else if (_areaEnteredTick == 0)
        {
            _areaEnteredTick = snapshot.Tick;
        }
        RecordSeenTransitions(snapshot);
        RecordVendorWorldTargets(snapshot);
        if (_escapeDir is not null && snapshot.Tick > _escapeUntilTick)
            _escapeDir = null;
        if (_areaSpawnGrid is null && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
            _areaSpawnGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);
        if (_autoSeekAndUnstick && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
        {
            var cur = (snapshot.PlayerGridX, snapshot.PlayerGridY);
            if (_prevPlayerGrid is null)
            {
                _prevPlayerGrid = cur;
            }
            else if (_prevPlayerGrid is { } prev)
            {
                int mx = cur.Item1 - prev.X, my = cur.Item2 - prev.Y;
                if (mx * mx + my * my >= 16)
                {
                    _exploreMomentum = (mx, my);
                    _prevPlayerGrid = cur;
                }
            }
            int cx = snapshot.PlayerGridX / ExploreChunkSize;
            int cy = snapshot.PlayerGridY / ExploreChunkSize;
            for (int ox = -2; ox <= 2; ox++)
                for (int oy = -2; oy <= 2; oy++)
                    if (ox * ox + oy * oy <= 4)
                        _visitedExploreChunks.Add((cx + ox, cy + oy));
            if (_visitedExploreChunks.Count > 6000)
                _visitedExploreChunks.Clear();
        }

        if (_continuousFarmMode)
        {
            if (!double.IsFinite(snapshot.PlayerHealthPercent) || snapshot.PlayerHealthPercent < 0)
            {
                Status = "Paused: waiting for valid player HP";
                return false;
            }
            if (snapshot.PlayerHealthPercent <= 0)
                return HandleDeathInFarmMode(snapshot);
            if (_deadSinceTick >= 0)
            {
                _deadSinceTick = -1;
                _lastResurrectClickTick = long.MinValue / 2;
                _postResurrectSettleUntilTick = snapshot.Tick + 12;
                ResetBlockedStreak();
                _pendingPostInteract = null;
                Status = "Resurrected at checkpoint; resuming farm";
                return false;
            }
            if (snapshot.Tick < _postResurrectSettleUntilTick)
                return false;
        }
        else
        {
            if (!double.IsFinite(snapshot.PlayerHealthPercent) || snapshot.PlayerHealthPercent <= 0)
            {
                Stop();
                Status = $"Stopped: player dead or invalid HP (hp={snapshot.PlayerHealthPercent:F1}%)";
                return false;
            }
        }

        double minHpStop = _continuousFarmMode ? -1d : (_autoSeekAndUnstick ? 20d : 35d);
        double minManaForCombat = _continuousFarmMode ? 0d : 5d;
        double minHpParam = Math.Max(0d, minHpStop);
        if ((!_continuousFarmMode && snapshot.PlayerHealthPercent <= minHpStop) ||
            snapshot.PlayerHealthPercent > 100 || !double.IsFinite(snapshot.PlayerManaPercent) ||
            snapshot.PlayerManaPercent < 0 || snapshot.PlayerManaPercent > 100)
        {
            Stop();
            Status = $"Stopped: unsafe player state (hp={snapshot.PlayerHealthPercent:F1}%, mp={snapshot.PlayerManaPercent:F1}%, minHp={minHpStop:F0}%)";
            return false;
        }
        if ((long)snapshot.Tick - _lastAction < _intervalTicks) return false;

        if (_pendingPostInteract is { } postInteract && snapshot.Tick >= postInteract.EmitAtTick)
        {
            _pendingPostInteract = null;
            LastIntentReason = postInteract.ActionKind switch
            {
                "AdvanceDialog" => $"Skipping/advancing Quest NPC dialogue ({postInteract.Detail})",
                _ when postInteract.Detail == "OverlayMap" => "Zero movement detected while alive -> pressing ESC to dismiss overlay map",
                _ => $"Closing {postInteract.Detail} panel via ESC",
            };
            _sink.Emit(new AgentAction(postInteract.ActionKind, postInteract.Detail, snapshot.Tick));
            _lastAction = snapshot.Tick;
            Status = LastIntentReason;
            return true;
        }

        bool ExcludeStalledMonster(MonsterInfo m) => IsMonsterStalled(m, snapshot.Tick);
        if (_autoSeekAndUnstick && _vendorPhase == VendorRunPhase.None &&
            TryDodgeOutOfMonsters(snapshot, minHpParam))
        {
            _lastAction = snapshot.Tick;
            return true;
        }
        MonsterInfo? closeTarget = null;
        MonsterInfo? farTarget = null;
        if (_attackBypassTicks > 0)
        {
            _attackBypassTicks--;
        }
        else if (_autoSeekAndUnstick)
        {
            closeTarget = CombatPlanner.SelectTarget(snapshot, radius: 24, minimumHealth: minHpParam,
                minimumMana: minManaForCombat, requireHudSafeBounds: true, exclude: ExcludeStalledMonster);
            if (closeTarget is null)
                farTarget = CombatPlanner.SelectTarget(snapshot, radius: 60, minimumHealth: minHpParam,
                    minimumMana: minManaForCombat, requireHudSafeBounds: true, exclude: ExcludeStalledMonster);
        }
        else
        {
            closeTarget = CombatPlanner.SelectTarget(snapshot, minimumHealth: minHpParam,
                minimumMana: minManaForCombat, exclude: ExcludeStalledMonster);
        }

        if (closeTarget is not null)
        {
            EmitAttackAction(snapshot, closeTarget);
        }
        else if (snapshot.Monsters.Any(m => !m.IsPlayerOwned &&
                     (_autoSeekAndUnstick
                         ? (m.IsHostile == null && m.Distance >= 0 && m.Distance <= 45)
                         : (m.IsAlive != false && m.IsHostile != false))))
        {
            Status = "Paused: nearby entity lacks actionable hostility, life, range or screen-position evidence";
            return false;
        }
        else
        {
            UpdateBlockedStreak(snapshot);
            bool nonCombatHandled = false;
            if (TryTravelBack(snapshot))
            {
                nonCombatHandled = true;
            }
            else if (TryHandleVendorRun(snapshot, out bool vendorWait))
            {
                nonCombatHandled = true;
            }
            else if (vendorWait)
            {
                _blockedStreak = 0;
                _lastMoveGrid = null;
                return false;
            }
            else
            {
                bool lootHandled = TryPickupLoot(snapshot, out bool waitInPlace);
                if (waitInPlace)
                {
                    _blockedStreak = 0;
                    _lastMoveGrid = null;
                    return false;
                }
                if (lootHandled)
                {
                    nonCombatHandled = true;
                }
                else
                {
                    bool interactHandled = TryInteractWorldObject(snapshot, out bool interactWait);
                    if (interactWait)
                    {
                        _blockedStreak = 0;
                        _lastMoveGrid = null;
                        return false;
                    }
                    if (interactHandled)
                    {
                        nonCombatHandled = true;
                    }
                    else
                    {
                        bool chestHandled = TryOpenChest(snapshot, out bool chestWait);
                        if (chestWait)
                        {
                            _blockedStreak = 0;
                            _lastMoveGrid = null;
                            return false;
                        }
                        nonCombatHandled = chestHandled;
                    }
                }
            }

            if (nonCombatHandled)
            {
                _attackStallCount = 0;
                _lastAttackState = null;
            }
            else if (farTarget is not null)
            {
                EmitAttackAction(snapshot, farTarget);
            }
            else
            {
                _attackStallCount = 0;
                _lastAttackState = null;
                if (!TryFarmChangeZone(snapshot))
                {
                    var (mx, my) = SafeMovePoint(snapshot, SelectMoveDestination(snapshot));
                    _sink.Emit(new AgentAction("MoveTo", $"ground@{mx},{my}", snapshot.Tick));
                    if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
                        _lastMoveGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);
                    RecordClickAndDetectLoop(snapshot, (mx, my));
                    Status = LastIntentReason;
                }
            }
        }
        _lastAction = snapshot.Tick;
        return true;
    }

    private void EmitAttackAction(GameSnapshot snapshot, MonsterInfo target)
    {
        _farmUnstickCount = 0;
        _seekTargetKey = null;
        _seekBestDist = int.MaxValue;
        _seekStallTicks = 0;
        if (_autoSeekAndUnstick)
        {
            string mkey = MonsterKey(target);
            long effHp = target.EffectiveHealth;
            if (_lastAttackState is { } prev && prev.Key == mkey && effHp >= 0)
            {
                if (effHp < prev.EffectiveHealth)
                {
                    _attackStallCount = 0;
                    _monsterStallStrikes.Remove(mkey);
                }
                else if (effHp == prev.EffectiveHealth &&
                         (target.Distance <= 16 ||
                          Math.Abs(snapshot.PlayerGridX - prev.PlayerX) + Math.Abs(snapshot.PlayerGridY - prev.PlayerY) <= 1))
                {
                    _attackStallCount++;
                    if (_attackStallCount >= 5)
                    {
                        _attackStallCount = 0;
                        _attackBypassTicks = 3;
                        int strikes = _monsterStallStrikes.TryGetValue(mkey, out int s) ? s + 1 : 1;
                        _monsterStallStrikes[mkey] = strikes;
                        int blacklistDuration = target.Distance <= 16
                            ? (strikes == 1 ? 300 : 1800)
                            : (strikes == 1 ? 60 : 240);
                        _stalledMonsterUntil[mkey] = (long)snapshot.Tick + blacklistDuration;
                        _lastAttackState = null;
                    }
                }
                else
                {
                    _attackStallCount = 0;
                }
            }
            else
            {
                _attackStallCount = 0;
            }
            if (IsMonsterStalled(target, snapshot.Tick))
                _lastAttackState = null;
            else
                _lastAttackState = (mkey, effHp, snapshot.PlayerGridX, snapshot.PlayerGridY);
        }
        AgentAction attackAction = TryBuildSkillAction(snapshot, target)
            ?? new AgentAction("RightClickAttack", $"{target.Name}@{target.ScreenX},{target.ScreenY}", snapshot.Tick);
        _sink.Emit(attackAction);
        _lastMoveGrid = null;
        _blockedStreak = 0;
        ClearLoopState();
        string hpDesc = target.HealthMax > 0
            ? target.EsMax > 0 && target.EsCurrent >= 0
                ? $" (d={target.Distance}, hp={target.HealthCurrent}/{target.HealthMax}, es={target.EsCurrent}/{target.EsMax})"
                : $" (d={target.Distance}, hp={target.HealthCurrent}/{target.HealthMax})"
            : $" (d={target.Distance})";
        LastIntentReason = attackAction.Kind == "UseCombatSkill"
            ? $"Casting skill {attackAction.Detail[0]} on {target.Name}{hpDesc}"
            : $"Attacking {target.Name}{hpDesc}";
        Status = LastIntentReason;
    }

    private AgentAction? TryBuildSkillAction(GameSnapshot snapshot, MonsterInfo target)
    {
        if (_settings is null || snapshot.PlayerManaPercent < Math.Max(0, _settings.SkillMinManaPercent))
            return null;
        (bool Enabled, char Key, int CooldownMs)[] slots =
        {
            (_settings.SkillQEnabled, 'Q', _settings.SkillQCooldownMs),
            (_settings.SkillWEnabled, 'W', _settings.SkillWCooldownMs),
            (_settings.SkillEEnabled, 'E', _settings.SkillECooldownMs),
            (_settings.SkillREnabled, 'R', _settings.SkillRCooldownMs),
            (_settings.SkillTEnabled, 'T', _settings.SkillTCooldownMs),
        };
        for (int i = 0; i < slots.Length; i++)
        {
            if (!slots[i].Enabled)
                continue;
            int cdTicks = Math.Max(1, (int)Math.Ceiling(Math.Max(80, slots[i].CooldownMs) / 80.0));
            if (snapshot.Tick - _lastSkillTick[i] >= cdTicks)
            {
                _lastSkillTick[i] = snapshot.Tick;
                return new AgentAction("UseCombatSkill", $"{slots[i].Key}@{target.ScreenX},{target.ScreenY}", snapshot.Tick);
            }
        }
        return null;
    }

    private bool TryDodgeOutOfMonsters(GameSnapshot snapshot, double minHpParam)
    {
        if (_settings is { DodgeEnabled: false })
            return false;
        if (!double.IsFinite(snapshot.PlayerHealthPercent) || snapshot.PlayerHealthPercent <= minHpParam || snapshot.PlayerHealthPercent <= 0)
            return false;

        int closeBlockers = 0;
        foreach (MonsterInfo m in snapshot.Monsters)
        {
            if (m.IsVerifiedCombatTarget && m.Distance >= 0 && m.Distance <= 14)
                closeBlockers++;
        }

        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0 && _prevCombatStepGrid is { } prevG)
        {
            int moved = Math.Abs(snapshot.PlayerGridX - prevG.X) + Math.Abs(snapshot.PlayerGridY - prevG.Y);
            _stationaryNearMonsters = closeBlockers >= 2 && moved <= 1 ? _stationaryNearMonsters + 1 : 0;
        }
        else
        {
            _stationaryNearMonsters = 0;
        }
        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
            _prevCombatStepGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);

        int dodgeCdTicks = Math.Max(4, (int)Math.Ceiling(Math.Max(300, _settings?.DodgeCooldownMs ?? 1800) / 80.0));
        if (snapshot.Tick - _lastDodgeTick < dodgeCdTicks)
            return false;

        bool stuckInPack = (closeBlockers >= 3 && _stationaryNearMonsters >= 2) ||
                           closeBlockers >= 4 ||
                           (closeBlockers >= 1 && _blockedStreak >= 2) ||
                           (closeBlockers >= 2 && _attackStallCount >= 2);
        if (!stuckInPack)
            return false;

        (int dx, int dy) = ComputeDodgeTargetPoint(snapshot);
        _lastDodgeTick = snapshot.Tick;
        _stationaryNearMonsters = 0;
        _blockedStreak = 0;
        _lastMoveGrid = null;
        ClearLoopState();
        _sink.Emit(new AgentAction("DodgeRoll", $"dodge@{dx},{dy}", snapshot.Tick));
        LastIntentReason = $"Stuck/surrounded by {closeBlockers} monster(s) -> pressing Space (Dodge Roll) toward ({dx},{dy})";
        Status = LastIntentReason;
        return true;
    }

    private (int X, int Y) ComputeDodgeTargetPoint(GameSnapshot snapshot)
    {
        double rx = 0, ry = 0;
        bool hasGrid = snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0;
        if (hasGrid)
        {
            foreach (MonsterInfo m in snapshot.Monsters)
            {
                if (!m.IsVerifiedCombatTarget || m.Distance < 0 || m.Distance > 24 || m.GridX < 0 || m.GridY < 0)
                    continue;
                double vx = snapshot.PlayerGridX - m.GridX;
                double vy = snapshot.PlayerGridY - m.GridY;
                double d = Math.Sqrt(vx * vx + vy * vy);
                if (d > 1e-3)
                {
                    double w = 1.0 / Math.Max(1.0, d);
                    rx += vx / d * w;
                    ry += vy / d * w;
                }
            }
        }

        if (rx * rx + ry * ry > 1e-6 &&
            CombatPlanner.SelectTerrainExplorePoint(snapshot, (_x, _y), 0, preferredDir: (rx, ry),
                visitedChunks: _visitedExploreChunks, chunkSize: ExploreChunkSize) is { } terrainDodge)
        {
            return SafeMovePoint(snapshot, terrainDodge);
        }
        if (hasGrid && rx * rx + ry * ry > 1e-6)
        {
            double len = Math.Sqrt(rx * rx + ry * ry);
            var p = (snapshot.PlayerGridX, snapshot.PlayerGridY);
            var goal = (p.Item1 + (int)Math.Round(rx / len * 18), p.Item2 + (int)Math.Round(ry / len * 18));
            return SafeMovePoint(snapshot, CombatPlanner.ProjectGridToPlayableScreen(snapshot.Camera, p, goal, (_x, _y)));
        }

        // Screen fallback away from monster centroid when grids are unavailable.
        double sx = 0, sy = 0;
        foreach (MonsterInfo m in snapshot.Monsters)
        {
            if (!m.IsVerifiedCombatTarget || !m.HasScreenPosition || m.Distance > 24)
                continue;
            double vx = 960 - m.ScreenX, vy = 470 - m.ScreenY;
            double d = Math.Sqrt(vx * vx + vy * vy);
            if (d > 1e-3) { sx += vx / d; sy += vy / d; }
        }
        if (sx * sx + sy * sy > 1e-6)
        {
            double sl = Math.Sqrt(sx * sx + sy * sy);
            int tx = Math.Clamp((int)Math.Round(960 + sx / sl * 280), 220, 1700);
            int ty = Math.Clamp((int)Math.Round(470 + sy / sl * 260), 140, 820);
            return SafeMovePoint(snapshot, (tx, ty));
        }
        return SafeMovePoint(snapshot, (_x, _y));
    }

    private void EmitSafeApproachMove(GameSnapshot snapshot, (int X, int Y) rawPoint, string status)
    {
        var pt = SafeMovePoint(snapshot, rawPoint);
        _sink.Emit(new AgentAction("MoveTo", $"ground@{pt.X},{pt.Y}", snapshot.Tick));
        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
            _lastMoveGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);
        RecordClickAndDetectLoop(snapshot, pt);
        LastIntentReason = status;
        Status = status;
    }

    private (int X, int Y) SafeMovePoint(GameSnapshot snapshot, (int X, int Y) pt)
    {
        List<ScreenAvoidZone>? extra = null;
        foreach (InteractableInfo i in snapshot.Interactables)
        {
            if (!i.HasScreenPosition) continue;
            string key = TargetKey(i.Name, i.GridX, i.GridY, i.ScreenX, i.ScreenY);
            if (_interactTracker.IsBlacklisted(key, snapshot.Tick) ||
                i.Kind is InteractableKind.Waypoint or InteractableKind.QuestNpc)
            {
                extra ??= new List<ScreenAvoidZone>();
                extra.Add(new ScreenAvoidZone(i.Name, i.ScreenX, i.ScreenY, 135, 190, 85));
            }
        }
        foreach (LootInfo l in snapshot.Loot)
        {
            if (l.LabelRect is { IsValid: true } lr && !LootFilter.IsWorthPickingUp(l, _drops))
            {
                extra ??= new List<ScreenAvoidZone>();
                extra.Add(new ScreenAvoidZone(l.Name, lr.CenterX, lr.CenterY,
                    Math.Max(36, lr.Width / 2 + 12), lr.Height / 2 + 10, lr.Height / 2 + 10));
            }
        }
        return CombatPlanner.AdjustMovePointAroundHazards(pt, snapshot, extra);
    }

    private static string MonsterKey(MonsterInfo m) =>
        TargetKey(m.Name, m.GridX, m.GridY, m.ScreenX, m.ScreenY);

    private bool IsMonsterStalled(MonsterInfo m, long tick) =>
        _stalledMonsterUntil.TryGetValue(MonsterKey(m), out long until) && tick <= until;

    private bool IsMonsterUnreachable(MonsterInfo m, long tick) =>
        _unreachableMonsterUntil.TryGetValue(MonsterKey(m), out long until) && tick <= until;

    private void UpdateBlockedStreak(GameSnapshot snapshot)
    {
        if (snapshot.Tick <= _postTransitionSettleUntilTick)
        {
            _blockedStreak = 0;
            _lastMoveGrid = null;
            return;
        }
        if (!_autoSeekAndUnstick || snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0 || _lastMoveGrid is not { } prev)
            return;
        int delta = Math.Abs(snapshot.PlayerGridX - prev.X) + Math.Abs(snapshot.PlayerGridY - prev.Y);
        _blockedStreak = delta < 2 ? _blockedStreak + 1 : 0;
        if (delta >= 3)
            _zeroMoveEscalations = 0;
    }

    /// <summary>Zone level guard travel. When alive hostile monsters outlevel the character,
    /// head for the previous zone: navigate to the nearest enumerated area-transition
    /// entrance (or this area's spawn grid as fallback) and Ctrl+Click it to open a new
    /// instance there. Fail-closed: inert unless ZoneLevelGuardEnabled and both levels are
    /// known; after a Ctrl+Click it waits for the area to change (150 ticks) and backs off
    /// for 300 ticks on timeout instead of spamming clicks.</summary>
    private bool TryTravelBack(GameSnapshot snapshot)
    {
        if (_settings is not { ZoneLevelGuardEnabled: true })
            return false;
        int playerLevel = ZonePolicy.EffectivePlayerLevel(snapshot, _settings);
        if (snapshot.AreaInstance != 0)
        {
            foreach (MonsterInfo m in snapshot.Monsters)
            {
                if (m.IsAlive == true && m.IsHostile == true && m.Level > _areaMaxMonsterLevel)
                    _areaMaxMonsterLevel = m.Level;
            }
        }
        bool stuckLevelRetreat = snapshot.AreaInstance != 0 && playerLevel > 0 && _areaMaxMonsterLevel > playerLevel;
        if (!stuckLevelRetreat && ZonePolicy.Assess(snapshot, playerLevel) != ZoneAssessment.Retreat)
        {
            _travelPendingSinceTick = -1;
            return false;
        }

        if (_travelPendingSinceTick >= 0)
        {
            if (snapshot.Tick - _travelPendingSinceTick <= 150)
            {
                Status = "Traveling back: Ctrl+Click sent, waiting for new instance";
                return true;
            }
            if (_travelPendingKey is not null)
                _transitionBlacklistUntil[_travelPendingKey] = (long)snapshot.Tick + TargetBlacklistTicks;
            _travelPendingSinceTick = -1;
            _travelPendingKey = null;
            _travelCooldownUntilTick = (long)snapshot.Tick + 300;
        }
        if (snapshot.Tick <= _travelCooldownUntilTick)
            return false;

        AreaTransitionInfo? transition = SelectKnownOrVisibleTransition(snapshot, preferAwayFromSpawn: false);
        if (transition is not null)
        {
            string key = TargetKey(transition.Name, transition.GridX, transition.GridY, transition.ScreenX, transition.ScreenY);
            if (!UpdateTravelApproach(transition, key, out bool driftingAway, out bool tookTooLong))
                return false;
            if (ReadyToClickTransition(transition))
            {
                var (cx, cy) = PickTransitionClickPoint(snapshot, transition);
                EmitTravelCtrlClick(snapshot, transition.Name, transition.Distance, cx, cy, key);
                return true;
            }
            if ((_blockedStreak >= 2 || _escapeDir is not null) && transition.Distance > 20)
                return false;
            var (tx, ty) = CombatPlanner.AdjustMovePointAroundHazards(
                CombatPlanner.ComputeInteractScreenPoint(
                    snapshot, transition.GridX, transition.GridY, transition.ScreenX, transition.ScreenY, (_x, _y)),
                snapshot with { AreaTransitions = Array.Empty<AreaTransitionInfo>() });
            EmitTravelMove(snapshot, tx, ty, transition.Name);
            return true;
        }

        if (_areaSpawnGrid is { } spawn && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
        {
            int dx = snapshot.PlayerGridX - spawn.X, dy = snapshot.PlayerGridY - spawn.Y;
            int dist = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
            var (px, py) = CombatPlanner.ComputeInteractScreenPoint(
                snapshot, spawn.X, spawn.Y, -1, -1, (_x, _y));
            if (dist <= 6)
                EmitTravelCtrlClick(snapshot, "PreviousZoneEntrance", dist, px, py, null);
            else
                EmitTravelMove(snapshot, px, py, "PreviousZoneEntrance");
            return true;
        }
        return false;
    }

    private void EmitTravelCtrlClick(GameSnapshot snapshot, string name, int distance, int sx, int sy, string? key = null)
    {
        _sink.Emit(new AgentAction("CtrlClickNewInstance", $"{name} d={distance}@{sx},{sy}", snapshot.Tick));
        _travelPendingSinceTick = snapshot.Tick;
        _travelPendingKey = key;
        _lastMoveGrid = null;
        _blockedStreak = 0;
        RecordClickAndDetectLoop(snapshot, (sx, sy));
        LastIntentReason = $"Intentional zone guard retreat (outleveled) -> Ctrl+Click new instance at {name}";
        Status = $"Traveling back: zone monsters outlevel character; Ctrl+Click new instance at {name} ({sx},{sy})";
    }

    private void EmitTravelMove(GameSnapshot snapshot, int mx, int my, string targetName)
    {
        _sink.Emit(new AgentAction("MoveTo", $"ground@{mx},{my}", snapshot.Tick));
        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
            _lastMoveGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);
        RecordClickAndDetectLoop(snapshot, (mx, my));
        LastIntentReason = $"Intentional zone guard retreat: moving toward {targetName} entrance";
        Status = $"Traveling back to previous zone: moving toward {targetName} entrance ({mx},{my})";
    }

    private bool HandleDeathInFarmMode(GameSnapshot snapshot)
    {
        _interactTracker.ClearActive();
        _chestTracker.ClearActive();
        _lootTracker.ClearActive();
        _pendingPostInteract = null;
        if (_deadSinceTick < 0)
            _deadSinceTick = snapshot.Tick;
        if (snapshot.Tick - _deadSinceTick >= 12 &&
            snapshot.Tick - _lastResurrectClickTick >= 25)
        {
            (int rx, int ry) = ComputeResurrectButtonPoint(snapshot);
            _lastResurrectClickTick = snapshot.Tick;
            _sink.Emit(new AgentAction("ResurrectCheckpoint", $"checkpoint@{rx},{ry}", snapshot.Tick));
            _lastAction = snapshot.Tick;
            LastIntentReason = $"Player dead (HP=0%) -> clicking Resurrect at Checkpoint ({rx},{ry})";
            Status = LastIntentReason;
            return true;
        }
        LastIntentReason = "Player dead (HP=0%) — waiting for Resurrect at Checkpoint";
        Status = LastIntentReason;
        return false;
    }

    private static (int X, int Y) ComputeResurrectButtonPoint(GameSnapshot snapshot)
    {
        int w = snapshot.Camera?.ScreenWidth is > 100 and <= 7680 ? snapshot.Camera.ScreenWidth : 1920;
        int h = snapshot.Camera?.ScreenHeight is > 100 and <= 4320 ? snapshot.Camera.ScreenHeight : 1080;
        // Measured from live PoE2 death UI screenshot (1920x1080 -> 960, 804).
        return (w / 2, (int)Math.Round(h * 804.0 / 1080.0));
    }

    private bool TryPickupLoot(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        if (_settings is not { AutolootOn: true })
            return false;
        int radius = _settings.AutolootRadius < 0 ? 50 : _settings.AutolootRadius;

        for (int pass = 0; pass < 4; pass++)
        {
            LootInfo? loot = LootFilter.SelectLoot(snapshot, radius, _drops,
                l => _lootTracker.IsBlacklisted(TargetKey(l.Name, l.GridX, l.GridY, l.ScreenX, l.ScreenY), snapshot.Tick));
            if (loot is null)
                return false;

            string key = TargetKey(loot.Name, loot.GridX, loot.GridY, loot.ScreenX, loot.ScreenY);
            var decision = _lootTracker.Evaluate(
                snapshot, key, loot.Distance, loot.GridX, loot.GridY, loot.ScreenX, loot.ScreenY,
                (_x, _y), LootClickCooldownTicks, LootWaitTicks, arriveDist: 16, maxAttempts: 4,
                TargetBlacklistTicks, _blockedStreak, out var pt, out int attempt, loot.LabelRect);

            if (decision == InteractDecision.Blacklisted)
                continue;
            if (decision == InteractDecision.WaitInPlace)
            {
                waitInPlace = true;
                Status = $"Picking up {loot.Name} (d={loot.Distance})";
                return false;
            }
            if (decision == InteractDecision.ApproachMove)
            {
                EmitSafeApproachMove(snapshot, pt, $"Moving toward {loot.Name} ({loot.Distance} cells)");
                return true;
            }

            (int lx, int ly) = pt;
            bool isGold = loot.Name.Contains("Gold", StringComparison.OrdinalIgnoreCase);
            if (!isGold && loot.LabelRect is null && loot.ScreenX >= 0 && loot.ScreenY >= 0)
            {
                if (loot.Distance <= 22 && attempt == 2)
                    ly = Math.Max(90, loot.ScreenY - 22);
                else if (loot.Distance <= 22 && attempt == 3)
                    ly = Math.Max(90, loot.ScreenY - 40);
                else if (attempt >= 4)
                    (lx, ly) = CombatPlanner.ComputeInteractScreenPoint(
                        snapshot, loot.GridX, loot.GridY, loot.ScreenX, loot.ScreenY, (_x, _y));
            }
            else if (!isGold && loot.Distance <= 22 && attempt == 2)
            {
                ly = Math.Max(90, pt.Y - 14);
            }

            _sink.Emit(new AgentAction("PickupLoot",
                $"{loot.Name} d={loot.Distance}@{lx},{ly}", snapshot.Tick));
            _lastMoveGrid = null;
            _blockedStreak = 0;
            RecordClickAndDetectLoop(snapshot, (lx, ly));
            LastIntentReason = $"Picking up loot {loot.Name} (d={loot.Distance}, attempt {attempt}/4)";
            Status = LastIntentReason;
            return true;
        }
        return false;
    }

    private bool TryOpenChest(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        for (int pass = 0; pass < 4; pass++)
        {
            ChestInfo? chest = CombatPlanner.SelectChest(snapshot, 90,
                c => _chestTracker.IsBlacklisted(TargetKey(c.Name, c.GridX, c.GridY, c.ScreenX, c.ScreenY), snapshot.Tick));
            if (chest is null)
                return false;

            string key = TargetKey(chest.Name, chest.GridX, chest.GridY, chest.ScreenX, chest.ScreenY);
            var decision = _chestTracker.Evaluate(
                snapshot, key, chest.Distance, chest.GridX, chest.GridY, chest.ScreenX, chest.ScreenY,
                (_x, _y), ChestClickCooldownTicks, ChestWaitTicks, arriveDist: 18, maxAttempts: 4,
                TargetBlacklistTicks, _blockedStreak, out var pt, out int attempt, chest.LabelRect);

            if (decision == InteractDecision.Blacklisted)
                continue;
            if (decision == InteractDecision.WaitInPlace)
            {
                waitInPlace = true;
                Status = $"Opening {chest.Name} (d={chest.Distance})";
                return false;
            }
            if (decision == InteractDecision.ApproachMove)
            {
                EmitSafeApproachMove(snapshot, pt, $"Approaching {chest.Name} ({chest.Distance} cells)");
                return true;
            }

            _sink.Emit(new AgentAction("OpenChest",
                $"{chest.Name} d={chest.Distance}@{pt.X},{pt.Y}", snapshot.Tick));
            _lastMoveGrid = null;
            _blockedStreak = 0;
            RecordClickAndDetectLoop(snapshot, pt);
            LastIntentReason = $"Opening chest/boulder {chest.Name} (d={chest.Distance}, attempt {attempt}/4)";
            Status = LastIntentReason;
            return true;
        }
        return false;
    }

    private bool TryInteractWorldObject(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        if (!_continuousFarmMode)
            return false;
        for (int pass = 0; pass < 4; pass++)
        {
            InteractableInfo? obj = CombatPlanner.SelectInteractable(snapshot, 90,
                i => _interactTracker.IsBlacklisted(TargetKey(i.Name, i.GridX, i.GridY, i.ScreenX, i.ScreenY), snapshot.Tick));
            if (obj is null)
                return false;

            string key = TargetKey(obj.Name, obj.GridX, obj.GridY, obj.ScreenX, obj.ScreenY);
            int maxAttempts = obj.Kind is InteractableKind.Waypoint or InteractableKind.QuestNpc ? 2 : 3;
            var decision = _interactTracker.Evaluate(
                snapshot, key, obj.Distance, obj.GridX, obj.GridY, obj.ScreenX, obj.ScreenY,
                (_x, _y), InteractClickCooldownTicks, InteractWaitTicks, arriveDist: 18, maxAttempts: maxAttempts,
                VisitedInteractTicks, _blockedStreak, out var pt, out int attempt, obj.LabelRect);

            if (decision == InteractDecision.Blacklisted)
                continue;
            if (decision == InteractDecision.WaitInPlace)
            {
                waitInPlace = true;
                Status = $"Waiting on {obj.Kind} {obj.Name} (d={obj.Distance})";
                return false;
            }
            if (decision == InteractDecision.ApproachMove || obj.Distance > 20)
            {
                // Approach to within 20 cells before clicking Waypoint/Quest NPC/Event so interact succeeds reliably.
                var movePt = CombatPlanner.ComputeInteractScreenPoint(
                    snapshot, obj.GridX, obj.GridY, obj.ScreenX, obj.ScreenY, (_x, _y));
                EmitSafeApproachMove(snapshot, movePt, $"Moving to {obj.Kind} {obj.Name} ({obj.Distance} cells)");
                return true;
            }

            _sink.Emit(new AgentAction("InteractObject",
                $"{obj.Name} d={obj.Distance}@{pt.X},{pt.Y}", snapshot.Tick));
            if (obj.Kind == InteractableKind.Waypoint)
            {
                _interactTracker.ForceBlacklist(key, snapshot.Tick + VisitedInteractTicks);
                _pendingPostInteract = (snapshot.Tick + 6, "DismissPanel", obj.Name);
            }
            else if (obj.Kind == InteractableKind.QuestNpc)
            {
                _interactTracker.ForceBlacklist(key, snapshot.Tick + VisitedInteractTicks);
                _pendingPostInteract = (snapshot.Tick + 6, "AdvanceDialog", obj.Name);
            }
            else if (obj.Kind == InteractableKind.Shrine)
            {
                _interactTracker.ForceBlacklist(key, snapshot.Tick + VisitedInteractTicks);
            }
            _lastMoveGrid = null;
            _blockedStreak = 0;
            RecordClickAndDetectLoop(snapshot, pt);
            LastIntentReason = obj.Kind switch
            {
                InteractableKind.Waypoint => $"Activating Waypoint {obj.Name} (d={obj.Distance})",
                InteractableKind.QuestNpc => $"Talking to Quest NPC {obj.Name} (d={obj.Distance})",
                InteractableKind.Shrine => $"Activating Shrine {obj.Name} (d={obj.Distance})",
                _ => $"Interacting with Event {obj.Name} (d={obj.Distance})",
            };
            Status = LastIntentReason;
            return true;
        }
        return false;
    }

    private bool TryFarmChangeZone(GameSnapshot snapshot)
    {
        if (!_continuousFarmMode || snapshot.InTown)
            return false;

        if (_travelPendingSinceTick >= 0)
        {
            if (snapshot.Tick - _travelPendingSinceTick <= 150)
            {
                Status = "Changing zone: waiting for area transition";
                return true;
            }
            if (_travelPendingKey is not null)
                _transitionBlacklistUntil[_travelPendingKey] = (long)snapshot.Tick + TargetBlacklistTicks;
            _travelPendingSinceTick = -1;
            _travelPendingKey = null;
            _travelCooldownUntilTick = (long)snapshot.Tick + 150;
        }
        if (snapshot.Tick <= _travelCooldownUntilTick)
            return false;

        // Stay in a newly entered area long enough to explore & clear before chaining onward.
        long ticksInArea = snapshot.Tick - _areaEnteredTick;
        if (ticksInArea < 250 && !_farmForceChangeZone)
            return false;

        bool frontierAvailable = snapshot.Terrain is null ||
            CombatPlanner.SelectFrontierExploreStep(snapshot, _visitedExploreChunks, _exploreGoal, (_x, _y),
                ExploreChunkSize, momentumDir: _exploreMomentum) is not null;
        bool seekAvailable = CombatPlanner.SelectSeekTarget(snapshot, minimumHealth: 0d) is not null;
        bool shouldChange = _farmForceChangeZone || (!seekAvailable && !frontierAvailable) || ticksInArea >= 1500;
        if (!shouldChange)
            return false;

        string zoneTriggerReason = _farmForceChangeZone
            ? $"stuck escalation ({_farmUnstickCount} unstick cycles)"
            : (!seekAvailable && !frontierAvailable)
                ? "area cleared (no unvisited frontier or hostiles)"
                : $"dwell elapsed ({ticksInArea} ticks in area)";

        AreaTransitionInfo? transition = SelectKnownOrVisibleTransition(snapshot, preferAwayFromSpawn: true);
        if (transition is null)
            return false;

        // Avoid getting trapped chasing an offscreen cross-map entrance with no progress.
        string key = TargetKey(transition.Name, transition.GridX, transition.GridY, transition.ScreenX, transition.ScreenY);
        if (!UpdateTravelApproach(transition, key, out bool driftingAway, out bool tookTooLong) ||
            driftingAway || tookTooLong)
        {
            _transitionBlacklistUntil[key] = (long)snapshot.Tick + 400;
            _travelApproachKey = null;
            _travelApproachBestDist = int.MaxValue;
            _travelApproachTicks = 0;
            _travelApproachStagnantTicks = 0;
            _farmForceChangeZone = false;
            _travelCooldownUntilTick = (long)snapshot.Tick + 150;
            return false;
        }

        bool nearSpawn = _areaSpawnGrid is { } sp && transition.HasGridPosition &&
                         (transition.GridX - sp.X) * (transition.GridX - sp.X) +
                         (transition.GridY - sp.Y) * (transition.GridY - sp.Y) < 35 * 35;

        if (ReadyToClickTransition(transition))
        {
            var (cx, cy) = PickTransitionClickPoint(snapshot, transition);
            string kind = nearSpawn ? "CtrlClickNewInstance" : "EnterZone";
            _sink.Emit(new AgentAction(kind,
                $"{transition.Name} d={transition.Distance}@{cx},{cy}", snapshot.Tick));
            _travelPendingSinceTick = snapshot.Tick;
            _travelPendingKey = key;
            _farmForceChangeZone = false;
            _lastMoveGrid = null;
            _blockedStreak = 0;
            RecordClickAndDetectLoop(snapshot, (cx, cy));
            LastIntentReason = $"Intentional zone change ({zoneTriggerReason}) -> {(nearSpawn ? "Ctrl+Click new instance" : "enter forward")} {transition.Name}";
            Status = LastIntentReason;
            return true;
        }

        // If obstructed or looping while walking toward a distant transition, yield to unstick detour first.
        if (_blockedStreak >= 2 || _escapeDir is not null)
            return false;

        var (tx, ty) = CombatPlanner.AdjustMovePointAroundHazards(
            CombatPlanner.ComputeInteractScreenPoint(
                snapshot, transition.GridX, transition.GridY, transition.ScreenX, transition.ScreenY, (_x, _y)),
            snapshot with { AreaTransitions = Array.Empty<AreaTransitionInfo>() });
        _sink.Emit(new AgentAction("MoveTo", $"ground@{tx},{ty}", snapshot.Tick));
        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
            _lastMoveGrid = (snapshot.PlayerGridX, snapshot.PlayerGridY);
        RecordClickAndDetectLoop(snapshot, (tx, ty));
        LastIntentReason = $"Intentional zone change ({zoneTriggerReason}): walking to {transition.Name} (d={transition.Distance})";
        Status = LastIntentReason;
        return true;
    }

    private bool UpdateTravelApproach(AreaTransitionInfo transition, string key, out bool driftingAway, out bool tookTooLong)
    {
        driftingAway = false;
        tookTooLong = false;
        if (_travelApproachKey != key)
        {
            _travelApproachKey = key;
            _travelApproachBestDist = transition.Distance;
            _travelApproachTicks = 0;
            _travelApproachStagnantTicks = 0;
            return true;
        }
        _travelApproachTicks++;
        if (transition.Distance < _travelApproachBestDist - 1)
        {
            _travelApproachBestDist = transition.Distance;
            _travelApproachStagnantTicks = 0;
        }
        else
        {
            _travelApproachStagnantTicks++;
        }
        driftingAway = transition.Distance > _travelApproachBestDist + 60 && transition.Distance > 120;
        tookTooLong = (_travelApproachStagnantTicks > 25 && transition.Distance > 40) ||
                      (_travelApproachTicks > 240 && transition.Distance > 80);
        return true;
    }

    private bool ReadyToClickTransition(AreaTransitionInfo transition) =>
        transition.HasScreenPosition &&
        (transition.Distance <= 20 || (transition.Distance <= 28 && _travelApproachStagnantTicks >= 4));

    private static (int X, int Y) PickTransitionClickPoint(GameSnapshot snapshot, AreaTransitionInfo transition)
    {
        var (sw, sh) = GetScreenBounds(snapshot);
        if (transition.LabelRect is { } lr && lr.IsOnScreen(sw, sh))
            return (lr.CenterX, lr.CenterY);
        return (transition.ScreenX, transition.ScreenY);
    }

    private void ResetVendorRunState(bool clearCooldown)
    {
        _vendorPhase = VendorRunPhase.None;
        _vendorPhaseStartedTick = 0;
        if (clearCooldown)
            _vendorCooldownUntilTick = long.MinValue / 2;
        _portalCastAtTick = long.MinValue / 2;
        _portalCastAttempts = 0;
        _portalClickAtTick = long.MinValue / 2;
        _rememberedPortal = null;
        _rememberedTownNpcs.Clear();
        _nonVendorNpcsThisRun.Clear();
        _unsellableSlotsThisRun.Clear();
        _activeVendorNpcMeta = null;
        _lastVendorClickTick = long.MinValue / 2;
        _vendorNpcClicks = 0;
        _lastSellOptionClickTick = long.MinValue / 2;
        _sellOptionClicks = 0;
        _lastSellClickTick = long.MinValue / 2;
        _lastVendorDismissTick = long.MinValue / 2;
        _lastSellSlotKey = null;
        _sameSlotSellAttempts = 0;
    }

    private void SetVendorPhase(VendorRunPhase phase, long tick)
    {
        _vendorPhase = phase;
        _vendorPhaseStartedTick = tick;
        _lastMoveGrid = null;
        _blockedStreak = 0;
        ClearLoopState();
    }

    private void RecordVendorWorldTargets(GameSnapshot snapshot)
    {
        if (snapshot.Portals.Count > 0)
            _rememberedPortal = snapshot.Portals.OrderBy(p => p.Distance).First();
        if (snapshot.InTown)
        {
            foreach (TownNpcInfo npc in snapshot.TownNpcs)
                _rememberedTownNpcs[npc.MetadataPath] = npc;
        }
    }

    private bool TryHandleVendorRun(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        if (_settings is { AutoSellFullInventory: false })
            return false;

        if (_vendorPhase == VendorRunPhase.None)
        {
            if (snapshot.InTown || snapshot.Tick < _vendorCooldownUntilTick ||
                snapshot.Inventory is not { IsFull: true } inv)
                return false;

            SetVendorPhase(VendorRunPhase.CastingPortal, snapshot.Tick);
            _unsellableSlotsThisRun.Clear();
            _nonVendorNpcsThisRun.Clear();
            _portalCastAttempts = 0;
            LastIntentReason = $"Inventory full ({inv.OccupiedCells}/{inv.TotalCells} cells, {inv.SellableCount} sellable) -> starting Town Portal vendor run";
            Status = LastIntentReason;
        }

        return _vendorPhase switch
        {
            VendorRunPhase.CastingPortal => HandleCastingPortalPhase(snapshot, out waitInPlace),
            VendorRunPhase.EnteringPortal => HandlePortalTravelPhase(snapshot, returningToFarm: false, out waitInPlace),
            VendorRunPhase.InTownSelling => HandleInTownSellingPhase(snapshot, out waitInPlace),
            VendorRunPhase.ClosingPanelsForReturn => HandleClosingPanelsPhase(snapshot, out waitInPlace),
            VendorRunPhase.ReturningToFarmZone => HandlePortalTravelPhase(snapshot, returningToFarm: true, out waitInPlace),
            _ => false,
        };
    }

    private bool HandleCastingPortalPhase(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        if (snapshot.InTown)
        {
            SetVendorPhase(VendorRunPhase.InTownSelling, snapshot.Tick);
            return HandleInTownSellingPhase(snapshot, out waitInPlace);
        }

        // Reuse an already open nearby Town Portal instead of casting another.
        if (SelectNearestPortal(snapshot) is { Distance: <= 35 })
        {
            SetVendorPhase(VendorRunPhase.EnteringPortal, snapshot.Tick);
            return HandlePortalTravelPhase(snapshot, returningToFarm: false, out waitInPlace);
        }

        if (snapshot.VendorUi.InventoryVisible || snapshot.VendorUi.NpcDialogVisible || snapshot.VendorUi.VendorWindowVisible)
        {
            _sink.Emit(new AgentAction("DismissPanel", "PrePortal", snapshot.Tick));
            LastIntentReason = "Closing UI panel before casting Town Portal";
            Status = LastIntentReason;
            return true;
        }

        if (_portalCastAtTick >= 0 && snapshot.Tick - _portalCastAtTick < 40)
        {
            waitInPlace = true;
            LastIntentReason = "Waiting for Town Portal to open after pressing Portal key";
            Status = LastIntentReason;
            return false;
        }

        if (_portalCastAttempts >= 4)
        {
            ResetVendorRunState(clearCooldown: false);
            _vendorCooldownUntilTick = snapshot.Tick + 300;
            LastIntentReason = "Town Portal failed to open after 4 attempts — cooling down";
            Status = LastIntentReason;
            return false;
        }

        _portalCastAttempts++;
        _portalCastAtTick = snapshot.Tick;
        string portalKey = string.IsNullOrWhiteSpace(_settings?.PortalKey) ? "." : _settings.PortalKey;
        _sink.Emit(new AgentAction("CreatePortal", portalKey, snapshot.Tick));
        LastIntentReason = $"Inventory full -> pressing '{portalKey}' to open Town Portal (attempt {_portalCastAttempts}/4)";
        Status = LastIntentReason;
        return true;
    }

    private bool HandlePortalTravelPhase(GameSnapshot snapshot, bool returningToFarm, out bool waitInPlace)
    {
        waitInPlace = false;
        if (!returningToFarm && snapshot.InTown)
        {
            SetVendorPhase(VendorRunPhase.InTownSelling, snapshot.Tick);
            return HandleInTownSellingPhase(snapshot, out waitInPlace);
        }
        if (returningToFarm && !snapshot.InTown)
        {
            ResetVendorRunState(clearCooldown: false);
            _vendorCooldownUntilTick = snapshot.Tick + 60;
            return false;
        }

        // Wait for area transition after clicking the portal label.
        if (_portalClickAtTick >= 0 && snapshot.Tick - _portalClickAtTick < 18)
        {
            waitInPlace = true;
            Status = returningToFarm ? "Entering return portal back to farm zone" : "Entering Town Portal to town";
            return false;
        }

        PortalInfo? portal = SelectNearestPortal(snapshot);
        if (portal is null)
        {
            if (!returningToFarm && snapshot.Tick - _vendorPhaseStartedTick > 10)
            {
                _portalCastAtTick = long.MinValue / 2;
                SetVendorPhase(VendorRunPhase.CastingPortal, snapshot.Tick);
                return HandleCastingPortalPhase(snapshot, out waitInPlace);
            }
            if (returningToFarm && snapshot.Tick - _vendorPhaseStartedTick > 60)
            {
                ResetVendorRunState(clearCooldown: false);
                _vendorCooldownUntilTick = snapshot.Tick + 120;
                LastIntentReason = "No return portal found in town — resuming";
                Status = LastIntentReason;
                return false;
            }
            waitInPlace = true;
            Status = "Searching for Town Portal";
            return false;
        }

        if (snapshot.VendorUi.InventoryVisible || snapshot.VendorUi.NpcDialogVisible || snapshot.VendorUi.VendorWindowVisible)
        {
            _sink.Emit(new AgentAction("DismissPanel", "PortalClickClear", snapshot.Tick));
            LastIntentReason = "Closing UI panel before clicking portal";
            Status = LastIntentReason;
            return true;
        }

        if (portal.LabelRect is { } lr && lr.IsOnScreen(1920, 1080) && portal.Distance <= 50)
        {
            _portalClickAtTick = snapshot.Tick;
            _sink.Emit(new AgentAction("EnterPortal", $"{portal.Name} d={portal.Distance}@{lr.CenterX},{lr.CenterY}", snapshot.Tick));
            _lastMoveGrid = null;
            _blockedStreak = 0;
            LastIntentReason = returningToFarm
                ? $"Entering return portal back to farm zone (d={portal.Distance})"
                : $"Entering Town Portal to town (d={portal.Distance})";
            Status = LastIntentReason;
            return true;
        }

        if (portal.Distance <= 14 && portal.ScreenX >= 0 && portal.ScreenY >= 30)
        {
            _portalClickAtTick = snapshot.Tick;
            _sink.Emit(new AgentAction("EnterPortal", $"{portal.Name} d={portal.Distance}@{portal.ScreenX},{portal.ScreenY}", snapshot.Tick));
            _lastMoveGrid = null;
            _blockedStreak = 0;
            LastIntentReason = returningToFarm
                ? $"Entering return portal (3D target d={portal.Distance})"
                : $"Entering Town Portal (3D target d={portal.Distance})";
            Status = LastIntentReason;
            return true;
        }

        var walkPt = TownSteerOrApproach(snapshot, portal.GridX, portal.GridY, portal.ScreenX, portal.ScreenY);
        EmitSafeApproachMove(snapshot, walkPt,
            returningToFarm ? $"Walking to return portal ({portal.Distance} cells)" : $"Walking to Town Portal ({portal.Distance} cells)");
        return true;
    }

    private bool HandleInTownSellingPhase(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        if (!snapshot.InTown)
        {
            ResetVendorRunState(clearCooldown: false);
            return false;
        }

        VendorUiState ui = snapshot.VendorUi;
        // 1) Buy/Sell window & Inventory open -> Ctrl+Click next non-currency sellable item.
        if (ui.VendorWindowVisible && ui.InventoryVisible && ui.InventoryGridRect is { IsValid: true } gridRect &&
            snapshot.Inventory is { } inv)
        {
            InventoryItemInfo? nextItem = inv.Items
                .Where(i => i.IsSellable && !_unsellableSlotsThisRun.Contains((i.SlotX, i.SlotY)))
                .OrderBy(i => i.SlotX)
                .ThenBy(i => i.SlotY)
                .FirstOrDefault();

            if (nextItem is null)
            {
                SetVendorPhase(VendorRunPhase.ClosingPanelsForReturn, snapshot.Tick);
                return HandleClosingPanelsPhase(snapshot, out waitInPlace);
            }

            string slotKey = $"{nextItem.SlotX},{nextItem.SlotY}:{nextItem.MetadataPath}";
            int minSellGapTicks = _lastSellSlotKey == slotKey ? 6 : 3;
            if (snapshot.Tick - _lastSellClickTick < minSellGapTicks)
            {
                waitInPlace = true;
                Status = $"Selling items ({inv.SellableCount} remaining)...";
                return false;
            }

            if (_lastSellSlotKey == slotKey)
            {
                _sameSlotSellAttempts++;
                if (_sameSlotSellAttempts >= 3)
                {
                    _unsellableSlotsThisRun.Add((nextItem.SlotX, nextItem.SlotY));
                    _lastSellSlotKey = null;
                    _sameSlotSellAttempts = 0;
                    waitInPlace = true;
                    Status = $"Skipping non-sellable slot ({nextItem.SlotX},{nextItem.SlotY}) {nextItem.Name}";
                    return false;
                }
            }
            else
            {
                _lastSellSlotKey = slotKey;
                _sameSlotSellAttempts = 1;
            }

            (int sx, int sy) = nextItem.ScreenCenter(gridRect, inv.Width, inv.Height);
            _lastSellClickTick = snapshot.Tick;
            _sink.Emit(new AgentAction("VendorSellItem",
                $"{nextItem.Name} slot=({nextItem.SlotX},{nextItem.SlotY})@{sx},{sy}", snapshot.Tick));
            LastIntentReason = $"Ctrl+Click selling {nextItem.Name} at slot ({nextItem.SlotX},{nextItem.SlotY})";
            Status = LastIntentReason;
            return true;
        }

        // 2) NPC dialog open -> click "Buy or Sell" / "Sell" option.
        var (sw, sh) = GetScreenBounds(snapshot);
        if (ui.NpcDialogVisible)
        {
            if (ui.SellOptionRect is { } sellOpt && sellOpt.IsOnScreen(sw, sh))
            {
                if (snapshot.Tick - _lastSellOptionClickTick < 6)
                {
                    waitInPlace = true;
                    Status = "Opening vendor Buy or Sell window...";
                    return false;
                }
                if (_sellOptionClicks >= 8)
                {
                    if (!string.IsNullOrEmpty(_activeVendorNpcMeta))
                        _nonVendorNpcsThisRun.Add(_activeVendorNpcMeta);
                    _sellOptionClicks = 0;
                    _sink.Emit(new AgentAction("DismissPanel", "BuyOrSellStuck", snapshot.Tick));
                    LastIntentReason = "Buy or Sell dialogue unresponsive after 8 attempts — closing to try next vendor";
                    Status = LastIntentReason;
                    return true;
                }
                (int sx, int sy) = PickSellOptionClickPoint(sellOpt, _sellOptionClicks);
                _sellOptionClicks++;
                _lastSellOptionClickTick = snapshot.Tick;
                _sink.Emit(new AgentAction("VendorSelectSell",
                    $"BuyOrSell@{sx},{sy}", snapshot.Tick));
                LastIntentReason = "Selecting 'Buy or Sell' in vendor dialogue";
                Status = LastIntentReason;
                return true;
            }

            _sellOptionClicks = 0;
            if (!string.IsNullOrEmpty(_activeVendorNpcMeta))
                _nonVendorNpcsThisRun.Add(_activeVendorNpcMeta);
            _sink.Emit(new AgentAction("DismissPanel", "NonVendorNpc", snapshot.Tick));
            LastIntentReason = "NPC dialogue has no Sell option — closing and trying another town NPC";
            Status = LastIntentReason;
            return true;
        }
        _sellOptionClicks = 0;

        if (ui.InventoryVisible || ui.VendorWindowVisible)
        {
            // PoE 2 closes NpcDialog on 'Buy or Sell' click before both VendorBuyWindow and
            // Inventory finish opening; wait up to 15 ticks so we never ESC-cancel our own panel.
            if (snapshot.Tick - _lastSellOptionClickTick < 15)
            {
                waitInPlace = true;
                Status = $"Waiting for vendor Buy/Sell window (inv={ui.InventoryVisible}, vendor={ui.VendorWindowVisible}, grid={ui.InventoryGridRect?.IsValid == true})...";
                return false;
            }
            if (snapshot.Tick - _lastVendorDismissTick < 8)
            {
                waitInPlace = true;
                Status = $"Waiting for vendor UI reset (inv={ui.InventoryVisible}, vendor={ui.VendorWindowVisible})...";
                return false;
            }
            _lastVendorDismissTick = snapshot.Tick;
            _sink.Emit(new AgentAction("DismissPanel", "ResetVendorUi", snapshot.Tick));
            LastIntentReason = $"Resetting partial vendor UI before re-interacting (inv={ui.InventoryVisible}, vendor={ui.VendorWindowVisible}, grid={ui.InventoryGridRect?.IsValid == true}, bag={snapshot.Inventory is not null})";
            Status = LastIntentReason;
            return true;
        }

        // Safety exit from town if nothing sellable or stuck too long looking for vendor.
        if (snapshot.Inventory is { SellableCount: 0 } || snapshot.Tick - _vendorPhaseStartedTick > 360)
        {
            SetVendorPhase(VendorRunPhase.ClosingPanelsForReturn, snapshot.Tick);
            return HandleClosingPanelsPhase(snapshot, out waitInPlace);
        }

        // 3) Walk to / click nearest unvisited town vendor NPC.
        if (snapshot.Tick - _lastVendorClickTick < 10)
        {
            waitInPlace = true;
            Status = $"Walking to vendor {_activeVendorNpcMeta ?? "NPC"}...";
            return false;
        }

        TownNpcInfo? vendor = SelectBestTownVendor(snapshot);
        if (vendor is null)
        {
            SetVendorPhase(VendorRunPhase.ClosingPanelsForReturn, snapshot.Tick);
            return HandleClosingPanelsPhase(snapshot, out waitInPlace);
        }

        if (vendor.LabelRect is { } nlr && nlr.IsOnScreen(sw, sh) &&
            nlr.CenterY >= 50 && nlr.CenterY < sh - 150 &&
            vendor.Distance <= 35 && _vendorNpcClicks < 3)
        {
            _lastVendorClickTick = snapshot.Tick;
            bool sameNpc = _activeVendorNpcMeta == vendor.MetadataPath;
            _activeVendorNpcMeta = vendor.MetadataPath;
            _vendorNpcClicks = sameNpc ? (vendor.Distance <= 25 ? _vendorNpcClicks + 1 : 1) : 1;
            _sink.Emit(new AgentAction("InteractObject",
                $"{vendor.Name} d={vendor.Distance}@{nlr.CenterX},{nlr.CenterY}", snapshot.Tick));
            _lastMoveGrid = null;
            _blockedStreak = 0;
            LastIntentReason = $"Interacting with vendor {vendor.Name} (d={vendor.Distance})";
            Status = LastIntentReason;
            return true;
        }

        if (_vendorNpcClicks >= 3 && vendor.Distance <= 18)
        {
            _nonVendorNpcsThisRun.Add(vendor.MetadataPath);
            _vendorNpcClicks = 0;
            waitInPlace = true;
            Status = $"Vendor {vendor.Name} did not respond — trying next NPC";
            return false;
        }

        var walkPt = TownSteerOrApproach(snapshot, vendor.GridX, vendor.GridY, vendor.ScreenX, vendor.ScreenY);
        _vendorNpcClicks = 0;
        EmitSafeApproachMove(snapshot, walkPt, $"Walking toward vendor {vendor.Name} ({vendor.Distance} cells)");
        return true;
    }

    private (int X, int Y) TownSteerOrApproach(GameSnapshot snapshot, int gx, int gy, int sx, int sy)
    {
        if (_blockedStreak >= 2 && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0 && gx >= 0 && gy >= 0 &&
            CombatPlanner.SelectTerrainExplorePoint(snapshot, (_x, _y), _blockedStreak - 1,
                preferredDir: (gx - snapshot.PlayerGridX, gy - snapshot.PlayerGridY)) is { } detour)
        {
            return detour;
        }
        return CombatPlanner.ComputeInteractScreenPoint(snapshot, gx, gy, sx, sy, (_x, _y));
    }

    private static (int X, int Y) PickSellOptionClickPoint(UiScreenRect r, int attempt)
    {
        if (attempt <= 0)
            return (r.CenterX, r.CenterY);
        (int Dx, int Dy)[] offsets =
        {
            (0, -4), (0, 4), (-20, -2), (20, -2), (-20, 3), (20, 3), (0, -7),
        };
        var (dx, dy) = offsets[(attempt - 1) % offsets.Length];
        int minX = r.X + Math.Min(4, Math.Max(0, r.Width / 4));
        int maxX = r.X + r.Width - Math.Min(4, Math.Max(0, r.Width / 4));
        int minY = r.Y + Math.Min(2, Math.Max(0, r.Height / 4));
        int maxY = r.Y + r.Height - Math.Min(2, Math.Max(0, r.Height / 4));
        return (Math.Clamp(r.CenterX + dx, Math.Min(r.X, minX), Math.Max(r.X, maxX)),
                Math.Clamp(r.CenterY + dy, Math.Min(r.Y, minY), Math.Max(r.Y, maxY)));
    }

    private bool HandleClosingPanelsPhase(GameSnapshot snapshot, out bool waitInPlace)
    {
        waitInPlace = false;
        VendorUiState ui = snapshot.VendorUi;
        if (ui.VendorWindowVisible || ui.NpcDialogVisible || ui.InventoryVisible)
        {
            if (snapshot.Tick - _lastVendorDismissTick < 5)
            {
                waitInPlace = true;
                Status = "Closing vendor UI before returning to portal...";
                return false;
            }
            _lastVendorDismissTick = snapshot.Tick;
            _sink.Emit(new AgentAction("DismissPanel", "VendorUi", snapshot.Tick));
            LastIntentReason = "Closing vendor dialogue/UI before entering return portal";
            Status = LastIntentReason;
            return true;
        }

        _portalClickAtTick = long.MinValue / 2;
        SetVendorPhase(VendorRunPhase.ReturningToFarmZone, snapshot.Tick);
        return HandlePortalTravelPhase(snapshot, returningToFarm: true, out waitInPlace);
    }

    private PortalInfo? SelectNearestPortal(GameSnapshot snapshot)
    {
        if (snapshot.Portals.Count > 0)
            return snapshot.Portals.OrderBy(p => p.Distance).First();
        if (_rememberedPortal is { HasGridPosition: true } rp && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
        {
            int dx = rp.GridX - snapshot.PlayerGridX, dy = rp.GridY - snapshot.PlayerGridY;
            int dist = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
            return rp with { Distance = dist, ScreenX = -1, ScreenY = -1, LabelRect = null };
        }
        return null;
    }

    private TownNpcInfo? SelectBestTownVendor(GameSnapshot snapshot)
    {
        TownNpcInfo? visible = snapshot.TownNpcs
            .Where(n => !_nonVendorNpcsThisRun.Contains(n.MetadataPath))
            .OrderByDescending(n => n.IsKnownVendor)
            .ThenBy(n => n.Distance)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (visible is not null)
            return visible;

        if (snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
            return null;

        TownNpcInfo? best = null;
        int bestDist = int.MaxValue;
        bool bestKnown = false;
        foreach (TownNpcInfo npc in _rememberedTownNpcs.Values)
        {
            if (_nonVendorNpcsThisRun.Contains(npc.MetadataPath) || !npc.HasGridPosition)
                continue;
            int dx = npc.GridX - snapshot.PlayerGridX, dy = npc.GridY - snapshot.PlayerGridY;
            int dist = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
            if (best is null || (npc.IsKnownVendor && !bestKnown) || (npc.IsKnownVendor == bestKnown && dist < bestDist))
            {
                best = npc with { Distance = dist, ScreenX = -1, ScreenY = -1, LabelRect = null };
                bestDist = dist;
                bestKnown = npc.IsKnownVendor;
            }
        }
        return best;
    }

    private void RecordSeenTransitions(GameSnapshot snapshot)
    {
        foreach (AreaTransitionInfo t in snapshot.AreaTransitions)
        {
            if (!CombatPlanner.IsNavigableAreaTransitionName(t.Name) || !t.HasGridPosition)
                continue;
            string key = TargetKey(t.Name, t.GridX, t.GridY, t.ScreenX, t.ScreenY);
            _rememberedTransitions[key] = t;
        }
    }

    private AreaTransitionInfo? SelectKnownOrVisibleTransition(GameSnapshot snapshot, bool preferAwayFromSpawn)
    {
        bool IsExcluded(AreaTransitionInfo t)
        {
            string key = TargetKey(t.Name, t.GridX, t.GridY, t.ScreenX, t.ScreenY);
            return _transitionBlacklistUntil.TryGetValue(key, out long until) && snapshot.Tick <= until;
        }

        AreaTransitionInfo? visible = ZonePolicy.SelectTransition(snapshot, _areaSpawnGrid, preferAwayFromSpawn, IsExcluded);
        if (visible is not null)
            return visible;

        if (snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
            return null;

        AreaTransitionInfo? best = null;
        int bestDist = int.MaxValue;
        bool bestAway = false;
        foreach (AreaTransitionInfo t in _rememberedTransitions.Values)
        {
            if (IsExcluded(t) || !t.HasGridPosition)
                continue;
            int dx = t.GridX - snapshot.PlayerGridX, dy = t.GridY - snapshot.PlayerGridY;
            int dist = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy));
            bool away = _areaSpawnGrid is { } sp &&
                        (t.GridX - sp.X) * (t.GridX - sp.X) + (t.GridY - sp.Y) * (t.GridY - sp.Y) >= 45 * 45;
            if (best is null ||
                (preferAwayFromSpawn && away && !bestAway) ||
                ((!preferAwayFromSpawn || away == bestAway) && dist < bestDist))
            {
                best = t with { Distance = dist, ScreenX = -1, ScreenY = -1 };
                bestDist = dist;
                bestAway = away;
            }
        }
        return best;
    }

    private static string TargetKey(string name, int gx, int gy, int sx, int sy) =>
        gx >= 0 && gy >= 0 ? $"{name}@{gx},{gy}" : $"{name}@{sx / 16},{sy / 16}";

    private enum InteractDecision
    {
        ClickTarget,
        ApproachMove,
        WaitInPlace,
        Blacklisted,
    }

    private sealed class InteractTargetTracker
    {
        private readonly Dictionary<string, (long LastClickTick, int Attempts)> _attempts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _blacklistUntil = new(StringComparer.Ordinal);
        private string? _activeKey;
        private int _activeBestDist = int.MaxValue;
        private int _stagnantMoves;

        public void Clear()
        {
            _attempts.Clear();
            _blacklistUntil.Clear();
            _activeKey = null;
            _activeBestDist = int.MaxValue;
            _stagnantMoves = 0;
        }

        public void ClearActive()
        {
            _activeKey = null;
            _activeBestDist = int.MaxValue;
            _stagnantMoves = 0;
        }

        public bool IsBlacklisted(string key, long tick) =>
            _blacklistUntil.TryGetValue(key, out long until) && tick <= until;

        public void ForceBlacklist(string key, long untilTick)
        {
            _blacklistUntil[key] = untilTick;
            if (_activeKey == key)
                ClearActive();
        }

        public void BlacklistActive(long untilTick)
        {
            if (_activeKey is { } key)
                ForceBlacklist(key, untilTick);
        }

        public InteractDecision Evaluate(
            GameSnapshot snapshot,
            string key,
            int dist,
            int gridX,
            int gridY,
            int screenX,
            int screenY,
            (int X, int Y) fallbackMove,
            int cooldownTicks,
            int holdWaitTicks,
            int arriveDist,
            int maxAttempts,
            int blacklistTicks,
            int blockedStreak,
            out (int X, int Y) clickPoint,
            out int attemptNumber,
            UiScreenRect? labelRect = null)
        {
            clickPoint = default;
            attemptNumber = 0;

            bool sameActive = string.Equals(_activeKey, key, StringComparison.Ordinal);
            if (!sameActive)
            {
                _activeKey = key;
                _activeBestDist = dist >= 0 ? dist : int.MaxValue;
                _stagnantMoves = 0;
            }
            else if (dist >= 0 && dist < _activeBestDist)
            {
                _activeBestDist = dist;
                _stagnantMoves = 0;
            }

            if (_attempts.TryGetValue(key, out var rec) && snapshot.Tick - rec.LastClickTick < cooldownTicks)
            {
                attemptNumber = rec.Attempts;
                if (dist > arriveDist)
                {
                    if (sameActive && dist >= _activeBestDist)
                        _stagnantMoves++;
                    if (blockedStreak >= 4 && _stagnantMoves >= 3)
                    {
                        ForceBlacklist(key, (long)snapshot.Tick + blacklistTicks);
                        return InteractDecision.Blacklisted;
                    }
                    clickPoint = CombatPlanner.ComputeInteractScreenPoint(
                        snapshot, gridX, gridY, screenX, screenY, fallbackMove);
                    return InteractDecision.ApproachMove;
                }
                _stagnantMoves = 0;
                if (snapshot.Tick - rec.LastClickTick < holdWaitTicks)
                    return InteractDecision.WaitInPlace;
                return InteractDecision.WaitInPlace;
            }

            if (sameActive && dist > arriveDist && blockedStreak >= 4 && _stagnantMoves >= 3)
            {
                ForceBlacklist(key, (long)snapshot.Tick + blacklistTicks);
                return InteractDecision.Blacklisted;
            }

            int prevAttempts = rec.Attempts;
            if (prevAttempts >= maxAttempts)
            {
                ForceBlacklist(key, (long)snapshot.Tick + blacklistTicks);
                return InteractDecision.Blacklisted;
            }

            attemptNumber = prevAttempts + 1;
            _attempts[key] = (snapshot.Tick, attemptNumber);
            _activeKey = key;
            if (dist >= 0 && dist < _activeBestDist)
                _activeBestDist = dist;
            clickPoint = CombatPlanner.PickDirectScreenOrApproach(
                snapshot, gridX, gridY, screenX, screenY, fallbackMove, labelRect);
            return InteractDecision.ClickTarget;
        }
    }

    /// <summary>Records one click emission (grid + destination) and checks for a multi-step
    /// movement loop. Loop = period-2/3 grid+destination cycle, or the same exact cell
    /// revisited 3x within the last 10 emissions inside a confined area.</summary>
    private void RecordClickAndDetectLoop(GameSnapshot snapshot, (int X, int Y) destination)
    {
        if (snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
            return;
        _clickGridHistory.Add((snapshot.PlayerGridX, snapshot.PlayerGridY));
        _clickDestHistory.Add(destination);
        const int MaxHistory = 24;
        if (_clickGridHistory.Count > MaxHistory)
        {
            _clickGridHistory.RemoveRange(0, _clickGridHistory.Count - MaxHistory);
            _clickDestHistory.RemoveRange(0, _clickDestHistory.Count - MaxHistory);
        }
        if (_autoSeekAndUnstick && DetectLoopCycle())
            EngageLoopEscape(snapshot);
    }

    private bool DetectLoopCycle()
    {
        int n = _clickGridHistory.Count;
        if (n < 4)
            return false;
        // Period-2 ping-pong: A B A B with real legs and alternating destinations.
        if (n >= 4 && CycleMatches(period: 2))
            return true;
        // Period-3 loop: A B C A B C.
        if (n >= 6 && CycleMatches(period: 3))
            return true;
        // Confined revisit: same exact cell 3x in the last 10 emissions, window diameter <= 40 cells.
        int window = Math.Min(n, 10);
        var counts = new Dictionary<(int X, int Y), int>();
        for (int i = n - window; i < n; i++)
            counts[_clickGridHistory[i]] = counts.GetValueOrDefault(_clickGridHistory[i]) + 1;
        if (!counts.Values.Any(c => c >= 3))
            return false;
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        for (int i = n - window; i < n; i++)
        {
            var g = _clickGridHistory[i];
            minX = Math.Min(minX, g.X); maxX = Math.Max(maxX, g.X);
            minY = Math.Min(minY, g.Y); maxY = Math.Max(maxY, g.Y);
        }
        return maxX - minX <= 40 && maxY - minY <= 40;
    }

    private bool CycleMatches(int period)
    {
        int n = _clickGridHistory.Count;
        for (int i = n - 1; i >= n - period; i--)
        {
            if (!NearGrid(_clickGridHistory[i], _clickGridHistory[i - period]))
                return false;
            if (Manhattan(_clickGridHistory[i], _clickGridHistory[i - 1]) < 3)
                return false;
            // Destination corroboration only for the freshest repetition: the first
            // cycle's destinations may predate momentum/frontier priming (raw fallback).
            if (i == n - 1 && !NearDest(_clickDestHistory[i], _clickDestHistory[i - period]))
                return false;
        }
        return true;
    }

    private static bool NearGrid((int X, int Y) a, (int X, int Y) b) =>
        Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2;

    private static bool NearDest((int X, int Y) a, (int X, int Y) b)
    {
        long dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy <= 75L * 75L;
    }

    private static int Manhattan((int X, int Y) a, (int X, int Y) b) =>
        Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    /// <summary>Engages loop-escape hysteresis: locks the current leg direction for
    /// <see cref="LoopEscapeTicks"/> ticks (or until 18+ cells from the loop center),
    /// forces deep-frontier selection along the locked heading, and hands the heading
    /// to normal momentum at expiry so the chosen side of an obstacle stays committed.</summary>
    private void EngageLoopEscape(GameSnapshot snapshot)
    {
        LoopDetections++;
        int n = _clickGridHistory.Count;
        int tail = Math.Min(n, 8);
        long sumX = 0, sumY = 0;
        for (int i = n - tail; i < n; i++)
        {
            sumX += _clickGridHistory[i].X;
            sumY += _clickGridHistory[i].Y;
        }
        _loopCenter = ((int)(sumX / tail), (int)(sumY / tail));

        (double Dx, double Dy) dir = (1, 0);
        for (int i = n - 1; i >= 1; i--)
        {
            int dx = _clickGridHistory[i].X - _clickGridHistory[i - 1].X;
            int dy = _clickGridHistory[i].Y - _clickGridHistory[i - 1].Y;
            if (dx * dx + dy * dy >= 9)
            {
                dir = (dx, dy);
                break;
            }
        }
        _escapeDir = dir;
        _escapeUntilTick = (long)snapshot.Tick + LoopEscapeTicks;
        _exploreGoal = null;
        _exploreMomentum = dir;
        // Consume the evidence: re-detection requires a fresh cycle built up during
        // the escape, so one loop episode engages once (and re-engages/extensions
        // only if the cycle genuinely reforms under the locked heading).
        _clickGridHistory.Clear();
        _clickDestHistory.Clear();
    }

    private (int X, int Y) SelectMoveDestination(GameSnapshot snapshot)
    {
        if (!_autoSeekAndUnstick)
        {
            LastIntentReason = $"Moving to default point ({_x},{_y})";
            return (_x, _y);
        }
        if (_escapeDir is { } escapeDir)
        {
            bool escaped = _blockedStreak >= 2 || snapshot.PlayerGridX < 0 ||
                (snapshot.PlayerGridX - _loopCenter.X) * (snapshot.PlayerGridX - _loopCenter.X) +
                (snapshot.PlayerGridY - _loopCenter.Y) * (snapshot.PlayerGridY - _loopCenter.Y) >= 18 * 18;
            if (escaped)
            {
                _escapeDir = null;
            }
            else
            {
                LastIntentReason = "Loop escape heading";
                // Committed-side escape: deep frontier along the locked heading only.
                // The goal is reselected along that heading and retained afterwards,
                // so the side of the obstacle chosen here stays chosen.
                if (CombatPlanner.SelectFrontierExploreStep(snapshot, _visitedExploreChunks, null, (_x, _y),
                        ExploreChunkSize, momentumDir: escapeDir) is { } escapeFrontier)
                {
                    _exploreGoal = escapeFrontier.GoalGrid;
                    LastIntentReason = $"Loop escape frontier (goal={escapeFrontier.GoalGrid.X},{escapeFrontier.GoalGrid.Y})";
                    return escapeFrontier.ScreenPoint;
                }
                if (CombatPlanner.SelectTerrainExplorePoint(snapshot, (_x, _y), 0,
                        preferredDir: escapeDir, visitedChunks: _visitedExploreChunks, chunkSize: ExploreChunkSize) is { } openPoint)
                    return openPoint;
                if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
                {
                    double len = Math.Sqrt(escapeDir.Dx * escapeDir.Dx + escapeDir.Dy * escapeDir.Dy);
                    if (len > 1e-6)
                    {
                        var p = (snapshot.PlayerGridX, snapshot.PlayerGridY);
                        var g = (p.Item1 + (int)Math.Round(escapeDir.Dx / len * 24),
                                 p.Item2 + (int)Math.Round(escapeDir.Dy / len * 24));
                        return CombatPlanner.ProjectGridToPlayableScreen(snapshot.Camera, p, g, (_x, _y));
                    }
                }
                return (_x, _y);
            }
        }
        if (_blockedStreak > 0)
        {
            if (_seekTargetKey is { } activeSeek)
            {
                _seekStallTicks++;
                if (_seekStallTicks >= 10)
                {
                    _unreachableMonsterUntil[activeSeek] = (long)snapshot.Tick + 300;
                    _seekTargetKey = null;
                    _seekBestDist = int.MaxValue;
                    _seekStallTicks = 0;
                }
            }
            LastIntentReason = $"Unstick detour (blockedStreak={_blockedStreak})";
            var keptMomentum = _blockedStreak <= 3 ? _exploreMomentum : null;
            if (_blockedStreak >= 2)
                _exploreGoal = null;
            if (_blockedStreak >= 4)
                _exploreMomentum = null;
            if (CombatPlanner.SelectTerrainExplorePoint(snapshot, (_x, _y), _blockedStreak - 1,
                    preferredDir: keptMomentum, visitedChunks: _visitedExploreChunks, chunkSize: ExploreChunkSize) is { } openPoint)
                return openPoint;
            return UnstickHeadings[(_blockedStreak - 1) % UnstickHeadings.Length];
        }
        MonsterInfo? seek = _continuousFarmMode && _farmForceChangeZone
            ? null
            : CombatPlanner.SelectSeekTarget(snapshot, minimumHealth: _continuousFarmMode ? 0d : 20d,
                exclude: m => IsMonsterStalled(m, snapshot.Tick) || IsMonsterUnreachable(m, snapshot.Tick));
        if (seek is not null)
        {
            string sk = MonsterKey(seek);
            if (_seekTargetKey != sk)
            {
                _seekTargetKey = sk;
                _seekBestDist = seek.Distance;
                _seekStallTicks = 0;
            }
            else if (seek.Distance >= 0 && seek.Distance < _seekBestDist - 2)
            {
                _seekBestDist = seek.Distance;
                _seekStallTicks = 0;
            }
            else
            {
                _seekStallTicks++;
                if (_seekStallTicks >= 12)
                {
                    _unreachableMonsterUntil[sk] = (long)snapshot.Tick + 300;
                    _seekTargetKey = null;
                    _seekBestDist = int.MaxValue;
                    _seekStallTicks = 0;
                    seek = CombatPlanner.SelectSeekTarget(snapshot, minimumHealth: _continuousFarmMode ? 0d : 20d,
                        exclude: m => IsMonsterStalled(m, snapshot.Tick) || IsMonsterUnreachable(m, snapshot.Tick));
                    if (seek is not null)
                    {
                        _seekTargetKey = MonsterKey(seek);
                        _seekBestDist = seek.Distance;
                    }
                }
            }
        }
        else
        {
            _seekTargetKey = null;
            _seekBestDist = int.MaxValue;
            _seekStallTicks = 0;
        }
        if (seek is not null)
        {
            _exploreGoal = null;
            LastIntentReason = $"Seeking hostile {seek.Name} (d={seek.Distance}, lv={seek.Level})";
            return CombatPlanner.ComputeSeekScreenPoint(snapshot, seek, (_x, _y));
        }
        if (CombatPlanner.SelectFrontierExploreStep(snapshot, _visitedExploreChunks, _exploreGoal, (_x, _y),
                ExploreChunkSize, momentumDir: _exploreMomentum) is { } frontier)
        {
            _exploreGoal = frontier.GoalGrid;
            if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
                _exploreMomentum = (frontier.GoalGrid.X - snapshot.PlayerGridX, frontier.GoalGrid.Y - snapshot.PlayerGridY);
            LastIntentReason = $"Exploring frontier (goal={frontier.GoalGrid.X},{frontier.GoalGrid.Y})";
            return frontier.ScreenPoint;
        }
        if (_exploreMomentum is { } mom && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
        {
            double mlen = Math.Sqrt(mom.Dx * mom.Dx + mom.Dy * mom.Dy);
            if (mlen > 1e-6)
            {
                var p = (snapshot.PlayerGridX, snapshot.PlayerGridY);
                var g = (snapshot.PlayerGridX + (int)Math.Round(mom.Dx / mlen * 20), snapshot.PlayerGridY + (int)Math.Round(mom.Dy / mlen * 20));
                LastIntentReason = "Continuing explore momentum";
                return CombatPlanner.ProjectGridToPlayableScreen(snapshot.Camera, p, g, (_x, _y));
            }
        }
        LastIntentReason = $"Exploring fallback ({_x},{_y})";
        return (_x, _y);
    }

    private static (int Width, int Height) GetScreenBounds(GameSnapshot snapshot) =>
        (snapshot.Camera?.ScreenWidth is > 100 and <= 7680 ? snapshot.Camera.ScreenWidth : 1920,
         snapshot.Camera?.ScreenHeight is > 100 and <= 4320 ? snapshot.Camera.ScreenHeight : 1080);
}
