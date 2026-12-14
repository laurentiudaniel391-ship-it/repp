namespace Atlas.Core.Ggpk;

/// <summary>
/// Reads file payloads out of synthetic bundle files using a
/// <see cref="BundleIndex"/>. Bundle files live directly under the
/// bundles directory, named by <see cref="BundleInfo.Path"/>; each file
/// record's (OffsetInBundle, Size) slices its payload out. (Synthetic
/// container: payloads are stored uncompressed — retail bundles are
/// Oodle-compressed, to be handled once M8 retail validation lands.)
/// </summary>
public sealed class BundlePayloadReader
{
    private readonly string _bundlesDir;
    private readonly BundleIndex _index;
    private readonly IBundleCodec _codec;

    public BundlePayloadReader(string bundlesDir, BundleIndex index, IBundleCodec? codec = null)
    {
        _bundlesDir = bundlesDir ?? throw new ArgumentNullException(nameof(bundlesDir));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _codec = codec ?? new IdentityBundleCodec();
    }

    public BundleIndex Index => _index;

    public BundleFileInfo? Find(string virtualPath) => _index.FindByPath(virtualPath);

    public byte[] ReadFileBytes(string virtualPath)
    {
        BundleFileInfo record = Find(virtualPath)
            ?? throw new InvalidOperationException($"File '{virtualPath}' is not present in the bundle index.");
        return ReadFileBytes(record);
    }

    public byte[] ReadFileBytes(BundleFileInfo record)
    {
        if (record.BundleIndex >= _index.Bundles.Count)
            throw new InvalidDataException($"File record references missing bundle {record.BundleIndex}.");

        string bundlePath = Path.Combine(_bundlesDir, _index.Bundles[(int)record.BundleIndex].Path);
        if (!File.Exists(bundlePath))
            throw new IOException($"Bundle file not found: {bundlePath}");

        using var stream = new FileStream(bundlePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if ((long)record.OffsetInBundle + record.Size > stream.Length)
            throw new InvalidDataException(
                $"File record slice [{record.OffsetInBundle}, {record.OffsetInBundle + record.Size}) exceeds bundle '{bundlePath}' ({stream.Length} bytes).");

        stream.Seek(record.OffsetInBundle, SeekOrigin.Begin);
        byte[] stored = new byte[record.Size];
        int read = 0;
        while (read < stored.Length)
        {
            int n = stream.Read(stored, read, stored.Length - read);
            if (n == 0)
                throw new InvalidDataException("Unexpected EOF inside bundle file.");
            read += n;
        }
        return _codec.Decompress(stored, (int)record.EffectiveDecompressedSize);
    }
}

/// <summary>Fixture writer for synthetic (uncompressed) bundle files.</summary>
public static class BundleWriter
{
    /// <summary>
    /// Writes payloads concatenated in order, assigning offsets
    /// cumulatively. Returns the file records to embed in a new index.
    /// Refuses to overwrite an existing bundle file.
    /// </summary>
    public static IReadOnlyList<BundleFileInfo> BuildNewBundleFile(
        string path, uint bundleIndex, IReadOnlyList<(string VirtualPath, byte[] Data)> payloads, IBundleCodec? codec = null)
    {
        if (File.Exists(path))
            throw new IOException($"Refusing to overwrite existing file: {path}");
        codec ??= new IdentityBundleCodec();

        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var records = new List<BundleFileInfo>();
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            foreach ((string virtualPath, byte[] data) in payloads)
            {
                byte[] stored = codec.Compress(data);
                records.Add(new BundleFileInfo(
                    GgpkFormat.ComputeNameHash(virtualPath),
                    bundleIndex,
                    (uint)stream.Position,
                    (uint)stored.Length,
                    (uint)data.Length));
                stream.Write(stored);
            }
        }
        return records;
    }
}
