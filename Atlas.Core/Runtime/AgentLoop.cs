using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Runtime;

/// <summary>
/// Decision core (flasks, autoloot). Pure tick logic over snapshots;
/// emits <see cref="AgentAction"/>s to a sink. No process or input IO —
/// backends are interchangeable behind <see cref="IGameStateProvider"/> /
/// <see cref="IActionSink"/>.
/// </summary>
public sealed class AgentLoop
{
    private readonly AppSettings _settings;
    private readonly IGameStateProvider _provider;
    private readonly IActionSink _sink;
    private readonly DropCatalog? _drops;
    private int _lastHealthDrinkTick = -1_000_000;

    public AgentLoop(AppSettings settings, IGameStateProvider provider, IActionSink sink, DropCatalog? drops = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _drops = drops;
    }

    public void RunTicks(int ticks)
    {
        for (int i = 0; i < ticks; i++)
            Step(_provider.Next());
    }

    public void Step(GameSnapshot snapshot)
    {
        // Health flask: drink when low, respecting the minimum interval (in ticks ~ ms/100).
        if (_settings.FlaskEnabled && snapshot.PlayerHealthPercent < 35d)
        {
            int minTicks = Math.Max(1, _settings.HealthIntervalMinMs / 100);
            if (snapshot.Tick - _lastHealthDrinkTick >= minTicks)
            {
                _lastHealthDrinkTick = snapshot.Tick;
                _sink.Emit(new AgentAction("DrinkHealthFlask",
                    $"hp={snapshot.PlayerHealthPercent:F0}% key={_settings.HealthKey}", snapshot.Tick));
            }
        }

        // Mana flask: threshold from settings.
        if (_settings.FlaskEnabled && snapshot.PlayerManaPercent < _settings.ManaThresholdPercent)
        {
            _sink.Emit(new AgentAction("DrinkManaFlask",
                $"mp={snapshot.PlayerManaPercent:F0}% key={_settings.ManaKey}", snapshot.Tick));
        }

        // Autoloot: pick up worthwhile loot inside the configured radius.
        if (_settings.AutolootOn)
        {
            foreach (LootInfo item in snapshot.Loot)
            {
                bool worth = LootFilter.IsWorthPickingUp(item, _drops);
                if (worth && item.Distance <= _settings.AutolootRadius && item.HasScreenPosition)
                {
                    _sink.Emit(new AgentAction("PickupLoot",
                        $"{item.Name} d={item.Distance}@{item.ScreenX},{item.ScreenY}", snapshot.Tick));
                }
            }
        }
    }
}
