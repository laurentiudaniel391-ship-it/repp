using System.Text.RegularExpressions;

namespace Atlas.Core.Steam;

/// <summary>
/// Locates a Steam library containing Path of Exile 2 by parsing
/// libraryfolders.vdf and appmanifest_*.acf (Valve KeyValues format).
/// Pure file parsing — no Steam client API, no network.
/// </summary>
public sealed partial class SteamLocator
{
    private const string GameNameNeedle = "Path of Exile 2";

    /// <summary>All library roots declared in libraryfolders.vdf.</summary>
    public static IReadOnlyList<string> ReadLibraryFolders(string vdfPath)
    {
        if (!File.Exists(vdfPath))
            return Array.Empty<string>();

        string text = File.ReadAllText(vdfPath);
        var roots = new List<string>();
        foreach (Match m in PathEntryRegex().Matches(text))
        {
            string p = m.Groups[1].Value.Replace("\\\\", "\\");
            if (!roots.Contains(p))
                roots.Add(p);
        }
        return roots;
    }

    /// <summary>Finds the install dir of the first library containing the game.</summary>
    public static string? FindGameInstall(IReadOnlyList<string> libraryRoots)
    {
        foreach (string root in libraryRoots)
        {
            string appsDir = Path.Combine(root, "steamapps");
            if (!Directory.Exists(appsDir))
                continue;

            foreach (string acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(acf);
                string? name = ReadValue(text, "name");
                string? installDir = ReadValue(text, "installdir");
                if (name is not null && installDir is not null &&
                    name.Contains(GameNameNeedle, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.Combine(root, "steamapps", "common", installDir);
                }
            }
        }
        return null;
    }

    public static string? FindGameInstall(string steamRoot)
    {
        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        return FindGameInstall(ReadLibraryFolders(vdf));
    }

    private static string? ReadValue(string text, string key)
    {
        string pattern = "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"";
        Match m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex PathEntryRegex();
}
