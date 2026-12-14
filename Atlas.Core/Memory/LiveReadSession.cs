using Atlas.Core.Runtime;

namespace Atlas.Core.Memory;

/// <summary>A read-only live session. Owns its process handle; never constructs an input backend.</summary>
public sealed class LiveReadSession : IDisposable
{
    private readonly ProcessMemoryReader _reader;
    public LiveGameStateProvider Provider { get; }
    public GameSnapshot InitialSnapshot { get; }
    public int ProcessId => _reader.ProcessId;

    private LiveReadSession(ProcessMemoryReader reader, LiveGameStateProvider provider, GameSnapshot snapshot)
    {
        _reader = reader;
        Provider = provider;
        InitialSnapshot = snapshot;
    }

    /// <summary>Read-only monitoring session: projection forced disabled.</summary>
    public static LiveReadSession Open(string offsetsPath)
    {
        var offsets = OffsetsFile.Load(offsetsPath) with { ScreenProjectionMode = "disabled" };
        return OpenCore(offsets);
    }

    /// <summary>Gameplay session: honors the offsets file projection mode as-is.
    /// Input delivery remains gated by the backend/settings; this only affects reads.</summary>
    public static LiveReadSession OpenGameplay(string offsetsPath) => OpenCore(OffsetsFile.Load(offsetsPath));

    private static LiveReadSession OpenCore(OffsetsFile offsets)
    {
        var reader = ProcessMemoryReader.AttachByName("PathOfExileSteam");
        try
        {
            var provider = new LiveGameStateProvider(reader, reader.MainModule.BaseAddress, reader.ReadModuleImage(), offsets);
            return new LiveReadSession(reader, provider, provider.Next());
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public IReadOnlyList<PlayerLevelCandidate> ScanPlayerLevelCandidates(int? expectedLevel = null) =>
        Provider.ScanPlayerLevelCandidates(expectedLevel);

    public void Dispose() => _reader.Dispose();
}
