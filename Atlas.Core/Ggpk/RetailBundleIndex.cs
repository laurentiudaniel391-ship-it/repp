using System.Text;

namespace Atlas.Core.Ggpk;

/// <summary>One bundle declared in a retail PoE2 `Bundles2/_.index.bin`.</summary>
public sealed record RetailBundleEntry(string Name, uint UncompressedSize)
{
    /// <summary>Relative path under `Bundles2/` including the `.bundle.bin` suffix.</summary>
    public string RelativeBundlePath => Name + ".bundle.bin";
}

/// <summary>One file record in a retail PoE2 `Bundles2/_.index.bin`.</summary>
public sealed record RetailFileRecord(ulong Hash, uint BundleIndex, uint Offset, uint Size);

/// <summary>One path-rep directory slice inside the nested `path_rep` bundle of `_.index.bin`.</summary>
public sealed record RetailPathRepEntry(ulong Hash, uint PayloadOffset, uint PayloadSize, uint PayloadRecursiveSize);

/// <summary>
/// Parser, path-dictionary expander, and serializer for retail PoE2
/// `Bundles2/_.index.bin` (uncompressed payload inside a <see cref="RetailBundleContainer"/>).
/// </summary>
public sealed class RetailBundleIndex
{
    private readonly Dictionary<ulong, RetailFileRecord> _filesByHash;
    private readonly byte[] _pathRepContainerBytes;
    private IReadOnlyList<string>? _allPaths;

    private RetailBundleIndex(
        IReadOnlyList<RetailBundleEntry> bundles,
        IReadOnlyList<RetailFileRecord> files,
        IReadOnlyList<RetailPathRepEntry> pathReps,
        byte[] pathRepContainerBytes)
    {
        Bundles = bundles;
        Files = files;
        PathReps = pathReps;
        _pathRepContainerBytes = pathRepContainerBytes;
        _filesByHash = new Dictionary<ulong, RetailFileRecord>(files.Count);
        foreach (RetailFileRecord f in files)
            _filesByHash[f.Hash] = f;
    }

    public IReadOnlyList<RetailBundleEntry> Bundles { get; }
    public IReadOnlyList<RetailFileRecord> Files { get; }
    public IReadOnlyList<RetailPathRepEntry> PathReps { get; }
    public ReadOnlyMemory<byte> PathRepContainerBytes => _pathRepContainerBytes;

    /// <summary>Reads and decompresses a retail `_.index.bin` file from disk.</summary>
    public static RetailBundleIndex Read(string indexPath, IBundleCodec? codec = null)
    {
        byte[] uncompressed = RetailBundleContainer.DecompressAll(indexPath, codec);
        return ParsePayload(uncompressed);
    }

    /// <summary>Parses the already-decompressed `_.index.bin` payload bytes.</summary>
    public static RetailBundleIndex ParsePayload(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using var ms = new MemoryStream(payload, writable: false);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
        try
        {
            uint bundleCount = r.ReadUInt32();
            var bundles = new List<RetailBundleEntry>((int)bundleCount);
            for (uint i = 0; i < bundleCount; i++)
            {
                int nameLen = checked((int)r.ReadUInt32());
                byte[] nameBytes = r.ReadBytes(nameLen);
                if (nameBytes.Length != nameLen)
                    throw new InvalidDataException("Truncated bundle name in retail index.");
                string name = Encoding.UTF8.GetString(nameBytes);
                uint uncompSize = r.ReadUInt32();
                bundles.Add(new RetailBundleEntry(name, uncompSize));
            }

            uint fileCount = r.ReadUInt32();
            var files = new List<RetailFileRecord>((int)fileCount);
            for (uint i = 0; i < fileCount; i++)
            {
                ulong hash = r.ReadUInt64();
                uint bundleIdx = r.ReadUInt32();
                uint offset = r.ReadUInt32();
                uint size = r.ReadUInt32();
                files.Add(new RetailFileRecord(hash, bundleIdx, offset, size));
            }

            uint pathRepCount = r.ReadUInt32();
            var pathReps = new List<RetailPathRepEntry>((int)pathRepCount);
            for (uint i = 0; i < pathRepCount; i++)
            {
                ulong hash = r.ReadUInt64();
                uint offset = r.ReadUInt32();
                uint size = r.ReadUInt32();
                uint recSize = r.ReadUInt32();
                pathReps.Add(new RetailPathRepEntry(hash, offset, size, recSize));
            }

            int remaining = (int)(payload.Length - ms.Position);
            byte[] pathRepContainer = new byte[remaining];
            if (remaining > 0)
                Buffer.BlockCopy(payload, (int)ms.Position, pathRepContainer, 0, remaining);

            return new RetailBundleIndex(bundles, files, pathReps, pathRepContainer);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated retail _.index.bin payload.", ex);
        }
    }

    /// <summary>Looks up a file record by its 64-bit path hash.</summary>
    public RetailFileRecord? FindByHash(ulong hash) =>
        _filesByHash.TryGetValue(hash, out RetailFileRecord? rec) ? rec : null;

    /// <summary>
    /// Looks up a file record by virtual path (case-insensitive, forward-slash
    /// normalized). Retail PoE2 uses MurmurHash64A (seed 0x1337B33F); falls back
    /// to FNV-1a 64-bit for alternate index variants. O(1) without expanding path_rep.
    /// </summary>
    public RetailFileRecord? FindByPath(string virtualPath, IBundleCodec? codec = null)
    {
        string norm = NormalizePath(virtualPath);
        ulong murmur = ComputeMurmurHash64A(norm);
        if (_filesByHash.TryGetValue(murmur, out RetailFileRecord? hit))
            return hit;
        ulong fnv = ComputeFnv1a64(norm);
        if (_filesByHash.TryGetValue(fnv, out hit))
            return hit;
        return null;
    }

    /// <summary>
    /// Expands all unique virtual file paths present in the index from the nested
    /// `path_rep` container. Cached after the first call.
    /// </summary>
    public IReadOnlyList<string> GetAllPaths(IBundleCodec? codec = null)
    {
        EnsurePathsExpanded(codec);
        return _allPaths!;
    }

    /// <summary>
    /// Streams expanded virtual paths matching <paramref name="predicate"/> directly
    /// from the nested `path_rep` container without retaining all 5M+ strings in memory.
    /// Only paths whose hash resolves to a file record are returned.
    /// </summary>
    public IReadOnlyList<(string Path, RetailFileRecord Record)> FindPaths(
        Func<string, bool> predicate, IBundleCodec? codec = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var results = new List<(string, RetailFileRecord)>();
        var seen = new HashSet<ulong>();
        if (_pathRepContainerBytes.Length == 0 || PathReps.Count == 0)
            return results;

        byte[] pathRepData = RetailBundleContainer.DecompressAll(_pathRepContainerBytes, "path_rep", codec);
        var bases = new List<string>(64);
        var sliceOut = new List<string>(64);
        foreach (RetailPathRepEntry entry in PathReps)
        {
            if ((long)entry.PayloadOffset + entry.PayloadSize > pathRepData.Length)
                throw new InvalidDataException(
                    $"path_rep slice [{entry.PayloadOffset}, {entry.PayloadOffset + entry.PayloadSize}) exceeds {pathRepData.Length}.");
            sliceOut.Clear();
            ExpandPathRepSlice(pathRepData, (int)entry.PayloadOffset, (int)entry.PayloadSize, bases, sliceOut);
            foreach (string raw in sliceOut)
            {
                if (!predicate(raw))
                    continue;
                string norm = NormalizePath(raw);
                RetailFileRecord? rec = FindByPath(norm, codec);
                if (rec is not null && seen.Add(rec.Hash))
                    results.Add((norm, rec));
            }
        }
        return results;
    }

    /// <summary>
    /// Returns all files belonging to <paramref name="bundleIndex"/> ordered by offset.
    /// </summary>
    public IReadOnlyList<RetailFileRecord> FilesInBundle(uint bundleIndex)
    {
        var list = new List<RetailFileRecord>();
        foreach (RetailFileRecord f in Files)
        {
            if (f.BundleIndex == bundleIndex)
                list.Add(f);
        }
        list.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        return list;
    }

    /// <summary>
    /// Serializes a retail index payload (bundles + files + pathReps + nested
    /// pathRep container) back to uncompressed bytes.
    /// </summary>
    public static byte[] SerializePayload(
        IReadOnlyList<RetailBundleEntry> bundles,
        IReadOnlyList<RetailFileRecord> files,
        IReadOnlyList<RetailPathRepEntry> pathReps,
        ReadOnlySpan<byte> pathRepContainerBytes)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        w.Write((uint)bundles.Count);
        foreach (RetailBundleEntry b in bundles)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(b.Name);
            w.Write((uint)nameBytes.Length);
            w.Write(nameBytes);
            w.Write(b.UncompressedSize);
        }

        w.Write((uint)files.Count);
        foreach (RetailFileRecord f in files)
        {
            w.Write(f.Hash);
            w.Write(f.BundleIndex);
            w.Write(f.Offset);
            w.Write(f.Size);
        }

        w.Write((uint)pathReps.Count);
        foreach (RetailPathRepEntry pr in pathReps)
        {
            w.Write(pr.Hash);
            w.Write(pr.PayloadOffset);
            w.Write(pr.PayloadSize);
            w.Write(pr.PayloadRecursiveSize);
        }

        w.Write(pathRepContainerBytes);
        w.Flush();
        return ms.ToArray();
    }

    private void EnsurePathsExpanded(IBundleCodec? codec)
    {
        if (_allPaths is not null)
            return;

        var paths = new List<string>(Files.Count);
        var seen = new HashSet<ulong>(Files.Count);

        if (_pathRepContainerBytes.Length > 0 && PathReps.Count > 0)
        {
            byte[] pathRepData = RetailBundleContainer.DecompressAll(_pathRepContainerBytes, "path_rep", codec);
            var bases = new List<string>(64);
            var sliceOut = new List<string>(64);
            foreach (RetailPathRepEntry entry in PathReps)
            {
                if ((long)entry.PayloadOffset + entry.PayloadSize > pathRepData.Length)
                    throw new InvalidDataException(
                        $"path_rep slice [{entry.PayloadOffset}, {entry.PayloadOffset + entry.PayloadSize}) exceeds {pathRepData.Length}.");
                sliceOut.Clear();
                ExpandPathRepSlice(pathRepData, (int)entry.PayloadOffset, (int)entry.PayloadSize, bases, sliceOut);
                foreach (string raw in sliceOut)
                {
                    string norm = NormalizePath(raw);
                    RetailFileRecord? rec = FindByPath(norm, codec);
                    if (rec is not null && seen.Add(rec.Hash))
                        paths.Add(norm);
                }
            }
        }

        _allPaths = paths;
    }

    /// <summary>
    /// Decodes one `path_rep` slice into full virtual file paths.
    /// Format: repeated u32 cmd; cmd==0 toggles baseMode (clearing bases on entry
    /// to baseMode); cmd>0 reads a NUL-terminated UTF-8 string, prepending
    /// bases[cmd-1] when present, then appends to bases (if baseMode) or emits
    /// as a file path (if not baseMode).
    /// </summary>
    public static void ExpandPathRepSlice(
        byte[] data, int offset, int size, List<string> bases, List<string> output)
    {
        bases.Clear();
        bool baseMode = false;
        int pos = offset;
        int end = offset + size;

        while (pos + 4 <= end)
        {
            uint cmd = (uint)(data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24));
            pos += 4;
            if (cmd == 0)
            {
                baseMode = !baseMode;
                if (baseMode)
                    bases.Clear();
                continue;
            }

            int nul = Array.IndexOf<byte>(data, 0, pos, end - pos);
            if (nul < 0)
                throw new InvalidDataException("Unterminated string in path_rep slice.");
            string seg = Encoding.UTF8.GetString(data, pos, nul - pos);
            pos = nul + 1;

            int idx = (int)cmd - 1;
            if ((uint)idx < (uint)bases.Count)
                seg = bases[idx] + seg;

            if (baseMode)
                bases.Add(seg);
            else
                output.Add(seg);
        }
    }

    /// <summary>Normalizes a virtual path to lowercase forward-slash form.</summary>
    public static string NormalizePath(string virtualPath) =>
        virtualPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>
    /// FNV-1a 64-bit hash over UTF-8 bytes of a normalized path with PoE's
    /// trailing `++` suffix (used by PoE 1 3.12+ and PoE 2 Bundles2 indexes).
    /// </summary>
    public static ulong ComputeFnv1a64(string normalizedPath)
    {
        const ulong offsetBasis = 0xCBF29CE484222325UL;
        const ulong prime = 0x100000001B3UL;
        ulong h = offsetBasis;
        byte[] bytes = Encoding.UTF8.GetBytes(normalizedPath);
        for (int i = 0; i < bytes.Length; i++)
        {
            h ^= bytes[i];
            h *= prime;
        }
        // PoE appends "++" before finalizing the FNV-1a hash in modern indexes.
        h ^= (byte)'+'; h *= prime;
        h ^= (byte)'+'; h *= prime;
        return h;
    }

    /// <summary>MurmurHash64A (seed 0x1337B33F, PoE 3.12–3.21 era) fallback.</summary>
    public static ulong ComputeMurmurHash64A(string normalizedPath, ulong seed = 0x1337B33FUL)
    {
        const ulong m = 0xC6A4A7935BD1E995UL;
        const int r = 47;
        byte[] data = Encoding.UTF8.GetBytes(normalizedPath);
        int len = data.Length;
        ulong h = seed ^ ((ulong)len * m);
        int i = 0;
        while (i + 8 <= len)
        {
            ulong k = BitConverter.ToUInt64(data, i);
            k *= m;
            k ^= k >> r;
            k *= m;
            h ^= k;
            h *= m;
            i += 8;
        }
        int rem = len - i;
        for (int b = rem - 1; b >= 0; b--)
            h ^= (ulong)data[i + b] << (b * 8);
        if (rem > 0)
            h *= m;
        h ^= h >> r;
        h *= m;
        h ^= h >> r;
        return h;
    }
}
