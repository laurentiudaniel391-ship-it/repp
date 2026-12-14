using System.Security.Cryptography;
using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Ggpk;

/// <summary>Result of a successful apply (paths of the three outputs).</summary>
public sealed record ApplyResult(PatchPlan Plan, string PatchedArchivePath, string BackupArchivePath, string ManifestPath);

/// <summary>
/// Write-mode patch applier for GGPK archives (M9). The source archive is
/// never modified: Apply writes a patched copy, a backup archive holding
/// only the planned files' original bytes, and the JSON manifest.
/// Restore rebuilds the originals from the backup archive and verifies
/// hashes against the manifest. Outputs must not already exist.
/// Note: the synthetic archive writer caps directories at 32 children;
/// retail archives with wider directories need the M8-validated writer
/// before write mode is used on them.
/// </summary>
public static class GgpkApplier
{
    public static ApplyResult Apply(
        string sourcePath,
        AppSettings settings,
        string patchedPath,
        string backupPath,
        string manifestPath,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        EnsureOutputsAbsent(patchedPath, backupPath, manifestPath);

        using var archive = GgpkReader.Open(sourcePath);
        PatchPlan plan = PatchPlanner.PlanFromSettings(archive, settings, definitions, silentSkills, silentMonsters);

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            GgpkFileEntry file = archive.Find(entry.GamePath)
                ?? throw new InvalidOperationException($"Planned file '{entry.GamePath}' not found in archive.");
            byte[] originalBytes = archive.ReadFileBytes(file);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Stale plan for '{entry.GamePath}': archive content changed since planning.");

            byte[] patchedBytes = PatchPlanner.ComputePatchedBytes(
                    file.Name, originalBytes, settings, definitions, silentSkills, silentMonsters)
                ?? throw new InvalidOperationException($"Patched content mismatch for '{entry.GamePath}'.");
            if (!HashHex(patchedBytes).Equals(entry.PatchedHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Patched content mismatch for '{entry.GamePath}'.");
            replacements[file.Path] = patchedBytes;
        }

        var plannedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        plannedPaths.UnionWith(plan.BackupEntries.Select(e => e.GamePath));

        // Backup first (originals of planned files only), then patched copy, then manifest.
        GgpkWriter.BuildNewArchive(GgpkTreeBuilder.Build(archive, onlyPaths: plannedPaths), backupPath);
        GgpkWriter.BuildNewArchive(GgpkTreeBuilder.Build(archive, overrides: replacements), patchedPath);
        File.WriteAllText(manifestPath, PatchPlanner.ToManifestJson(plan));

        return new ApplyResult(plan, patchedPath, backupPath, manifestPath);
    }

    public static void Restore(string patchedPath, string backupPath, PatchPlan plan, string restoredPath)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnsureOutputsAbsent(restoredPath);

        using var patched = GgpkReader.Open(patchedPath);
        using var backup = GgpkReader.Open(backupPath);

        var overrides = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            GgpkFileEntry? backupFile = backup.Find(entry.GamePath)
                ?? throw new InvalidOperationException($"Backup archive has no '{entry.GamePath}'.");
            byte[] originalBytes = backup.ReadFileBytes(backupFile);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Backup content for '{entry.GamePath}' does not match manifest OriginalHash.");
            overrides[entry.GamePath] = originalBytes;

            if (patched.Find(entry.GamePath) is null)
                throw new InvalidOperationException($"Patched archive has no '{entry.GamePath}' to restore into.");
        }

        GgpkWriter.BuildNewArchive(GgpkTreeBuilder.Build(patched, overrides: overrides), restoredPath);
    }

    private static void EnsureOutputsAbsent(params string[] paths)
    {
        foreach (string p in paths)
        {
            if (File.Exists(p))
                throw new IOException($"Refusing to overwrite existing output: {p}");
        }
    }

    private static string HashHex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
