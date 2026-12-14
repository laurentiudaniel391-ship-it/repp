using System.Buffers.Binary;
using System.Numerics;

namespace Atlas.Core.Ggpk;

public static partial class OodleLzDecoder
{
    private static readonly int[] BasePrefix =
    [
        0x0, 0x0, 0x2, 0x6, 0xE, 0x1E, 0x3E, 0x7E, 0xFE, 0x1FE, 0x2FE, 0x3FE,
    ];

    private static readonly uint[] BitMasks =
    [
        0x1, 0x3, 0x7, 0xF, 0x1F, 0x3F, 0x7F, 0xFF,
        0x1FF, 0x3FF, 0x7FF, 0xFFF, 0x1FFF, 0x3FFF, 0x7FFF, 0xFFFF,
        0x1FFFF, 0x3FFFF, 0x7FFFF, 0xFFFFF, 0x1FFFFF, 0x3FFFFF, 0x7FFFFF, 0xFFFFFF,
        0x1FFFFFF, 0x3FFFFFF, 0x7FFFFFF, 0xFFFFFFF, 0x1FFFFFFF, 0x3FFFFFFF, 0x7FFFFFFF, 0xFFFFFFFF,
    ];

    private static readonly uint[] RiceCodeBits2Value =
    [
        0x80000000, 0x00000007, 0x10000006, 0x00000006, 0x20000005, 0x00000105, 0x10000005, 0x00000005,
        0x30000004, 0x00000204, 0x10000104, 0x00000104, 0x20000004, 0x00010004, 0x10000004, 0x00000004,
        0x40000003, 0x00000303, 0x10000203, 0x00000203, 0x20000103, 0x00010103, 0x10000103, 0x00000103,
        0x30000003, 0x00020003, 0x10010003, 0x00010003, 0x20000003, 0x01000003, 0x10000003, 0x00000003,
        0x50000002, 0x00000402, 0x10000302, 0x00000302, 0x20000202, 0x00010202, 0x10000202, 0x00000202,
        0x30000102, 0x00020102, 0x10010102, 0x00010102, 0x20000102, 0x01000102, 0x10000102, 0x00000102,
        0x40000002, 0x00030002, 0x10020002, 0x00020002, 0x20010002, 0x01010002, 0x10010002, 0x00010002,
        0x30000002, 0x02000002, 0x11000002, 0x01000002, 0x20000002, 0x00000012, 0x10000002, 0x00000002,
        0x60000001, 0x00000501, 0x10000401, 0x00000401, 0x20000301, 0x00010301, 0x10000301, 0x00000301,
        0x30000201, 0x00020201, 0x10010201, 0x00010201, 0x20000201, 0x01000201, 0x10000201, 0x00000201,
        0x40000101, 0x00030101, 0x10020101, 0x00020101, 0x20010101, 0x01010101, 0x10010101, 0x00010101,
        0x30000101, 0x02000101, 0x11000101, 0x01000101, 0x20000101, 0x00000111, 0x10000101, 0x00000101,
        0x50000001, 0x00040001, 0x10030001, 0x00030001, 0x20020001, 0x01020001, 0x10020001, 0x00020001,
        0x30010001, 0x02010001, 0x11010001, 0x01010001, 0x20010001, 0x00010011, 0x10010001, 0x00010001,
        0x40000001, 0x03000001, 0x12000001, 0x02000001, 0x21000001, 0x01000011, 0x11000001, 0x01000001,
        0x30000001, 0x00000021, 0x10000011, 0x00000011, 0x20000001, 0x00001001, 0x10000001, 0x00000001,
        0x70000000, 0x00000600, 0x10000500, 0x00000500, 0x20000400, 0x00010400, 0x10000400, 0x00000400,
        0x30000300, 0x00020300, 0x10010300, 0x00010300, 0x20000300, 0x01000300, 0x10000300, 0x00000300,
        0x40000200, 0x00030200, 0x10020200, 0x00020200, 0x20010200, 0x01010200, 0x10010200, 0x00010200,
        0x30000200, 0x02000200, 0x11000200, 0x01000200, 0x20000200, 0x00000210, 0x10000200, 0x00000200,
        0x50000100, 0x00040100, 0x10030100, 0x00030100, 0x20020100, 0x01020100, 0x10020100, 0x00020100,
        0x30010100, 0x02010100, 0x11010100, 0x01010100, 0x20010100, 0x00010110, 0x10010100, 0x00010100,
        0x40000100, 0x03000100, 0x12000100, 0x02000100, 0x21000100, 0x01000110, 0x11000100, 0x01000100,
        0x30000100, 0x00000120, 0x10000110, 0x00000110, 0x20000100, 0x00001100, 0x10000100, 0x00000100,
        0x60000000, 0x00050000, 0x10040000, 0x00040000, 0x20030000, 0x01030000, 0x10030000, 0x00030000,
        0x30020000, 0x02020000, 0x11020000, 0x01020000, 0x20020000, 0x00020010, 0x10020000, 0x00020000,
        0x40010000, 0x03010000, 0x12010000, 0x02010000, 0x21010000, 0x01010010, 0x11010000, 0x01010000,
        0x30010000, 0x00010020, 0x10010010, 0x00010010, 0x20010000, 0x00011000, 0x10010000, 0x00010000,
        0x50000000, 0x04000000, 0x13000000, 0x03000000, 0x22000000, 0x02000010, 0x12000000, 0x02000000,
        0x31000000, 0x01000020, 0x11000010, 0x01000010, 0x21000000, 0x01001000, 0x11000000, 0x01000000,
        0x40000000, 0x00000030, 0x10000020, 0x00000020, 0x20000010, 0x00001010, 0x10000010, 0x00000010,
        0x30000000, 0x00002000, 0x10001000, 0x00001000, 0x20000000, 0x00100000, 0x10000000, 0x00000000,
    ];

    private static readonly byte[] RiceCodeBits2Len =
    [
        0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4, 1, 2, 2, 3, 2, 3, 3, 4, 2, 3, 3, 4, 3, 4, 4, 5,
        1, 2, 2, 3, 2, 3, 3, 4, 2, 3, 3, 4, 3, 4, 4, 5, 2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6,
        1, 2, 2, 3, 2, 3, 3, 4, 2, 3, 3, 4, 3, 4, 4, 5, 2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6,
        2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6, 3, 4, 4, 5, 4, 5, 5, 6, 4, 5, 5, 6, 5, 6, 6, 7,
        1, 2, 2, 3, 2, 3, 3, 4, 2, 3, 3, 4, 3, 4, 4, 5, 2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6,
        2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6, 3, 4, 4, 5, 4, 5, 5, 6, 4, 5, 5, 6, 5, 6, 6, 7,
        2, 3, 3, 4, 3, 4, 4, 5, 3, 4, 4, 5, 4, 5, 5, 6, 3, 4, 4, 5, 4, 5, 5, 6, 4, 5, 5, 6, 5, 6, 6, 7,
        3, 4, 4, 5, 4, 5, 5, 6, 4, 5, 5, 6, 5, 6, 6, 7, 4, 5, 5, 6, 5, 6, 6, 7, 5, 6, 6, 7, 6, 7, 7, 8,
    ];

    private struct BitReader
    {
        public byte[] Buf;
        public int P;
        public int PEnd;
        public uint Bits;
        public int BitPos;

        public void Refill()
        {
            while (BitPos > 0)
            {
                if (P < PEnd)
                    Bits |= (uint)Buf[P] << BitPos;
                BitPos -= 8;
                P++;
            }
        }

        public void RefillBackwards()
        {
            while (BitPos > 0)
            {
                P--;
                if (P >= PEnd)
                    Bits |= (uint)Buf[P] << BitPos;
                BitPos -= 8;
            }
        }

        public bool ReadBit()
        {
            Refill();
            uint r = Bits >> 31;
            Bits <<= 1;
            BitPos++;
            return r != 0;
        }

        public bool ReadBitNoRefill()
        {
            uint r = Bits >> 31;
            Bits <<= 1;
            BitPos++;
            return r != 0;
        }

        public int ReadBitsNoRefill(int n)
        {
            uint r = Bits >> (32 - n);
            Bits <<= n;
            BitPos += n;
            return (int)r;
        }

        public int ReadBitsNoRefillZero(int n)
        {
            uint r = (Bits >> 1) >> (31 - n);
            Bits <<= n;
            BitPos += n;
            return (int)r;
        }

        public int LeadingZeros() => BitOperations.LeadingZeroCount(Bits);

        public int ReadMoreThan24Bits(int n)
        {
            int rv;
            if (n <= 24)
            {
                rv = ReadBitsNoRefillZero(n);
            }
            else
            {
                rv = ReadBitsNoRefill(24) << (n - 24);
                Refill();
                rv += ReadBitsNoRefill(n - 24);
            }
            Refill();
            return rv;
        }

        public int ReadMoreThan24BitsB(int n)
        {
            int rv;
            if (n <= 24)
            {
                rv = ReadBitsNoRefillZero(n);
            }
            else
            {
                rv = ReadBitsNoRefill(24) << (n - 24);
                RefillBackwards();
                rv += ReadBitsNoRefill(n - 24);
            }
            RefillBackwards();
            return rv;
        }

        public int ReadDistance(int v)
        {
            uint rv;
            if (v < 0xF0)
            {
                int n = (v >> 4) + 4;
                uint w = BitOperations.RotateLeft(Bits | 1u, n);
                BitPos += n;
                uint m = (2u << n) - 1u;
                Bits = w & ~m;
                rv = ((w & m) << 4) + (uint)(v & 0xF) - 248u;
            }
            else
            {
                int n = v - 0xF0 + 4;
                uint w = BitOperations.RotateLeft(Bits | 1u, n);
                BitPos += n;
                uint m = (2u << n) - 1u;
                Bits = w & ~m;
                rv = 8322816u + ((w & m) << 12);
                Refill();
                rv += Bits >> 20;
                BitPos += 12;
                Bits <<= 12;
            }
            Refill();
            return (int)rv;
        }

        public int ReadDistanceB(int v)
        {
            uint rv;
            if (v < 0xF0)
            {
                int n = (v >> 4) + 4;
                uint w = BitOperations.RotateLeft(Bits | 1u, n);
                BitPos += n;
                uint m = (2u << n) - 1u;
                Bits = w & ~m;
                rv = ((w & m) << 4) + (uint)(v & 0xF) - 248u;
            }
            else
            {
                int n = v - 0xF0 + 4;
                uint w = BitOperations.RotateLeft(Bits | 1u, n);
                BitPos += n;
                uint m = (2u << n) - 1u;
                Bits = w & ~m;
                rv = 8322816u + ((w & m) << 12);
                RefillBackwards();
                rv += Bits >> 20;
                BitPos += 12;
                Bits <<= 12;
            }
            RefillBackwards();
            return (int)rv;
        }

        public int ReadLength()
        {
            int n = LeadingZeros();
            if (n > 12)
                throw new InvalidDataException($"Invalid OodleLZ length code leading zeros: {n}.");
            BitPos += n;
            Bits <<= n;
            Refill();
            n += 7;
            BitPos += n;
            uint rv = (Bits >> (32 - n)) - 64u;
            Bits <<= n;
            Refill();
            return (int)rv;
        }

        public int ReadLengthB()
        {
            int n = LeadingZeros();
            if (n > 12)
                throw new InvalidDataException($"Invalid OodleLZ length code leading zeros: {n}.");
            BitPos += n;
            Bits <<= n;
            RefillBackwards();
            n += 7;
            BitPos += n;
            uint rv = (Bits >> (32 - n)) - 64u;
            Bits <<= n;
            RefillBackwards();
            return (int)rv;
        }

        public int ReadFluff(int numSymbols)
        {
            if (numSymbols == 256)
                return 0;
            int x = 257 - numSymbols;
            if (x > numSymbols)
                x = numSymbols;
            x *= 2;
            int y = BitOperations.Log2((uint)(x - 1)) + 1;
            uint v = Bits >> (32 - y);
            uint z = (1u << y) - (uint)x;
            if ((v >> 1) >= z)
            {
                Bits <<= y;
                BitPos += y;
                return (int)(v - z);
            }
            Bits <<= (y - 1);
            BitPos += y - 1;
            return (int)(v >> 1);
        }
    }

    private struct BitReader2
    {
        public byte[] Buf;
        public int P;
        public int PEnd;
        public int BitPos;
    }

    private readonly struct HuffRange(ushort symbol, ushort num)
    {
        public readonly ushort Symbol = symbol;
        public readonly ushort Num = num;
    }

    private struct TansLutEntry
    {
        public uint X;
        public byte BitsX;
        public byte Symbol;
        public ushort W;
    }

    private sealed partial class DecoderState
    {
        private readonly byte[] _input;
        private readonly int _inStart;
        private readonly int _inEnd;
        private readonly byte[] _output;
        private readonly int _outBase;
        private int _outPos;
        private readonly int _outEnd;
        private readonly byte[] _scratch;
        private readonly byte[] _tmp;

        public DecoderState(
            byte[] input, int inStart, int inEnd,
            byte[] output, int outBase, int outPos, int outEnd,
            byte[] scratch, byte[] tmp)
        {
            _input = input;
            _inStart = inStart;
            _inEnd = inEnd;
            _output = output;
            _outBase = outBase;
            _outPos = outPos;
            _outEnd = outEnd;
            _scratch = scratch;
            _tmp = tmp;
        }

        public int DecodeQuantum(int decoderType)
        {
            int src = _inStart;
            while (_outPos < _outEnd)
            {
                int dstCount = Math.Min(_outEnd - _outPos, 0x20000);
                if (_inEnd - src < 4)
                    throw new InvalidDataException("Truncated sub-chunk header.");

                int chunkHdr = (_input[src] << 16) | (_input[src + 1] << 8) | _input[src + 2];
                int srcUsed;
                if ((chunkHdr & 0x800000) == 0)
                {
                    int outOff = _outPos;
                    srcUsed = DecodeBytes(_input, src, _inEnd, _output, ref outOff, out int written, dstCount, forceCopy: true, _scratch, 0);
                    if (written != dstCount)
                        throw new InvalidDataException($"Entropy-only sub-chunk produced {written} bytes, expected {dstCount}.");
                }
                else
                {
                    src += 3;
                    srcUsed = chunkHdr & 0x7FFFF;
                    int mode = (chunkHdr >> 19) & 0xF;
                    if (srcUsed > _inEnd - src)
                        throw new InvalidDataException($"Sub-chunk size {srcUsed} exceeds remaining input {_inEnd - src}.");

                    if (srcUsed < dstCount)
                    {
                        switch (decoderType)
                        {
                            case DecoderKraken:
                                ProcessKraken(mode, src, srcUsed, _outPos, dstCount);
                                break;
                            case DecoderMermaid:
                                ProcessMermaid(mode, src, srcUsed, _outPos, dstCount);
                                break;
                            case DecoderLeviathan:
                                ProcessLeviathan(mode, src, srcUsed, _outPos, dstCount);
                                break;
                            default:
                                throw new NotSupportedException($"Unsupported decoder {decoderType}.");
                        }
                    }
                    else if (srcUsed > dstCount || mode != 0)
                    {
                        throw new InvalidDataException($"Invalid raw sub-chunk: srcUsed={srcUsed}, dstCount={dstCount}, mode={mode}.");
                    }
                    else
                    {
                        Buffer.BlockCopy(_input, src, _output, _outPos, dstCount);
                    }
                }
                src += srcUsed;
                _outPos += dstCount;
            }
            return src - _inStart;
        }

        private int DecodeBytes(
            byte[] srcBuf, int src, int srcEnd,
            byte[] dstBuf, ref int dstOff,
            out int decodedSize, int maxOutputSize,
            bool forceCopy,
            byte[] scratchBuf, int scratchOff)
        {
            int srcOrg = src;
            if (srcEnd - src < 2)
                throw new InvalidDataException("Truncated entropy stream header.");

            int chunkType = (srcBuf[src] >> 4) & 0x7;
            if (chunkType == 0)
            {
                int rawSize;
                if (srcBuf[src] >= 0x80)
                {
                    rawSize = ((srcBuf[src] << 8) | srcBuf[src + 1]) & 0xFFF;
                    src += 2;
                }
                else
                {
                    if (srcEnd - src < 3)
                        throw new InvalidDataException("Truncated 3-byte raw entropy header.");
                    rawSize = (srcBuf[src] << 16) | (srcBuf[src + 1] << 8) | srcBuf[src + 2];
                    if ((rawSize & ~0x3FFFF) != 0)
                        throw new InvalidDataException($"Invalid raw entropy header: 0x{rawSize:X}.");
                    src += 3;
                }
                if (rawSize > maxOutputSize || rawSize > srcEnd - src)
                    throw new InvalidDataException($"Raw entropy size {rawSize} out of bounds.");
                decodedSize = rawSize;
                if (forceCopy || !ReferenceEquals(srcBuf, dstBuf))
                    Buffer.BlockCopy(srcBuf, src, dstBuf, dstOff, rawSize);
                else
                    dstOff = src;
                return (src + rawSize) - srcOrg;
            }

            int srcSize;
            int dstSize;
            if (srcBuf[src] >= 0x80)
            {
                if (srcEnd - src < 3)
                    throw new InvalidDataException("Truncated short entropy header.");
                int bits = (srcBuf[src] << 16) | (srcBuf[src + 1] << 8) | srcBuf[src + 2];
                srcSize = bits & 0x3FF;
                dstSize = srcSize + ((bits >> 10) & 0x3FF) + 1;
                src += 3;
            }
            else
            {
                if (srcEnd - src < 5)
                    throw new InvalidDataException("Truncated long entropy header.");
                uint bits = ReadBe32(srcBuf, src + 1);
                srcSize = (int)(bits & 0x3FFFFu);
                dstSize = (int)(((bits >> 18) | ((uint)srcBuf[src] << 14)) & 0x3FFFFu) + 1;
                if (srcSize >= dstSize)
                    throw new InvalidDataException($"Long entropy srcSize {srcSize} >= dstSize {dstSize}.");
                src += 5;
            }

            if (srcSize > srcEnd - src || dstSize > maxOutputSize)
                throw new InvalidDataException($"Entropy stream bounds invalid: srcSize={srcSize}, dstSize={dstSize}, maxOut={maxOutputSize}.");

            int nextScratchOff = ReferenceEquals(dstBuf, scratchBuf) ? Math.Max(scratchOff, dstOff + dstSize) : scratchOff;

            int used = chunkType switch
            {
                2 or 4 => DecodeHuffman(srcBuf, src, srcSize, dstBuf, dstOff, dstSize, chunkType >> 1),
                5 => DecodeRecursive(srcBuf, src, srcSize, dstBuf, dstOff, dstSize, scratchBuf, nextScratchOff),
                3 => DecodeRle(srcBuf, src, srcSize, dstBuf, dstOff, dstSize, scratchBuf, nextScratchOff),
                1 => DecodeTans(srcBuf, src, srcSize, dstBuf, dstOff, dstSize),
                _ => throw new InvalidDataException($"Unknown entropy chunk type {chunkType}."),
            };

            if (used != srcSize)
                throw new InvalidDataException($"Entropy chunk type {chunkType} consumed {used} != {srcSize}.");

            decodedSize = dstSize;
            return (src + srcSize) - srcOrg;
        }

        private int DecodeHuffman(
            byte[] srcBuf, int src, int srcSize,
            byte[] dstBuf, int dstOff, int dstSize,
            int streamMode)
        {
            int srcEnd = src + srcSize;
            var bits = new BitReader { Buf = srcBuf, P = src, PEnd = srcEnd, Bits = 0, BitPos = 24 };
            bits.Refill();

            int[] codePrefix = new int[12];
            Array.Copy(BasePrefix, codePrefix, 12);
            byte[] syms = new byte[1280];

            int numSyms;
            if (!bits.ReadBitNoRefill())
                numSyms = HuffReadCodeLengthsOld(ref bits, syms, codePrefix);
            else if (!bits.ReadBitNoRefill())
                numSyms = HuffReadCodeLengthsNew(ref bits, syms, codePrefix);
            else
                throw new InvalidDataException("Invalid Huffman code length encoding selector.");

            src = bits.P - ((24 - bits.BitPos) / 8);

            if (numSyms == 1)
            {
                Array.Fill(dstBuf, syms[0], dstOff, dstSize);
                return srcSize;
            }

            BuildHuffRevLut(codePrefix, syms, out byte[] bits2Len, out byte[] bits2Sym);

            if (streamMode == 1)
            {
                if (srcEnd - src < 3)
                    throw new InvalidDataException("Truncated 3-stream Huffman split.");
                int splitMid = ReadLe16(srcBuf, src);
                src += 2;
                DecodeHuff3Streams(srcBuf, src, src + splitMid, srcEnd, dstBuf, dstOff, dstOff + dstSize, bits2Len, bits2Sym);
            }
            else
            {
                if (srcEnd - src < 6)
                    throw new InvalidDataException("Truncated 6-stream Huffman split.");
                int halfOut = (dstSize + 1) >> 1;
                int splitMid = ReadLe24(srcBuf, src);
                src += 3;
                if (splitMid > srcEnd - src)
                    throw new InvalidDataException("Invalid 6-stream Huffman splitMid.");
                int srcMid = src + splitMid;
                int splitLeft = ReadLe16(srcBuf, src);
                src += 2;
                if (splitLeft + 2 > srcEnd - src || srcEnd - srcMid < 3)
                    throw new InvalidDataException("Invalid 6-stream Huffman splitLeft.");
                int splitRight = ReadLe16(srcBuf, srcMid);
                if (splitRight + 2 > srcEnd - (srcMid + 2))
                    throw new InvalidDataException("Invalid 6-stream Huffman splitRight.");

                DecodeHuff3Streams(srcBuf, src, src + splitLeft, srcMid, dstBuf, dstOff, dstOff + halfOut, bits2Len, bits2Sym);
                DecodeHuff3Streams(srcBuf, srcMid + 2, srcMid + 2 + splitRight, srcEnd, dstBuf, dstOff + halfOut, dstOff + dstSize, bits2Len, bits2Sym);
            }
            return srcSize;
        }

        private static int HuffReadCodeLengthsOld(ref BitReader bits, byte[] syms, int[] codePrefix)
        {
            if (bits.ReadBitNoRefill())
            {
                int sym = 0;
                int numSymbols = 0;
                int avgBitsX4 = 32;
                int forcedBits = bits.ReadBitsNoRefill(2);
                uint thresForValidGamma = 1u << (31 - (20 >> forcedBits));
                bool skipInitialZeros = bits.ReadBit();

                while (sym != 256)
                {
                    if (skipInitialZeros)
                    {
                        skipInitialZeros = false;
                    }
                    else
                    {
                        if ((bits.Bits & 0xFF000000u) == 0)
                            throw new InvalidDataException("Invalid zero run in Huffman old lengths.");
                        sym += bits.ReadBitsNoRefill(2 * (bits.LeadingZeros() + 1)) - 2 + 1;
                        if (sym >= 256)
                            break;
                    }
                    bits.Refill();
                    if ((bits.Bits & 0xFF000000u) == 0)
                        throw new InvalidDataException("Invalid symbol run in Huffman old lengths.");
                    int n = bits.ReadBitsNoRefill(2 * (bits.LeadingZeros() + 1)) - 2 + 1;
                    if (sym + n > 256)
                        throw new InvalidDataException("Huffman old lengths overflow 256 symbols.");
                    bits.Refill();
                    numSymbols += n;
                    do
                    {
                        if (bits.Bits < thresForValidGamma)
                            throw new InvalidDataException("Huffman gamma value too large.");
                        int lz = bits.LeadingZeros();
                        int v = bits.ReadBitsNoRefill(lz + forcedBits + 1) + ((lz - 1) << forcedBits);
                        int codelen = (-(v & 1) ^ (v >> 1)) + ((avgBitsX4 + 2) >> 2);
                        if (codelen < 1 || codelen > 11)
                            throw new InvalidDataException($"Invalid Huffman codelen {codelen}.");
                        avgBitsX4 = codelen + ((3 * avgBitsX4 + 2) >> 2);
                        bits.Refill();
                        syms[codePrefix[codelen]++] = (byte)sym;
                        sym++;
                        n--;
                    } while (n != 0);
                }
                if (sym != 256 || numSymbols < 2)
                    throw new InvalidDataException($"Invalid Huffman old table: sym={sym}, numSymbols={numSymbols}.");
                return numSymbols;
            }
            else
            {
                int numSymbols = bits.ReadBitsNoRefill(8);
                if (numSymbols == 0)
                    throw new InvalidDataException("Sparse Huffman table has 0 symbols.");
                if (numSymbols == 1)
                {
                    syms[0] = (byte)bits.ReadBitsNoRefill(8);
                }
                else
                {
                    int codelenBits = bits.ReadBitsNoRefill(3);
                    if (codelenBits > 4)
                        throw new InvalidDataException($"Invalid sparse Huffman codelenBits {codelenBits}.");
                    for (int i = 0; i < numSymbols; i++)
                    {
                        bits.Refill();
                        byte sym = (byte)bits.ReadBitsNoRefill(8);
                        int codelen = bits.ReadBitsNoRefillZero(codelenBits) + 1;
                        if (codelen > 11)
                            throw new InvalidDataException($"Invalid sparse Huffman codelen {codelen}.");
                        syms[codePrefix[codelen]++] = sym;
                    }
                }
                return numSymbols;
            }
        }

        private static int HuffReadCodeLengthsNew(ref BitReader bits, byte[] syms, int[] codePrefix)
        {
            int forcedBits = bits.ReadBitsNoRefill(2);
            int numSymbols = bits.ReadBitsNoRefill(8) + 1;
            int fluff = bits.ReadFluff(numSymbols);

            byte[] codeLen = new byte[512];
            var br2 = new BitReader2
            {
                Buf = bits.Buf,
                P = bits.P - ((24 - bits.BitPos + 7) >> 3),
                PEnd = bits.PEnd,
                BitPos = (bits.BitPos - 24) & 7,
            };

            DecodeGolombRiceLengths(codeLen.AsSpan(0, numSymbols + fluff), ref br2);
            DecodeGolombRiceBits(codeLen.AsSpan(0, numSymbols), forcedBits, ref br2);

            bits.BitPos = 24;
            bits.P = br2.P;
            bits.Bits = 0;
            bits.Refill();
            bits.Bits <<= br2.BitPos;
            bits.BitPos += br2.BitPos;

            int runningSum = 0x1E;
            for (int i = 0; i < numSymbols; i++)
            {
                int v = codeLen[i];
                v = (-(v & 1)) ^ (v >> 1);
                int len = v + (runningSum >> 2) + 1;
                if (len < 1 || len > 11)
                    throw new InvalidDataException($"Invalid new Huffman codelen {len}.");
                codeLen[i] = (byte)len;
                runningSum += v;
            }

            List<HuffRange> ranges = ConvertToRanges(numSymbols, fluff, codeLen, ref bits);
            int cp = 0;
            foreach (HuffRange range in ranges)
            {
                int sym = range.Symbol;
                for (int i = 0; i < range.Num; i++)
                {
                    int cl = codeLen[cp + i];
                    syms[codePrefix[cl]++] = (byte)sym;
                    sym++;
                }
                cp += range.Num;
            }
            return numSymbols;
        }

        private static void DecodeGolombRiceLengths(Span<byte> dst, ref BitReader2 br)
        {
            int p = br.P;
            int pEnd = br.PEnd;
            if (p >= pEnd)
                throw new InvalidDataException("Truncated Golomb-Rice lengths.");

            int count = -br.BitPos;
            int v = br.Buf[p++] & (255 >> br.BitPos);
            int dstPos = 0;
            while (true)
            {
                if (v == 0)
                {
                    count += 8;
                }
                else
                {
                    uint x = RiceCodeBits2Value[v];
                    int rem = dst.Length - dstPos;
                    uint lo = (uint)(count + (int)(x & 0x0F0F0F0Fu));
                    int nLo = Math.Min(rem, 4);
                    for (int k = 0; k < nLo; k++)
                        dst[dstPos + k] = (byte)(lo >> (k * 8));
                    if (rem > 4)
                    {
                        uint hi = (x >> 4) & 0x0F0F0F0Fu;
                        int nHi = Math.Min(rem - 4, 4);
                        for (int k = 0; k < nHi; k++)
                            dst[dstPos + 4 + k] = (byte)(hi >> (k * 8));
                    }
                    int step = RiceCodeBits2Len[v];
                    if (rem <= step)
                    {
                        for (int k = rem; k < step; k++)
                            v &= v - 1;
                        break;
                    }
                    dstPos += step;
                    count = (int)(x >> 28);
                }
                if (p >= pEnd)
                    throw new InvalidDataException("Unexpected EOF in Golomb-Rice lengths.");
                v = br.Buf[p++];
            }

            int bitpos = 0;
            if ((v & 1) == 0)
            {
                if (v == 0)
                    throw new InvalidDataException("Invalid Golomb-Rice terminator.");
                bitpos = 8 - BitOperations.TrailingZeroCount((uint)v);
                p--;
            }
            br.P = p;
            br.BitPos = bitpos;
        }

        private static void DecodeGolombRiceBits(Span<byte> dst, int bitcount, ref BitReader2 br)
        {
            if (bitcount == 0)
                return;

            int p = br.P;
            int bitpos = br.BitPos;
            int bitsRequired = bitpos + bitcount * dst.Length;
            int bytesRequired = (bitsRequired + 7) >> 3;
            if (bytesRequired >= br.PEnd - p)
                throw new InvalidDataException("Truncated Golomb-Rice extra bits.");

            br.P = p + (bitsRequired >> 3);
            br.BitPos = bitsRequired & 7;

            int dstPos = 0;
            while (dstPos < dst.Length)
            {
                ulong bits;
                if (bitcount == 1)
                {
                    bits = (ReadBe32Padded(br.Buf, p) >> (24 - bitpos)) & 0xFFu;
                    p += 1;
                    bits = (bits | (bits << 28)) & 0x0000000F0000000FUL;
                    bits = (bits | (bits << 14)) & 0x0003000300030003UL;
                    bits = (bits | (bits << 7)) & 0x0101010101010101UL;
                }
                else if (bitcount == 2)
                {
                    bits = (ReadBe32Padded(br.Buf, p) >> (16 - bitpos)) & 0xFFFFu;
                    p += 2;
                    bits = (bits | (bits << 24)) & 0x000000FF000000FFUL;
                    bits = (bits | (bits << 12)) & 0x000F000F000F000FUL;
                    bits = (bits | (bits << 6)) & 0x0303030303030303UL;
                }
                else if (bitcount == 3)
                {
                    bits = (ReadBe32Padded(br.Buf, p) >> (8 - bitpos)) & 0xFFFFFFu;
                    p += 3;
                    bits = (bits | (bits << 20)) & 0x00000FFF00000FFFUL;
                    bits = (bits | (bits << 10)) & 0x003F003F003F003FUL;
                    bits = (bits | (bits << 5)) & 0x0707070707070707UL;
                }
                else
                {
                    throw new InvalidDataException($"Unexpected Golomb-Rice bitcount {bitcount}.");
                }

                ulong swapped = BinaryPrimitives.ReverseEndianness(bits);
                int len = Math.Min(dst.Length - dstPos, 8);
                ulong cur = 0;
                for (int k = 0; k < len; k++)
                    cur |= (ulong)dst[dstPos + k] << (k * 8);
                ulong merged = (cur << bitcount) + swapped;
                for (int k = 0; k < len; k++)
                    dst[dstPos + k] = (byte)(merged >> (k * 8));
                dstPos += len;
            }
        }

        private static List<HuffRange> ConvertToRanges(int numSymbols, int p, byte[] syms, ref BitReader bits)
        {
            int symIdx = 0;
            int symLen = numSymbols;

            if ((p & 1) != 0)
            {
                bits.Refill();
                int v = syms[symLen++];
                if (v >= 8)
                    throw new InvalidDataException($"Invalid range leading space v={v}.");
                symIdx = bits.ReadBitsNoRefill(v + 1) + (1 << (v + 1)) - 1;
            }

            int symsUsed = 0;
            int numRanges = p >> 1;
            var ranges = new List<HuffRange>(numRanges + 1);
            for (int i = 0; i < numRanges; i++)
            {
                bits.Refill();
                int v = syms[symLen++];
                if (v >= 9)
                    throw new InvalidDataException($"Invalid range num v={v}.");
                int num = bits.ReadBitsNoRefillZero(v) + (1 << v);

                v = syms[symLen++];
                if (v >= 8)
                    throw new InvalidDataException($"Invalid range space v={v}.");
                int space = bits.ReadBitsNoRefill(v + 1) + (1 << (v + 1)) - 1;

                ranges.Add(new HuffRange((ushort)symIdx, (ushort)num));
                symsUsed += num;
                symIdx += num + space;
            }

            if (symIdx >= 256 || symsUsed >= numSymbols || symIdx + numSymbols - symsUsed > 256)
                throw new InvalidDataException("Huffman symbol ranges out of bounds.");

            ranges.Add(new HuffRange((ushort)symIdx, (ushort)(numSymbols - symsUsed)));
            return ranges;
        }

        private static void BuildHuffRevLut(int[] prefixCur, byte[] syms, out byte[] revLen, out byte[] revSym)
        {
            byte[] lenLut = new byte[2048];
            byte[] symLut = new byte[2048];
            int currSlot = 0;

            for (int i = 1; i < 11; i++)
            {
                int start = BasePrefix[i];
                int cur = prefixCur[i];
                int count = cur - start;
                if (count != 0)
                {
                    int stepSize = 1 << (11 - i);
                    int numToSet = count << (11 - i);
                    if (currSlot + numToSet > 2048)
                        throw new InvalidDataException("Huffman LUT overflow.");
                    Array.Fill(lenLut, (byte)i, currSlot, numToSet);
                    for (int j = 0; j < count; j++)
                        Array.Fill(symLut, syms[start + j], currSlot + stepSize * j, stepSize);
                    currSlot += numToSet;
                }
            }

            int count11 = prefixCur[11] - BasePrefix[11];
            if (count11 != 0)
            {
                if (currSlot + count11 > 2048)
                    throw new InvalidDataException("Huffman LUT overflow at length 11.");
                Array.Fill(lenLut, (byte)11, currSlot, count11);
                Buffer.BlockCopy(syms, BasePrefix[11], symLut, currSlot, count11);
                currSlot += count11;
            }

            if (currSlot != 2048)
                throw new InvalidDataException($"Incomplete Huffman tree: filled {currSlot}/2048 slots.");

            revLen = new byte[2048];
            revSym = new byte[2048];
            for (int i = 0; i < 2048; i++)
            {
                int rev = Reverse11(i);
                revLen[i] = lenLut[rev];
                revSym[i] = symLut[rev];
            }
        }

        private static int Reverse11(int v)
        {
            int r = 0;
            for (int b = 0; b < 11; b++)
            {
                r = (r << 1) | (v & 1);
                v >>= 1;
            }
            return r;
        }

        private static void DecodeHuff3Streams(
            byte[] srcBuf, int src, int srcMid, int srcEnd,
            byte[] dstBuf, int dst, int dstEnd,
            byte[] bits2Len, byte[] bits2Sym)
        {
            int srcMidOrg = srcMid;
            uint srcBits = 0, srcMidBits = 0, srcEndBits = 0;
            int srcBitPos = 0, srcMidBitPos = 0, srcEndBitPos = 0;

            if (src > srcMid || srcMid > srcEnd)
                throw new InvalidDataException("Invalid 3-stream Huffman boundaries.");

            if (srcEnd - srcMid >= 4 && dstEnd - dst >= 6)
            {
                int dstFastEnd = dstEnd - 5;
                int srcFastEnd = srcEnd - 4;
                while (dst < dstFastEnd && src <= srcMid && srcMid <= srcFastEnd)
                {
                    srcBits |= ReadLe32Padded(srcBuf, src) << srcBitPos;
                    src += (31 - srcBitPos) >> 3;

                    srcEndBits |= ReadBe32Padded(srcBuf, srcFastEnd) << srcEndBitPos;
                    srcFastEnd -= (31 - srcEndBitPos) >> 3;

                    srcMidBits |= ReadLe32Padded(srcBuf, srcMid) << srcMidBitPos;
                    srcMid += (31 - srcMidBitPos) >> 3;

                    srcBitPos |= 0x18;
                    srcEndBitPos |= 0x18;
                    srcMidBitPos |= 0x18;

                    int k = (int)(srcBits & 0x7FFu);
                    int n = bits2Len[k];
                    srcBits >>= n;
                    srcBitPos -= n;
                    dstBuf[dst] = bits2Sym[k];

                    k = (int)(srcEndBits & 0x7FFu);
                    n = bits2Len[k];
                    srcEndBits >>= n;
                    srcEndBitPos -= n;
                    dstBuf[dst + 1] = bits2Sym[k];

                    k = (int)(srcMidBits & 0x7FFu);
                    n = bits2Len[k];
                    srcMidBits >>= n;
                    srcMidBitPos -= n;
                    dstBuf[dst + 2] = bits2Sym[k];

                    k = (int)(srcBits & 0x7FFu);
                    n = bits2Len[k];
                    srcBits >>= n;
                    srcBitPos -= n;
                    dstBuf[dst + 3] = bits2Sym[k];

                    k = (int)(srcEndBits & 0x7FFu);
                    n = bits2Len[k];
                    srcEndBits >>= n;
                    srcEndBitPos -= n;
                    dstBuf[dst + 4] = bits2Sym[k];

                    k = (int)(srcMidBits & 0x7FFu);
                    n = bits2Len[k];
                    srcMidBits >>= n;
                    srcMidBitPos -= n;
                    dstBuf[dst + 5] = bits2Sym[k];

                    dst += 6;
                }

                src -= srcBitPos >> 3;
                srcBitPos &= 7;

                srcEnd = srcFastEnd + 4 + (srcEndBitPos >> 3);
                srcEndBitPos &= 7;

                srcMid -= srcMidBitPos >> 3;
                srcMidBitPos &= 7;
            }

            while (dst < dstEnd)
            {
                if (srcMid - src <= 1)
                {
                    if (srcMid - src == 1)
                        srcBits |= (uint)srcBuf[src] << srcBitPos;
                }
                else
                {
                    srcBits |= (uint)ReadLe16(srcBuf, src) << srcBitPos;
                }

                int k = (int)(srcBits & 0x7FFu);
                int n = bits2Len[k];
                srcBitPos -= n;
                srcBits >>= n;
                dstBuf[dst++] = bits2Sym[k];
                src += (7 - srcBitPos) >> 3;
                srcBitPos &= 7;

                if (dst < dstEnd)
                {
                    if (srcEnd - srcMid <= 1)
                    {
                        if (srcEnd - srcMid == 1)
                        {
                            uint mid = srcBuf[srcMid];
                            srcEndBits |= mid << srcEndBitPos;
                            srcMidBits |= mid << srcMidBitPos;
                        }
                    }
                    else
                    {
                        uint v = (uint)ReadLe16(srcBuf, srcEnd - 2);
                        srcEndBits |= (((v >> 8) | (v << 8)) & 0xFFFFu) << srcEndBitPos;
                        srcMidBits |= (uint)ReadLe16(srcBuf, srcMid) << srcMidBitPos;
                    }

                    k = (int)(srcEndBits & 0x7FFu);
                    dstBuf[dst++] = bits2Sym[k];
                    n = bits2Len[k];
                    srcEndBitPos -= n;
                    srcEndBits >>= n;
                    srcEnd -= (7 - srcEndBitPos) >> 3;
                    srcEndBitPos &= 7;

                    if (dst < dstEnd)
                    {
                        k = (int)(srcMidBits & 0x7FFu);
                        dstBuf[dst++] = bits2Sym[k];
                        n = bits2Len[k];
                        srcMidBitPos -= n;
                        srcMidBits >>= n;
                        srcMid += (7 - srcMidBitPos) >> 3;
                        srcMidBitPos &= 7;
                    }
                }
            }

            if (src != srcMidOrg || srcEnd != srcMid)
                throw new InvalidDataException($"Huffman 3-stream end mismatch: src={src} (exp {srcMidOrg}), srcMid={srcMid}, srcEnd={srcEnd}.");
        }

        private int DecodeRecursive(
            byte[] srcBuf, int srcOrg, int srcSize,
            byte[] dstBuf, int dstOff, int dstSize,
            byte[] scratchBuf, int scratchOff)
        {
            int src = srcOrg;
            int srcEnd = src + srcSize;
            int dstEnd = dstOff + dstSize;
            if (srcSize < 6)
                throw new InvalidDataException("Truncated recursive entropy stream.");

            int b = srcBuf[src];
            int n = b & 0x7F;
            if (n < 2)
                throw new InvalidDataException($"Invalid recursive entropy count {n}.");

            if ((b & 0x80) == 0)
            {
                src++;
                int outCur = dstOff;
                for (int i = 0; i < n; i++)
                {
                    int dec = DecodeBytes(srcBuf, src, srcEnd, dstBuf, ref outCur, out int decSize, dstEnd - outCur, forceCopy: true, scratchBuf, scratchOff);
                    outCur += decSize;
                    src += dec;
                }
                if (outCur != dstEnd)
                    throw new InvalidDataException($"Recursive entropy output {outCur - dstOff} != {dstSize}.");
                return src - srcOrg;
            }
            else
            {
                Span<(int Offset, int Size)> arrs = stackalloc (int, int)[1];
                int dec = DecodeMultiArray(srcBuf, src, srcEnd, dstBuf, dstOff, dstEnd, arrs, out int totalSize, forceCopy: true, scratchBuf, scratchOff);
                if (totalSize != dstSize)
                    throw new InvalidDataException($"Recursive multi-array output {totalSize} != {dstSize}.");
                return dec;
            }
        }

        private int DecodeMultiArray(
            byte[] srcBuf, int srcOrg, int srcEnd,
            byte[] dstBuf, int dst, int dstEnd,
            Span<(int Offset, int Size)> arrayData,
            out int totalSizeOut,
            bool forceCopy,
            byte[] scratchBuf, int scratch)
        {
            int src = srcOrg;
            if (srcEnd - src < 4)
                throw new InvalidDataException("Truncated multi-array header.");

            int numArrays = srcBuf[src++];
            if ((numArrays & 0x80) == 0)
                throw new InvalidDataException("Missing multi-array marker bit.");
            numArrays &= 0x3F;

            int totalSize = 0;
            if (numArrays == 0)
            {
                for (int i = 0; i < arrayData.Length; i++)
                {
                    int chunkDst = dst;
                    int dec = DecodeBytes(srcBuf, src, srcEnd, dstBuf, ref chunkDst, out int decSize, dstEnd - dst, forceCopy, scratchBuf, scratch);
                    dst += decSize;
                    arrayData[i] = (chunkDst, decSize);
                    src += dec;
                    totalSize += decSize;
                }
                totalSizeOut = totalSize;
                return src - srcOrg;
            }

            int[] entropyDataOff = new int[63];
            int[] entropyDataSize = new int[63];
            int scratchCur = scratch;

            for (int i = 0; i < numArrays; i++)
            {
                int chunkDst = scratchCur;
                int dec = DecodeBytes(srcBuf, src, srcEnd, scratchBuf, ref chunkDst, out int decSize, scratchBuf.Length - scratchCur, forceCopy: true, scratchBuf, scratchCur);
                entropyDataOff[i] = chunkDst;
                entropyDataSize[i] = decSize;
                scratchCur += decSize;
                totalSize += decSize;
                src += dec;
            }
            totalSizeOut = totalSize;

            if (srcEnd - src < 3)
                throw new InvalidDataException("Truncated multi-array interval header.");
            int q = ReadLe16(srcBuf, src);
            src += 2;

            int numIndexes = PeekEntropyDecodedSize(srcBuf, src, srcEnd, totalSize);
            int numLens = numIndexes - arrayData.Length;

            int intervalLenLog2 = scratchCur;
            scratchCur += numIndexes;
            int intervalIndexes = scratchCur;
            scratchCur += numIndexes;

            if ((q & 0x8000) != 0)
            {
                int ii = intervalIndexes;
                int n = DecodeBytes(srcBuf, src, srcEnd, scratchBuf, ref ii, out int sizeOut, numIndexes, forceCopy: true, scratchBuf, scratchCur);
                if (sizeOut != numIndexes)
                    throw new InvalidDataException("Multi-array interval indexes size mismatch.");
                src += n;
                for (int i = 0; i < numIndexes; i++)
                {
                    byte t = scratchBuf[intervalIndexes + i];
                    scratchBuf[intervalLenLog2 + i] = (byte)(t >> 4);
                    scratchBuf[intervalIndexes + i] = (byte)(t & 0xF);
                }
                numLens = numIndexes;
            }
            else
            {
                int lenLog2ChunkSize = numIndexes - arrayData.Length;
                int ii = intervalIndexes;
                int n = DecodeBytes(srcBuf, src, srcEnd, scratchBuf, ref ii, out int sizeOut, numIndexes, forceCopy: true, scratchBuf, scratchCur);
                if (sizeOut != numIndexes)
                    throw new InvalidDataException("Multi-array interval indexes size mismatch.");
                src += n;

                int il = intervalLenLog2;
                n = DecodeBytes(srcBuf, src, srcEnd, scratchBuf, ref il, out sizeOut, lenLog2ChunkSize, forceCopy: true, scratchBuf, scratchCur);
                if (sizeOut != lenLog2ChunkSize)
                    throw new InvalidDataException("Multi-array interval lenlog2 size mismatch.");
                src += n;

                for (int i = 0; i < lenLog2ChunkSize; i++)
                {
                    if (scratchBuf[intervalLenLog2 + i] > 16)
                        throw new InvalidDataException("Multi-array interval lenlog2 > 16.");
                }
            }

            uint[] decodedIntervals = new uint[numLens];
            int varbitsCompLen = q & 0x3FFF;
            if (varbitsCompLen > srcEnd - src)
                throw new InvalidDataException("Multi-array varbits exceed input.");

            int f = src;
            uint bitsF = 0;
            int bitPosF = 24;
            int srcEndActual = src + varbitsCompLen;
            int b = srcEndActual;
            uint bitsB = 0;
            int bitPosB = 24;

            for (int i = 0; i < numLens / 2; i++)
            {
                bitsF |= ReadBe32Padded(srcBuf, f) >> (24 - bitPosF);
                f += (bitPosF + 7) >> 3;

                bitsB |= ReadLe32Padded(srcBuf, b - 4) >> (24 - bitPosB);
                b -= (bitPosB + 7) >> 3;

                int numBitsF = scratchBuf[intervalLenLog2 + i * 2];
                int numBitsB = scratchBuf[intervalLenLog2 + i * 2 + 1];

                bitsF = BitOperations.RotateLeft(bitsF | 1u, numBitsF);
                bitPosF += numBitsF - 8 * ((bitPosF + 7) >> 3);

                bitsB = BitOperations.RotateLeft(bitsB | 1u, numBitsB);
                bitPosB += numBitsB - 8 * ((bitPosB + 7) >> 3);

                uint valF = bitsF & BitMasks[numBitsF];
                bitsF &= ~BitMasks[numBitsF];

                uint valB = bitsB & BitMasks[numBitsB];
                bitsB &= ~BitMasks[numBitsB];

                decodedIntervals[i * 2] = valF;
                decodedIntervals[i * 2 + 1] = valB;
            }

            if ((numLens & 1) == 1)
            {
                bitsF |= ReadBe32Padded(srcBuf, f) >> (24 - bitPosF);
                int numBitsF = scratchBuf[intervalLenLog2 + numLens - 1];
                bitsF = BitOperations.RotateLeft(bitsF | 1u, numBitsF);
                decodedIntervals[numLens - 1] = bitsF & BitMasks[numBitsF];
            }

            if (scratchBuf[intervalIndexes + numIndexes - 1] != 0)
                throw new InvalidDataException("Multi-array interval indexes missing trailing 0.");

            int indi = 0;
            int leni = 0;
            bool incrementLeni = (q & 0x8000) != 0;

            for (int a = 0; a < arrayData.Length; a++)
            {
                int start = dst;
                while (true)
                {
                    int source = scratchBuf[intervalIndexes + indi++];
                    if (source == 0)
                        break;
                    if (source > numArrays || leni >= numLens)
                        throw new InvalidDataException("Multi-array source/interval out of bounds.");
                    int curLen = (int)decodedIntervals[leni++];
                    if (curLen > entropyDataSize[source - 1] || curLen > dstEnd - dst)
                        throw new InvalidDataException("Multi-array copy length out of bounds.");
                    Buffer.BlockCopy(scratchBuf, entropyDataOff[source - 1], dstBuf, dst, curLen);
                    entropyDataOff[source - 1] += curLen;
                    entropyDataSize[source - 1] -= curLen;
                    dst += curLen;
                }
                if (incrementLeni)
                    leni++;
                arrayData[a] = (start, dst - start);
            }

            if (indi != numIndexes || leni != numLens)
                throw new InvalidDataException("Multi-array did not consume all intervals.");
            for (int i = 0; i < numArrays; i++)
            {
                if (entropyDataSize[i] != 0)
                    throw new InvalidDataException("Multi-array left unconsumed source bytes.");
            }

            return srcEndActual - srcOrg;
        }

        private static int PeekEntropyDecodedSize(byte[] srcBuf, int src, int srcEnd, int destCapacity)
        {
            int chunkType = (srcBuf[src] >> 4) & 0x7;
            if (chunkType == 0)
            {
                int rawSize;
                if (srcBuf[src] >= 0x80)
                {
                    rawSize = ((srcBuf[src] << 8) | srcBuf[src + 1]) & 0xFFF;
                    src += 2;
                }
                else
                {
                    rawSize = (srcBuf[src] << 16) | (srcBuf[src + 1] << 8) | srcBuf[src + 2];
                    if ((rawSize & ~0x3FFFF) != 0)
                        throw new InvalidDataException("Invalid raw entropy peek header.");
                    src += 3;
                }
                if (rawSize > destCapacity || rawSize > srcEnd - src)
                    throw new InvalidDataException("Raw entropy peek out of bounds.");
                return rawSize;
            }
            if (chunkType >= 6)
                throw new InvalidDataException($"Invalid entropy chunkType {chunkType} in peek.");

            int srcSize, dstSize;
            if (srcBuf[src] >= 0x80)
            {
                int bits = (srcBuf[src] << 16) | (srcBuf[src + 1] << 8) | srcBuf[src + 2];
                srcSize = bits & 0x3FF;
                dstSize = srcSize + ((bits >> 10) & 0x3FF) + 1;
                src += 3;
            }
            else
            {
                uint bits = ReadBe32(srcBuf, src + 1);
                srcSize = (int)(bits & 0x3FFFFu);
                dstSize = (int)(((bits >> 18) | ((uint)srcBuf[src] << 14)) & 0x3FFFFu) + 1;
                src += 5;
            }
            if (srcSize > srcEnd - src || dstSize > destCapacity)
                throw new InvalidDataException("Entropy peek bounds invalid.");
            return dstSize;
        }

        private int DecodeRle(
            byte[] srcBuf, int src, int srcSize,
            byte[] dstBuf, int dstOff, int dstSize,
            byte[] scratchBuf, int scratchOff)
        {
            if (srcSize == 0)
                throw new InvalidDataException("Empty RLE stream.");
            if (srcSize == 1)
            {
                Array.Fill(dstBuf, srcBuf[src], dstOff, dstSize);
                return 1;
            }

            if (srcBuf[src] != 0)
            {
                int cmdDst = scratchOff;
                int n = DecodeBytes(srcBuf, src, src + srcSize, scratchBuf, ref cmdDst, out int decSize, scratchBuf.Length - scratchOff, forceCopy: true, scratchBuf, scratchOff);
                int tail = srcSize - n;
                Buffer.BlockCopy(srcBuf, src + n, scratchBuf, cmdDst + decSize, tail);
                DecodeRleUnpacked(scratchBuf, cmdDst, cmdDst + decSize + tail, dstBuf, dstOff, dstSize);
            }
            else
            {
                DecodeRleUnpacked(srcBuf, src + 1, src + srcSize, dstBuf, dstOff, dstSize);
            }
            return srcSize;
        }

        private static void DecodeRleUnpacked(
            byte[] cmdBuf, int cmdPtr, int cmdPtrEnd,
            byte[] dstBuf, int dst, int dstSize)
        {
            int dstEnd = dst + dstSize;
            byte rleByte = 0;

            while (cmdPtr < cmdPtrEnd)
            {
                int cmd = cmdBuf[cmdPtrEnd - 1];
                if (cmd == 0 || cmd > 0x2F)
                {
                    cmdPtrEnd--;
                    int bytesToCopy = (~cmd) & 0xF;
                    int bytesToRle = cmd >> 4;
                    if (bytesToCopy + bytesToRle > dstEnd - dst || bytesToCopy > cmdPtrEnd - cmdPtr)
                        throw new InvalidDataException("RLE short cmd out of bounds.");
                    Buffer.BlockCopy(cmdBuf, cmdPtr, dstBuf, dst, bytesToCopy);
                    cmdPtr += bytesToCopy;
                    dst += bytesToCopy;
                    Array.Fill(dstBuf, rleByte, dst, bytesToRle);
                    dst += bytesToRle;
                }
                else if (cmd >= 0x10)
                {
                    cmdPtrEnd -= 2;
                    int data = ReadLe16(cmdBuf, cmdPtrEnd) - 4096;
                    int bytesToCopy = data & 0x3F;
                    int bytesToRle = data >> 6;
                    if (bytesToCopy + bytesToRle > dstEnd - dst || bytesToCopy > cmdPtrEnd - cmdPtr)
                        throw new InvalidDataException("RLE medium cmd out of bounds.");
                    Buffer.BlockCopy(cmdBuf, cmdPtr, dstBuf, dst, bytesToCopy);
                    cmdPtr += bytesToCopy;
                    dst += bytesToCopy;
                    Array.Fill(dstBuf, rleByte, dst, bytesToRle);
                    dst += bytesToRle;
                }
                else if (cmd == 1)
                {
                    rleByte = cmdBuf[cmdPtr++];
                    cmdPtrEnd--;
                }
                else if (cmd >= 9)
                {
                    cmdPtrEnd -= 2;
                    int bytesToRle = (ReadLe16(cmdBuf, cmdPtrEnd) - 0x8FF) * 128;
                    if (bytesToRle > dstEnd - dst)
                        throw new InvalidDataException("RLE long fill out of bounds.");
                    Array.Fill(dstBuf, rleByte, dst, bytesToRle);
                    dst += bytesToRle;
                }
                else
                {
                    cmdPtrEnd -= 2;
                    int bytesToCopy = (ReadLe16(cmdBuf, cmdPtrEnd) - 511) * 64;
                    if (bytesToCopy > cmdPtrEnd - cmdPtr || bytesToCopy > dstEnd - dst)
                        throw new InvalidDataException("RLE long copy out of bounds.");
                    Buffer.BlockCopy(cmdBuf, cmdPtr, dstBuf, dst, bytesToCopy);
                    cmdPtr += bytesToCopy;
                    dst += bytesToCopy;
                }
            }

            if (cmdPtr != cmdPtrEnd || dst != dstEnd)
                throw new InvalidDataException("RLE stream did not terminate cleanly.");
        }

        private static int DecodeTans(
            byte[] srcBuf, int src, int srcSize,
            byte[] dstBuf, int dst, int dstSize)
        {
            if (srcSize < 8 || dstSize < 5)
                throw new InvalidDataException("Truncated tANS stream.");

            int srcEnd = src + srcSize;
            var br = new BitReader { Buf = srcBuf, P = src, PEnd = srcEnd, Bits = 0, BitPos = 24 };
            br.Refill();
            if (br.ReadBitNoRefill())
                throw new InvalidDataException("tANS reserved bit set.");

            int lBits = br.ReadBitsNoRefill(2) + 8;
            byte[] aTable = new byte[256];
            uint[] bTable = new uint[256];
            DecodeTansTable(ref br, lBits, aTable, bTable, out int aUsed, out int bUsed);

            src = br.P - (24 - br.BitPos) / 8;
            if (src >= srcEnd)
                throw new InvalidDataException("tANS table consumed entire stream.");

            TansLutEntry[] lut = InitTansLut(aTable, aUsed, bTable, bUsed, lBits);

            int lMask = (1 << lBits) - 1;
            ulong bitsF = ReadLe32Padded(srcBuf, src);
            src += 4;
            srcEnd -= 4;
            ulong bitsB = ReadBe32Padded(srcBuf, srcEnd);
            int bitPosF = 32;
            int bitPosB = 32;

            int[] state = new int[5];
            state[0] = (int)(bitsF & (ulong)lMask);
            state[1] = (int)(bitsB & (ulong)lMask);
            bitsF >>= lBits; bitPosF -= lBits;
            bitsB >>= lBits; bitPosB -= lBits;

            state[2] = (int)(bitsF & (ulong)lMask);
            state[3] = (int)(bitsB & (ulong)lMask);
            bitsF >>= lBits; bitPosF -= lBits;
            bitsB >>= lBits; bitPosB -= lBits;

            bitsF |= (ulong)ReadLe32Padded(srcBuf, src) << bitPosF;
            src += (31 - bitPosF) >> 3;
            bitPosF |= 24;

            state[4] = (int)(bitsF & (ulong)lMask);
            bitsF >>= lBits; bitPosF -= lBits;

            int ptrF = src - (bitPosF >> 3);
            bitPosF &= 7;
            int ptrB = srcEnd + (bitPosB >> 3);
            bitPosB &= 7;

            int dstEnd = dst + dstSize - 5;
            int step = 0;
            while (dst < dstEnd)
            {
                if (step < 5)
                {
                    if ((step & 1) == 0)
                    {
                        bitsF |= (ulong)ReadLe32Padded(srcBuf, ptrF) << bitPosF;
                        ptrF += (31 - bitPosF) >> 3;
                        bitPosF |= 24;
                    }
                    ref readonly TansLutEntry e = ref lut[state[step]];
                    dstBuf[dst++] = e.Symbol;
                    bitPosF -= e.BitsX;
                    state[step] = (int)(bitsF & e.X) + e.W;
                    bitsF >>= e.BitsX;
                }
                else
                {
                    if ((step & 1) == 1)
                    {
                        bitsB |= (ulong)ReadBe32Padded(srcBuf, ptrB - 4) << bitPosB;
                        ptrB -= (31 - bitPosB) >> 3;
                        bitPosB |= 24;
                    }
                    int si = step - 5;
                    ref readonly TansLutEntry e = ref lut[state[si]];
                    dstBuf[dst++] = e.Symbol;
                    bitPosB -= e.BitsX;
                    state[si] = (int)(bitsB & e.X) + e.W;
                    bitsB >>= e.BitsX;
                }
                step++;
                if (step == 10) step = 0;
            }

            if (ptrB + (bitPosF >> 3) + (bitPosB >> 3) != ptrF)
                throw new InvalidDataException("tANS pointer convergence mismatch.");

            for (int i = 0; i < 5; i++)
            {
                if ((state[i] & ~0xFF) != 0)
                    throw new InvalidDataException($"tANS final state out of byte range: 0x{state[i]:X}.");
                dstBuf[dstEnd + i] = (byte)state[i];
            }

            return srcSize;
        }

        private static void DecodeTansTable(
            ref BitReader bits, int lBits,
            byte[] aTable, uint[] bTable,
            out int aUsed, out int bUsed)
        {
            bits.Refill();
            int l = 1 << lBits;
            aUsed = 0;
            bUsed = 0;

            if (bits.ReadBitNoRefill())
            {
                int q = bits.ReadBitsNoRefill(3);
                int numSymbols = bits.ReadBitsNoRefill(8) + 1;
                int fluff = bits.ReadFluff(numSymbols);
                int totalRice = numSymbols + fluff;
                byte[] rice = new byte[512 + 16];

                var br2 = new BitReader2
                {
                    Buf = bits.Buf,
                    P = bits.P - ((24 - bits.BitPos + 7) >> 3),
                    PEnd = bits.PEnd,
                    BitPos = (bits.BitPos - 24) & 7,
                };
                DecodeGolombRiceLengths(rice.AsSpan(0, totalRice), ref br2);

                bits.BitPos = 24;
                bits.P = br2.P;
                bits.Bits = 0;
                bits.Refill();
                bits.Bits <<= br2.BitPos;
                bits.BitPos += br2.BitPos;

                List<HuffRange> ranges = ConvertToRanges(numSymbols, fluff, rice, ref bits);
                bits.Refill();

                int riceIdx = 0;
                int average = 6;
                int weightSum = 0;

                foreach (HuffRange ri in ranges)
                {
                    int symbol = ri.Symbol;
                    for (int i = 0; i < ri.Num; i++)
                    {
                        bits.Refill();
                        int nExtra = rice[riceIdx++] + q;
                        if (nExtra > 15)
                            throw new InvalidDataException($"tANS rice nExtra {nExtra} > 15.");
                        int v = bits.ReadBitsNoRefillZero(nExtra) + (1 << nExtra) - (1 << q);
                        int avgDiv4 = average >> 2;
                        int limit = 2 * avgDiv4;
                        if (v <= limit)
                            v = avgDiv4 + ((int)((uint)v >> 1) ^ -(v & 1));
                        if (limit > v)
                            limit = v;
                        v += 1;
                        average += limit - avgDiv4;
                        if (v == 1)
                            aTable[aUsed++] = (byte)symbol;
                        else if (v >= 2)
                            bTable[bUsed++] = (uint)((symbol << 16) + v);
                        weightSum += v;
                        symbol++;
                    }
                }
                if (weightSum != l)
                    throw new InvalidDataException($"tANS weight sum {weightSum} != {l}.");
            }
            else
            {
                bool[] seen = new bool[256];
                int count = bits.ReadBitsNoRefill(3) + 1;
                int bitsPerSym = BitOperations.Log2((uint)lBits) + 1;
                int maxDeltaBits = bits.ReadBitsNoRefill(bitsPerSym);
                if (maxDeltaBits == 0 || maxDeltaBits > lBits)
                    throw new InvalidDataException($"Invalid tANS maxDeltaBits {maxDeltaBits}.");

                int weight = 0;
                int totalWeights = 0;
                for (int i = 0; i < count; i++)
                {
                    bits.Refill();
                    int sym = bits.ReadBitsNoRefill(8);
                    if (seen[sym])
                        throw new InvalidDataException("Duplicate symbol in sparse tANS table.");
                    int delta = bits.ReadBitsNoRefill(maxDeltaBits);
                    weight += delta;
                    if (weight == 0)
                        throw new InvalidDataException("Zero weight in sparse tANS table.");
                    seen[sym] = true;
                    if (weight == 1)
                        aTable[aUsed++] = (byte)sym;
                    else
                        bTable[bUsed++] = (uint)((sym << 16) + weight);
                    totalWeights += weight;
                }

                bits.Refill();
                int lastSym = bits.ReadBitsNoRefill(8);
                if (seen[lastSym] || l - totalWeights < weight || l - totalWeights <= 1)
                    throw new InvalidDataException("Invalid final symbol in sparse tANS table.");
                bTable[bUsed++] = (uint)((lastSym << 16) + (l - totalWeights));

                Array.Sort(aTable, 0, aUsed);
                Array.Sort(bTable, 0, bUsed);
            }
        }

        private static TansLutEntry[] InitTansLut(byte[] aTable, int aUsed, uint[] bTable, int bUsed, int lBits)
        {
            int l = 1 << lBits;
            int slotsLeft = l - aUsed;
            int sa = slotsLeft >> 2;
            int[] pointers = new int[4];
            int sb = sa + ((slotsLeft & 3) > 0 ? 1 : 0);
            pointers[1] = sb;
            sb += sa + ((slotsLeft & 3) > 1 ? 1 : 0);
            pointers[2] = sb;
            sb += sa + ((slotsLeft & 3) > 2 ? 1 : 0);
            pointers[3] = sb;

            var lut = new TansLutEntry[l];
            for (int i = 0; i < aUsed; i++)
            {
                lut[slotsLeft + i] = new TansLutEntry
                {
                    W = 0,
                    BitsX = (byte)lBits,
                    X = (uint)((1 << lBits) - 1),
                    Symbol = aTable[i],
                };
            }

            int weightsSum = 0;
            for (int i = 0; i < bUsed; i++)
            {
                int weight = (int)(bTable[i] & 0xFFFFu);
                int symbol = (int)(bTable[i] >> 16);
                if (weight > 4)
                {
                    int symBits = BitOperations.Log2((uint)weight);
                    int z = lBits - symBits;
                    var le = new TansLutEntry
                    {
                        Symbol = (byte)symbol,
                        BitsX = (byte)z,
                        X = (uint)((1 << z) - 1),
                        W = (ushort)((l - 1) & (weight << z)),
                    };
                    ushort whatToAdd = (ushort)(1 << z);
                    int x = (1 << (symBits + 1)) - weight;

                    for (int j = 0; j < 4; j++)
                    {
                        int dst = pointers[j];
                        int y = (weight + ((weightsSum - j - 1) & 3)) >> 2;
                        if (x >= y)
                        {
                            for (int k = 0; k < y; k++)
                            {
                                lut[dst++] = le;
                                le.W += whatToAdd;
                            }
                            x -= y;
                        }
                        else
                        {
                            for (int k = 0; k < x; k++)
                            {
                                lut[dst++] = le;
                                le.W += whatToAdd;
                            }
                            z--;
                            whatToAdd >>= 1;
                            le.BitsX = (byte)z;
                            le.W = 0;
                            le.X >>= 1;
                            for (int k = 0; k < y - x; k++)
                            {
                                lut[dst++] = le;
                                le.W += whatToAdd;
                            }
                            x = weight;
                        }
                        pointers[j] = dst;
                    }
                }
                else
                {
                    uint bits = ((1u << weight) - 1u) << (weightsSum & 3);
                    bits |= bits >> 4;
                    int ww = weight;
                    for (int k = 0; k < weight; k++)
                    {
                        int idx = BitOperations.TrailingZeroCount(bits);
                        bits &= bits - 1;
                        int dst = pointers[idx]++;
                        int wBits = BitOperations.Log2((uint)ww);
                        lut[dst] = new TansLutEntry
                        {
                            Symbol = (byte)symbol,
                            BitsX = (byte)(lBits - wBits),
                            X = (uint)((1 << (lBits - wBits)) - 1),
                            W = (ushort)((l - 1) & (ww << (lBits - wBits))),
                        };
                        ww++;
                    }
                }
                weightsSum += weight;
            }
            return lut;
        }

        private static void UnpackOffsets(
            byte[] srcBuf, int src, int srcEnd,
            byte[] packedBuf, int packedOffsOff, int packedOffsExtraOff,
            int multiDistScale, int packedLenOff,
            int[] offsStream, int[] lenStream, bool excessFlag)
        {
            var bitsA = new BitReader { Buf = srcBuf, P = src, PEnd = srcEnd, Bits = 0, BitPos = 24 };
            bitsA.Refill();

            var bitsB = new BitReader { Buf = srcBuf, P = srcEnd, PEnd = src, Bits = 0, BitPos = 24 };
            bitsB.RefillBackwards();

            int u32LenStreamSize = 0;
            if (!excessFlag)
            {
                if (bitsB.Bits < 0x2000u)
                    throw new InvalidDataException("Invalid u32 length count prefix.");
                int n = bitsB.LeadingZeros();
                bitsB.BitPos += n;
                bitsB.Bits <<= n;
                bitsB.RefillBackwards();
                n += 1;
                u32LenStreamSize = (int)((bitsB.Bits >> (32 - n)) - 1u);
                bitsB.BitPos += n;
                bitsB.Bits <<= n;
                bitsB.RefillBackwards();
            }

            if (multiDistScale == 0)
            {
                for (int i = 0; i < offsStream.Length; i += 2)
                {
                    offsStream[i] = -bitsA.ReadDistance(packedBuf[packedOffsOff++]);
                    if (i + 1 < offsStream.Length)
                        offsStream[i + 1] = -bitsB.ReadDistanceB(packedBuf[packedOffsOff++]);
                }
            }
            else
            {
                for (int i = 0; i < offsStream.Length; i += 2)
                {
                    int cmd = packedBuf[packedOffsOff++];
                    if ((cmd >> 3) > 26)
                        throw new InvalidDataException("Invalid scaled offset command.");
                    int offs = ((8 + (cmd & 7)) << (cmd >> 3)) | bitsA.ReadMoreThan24Bits(cmd >> 3);
                    offsStream[i] = 8 - offs;
                    if (i + 1 < offsStream.Length)
                    {
                        cmd = packedBuf[packedOffsOff++];
                        if ((cmd >> 3) > 26)
                            throw new InvalidDataException("Invalid scaled offset command (B).");
                        offs = ((8 + (cmd & 7)) << (cmd >> 3)) | bitsB.ReadMoreThan24BitsB(cmd >> 3);
                        offsStream[i + 1] = 8 - offs;
                    }
                }
                if (multiDistScale != 1)
                {
                    for (int i = 0; i < offsStream.Length; i++)
                        offsStream[i] = offsStream[i] * multiDistScale - packedBuf[packedOffsExtraOff++];
                }
            }

            if (u32LenStreamSize > 512)
                throw new InvalidDataException($"u32 length stream size {u32LenStreamSize} > 512.");

            uint[] u32LenBuf = new uint[u32LenStreamSize];
            for (int i = 0; i < u32LenStreamSize; i++)
                u32LenBuf[i] = (uint)((i & 1) == 0 ? bitsA.ReadLength() : bitsB.ReadLengthB());

            bitsA.P -= (24 - bitsA.BitPos) >> 3;
            bitsB.P += (24 - bitsB.BitPos) >> 3;
            if (bitsA.P != bitsB.P)
                throw new InvalidDataException($"UnpackOffsets bitstreams did not meet: {bitsA.P} != {bitsB.P}.");

            int u32Idx = 0;
            for (int i = 0; i < lenStream.Length; i++)
            {
                uint v = packedBuf[packedLenOff++];
                if (v == 255)
                    v = u32LenBuf[u32Idx++] + 255u;
                lenStream[i] = (int)(v + 3u);
            }
            if (u32Idx != u32LenStreamSize)
                throw new InvalidDataException("UnpackOffsets did not consume all u32 lengths.");
        }

        private static void CopyAdd(byte[] dst, int dstOff, byte[] lit, int litOff, byte[] refBuf, int refOff, int len)
        {
            for (int i = 0; i < len; i++)
                dst[dstOff + i] = (byte)(lit[litOff + i] + refBuf[refOff + i]);
        }

        private static void RepeatCopy(byte[] buf, int dstOff, int srcOff, int len)
        {
            int dist = dstOff - srcOff;
            if (dist >= len)
            {
                Buffer.BlockCopy(buf, srcOff, buf, dstOff, len);
                return;
            }
            for (int i = 0; i < len; i++)
                buf[dstOff + i] = buf[srcOff + i];
        }

        private static int ReadLe16(byte[] buf, int off) => buf[off] | (buf[off + 1] << 8);

        private static int ReadLe24(byte[] buf, int off) => buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16);

        private static uint ReadBe32(byte[] buf, int off) =>
            ((uint)buf[off] << 24) | ((uint)buf[off + 1] << 16) | ((uint)buf[off + 2] << 8) | buf[off + 3];

        private static uint ReadLe32Padded(byte[] buf, int off)
        {
            if (off >= 0 && off + 4 <= buf.Length)
                return BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off, 4));
            uint v = 0;
            for (int i = 0; i < 4; i++)
            {
                int idx = off + i;
                if ((uint)idx < (uint)buf.Length)
                    v |= (uint)buf[idx] << (i * 8);
            }
            return v;
        }

        private static uint ReadBe32Padded(byte[] buf, int off)
        {
            if (off >= 0 && off + 4 <= buf.Length)
                return BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(off, 4));
            uint v = 0;
            for (int i = 0; i < 4; i++)
            {
                int idx = off + i;
                if ((uint)idx < (uint)buf.Length)
                    v |= (uint)buf[idx] << (24 - i * 8);
            }
            return v;
        }
    }
}
