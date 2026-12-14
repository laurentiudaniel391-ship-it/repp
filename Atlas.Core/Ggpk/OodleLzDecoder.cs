using System.Buffers.Binary;
using System.Numerics;

namespace Atlas.Core.Ggpk;

/// <summary>
/// Pure-C# clean-room OodleLZ decompressor supporting Kraken (0x06),
/// Mermaid/Selkie (0x0A), Leviathan (0x0C), and uncompressed/memset blocks.
/// Zero external dependencies; NativeAOT-compatible.
/// </summary>
public static partial class OodleLzDecoder
{
    public const int LargeBlockSize = 0x40000; // 256 KiB
    public const int SmallBlockSize = 0x4000;  // 16 KiB

    internal const int DecoderKraken = 0x06;
    internal const int DecoderMermaid = 0x0A;
    internal const int DecoderLeviathan = 0x0C;

    /// <summary>
    /// Decompresses an OodleLZ-framed buffer into an exact-length output buffer.
    /// </summary>
    public static byte[] Decompress(ReadOnlySpan<byte> compressed, int uncompressedSize)
    {
        if (uncompressedSize < 0)
            throw new ArgumentOutOfRangeException(nameof(uncompressedSize));
        if (uncompressedSize == 0)
            return Array.Empty<byte>();

        byte[] output = new byte[uncompressedSize];
        Decompress(compressed, output);
        return output;
    }

    /// <summary>
    /// Decompresses an OodleLZ-framed buffer into <paramref name="output"/>.
    /// </summary>
    public static void Decompress(ReadOnlySpan<byte> compressed, byte[] output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Length == 0)
            return;

        byte[] input = compressed.ToArray();
        int inPos = 0;
        int outPos = 0;
        int outputBase = 0;
        int decoderType = 0;
        bool restartDecoder = false;
        bool uncompressed = false;
        bool useChecksums = false;

        // Reusable scratch/temp buffers for one decompression call.
        byte[] scratch = new byte[LargeBlockSize * 2];
        byte[] tmp = new byte[LargeBlockSize * 2];

        while (outPos < output.Length)
        {
            if ((outPos & 0x3FFFF) == 0)
            {
                if (inPos + 2 > input.Length)
                    throw new InvalidDataException("Truncated OodleLZ block header.");
                byte b0 = input[inPos++];
                byte b1 = input[inPos++];
                if ((b0 & 0x0F) != 0x0C || ((b0 >> 4) & 3) != 0)
                    throw new InvalidDataException($"Invalid OodleLZ block header: 0x{b0:X2} 0x{b1:X2}.");

                restartDecoder = ((b0 >> 7) & 1) != 0;
                uncompressed = ((b0 >> 6) & 1) != 0;
                decoderType = b1 & 0x7F;
                useChecksums = (b1 >> 7) != 0;
                if (decoderType is not (DecoderKraken or DecoderMermaid or DecoderLeviathan))
                    throw new NotSupportedException(
                        $"Unsupported OodleLZ decoder type: 0x{decoderType:X2}.");
            }

            if (outPos == 0 || restartDecoder)
                outputBase = outPos;

            int dstBytesLeft = Math.Min(output.Length - outPos, LargeBlockSize);

            if (uncompressed)
            {
                if (inPos + dstBytesLeft > input.Length)
                    throw new InvalidDataException("Truncated uncompressed OodleLZ block.");
                Buffer.BlockCopy(input, inPos, output, outPos, dstBytesLeft);
                inPos += dstBytesLeft;
                outPos += dstBytesLeft;
                continue;
            }

            if (inPos + 3 > input.Length)
                throw new InvalidDataException("Truncated OodleLZ quantum header.");
            int v = (input[inPos] << 16) | (input[inPos + 1] << 8) | input[inPos + 2];
            inPos += 3;
            int qSize = v & 0x3FFFF;

            if (qSize == 0x3FFFF)
            {
                int special = v >> 18;
                if (special == 1)
                {
                    if (inPos >= input.Length)
                        throw new InvalidDataException("Truncated OodleLZ memset quantum.");
                    byte val = input[inPos++];
                    Array.Fill(output, val, outPos, dstBytesLeft);
                    outPos += dstBytesLeft;
                    continue;
                }
                throw new InvalidDataException($"Unsupported OodleLZ special large quantum: 0x{v:X6}.");
            }

            int compSize = qSize + 1;
            if (useChecksums)
            {
                if (inPos + 3 > input.Length)
                    throw new InvalidDataException("Truncated OodleLZ quantum checksum.");
                inPos += 3;
            }

            if (inPos + compSize > input.Length)
                throw new InvalidDataException(
                    $"OodleLZ quantum compressed size {compSize} exceeds remaining input {input.Length - inPos}.");

            var state = new DecoderState(
                input, inPos, inPos + compSize, output, outputBase, outPos, outPos + dstBytesLeft, scratch, tmp);
            int consumed = state.DecodeQuantum(decoderType);
            if (consumed != compSize)
                throw new InvalidDataException($"OodleLZ quantum consumed {consumed} bytes, expected {compSize}.");

            inPos += compSize;
            outPos += dstBytesLeft;
        }
    }

    /// <summary>
    /// Encodes raw bytes as valid uncompressed OodleLZ block(s): a 2-byte
    /// uncompressed block header per 256 KiB block followed by the raw bytes.
    /// Accepted natively by OodleLZ decoders (used by retail for incompressible chunks).
    /// </summary>
    public static byte[] EncodeUncompressed(ReadOnlySpan<byte> data, byte decoderId = DecoderKraken)
    {
        if (data.Length == 0)
            return Array.Empty<byte>();

        int blocks = (data.Length + LargeBlockSize - 1) / LargeBlockSize;
        byte[] result = new byte[data.Length + blocks * 2];
        int srcPos = 0;
        int dstPos = 0;
        while (srcPos < data.Length)
        {
            int len = Math.Min(LargeBlockSize, data.Length - srcPos);
            result[dstPos++] = 0xCC; // restart=1, uncompressed=1, magic=0x0C
            result[dstPos++] = decoderId;
            data.Slice(srcPos, len).CopyTo(result.AsSpan(dstPos, len));
            srcPos += len;
            dstPos += len;
        }
        return result;
    }
}
