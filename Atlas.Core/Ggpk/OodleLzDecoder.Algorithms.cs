namespace Atlas.Core.Ggpk;

public static partial class OodleLzDecoder
{
    private sealed partial class DecoderState
    {
        // ---------------------------------------------------------------------
        // Kraken (0x06)
        // ---------------------------------------------------------------------

        private void ProcessKraken(int mode, int src, int srcUsed, int dst, int dstSize)
        {
            if (mode > 1)
                throw new InvalidDataException($"Invalid Kraken mode {mode}.");

            int srcEnd = src + srcUsed;
            int offset = dst - _outBase;
            int scratchCur = 0;
            if (srcEnd - src < 13)
                throw new InvalidDataException("Truncated Kraken table.");

            int dstStart = dst;
            if (offset == 0)
            {
                Buffer.BlockCopy(_input, src, _output, dst, 8);
                dst += 8;
                src += 8;
            }

            int flag = _input[src];
            if ((flag & 0x80) != 0)
                throw new InvalidDataException($"Unsupported Kraken flag 0x{flag:X2}.");

            int litOff = scratchCur;
            src += DecodeBytes(_input, src, srcEnd, _scratch, ref litOff, out int litSize, dstSize, forceCopy: true, _scratch, scratchCur);
            scratchCur += litSize;

            int cmdOff = scratchCur;
            src += DecodeBytes(_input, src, srcEnd, _scratch, ref cmdOff, out int cmdSize, dstSize, forceCopy: true, _scratch, scratchCur);
            scratchCur += cmdSize;

            if (srcEnd - src < 3)
                throw new InvalidDataException("Truncated Kraken offset stream.");

            int offsScaling = 0;
            int packedOffsExtraOff = -1;
            int packedOffsOff;
            int offsSize;
            if ((_input[src] & 0x80) != 0)
            {
                offsScaling = _input[src++] - 127;
                packedOffsOff = scratchCur;
                src += DecodeBytes(_input, src, srcEnd, _scratch, ref packedOffsOff, out offsSize, cmdSize, forceCopy: true, _scratch, scratchCur);
                scratchCur += offsSize;
                if (offsScaling != 1)
                {
                    packedOffsExtraOff = scratchCur;
                    src += DecodeBytes(_input, src, srcEnd, _scratch, ref packedOffsExtraOff, out int extraSize, offsSize, forceCopy: true, _scratch, scratchCur);
                    if (extraSize != offsSize)
                        throw new InvalidDataException("Kraken extra offset size mismatch.");
                    scratchCur += extraSize;
                }
            }
            else
            {
                packedOffsOff = scratchCur;
                src += DecodeBytes(_input, src, srcEnd, _scratch, ref packedOffsOff, out offsSize, cmdSize, forceCopy: true, _scratch, scratchCur);
                scratchCur += offsSize;
            }

            int packedLenOff = scratchCur;
            src += DecodeBytes(_input, src, srcEnd, _scratch, ref packedLenOff, out int lenSize, dstSize >> 2, forceCopy: true, _scratch, scratchCur);

            int[] offsStream = new int[offsSize];
            int[] lenStream = new int[lenSize];
            UnpackOffsets(_input, src, srcEnd, _scratch, packedOffsOff, packedOffsExtraOff, offsScaling, packedLenOff, offsStream, lenStream, excessFlag: false);

            int dstEnd = dstStart + dstSize;
            int cmdCur = cmdOff;
            int cmdEnd = cmdOff + cmdSize;
            int litCur = litOff;
            int litEnd = litOff + litSize;
            int lenIdx = 0;
            int offsIdx = 0;

            int[] recentOffs = new int[7];
            recentOffs[3] = -8;
            recentOffs[4] = -8;
            recentOffs[5] = -8;
            int lastOffset = -8;
            bool addMode = mode == 0;

            while (cmdCur < cmdEnd)
            {
                int f = _scratch[cmdCur++];
                int litLen = f & 3;
                int offsIndex = f >> 6;
                int matchLen = (f >> 2) & 0xF;

                if (litLen == 3)
                    litLen = lenStream[lenIdx++];

                recentOffs[6] = offsIdx < offsStream.Length ? offsStream[offsIdx] : 0;

                if (addMode)
                    CopyAdd(_output, dst, _scratch, litCur, _output, dst + lastOffset, litLen);
                else
                    Buffer.BlockCopy(_scratch, litCur, _output, dst, litLen);
                dst += litLen;
                litCur += litLen;

                int curOff = recentOffs[offsIndex + 3];
                for (int k = 2; k >= 0; k--)
                    recentOffs[offsIndex + 1 + k] = recentOffs[offsIndex + k];
                recentOffs[3] = curOff;
                lastOffset = curOff;
                if (offsIndex == 3)
                    offsIdx++;

                int copyFrom = dst + curOff;
                if (matchLen != 15)
                    matchLen += 2;
                else
                    matchLen = 14 + lenStream[lenIdx++];

                RepeatCopy(_output, dst, copyFrom, matchLen);
                dst += matchLen;
            }

            if (offsIdx != offsStream.Length || lenIdx != lenStream.Length)
                throw new InvalidDataException("Kraken unconsumed offset/length entries.");

            int finalLen = dstEnd - dst;
            if (finalLen != litEnd - litCur)
                throw new InvalidDataException($"Kraken final literal mismatch: {finalLen} != {litEnd - litCur}.");

            if (addMode)
                CopyAdd(_output, dst, _scratch, litCur, _output, dst + lastOffset, finalLen);
            else
                Buffer.BlockCopy(_scratch, litCur, _output, dst, finalLen);
        }

        // ---------------------------------------------------------------------
        // Mermaid / Selkie (0x0A)
        // ---------------------------------------------------------------------

        private void ProcessMermaid(int mode, int src, int srcUsed, int dst, int dstSize)
        {
            if (mode > 1)
                throw new InvalidDataException($"Invalid Mermaid mode {mode}.");

            int srcEnd = src + srcUsed;
            int offset = dst - _outBase;
            int tmpCur = 0;

            if (srcEnd - src < 10)
                throw new InvalidDataException("Truncated Mermaid table.");

            if (offset == 0)
            {
                Buffer.BlockCopy(_input, src, _output, dst, 8);
                src += 8;
            }

            int litOff = tmpCur;
            src += DecodeBytes(_input, src, srcEnd, _tmp, ref litOff, out int litSize, dstSize, forceCopy: true, _scratch, 0);
            int litEnd = litOff + litSize;
            tmpCur += litSize;

            int cmdOff = tmpCur;
            src += DecodeBytes(_input, src, srcEnd, _tmp, ref cmdOff, out int cmdSize, dstSize, forceCopy: true, _scratch, 0);
            tmpCur += cmdSize;

            int cmd2OffsEnd = cmdSize;
            int cmd2Offs;
            if (dstSize <= 0x10000)
            {
                cmd2Offs = cmdSize;
            }
            else
            {
                if (srcEnd - src < 2)
                    throw new InvalidDataException("Truncated Mermaid cmd2 split.");
                cmd2Offs = ReadLe16(_input, src);
                src += 2;
                if (cmd2Offs > cmd2OffsEnd)
                    throw new InvalidDataException("Invalid Mermaid cmd2 split.");
            }

            if (srcEnd - src < 2)
                throw new InvalidDataException("Truncated Mermaid off16 count.");
            int off16Count = ReadLe16(_input, src);
            src += 2;

            ushort[] off16Stream;
            if (off16Count == 0xFFFF)
            {
                int scratchCur = 0;
                int hiOff = scratchCur;
                src += DecodeBytes(_input, src, srcEnd, _scratch, ref hiOff, out int hiCount, dstSize >> 1, forceCopy: true, _scratch, 0);
                scratchCur += hiCount;

                int loOff = scratchCur;
                src += DecodeBytes(_input, src, srcEnd, _scratch, ref loOff, out int loCount, dstSize >> 1, forceCopy: true, _scratch, 0);
                if (loCount != hiCount)
                    throw new InvalidDataException("Mermaid off16 lo/hi count mismatch.");
                off16Stream = new ushort[loCount];
                for (int i = 0; i < loCount; i++)
                    off16Stream[i] = (ushort)(_scratch[loOff + i] | (_scratch[hiOff + i] << 8));
            }
            else
            {
                if (srcEnd - src < off16Count * 2)
                    throw new InvalidDataException("Truncated Mermaid raw off16 table.");
                off16Stream = new ushort[off16Count];
                for (int i = 0; i < off16Count; i++)
                {
                    off16Stream[i] = (ushort)ReadLe16(_input, src);
                    src += 2;
                }
            }

            if (srcEnd - src < 3)
                throw new InvalidDataException("Truncated Mermaid off32 header.");
            int off32Hdr = ReadLe24(_input, src);
            src += 3;

            uint[] off32Stream1 = Array.Empty<uint>();
            uint[] off32Stream2 = Array.Empty<uint>();
            if (off32Hdr != 0)
            {
                int s1 = off32Hdr >> 12;
                int s2 = off32Hdr & 0xFFF;
                if (s1 == 4095)
                {
                    s1 = ReadLe16(_input, src);
                    src += 2;
                }
                if (s2 == 4095)
                {
                    s2 = ReadLe16(_input, src);
                    src += 2;
                }
                off32Stream1 = ReadMermaidFarOffsets(_input, ref src, srcEnd, s1, offset);
                off32Stream2 = ReadMermaidFarOffsets(_input, ref src, srcEnd, s2, offset + 0x10000);
            }

            int lengthStream = src;
            int litCur = litOff;
            int off16Idx = 0;
            int savedDist = -8;
            int remDst = dstSize;
            int dstCur = dst;
            bool addMode = mode == 0;

            for (int iter = 0; iter < 2 && remDst > 0; iter++)
            {
                int curSize = Math.Min(remDst, 0x10000);
                int cmdCur = iter == 0 ? cmdOff : cmdOff + cmd2Offs;
                int cmdEnd = iter == 0 ? cmdOff + cmd2Offs : cmdOff + cmd2OffsEnd;
                uint[] off32 = iter == 0 ? off32Stream1 : off32Stream2;
                int off32Idx = 0;

                int dstBegin = dstCur;
                int dstEnd = dstCur + curSize;
                int d = dstCur + ((offset == 0 && iter == 0) ? 8 : 0);
                int recentOffs = savedDist;

                while (cmdCur < cmdEnd)
                {
                    int cmd = _tmp[cmdCur++];
                    if (cmd >= 24)
                    {
                        int litLen = cmd & 7;
                        if (addMode)
                            CopyAdd(_output, d, _tmp, litCur, _output, d + recentOffs, litLen);
                        else
                            Buffer.BlockCopy(_tmp, litCur, _output, d, litLen);
                        d += litLen;
                        litCur += litLen;
                        if ((cmd >> 7) == 0)
                            recentOffs = -(int)off16Stream[off16Idx++];
                        int matchLen = (cmd >> 3) & 0xF;
                        RepeatCopy(_output, d, d + recentOffs, matchLen);
                        d += matchLen;
                    }
                    else if (cmd > 2)
                    {
                        int len = cmd + 5;
                        int offsPtr = dstBegin - (int)off32[off32Idx++];
                        recentOffs = offsPtr - d;
                        RepeatCopy(_output, d, offsPtr, len);
                        d += len;
                    }
                    else if (cmd == 0)
                    {
                        int len = ReadMermaidExtLen(_input, ref lengthStream, srcEnd) + 64;
                        if (addMode)
                            CopyAdd(_output, d, _tmp, litCur, _output, d + recentOffs, len);
                        else
                            Buffer.BlockCopy(_tmp, litCur, _output, d, len);
                        d += len;
                        litCur += len;
                    }
                    else if (cmd == 1)
                    {
                        int len = ReadMermaidExtLen(_input, ref lengthStream, srcEnd) + 91;
                        int offsPtr = d - off16Stream[off16Idx++];
                        recentOffs = offsPtr - d;
                        RepeatCopy(_output, d, offsPtr, len);
                        d += len;
                    }
                    else // cmd == 2
                    {
                        int len = ReadMermaidExtLen(_input, ref lengthStream, srcEnd) + 29;
                        int offsPtr = dstBegin - (int)off32[off32Idx++];
                        recentOffs = offsPtr - d;
                        RepeatCopy(_output, d, offsPtr, len);
                        d += len;
                    }
                }

                int finalLen = dstEnd - d;
                if (addMode)
                    CopyAdd(_output, d, _tmp, litCur, _output, d + recentOffs, finalLen);
                else
                    Buffer.BlockCopy(_tmp, litCur, _output, d, finalLen);
                litCur += finalLen;

                savedDist = recentOffs;
                dstCur += curSize;
                remDst -= curSize;
            }

            if (lengthStream != srcEnd)
                throw new InvalidDataException($"Mermaid lengthStream end {lengthStream} != {srcEnd}.");
            if (litCur != litEnd)
                throw new InvalidDataException($"Mermaid litStream end {litCur} != {litEnd}.");
        }

        private static int ReadMermaidExtLen(byte[] buf, ref int pos, int end)
        {
            if (pos >= end)
                throw new InvalidDataException("Truncated Mermaid extended length.");
            int len = buf[pos++];
            if (len > 251)
            {
                if (end - pos < 2)
                    throw new InvalidDataException("Truncated Mermaid 16-bit extended length.");
                len += ReadLe16(buf, pos) * 4;
                pos += 2;
            }
            return len;
        }

        private static uint[] ReadMermaidFarOffsets(byte[] buf, ref int src, int srcEnd, int count, int maxOffset)
        {
            uint[] result = new uint[count];
            if (maxOffset < 0xC00000 - 1)
            {
                for (int i = 0; i < count; i++)
                {
                    if (srcEnd - src < 3)
                        throw new InvalidDataException("Truncated Mermaid far offset.");
                    uint off = (uint)ReadLe24(buf, src);
                    src += 3;
                    if (off > (uint)maxOffset)
                        throw new InvalidDataException($"Mermaid far offset {off} > {maxOffset}.");
                    result[i] = off;
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    if (srcEnd - src < 3)
                        throw new InvalidDataException("Truncated Mermaid far offset (4-byte).");
                    uint off = (uint)ReadLe24(buf, src);
                    src += 3;
                    if (off >= 0xC00000u)
                    {
                        if (src >= srcEnd)
                            throw new InvalidDataException("Truncated Mermaid far offset high byte.");
                        off += (uint)buf[src++] << 22;
                    }
                    if (off > (uint)maxOffset)
                        throw new InvalidDataException($"Mermaid far offset {off} > {maxOffset}.");
                    result[i] = off;
                }
            }
            return result;
        }

        // ---------------------------------------------------------------------
        // Leviathan (0x0C)
        // ---------------------------------------------------------------------

        private void ProcessLeviathan(int mode, int src, int srcUsed, int dst, int dstSize)
        {
            if (mode > 5)
                throw new InvalidDataException($"Invalid Leviathan mode {mode}.");

            int srcEnd = src + srcUsed;
            int offset = dst - _outBase;
            int tmpCur = 0;
            if (srcEnd - src < 13)
                throw new InvalidDataException("Truncated Leviathan table.");

            int dstStart = dst;
            if (offset == 0)
            {
                Buffer.BlockCopy(_input, src, _output, dst, 8);
                src += 8;
            }

            int offsScaling = 0;
            int packedOffsExtraOff = -1;
            int offsLimit = dstSize / 3;
            int packedOffsOff;
            int offsSize;

            if ((_input[src] & 0x80) == 0)
            {
                packedOffsOff = tmpCur;
                src += DecodeBytes(_input, src, srcEnd, _tmp, ref packedOffsOff, out offsSize, offsLimit, forceCopy: true, _scratch, 0);
                tmpCur += offsSize;
            }
            else
            {
                offsScaling = _input[src++] - 127;
                packedOffsOff = tmpCur;
                src += DecodeBytes(_input, src, srcEnd, _tmp, ref packedOffsOff, out offsSize, offsLimit, forceCopy: true, _scratch, 0);
                tmpCur += offsSize;
                if (offsScaling != 1)
                {
                    packedOffsExtraOff = tmpCur;
                    src += DecodeBytes(_input, src, srcEnd, _tmp, ref packedOffsExtraOff, out int extraSize, offsLimit, forceCopy: true, _scratch, 0);
                    if (extraSize != offsSize)
                        throw new InvalidDataException("Leviathan extra offset size mismatch.");
                    tmpCur += extraSize;
                }
            }

            int packedLenOff = tmpCur;
            src += DecodeBytes(_input, src, srcEnd, _tmp, ref packedLenOff, out int lenSize, dstSize / 5, forceCopy: true, _scratch, 0);
            tmpCur += lenSize;

            var litStreams = new (int Offset, int Size)[16];
            int litTotal;
            if (mode <= 1)
            {
                int outOff = tmpCur;
                src += DecodeBytes(_input, src, srcEnd, _tmp, ref outOff, out litTotal, dstSize, forceCopy: true, _scratch, 0);
                litStreams[0] = (outOff, litTotal);
            }
            else
            {
                int arrayCount = mode == 2 ? 2 : mode == 3 ? 4 : 16;
                src += DecodeMultiArray(_input, src, srcEnd, _tmp, tmpCur, _tmp.Length, litStreams.AsSpan(0, arrayCount), out litTotal, forceCopy: true, _scratch, 0);
            }
            tmpCur += litTotal;

            if (src >= srcEnd)
                throw new InvalidDataException("Truncated Leviathan command stream.");

            var multiCmd = new (int Offset, int Size)[8];
            int singleCmdOff = -1;
            int cmdSize;
            byte flag = _input[src];
            if ((flag & 0x80) == 0)
            {
                int outOff = tmpCur;
                src += DecodeBytes(_input, src, srcEnd, _tmp, ref outOff, out cmdSize, dstSize, forceCopy: true, _scratch, 0);
                singleCmdOff = outOff;
                tmpCur += cmdSize;
            }
            else
            {
                if (flag != 0x83)
                    throw new InvalidDataException($"Unexpected Leviathan multi-cmd flag 0x{flag:X2}.");
                src++;
                src += DecodeMultiArray(_input, src, srcEnd, _tmp, tmpCur, _tmp.Length, multiCmd, out cmdSize, forceCopy: true, _scratch, 0);
                tmpCur += cmdSize;
            }

            int[] offsStream = new int[offsSize];
            int[] lenStream = new int[lenSize];
            UnpackOffsets(_input, src, srcEnd, _tmp, packedOffsOff, packedOffsExtraOff, offsScaling, packedLenOff, offsStream, lenStream, excessFlag: false);

            int d = offset == 0 ? dstStart + 8 : dstStart;
            int dstEnd = dstStart + dstSize;
            int lenFront = 0;
            int lenBack = lenStream.Length;
            int offsIdx = 0;

            int[] recentOffs = new int[16];
            for (int i = 8; i <= 14; i++) recentOffs[i] = -8;
            int lastOffset = -8;

            int lit0 = litStreams[0].Offset;
            int litLam = litStreams[1].Offset;
            int[] litSubAnd = new int[16];
            byte[] o1Next = new byte[16];
            int[] o1Streams = new int[16];
            if (mode == 3)
            {
                for (int i = 0; i < 4; i++)
                    litSubAnd[i] = litStreams[(i - dstStart) & 3].Offset;
            }
            else if (mode == 5)
            {
                for (int i = 0; i < 16; i++)
                    litSubAnd[i] = litStreams[(i - dstStart) & 15].Offset;
            }
            else if (mode == 4)
            {
                for (int i = 0; i < 16; i++)
                {
                    int p = litStreams[i].Offset;
                    o1Next[i] = litStreams[i].Size > 0 ? _tmp[p] : (byte)0;
                    o1Streams[i] = p + 1;
                }
            }

            bool useMultiCmd = singleCmdOff < 0;
            int[] multiCmdPtr = new int[8];
            int cmdCur = singleCmdOff;
            int cmdEnd = singleCmdOff + cmdSize;
            int cmdLeft = cmdSize;
            if (useMultiCmd)
            {
                for (int i = 0; i < 8; i++)
                    multiCmdPtr[i] = multiCmd[(i - dstStart) & 7].Offset;
            }

            while (true)
            {
                int cmd;
                if (useMultiCmd)
                {
                    if (cmdLeft == 0)
                        break;
                    cmdLeft--;
                    int slot = d & 7;
                    cmd = _tmp[multiCmdPtr[slot]++];
                }
                else
                {
                    if (cmdCur >= cmdEnd)
                        break;
                    cmd = _tmp[cmdCur++];
                }

                int offsIndex = cmd >> 5;
                int matchLen = (cmd & 7) + 2;
                recentOffs[15] = offsIdx < offsStream.Length ? offsStream[offsIdx] : 0;

                int litCmd = (cmd >> 3) & 3;
                if (litCmd != 0)
                {
                    int litLen = litCmd == 3 ? (lenStream[lenFront++] & 0xFFFFFF) : litCmd;
                    switch (mode)
                    {
                        case 0:
                            CopyAdd(_output, d, _tmp, lit0, _output, d + lastOffset, litLen);
                            d += litLen;
                            lit0 += litLen;
                            break;
                        case 1:
                            Buffer.BlockCopy(_tmp, lit0, _output, d, litLen);
                            d += litLen;
                            lit0 += litLen;
                            break;
                        case 2:
                            _output[d] = (byte)(_tmp[litLam++] + _output[d + lastOffset]);
                            d++;
                            litLen--;
                            CopyAdd(_output, d, _tmp, lit0, _output, d + lastOffset, litLen);
                            d += litLen;
                            lit0 += litLen;
                            break;
                        case 3:
                            for (int k = 0; k < litLen; k++)
                            {
                                int s = d & 3;
                                _output[d] = (byte)(_tmp[litSubAnd[s]++] + _output[d + lastOffset]);
                                d++;
                            }
                            break;
                        case 4:
                            {
                                byte ctx = _output[d - 1];
                                for (int k = 0; k < litLen; k++)
                                {
                                    int s = ctx >> 4;
                                    ctx = o1Next[s];
                                    _output[d++] = ctx;
                                    int np = o1Streams[s]++;
                                    if (np < _tmp.Length) o1Next[s] = _tmp[np];
                                }
                            }
                            break;
                        case 5:
                            for (int k = 0; k < litLen; k++)
                            {
                                int s = d & 15;
                                _output[d] = (byte)(_tmp[litSubAnd[s]++] + _output[d + lastOffset]);
                                d++;
                            }
                            break;
                    }
                }

                int curOff = recentOffs[offsIndex + 8];
                for (int k = 7; k >= 0; k--)
                    recentOffs[offsIndex + 1 + k] = recentOffs[offsIndex + k];
                recentOffs[8] = curOff;
                lastOffset = curOff;
                if (offsIndex == 7)
                    offsIdx++;

                int copyFrom = d + curOff;
                if (copyFrom < _outBase)
                    throw new InvalidDataException($"Leviathan copy offset underflow: {copyFrom} < {_outBase}.");

                if (matchLen == 9)
                    matchLen = lenStream[--lenBack] + 6;

                RepeatCopy(_output, d, copyFrom, matchLen);
                d += matchLen;
            }

            if (offsIdx != offsStream.Length || lenFront != lenBack)
                throw new InvalidDataException($"Leviathan unconsumed streams: offs {offsIdx}/{offsStream.Length}, len {lenFront}/{lenBack}.");

            if (d < dstEnd)
            {
                int finalLen = dstEnd - d;
                switch (mode)
                {
                    case 0:
                        CopyAdd(_output, d, _tmp, lit0, _output, d + lastOffset, finalLen);
                        break;
                    case 1:
                        Buffer.BlockCopy(_tmp, lit0, _output, d, finalLen);
                        break;
                    case 2:
                        _output[d] = (byte)(_tmp[litLam++] + _output[d + lastOffset]);
                        d++;
                        finalLen--;
                        CopyAdd(_output, d, _tmp, lit0, _output, d + lastOffset, finalLen);
                        break;
                    case 3:
                        for (int k = 0; k < finalLen; k++)
                        {
                            int s = d & 3;
                            _output[d] = (byte)(_tmp[litSubAnd[s]++] + _output[d + lastOffset]);
                            d++;
                        }
                        break;
                    case 4:
                        {
                            byte ctx = _output[d - 1];
                            for (int k = 0; k < finalLen; k++)
                            {
                                int s = ctx >> 4;
                                ctx = o1Next[s];
                                _output[d++] = ctx;
                                int np = o1Streams[s]++;
                                if (np < _tmp.Length) o1Next[s] = _tmp[np];
                            }
                        }
                        break;
                    case 5:
                        for (int k = 0; k < finalLen; k++)
                        {
                            int s = d & 15;
                            _output[d] = (byte)(_tmp[litSubAnd[s]++] + _output[d + lastOffset]);
                            d++;
                        }
                        break;
                }
            }
            else if (d != dstEnd)
            {
                throw new InvalidDataException($"Leviathan output overrun: {d} > {dstEnd}.");
            }
        }
    }
}

/// <summary>
/// <see cref="IBundleCodec"/> backed by the pure-C# <see cref="OodleLzDecoder"/>.
/// Decompresses Kraken/Mermaid/Selkie/Leviathan/raw chunks and encodes writes
/// using valid uncompressed OodleLZ frames (0xCC 0x06) requiring no external DLL.
/// </summary>
public sealed class OodleBundleCodec : IBundleCodec
{
    public string Name => "oodle";

    public byte[] Compress(ReadOnlySpan<byte> data) => OodleLzDecoder.EncodeUncompressed(data);

    public byte[] Decompress(ReadOnlySpan<byte> data, int expectedSize) =>
        OodleLzDecoder.Decompress(data, expectedSize);
}
