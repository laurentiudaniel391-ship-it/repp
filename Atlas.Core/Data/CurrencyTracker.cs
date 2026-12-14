using System.Text.Json;
using System.Text.Json.Serialization;
using Atlas.Core.Runtime;
using Atlas.Core.Serialization;

namespace Atlas.Core.Data;

/// <summary>One currency counter (mirrors the documented CurrencyEntry shape).</summary>
public sealed record CurrencyEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("count")] int Count);

/// <summary>Root shape of currency-counts.json.</summary>
public sealed record CurrencyCountsFile(
    [property: JsonPropertyName("entries")] IReadOnlyList<CurrencyEntry> Entries);

/// <summary>Running pickup counts, persisted as local JSON.</summary>
public sealed class CurrencyTracker
{
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _displayNames = new(StringComparer.OrdinalIgnoreCase);

    public void RecordPickup(string itemName)
    {
        if (string.IsNullOrWhiteSpace(itemName))
            return;
        _displayNames.TryAdd(itemName, itemName);
        _counts[itemName] = Count(itemName) + 1;
    }

    public int Count(string itemName) =>
        _counts.TryGetValue(itemName, out int c) ? c : 0;

    public IReadOnlyList<CurrencyEntry> Entries =>
        _counts.Keys
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(k => new CurrencyEntry(_displayNames[k], _counts[k]))
            .ToList();

    public void Save(string path)
    {
        string json = JsonSerializer.Serialize(
            new CurrencyCountsFile(Entries), AtlasJsonContext.Default.CurrencyCountsFile);
        File.WriteAllText(path, json);
    }

    public static CurrencyTracker Load(string path)
    {
        var tracker = new CurrencyTracker();
        if (!File.Exists(path))
            return tracker;
        try
        {
            CurrencyCountsFile? file = JsonSerializer.Deserialize(File.ReadAllText(path), AtlasJsonContext.Default.CurrencyCountsFile);
            if (file is not null)
            {
                foreach (CurrencyEntry e in file.Entries)
                {
                    tracker._displayNames[e.Name] = e.Name;
                    tracker._counts[e.Name] = e.Count;
                }
            }
            return tracker;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Malformed currency counts file '{path}': {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Decorating sink: forwards every action to the inner sink and counts
/// PickupLoot actions into a <see cref="CurrencyTracker"/>.
/// </summary>
public sealed class CurrencyCountingSink : IActionSink
{
    private readonly IActionSink _inner;
    private readonly CurrencyTracker _tracker;

    public CurrencyCountingSink(IActionSink inner, CurrencyTracker tracker)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
    }

    public void Emit(AgentAction action)
    {
        if (action.Kind == "PickupLoot")
        {
            // Detail format from AgentLoop: "{Name} d={Distance}@x,y"
            string detail = action.Detail;
            int sep = detail.IndexOf(" d=", StringComparison.Ordinal);
            string name = sep >= 0 ? detail[..sep] : detail;
            _tracker.RecordPickup(name.Trim());
        }
        _inner.Emit(action);
    }
}
