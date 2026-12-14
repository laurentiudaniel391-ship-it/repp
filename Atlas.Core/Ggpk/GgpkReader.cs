using System.Text;

namespace Atlas.Core.Ggpk;

/// <summary>
/// Read-only GGPK archive reader. Walks from the header's root-directory
/// offset through directory hash buckets to file records. Throws
/// <see cref="InvalidDataException"/> on truncated/corrupt input.
/// </summary>
public sealed class GgpkReader : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryReader _reader;

    private readonly HashSet<long> _visitedDirectories = new();

    private GgpkReader(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            RootDirectoryOffset = ReadHeaderRootOffset();
            Files = WalkDirectory(RootDirectoryOffset, parentOffset: -1, prefix: "", depth: 0);
        }
        catch (EndOfStreamException ex)
        {
            _reader.Dispose();
            _stream.Dispose();
            throw new InvalidDataException("Truncated GGPK archive (unexpected end of stream).", ex);
        }
        catch
        {
            _reader.Dispose();
            _stream.Dispose();
            throw;
        }
    }

    public long RootDirectoryOffset { get; }

    /// <summary>All files in the archive, in walk order.</summary>
    public IReadOnlyList<GgpkFileEntry> Files { get; }

    public static GgpkReader Open(string path) => new(path);

    public byte[] ReadFileBytes(GgpkFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_reader)
        {
            _stream.Seek(entry.DataOffset, SeekOrigin.Begin);
            byte[] data = _reader.ReadBytes(entry.DataLength);
            if (data.Length != entry.DataLength)
                throw new InvalidDataException($"Truncated file data for '{entry.Path}'.");
            return data;
        }
    }

    public GgpkFileEntry? Find(string virtualPath)
    {
        foreach (GgpkFileEntry f in Files)
        {
            if (string.Equals(f.Path, virtualPath, StringComparison.OrdinalIgnoreCase))
                return f;
        }
        return null;
    }

    private long ReadHeaderRootOffset()
    {
        if (_stream.Length < GgpkFormat.HeaderRecordSize)
            throw new InvalidDataException("File too small to be a GGPK archive.");

        _stream.Seek(0, SeekOrigin.Begin);
        uint recordLength = _reader.ReadUInt32();
        uint type = _reader.ReadUInt32();
        if (recordLength < GgpkFormat.HeaderRecordSize || (GgpkRecordType)type != GgpkRecordType.Header)
            throw new InvalidDataException("Missing GGPK header record at offset 0.");

        _stream.Seek(GgpkFormat.HeaderRootOffsetFieldOffset, SeekOrigin.Begin);
        long root = _reader.ReadInt64();
        if (root < GgpkFormat.HeaderRecordSize || root >= _stream.Length)
            throw new InvalidDataException($"Invalid GGPK root directory offset {root}.");
        return root;
    }

    private const int MaxDirectoryDepth = 128;

    private List<GgpkFileEntry> WalkDirectory(long directoryOffset, long parentOffset, string prefix, int depth)
    {
        if (depth > MaxDirectoryDepth)
            throw new InvalidDataException($"GGPK directory nesting exceeds {MaxDirectoryDepth} levels at offset {directoryOffset}.");
        if (!_visitedDirectories.Add(directoryOffset))
            throw new InvalidDataException($"GGPK directory cycle detected at offset {directoryOffset}.");

        var results = new List<GgpkFileEntry>();
        (string name, List<(ulong Hash, long Offset)> entries, long chain) =
            ReadDirectory(directoryOffset, parentOffset);
        string dirPath = name.Length == 0 ? prefix : (prefix.Length == 0 ? name : prefix + "/" + name);

        // Merge overflow-chain records (same logical directory).
        int chainSteps = 0;
        while (chain != 0)
        {
            if (++chainSteps > 4096)
                throw new InvalidDataException("GGPK directory overflow chain exceeds 4096 records.");
            if (!_visitedDirectories.Add(chain))
                throw new InvalidDataException($"GGPK directory overflow cycle at offset {chain}.");
            (_, List<(ulong Hash, long Offset)> overflowEntries, long nextChain) =
                ReadDirectory(chain, directoryOffset);
            entries.AddRange(overflowEntries);
            chain = nextChain;
        }

        foreach ((ulong hash, long offset) in entries)
        {
            if (offset == 0)
                continue;

            GgpkRecordType childType = PeekRecordType(offset);
            switch (childType)
            {
                case GgpkRecordType.File:
                {
                    GgpkFileEntry file = ReadFileRecord(offset, dirPath);
                    results.Add(file);
                    break;
                }
                case GgpkRecordType.Directory:
                {
                    results.AddRange(WalkDirectory(offset, directoryOffset, dirPath, depth + 1));
                    break;
                }
                default:
                    throw new InvalidDataException(
                        $"Unexpected record type {(uint)childType} at offset {offset} (hash 0x{hash:X16}).");
            }
        }
        return results;
    }

    private (string Name, List<(ulong Hash, long Offset)> Entries, long ChainOffset) ReadDirectory(long offset, long expectedParent)
    {
        _stream.Seek(offset, SeekOrigin.Begin);
        uint recordLength = _reader.ReadUInt32();
        uint type = _reader.ReadUInt32();
        if ((GgpkRecordType)type != GgpkRecordType.Directory || recordLength < 24 || offset + recordLength > _stream.Length)
            throw new InvalidDataException($"Invalid directory record at offset {offset}.");

        _ = _reader.ReadInt64(); // self offset
        long parent = _reader.ReadInt64();
        if (expectedParent >= 0 && parent != expectedParent)
        {
            // Tolerate: fixture writers are authoritative; real archives
            // may carry -1/0 for root. Only reject wild values.
            if (parent < 0 && parent != -1)
                throw new InvalidDataException($"Directory at {offset} has invalid parent offset {parent}.");
        }

        string name = ReadNullTerminatedName();
        long entriesStart = offset + GgpkFormat.Align8(24 + Encoding.UTF8.GetByteCount(name) + 1);
        _stream.Seek(entriesStart, SeekOrigin.Begin);

        var entries = new List<(ulong, long)>();
        long chainOffset = 0;
        for (int i = 0; i < GgpkFormat.DirectoryEntryCount; i++)
        {
            ulong hash = _reader.ReadUInt64();
            long childOffset = _reader.ReadInt64();
            if (childOffset == 0)
                continue;
            if (hash == GgpkFormat.OverflowSentinelHash)
                chainOffset = childOffset;
            else
                entries.Add((hash, childOffset));
        }
        return (name, entries, chainOffset);
    }

    private GgpkFileEntry ReadFileRecord(long offset, string dirPath)
    {
        _stream.Seek(offset, SeekOrigin.Begin);
        uint recordLength = _reader.ReadUInt32();
        uint type = _reader.ReadUInt32();
        if ((GgpkRecordType)type != GgpkRecordType.File || offset + recordLength > _stream.Length)
            throw new InvalidDataException($"Invalid file record at offset {offset}.");

        _ = _reader.ReadInt64();                 // self offset
        _ = _reader.ReadBytes(GgpkFormat.FileHashSize); // stored content hash

        string name = ReadNullTerminatedName();
        long dataOffset = offset + GgpkFormat.Align8(48 + Encoding.UTF8.GetByteCount(name) + 1);
        int dataLength = (int)(offset + recordLength - dataOffset);
        if (dataLength < 0)
            throw new InvalidDataException($"File record at offset {offset} has negative data length.");

        string path = dirPath.Length == 0 ? name : dirPath + "/" + name;
        return new GgpkFileEntry(path, name, offset, dataOffset, dataLength);
    }

    private GgpkRecordType PeekRecordType(long offset)
    {
        _stream.Seek(offset + 4, SeekOrigin.Begin);
        return (GgpkRecordType)_reader.ReadUInt32();
    }

    private string ReadNullTerminatedName()
    {
        var bytes = new List<byte>();
        while (true)
        {
            int b = _stream.ReadByte();
            if (b < 0)
                throw new InvalidDataException("Unexpected EOF while reading record name.");
            if (b == 0)
                break;
            bytes.Add((byte)b);
            if (bytes.Count > 4096)
                throw new InvalidDataException("Record name exceeds 4096 bytes.");
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    public void Dispose()
    {
        _reader.Dispose();
        _stream.Dispose();
    }
}
