namespace Atlas.Core.Ggpk;

/// <summary>
/// Header of a retail PoE2 bundle container (`.bundle.bin` files and
/// `Bundles2/_.index.bin` share this layout, validated in M8):
///   0x00 u32 uncompressedSize   (total decompressed byte length)
///   0x04 u32 payloadBytes       (total compressed payload bytes)
///   0x08 u32 headPayloadSize    (48 + 4 * chunkCount = headerSize - 12)
///   0x0C u32 encoderType        (Oodle compressor enum: 8=Kraken, 9=Mermaid, 12=Hydra, 13=Leviathan)
///   0x10 u32 version            (= 1 in all retail samples)
///   0x14 u64 uncompressedSize64 (repeat of uncompressedSize)
///   0x1C u64 payloadBytes64     (repeat of payloadBytes)
///   0x24 u32 chunkCount         (ceil(uncompressedSize / chunkSize))
///   0x28 u32 chunkSize          (262144 = 256 KiB in all retail samples)
///   0x2C u32 reserved[4]        (zero in samples)
///   0x3C u32 chunkSizes[chunkCount]  (compressed chunk lengths summing to payloadBytes)
/// Payload follows: <c>chunkCount</c> independently Oodle-compressed chunks
/// (each decompressing to <c>chunkSize</c> bytes, except the last chunk).
/// </summary>
public sealed record RetailBundleHeader(
    uint HashLo,
    uint PayloadBytes,
    uint CountA,
    uint CountB,
    uint Version,
    uint DirectoryCount,
    uint ReservedHashTableSize,
    IReadOnlyList<uint> DirectorySizes,
    long HeaderSize)
{
    /// <summary>Total uncompressed payload size in bytes (field at 0x00 / 0x14).</summary>
    public uint UncompressedSize => HashLo;

    /// <summary>Header size minus the 12-byte outer prefix (48 + 4 * ChunkCount).</summary>
    public uint HeadPayloadSize => CountA;

    /// <summary>Oodle compressor enum (8=Kraken, 9=Mermaid, 11=Selkie, 12=Hydra, 13=Leviathan).</summary>
    public uint EncoderType => CountB;

    /// <summary>Number of compressed chunks (ceil(UncompressedSize / ChunkSize)).</summary>
    public uint ChunkCount => DirectoryCount;

    /// <summary>Uncompressed size of each full chunk (typically 262,144 bytes).</summary>
    public uint ChunkSize => ReservedHashTableSize;

    /// <summary>Compressed byte size of each chunk.</summary>
    public IReadOnlyList<uint> ChunkSizes => DirectorySizes;

    /// <summary>Expected uncompressed length of chunk <paramref name="chunkIndex"/>.</summary>
    public int GetChunkUncompressedSize(int chunkIndex)
    {
        if ((uint)chunkIndex >= ChunkCount)
            throw new ArgumentOutOfRangeException(nameof(chunkIndex));
        long start = (long)chunkIndex * ChunkSize;
        long remaining = (long)UncompressedSize - start;
        return (int)Math.Min(ChunkSize, Math.Max(0, remaining));
    }
}

/// <summary>One compressed chunk inside a retail bundle container payload.</summary>
public sealed record RetailDirectoryChunk(int Index, long Offset, int Size);

/// <summary>
/// Parser, chunk decompressor, and writer for the retail PoE2 bundle container
/// (`.bundle.bin` and `Bundles2/_.index.bin`).
/// </summary>
public static class RetailBundleContainer
{
    public const int HeaderFixedSize = 60;
    public const uint DefaultChunkSize = OodleLzDecoder.LargeBlockSize;
    public const uint DefaultEncoderType = 8; // Kraken (compatible with 0xCC 0x06 raw blocks)

    public static (RetailBundleHeader Header, IReadOnlyList<RetailDirectoryChunk> Directories) Parse(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Parse(stream, path);
    }

    public static (RetailBundleHeader Header, IReadOnlyList<RetailDirectoryChunk> Directories) Parse(
        byte[] data, string label = "<memory>")
    {
        ArgumentNullException.ThrowIfNull(data);
        using var ms = new MemoryStream(data, writable: false);
        return Parse(ms, label);
    }

    public static (RetailBundleHeader Header, IReadOnlyList<RetailDirectoryChunk> Directories) Parse(
        Stream stream, string label = "<stream>")
    {
        ArgumentNullException.ThrowIfNull(stream);
        long startPos = stream.Position;
        long available = stream.Length - startPos;
        if (available < HeaderFixedSize)
            throw new InvalidDataException($"File too small to be a retail bundle container: {label}");

        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        uint uncompressedSize = reader.ReadUInt32();
        uint payloadBytes = reader.ReadUInt32();
        uint headPayloadSize = reader.ReadUInt32();
        uint encoderType = reader.ReadUInt32();
        uint version = reader.ReadUInt32();
        _ = reader.ReadUInt64(); // uncompressedSize repeat
        _ = reader.ReadUInt64(); // payloadBytes repeat
        uint chunkCount = reader.ReadUInt32();
        uint chunkSize = reader.ReadUInt32();
        _ = reader.ReadUInt32();
        _ = reader.ReadUInt32();
        _ = reader.ReadUInt32();
        _ = reader.ReadUInt32();

        long headerSize = HeaderFixedSize + 4L * chunkCount;
        if (headerSize > available)
            throw new InvalidDataException(
                $"Retail bundle header ({headerSize} bytes) exceeds stream size ({available}) in {label}.");

        var sizes = new List<uint>((int)chunkCount);
        long sum = 0;
        for (uint i = 0; i < chunkCount; i++)
        {
            uint s = reader.ReadUInt32();
            sizes.Add(s);
            sum += s;
        }
        if (sum != payloadBytes)
            throw new InvalidDataException(
                $"Retail bundle chunk sizes sum to {sum}, but header payloadBytes is {payloadBytes} in {label}.");
        if (headerSize + payloadBytes > available)
            throw new InvalidDataException(
                $"Retail bundle truncated: header {headerSize} + payload {payloadBytes} > available {available} in {label}.");
        if (startPos == 0 && headerSize + payloadBytes != available)
            throw new InvalidDataException(
                $"Retail bundle size mismatch: header {headerSize} + payload {payloadBytes} != file {available} in {label}.");

        var header = new RetailBundleHeader(
            uncompressedSize, payloadBytes, headPayloadSize, encoderType, version, chunkCount, chunkSize, sizes, headerSize);

        var chunks = new List<RetailDirectoryChunk>((int)chunkCount);
        long offset = startPos + headerSize;
        for (int i = 0; i < sizes.Count; i++)
        {
            chunks.Add(new RetailDirectoryChunk(i, offset, (int)sizes[i]));
            offset += sizes[i];
        }
        return (header, chunks);
    }

    /// <summary>Decompresses a single chunk from an already-open retail container stream.</summary>
    public static byte[] DecompressChunk(
        Stream stream, RetailBundleHeader header, RetailDirectoryChunk chunk, IBundleCodec? codec = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(chunk);
        codec ??= new OodleBundleCodec();

        int expected = header.GetChunkUncompressedSize(chunk.Index);
        byte[] compressed = new byte[chunk.Size];
        stream.Seek(chunk.Offset, SeekOrigin.Begin);
        stream.ReadExactly(compressed);
        return codec.Decompress(compressed, expected);
    }

    /// <summary>Decompresses the entire payload of a retail container file.</summary>
    public static byte[] DecompressAll(string path, IBundleCodec? codec = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return DecompressAll(stream, path, codec);
    }

    /// <summary>Decompresses the entire payload of an in-memory retail container (e.g. nested path_rep).</summary>
    public static byte[] DecompressAll(byte[] containerBytes, string label = "<memory>", IBundleCodec? codec = null)
    {
        using var ms = new MemoryStream(containerBytes, writable: false);
        return DecompressAll(ms, label, codec);
    }

    /// <summary>Decompresses the entire payload of a retail container stream from its current position.</summary>
    public static byte[] DecompressAll(Stream stream, string label = "<stream>", IBundleCodec? codec = null)
    {
        codec ??= new OodleBundleCodec();
        (RetailBundleHeader header, IReadOnlyList<RetailDirectoryChunk> chunks) = Parse(stream, label);
        byte[] output = new byte[header.UncompressedSize];
        int outPos = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            byte[] decoded = DecompressChunk(stream, header, chunks[i], codec);
            Buffer.BlockCopy(decoded, 0, output, outPos, decoded.Length);
            outPos += decoded.Length;
        }
        return output;
    }

    /// <summary>
    /// Decompresses only the chunks overlapping <c>[offset, offset + length)</c>
    /// from a retail bundle file and returns the exact slice.
    /// </summary>
    public static byte[] DecompressRange(string path, long offset, int length, IBundleCodec? codec = null)
    {
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        if (length == 0)
            return Array.Empty<byte>();

        codec ??= new OodleBundleCodec();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        (RetailBundleHeader header, IReadOnlyList<RetailDirectoryChunk> chunks) = Parse(stream, path);
        if (offset + length > header.UncompressedSize)
            throw new InvalidDataException(
                $"Requested range [{offset}, {offset + length}) exceeds uncompressed size {header.UncompressedSize} of '{path}'.");

        int chunkSize = (int)header.ChunkSize;
        int firstChunk = (int)(offset / chunkSize);
        int lastChunk = (int)((offset + length - 1) / chunkSize);

        byte[] result = new byte[length];
        int written = 0;
        for (int ci = firstChunk; ci <= lastChunk; ci++)
        {
            byte[] decoded = DecompressChunk(stream, header, chunks[ci], codec);
            long chunkStart = (long)ci * chunkSize;
            int sliceStart = (int)Math.Max(0, offset - chunkStart);
            int take = Math.Min(decoded.Length - sliceStart, length - written);
            Buffer.BlockCopy(decoded, sliceStart, result, written, take);
            written += take;
        }
        return result;
    }

    /// <summary>
    /// Serializes <paramref name="uncompressedPayload"/> into a valid retail bundle
    /// container byte array using <paramref name="codec"/> (defaults to
    /// <see cref="OodleBundleCodec"/> uncompressed 0xCC 0x06 chunks).
    /// </summary>
    public static byte[] SerializeToBytes(
        ReadOnlySpan<byte> uncompressedPayload,
        IBundleCodec? codec = null,
        uint encoderType = DefaultEncoderType,
        uint chunkSize = DefaultChunkSize)
    {
        codec ??= new OodleBundleCodec();
        if (chunkSize == 0)
            throw new ArgumentOutOfRangeException(nameof(chunkSize));

        uint uncompLen = (uint)uncompressedPayload.Length;
        int chunkCount = uncompLen == 0 ? 0 : (int)((uncompLen + chunkSize - 1) / chunkSize);
        var encodedChunks = new List<byte[]>(chunkCount);
        long payloadBytes = 0;
        for (int i = 0; i < chunkCount; i++)
        {
            int off = (int)((long)i * chunkSize);
            int len = (int)Math.Min(chunkSize, uncompLen - off);
            byte[] encoded = codec.Compress(uncompressedPayload.Slice(off, len));
            encodedChunks.Add(encoded);
            payloadBytes += encoded.Length;
        }

        uint headPayloadSize = (uint)(48 + 4 * chunkCount);
        using var ms = new MemoryStream((int)(HeaderFixedSize + 4L * chunkCount + payloadBytes));
        using var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(uncompLen);
        w.Write((uint)payloadBytes);
        w.Write(headPayloadSize);
        w.Write(encoderType);
        w.Write(1u); // version
        w.Write((ulong)uncompLen);
        w.Write((ulong)payloadBytes);
        w.Write((uint)chunkCount);
        w.Write(chunkSize);
        w.Write(0u); w.Write(0u); w.Write(0u); w.Write(0u);
        foreach (byte[] chunk in encodedChunks)
            w.Write((uint)chunk.Length);
        foreach (byte[] chunk in encodedChunks)
            w.Write(chunk);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>Writes a retail bundle container to <paramref name="path"/> (refuses to overwrite existing files).</summary>
    public static void WriteNew(
        string path,
        ReadOnlySpan<byte> uncompressedPayload,
        IBundleCodec? codec = null,
        uint encoderType = DefaultEncoderType,
        uint chunkSize = DefaultChunkSize)
    {
        if (File.Exists(path))
            throw new IOException($"Refusing to overwrite existing file: {path}");
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        byte[] bytes = SerializeToBytes(uncompressedPayload, codec, encoderType, chunkSize);
        File.WriteAllBytes(path, bytes);
    }
}
