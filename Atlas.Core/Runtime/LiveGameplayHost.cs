using System.Runtime.InteropServices;
using Atlas.Core.Data;
using Atlas.Core.Input;
using Atlas.Core.Settings;

namespace Atlas.Core.Runtime;

/// <summary>
/// Persistent live Start/Stop host: one owned snapshot loop, serialized action
/// delivery, at most one action per action interval, no queue/backlog replay.
/// Delivery goes through the guarded input backend (foreground + Escape gates);
/// this host additionally polls Escape between snapshots and stops on
/// incomplete observations, provider failure, or stuck movement.
/// Pure scheduling/guards only — decisions stay in <see cref="MovementCombatSession"/>.
/// </summary>
public sealed class LiveGameplayHost : IDisposable
{
    private sealed class QueueSink : IActionSink
    {
        public Queue<AgentAction> Actions { get; } = new();
        public Queue<string> Reasons { get; } = new();
        public void Emit(AgentAction action) => Actions.Enqueue(action);
        public void Clear()
        {
            Actions.Clear();
            Reasons.Clear();
        }
    }

    private readonly IGameStateProvider _provider;
    private readonly IInputBackend _backend;
    private readonly AppSettings _settings;
    private readonly ScreenSize _screen;
    private readonly QueueSink _sink = new();
    private readonly MovementCombatSession _session;
    private readonly TimeSpan _snapshotInterval;
    private readonly TimeSpan _actionInterval;
    private readonly long _moveIntervalMs;
    private readonly Action<string>? _log;
    private readonly Action<string>? _onStopped;
    private readonly Func<bool> _escapePressed;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _movesWithoutProgress;
    private (int X, int Y)? _lastMoveGrid;
    private readonly List<(int X, int Y)> _recentMoveGrids = new();
    private int _incompleteStreak;
    private long _lastAreaInstance;
    private long _plannedTravelAtMs = long.MinValue / 2;
    private long _lastHealthFlaskAt = long.MinValue / 2;
    private long _lastManaFlaskAt = long.MinValue / 2;
    private long _suppressEscapeCheckUntilMs;
    private bool _waitingForFocus;
    private readonly int _moveX;
    private readonly int _moveY;
    private readonly bool _continuousFarmMode;
    private string _lastPauseStatus = "";

    public LiveGameplayHost(IGameStateProvider provider, IInputBackend backend, AppSettings settings,
        int moveX, int moveY, ScreenSize? screen = null,
        TimeSpan? snapshotInterval = null, TimeSpan? actionInterval = null,
        Action<string>? log = null, Func<bool>? escapePressed = null,
        Action<string>? onStopped = null, bool autoSeekAndUnstick = true, DropCatalog? drops = null,
        bool continuousFarmMode = false)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _screen = screen ?? new ScreenSize(1920, 1080);
        _snapshotInterval = snapshotInterval ?? TimeSpan.FromMilliseconds(80);
        _actionInterval = actionInterval ?? TimeSpan.FromMilliseconds(260);
        _moveIntervalMs = actionInterval is null ? 360 : (long)_actionInterval.TotalMilliseconds;
        _log = log;
        _onStopped = onStopped;
        _escapePressed = escapePressed ?? DefaultEscapePressed;
        _moveX = moveX;
        _moveY = moveY;
        _continuousFarmMode = continuousFarmMode;
        _session = new MovementCombatSession(_sink, moveX, moveY, intervalTicks: 2,
            autoSeekAndUnstick || continuousFarmMode, settings, drops, continuousFarmMode);
    }

    public bool IsRunning { get; private set; }
    public string Status { get; private set; } = "Stopped";
    public int ActionsSent { get; private set; }
    public int MovesSent { get; private set; }
    public int AttacksSent { get; private set; }
    public int PickupsSent { get; private set; }
    public int ChestsSent { get; private set; }
    public int TravelsSent { get; private set; }
    public int InteractablesSent { get; private set; }
    public int ResurrectsSent { get; private set; }
    public string StopReason { get; private set; } = "";

    public MovementCombatSession Session => _session;

    public void Start()
    {
        if (IsRunning)
            return;
        _sink.Clear();
        _movesWithoutProgress = 0;
        _lastMoveGrid = null;
        _recentMoveGrids.Clear();
        _incompleteStreak = 0;
        _lastAreaInstance = 0;
        _plannedTravelAtMs = long.MinValue / 2;
        _lastHealthFlaskAt = long.MinValue / 2;
        _lastManaFlaskAt = long.MinValue / 2;
        _suppressEscapeCheckUntilMs = 0;
        _waitingForFocus = false;
        _lastPauseStatus = "";
        StopReason = "";
        _session.Start();
        _cts = new CancellationTokenSource();
        IsRunning = true;
        Status = "Running";
        string modeLabel = _continuousFarmMode ? "auto-farm" : "auto-run";
        string hpRule = _continuousFarmMode
            ? "never stops at low HP; auto-resurrects on death"
            : "emergency stop at <=20% HP";
        string activeSkills = string.Concat(new[]
        {
            _settings.SkillQEnabled ? "Q" : "",
            _settings.SkillWEnabled ? "W" : "",
            _settings.SkillEEnabled ? "E" : "",
            _settings.SkillREnabled ? "R" : "",
            _settings.SkillTEnabled ? "T" : "",
        });
        _log?.Invoke($"{modeLabel} started: will attack verified targets in range, seek nearby hostiles, " +
                     (activeSkills.Length > 0 ? $"skills [{activeSkills}] enabled, " : "") +
                     (_settings.DodgeEnabled ? "dodge (Space) on swarm/stuck, " : "") +
                     $"explore/move to ({_moveX},{_moveY}) fallback, open known-closed chests/boulders" +
                     (_continuousFarmMode ? ", interact with waypoints/events/quest NPCs, change zones" : "") +
                     (_settings.AutolootOn ? $", loot worth items within {_settings.AutolootRadius} cells" : ", autoloot off") +
                     (_settings.AutoSellFullInventory ? $", auto-sell full inventory via Town Portal ('{_settings.PortalKey}')" : ", auto-sell off") +
                     (_settings.FlaskEnabled ? $", drink health flask below 70% (key {_settings.HealthKey}), {hpRule}" : $", flasks off ({hpRule})") +
                     $"; zone level guard {(_settings.ZoneLevelGuardEnabled ? "on (retreat to previous zone on Ctrl+Click new instance if zone monsters outlevel character)" : "off")}");
        _loop = Task.Run(() => RunLoop(_cts.Token));
    }

    public void Stop(string reason = "Stopped by user")
    {
        if (!IsRunning && _cts is null)
            return;
        bool wasRunning = IsRunning;
        StopReason = reason;
        Status = reason;
        if (wasRunning)
        {
            string modeLabel = _continuousFarmMode ? "auto-farm" : "auto-run";
            _log?.Invoke($"{modeLabel} stopped: {reason} (actions={ActionsSent} moves={MovesSent} attacks={AttacksSent} pickups={PickupsSent} chests={ChestsSent} interact={InteractablesSent} travels={TravelsSent} resurrects={ResurrectsSent})");
        }
        _session.Stop();
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        IsRunning = false;
    }

    /// <summary>Stop and wait briefly for the loop to finish (UI/CLI shutdown).</summary>
    public void Shutdown()
    {
        Stop("Shutdown");
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (Exception ex) when (ex is AggregateException or OperationCanceledException) { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Dispose() => Shutdown();

    private void RunLoop(CancellationToken ct)
    {
        long lastActionAt = long.MinValue / 2;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (IsEscapeAborted())
                {
                    Stop("Stopped: Escape held");
                    break;
                }

                GameSnapshot snapshot;
                int providerFailures = 0;
                int maxReadFailures = _continuousFarmMode ? 250 : 3;
                try
                {
                    snapshot = _provider.Next();
                }
                catch (InvalidOperationException ex) when (
                    _continuousFarmMode &&
                    ex.Message.Contains("GameStates", StringComparison.Ordinal) &&
                    _incompleteStreak < 250)
                {
                    providerFailures = ++_incompleteStreak;
                    if (providerFailures == 1 || providerFailures % 25 == 0)
                        _log?.Invoke($"waiting for area / loading screen ({providerFailures}/{maxReadFailures})...");
                    Task.Delay(_snapshotInterval, ct).GetAwaiter().GetResult();
                    continue;
                }
                catch (InvalidOperationException ex)
                {
                    Stop("Stopped: provider failure: " + ex.Message);
                    break;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    providerFailures = ++_incompleteStreak;
                    if (!_continuousFarmMode || providerFailures == 1 || providerFailures % 25 == 0)
                        _log?.Invoke($"tick transient read error ({providerFailures}): {ex.Message}");
                    if (providerFailures >= maxReadFailures)
                    {
                        Stop("Stopped: provider failure: " + ex.Message);
                        break;
                    }
                    Task.Delay(_snapshotInterval, ct).GetAwaiter().GetResult();
                    continue;
                }

                if (snapshot.AreaInstance != 0)
                {
                    if (_lastAreaInstance != 0 && snapshot.AreaInstance != _lastAreaInstance)
                    {
                        bool planned = Environment.TickCount64 - _plannedTravelAtMs <= 15_000;
                        _plannedTravelAtMs = long.MinValue / 2;
                        _movesWithoutProgress = 0;
                        _lastMoveGrid = null;
                        _recentMoveGrids.Clear();
                        _incompleteStreak = 0;
                        _session.ResetBlockedStreak();
                        string areaTag = !string.IsNullOrEmpty(snapshot.AreaName)
                            ? $" [{snapshot.AreaName}{(snapshot.InTown ? " (Town)" : "")}]"
                            : "";
                        _log?.Invoke($"tick {snapshot.Tick}: area transition 0x{_lastAreaInstance:X} -> 0x{snapshot.AreaInstance:X}{areaTag} " +
                                     $"({(planned ? "intentional zone travel" : "incidental portal/door crossed while moving")}); reset movement state");
                    }
                    _lastAreaInstance = snapshot.AreaInstance;
                }

                if (!snapshot.ObservationComplete)
                {
                    _incompleteStreak++;
                    if (!_continuousFarmMode || _incompleteStreak == 1 || _incompleteStreak % 25 == 0)
                        _log?.Invoke($"tick {snapshot.Tick}: incomplete observation ({_incompleteStreak}): {snapshot.ObservationStatus}");
                    if (_incompleteStreak >= maxReadFailures)
                    {
                        Stop("Stopped: incomplete observations");
                        break;
                    }
                    if (_continuousFarmMode)
                    {
                        Task.Delay(_snapshotInterval, ct).GetAwaiter().GetResult();
                        continue;
                    }
                }
                else
                {
                    _incompleteStreak = 0;
                }

                if (TryDeliverFlask(snapshot))
                {
                    if (!IsRunning)
                        break;
                }

                int preCount = _sink.Actions.Count;
                _session.Step(snapshot);
                while (_sink.Reasons.Count < _sink.Actions.Count && _sink.Actions.Count > preCount)
                    _sink.Reasons.Enqueue(_session.LastIntentReason);
                bool hasPendingWaitState = _session.Status.StartsWith("Paused:", StringComparison.Ordinal) ||
                    _session.Status.StartsWith("Player dead", StringComparison.Ordinal) ||
                    _session.Status.StartsWith("Changing zone", StringComparison.Ordinal);
                if (hasPendingWaitState && _session.Status != _lastPauseStatus)
                {
                    _lastPauseStatus = _session.Status;
                    _log?.Invoke($"tick {snapshot.Tick}: {_session.Status}");
                }
                else if (!hasPendingWaitState)
                {
                    _lastPauseStatus = "";
                }
                DrainActions(snapshot, ref lastActionAt);

                if (!IsRunning)
                    break;
                if (!_session.IsRunning)
                {
                    Stop(_session.Status);
                    break;
                }

                Task.Delay(_snapshotInterval, ct).GetAwaiter().GetResult();
            }
        }
        catch (OperationCanceledException)
        {
            // Stop requested.
        }
        finally
        {
            IsRunning = false;
            if (!_session.IsRunning && string.IsNullOrEmpty(StopReason))
                StopReason = _session.Status;
            if (!_session.IsRunning)
                Status = _session.Status;
            _onStopped?.Invoke(string.IsNullOrEmpty(StopReason) ? Status : StopReason);
        }
    }

    private void DrainActions(GameSnapshot snapshot, ref long lastActionAt)
    {
        if (_sink.Actions.Count == 0)
            return;
        var action = _sink.Actions.Peek();
        long minInterval = action.Kind == "MoveTo" ? _moveIntervalMs : (long)_actionInterval.TotalMilliseconds;
        long now = Environment.TickCount64;
        if (now - lastActionAt < minInterval)
        {
            // Keep one-shot recovery/UI/portal/dodge actions queued for the next tick; drop stale routine moves/attacks.
            if (action.Kind is not ("DismissPanel" or "ResurrectCheckpoint" or "AdvanceDialog" or "InteractObject" or
                    "DodgeRoll" or "CreatePortal" or "EnterPortal" or "VendorSelectSell" or "VendorSellItem"))
                _sink.Clear();
            return;
        }

        _sink.Actions.Dequeue();
        string actionReason = _sink.Reasons.Count > 0 ? _sink.Reasons.Dequeue() : _session.LastIntentReason;
        _sink.Clear();

        if (IsEscapeAborted())
        {
            Stop("Stopped: Escape held");
            return;
        }

        var events = InputEventTranslator.Translate(action, _settings, _screen);
        if (events.Count == 0)
        {
            _log?.Invoke($"tick {snapshot.Tick}: wanted to {ActionIntent.Describe(action)} but it produced no input events (rejected) [{action.Kind} {action.Detail}]");
            return;
        }

        if (!TrySendEvents(events, snapshot.Tick))
            return;

        if (action.Kind == "DismissPanel")
            _suppressEscapeCheckUntilMs = Environment.TickCount64 + 80;

        lastActionAt = now;
        ActionsSent++;
        if (action.Kind == "MoveTo")
        {
            MovesSent++;
            TrackMovementProgress(snapshot);
        }
        else if (action.Kind is "RightClickAttack" or "UseCombatSkill")
        {
            AttacksSent++;
        }
        else if (action.Kind == "PickupLoot")
        {
            PickupsSent++;
        }
        else if (action.Kind == "OpenChest")
        {
            ChestsSent++;
        }
        else if (action.Kind is "CtrlClickNewInstance" or "EnterZone" or "EnterPortal")
        {
            TravelsSent++;
            _plannedTravelAtMs = now;
        }
        else if (action.Kind == "InteractObject")
        {
            InteractablesSent++;
        }
        else if (action.Kind == "ResurrectCheckpoint")
        {
            ResurrectsSent++;
        }
        string reasonNote = !string.IsNullOrEmpty(actionReason)
            ? $" — {actionReason}"
            : "";
        _log?.Invoke($"tick {snapshot.Tick}: {ActionIntent.Describe(action)}{reasonNote} [{action.Kind} {action.Detail}]");
    }

    private bool TryDeliverFlask(GameSnapshot snapshot)
    {
        if (!_settings.FlaskEnabled || snapshot.PlayerHealthPercent <= 0)
            return false;
        long now = Environment.TickCount64;
        AgentAction? flask = null;
        bool isHealth = false;
        if (snapshot.PlayerHealthPercent < 70d &&
            now - _lastHealthFlaskAt >= Math.Max(1200, _settings.HealthIntervalMinMs))
        {
            flask = new AgentAction("DrinkHealthFlask",
                $"hp={snapshot.PlayerHealthPercent:F0}% key={_settings.HealthKey}", snapshot.Tick);
            isHealth = true;
        }
        else if (snapshot.PlayerManaPercent >= 0 && snapshot.PlayerManaPercent < _settings.ManaThresholdPercent &&
                 now - _lastManaFlaskAt >= Math.Max(200, _settings.ManaIntervalMinMs))
        {
            flask = new AgentAction("DrinkManaFlask",
                $"mp={snapshot.PlayerManaPercent:F0}% key={_settings.ManaKey}", snapshot.Tick);
        }

        if (flask is null || IsEscapeAborted())
            return false;

        var events = InputEventTranslator.Translate(flask, _settings, _screen);
        if (events.Count == 0)
            return false;

        if (!TrySendEvents(events, snapshot.Tick))
            return !IsRunning;

        if (isHealth) _lastHealthFlaskAt = now;
        else _lastManaFlaskAt = now;
        ActionsSent++;
        _log?.Invoke($"tick {snapshot.Tick}: {ActionIntent.Describe(flask)} [{flask.Kind} {flask.Detail}]");
        return true;
    }

    private bool TrySendEvents(IReadOnlyList<InputEvent> events, int tick)
    {
        try
        {
            _backend.Send(events);
            _waitingForFocus = false;
            return true;
        }
        catch (OperationCanceledException ex)
        {
            Stop("Stopped: " + ex.Message);
            return false;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Foreground window", StringComparison.Ordinal))
        {
            _session.ResetBlockedStreak();
            if (!_waitingForFocus)
            {
                _waitingForFocus = true;
                _log?.Invoke($"tick {tick}: paused — waiting for '{_settings.InputTargetWindowTitle}' focus");
            }
            return false;
        }
        catch (InvalidOperationException ex)
        {
            Stop("Stopped: delivery refused: " + ex.Message);
            return false;
        }
    }

    private void TrackMovementProgress(GameSnapshot snapshot)
    {
        if (snapshot.PlayerGridX < 0)
            return;
        var grid = (X: snapshot.PlayerGridX, Y: snapshot.PlayerGridY);
        if (_lastMoveGrid is { } last)
        {
            int dx = Math.Abs(grid.X - last.X), dy = Math.Abs(grid.Y - last.Y);
            if (dx + dy < 2)
                _movesWithoutProgress++;
            else
                _movesWithoutProgress = 0;
        }
        _lastMoveGrid = grid;
        if (_movesWithoutProgress >= 5)
        {
            if (_continuousFarmMode)
            {
                _movesWithoutProgress = 0;
                _recentMoveGrids.Clear();
                _session.NotifyHostStuckOrLoop(snapshot.Tick, snapshot.PlayerGridX, snapshot.PlayerGridY, zeroDisplacement: true);
                _log?.Invoke($"tick {snapshot.Tick}: no grid displacement after 5 moves — re-routing / {_session.Status}");
                return;
            }
            Stop("Stopped: stuck (no grid displacement after 5 moves)");
            return;
        }

        // Loop safety net: the same exact cell delivered 4x within the last 16 moves is a
        // ping-pong the per-move displacement check cannot see (each leg moves >=2 cells).
        // The session normally escapes first; this stops the run if escape fails.
        _recentMoveGrids.Add(grid);
        if (_recentMoveGrids.Count > 16)
            _recentMoveGrids.RemoveAt(0);
        int sameCell = _recentMoveGrids.Count(g => g == grid);
        if (sameCell >= 4)
        {
            if (_continuousFarmMode)
            {
                bool motionlessLoop = _movesWithoutProgress >= 3 ||
                    _recentMoveGrids.TakeLast(4).All(g => Math.Abs(g.X - grid.X) + Math.Abs(g.Y - grid.Y) <= 2);
                _movesWithoutProgress = 0;
                _recentMoveGrids.Clear();
                _session.NotifyHostStuckOrLoop(snapshot.Tick, snapshot.PlayerGridX, snapshot.PlayerGridY,
                    zeroDisplacement: motionlessLoop);
                _log?.Invoke(motionlessLoop
                    ? $"tick {snapshot.Tick}: zero movement pinned at ({grid.X},{grid.Y}) ({sameCell}x) — {_session.Status}"
                    : $"tick {snapshot.Tick}: movement loop at ({grid.X},{grid.Y}) — escaping / switching zone");
                return;
            }
            Stop($"Stopped: movement loop detected (cell {grid.X},{grid.Y} revisited {sameCell}x in 16 moves)");
        }
    }

    private bool IsEscapeAborted() =>
        Environment.TickCount64 >= _suppressEscapeCheckUntilMs && _escapePressed();

    private static bool DefaultEscapePressed()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        return GetAsyncKeyState(0x1B) < 0;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
