using System.Collections.ObjectModel;
using Atlas.Core.Data;
using Atlas.Core.Runtime;
using Atlas.Core.Settings;

namespace Atlas.Core.ViewModels;

/// <summary>Mock controls plus a read-only live monitor. Neither mode sends OS input.</summary>
public sealed class AgentRunViewModel : ObservableObject, IDisposable
{
    private AgentLoop _loop;
    private readonly AppSettings _settings;
    private readonly DropCatalog? _drops;
    private readonly ListActionSink _inner;
    private IGameStateProvider _provider;
    private IDisposable? _liveResource;
    private bool _isRunning;
    private bool _isLive;
    private string _status = "Mock mode — no game input";

    public AgentRunViewModel(AppSettings settings, DropCatalog? drops = null, CurrencyTracker? tracker = null)
    {
        _settings = settings;
        _drops = drops;
        Currency = tracker;
        _inner = new ListActionSink();
        _provider = new MockGameStateProvider();
        _loop = CreateMockLoop();
        StartCommand = new RelayCommand(() => IsRunning = true);
        StopCommand = new RelayCommand(() => IsRunning = false);
        StepCommand = new RelayCommand(TickOnce);
        MockCommand = new RelayCommand(UseMock);
    }

    public CurrencyTracker? Currency { get; }
    public ObservableCollection<AgentAction> Actions { get; } = new();
    public ObservableCollection<string> LiveLoot { get; } = new();
    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand StepCommand { get; }
    public RelayCommand MockCommand { get; }
    public bool IsLive { get => _isLive; private set => SetProperty(ref _isLive, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }

    private AgentLoop CreateMockLoop() => new(_settings, _provider,
        Currency is null ? _inner : new CurrencyCountingSink(_inner, Currency), _drops);

    /// <summary>Transfers resource ownership after the host has validated the first snapshot.
    /// Live decisions are logged only, and are never counted as successful pickups.</summary>
    public void UseLive(IGameStateProvider provider, IDisposable resource, GameSnapshot initialSnapshot)
    {
        IsRunning = false;
        _liveResource?.Dispose();
        _liveResource = resource;
        _provider = provider;
        _loop = new AgentLoop(_settings, provider, _inner, _drops);
        _inner.Actions.Clear();
        Actions.Clear();
        IsLive = true;
        ShowLiveSnapshot(initialSnapshot);
        IsRunning = true;
    }

    public void UseMock()
    {
        IsRunning = false;
        _liveResource?.Dispose();
        _liveResource = null;
        IsLive = false;
        _provider = new MockGameStateProvider();
        _loop = CreateMockLoop();
        _inner.Actions.Clear();
        Actions.Clear();
        LiveLoot.Clear();
        Status = "Mock mode — no game input";
    }

    public void ReportConnectionFailure(string message) => Status = "Live connection failed: " + message;

    public void TickOnce()
    {
        // A failed live session remains stopped until explicitly reconnected.
        if (IsLive && _liveResource is null)
            return;
        try
        {
            int before = _inner.Actions.Count;
            GameSnapshot snapshot = _provider.Next();
            _loop.Step(snapshot);
            for (int i = before; i < _inner.Actions.Count; i++)
                Actions.Add(_inner.Actions[i]);
            if (IsLive)
                ShowLiveSnapshot(snapshot);
            // Keep continuous monitoring bounded.
            while (Actions.Count > 500) Actions.RemoveAt(0);
            if (_inner.Actions.Count > 500) _inner.Actions.RemoveRange(0, _inner.Actions.Count - 500);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            IsRunning = false;
            _liveResource?.Dispose();
            _liveResource = null;
            LiveLoot.Clear();
            Status = "Live reads stopped; reconnect when in-game. " + ex.Message;
        }
    }

    private void ShowLiveSnapshot(GameSnapshot snapshot)
    {
        Status = $"LIVE READ-ONLY | HP {snapshot.PlayerHealthPercent:F1}% | MP {snapshot.PlayerManaPercent:F1}% | " +
            $"monsters {snapshot.Monsters.Count} | loot {snapshot.Loot.Count} | tick {snapshot.Tick} | no input";
        LiveLoot.Clear();
        foreach (var item in snapshot.Loot.Take(100))
            LiveLoot.Add($"{item.Name} — distance {item.Distance} — pickup blocked (read-only mode)");
    }

    public void Dispose()
    {
        IsRunning = false;
        _liveResource?.Dispose();
        _liveResource = null;
    }
}
