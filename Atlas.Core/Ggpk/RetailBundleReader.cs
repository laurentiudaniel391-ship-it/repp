namespace Atlas.Core.Ggpk;

/// <summary>
/// Read-only file extractor over a retail unpacked PoE2 `Bundles2\` directory
/// backed by <see cref="RetailBundleIndex"/> and <see cref="RetailBundleContainer"/>.
/// Decompresses only the 256 KiB chunk(s) overlapping each requested file slice.
/// </summary>
public sealed class RetailBundleReader
{
    public const string IndexFileName = "_.index.bin";

    private readonly string _bundlesDir;
    private readonly RetailBundleIndex _index;
    private readonly IBundleCodec _codec;

    public RetailBundleReader(string bundlesDir, RetailBundleIndex index, IBundleCodec? codec = null)
    {
        _bundlesDir = bundlesDir ?? throw new ArgumentNullException(nameof(bundlesDir));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _codec = codec ?? new OodleBundleCodec();
    }

    public string BundlesDirectory => _bundlesDir;
    public RetailBundleIndex Index => _index;
    public IBundleCodec Codec => _codec;

    /// <summary>Opens `Bundles2\_.index.bin` under <paramref name="bundlesDir"/>.</summary>
    public static RetailBundleReader Open(string bundlesDir, IBundleCodec? codec = null)
    {
        string indexPath = Path.Combine(bundlesDir, IndexFileName);
        if (!File.Exists(indexPath))
            throw new IOException($"Retail bundle index not found: {indexPath}");
        RetailBundleIndex index = RetailBundleIndex.Read(indexPath, codec);
        return new RetailBundleReader(bundlesDir, index, codec);
    }

    public RetailFileRecord? Find(string virtualPath) => _index.FindByPath(virtualPath, _codec);

    public string ResolveBundlePath(uint bundleIndex)
    {
        if (bundleIndex >= _index.Bundles.Count)
            throw new InvalidDataException($"File record references missing bundle index {bundleIndex}.");
        string rel = _index.Bundles[(int)bundleIndex].RelativeBundlePath.Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(_bundlesDir, rel);
    }

    public byte[] ReadFileBytes(string virtualPath)
    {
        RetailFileRecord record = Find(virtualPath)
            ?? throw new InvalidOperationException($"File '{virtualPath}' is not present in the retail bundle index.");
        return ReadFileBytes(record);
    }

    public byte[] ReadFileBytes(RetailFileRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Size == 0)
            return Array.Empty<byte>();
        string bundlePath = ResolveBundlePath(record.BundleIndex);
        if (!File.Exists(bundlePath))
            throw new IOException($"Retail bundle file not found: {bundlePath}");
        return RetailBundleContainer.DecompressRange(bundlePath, record.Offset, (int)record.Size, _codec);
    }
}
