using System.Security.Cryptography;
using Atlas.Core.Data;
using Atlas.Core.Settings;

namespace Atlas.Core.Ggpk;

/// <summary>Result of a non-destructive retail `Bundles2\` apply operation.</summary>
public sealed record RetailBundleApplyResult(
    PatchPlan Plan,
    string PatchedDirectory,
    string BackupDirectory,
    string ManifestPath,
    int AffectedBundles);

/// <summary>
/// Non-destructive write-mode applier + hash-verified restorer for retail
/// unpacked PoE2 `Bundles2\` directories. Never modifies the source directory;
/// writes only affected `.bundle.bin` files + updated `_.index.bin` into
/// <c>outDir</c>, backs up originals into <c>backupDir</c>, and writes the
/// JSON backup manifest.
///
/// Uses an append-and-repoint strategy inside affected bundles so untouched
/// files (including deduplicated paths that share an offset/size slice) keep
/// their exact original offsets and bytes.
/// </summary>
public static class RetailBundleApplier
{
    public static RetailBundleApplyResult Apply(
        string bundlesDir,
        PatchPlan plan,
        AppSettings settings,
        string outDir,
        string backupDir,
        string manifestPath,
        IReadOnlyList<ShaderRuleDefinition>? definitions = null,
        IBundleCodec? codec = null,
        SoundBankCatalog? silentSkills = null,
        SoundBankCatalog? silentMonsters = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(settings);
        codec ??= new OodleBundleCodec();

        if (Directory.Exists(outDir))
            throw new IOException($"Refusing to overwrite existing output directory: {outDir}");
        if (Directory.Exists(backupDir))
            throw new IOException($"Refusing to overwrite existing backup directory: {backupDir}");
        if (File.Exists(manifestPath))
            throw new IOException($"Refusing to overwrite existing manifest: {manifestPath}");

        string indexPath = Path.Combine(bundlesDir, RetailBundleReader.IndexFileName);
        RetailBundleReader reader = RetailBundleReader.Open(bundlesDir, codec);
        RetailBundleIndex index = reader.Index;

        // Validate every planned entry against current content (stale-plan guard)
        // and collect replacements keyed by file record hash.
        var replacementsByBundle = new Dictionary<uint, List<(RetailFileRecord Record, byte[] PatchedBytes)>>();
        var recordReplacements = new Dictionary<ulong, (uint NewOffset, uint NewSize)>();

        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            RetailFileRecord rec = reader.Find(entry.GamePath)
                ?? throw new InvalidOperationException($"Planned file '{entry.GamePath}' is missing from retail index.");
            byte[] originalBytes = reader.ReadFileBytes(rec);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Source content for '{entry.GamePath}' changed since the plan was built (hash mismatch).");

            string name = entry.GamePath.Split('/')[^1];
            byte[] patchedBytes = PatchPlanner.ComputePatchedBytes(
                name, originalBytes, settings, definitions, silentSkills, silentMonsters)
                ?? throw new InvalidOperationException($"Rule no longer produces changes for '{entry.GamePath}'.");
            if (!HashHex(patchedBytes).Equals(entry.PatchedHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Recomputed patched hash for '{entry.GamePath}' differs from plan.");

            if (!replacementsByBundle.TryGetValue(rec.BundleIndex, out var list))
            {
                list = new List<(RetailFileRecord, byte[])>();
                replacementsByBundle[rec.BundleIndex] = list;
            }
            list.Add((rec, patchedBytes));
        }

        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(backupDir);
        string? manifestDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
        if (!string.IsNullOrEmpty(manifestDir))
            Directory.CreateDirectory(manifestDir);

        // Backup original _.index.bin + original affected bundles.
        File.Copy(indexPath, Path.Combine(backupDir, RetailBundleReader.IndexFileName));

        var updatedBundles = index.Bundles.ToList();
        foreach ((uint bundleIndex, List<(RetailFileRecord Record, byte[] PatchedBytes)> mods) in replacementsByBundle)
        {
            RetailBundleEntry bundleInfo = index.Bundles[(int)bundleIndex];
            string relOsPath = bundleInfo.RelativeBundlePath.Replace('/', Path.DirectorySeparatorChar);
            string srcBundlePath = Path.Combine(bundlesDir, relOsPath);
            string bakBundlePath = Path.Combine(backupDir, relOsPath);
            string outBundlePath = Path.Combine(outDir, relOsPath);

            EnsureParentDirectory(bakBundlePath);
            File.Copy(srcBundlePath, bakBundlePath);

            // Decompress original bundle payload and append non-empty patched payloads.
            byte[] origPayload = RetailBundleContainer.DecompressAll(srcBundlePath, codec);
            long extraBytes = 0;
            foreach ((_, byte[] patchedBytes) in mods)
                extraBytes += patchedBytes.Length;

            byte[] newPayload = new byte[checked((int)(origPayload.Length + extraBytes))];
            Buffer.BlockCopy(origPayload, 0, newPayload, 0, origPayload.Length);
            int writePos = origPayload.Length;
            foreach ((RetailFileRecord rec, byte[] patchedBytes) in mods)
            {
                if (patchedBytes.Length == 0)
                {
                    recordReplacements[rec.Hash] = (0u, 0u);
                }
                else
                {
                    uint newOffset = (uint)writePos;
                    Buffer.BlockCopy(patchedBytes, 0, newPayload, writePos, patchedBytes.Length);
                    writePos += patchedBytes.Length;
                    recordReplacements[rec.Hash] = (newOffset, (uint)patchedBytes.Length);
                }
            }

            RetailBundleContainer.WriteNew(outBundlePath, newPayload, codec);
            updatedBundles[(int)bundleIndex] = bundleInfo with { UncompressedSize = (uint)newPayload.Length };
        }

        // Rewrite _.index.bin with updated bundle sizes + repointed file records.
        var updatedFiles = new List<RetailFileRecord>(index.Files.Count);
        foreach (RetailFileRecord f in index.Files)
        {
            if (recordReplacements.TryGetValue(f.Hash, out (uint NewOffset, uint NewSize) rep))
                updatedFiles.Add(f with { Offset = rep.NewOffset, Size = rep.NewSize });
            else
                updatedFiles.Add(f);
        }

        byte[] newIndexPayload = RetailBundleIndex.SerializePayload(
            updatedBundles, updatedFiles, index.PathReps, index.PathRepContainerBytes.Span);
        RetailBundleContainer.WriteNew(
            Path.Combine(outDir, RetailBundleReader.IndexFileName), newIndexPayload, codec);

        File.WriteAllText(manifestPath, PatchPlanner.ToManifestJson(plan));
        return new RetailBundleApplyResult(plan, outDir, backupDir, manifestPath, replacementsByBundle.Count);
    }

    /// <summary>
    /// Restores backed-up original `.bundle.bin` files and `_.index.bin` into
    /// <paramref name="restoredDir"/>, verifying every manifest entry's
    /// <c>OriginalHash</c> before and after copying.
    /// </summary>
    public static void Restore(
        string backupDir,
        PatchPlan plan,
        string restoredDir,
        IBundleCodec? codec = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        codec ??= new OodleBundleCodec();
        if (Directory.Exists(restoredDir))
            throw new IOException($"Refusing to overwrite existing output directory: {restoredDir}");

        RetailBundleReader backupReader = RetailBundleReader.Open(backupDir, codec);
        var affectedBundles = new HashSet<uint>();
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            RetailFileRecord rec = backupReader.Find(entry.GamePath)
                ?? throw new InvalidOperationException($"Backup retail index has no '{entry.GamePath}'.");
            byte[] originalBytes = backupReader.ReadFileBytes(rec);
            if (!HashHex(originalBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Backup content for '{entry.GamePath}' does not match manifest OriginalHash.");
            affectedBundles.Add(rec.BundleIndex);
        }

        Directory.CreateDirectory(restoredDir);
        File.Copy(
            Path.Combine(backupDir, RetailBundleReader.IndexFileName),
            Path.Combine(restoredDir, RetailBundleReader.IndexFileName));

        foreach (uint bundleIndex in affectedBundles)
        {
            string relOsPath = backupReader.Index.Bundles[(int)bundleIndex]
                .RelativeBundlePath.Replace('/', Path.DirectorySeparatorChar);
            string srcPath = Path.Combine(backupDir, relOsPath);
            string dstPath = Path.Combine(restoredDir, relOsPath);
            if (!File.Exists(srcPath))
                throw new IOException($"Backup bundle file not found: {srcPath}");
            EnsureParentDirectory(dstPath);
            File.Copy(srcPath, dstPath);
        }

        // Post-restore hash verification.
        RetailBundleReader restoredReader = RetailBundleReader.Open(restoredDir, codec);
        foreach (PlannedPatchEntry entry in plan.BackupEntries)
        {
            byte[] restoredBytes = restoredReader.ReadFileBytes(entry.GamePath);
            if (!HashHex(restoredBytes).Equals(entry.OriginalHash, StringComparison.Ordinal))
                throw new InvalidOperationException($"Restored content mismatch for '{entry.GamePath}'.");
        }
    }

    private static void EnsureParentDirectory(string filePath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    private static string HashHex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
