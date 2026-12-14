using System.Text.Json;
using System.Text.Json.Serialization;
using Atlas.Core.Serialization;

namespace Atlas.Core.Data;

/// <summary>Root shape of sound-banks.json.</summary>
public sealed record SoundBanksFile(
    [property: JsonPropertyName("banks")] IReadOnlyList<string> Banks);

/// <summary>User-editable list of .bank file names to silence.</summary>
public sealed class SoundBankCatalog
{
    private readonly HashSet<string> _banks = new(StringComparer.OrdinalIgnoreCase);

    public SoundBankCatalog(IEnumerable<string> banks)
    {
        foreach (string b in banks)
            _banks.Add(b);
    }

    public int Count => _banks.Count;

    public bool Contains(string bankFileName) => _banks.Contains(bankFileName);

    public static SoundBankCatalog Load(string path)
    {
        if (!File.Exists(path))
            return new SoundBankCatalog(Array.Empty<string>());
        try
        {
            SoundBanksFile? file = JsonSerializer.Deserialize(File.ReadAllText(path), AtlasJsonContext.Default.SoundBanksFile);
            return new SoundBankCatalog(file?.Banks ?? Array.Empty<string>());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Malformed sound banks file '{path}': {ex.Message}", ex);
        }
    }

    public static SoundBankCatalog Parse(string json)
    {
        SoundBanksFile? file = JsonSerializer.Deserialize(json, AtlasJsonContext.Default.SoundBanksFile);
        return new SoundBankCatalog(file?.Banks ?? Array.Empty<string>());
    }
}
