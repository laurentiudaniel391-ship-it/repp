namespace Atlas.Core.Memory;

/// <summary>
/// Wildcard AOB pattern scanning over a module/buffer image.
/// Pattern syntax: space-separated hex bytes, `??` (or `?`) = wildcard.
/// </summary>
public static class PatternScanner
{
    public static (byte Value, bool Wildcard)[] Parse(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        string[] tokens = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new (byte, bool)[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (t is "??" or "?")
                result[i] = (0, true);
            else if (byte.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                result[i] = (b, false);
            else
                throw new ArgumentException($"Invalid AOB token '{t}' in pattern '{pattern}'.", nameof(pattern));
        }
        return result;
    }

    /// <summary>All match addresses (absolute, base + offset).</summary>
    public static List<long> FindAll(byte[] haystack, long baseAddress, string pattern, int maxResults = 64)
    {
        ArgumentNullException.ThrowIfNull(haystack);
        (byte Value, bool Wildcard)[] needle = Parse(pattern);
        var results = new List<long>();
        if (needle.Length == 0 || needle.Length > haystack.Length)
            return results;

        for (int i = 0; i <= haystack.Length - needle.Length && results.Count < maxResults; i++)
        {
            bool match = true;
            for (int k = 0; k < needle.Length; k++)
            {
                if (!needle[k].Wildcard && haystack[i + k] != needle[k].Value)
                {
                    match = false;
                    break;
                }
            }
            if (match)
                results.Add(baseAddress + i);
        }
        return results;
    }
}
