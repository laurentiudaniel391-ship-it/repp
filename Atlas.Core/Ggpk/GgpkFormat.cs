using System.Text;

namespace Atlas.Core.Ggpk;

/// <summary>Record type tags (LibGGPK3-style layout, little-endian).</summary>
public enum GgpkRecordType : uint
{
    Header = 0,
    Free = 1,
    File = 2,
    Directory = 3,
}

/// <summary>
/// GGPK record layout constants and the directory name hash used by the
/// fixture writer/reader. This is a clean-room, read-only implementation
/// of the documented record structure (REPORT.md §8): records are
/// length-prefixed; directories carry 32 hash buckets of
/// {nameHash, recordOffset}; the header record points at the root
/// directory. Verified by synthetic-fixture round-trip in Atlas.Tests;
/// not yet validated against a retail Content.ggpk (dry-run only in M2).
/// </summary>
public static class GgpkFormat
{
    public const int HeaderRecordSize = 32;
    public const int DirectoryEntryCount = 32;
    public const int DirectoryEntrySize = 16; // u64 hash + u64 offset
    public const int FileHashSize = 32;       // SHA-256 of file data

    public const int HeaderRootOffsetFieldOffset = 16;

    /// <summary>Directory slot hash marking an overflow-chain pointer (synthetic extension).</summary>
    public const ulong OverflowSentinelHash = ulong.MaxValue;

    /// <summary>FNV-1a 64 over the lower-cased UTF-8 name (fixture hash).</summary>
    public static ulong ComputeNameHash(string name)
    {
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(name.ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    public static int DirectoryBucket(string name) =>
        (int)(ComputeNameHash(name) % DirectoryEntryCount);

    /// <summary>Record size for a file record with the given name/data lengths.</summary>
    public static int FileRecordSize(string name, int dataLength)
    {
        int header = 48; // len+type+selfOffset+hash
        return Align8(header + Encoding.UTF8.GetByteCount(name) + 1) + dataLength;
    }

    /// <summary>Record size for a directory record with the given name.</summary>
    public static int DirectoryRecordSize(string name)
    {
        int header = 24; // len+type+selfOffset+parentOffset
        return Align8(header + Encoding.UTF8.GetByteCount(name) + 1) +
               DirectoryEntryCount * DirectoryEntrySize;
    }

    public static int Align8(int value) => (value + 7) & ~7;
}

/// <summary>One file discovered by walking the directory tree.</summary>
public sealed record GgpkFileEntry(
    string Path,
    string Name,
    long RecordOffset,
    long DataOffset,
    int DataLength);
