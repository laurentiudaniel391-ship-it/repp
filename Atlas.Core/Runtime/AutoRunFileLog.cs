namespace Atlas.Core.Runtime;

/// <summary>
/// Persistent Auto Run log file: one timestamped line per host log event
/// (actions, flasks, pauses, stops). Thread-safe appends; the directory is
/// created on construction. Writes are best-effort at the call site level —
/// a failed log write must never crash the run loop, so callers wrap Write in
/// their own guard if needed; internally IO errors propagate to the caller.
/// </summary>
public sealed class AutoRunFileLog : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private bool _disposed;

    public AutoRunFileLog(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        Path = System.IO.Path.GetFullPath(filePath);
        string? dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _writer = new StreamWriter(Path, append: true, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { AutoFlush = true };
    }

    /// <summary>Creates logs/{prefix}-yyyyMMdd-HHmmss.log under <paramref name="directory"/>.</summary>
    public static AutoRunFileLog CreateInDirectory(string directory, string prefix = "autorun")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string safePrefix = string.IsNullOrWhiteSpace(prefix) ? "autorun" : prefix.Trim();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        return new AutoRunFileLog(System.IO.Path.Combine(directory, "logs", $"{safePrefix}-{stamp}.log"));
    }

    public string Path { get; }

    public void WriteLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        lock (_gate)
        {
            if (_disposed)
                return;
            _writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {line}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _writer.Dispose();
        }
    }
}
