namespace T6.Content;

/// <summary>
/// LZO1X decompressor used for IPAK DATA chunk commands of type 1.
/// </summary>
/// <remarks>
/// Retail: <c>lzopro_lzo1x_decompress</c> (CoDMPServer_s_PC 0x008c5df0, gfx_d3d:minilzo.obj), called by
/// IPak_ReadImageData (t6mp 0x00785320) with <c>*out_len = dstSize - out</c> and its return value ignored.
/// Transcribed statement for statement from the recovered body in
/// <c>E:\GitHub\BlackOps2\Engine\Modules\gfx_d3d_minilzo.obj_3513ed2a\source.cpp</c>, which is the LZO1X-1 bitstream
/// that retail's jump-table dispatch implements (the recovered project verified it against every index entry of
/// base.ipak / dlc1.ipak / dlc0_load_mp.ipak / dlczm0_load_zm.ipak). C gotos into the nested match loop are expressed
/// as an explicit state machine; the control flow is otherwise unchanged.
/// Retail performs no bounds checks. Every read past the input, write past the output, or look-behind before the
/// output start here throws <see cref="InvalidDataException"/> instead of corrupting memory. The end-of-stream
/// marker must be reached exactly at the end of the input (retail's LZO_E_OK, return 0); input left over (-8) or
/// consumed past its end (-4) is rejected as corrupt data.
/// </remarks>
internal static class T6Lzo1x
{
    enum State { Top, FirstLiteralRun, Match, MatchDone, MatchNext }

    /// <summary>Decompresses <paramref name="input"/> into <paramref name="output"/>; returns the bytes written.</summary>
    public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int ip = 0;
        int op = 0;
        int mPos;
        uint t;
        State state;

        if (In(input, ip) > 0x11)
        {
            t = (uint)In(input, ip) - 0x11;
            ip++;
            if (t < 4)
            {
                state = State.MatchNext;
            }
            else
            {
                CopyLiterals(input, ref ip, output, ref op, t);
                state = State.FirstLiteralRun;
            }
        }
        else
        {
            t = 0;
            state = State.Top;
        }

        while (true)
        {
            switch (state)
            {
                case State.Top:
                    t = (uint)In(input, ip++);
                    if (t > 0xf)
                    {
                        state = State.Match;
                        break;
                    }
                    if (t == 0)
                    {
                        while (In(input, ip) == 0)
                        {
                            t += 0xff;
                            ip++;
                        }
                        t += 0xf + (uint)In(input, ip++);
                    }
                    CopyLiterals(input, ref ip, output, ref op, t + 3);
                    state = State.FirstLiteralRun;
                    break;

                case State.FirstLiteralRun:
                    t = (uint)In(input, ip++);
                    if (t > 0xf)
                    {
                        state = State.Match;
                        break;
                    }
                    mPos = op - (1 + 0x0800) - (int)(t >> 2) - (In(input, ip++) << 2);
                    CopyMatch(output, ref op, mPos, 3);
                    state = State.MatchDone;
                    break;

                case State.Match:
                    if (t > 0x3f)
                    {
                        mPos = op - 1 - (int)((t >> 2) & 7) - (In(input, ip++) << 3);
                        t = (t >> 5) - 1;
                    }
                    else if (t > 0x1f)
                    {
                        t &= 0x1f;
                        if (t == 0)
                        {
                            while (In(input, ip) == 0)
                            {
                                t += 0xff;
                                ip++;
                            }
                            t += 0x1f + (uint)In(input, ip++);
                        }
                        mPos = op - 1 - ((In(input, ip) | (In(input, ip + 1) << 8)) >> 2);
                        ip += 2;
                    }
                    else if (t > 0xf)
                    {
                        mPos = op - (int)((t & 8) << 0xb);
                        t &= 7;
                        if (t == 0)
                        {
                            while (In(input, ip) == 0)
                            {
                                t += 0xff;
                                ip++;
                            }
                            t += 7 + (uint)In(input, ip++);
                        }
                        mPos -= (In(input, ip) | (In(input, ip + 1) << 8)) >> 2;
                        ip += 2;
                        if (mPos == op)
                        {
                            // eof_found
                            if (ip == input.Length)
                                return op;
                            throw new InvalidDataException(ip < input.Length
                                ? "LZO1X stream ended before its input (LZO_E_INPUT_NOT_CONSUMED)"
                                : "LZO1X stream overran its input (LZO_E_INPUT_OVERRUN)");
                        }
                        mPos -= 0x4000;
                    }
                    else
                    {
                        mPos = op - 1 - (int)(t >> 2) - (In(input, ip++) << 2);
                        CopyMatch(output, ref op, mPos, 2);
                        state = State.MatchDone;
                        break;
                    }
                    // Overlapping copies are legal and intended: byte at a time.
                    CopyMatch(output, ref op, mPos, t + 2);
                    state = State.MatchDone;
                    break;

                case State.MatchDone:
                    t = (uint)(In(input, ip - 2) & 3);
                    state = t == 0 ? State.Top : State.MatchNext;
                    break;

                case State.MatchNext:
                    CopyLiterals(input, ref ip, output, ref op, t);
                    t = (uint)In(input, ip++);
                    state = State.Match;
                    break;
            }
        }
    }

    static int In(ReadOnlySpan<byte> input, int ip)
    {
        if ((uint)ip >= (uint)input.Length)
            throw new InvalidDataException("LZO1X stream overran its input");
        return input[ip];
    }

    static void CopyLiterals(ReadOnlySpan<byte> input, ref int ip, Span<byte> output, ref int op, uint count)
    {
        if (count > (uint)(input.Length - ip))
            throw new InvalidDataException("LZO1X literal run overran its input");
        if (count > (uint)(output.Length - op))
            throw new InvalidDataException("LZO1X literal run overran its output");
        input.Slice(ip, (int)count).CopyTo(output[op..]);
        ip += (int)count;
        op += (int)count;
    }

    static void CopyMatch(Span<byte> output, ref int op, int mPos, uint count)
    {
        if (mPos < 0)
            throw new InvalidDataException("LZO1X match looked behind the output start");
        if (count > (uint)(output.Length - op))
            throw new InvalidDataException("LZO1X match overran its output");
        for (uint i = 0; i < count; ++i)
            output[op++] = output[mPos++];
    }
}
