using System.Text.Json;
using System.Text.Json.Serialization;
using Atlas.Core.Data;
using Atlas.Core.Ggpk;
using Atlas.Core.Memory;
using Atlas.Core.Settings;

namespace Atlas.Core.Serialization;

/// <summary>
/// Source-generated JSON context (PascalCase, indented) for manifests and
/// data catalogs. Call sites pass the generated JsonTypeInfo directly —
/// no reflection-based serialization (NativeAOT-safe, no IL2026/IL3050).
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PatchPlan))]
[JsonSerializable(typeof(PlannedPatchEntry))]
[JsonSerializable(typeof(DropCatalogFile))]
[JsonSerializable(typeof(DropRule))]
[JsonSerializable(typeof(CurrencyCountsFile))]
[JsonSerializable(typeof(CurrencyEntry))]
[JsonSerializable(typeof(SoundBanksFile))]
[JsonSerializable(typeof(ShaderRulesFile))]
[JsonSerializable(typeof(ShaderRuleDefinition))]
[JsonSerializable(typeof(OffsetsFile))]
[JsonSerializable(typeof(GameStatesPatternEntry))]
internal partial class AtlasJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Source-generated context for settings.json (camelCase, indented),
/// matching the on-disk settings format.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
