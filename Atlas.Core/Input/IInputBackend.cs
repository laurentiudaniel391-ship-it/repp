namespace Atlas.Core.Input;

/// <summary>Delivers primitive input events. Implementations: recording (tests/dry-run) and Win32 SendInput (live, guarded).</summary>
public interface IInputBackend
{
    void Send(IReadOnlyList<InputEvent> events);
}

/// <summary>Stores every event batch — used by unit tests and the dry-run CLI.</summary>
public sealed class RecordingInputBackend : IInputBackend
{
    public List<InputEvent> Events { get; } = new();

    public void Send(IReadOnlyList<InputEvent> events) => Events.AddRange(events);
}
