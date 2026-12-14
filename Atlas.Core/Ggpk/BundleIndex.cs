using System.Security.Cryptography;
using System.Text;

namespace Atlas.Core.Ggpk;

/// <summary>One bundle declared in a Bundles2 index.</summary>
public sealed record BundleInfo(string Path, long Offset, uint Size, string Sha256Hex);

/// <summary>One file record in a Bundles2 index (located by name hash).</summary>
public sealed record BundleFileInfo(
    ulong NameHash,
    uint BundleIndex,
    uint OffsetInBundle,
    uint Size,
    uint DecompressedSize = 0)
{
    /// <summary>Uncompressed payload size (0 in legacy records means same as Size).</summary>
    public uint EffectiveDecompressedSize => DecompressedSize == 0 ? Size : DecompressedSize;
}

/// <summary>
/// Read-only Bundles2 `_.index.bin` reader. Fixture layout (little-endian):
/// u32 bundleCount, per bundle {u32 pathLen, path bytes, u64 offset,
/// u32 size, 32-byte SHA-256}, u32 fileCount, per file {u64 nameHash,
/// u32 bundleIndex, u32 offsetInBundle, u32 size}. Validated by
/// synthetic-fixture round-trip in Atlas.Tests.
/// </summary>
public sealed class BundleIndex
{
    private BundleIndex(IReadOnlyList<BundleInfo> bundles, IReadOnlyList<BundleFileInfo> files)
    {
        Bundles = bundles;
        Files = files;
    }

    public IReadOnlyList<BundleInfo> Bundles { get; }
    public IReadOnlyList<BundleFileInfo> Files { get; }

    public static BundleIndex Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            uint bundleCount = reader.ReadUInt32();
            var bundles = new List<BundleInfo>((int)bundleCount);
            for (uint i = 0; i < bundleCount; i++)
            {
                uint pathLen = reader.ReadUInt32();
                byte[] pathBytes = reader.ReadBytes((int)pathLen);
                if (pathBytes.Length != pathLen)
                    throw new InvalidDataException("Truncated bundle path in index.");
                string p = Encoding.UTF8.GetString(pathBytes);
                long offset = reader.ReadInt64();
                uint size = reader.ReadUInt32();
                byte[] hash = reader.ReadBytes(32);
                if (hash.Length != 32)
                    throw new InvalidDataException("Truncated bundle hash in index.");
                bundles.Add(new BundleInfo(p, offset, size, Convert.ToHexString(hash).ToLowerInvariant()));
            }

            uint fileCount = reader.ReadUInt32();
            var files = new List<BundleFileInfo>((int)fileCount);
            for (uint i = 0; i < fileCount; i++)
            {
                ulong hash = reader.ReadUInt64();
                uint bundleIndex = reader.ReadUInt32();
                uint off = reader.ReadUInt32();
                uint size = reader.ReadUInt32();
                uint decompressedSize = reader.ReadUInt32();
                files.Add(new BundleFileInfo(hash, bundleIndex, off, size, decompressedSize));
            }
            return new BundleIndex(bundles, files);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated Bundles2 index.", ex);
        }
    }

    /// <summary>Files belonging to bundle <paramref name="bundleIndex"/>.</summary>
    public IReadOnlyList<BundleFileInfo> FilesInBundle(int bundleIndex)
    {
        var result = new List<BundleFileInfo>();
        foreach (BundleFileInfo f in Files)
        {
            if (f.BundleIndex == bundleIndex)
                result.Add(f);
        }
        return result;
    }

    /// <summary>Finds a file record by virtual path (via the shared name hash).</summary>
    public BundleFileInfo? FindByPath(string virtualPath)
    {
        ulong hash = GgpkFormat.ComputeNameHash(virtualPath);
        foreach (BundleFileInfo f in Files)
        {
            if (f.NameHash == hash)
                return f;
        }
        return null;
    }
}

/// <summary>Fixture writer for synthetic Bundles2 indexes (new file only).</summary>
public static class BundleIndexWriter
{
    public static void BuildNewIndex(
        string path,
        IReadOnlyList<(string Path, long Offset, uint Size, byte[] Sha256)> bundles,
        IReadOnlyList<(string VirtualPath, uint BundleIndex, uint OffsetInBundle, uint Size)> files)
    {
        var hashed = files
            .Select(f => (GgpkFormat.ComputeNameHash(f.VirtualPath), f.BundleIndex, f.OffsetInBundle, f.Size))
            .ToList();
        BuildNewIndexWithHashes(path, bundles, hashed);
    }

    /// <summary>Same as BuildNewIndex but takes precomputed file name hashes (preserves unknown records).</summary>
    public static void BuildNewIndexWithHashes(
        string path,
        IReadOnlyList<(string Path, long Offset, uint Size, byte[] Sha256)> bundles,
        IReadOnlyList<(ulong NameHash, uint BundleIndex, uint OffsetInBundle, uint Size)> files)
    {
        if (File.Exists(path))
            throw new IOException($"Refusing to overwrite existing file: {path}");

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write((uint)bundles.Count);
        foreach ((string p, long off, uint size, byte[] hash) in bundles)
        {
            byte[] pathBytes = Encoding.UTF8.GetBytes(p);
            writer.Write((uint)pathBytes.Length);
            writer.Write(pathBytes);
            writer.Write(off);
            writer.Write(size);
            if (hash.Length != 32)
                throw new ArgumentException("Bundle hash must be 32 bytes (SHA-256).", nameof(bundles));
            writer.Write(hash);
        }

        writer.Write((uint)files.Count);
        foreach ((ulong hash, uint bi, uint off, uint size) in files)
        {
            writer.Write(hash);
            writer.Write(bi);
            writer.Write(off);
            writer.Write(size);
            writer.Write(size); // decompressed == stored (identity records)
        }
    }

    /// <summary>Writes an index from full file records (preserves decompressed sizes).</summary>
    public static void BuildNewIndexRecords(
        string path,
        IReadOnlyList<(string Path, long Offset, uint Size, byte[] Sha256)> bundles,
        IReadOnlyList<BundleFileInfo> files)
    {
        if (File.Exists(path))
            throw new IOException($"Refusing to overwrite existing file: {path}");

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write((uint)bundles.Count);
        foreach ((string p, long off, uint size, byte[] hash) in bundles)
        {
            byte[] pathBytes = Encoding.UTF8.GetBytes(p);
            writer.Write((uint)pathBytes.Length);
            writer.Write(pathBytes);
            writer.Write(off);
            writer.Write(size);
            if (hash.Length != 32)
                throw new ArgumentException("Bundle hash must be 32 bytes (SHA-256).", nameof(bundles));
            writer.Write(hash);
        }

        writer.Write((uint)files.Count);
        foreach (BundleFileInfo f in files)
        {
            writer.Write(f.NameHash);
            writer.Write(f.BundleIndex);
            writer.Write(f.OffsetInBundle);
            writer.Write(f.Size);
            writer.Write(f.EffectiveDecompressedSize);
        }
    }

    public static byte[] Sha256Of(string utf8Text) => SHA256.HashData(Encoding.UTF8.GetBytes(utf8Text));

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static byte[] Sha256OfBytes(byte[] data) => SHA256.HashData(data);
}
