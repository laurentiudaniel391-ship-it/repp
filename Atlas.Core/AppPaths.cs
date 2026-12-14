namespace Atlas.Core;

/// <summary>
/// Exe-relative path resolution. Uses the process executable directory
/// (not AppContext.BaseDirectory) so settings/data stay beside the exe
/// under single-file publishing, where BaseDirectory is a temp
/// extraction folder.
/// </summary>
public static class AppPaths
{
    public static string ExeDirectory(string? processPath = null)
    {
        string? p = processPath ?? Environment.ProcessPath;
        if (!string.IsNullOrEmpty(p))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(p));
            if (!string.IsNullOrEmpty(dir))
                return dir;
        }
        return AppContext.BaseDirectory;
    }

    public static string SettingsPath(string? processPath = null) =>
        Path.Combine(ExeDirectory(processPath), Settings.SettingsStore.DefaultFileName);

    /// <summary>Configured directory if it exists, else &lt;exe&gt;/data when present, else null.</summary>
    public static string? ResolveDataDirectory(string? configured, string? processPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
            return configured;
        string shipped = Path.Combine(ExeDirectory(processPath), "data");
        return Directory.Exists(shipped) ? shipped : null;
    }
}
