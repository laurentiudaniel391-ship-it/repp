using Atlas.Core.Runtime;
using Atlas.Core.Settings;

namespace Atlas.Core.Input;

/// <summary>Adapter: translates <see cref="AgentAction"/>s and forwards primitive events to a backend.</summary>
public sealed class InputActionSink : IActionSink
{
    private readonly AppSettings _settings;
    private readonly IInputBackend _backend;
    private readonly ScreenSize _screen;

    public InputActionSink(AppSettings settings, IInputBackend backend, ScreenSize screen)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _screen = screen ?? throw new ArgumentNullException(nameof(screen));
    }

    public void Emit(AgentAction action)
    {
        IReadOnlyList<InputEvent> events = InputEventTranslator.Translate(action, _settings, _screen);
        if (events.Count > 0)
            _backend.Send(events);
    }
}
