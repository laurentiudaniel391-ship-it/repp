using System.Security.Cryptography;
using System.Text;
using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Ggpk;

/// <summary>Result of a successful bundle apply (output locations).</summary>
public sealed record BundleApplyResult(PatchPlan Plan, string OutDir, string BackupDir, string ManifestPath);

/// <summary>
/// Bundle-level counterpart of <see cref="GgpkApplier"/> (M14): writes a
/// patched copy of the whole bundle set (rebuilt bundle files + new
/// `_.index.bin`) into an output directory, a backup directory holding
/// the originals of affected bundles plus the original index, and the
/// JSON manifest. Sources are never modified; outputs must not exist.
/// Restore rebuilds the set from backup (affected bundles) + patched
/// (unaffected bundles) and verifies payload hashes against the manifest.
/// </summary>
public static class BundleApplier
{
    private const string IndexFileName = "_.index.bin";

    public static BundleApplyResult Apply(
        string bundlesDir,
        string indexPath,
        IReadOnlyList<string> virtualPaths,
        AppSettings settings,
        string outDir,
        string backupDir,
        string manifestPath,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        IBundleCodec? codec = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Directory.Exists(outDir))
            throw new IOException($"Refusing to overwrite existing output directory: {outDir}");
        if (Directory.Exists(backupDir))
            throw new IOException($"Refusing to overwrite existing backup directory: {backupDir}");
        if (File.Exists(manifestPath))
            throw new IOException($"Refusing to overwrite existing manifest: {manifestPath}");

        BundleIndex index = BundleIndex.Read(indexPath);
        var reader = new BundlePayloadReader(bundlesDir, index, codec);
        PatchPlan plan = PatchPlanner.PlanBundles(reader, virtualPaths, settings, definitions, silentSkills, silentMonsters);

        // Verify originals + compute patched payloads.
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            byte[] originalBytes = reader.ReadFileBytes(entry.GamePath);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Stale plan for '{entry.GamePath}': bundle content changed since planning.");

            string name = entry.GamePath.Split('/')[^1];
            byte[] patchedBytes = PatchPlanner.ComputePatchedBytes(
                    name, originalBytes, settings, definitions, silentSkills, silentMonsters)
                ?? throw new InvalidOperationException($"Patched content mismatch for '{entry.GamePath}'.");
            if (!HashHex(patchedBytes).Equals(entry.PatchedHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Patched content mismatch for '{entry.GamePath}'.");
            replacements[entry.GamePath] = patchedBytes;
        }

        // Map virtual path -> record for rebuild ordering.
        var pathByHash = new Dictionary<ulong, string>();
        foreach (string vp in virtualPaths)
        {
            BundleFileInfo rec = reader.Find(vp)
                ?? throw new InvalidOperationException($"File '{vp}' is not present in the bundle index.");
            pathByHash[rec.NameHash] = vp;
        }

        var affectedBundles = new HashSet<int>();
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            BundleFileInfo rec = reader.Find(entry.GamePath)!;
            affectedBundles.Add((int)rec.BundleIndex);
        }

        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(outDir);

        // Backup: originals of affected bundles + original index copy.
        foreach (int b in affectedBundles)
        {
            string bundleName = index.Bundles[b].Path;
            File.Copy(Path.Combine(bundlesDir, bundleName), Path.Combine(backupDir, bundleName));
        }
        File.Copy(indexPath, Path.Combine(backupDir, IndexFileName));

        // Patched set: rebuild every bundle (payloads in offset order),
        // preserving original name hashes for records outside virtualPaths.
        var newBundles = new List<(string Path, long Offset, uint Size, byte[] Sha256)>();
        var newFiles = new List<BundleFileInfo>();
        long cumulative = 0;
        for (int b = 0; b < index.Bundles.Count; b++)
        {
            BundleInfo bundle = index.Bundles[b];
            List<BundleFileInfo> ordered = index.FilesInBundle(b).OrderBy(r => r.OffsetInBundle).ToList();
            var payloads = new List<(string VirtualPath, byte[] Data)>();
            foreach (BundleFileInfo rec in ordered)
            {
                string vp = pathByHash.TryGetValue(rec.NameHash, out string? known)
                    ? known
                    : $"hash:{rec.NameHash:X16}";
                byte[] data = replacements.TryGetValue(vp, out byte[]? patched) ? patched : reader.ReadFileBytes(rec);
                payloads.Add((vp, data));
            }

            string outBundlePath = Path.Combine(outDir, bundle.Path);
            IReadOnlyList<BundleFileInfo> records =
                BundleWriter.BuildNewBundleFile(outBundlePath, (uint)b, payloads, codec);
            byte[] bundleBytes = File.ReadAllBytes(outBundlePath);
            newBundles.Add((bundle.Path, cumulative, (uint)bundleBytes.Length, SHA256.HashData(bundleBytes)));
            cumulative += bundleBytes.Length;
            for (int i = 0; i < records.Count; i++)
            {
                BundleFileInfo rec = records[i];
                newFiles.Add(new BundleFileInfo(
                    ordered[i].NameHash, rec.BundleIndex, rec.OffsetInBundle, rec.Size, rec.DecompressedSize));
            }
        }
        BundleIndexWriter.BuildNewIndexRecords(Path.Combine(outDir, IndexFileName), newBundles, newFiles);

        File.WriteAllText(manifestPath, PatchPlanner.ToManifestJson(plan));
        return new BundleApplyResult(plan, outDir, backupDir, manifestPath);
    }

    public static void Restore(string patchedDir, string backupDir, PatchPlan plan, string restoredDir, IBundleCodec? codec = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (Directory.Exists(restoredDir))
            throw new IOException($"Refusing to overwrite existing output directory: {restoredDir}");

        // Verify backup payloads against the manifest first.
        BundleIndex backupIndex = BundleIndex.Read(Path.Combine(backupDir, IndexFileName));
        var backupReader = new BundlePayloadReader(backupDir, backupIndex, codec);
        var affectedBundles = new HashSet<int>();
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            BundleFileInfo rec = backupReader.Find(entry.GamePath)
                ?? throw new InvalidOperationException($"Backup index has no '{entry.GamePath}'.");
            byte[] originalBytes = backupReader.ReadFileBytes(rec);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Backup content for '{entry.GamePath}' does not match manifest OriginalHash.");
            affectedBundles.Add((int)rec.BundleIndex);
        }

        Directory.CreateDirectory(restoredDir);
        for (int b = 0; b < backupIndex.Bundles.Count; b++)
        {
            string bundleName = backupIndex.Bundles[b].Path;
            string sourceDir = affectedBundles.Contains(b) ? backupDir : patchedDir;
            string sourcePath = Path.Combine(sourceDir, bundleName);
            if (!File.Exists(sourcePath))
                throw new IOException($"Bundle file not found: {sourcePath}");
            File.Copy(sourcePath, Path.Combine(restoredDir, bundleName));
        }
        File.Copy(Path.Combine(backupDir, IndexFileName), Path.Combine(restoredDir, IndexFileName));

        // Verify restored payloads hash to the originals.
        BundleIndex restoredIndex = BundleIndex.Read(Path.Combine(restoredDir, IndexFileName));
        var restoredReader = new BundlePayloadReader(restoredDir, restoredIndex, codec);
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            byte[] bytes = restoredReader.ReadFileBytes(entry.GamePath);
            if (!HashHex(bytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Restored content mismatch for '{entry.GamePath}'.");
        }
    }

    private static string HashHex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
