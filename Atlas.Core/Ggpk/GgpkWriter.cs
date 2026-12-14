using System.Security.Cryptography;
using System.Text;

namespace Atlas.Core.Ggpk;

/// <summary>Node tree for building synthetic GGPK fixtures.</summary>
public sealed class GgpkNode
{
    public required string Name { get; init; }
    public bool IsDirectory { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public List<GgpkNode> Children { get; } = new();

    public static GgpkNode Dir(string name, params GgpkNode[] children)
    {
        var node = new GgpkNode { Name = name, IsDirectory = true };
        node.Children.AddRange(children);
        return node;
    }

    public static GgpkNode File(string name, string utf8Text) =>
        new() { Name = name, IsDirectory = false, Data = Encoding.UTF8.GetBytes(utf8Text) };
}

/// <summary>
/// Builds a brand-new synthetic GGPK archive (fixture/applier utility).
/// Refuses to overwrite an existing file and never opens a retail
/// archive for writing. Directories with more than 32 children spill
/// into overflow directory records chained from slot 31 with the
/// sentinel hash <see cref="GgpkFormat.OverflowSentinelHash"/>; the
/// reader merges chains transparently. (Synthetic-format extension,
/// pending M8 retail-layout confirmation.)
/// </summary>
public static class GgpkWriter
{
    private sealed record RecordPlan(GgpkNode Node, int Chunk, int Size);

    /// <summary>Chunking: last chunk may use all 32 slots; earlier chunks use 31 + chain slot.</summary>
    private static List<(int Start, int Take, bool HasChain)> ChunkChildren(int count)
    {
        var chunks = new List<(int, int, bool)>();
        int start = 0;
        int remaining = count;
        while (true)
        {
            if (remaining <= GgpkFormat.DirectoryEntryCount)
            {
                chunks.Add((start, remaining, false));
                break;
            }
            chunks.Add((start, GgpkFormat.DirectoryEntryCount - 1, true));
            start += GgpkFormat.DirectoryEntryCount - 1;
            remaining -= GgpkFormat.DirectoryEntryCount - 1;
        }
        return chunks;
    }

    public static void BuildNewArchive(GgpkNode rootDirectory, string path)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        if (!rootDirectory.IsDirectory)
            throw new ArgumentException("Root node must be a directory.", nameof(rootDirectory));
        if (File.Exists(path))
            throw new IOException($"Refusing to overwrite existing file: {path}");

        var order = new List<GgpkNode>();
        Collect(rootDirectory, order);

        var parents = new Dictionary<GgpkNode, GgpkNode>();
        AssignParents(rootDirectory, null, parents);

        // Emission plans: header handled separately; then pre-order records
        // with overflow chunks immediately after their directory record.
        var plans = new List<RecordPlan>();
        var chunkMap = new Dictionary<GgpkNode, List<(int Start, int Take, bool HasChain)>>();
        foreach (GgpkNode node in order)
        {
            if (node.IsDirectory)
            {
                List<(int Start, int Take, bool HasChain)> chunks = ChunkChildren(node.Children.Count);
                chunkMap[node] = chunks;
                for (int i = 0; i < chunks.Count; i++)
                {
                    string recordName = i == 0 ? node.Name : "";
                    plans.Add(new RecordPlan(node, i, GgpkFormat.DirectoryRecordSize(recordName)));
                }
            }
            else
            {
                plans.Add(new RecordPlan(node, 0, GgpkFormat.FileRecordSize(node.Name, node.Data.Length)));
            }
        }

        var offsets = new Dictionary<(GgpkNode, int), long>();
        long cursor = GgpkFormat.HeaderRecordSize;
        long rootOffset = cursor;
        foreach (RecordPlan plan in plans)
        {
            offsets[(plan.Node, plan.Chunk)] = cursor;
            cursor += plan.Size;
        }

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        // Header record
        writer.Write((uint)GgpkFormat.HeaderRecordSize);
        writer.Write((uint)GgpkRecordType.Header);
        writer.Write(1u);            // version
        writer.Write(0u);            // build id
        writer.Write(rootOffset);
        writer.Write(0L);            // unknown
        stream.Seek(GgpkFormat.HeaderRecordSize, SeekOrigin.Begin);

        foreach (RecordPlan plan in plans)
        {
            long offset = offsets[(plan.Node, plan.Chunk)];
            if (stream.Position != offset)
                stream.Seek(offset, SeekOrigin.Begin);

            if (plan.Node.IsDirectory)
                WriteDirectoryChunk(writer, plan, offsets, parents, chunkMap[plan.Node]);
            else
                WriteFile(writer, plan.Node, offset);
        }
    }

    private static void Collect(GgpkNode node, List<GgpkNode> order)
    {
        order.Add(node);
        foreach (GgpkNode child in node.Children)
            Collect(child, order);
    }

    private static void AssignParents(GgpkNode node, GgpkNode? parent, Dictionary<GgpkNode, GgpkNode> parents)
    {
        if (parent is not null)
            parents[node] = parent;
        foreach (GgpkNode child in node.Children)
            AssignParents(child, node, parents);
    }

    private static void WriteDirectoryChunk(
        BinaryWriter writer,
        RecordPlan plan,
        Dictionary<(GgpkNode, int), long> offsets,
        Dictionary<GgpkNode, GgpkNode> parents,
        List<(int Start, int Take, bool HasChain)> chunks)
    {
        GgpkNode node = plan.Node;
        (int start, int take, bool hasChain) = chunks[plan.Chunk];
        string recordName = plan.Chunk == 0 ? node.Name : "";

        writer.Write((uint)plan.Size);
        writer.Write((uint)GgpkRecordType.Directory);
        writer.Write(offsets[(node, plan.Chunk)]);
        writer.Write(plan.Chunk == 0
            ? (parents.TryGetValue(node, out GgpkNode? p) ? offsets[(p, 0)] : -1L)
            : offsets[(node, 0)]);
        WriteNamePadded(writer, recordName, headerSize: 24);

        int probeLimit = hasChain ? GgpkFormat.DirectoryEntryCount - 1 : GgpkFormat.DirectoryEntryCount;
        var slots = new (ulong Hash, long Offset)[GgpkFormat.DirectoryEntryCount];
        for (int i = start; i < start + take; i++)
        {
            GgpkNode child = node.Children[i];
            ulong hash = GgpkFormat.ComputeNameHash(child.Name);
            int slot = (int)(hash % (ulong)probeLimit);
            while (slots[slot].Offset != 0)
                slot = (slot + 1) % probeLimit;
            slots[slot] = (hash, offsets[(child, 0)]);
        }
        if (hasChain)
            slots[GgpkFormat.DirectoryEntryCount - 1] =
                (GgpkFormat.OverflowSentinelHash, offsets[(node, plan.Chunk + 1)]);

        foreach ((ulong hash, long off) in slots)
        {
            writer.Write(hash);
            writer.Write(off);
        }
    }

    private static void WriteFile(BinaryWriter writer, GgpkNode node, long selfOffset)
    {
        int recordSize = GgpkFormat.FileRecordSize(node.Name, node.Data.Length);
        writer.Write((uint)recordSize);
        writer.Write((uint)GgpkRecordType.File);
        writer.Write(selfOffset);
        writer.Write(SHA256.HashData(node.Data));
        WriteNamePadded(writer, node.Name, headerSize: 48);
        writer.Write(node.Data);
    }

    private static void WriteNamePadded(BinaryWriter writer, string name, int headerSize)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        writer.Write(nameBytes);
        writer.Write((byte)0);
        int unpadded = headerSize + nameBytes.Length + 1;
        int padded = GgpkFormat.Align8(unpadded);
        for (int i = unpadded; i < padded; i++)
            writer.Write((byte)0);
    }
}
