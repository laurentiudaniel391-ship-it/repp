using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Core.Data;
using Atlas.Core.Serialization;
using Atlas.Core.Settings;

namespace Atlas.Core.Ggpk;

/// <summary>
/// One planned (not applied) file replacement — the backup-manifest entry
/// shape documented in REPORT.md §8 (`GgpkBackupEntry`).
/// </summary>
public sealed record PlannedPatchEntry
{
    public required string GamePath { get; init; }
    public required string OriginalHash { get; init; }
    public required string PatchedHash { get; init; }
    public required long Offset { get; init; }
    public required int BundleCompressedLength { get; init; }
    public required int PatchedLength { get; init; }
}

/// <summary>Dry-run patch plan: what would change, with original hashes for restore.</summary>
public sealed record PatchPlan
{
    public required bool HasChanges { get; init; }
    public required IReadOnlyList<PlannedPatchEntry> BackupEntries { get; init; }
}

/// <summary>
/// Computes a patch plan over a read-only archive view. Applies
/// <see cref="ShaderRuleEngine"/> to text-shaped entries selected by the
/// caller's settings and records original/patched SHA-256 hashes.
/// Never writes to the archive (M2 dry-run).
/// </summary>
public static class PatchPlanner
{
    public static PatchPlan PlanFromSettings(
        GgpkReader archive,
        AppSettings settings,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(settings);

        var files = archive.Files.Select(f =>
            (Path: f.Path, Name: f.Name, Offset: f.RecordOffset, Length: f.DataLength, Read: (Func<byte[]>)(() => archive.ReadFileBytes(f))));
        return PlanEntries(files, settings, definitions, silentSkills, silentMonsters);
    }

    /// <summary>
    /// Plans over bundle payloads. Virtual paths must be supplied by the
    /// caller (the index itself keys files by hash only).
    /// </summary>
    public static PatchPlan PlanBundles(
        BundlePayloadReader reader,
        IReadOnlyList<string> virtualPaths,
        AppSettings settings,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(virtualPaths);
        ArgumentNullException.ThrowIfNull(settings);

        var files = new List<(string Path, string Name, long Offset, int Length, Func<byte[]> Read)>();
        foreach (string virtualPath in virtualPaths)
        {
            BundleFileInfo record = reader.Find(virtualPath)
                ?? throw new InvalidOperationException($"File '{virtualPath}' is not present in the bundle index.");
            string name = virtualPath.Split('/')[^1];
            files.Add((virtualPath, name, record.OffsetInBundle, (int)record.EffectiveDecompressedSize, () => reader.ReadFileBytes(record)));
        }
        return PlanEntries(files, settings, definitions, silentSkills, silentMonsters);
    }

    /// <summary>
    /// Plans over a retail unpacked `Bundles2\` install. When <paramref name="virtualPaths"/>
    /// is null, streams candidate paths from the index's nested `path_rep` dictionary using
    /// filename pre-filtering before touching any `.bundle.bin` file.
    /// </summary>
    public static PatchPlan PlanRetailBundles(
        RetailBundleReader reader,
        AppSettings settings,
        IReadOnlyList<string>? virtualPaths = null,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(settings);

        bool IsCandidatePath(string path)
        {
            string name = path.Split('/')[^1];
            bool textTargeted = definitions is null
                ? ShaderRuleEngine.MatchesAnyEnabledRule(name, settings)
                : definitions.Any(d => ShaderRuleEngine.MatchesSuffixes(name, new[] { d.FileSuffix ?? "" }));
            return textTargeted || IsSoundTargeted(name, settings, silentSkills, silentMonsters);
        }

        var files = new List<(string Path, string Name, long Offset, int Length, Func<byte[]> Read)>();
        if (virtualPaths is not null)
        {
            foreach (string vp in virtualPaths)
            {
                RetailFileRecord record = reader.Find(vp)
                    ?? throw new InvalidOperationException($"File '{vp}' is not present in the retail bundle index.");
                string norm = RetailBundleIndex.NormalizePath(vp);
                string name = norm.Split('/')[^1];
                files.Add((norm, name, record.Offset, (int)record.Size, () => reader.ReadFileBytes(record)));
            }
        }
        else
        {
            IReadOnlyList<(string Path, RetailFileRecord Record)> candidates =
                reader.Index.FindPaths(IsCandidatePath, reader.Codec);
            foreach ((string path, RetailFileRecord record) in candidates)
            {
                string name = path.Split('/')[^1];
                files.Add((path, name, record.Offset, (int)record.Size, () => reader.ReadFileBytes(record)));
            }
        }

        return PlanEntries(files, settings, definitions, silentSkills, silentMonsters);
    }

    /// <summary>True when this file name is a sound-bank target under the settings/catalogs.</summary>
    public static bool IsSoundTargeted(
        string fileName, AppSettings settings, SoundBankCatalog? silentSkills, SoundBankCatalog? silentMonsters)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!fileName.EndsWith(".bank", StringComparison.OrdinalIgnoreCase))
            return false;
        return settings.DisableSounds
            || (settings.SilentSkills && silentSkills?.Contains(fileName) == true)
            || (settings.SilentMonsters && silentMonsters?.Contains(fileName) == true);
    }

    /// <summary>
    /// Computes patched bytes for one entry (shared by planner + appliers):
    /// sound-bank targets become empty; otherwise text rules apply.
    /// Returns null when unchanged.
    /// </summary>
    public static byte[]? ComputePatchedBytes(
        string fileName,
        byte[] originalBytes,
        AppSettings settings,
        IReadOnlyList<ShaderRuleDefinition>? definitions,
        SoundBankCatalog? silentSkills,
        SoundBankCatalog? silentMonsters)
    {
        ArgumentNullException.ThrowIfNull(originalBytes);
        ArgumentNullException.ThrowIfNull(settings);

        if (IsSoundTargeted(fileName, settings, silentSkills, silentMonsters))
            return Array.Empty<byte>();

        // Retail PoE2 `.ot` files are UTF-16LE with BOM (FF FE); `.hlsl` files are UTF-8.
        bool isUtf16Le = originalBytes.Length >= 2 && originalBytes[0] == 0xFF && originalBytes[1] == 0xFE;
        bool isUtf8Bom = originalBytes.Length >= 3 && originalBytes[0] == 0xEF && originalBytes[1] == 0xBB && originalBytes[2] == 0xBF;

        string text;
        try
        {
            if (isUtf16Le)
            {
                if ((originalBytes.Length & 1) != 0)
                    return null;
                text = Encoding.Unicode.GetString(originalBytes, 2, originalBytes.Length - 2);
            }
            else
            {
                int start = isUtf8Bom ? 3 : 0;
                text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                    .GetString(originalBytes, start, originalBytes.Length - start);
            }
        }
        catch (DecoderFallbackException)
        {
            return null; // binary payload — not a text rule target
        }
        catch (ArgumentException)
        {
            return null;
        }

        PatchResult result = definitions is null
            ? ShaderRuleEngine.Apply(fileName, text, settings)
            : ShaderRuleEngine.ApplyWithDefinitions(fileName, text, definitions);
        if (!result.Changed)
            return null;

        if (isUtf16Le)
        {
            byte[] body = Encoding.Unicode.GetBytes(result.Patched);
            byte[] withBom = new byte[2 + body.Length];
            withBom[0] = 0xFF;
            withBom[1] = 0xFE;
            Buffer.BlockCopy(body, 0, withBom, 2, body.Length);
            return withBom;
        }
        if (isUtf8Bom)
        {
            byte[] body = Encoding.UTF8.GetBytes(result.Patched);
            byte[] withBom = new byte[3 + body.Length];
            withBom[0] = 0xEF;
            withBom[1] = 0xBB;
            withBom[2] = 0xBF;
            Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
            return withBom;
        }
        return Encoding.UTF8.GetBytes(result.Patched);
    }

    private static PatchPlan PlanEntries(
        IEnumerable<(string Path, string Name, long Offset, int Length, Func<byte[]> Read)> files,
        AppSettings settings,
        IReadOnlyList<ShaderRuleDefinition>? definitions,
        SoundBankCatalog? silentSkills,
        SoundBankCatalog? silentMonsters)
    {
        var entries = new List<PlannedPatchEntry>();
        foreach ((string path, string name, long offset, int length, Func<byte[]> read) in files)
        {
            // Pre-filter by name so large archives are not read wholesale.
            bool textTargeted = definitions is null
                ? ShaderRuleEngine.MatchesAnyEnabledRule(name, settings)
                : definitions.Any(d => ShaderRuleEngine.MatchesSuffixes(name, new[] { d.FileSuffix ?? "" }));
            bool soundTargeted = IsSoundTargeted(name, settings, silentSkills, silentMonsters);
            if (!textTargeted && !soundTargeted)
                continue;

            byte[] originalBytes = read();
            byte[]? patchedBytes = ComputePatchedBytes(name, originalBytes, settings, definitions, silentSkills, silentMonsters);
            if (patchedBytes is null)
                continue;

            entries.Add(new PlannedPatchEntry
            {
                GamePath = path,
                OriginalHash = HashHex(originalBytes),
                PatchedHash = HashHex(patchedBytes),
                Offset = offset,
                BundleCompressedLength = length,
                PatchedLength = patchedBytes.Length,
            });
        }

        return new PatchPlan { HasChanges = entries.Count > 0, BackupEntries = entries };
    }

    public static string ToManifestJson(PatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.Serialize(plan, AtlasJsonContext.Default.PatchPlan);
    }

    public static PatchPlan FromManifestJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, AtlasJsonContext.Default.PatchPlan)
            ?? throw new InvalidDataException("Manifest JSON did not contain a patch plan.");
    }

    private static string HashHex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
