using System.Text.RegularExpressions;
using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Ggpk;

/// <summary>Outcome of applying the rule set to one text file.</summary>
public sealed record PatchResult(string FileName, string Original, string Patched, IReadOnlyList<string> AppliedRules)
{
    public bool Changed => AppliedRules.Count > 0;
}

/// <summary>
/// Pure text transforms for cosmetic asset patching, re-derived from the
/// documented rule behaviour (REPORT.md §8). Operates on decoded file
/// contents; archive IO lives elsewhere and is dry-run only in v1.
/// </summary>
public static class ShaderRuleEngine
{
    private sealed record Rule(
        string Name,
        Func<AppSettings, bool> Enabled,
        string[] FileSuffixes,
        Regex Pattern,
        Func<Match, string> Replacement)
    {
        public bool AppliesToFile(string fileName) => MatchesSuffixes(fileName, FileSuffixes);
    }

    /// <summary>True when any suffix matches (empty suffix matches every file).</summary>
    public static bool MatchesSuffixes(string fileName, IEnumerable<string> suffixes) =>
        suffixes.Any(s => s.Length == 0 || fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when at least one enabled built-in rule targets this file name (planner pre-filter).</summary>
    public static bool MatchesAnyEnabledRule(string fileName, AppSettings settings) =>
        Rules.Any(r => r.Enabled(settings) && r.AppliesToFile(fileName));

    private static readonly Rule[] Rules =
    {
        // MinimapReveal: force revealed minimap tiles visible.
        new("MinimapReveal",
            s => s.MinimapReveal,
            new[] { "minimap_visibility_pixel.hlsl" },
            new Regex(@"if\s*\(\s*visibility_fully_revealed\s*>\s*0\.5f\s*\)\s*res_color\s*=\s*float4\(\s*1\.0f\s*,\s*0\.0f\s*,\s*0\.0f\s*,\s*1\.0f\s*\)\s*;", RegexOptions.Compiled),
            _ => "res_color = max(res_color, 0.18f);"),

        // RemoveDarkness (atlas fog): blend walkable colour toward bright.
        new("RemoveDarkness",
            s => s.RemoveDarkness,
            new[] { "minimap_blending_pixel.hlsl" },
            new Regex(@"float4\s+walkable_color\s*=\s*float4\([^;]*\)\s*;", RegexOptions.Compiled),
            _ => "lerp(walkable_color, float4(12.0f, 12.0f, 12.0f, 0.1f), walkable_to_edge_ratio);"),

        // ImprovedShadows: nothing casts shadows.
        new("ImprovedShadows",
            s => s.ImprovedShadows,
            new[] { "" },
            new Regex(@"casts_shadow(\s*)=(\s*)true\b", RegexOptions.Compiled),
            m => $"casts_shadow{m.Groups[1].Value}={m.Groups[2].Value}false"),

        // BetterLights: stub expensive lighting entry points.
        new("BetterLights.AmbientOcclusion",
            s => s.BetterLights,
            new[] { "screenspaceambientocclusion.hlsl" },
            new Regex(@"float4\s+ApplyAmbientOcclusion\s*\(\s*PInput\s+input\s*\)\s*:\s*PIXEL_RETURN_SEMANTIC", RegexOptions.Compiled),
            m => m.Value + "\n{\n\treturn input.colour;\n}"),
        new("BetterLights.GlobalIllumination",
            s => s.BetterLights,
            new[] { "globalillumination.hlsl" },
            new Regex(@"OutPixel\s+ApplyGlobalIllumination\s*\(\s*PInput\s+input\s*\)", RegexOptions.Compiled),
            m => "OutPixel ApplyGlobalIllumination(PInput input)\n{\n\tOutPixel res;\n\tres.ambient_data = float4(0.0f, 0.0f, 0.0f, 1.0f);\n\treturn res;\n}"),
        new("BetterLights.ScreenspaceRays",
            s => s.BetterLights,
            new[] { "screenspacerays.hlsl" },
            new Regex(@"OutPixel\s+ComputeScreenspaceRays\s*\(\s*PInput\s+input\s*\)", RegexOptions.Compiled),
            _ => "OutPixel ComputeScreenspaceRays(PInput input)\n{\n\tOutPixel res;\n\treturn res;\n}"),
        new("BetterLights.ScreenspaceShadows",
            s => s.BetterLights,
            new[] { "screenspaceshadows.hlsl" },
            new Regex(@"OutPixel\s+ComputeScreenspaceShadows\s*\(\s*PInput\s+input\s*\)", RegexOptions.Compiled),
            _ => "OutPixel ComputeScreenspaceShadows(PInput input)\n{\n\tOutPixel res;\n\treturn res;\n}"),

        // MonsterHp: monster life/ES pools set to 1 (cosmetic client-side).
        new("MonsterHp.Life",
            s => s.MonsterHp,
            new[] { ".ot" },
            new Regex(@"^([ \t]*base_maximum_life[ \t]*=[ \t]*)[0-9.]+", RegexOptions.Compiled | RegexOptions.Multiline),
            m => m.Groups[1].Value + "1"),
        new("MonsterHp.EnergyShield",
            s => s.MonsterHp,
            new[] { ".ot" },
            new Regex(@"^([ \t]*base_maximum_energy_shield[ \t]*=[ \t]*)[0-9.]+", RegexOptions.Compiled | RegexOptions.Multiline),
            m => m.Groups[1].Value + "1"),

        // ZeroEffects: drop empty on_initial_position_set hooks.
        new("ZeroEffects",
            s => s.ZeroEffects,
            new[] { ".ot" },
            new Regex(@"(?m)^[ \t]*on_initial_position_set[ \t]*=[ \t]*\{\s*\}[ \t]*\r?\n", RegexOptions.Compiled),
            _ => ""),

        // CameraZoom: pin camera zoom/pan node arguments to a huge factor.
        new("CameraZoom",
            s => s.CameraZoom,
            new[] { "" },
            new Regex(@"((?:\w+\.)?(?:Create|Clear)Camera(?:Zoom|Pan)Nodes?\s*\()(?![^;]*1000000000)[^;]*?(\s*;)", RegexOptions.Compiled),
            m => m.Groups[1].Value + "1000000000" + m.Groups[2].Value),
    };

    /// <summary>Names of all rules (for UI/diagnostics).</summary>
    public static IReadOnlyList<string> RuleNames => Rules.Select(r => r.Name).ToList();

    /// <summary>Applies every enabled rule for this file name. Pure/dry-run: no IO.</summary>
    public static PatchResult Apply(string fileName, string contents, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(settings);

        string current = contents;
        var applied = new List<string>();
        foreach (Rule rule in Rules)
        {
            if (!rule.Enabled(settings) || !rule.AppliesToFile(fileName))
                continue;

            string next = rule.Pattern.Replace(current, new MatchEvaluator(rule.Replacement));
            if (!string.Equals(next, current, StringComparison.Ordinal))
            {
                current = next;
                applied.Add(rule.Name);
            }
        }
        return new PatchResult(fileName, contents, current, applied);
    }

    /// <summary>
    /// Applies user-supplied definitions (instead of the built-in rules).
    /// A rule applies when its FileSuffix is empty or a suffix of the file
    /// name (case-insensitive). Replacement uses .NET substitution ($1, …).
    /// </summary>
    public static PatchResult ApplyWithDefinitions(
        string fileName, string contents, IReadOnlyList<ShaderRuleDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(definitions);

        string current = contents;
        var applied = new List<string>();
        foreach (ShaderRuleDefinition def in definitions)
        {
            if (!string.IsNullOrEmpty(def.FileSuffix) &&
                !fileName.EndsWith(def.FileSuffix, StringComparison.OrdinalIgnoreCase))
                continue;

            string next = Regex.Replace(current, def.Pattern, def.Replacement);
            if (!string.Equals(next, current, StringComparison.Ordinal))
            {
                current = next;
                applied.Add(def.Name);
            }
        }
        return new PatchResult(fileName, contents, current, applied);
    }
}
