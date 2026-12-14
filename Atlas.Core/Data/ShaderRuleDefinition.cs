using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Atlas.Core.Serialization;

namespace Atlas.Core.Data;

/// <summary>
/// One data-driven shader rule from shader-rules.json. Replacement uses
/// .NET regex substitution syntax ($1, ${name}, $$).
/// </summary>
public sealed record ShaderRuleDefinition(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("fileSuffix")] string FileSuffix,
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("replacement")] string Replacement);

/// <summary>Root shape of shader-rules.json.</summary>
public sealed record ShaderRulesFile(
    [property: JsonPropertyName("rules")] IReadOnlyList<ShaderRuleDefinition> Rules);

/// <summary>Loads/validates user-editable shader rule definitions.</summary>
public static class ShaderRuleLoader
{
    public static IReadOnlyList<ShaderRuleDefinition> Load(string path)
    {
        if (!File.Exists(path))
            return Array.Empty<ShaderRuleDefinition>();
        return Parse(File.ReadAllText(path), path);
    }

    public static IReadOnlyList<ShaderRuleDefinition> Parse(string json, string sourceName = "<json>")
    {
        ShaderRulesFile? file;
        try
        {
            file = JsonSerializer.Deserialize(json, AtlasJsonContext.Default.ShaderRulesFile);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Malformed shader rules file '{sourceName}': {ex.Message}", ex);
        }

        IReadOnlyList<ShaderRuleDefinition> rules = file?.Rules ?? Array.Empty<ShaderRuleDefinition>();
        foreach (ShaderRuleDefinition rule in rules)
        {
            try
            {
                _ = new Regex(rule.Pattern);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException(
                    $"Shader rule '{rule.Name}' in '{sourceName}' has an invalid regex: {ex.Message}", ex);
            }
        }
        return rules;
    }
}
