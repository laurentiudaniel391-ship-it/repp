namespace Atlas.Core.Ggpk;

/// <summary>
/// Payload compression for bundle files. Retail PoE2 bundles are
/// Oodle-compressed; the Oodle backend plugs in here once M8 retail
/// validation identifies the exact oo2core entry points (the shipped
/// `oo2core_9_win64.dll` exports by ordinal only — no `OodleLZ_*`
/// names — verified by export-table inspection).
/// </summary>
public interface IBundleCodec
{
    string Name { get; }
    byte[] Compress(ReadOnlySpan<byte> data);
    byte[] Decompress(ReadOnlySpan<byte> data, int expectedSize);
}

/// <summary>No compression (payload stored verbatim).</summary>
public sealed class IdentityBundleCodec : IBundleCodec
{
    public string Name => "identity";
    public byte[] Compress(ReadOnlySpan<byte> data) => data.ToArray();
    public byte[] Decompress(ReadOnlySpan<byte> data, int expectedSize)
    {
        byte[] result = data.ToArray();
        if (result.Length != expectedSize)
            throw new InvalidDataException($"Identity payload size {result.Length} != expected {expectedSize}.");
        return result;
    }
}

/// <summary>
/// Small LZSS codec (window 4096, match length 3..18, control byte per
/// 8 items: bit=1 literal, bit=0 match). Match search uses a hash chain
/// over 3-byte prefixes (latest position + predecessor links, bounded
/// walk), so larger payloads compress in roughly linear time. Wire
/// format is unchanged from the naive-search version.
/// </summary>
public sealed class LzssBundleCodec : IBundleCodec
{
    private const int WindowSize = 4096;
    private const int MinMatch = 3;
    private const int MaxMatch = 18;
    private const int MaxChainSteps = 64;

    public string Name => "lzss";

    private static int KeyAt(ReadOnlySpan<byte> data, int position) =>
        data[position] | (data[position + 1] << 8) | (data[position + 2] << 16);

    public byte[] Compress(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length + data.Length / 8 + 16);
        int n = data.Length;
        int[] prev = new int[n];
        Array.Fill(prev, -1);
        var head = new Dictionary<int, int>();

        int i = 0;
        while (i < n)
        {
            int controlPos = output.Count;
            output.Add(0);
            byte control = 0;
            for (int bit = 0; bit < 8 && i < n; bit++)
            {
                (int length, int distance) = FindMatch(data, i, head, prev);
                if (length >= MinMatch)
                {
                    int offset = distance - 1;
                    output.Add((byte)(offset >> 4));
                    output.Add((byte)(((offset & 0xF) << 4) | (length - MinMatch)));
                    for (int p = i; p < i + length; p++)
                        InsertPosition(data, p, head, prev);
                    i += length;
                }
                else
                {
                    control |= (byte)(1 << bit);
                    output.Add(data[i]);
                    InsertPosition(data, i, head, prev);
                    i++;
                }
            }
            output[controlPos] = control;
        }
        return output.ToArray();
    }

    public byte[] Decompress(ReadOnlySpan<byte> data, int expectedSize)
    {
        if (expectedSize < 0)
            throw new ArgumentOutOfRangeException(nameof(expectedSize));
        if (expectedSize == 0)
            return Array.Empty<byte>();

        var output = new List<byte>(expectedSize);
        int i = 0;
        while (output.Count < expectedSize)
        {
            if (i >= data.Length)
                throw new InvalidDataException("Truncated LZSS payload (missing control byte).");
            byte control = data[i++];
            for (int bit = 0; bit < 8 && output.Count < expectedSize; bit++)
            {
                if ((control & (1 << bit)) != 0)
                {
                    if (i >= data.Length)
                        throw new InvalidDataException("Truncated LZSS payload (missing literal).");
                    output.Add(data[i++]);
                }
                else
                {
                    if (i + 1 >= data.Length)
                        throw new InvalidDataException("Truncated LZSS payload (missing match).");
                    int offset = ((data[i] << 4) | (data[i + 1] >> 4)) + 1;
                    int length = (data[i + 1] & 0xF) + MinMatch;
                    i += 2;
                    int start = output.Count - offset;
                    if (start < 0)
                        throw new InvalidDataException($"LZSS match offset {offset} exceeds output position {output.Count}.");
                    for (int k = 0; k < length; k++)
                        output.Add(output[start + k]);
                }
            }
        }
        if (output.Count != expectedSize)
            throw new InvalidDataException($"LZSS decompressed size {output.Count} != expected {expectedSize}.");
        return output.ToArray();
    }

    private static void InsertPosition(ReadOnlySpan<byte> data, int p, Dictionary<int, int> head, int[] prev)
    {
        if (p + 2 >= data.Length)
            return;
        int key = KeyAt(data, p);
        prev[p] = head.TryGetValue(key, out int existing) ? existing : -1;
        head[key] = p;
    }

    private static (int Length, int Distance) FindMatch(
        ReadOnlySpan<byte> data, int position, Dictionary<int, int> head, int[] prev)
    {
        int bestLength = 0;
        int bestDistance = 0;
        int maxLength = Math.Min(MaxMatch, data.Length - position);
        if (maxLength < MinMatch || position + 2 >= data.Length)
            return (0, 0);
        if (!head.TryGetValue(KeyAt(data, position), out int candidate))
            return (0, 0);

        for (int steps = 0; steps < MaxChainSteps && candidate >= 0; steps++)
        {
            int distance = position - candidate;
            if (distance > WindowSize)
                break;
            int length = 0;
            while (length < maxLength && data[candidate + length] == data[position + length])
                length++;
            if (length > bestLength)
            {
                bestLength = length;
                bestDistance = distance;
                if (bestLength >= maxLength)
                    break;
            }
            candidate = prev[candidate];
        }
        return (bestLength, bestDistance);
    }
}
