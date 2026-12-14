using System.Text.Json;
using System.Text.Json.Serialization;
using Atlas.Core.Serialization;

namespace Atlas.Core.Data;

/// <summary>One drop rule from drops.json.</summary>
public sealed record DropRule(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("worthPickingUp")] bool WorthPickingUp);

/// <summary>Root shape of drops.json.</summary>
public sealed record DropCatalogFile(
    [property: JsonPropertyName("items")] IReadOnlyList<DropRule> Items);

/// <summary>
/// User-editable drop list (the local analogue of server-delivered lists).
/// Unknown items are not worth picking up.
/// </summary>
public sealed class DropCatalog
{
    private readonly Dictionary<string, bool> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _spacelessRules = new(StringComparer.OrdinalIgnoreCase);

    public DropCatalog(IEnumerable<DropRule> rules)
    {
        foreach (DropRule rule in rules)
        {
            _rules[rule.Name] = rule.WorthPickingUp;
            _spacelessRules[StripSpaces(rule.Name)] = rule.WorthPickingUp;
        }
    }

    public int Count => _rules.Count;

    /// <summary>Looks up an explicit user rule (exact, then space-insensitive so catalog
    /// "Exalted Orb" matches the live ground label "ExaltedOrb"). Returns false when no
    /// rule covers the name -- distinct from a rule that says worth=false.</summary>
    public bool TryGetWorth(string itemName, out bool worth)
    {
        if (_rules.TryGetValue(itemName, out worth))
            return true;
        return _spacelessRules.TryGetValue(StripSpaces(itemName), out worth);
    }

    public bool IsWorthPickingUp(string itemName) =>
        TryGetWorth(itemName, out bool worth) && worth;

    private static string StripSpaces(string name) => name.Replace(" ", "", StringComparison.Ordinal);

    public static DropCatalog Load(string path)
    {
        if (!File.Exists(path))
            return new DropCatalog(Array.Empty<DropRule>());
        try
        {
            DropCatalogFile? file = JsonSerializer.Deserialize(File.ReadAllText(path), AtlasJsonContext.Default.DropCatalogFile);
            return new DropCatalog(file?.Items ?? Array.Empty<DropRule>());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Malformed drops file '{path}': {ex.Message}", ex);
        }
    }

    public static DropCatalog Parse(string json)
    {
        DropCatalogFile? file = JsonSerializer.Deserialize(json, AtlasJsonContext.Default.DropCatalogFile);
        return new DropCatalog(file?.Items ?? Array.Empty<DropRule>());
    }
}
