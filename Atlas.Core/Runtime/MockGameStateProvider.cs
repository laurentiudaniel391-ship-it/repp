namespace Atlas.Core.Runtime;

/// <summary>
/// Deterministic synthetic world: health/mana drain over time, loot and
/// monsters at fixed distances. Reference implementation for
/// <see cref="IGameStateProvider"/> in v1.
/// </summary>
public sealed class MockGameStateProvider : IGameStateProvider
{
    private int _tick;

    public GameSnapshot Next()
    {
        _tick++;
        double hp = Math.Max(5d, 100d - _tick * 7d);
        double mp = Math.Max(0d, 80d - _tick * 5d);

        var monsters = new List<MonsterInfo>
        {
            new("TrainingTarget", 30, false),
        };
        if (_tick >= 8)
            monsters.Add(new("MockBoss", 60, true));

        var loot = new List<LootInfo>();
        if (_tick >= 3)
            loot.Add(new("MirrorShard", 12, true, 640, 400));
        if (_tick >= 5)
            loot.Add(new("ScrollOfWisdom", 45, false, 300, 300));
        if (_tick >= 10)
            loot.Add(new("ExaltedOrb", 20, true, 700, 420));

        return new GameSnapshot(_tick, hp, mp, monsters, loot);
    }
}
