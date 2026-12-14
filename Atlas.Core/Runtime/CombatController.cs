using Atlas.Core.Input;

namespace Atlas.Core.Runtime;

/// <summary>Explicitly constructed combat decision session; never enabled by desktop monitoring.
/// Emits at most one attack per fresh tick and obeys a minimum tick cooldown.</summary>
public sealed class CombatController
{
    private readonly IActionSink _sink;
    private readonly string _skill;
    private readonly int _interval;
    private long _lastAttack = long.MinValue / 2;
    private int _lastTick = -1;

    public CombatController(IActionSink sink, string skill, int intervalTicks = 5)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (!InputEventTranslator.TryParseVirtualKey(skill, out _) ||
            !new[] { "Q", "W", "E", "R", "T" }.Contains(skill.ToUpperInvariant()))
            throw new ArgumentException("Combat skill must be Q, W, E, R or T.", nameof(skill));
        if (intervalTicks < 1) throw new ArgumentOutOfRangeException(nameof(intervalTicks));
        _sink = sink;
        _skill = skill.ToUpperInvariant();
        _interval = intervalTicks;
    }

    public bool Step(GameSnapshot snapshot)
    {
        if (snapshot.Tick <= _lastTick) return false;
        _lastTick = snapshot.Tick;
        if ((long)snapshot.Tick - _lastAttack < _interval) return false;
        var target = CombatPlanner.SelectTarget(snapshot);
        if (target is null) return false;
        _sink.Emit(new AgentAction("UseCombatSkill", $"{_skill}@{target.ScreenX},{target.ScreenY}", snapshot.Tick));
        _lastAttack = snapshot.Tick;
        return true;
    }
}
