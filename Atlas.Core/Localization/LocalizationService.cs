using System.Reflection;

namespace Atlas.Core.Localization;

/// <summary>One parsed language pack (key=value lines, '#' comments).</summary>
public sealed record LocalizationPack(
    string Name,
    IReadOnlyDictionary<string, string> Strings,
    int MalformedLines)
{
    public bool Contains(string key) => Strings.ContainsKey(key);
    public IEnumerable<string> Keys => Strings.Keys;
}

/// <summary>
/// String lookup with subset fallback: current pack → reference (English)
/// pack → the key itself. Missing-key lookups are recorded for diagnostics.
/// The current pack may be a subset of the reference (other languages
/// contain a subset of the reference keys).
/// </summary>
public sealed class LocalizationService
{
    private readonly HashSet<string> _missing = new(StringComparer.Ordinal);

    public LocalizationService(LocalizationPack reference, LocalizationPack? current = null)
    {
        Reference = reference ?? throw new ArgumentNullException(nameof(reference));
        Current = current ?? reference;
    }

    public LocalizationPack Reference { get; }

    public LocalizationPack Current { get; }

    /// <summary>Keys that fell back (or were absent everywhere) at least once.</summary>
    public IReadOnlyCollection<string> MissingKeys => _missing;

    /// <summary>Reference keys not present in the current pack.</summary>
    public int MissingVsReferenceCount =>
        Reference.Keys.Count(k => !Current.Contains(k));

    public string Get(string key)
    {
        if (Current.Strings.TryGetValue(key, out string? value))
            return value;
        _missing.Add(key);
        return Reference.Strings.TryGetValue(key, out string? fallback) ? fallback : key;
    }

    public string Format(string key, params object[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>Parses pack text. Duplicate keys: last wins. Lines without '=' are counted malformed.</summary>
    public static LocalizationPack ParseText(string name, string text)
    {
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        int malformed = 0;
        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                malformed++;
                continue;
            }
            string key = line[..eq].Trim();
            strings[key] = line[(eq + 1)..].Trim();
        }
        string displayName = strings.TryGetValue("language.name", out string? n) && !string.IsNullOrEmpty(n) ? n : name;
        return new LocalizationPack(displayName, strings, malformed);
    }

    public static LocalizationPack LoadPackFile(string path)
    {
        string text = File.ReadAllText(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        return ParseText(stem, text);
    }

    /// <summary>The reference (English) pack embedded in Atlas.Core.</summary>
    public static LocalizationPack LoadEmbeddedReferencePack()
    {
        const string resourceName = "Atlas.Core.Localization.en.lang";
        Assembly assembly = typeof(LocalizationService).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        return ParseText("en", reader.ReadToEnd());
    }
}
