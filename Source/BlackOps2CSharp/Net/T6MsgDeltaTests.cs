using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace T6.Game;

// ============================================================================
// Self-checking tests of the retail wire codec (T6Msg / T6MsgDelta / T6NetFields): no game install, no network.
//   BlackOps2CSharpTests net-codec [--seed N] [--rounds N]
// Every check is a round trip through the bytes: write (server view, from -> to), read (client view, on from) == to, where "==" is
// the retail criterion MSG_ValuesAreEqual (the client's copy is right when it quantises like the server's), plus bit-exact raw
// equality for every member that is coded without loss. There are NO retail wire vectors here: the retail routines are only
// available as the dedicated-server binary (not an allowed source) and as the client exes, whose code is encrypted, so the
// byte-for-byte proof against the retail writer is not part of this suite (see Docs/T6OnlinePlan.md, "Wire proof status").
// ============================================================================

public static class T6MsgDeltaTests
{
    internal sealed class Rig
    {
        public int Checks, Failures;
        public void Check(bool ok, string what)
        {
            ++Checks;
            if (ok)
                return;
            if (++Failures <= 25 || (Failures <= 400 && Failures % 20 == 0))
                Console.Error.WriteLine("FAIL: " + what);
        }
    }

    public static int Run(string[] args)
    {
        int seed = 20241130;
        int rounds = 1;
        for (int i = 0; i < args.Length - 1; ++i)
        {
            if (args[i] == "--seed") seed = int.Parse(args[i + 1]);
            if (args[i] == "--rounds") rounds = int.Parse(args[i + 1]);
        }
        var rig = new Rig();
        var rng = new Random(seed);
        var steps = new (string Name, Action<Rig, Random, int> Run)[]
        {
            ("layout", Layout),
            ("primitives", Primitives),
            ("huffman", Huffman),
            ("fields", FieldRoundTrips),
            ("entities", Entities),
            ("clients", Clients),
            ("matchstate", MatchState),
            ("playerstate", PlayerStates),
            ("usercmd", Usercmds),
        };
        foreach (var (name, run) in steps)
        {
            int before = rig.Failures, checksBefore = rig.Checks;
            for (int round = 0; round < rounds; ++round)
                run(rig, rng, round);
            Console.WriteLine($"net-codec {name,-12} {(rig.Failures == before ? "ok" : "FAILED")} ({rig.Checks - checksBefore} checks)");
        }
        Console.WriteLine($"net-codec: {rig.Checks} checks, {rig.Failures} failures (seed {seed})");
        return rig.Failures == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ lists

    readonly record struct ListDesc(string Name, T6NetFieldList List, int Size);

    static List<ListDesc> AllLists()
    {
        var lists = new List<ListDesc>();
        for (int t = 0; t < T6NetFields.EntityListCount; ++t)
            lists.Add(new($"entity[{t}] {T6NetFields.Entity[t].Name}", T6NetFields.Entity[t], GL.entityState_s.Size));
        lists.Add(new("clientState", T6NetFields.ClientState, GL.clientState_s.Size));
        lists.Add(new("actorState", T6NetFields.ActorState, T6MsgDelta.ActorStateSize));
        lists.Add(new("matchState", T6NetFields.MatchState, GL.MatchState.Size));
        lists.Add(new("playerState", T6NetFields.PlayerState, GL.playerState_s.Size));
        lists.Add(new("objective", T6NetFields.Objective, GL.objective_t.Size));
        lists.Add(new("hudElem", T6NetFields.HudElems, GL.hudelem_s.Size));
        return lists;
    }

    static void Layout(Rig rig, Random rng, int round)
    {
        foreach (var d in AllLists())
        {
            bool fits = true;
            foreach (var f in d.List.Fields)
                fits &= f.Offset >= 0 && f.Offset + f.Size <= d.Size && f.Size is 1 or 2 or 4 or 8;
            rig.Check(fits, $"{d.Name}: every member lies inside its struct image ({d.Size} bytes)");
            if (d.List.HasBitField)
                rig.Check(d.List.BitRows.Length >= d.List.RowSize * Math.Max(d.List.RowCount, 1), $"{d.Name}: bit rows cover RowCount");
        }
        // names against the generated GL offsets (the same PDB the tables' offsets were produced from)
        T6NetField[] entity = T6NetFields.Entity[0].Fields;
        rig.Check(entity[0].Name == "eType" && entity[0].Offset == GL.entityState_s.eType && entity[0].Bits == -58, "entity list member 0 is eType (the mask bit that carries the type)");
        foreach (var f in entity)
        {
            if (f.Name == "time2") rig.Check(f.Offset == GL.entityState_s.time2, "entity time2 offset");
            if (f.Name == "weapon") rig.Check(f.Offset == GL.entityState_s.weapon, "entity weapon offset");
            if (f.Name == "lerp.eFlags") rig.Check(f.Offset == GL.entityState_s.lerp + GL.LerpEntityState.eFlags, "entity eFlags offset");
        }
        foreach (var f in T6NetFields.PlayerState.Fields)
        {
            if (f.Name == "commandTime") rig.Check(f.Offset == GL.playerState_s.commandTime, "ps commandTime offset");
            if (f.Name == "origin[0]") rig.Check(f.Offset == GL.playerState_s.origin && f.Hint == 3, "ps origin offset / hint");
            if (f.Name == "eFlags") rig.Check(f.Offset == GL.playerState_s.eFlags, "ps eFlags offset");
            if (f.Name == "pm_type") rig.Check(f.Offset == GL.playerState_s.pm_type, "ps pm_type offset");
            if (f.Name == "viewlocked_entNum") rig.Check(f.Offset == GL.playerState_s.viewlocked_entNum, "ps viewlocked_entNum offset");
            if (f.Name == "vehicleState.flags") rig.Check(f.Offset == GL.playerState_s.vehicleState + GL.PlayerVehicleState.flags && f.Hint == 6, "ps vehicle flags offset / hint");
        }
        foreach (var f in T6NetFields.HudElems.Fields)
            if (f.Name == "type") rig.Check(f.Offset == GL.hudelem_s.type, "hudelem type offset");
        foreach (var f in T6NetFields.ClientState.Fields)
            if (f.Name == "score.kills") rig.Check(f.Offset < GL.clientState_s.Size, "clientState score.kills inside");
        rig.Check(T6NetFields.MsgHData.Length == 256 && T6NetFields.HuffmanCodes.Length == 257, "huffman tables have their size");
        double kraft = 0;
        foreach (string code in T6NetFields.HuffmanCodes)
            kraft += Math.Pow(2, -code.Length);
        rig.Check(Math.Abs(kraft - 1.0) < 1e-9, "the huffman code is complete (Kraft sum 1)");
    }


    // ------------------------------------------------------------------ message primitives

    static void Primitives(Rig rig, Random rng, int round)
    {
        // bits of every width, mixed with bytes through cursize exactly as retail does
        for (int trial = 0; trial < 200; ++trial)
        {
            var msg = new T6Msg(new byte[4096]);
            var ops = new List<(int Kind, int Value, int Width)>();
            for (int i = 0; i < 60; ++i)
            {
                int kind = rng.Next(0, 9);
                int width = rng.Next(1, 33);
                int value = rng.Next();
                if (width < 32) value &= (1 << width) - 1;
                ops.Add((kind, value, width));
                switch (kind)
                {
                    case 0: msg.WriteBits(value, width); break;
                    case 1: msg.WriteBit(value != 0); ops[^1] = (1, value != 0 ? 1 : 0, 1); break;
                    case 2: msg.WriteLong(value); break;
                    case 3: msg.WriteShort(value & 0x7fff); ops[^1] = (3, value & 0x7fff, 16); break;
                    case 4: msg.WriteByte(value & 0xff); ops[^1] = (4, value & 0xff, 8); break;
                    case 5: msg.WriteRiceGolomb((uint)(value & 0x3ff), 3 + (width & 7)); ops[^1] = (5, value & 0x3ff, 3 + (width & 7)); break;
                    case 6: msg.WriteExpGolomb0((uint)(value & 0xfffff)); ops[^1] = (6, value & 0xfffff, 0); break;
                    case 7: msg.WriteSignedExpGolomb(value - (1 << 30), 1 + (width & 7)); ops[^1] = (7, value - (1 << 30), 1 + (width & 7)); break;
                    case 8: msg.WriteValueNoXor(value, width); break;
                }
            }
            rig.Check(!msg.Overflowed, "primitives: no overflow while writing");
            var reader = new T6Msg();
            reader.InitReadOnly(msg.Data, msg.CurSize);
            bool same = true;
            foreach (var (kind, value, width) in ops)
            {
                switch (kind)
                {
                    case 0: same &= reader.ReadBits(width) == value; break;
                    case 1: same &= reader.ReadBit() == value; break;
                    case 2: same &= reader.ReadLong() == value; break;
                    case 3: same &= (ushort)reader.ReadShort() == (ushort)value; break;
                    case 4: same &= reader.ReadByte() == value; break;
                    case 5: same &= reader.ReadRiceGolomb(width) == (uint)value; break;
                    case 6: same &= reader.ReadExpGolomb0() == (uint)value; break;
                    case 7: same &= ReadSignedExp(reader, width) == value; break;
                    case 8: same &= reader.ReadValueNoXor(width) == (width == 32 ? value : value & ((1 << width) - 1)); break;
                }
            }
            rig.Check(same && !reader.Overflowed, "primitives: mixed bit / byte / golomb stream reads back");
        }
        // exp-golomb code lengths of small numbers (1 -> '1', 1..2 -> 3 bits, ...)
        var m = new T6Msg(new byte[64]);
        m.WriteExpGolomb0(0);
        rig.Check(m.BitPosition == 1, "ExpGolomb0(0) is one bit");
        m = new T6Msg(new byte[64]);
        m.WriteExpGolomb0(1);
        rig.Check(m.BitPosition == 3, "ExpGolomb0(1) is three bits");
        // overflow behaviour
        m = new T6Msg(new byte[3]);
        m.WriteBits(1, 4);
        rig.Check(m.Overflowed, "WriteBits refuses with fewer than 4 bytes of room");
        m = new T6Msg(new byte[16]);
        for (int i = 0; i < 40; ++i)
            m.WriteBit1();
        rig.Check(!m.Overflowed && m.CurSize == 5, "40 bits take 5 bytes");
        var empty = new T6Msg();
        empty.InitReadOnly(new byte[2], 0);
        rig.Check(empty.ReadBit() == -1 && empty.Overflowed, "reading past the end overflows and returns -1");
    }

    static int ReadSignedExp(T6Msg reader, int lowBits)
    {
        uint value = reader.ReadExpGolomb0() << lowBits;
        value |= (uint)reader.ReadBits(lowBits);
        if (value != 0 && reader.ReadBit() != 0)
            value = 0u - value;
        return (int)value;
    }

    // ------------------------------------------------------------------ huffman

    static void Huffman(Rig rig, Random rng, int round)
    {
        for (int trial = 0; trial < 300; ++trial)
        {
            int n = rng.Next(0, 1200);
            var src = new byte[n];
            int mode = trial % 3;
            for (int i = 0; i < n; ++i)
                src[i] = mode == 0 ? (byte)rng.Next(256) : mode == 1 ? (byte)(rng.Next(4) == 0 ? rng.Next(256) : 0) : (byte)rng.Next(0, 8);
            var packed = new byte[T6MsgHuffman.MaxCompressedSize(n) + 8];
            int packedLength = T6MsgHuffman.Compress(src, packed);
            rig.Check(packedLength <= n + 1, "huffman: never longer than stored (+ marker)");
            rig.Check(packed[0] is 0 or 1, "huffman: marker byte");
            var back = new byte[n + 16];
            int got = T6MsgHuffman.Decompress(packed.AsSpan(0, packedLength), back);
            // retail decodes until offset >= payload bits: the padding of the last byte can yield a few extra symbols (the bits beyond the payload read as 0)
            bool ok = got >= n && got <= n + 4 && back.AsSpan(0, n).SequenceEqual(src);
            if (n == 0)
                ok = got >= 0;
            rig.Check(ok, $"huffman: round trip of {n} bytes (mode {mode}, {packedLength} packed, {got} decoded)");
        }
        // a skewed message really shrinks, a flat random one is stored
        var zeros = new byte[500];
        var zp = new byte[600];
        rig.Check(T6MsgHuffman.Compress(zeros, zp) < 500 && zp[0] == 1, "huffman: 500 zero bytes compress");
        var noise = new byte[400];
        rng.NextBytes(noise);
        var np = new byte[500];
        int nl = T6MsgHuffman.Compress(noise, np);
        rig.Check(nl <= 401, "huffman: random bytes cost at most the stored form");
        // the stored form decodes
        var stored = new byte[] { 0, 1, 2, 3 };
        var outp = new byte[8];
        rig.Check(T6MsgHuffman.Decompress(stored, outp) == 3 && outp[2] == 3, "huffman: stored marker 0");
    }

    // ------------------------------------------------------------------ random member values

    static void PutF(Span<byte> p, float v) => BinaryPrimitives.WriteSingleLittleEndian(p, v);
    static void PutI(Span<byte> p, int v) => BinaryPrimitives.WriteInt32LittleEndian(p, v);

    static void PutField(Span<byte> p, int size, long v)
    {
        switch (size)
        {
            case 1: p[0] = (byte)v; break;
            case 2: BinaryPrimitives.WriteInt16LittleEndian(p, (short)v); break;
            case 4: PutI(p, (int)v); break;
            case 8: BinaryPrimitives.WriteInt64LittleEndian(p, v); break;
        }
    }

    static float RawFloat(Random rng, int variant, bool negZero)
    {
        switch (variant % 14)
        {
            case 0: return 0f;
            case 1: return 1f;
            case 2: return -1f;
            case 3: return 4095f;
            case 4: return -4096f;
            case 5: return 4096f;
            case 6: return float.MaxValue;
            case 7: return rng.Next(-3000, 3000);
            case 8: return BitConverter.Int32BitsToSingle(rng.Next() & 0x7f7fffff | (rng.Next(2) << 31));
            case 9: return 0.5f;
            case 10: return float.Epsilon;
            case 11: return negZero ? -0.0f : 2.0f;
            case 12: return BitConverter.Int32BitsToSingle(0x7fc00001);
            default: return rng.Next(-2047, 2047);
        }
    }

    static float InRange(Random rng, int variant, float begin, float end) => (variant % 8) switch
    {
        0 => begin,
        1 => end,
        2 => (begin + end) / 2,
        3 => end * 2,
        _ => begin + (float)rng.NextDouble() * (end - begin),
    };

    static float AnyAngle(Random rng, int variant) => (variant % 7) switch
    {
        0 => 0f,
        1 => 180f,
        2 => -180f,
        3 => 359.99f,
        _ => (float)(rng.NextDouble() * 360 - 180),
    };

    static float OriginValue(Random rng, int variant) => (variant % 8) switch
    {
        0 => 0f,
        1 => 1f,
        2 => -1f,
        3 => 100000f,
        4 => -100000f,
        5 => rng.Next(-20000, 20000),
        // multiples of 1/4: exactly representable, so old + delta is exact. A fraction near .5 of a larger float rounds the sum to a tie and retail's
        // MSG_ReadOriginFloat (old + delta in float) then lands one unit off; MSG_ValuesAreEqual rounds both sides, so retail itself cannot round trip those.
        6 => (float)(Math.Round((rng.NextDouble() * 4000 - 2000) * 4) / 4),
        _ => rng.Next(-200, 200),
    };

    /// <summary>Set the member to a value of its coding; variant picks edge values (0, max, min) before random ones.</summary>
    static void SetValue(Random rng, in T6NetField f, Span<byte> img, int variant)
    {
        Span<byte> p = img[f.Offset..];
        switch (f.Bits)
        {
            case 0: case -89: case -88: case -99: PutF(p, RawFloat(rng, variant, true)); break;
            case -63: case -61: PutF(p, RawFloat(rng, variant, false)); break;
            case -107: PutF(p, InRange(rng, variant, 0f, 70f)); break;
            case -106: PutF(p, InRange(rng, variant, 0f, 255f)); break;
            case -81: case -80: PutF(p, InRange(rng, variant, 0f, 1f)); break;
            case -77: PutF(p, InRange(rng, variant, -1f, 1f)); break;
            case -73: PutF(p, InRange(rng, variant, -12f, 12f)); break;
            case -72: PutF(p, InRange(rng, variant, -6000f, 6000f)); break;
            case -76: case -75: case -74:
                BinaryPrimitives.WriteInt16LittleEndian(p, (variant % 6) switch { 0 => (short)0, 1 => short.MaxValue, 2 => short.MinValue, _ => (short)rng.Next(-32768, 32768) });
                break;
            case -100: case -62: case -87: PutF(p, AnyAngle(rng, variant)); break;
            case -98: PutI(p, (variant % 5) switch { 0 => 0, 1 => 0xffffff, 2 => 1 << rng.Next(24), _ => rng.Next(0, 0x1000000) }); break;
            case -97: case -70: case -68: case -71:
                PutI(p, (variant % 4) switch { 0 => 100000 - rng.Next(0, 256), 1 => 100000, 2 => rng.Next(), _ => 100000 - rng.Next(0, 4000) });
                break;
            case -69: case -67: PutI(p, rng.Next() ^ (rng.Next(2) << 31)); break;
            case -96: PutField(p, f.Size, (variant % 5) switch { 0 => 0, 1 => 1022, 2 => 1023, _ => rng.Next(1, 1022) }); break;
            case -94: PutField(p, f.Size, f.Size == 1 ? rng.Next(0, 256) : rng.Next(0, 256)); break;
            case -93: PutField(p, f.Size, (variant % 3) switch { 0 => 0, 1 => (1 << 26) - 1, _ => rng.Next(0, 1 << 26) }); break;
            case -92: case -91: case -66: case -65: case -90: case -64: PutF(p, OriginValue(rng, variant)); break;
            case -86: PutF(p, 1f + rng.Next(0, 64) / 10f); break;
            case -85:
                p[0] = (byte)rng.Next(256);
                p[1] = (byte)rng.Next(256);
                p[2] = (byte)rng.Next(256);
                p[3] = (byte)((variant % 3) switch { 0 => 0, 1 => 255, _ => rng.Next(32) << 3 | 7 });
                if (p[3] != 0 && p[3] != 255)
                    p[3] = (byte)((p[3] & 0xf8) | (p[3] >> 5));
                break;
            case -60: PutField(p, f.Size, rng.Next(-100000, 100000)); break;
            case -59:
                PutField(p, f.Size, f.Size == 1 ? rng.Next(-100, 100) : f.Size == 2 ? rng.Next(-30000, 30000) : rng.Next(-1000000, 1000000));
                break;
            case -58: PutField(p, f.Size, rng.Next(0, 256)); break;
            case -57: PutField(p, 8, (variant % 3) switch { 0 => 0L, 1 => 0x7fffffffL, _ => (long)rng.Next() }); break;
            case -108: PutI(p, variant % 3 == 0 ? 0 : rng.Next()); break;
            default:
            {
                int n = Math.Min(Math.Abs(f.Bits), 8 * f.Size);
                long value;
                if (f.Bits > 0)
                {
                    long max = n == 32 ? 0xffffffffL : (1L << n) - 1;
                    value = (variant % 4) switch { 0 => 0, 1 => max, _ => rng.NextInt64(0, max + 1) };
                    if (f.Size == 4 && n == 32)
                        value = (int)value;
                }
                else
                {
                    long max = (1L << (n - 1)) - 1, min = -(1L << (n - 1));
                    value = (variant % 5) switch { 0 => 0, 1 => max, 2 => min, _ => rng.NextInt64(min, max + 1) };
                }
                PutField(p, f.Size, value);
                break;
            }
        }
    }

    /// <summary>The member's value in <paramref name="decoded"/> is what the server's value in <paramref name="expected"/> quantises to.</summary>
    static bool FieldOk(in T6NetField f, ReadOnlySpan<byte> decoded, ReadOnlySpan<byte> expected)
    {
        if (decoded.Slice(f.Offset, f.Size).SequenceEqual(expected.Slice(f.Offset, f.Size)))
            return true;
        return T6MsgDelta.ValuesAreEqual(f.Bits, f.Size, decoded[f.Offset..], expected[f.Offset..]);
    }

    static bool IsRawCoded(int bits) => bits is 0 or -88 or -89 or -99 or -63 or -61 or -69 or -67 or -108 or -57 or -96 or -94 or -93 or -58 or -59 or -60 or -97 or -70 or -68 or -71 || bits > 0 || (bits < 0 && bits >= -32);

    // ------------------------------------------------------------------ member level (MSG_WriteDeltaField_Internal / MSG_ReadDeltaField)

    static void FieldRoundTrips(Rig rig, Random rng, int round)
    {
        const int time = 100000;
        foreach (var d in AllLists())
        {
            var a = new byte[d.Size];
            var b = new byte[d.Size];
            var decoded = new byte[d.Size];
            var zero = new byte[d.Size];
            foreach (var f in d.List.Fields)
            {
                int pairs = d.Name.StartsWith("entity[") && f.Bits is not (0 or -88 or -89 or -99) ? 8 : 24;
                for (int pair = 0; pair < pairs; ++pair)
                {
                    Array.Clear(a);
                    Array.Clear(b);
                    SetValue(rng, in f, a, pair);
                    SetValue(rng, in f, b, rng.Next(0, 1000));
                    if (T6MsgDelta.ValuesAreEqual(f.Bits, f.Size, a.AsSpan(f.Offset), b.AsSpan(f.Offset)))
                        continue; // retail sends only a member that differs
                    // retail's MSG_WriteDeltaField_Internal -99 takes the compact form without checking the OLD value's range, and its reader then
                    // decodes against that old value: the pair cannot round trip in retail either (the golden step compares against retail itself)
                    bool retailAsymmetric = f.Bits == -99 && (uint)(T6MsgMath.TruncInt(BitConverter.ToSingle(a, f.Offset)) + 0x800) >= 0x1000;
                    foreach (bool noXor in new[] { false, true })
                    {
                        var msg = new T6Msg(new byte[256]);
                        ReadOnlySpan<byte> fromImage = noXor ? zero : a;
                        T6MsgDelta.WriteDeltaFieldInternal(msg, time, in f, fromImage[f.Offset..], b.AsSpan(f.Offset));
                        var reader = new T6Msg();
                        reader.InitReadOnly(msg.Data, msg.CurSize);
                        a.CopyTo(decoded, 0);
                        T6MsgDelta.ReadDeltaField(reader, time, a, decoded, in f, noXor);
                        bool ok = !msg.Overflowed && !reader.Overflowed && reader.ReadCount == reader.CurSize && FieldOk(in f, decoded, b);
                        if (ok && IsRawCoded(f.Bits) && f.Bits is not (-96 or -94 or -93 or -58 or -59 or -60 or -57))
                            ok = decoded.AsSpan(f.Offset, f.Size).SequenceEqual(b.AsSpan(f.Offset, f.Size));
                        if (retailAsymmetric && !noXor)
                            continue;
                        rig.Check(ok, $"{d.Name}.{f.Name} (bits {f.Bits}, size {f.Size}, noXor {noXor}): {Convert.ToHexString(a.AsSpan(f.Offset, f.Size))} -> {Convert.ToHexString(b.AsSpan(f.Offset, f.Size))} read {Convert.ToHexString(decoded.AsSpan(f.Offset, f.Size))}");
                    }
                }
            }
        }
        // the no-change cost of members: a skipped member costs a bit, the full float escape costs a long
        var m = new T6Msg(new byte[64]);
        T6MsgDelta.EncodeSkippedFields(m, 1, 1);
        rig.Check(m.BitPosition == 1, "EncodeSkippedFields(1, 1 bit) is one bit");
        m = new T6Msg(new byte[64]);
        T6MsgDelta.EncodeSkippedFields(m, 5, 1);
        rig.Check(m.BitPosition == 5, "EncodeSkippedFields(5, 1 bit) is five bits");
        for (int width = 1; width <= 4; ++width)
        {
            for (int skipped = 1; skipped < 80; ++skipped)
            {
                m = new T6Msg(new byte[64]);
                T6MsgDelta.EncodeSkippedFields(m, skipped, width);
                var r = new T6Msg();
                r.InitReadOnly(m.Data, m.CurSize);
                rig.Check(T6MsgDelta.ReadNumFieldsSkipped(r, width) == skipped, $"skipped-field run {skipped} with {width} bits");
            }
        }
    }

    // ------------------------------------------------------------------ entities

    internal static void Randomize(Random rng, T6NetField[] fields, byte[] img, double changeProbability, byte[]? basis)
    {
        for (int i = 0; i < fields.Length; ++i)
        {
            if (basis is null || rng.NextDouble() < changeProbability)
                SetValue(rng, in fields[i], img, rng.Next(0, 1000));
            else
                basis.AsSpan(fields[i].Offset, fields[i].Size).CopyTo(img.AsSpan(fields[i].Offset));
            // Coding -99 (hudelem fromX / fromY) is only representable while the OLD value is within +-2048: retail's writer takes the compact form
            // without checking it and its reader decodes against the old value (golden member vectors with Equal = false are retail's own result).
            if (fields[i].Bits == -99 && (uint)(T6MsgMath.TruncInt(BitConverter.ToSingle(img, fields[i].Offset)) + 0x800) >= 0x1000)
                PutF(img.AsSpan(fields[i].Offset), 7f);
        }
    }

    internal static void FixEntity(byte[] es, int number, int eType, byte trType)
    {
        PutI(es, number);
        BinaryPrimitives.WriteInt16LittleEndian(es.AsSpan(GL.entityState_s.eType), (short)eType);
        es[GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trType] = trType;
        es[GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trType] = trType;
        BinaryPrimitives.WriteUInt16LittleEndian(es.AsSpan(GL.entityState_s.clientLinkInfo), 0);
    }

    static T6SnapshotInfo NewInfo() => new() { ClientArchive = false };

    static void Entities(Rig rig, Random rng, int round)
    {
        const int time = 200000;
        int totalBits = 0, totalSamples = 0;
        for (int t = 0; t <= 22; ++t)
        {
            T6NetFieldList list = T6MsgDelta.EntityListForEType(t);
            for (int sample = 0; sample < 60; ++sample)
            {
                int number = rng.Next(1, 1000);
                var a = new byte[GL.entityState_s.Size];
                var b = new byte[GL.entityState_s.Size];
                Randomize(rng, list.Fields, a, 1.0, null);
                FixEntity(a, number, t, 2);
                b = (byte[])a.Clone();
                Randomize(rng, list.Fields, b, sample % 4 == 0 ? 0.02 : 0.3, a);
                FixEntity(b, number, t, 2);
                var info = NewInfo();
                var msg = new T6Msg(new byte[8192]);
                int startRef = rng.Next(0, 3) == 0 ? number - 1 : rng.Next(-1, number);
                msg.LastEntityRef = startRef;
                bool force = sample % 5 == 0;
                int bits = T6MsgDelta.WriteEntity(info, msg, time, a, b, force);
                rig.Check(!msg.Overflowed, $"entity eType {t}: write does not overflow");
                bool identical = FieldsEqual(list, a, b);
                if (bits == 0)
                {
                    rig.Check(!force && identical, $"entity eType {t}: nothing is written only when nothing changed and not forced");
                    continue;
                }
                var reader = new T6Msg();
                reader.InitReadOnly(msg.Data, msg.CurSize);
                reader.LastEntityRef = startRef;
                int index = T6MsgDelta.ReadEntityIndex(reader, 10);
                var decoded = new byte[GL.entityState_s.Size];
                int removed = T6MsgDelta.ReadDeltaEntity(reader, time, a, decoded, index);
                bool ok = index == number && removed == 0 && !reader.Overflowed && reader.ReadCount == reader.CurSize;
                rig.Check(ok, $"entity eType {t} sample {sample}: index {index} (want {number}), removed {removed}, consumed {reader.ReadCount}/{reader.CurSize}");
                foreach (var f in list.Fields)
                    rig.Check(FieldOk(in f, decoded, b), $"entity eType {t} sample {sample}: {f.Name} (bits {f.Bits}) {Convert.ToHexString(a.AsSpan(f.Offset, f.Size))} -> {Convert.ToHexString(b.AsSpan(f.Offset, f.Size))} read {Convert.ToHexString(decoded.AsSpan(f.Offset, f.Size))}");
                totalBits += bits;
                ++totalSamples;
            }
        }
        Console.WriteLine($"  entities: {totalSamples} deltas, {totalBits / Math.Max(totalSamples, 1)} bits on average");

        // no-change delta: forced it is the index (1 bit when consecutive) and two zero bits
        T6NetFieldList l0 = T6MsgDelta.EntityListForEType(0);
        var same = new byte[GL.entityState_s.Size];
        Randomize(rng, l0.Fields, same, 1.0, null);
        FixEntity(same, 77, 0, 2);
        var info0 = NewInfo();
        var m0 = new T6Msg(new byte[256]);
        m0.LastEntityRef = 76;
        rig.Check(T6MsgDelta.WriteEntity(info0, m0, time, same, (byte[])same.Clone(), false) == 0 && m0.BitPosition == 0, "entity: an unchanged entity writes nothing");
        m0.LastEntityRef = 76;
        int forcedBits = T6MsgDelta.WriteEntity(info0, m0, time, same, (byte[])same.Clone(), true);
        rig.Check(forcedBits == 3, $"entity: a forced no-change delta is 3 bits (index, not removed, no change), got {forcedBits}");
        var r0 = new T6Msg();
        r0.InitReadOnly(m0.Data, m0.CurSize);
        r0.LastEntityRef = 76;
        var dec0 = new byte[GL.entityState_s.Size];
        rig.Check(T6MsgDelta.ReadEntityIndex(r0, 10) == 77 && T6MsgDelta.ReadDeltaEntity(r0, time, same, dec0, 77) == 0 && dec0.AsSpan().SequenceEqual(same), "entity: the forced no-change delta reads back as the old entity");

        // removal, then a new entity from the zero baseline (SV_EmitPacketEntities: the "from" is a zero image with the number set)
        var info1 = NewInfo();
        var m1 = new T6Msg(new byte[512]);
        m1.LastEntityRef = -1;
        var gone = (byte[])same.Clone();
        PutI(gone, 5);
        T6MsgDelta.WriteEntity(info1, m1, time, gone, ReadOnlySpan<byte>.Empty, true);
        var fresh = new byte[GL.entityState_s.Size];
        Randomize(rng, T6MsgDelta.EntityListForEType(14).Fields, fresh, 1.0, null);
        FixEntity(fresh, 9, 14, 2);
        var baseline = new byte[GL.entityState_s.Size];
        PutI(baseline, 9);
        info1.FromBaseline = true;
        T6MsgDelta.WriteEntity(info1, m1, time, baseline, fresh, true);
        info1.FromBaseline = false;
        T6MsgDelta.WriteEntityEnd(m1);
        rig.Check(!m1.Overflowed, "entity stream: no overflow");
        var r1 = new T6Msg();
        r1.InitReadOnly(m1.Data, m1.CurSize);
        r1.LastEntityRef = -1;
        int i1 = T6MsgDelta.ReadEntityIndex(r1, 10);
        rig.Check(i1 == 5 && T6MsgDelta.ReadDeltaEntity(r1, time, gone, new byte[GL.entityState_s.Size], i1) == 1, "entity stream: removal reads as removed");
        int i2 = T6MsgDelta.ReadEntityIndex(r1, 10);
        var fresh2 = new byte[GL.entityState_s.Size];
        PutI(baseline, 9);
        rig.Check(i2 == 9 && T6MsgDelta.ReadDeltaEntity(r1, time, baseline, fresh2, i2) == 0, "entity stream: a new entity decodes from the baseline");
        foreach (var f in T6MsgDelta.EntityListForEType(14).Fields)
            rig.Check(FieldOk(in f, fresh2, fresh), $"entity stream: new entity {f.Name}");
        rig.Check(T6MsgDelta.ReadEntityIndex(r1, 10) == 0x3ff, "entity stream: terminator 0x3ff");

        // a stream of many entities with gaps
        var info2 = NewInfo();
        var m2 = new T6Msg(new byte[16384]);
        m2.LastEntityRef = -1;
        var olds = new List<byte[]>();
        var news = new List<byte[]>();
        var numbers = new List<int>();
        int n = 0;
        for (int i = 0; i < 40; ++i)
        {
            n += rng.Next(1, i % 7 == 0 ? 90 : 4);
            if (n > 1000)
                break;
            int et = rng.Next(0, 22);
            T6NetFieldList l = T6MsgDelta.EntityListForEType(et);
            var o = new byte[GL.entityState_s.Size];
            Randomize(rng, l.Fields, o, 1.0, null);
            FixEntity(o, n, et, 2);
            var nw = (byte[])o.Clone();
            Randomize(rng, l.Fields, nw, 0.25, o);
            FixEntity(nw, n, et, 2);
            if (T6MsgDelta.WriteEntity(info2, m2, time, o, nw, true) == 0)
                continue;
            olds.Add(o);
            news.Add(nw);
            numbers.Add(n);
        }
        T6MsgDelta.WriteEntityEnd(m2);
        var r2 = new T6Msg();
        r2.InitReadOnly(m2.Data, m2.CurSize);
        r2.LastEntityRef = -1;
        for (int i = 0; i < numbers.Count; ++i)
        {
            int idx = T6MsgDelta.ReadEntityIndex(r2, 10);
            var dec = new byte[GL.entityState_s.Size];
            int rem = T6MsgDelta.ReadDeltaEntity(r2, time, olds[i], dec, idx);
            rig.Check(idx == numbers[i] && rem == 0, $"entity stream of {numbers.Count}: entity {i} has index {idx} (want {numbers[i]})");
            T6NetFieldList l = T6MsgDelta.EntityListForEType(BitConverter.ToInt16(news[i], GL.entityState_s.eType));
            foreach (var f in l.Fields)
                rig.Check(FieldOk(in f, dec, news[i]), $"entity stream of {numbers.Count}: entity {i} {f.Name}");
        }
        rig.Check(T6MsgDelta.ReadEntityIndex(r2, 10) == 0x3ff && !r2.Overflowed, "entity stream of many: terminator");

        // position members are not sent for a linked entity (parentEnt != 0) and duration members only for a trajectory that uses them
        var la = new byte[GL.entityState_s.Size];
        var lb = new byte[GL.entityState_s.Size];
        FixEntity(la, 3, 0, 0);
        FixEntity(lb, 3, 0, 0);
        BinaryPrimitives.WriteSingleLittleEndian(lb.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase), 1234f);
        var m3 = new T6Msg(new byte[256]);
        m3.LastEntityRef = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(lb.AsSpan(GL.entityState_s.clientLinkInfo), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(la.AsSpan(GL.entityState_s.clientLinkInfo), 7);
        rig.Check(T6MsgDelta.WriteEntity(NewInfo(), m3, time, la, lb, false) == 0, "entity: a linked entity's origin change is not sent");
    }

    static bool FieldsEqual(T6NetFieldList list, byte[] a, byte[] b)
    {
        foreach (var f in list.Fields)
            if (!T6MsgDelta.ValuesAreEqual(f.Bits, f.Size, a.AsSpan(f.Offset), b.AsSpan(f.Offset)))
                return false;
        return true;
    }

    // ------------------------------------------------------------------ clients / actors / match state

    static int ClientIndex(int c) => c + 1 + c / 6 * 3;

    static void Clients(Rig rig, Random rng, int round)
    {
        const int time = 300000;
        T6NetFieldList list = T6NetFields.ClientState;
        for (int sample = 0; sample < 80; ++sample)
        {
            int count = rng.Next(1, 19);
            var olds = new byte[count][];
            var news = new byte[count][];
            var present = new bool[count];
            var info = NewInfo();
            var msg = new T6Msg(new byte[16384]);
            msg.LastEntityRef = -1;
            var order = new List<int>();
            for (int c = 0; c < count; ++c)
            {
                olds[c] = new byte[GL.clientState_s.Size];
                Randomize(rng, list.Fields, olds[c], 1.0, null);
                PutI(olds[c], ClientIndex(c));
                news[c] = (byte[])olds[c].Clone();
                Randomize(rng, list.Fields, news[c], 0.15, olds[c]);
                PutI(news[c], ClientIndex(c));
                present[c] = rng.Next(5) != 0;
                if (present[c])
                {
                    T6MsgDelta.WriteDeltaClient(info, msg, time, olds[c], news[c], false);
                    order.Add(c);
                }
                else
                {
                    T6MsgDelta.WriteDeltaClient(info, msg, time, olds[c], ReadOnlySpan<byte>.Empty, true);
                }
            }
            msg.WriteBit0(); // SV_EmitPacketClients' terminator
            rig.Check(!msg.Overflowed, "clients: no overflow");
            var reader = new T6Msg();
            reader.InitReadOnly(msg.Data, msg.CurSize);
            reader.LastEntityRef = -1;
            for (int c = 0; c < count; ++c)
            {
                // an unchanged, present client writes nothing at all (force 0)
                if (present[c] && FieldsEqual(list, olds[c], news[c]))
                    continue;
                int more = reader.ReadBit();
                int idx = more > 0 ? T6MsgDelta.ReadEntityIndex(reader, 5) : -1;
                rig.Check(idx == ClientIndex(c), $"clients sample {sample}: index {idx} (want {ClientIndex(c)})");
                var dec = new byte[GL.clientState_s.Size];
                int removed = T6MsgDelta.ReadDeltaClient(reader, time, olds[c], dec, idx);
                rig.Check(removed == (present[c] ? 0 : 1), $"clients sample {sample}: removal flag of client {c}");
                if (present[c])
                    foreach (var f in list.Fields)
                        rig.Check(FieldOk(in f, dec, news[c]), $"clients sample {sample}: client {c} {f.Name}");
            }
            rig.Check(reader.ReadBit() == 0 && !reader.Overflowed, $"clients sample {sample}: the stream ends with its zero bit");
        }

        // actor states: the same delta with 3 skip bits
        T6NetFieldList actors = T6NetFields.ActorState;
        for (int sample = 0; sample < 40; ++sample)
        {
            var o = new byte[T6MsgDelta.ActorStateSize];
            Randomize(rng, actors.Fields, o, 1.0, null);
            PutI(o, 4);
            var nw = (byte[])o.Clone();
            Randomize(rng, actors.Fields, nw, 0.3, o);
            PutI(nw, 4);
            var m = new T6Msg(new byte[2048]);
            m.LastEntityRef = 3;
            T6MsgDelta.WriteDeltaActor(NewInfo(), m, time, o, nw, true);
            var r = new T6Msg();
            r.InitReadOnly(m.Data, m.CurSize);
            r.LastEntityRef = 3;
            int more = r.ReadBit();
            int idx = T6MsgDelta.ReadEntityIndex(r, 5);
            var dec = new byte[T6MsgDelta.ActorStateSize];
            int removed = T6MsgDelta.ReadDeltaActor(r, time, o, dec, idx);
            bool ok = more == 1 && idx == 4 && removed == 0 && !r.Overflowed;
            foreach (var f in actors.Fields)
                ok &= FieldOk(in f, dec, nw);
            rig.Check(ok, $"actor sample {sample}");
        }
    }

    static void MatchState(Rig rig, Random rng, int round)
    {
        const int time = 400000;
        T6NetFieldList list = T6NetFields.MatchState;
        for (int sample = 0; sample < 80; ++sample)
        {
            var o = new byte[GL.MatchState.Size];
            if (sample % 4 != 0)
                Randomize(rng, list.Fields, o, 1.0, null);
            var nw = (byte[])o.Clone();
            Randomize(rng, list.Fields, nw, sample % 3 == 0 ? 0.0 : 0.3, o);
            var m = new T6Msg(new byte[2048]);
            m.LastEntityRef = -1;
            bool fromZero = sample % 4 == 0;
            T6MsgDelta.WriteDeltaMatchState(NewInfo(), m, time, fromZero ? ReadOnlySpan<byte>.Empty : o, nw);
            rig.Check(!m.Overflowed, "matchstate: no overflow");
            var r = new T6Msg();
            r.InitReadOnly(m.Data, m.CurSize);
            r.LastEntityRef = -1;
            var dec = new byte[GL.MatchState.Size];
            T6MsgDelta.ReadDeltaMatchState(r, time, fromZero ? ReadOnlySpan<byte>.Empty : o, dec);
            bool ok = !r.Overflowed && r.ReadCount == r.CurSize;
            foreach (var f in list.Fields)
                ok &= FieldOk(in f, dec, nw);
            rig.Check(ok, $"matchstate sample {sample} (from zero {fromZero})");
        }
    }

    // ------------------------------------------------------------------ player state

    sealed class PredictFromServer(byte[] truth) : IT6PsPredictionSource
    {
        public int PlayerCalls, VehicleCalls;

        public bool GetPredictedPlayer(int serverTime, Span<byte> ps)
        {
            ++PlayerCalls;
            foreach (var f in T6NetFields.PlayerState.Fields)
                if (f.Hint == 3)
                    truth.AsSpan(f.Offset, f.Size).CopyTo(ps[f.Offset..]);
            return true;
        }

        public bool GetPredictedVehicle(int serverTime, Span<byte> vehicleState)
        {
            ++VehicleCalls;
            truth.AsSpan(GL.playerState_s.vehicleState, GL.PlayerVehicleState.Size).CopyTo(vehicleState);
            return true;
        }
    }

    internal static void MakePlayerState(Random rng, byte[] ps, byte[]? basis, double change)
    {
        T6NetField[] fields = T6NetFields.PlayerState.Fields;
        Randomize(rng, fields, ps, change, basis);
        // members the tests pin: the movement type that makes the view angles always compared, the vehicle slot unused
        PutI(ps.AsSpan(GL.playerState_s.pm_type), 6);
        PutI(ps.AsSpan(GL.playerState_s.otherFlags), BitConverter.ToInt32(ps, GL.playerState_s.otherFlags) & ~2);
        PutF(ps.AsSpan(GL.playerState_s.fWeaponPosFrac), 0f);
        BinaryPrimitives.WriteInt16LittleEndian(ps.AsSpan(GL.playerState_s.viewlocked_entNum), 0x3ff);
        // stats
        for (int i = 0; i < 3; ++i)
            if (basis is null || rng.NextDouble() < change)
                PutI(ps.AsSpan(GL.playerState_s.stats + 4 * i), rng.Next(short.MinValue, short.MaxValue + 1));
            else
                PutI(ps.AsSpan(GL.playerState_s.stats + 4 * i), BitConverter.ToInt32(basis, GL.playerState_s.stats + 4 * i));
        PutI(ps.AsSpan(GL.playerState_s.stats + 12), basis is null || rng.NextDouble() < change ? rng.Next(0, 256) : BitConverter.ToInt32(basis, GL.playerState_s.stats + 12));
        // held weapons
        for (int i = 0; i < 15; ++i)
        {
            int o = GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size;
            if (basis is not null && rng.NextDouble() >= change)
            {
                basis.AsSpan(o, GL.PlayerHeldWeapon.Size).CopyTo(ps.AsSpan(o));
                continue;
            }
            PutI(ps.AsSpan(o + GL.PlayerHeldWeapon.weapon), rng.Next(0, 1 << 26));
            PutI(ps.AsSpan(o + GL.PlayerHeldWeapon.options), rng.Next(0, 1 << 27));
            PutF(ps.AsSpan(o + GL.PlayerHeldWeapon.heatPercent), (float)rng.NextDouble() * 100);
            PutI(ps.AsSpan(o + GL.PlayerHeldWeapon.fuelTankTime), rng.Next());
            PutI(ps.AsSpan(o + GL.PlayerHeldWeapon.adsZoomSelect), rng.Next(0, 8));
            ps[o + GL.PlayerHeldWeapon.overHeating] = (byte)rng.Next(2);
            ps[o + GL.PlayerHeldWeapon.needsRechamber] = (byte)rng.Next(2);
            ps[o + GL.PlayerHeldWeapon.heldBefore] = (byte)rng.Next(2);
            ps[o + GL.PlayerHeldWeapon.quickReload] = (byte)rng.Next(2);
            ps[o + GL.PlayerHeldWeapon.blockWeaponPickup] = 0;
            ps[o + GL.PlayerHeldWeapon.model] = (byte)rng.Next(16);
            ps[o + 26] = ps[o + 27] = 0;
        }
        // ammo
        for (int i = 0; i < 15; ++i)
        {
            if (basis is null || rng.NextDouble() < change)
                PutI(ps.AsSpan(GL.playerState_s.ammoNotInClip + 4 * i), rng.Next(0, 1024));
            else
                PutI(ps.AsSpan(GL.playerState_s.ammoNotInClip + 4 * i), BitConverter.ToInt32(basis, GL.playerState_s.ammoNotInClip + 4 * i));
            if (basis is null || rng.NextDouble() < change)
                PutI(ps.AsSpan(GL.playerState_s.ammoInClip + 4 * i), rng.Next(0, 1024));
            else
                PutI(ps.AsSpan(GL.playerState_s.ammoInClip + 4 * i), BitConverter.ToInt32(basis, GL.playerState_s.ammoInClip + 4 * i));
        }
        // objectives
        T6NetField[] objFields = T6NetFields.Objective.Fields;
        for (int i = 0; i < 32; ++i)
        {
            int o = GL.playerState_s.objective + i * GL.objective_t.Size;
            var slice = ps.AsSpan(o, GL.objective_t.Size);
            if (basis is not null && rng.NextDouble() >= change)
            {
                basis.AsSpan(o, GL.objective_t.Size).CopyTo(slice);
                continue;
            }
            var tmp = new byte[GL.objective_t.Size];
            Randomize(rng, objFields, tmp, 1.0, null);
            PutI(tmp, rng.Next(0, 8));
            tmp.CopyTo(slice);
        }
        // hud: current[31] then archival[31]; an element with type 0 ends an array
        T6NetField[] hudFields = T6NetFields.HudElems.Fields;
        for (int array = 0; array < 2; ++array)
        {
            int arrayOffset = GL.playerState_s.hud + array * 31 * GL.hudelem_s.Size;
            if (basis is not null && rng.NextDouble() >= change)
            {
                basis.AsSpan(arrayOffset, 31 * GL.hudelem_s.Size).CopyTo(ps.AsSpan(arrayOffset));
                continue;
            }
            int count = rng.Next(0, 3) == 0 ? 0 : rng.Next(0, 32);
            for (int e = 0; e < 31; ++e)
            {
                var elem = new byte[GL.hudelem_s.Size];
                if (e < count)
                {
                    Randomize(rng, hudFields, elem, 1.0, null);
                    elem[GL.hudelem_s.type] = (byte)rng.Next(1, 32);
                }
                elem.CopyTo(ps.AsSpan(arrayOffset + e * GL.hudelem_s.Size));
            }
        }
    }

    static void ComparePlayerStates(Rig rig, string what, byte[] decoded, byte[] expected, bool skipVehicle)
    {
        foreach (var f in T6NetFields.PlayerState.Fields)
        {
            if (skipVehicle && f.Hint == 6)
                continue;
            rig.Check(FieldOk(in f, decoded, expected), $"{what}: ps.{f.Name} (bits {f.Bits}) {Convert.ToHexString(expected.AsSpan(f.Offset, f.Size))} read {Convert.ToHexString(decoded.AsSpan(f.Offset, f.Size))}");
        }
        rig.Check(decoded.AsSpan(GL.playerState_s.stats, 16).SequenceEqual(expected.AsSpan(GL.playerState_s.stats, 16)), $"{what}: stats");
        rig.Check(decoded.AsSpan(GL.playerState_s.heldWeapons, 15 * GL.PlayerHeldWeapon.Size).SequenceEqual(expected.AsSpan(GL.playerState_s.heldWeapons, 15 * GL.PlayerHeldWeapon.Size)), $"{what}: held weapons");
        rig.Check(decoded.AsSpan(GL.playerState_s.ammoNotInClip, 120).SequenceEqual(expected.AsSpan(GL.playerState_s.ammoNotInClip, 120)), $"{what}: ammo");
        foreach (var f in T6NetFields.Objective.Fields)
            for (int i = 0; i < 32; ++i)
            {
                int o = GL.playerState_s.objective + i * GL.objective_t.Size;
                rig.Check(FieldOk(in f, decoded.AsSpan(o, GL.objective_t.Size).ToArray(), expected.AsSpan(o, GL.objective_t.Size).ToArray()), $"{what}: objective {i} {f.Name}");
            }
        for (int i = 0; i < 32; ++i)
        {
            int o = GL.playerState_s.objective + i * GL.objective_t.Size;
            rig.Check(BitConverter.ToInt32(decoded, o) == BitConverter.ToInt32(expected, o), $"{what}: objective {i} state");
        }
        foreach (int arrayOffset in new[] { GL.playerState_s.hud, GL.playerState_s.hud + 31 * GL.hudelem_s.Size })
            for (int e = 0; e < 31; ++e)
            {
                int o = arrayOffset + e * GL.hudelem_s.Size;
                var d = decoded.AsSpan(o, GL.hudelem_s.Size).ToArray();
                var x = expected.AsSpan(o, GL.hudelem_s.Size).ToArray();
                if (x[GL.hudelem_s.type] == 0)
                {
                    rig.Check(d[GL.hudelem_s.type] == 0, $"{what}: hud element {e} beyond the count is cleared");
                    continue;
                }
                foreach (var f in T6NetFields.HudElems.Fields)
                    rig.Check(FieldOk(in f, d, x), $"{what}: hud element {e} {f.Name}");
            }
    }

    /// <summary>The prediction test compares origin differences: a NaN or infinite origin is never "predicted" (the squared distance is NaN, which retail treats as a mismatch and sends).</summary>
    static void FiniteOrigins(byte[] ps)
    {
        foreach (int o in new[] { GL.playerState_s.origin, GL.playerState_s.origin + 4, GL.playerState_s.origin + 8,
            GL.playerState_s.vehicleState, GL.playerState_s.vehicleState + 4, GL.playerState_s.vehicleState + 8 })
            if (!float.IsFinite(BitConverter.ToSingle(ps, o)) || Math.Abs(BitConverter.ToSingle(ps, o)) > 1e9f)
                PutF(ps.AsSpan(o), 1f);
    }

    static void PlayerStates(Rig rig, Random rng, int round)
    {
        const int time = 500000;
        int totalBytes = 0, samples = 0;
        for (int sample = 0; sample < 60; ++sample)
        {
            var a = new byte[GL.playerState_s.Size];
            var b = new byte[GL.playerState_s.Size];
            MakePlayerState(rng, a, null, 1.0);
            MakePlayerState(rng, b, a, sample % 3 == 0 ? 0.03 : 0.3);
            PutI(a.AsSpan(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), 12);
            PutI(b.AsSpan(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), 12);
            PutI(b.AsSpan(GL.playerState_s.commandTime), 12345 + sample);
            bool archived = sample % 6 == 5;
            bool fromZero = sample % 10 == 9;
            var info = new T6SnapshotInfo { ClientArchive = false, Archived = archived };
            var msg = new T6Msg(new byte[65536]);
            T6MsgDelta.WriteDeltaPlayerState(info, msg, time, fromZero ? ReadOnlySpan<byte>.Empty : a, b);
            rig.Check(!msg.Overflowed, $"playerstate sample {sample}: no overflow");
            var reader = new T6Msg();
            reader.InitReadOnly(msg.Data, msg.CurSize);
            var decoded = new byte[GL.playerState_s.Size];
            bool ok = T6MsgDelta.ReadDeltaPlayerState(reader, time, fromZero ? ReadOnlySpan<byte>.Empty : a, decoded, !archived, null);
            rig.Check(ok && !reader.Overflowed && reader.ReadCount == reader.CurSize, $"playerstate sample {sample}: read consumed {reader.ReadCount}/{reader.CurSize}");
            ComparePlayerStates(rig, $"playerstate sample {sample} (archived {archived}, from zero {fromZero})", decoded, b, false);
            totalBytes += msg.CurSize;
            ++samples;
        }
        Console.WriteLine($"  playerstate: {samples} deltas, {totalBytes / Math.Max(samples, 1)} bytes on average");

        // no change at all
        var s = new byte[GL.playerState_s.Size];
        MakePlayerState(rng, s, null, 1.0);
        PutI(s.AsSpan(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), 0x3ff);
        FiniteOrigins(s);
        var m = new T6Msg(new byte[4096]);
        T6MsgDelta.WriteDeltaPlayerState(new T6SnapshotInfo
        {
            ClientArchive = true,
            PredictedOriginServerTime = BitConverter.ToInt32(s, GL.playerState_s.commandTime),
            PredictedOriginX = BitConverter.ToSingle(s, GL.playerState_s.origin),
            PredictedOriginY = BitConverter.ToSingle(s, GL.playerState_s.origin + 4),
            PredictedOriginZ = BitConverter.ToSingle(s, GL.playerState_s.origin + 8),
        }, m, time, s, (byte[])s.Clone());
        Console.WriteLine($"  playerstate: an unchanged state is {m.BitPosition} bits ({m.CurSize} bytes)");
        rig.Check(m.CurSize <= 24, $"playerstate: an unchanged delta is small ({m.CurSize} bytes)");

        // the client predicted the origin and the vehicle: neither is sent, the client's history fills them in
        for (int sample = 0; sample < 20; ++sample)
        {
            var a = new byte[GL.playerState_s.Size];
            var b = new byte[GL.playerState_s.Size];
            MakePlayerState(rng, a, null, 1.0);
            MakePlayerState(rng, b, a, 0.3);
            FiniteOrigins(b);
            int commandTime = rng.Next(1000, 100000);
            PutI(b.AsSpan(GL.playerState_s.commandTime), commandTime);
            PutI(b.AsSpan(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), sample % 2 == 0 ? 12 : 0x3ff);
            PutI(a.AsSpan(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity), sample % 2 == 0 ? 12 : 0x3ff);
            var info = new T6SnapshotInfo
            {
                ClientArchive = true,
                PredictedOriginX = BitConverter.ToSingle(b, GL.playerState_s.origin),
                PredictedOriginY = BitConverter.ToSingle(b, GL.playerState_s.origin + 4),
                PredictedOriginZ = BitConverter.ToSingle(b, GL.playerState_s.origin + 8),
                PredictedOriginServerTime = commandTime,
                PredictedVehicleServerTime = commandTime,
                PredictedVehicleOriginX = BitConverter.ToSingle(b, GL.playerState_s.vehicleState),
                PredictedVehicleOriginY = BitConverter.ToSingle(b, GL.playerState_s.vehicleState + 4),
                PredictedVehicleOriginZ = BitConverter.ToSingle(b, GL.playerState_s.vehicleState + 8),
            };
            var msg = new T6Msg(new byte[65536]);
            T6MsgDelta.WriteDeltaPlayerState(info, msg, time, a, b);
            var reader = new T6Msg();
            reader.InitReadOnly(msg.Data, msg.CurSize);
            var decoded = new byte[GL.playerState_s.Size];
            var predict = new PredictFromServer(b);
            bool ok = T6MsgDelta.ReadDeltaPlayerState(reader, time, a, decoded, true, predict);
            rig.Check(ok && reader.ReadCount == reader.CurSize, $"playerstate predicted sample {sample}: read");
            rig.Check(predict.PlayerCalls == 1, "playerstate predicted: the origin came from the client's history");
            rig.Check(predict.VehicleCalls == (sample % 2 == 0 ? 1 : 0), "playerstate predicted: the vehicle state came from the client's history only when a vehicle is used");
            ComparePlayerStates(rig, $"playerstate predicted sample {sample}", decoded, b, sample % 2 != 0);
        }

        // row table: every row of the mask table is found as an exact match
        T6NetFieldList ps = T6NetFields.PlayerState;
        bool allRows = true;
        for (int row = 0; row < ps.RowCount; ++row)
        {
            bool match = false;
            int idx = T6MsgDelta.GetBitFieldIndex(ps.BitRows.AsSpan(row * ps.RowSize, ps.RowSize), ps, ref match);
            allRows &= match && idx <= row && ps.BitRows.AsSpan(idx * ps.RowSize, ps.RowSize).SequenceEqual(ps.BitRows.AsSpan(row * ps.RowSize, ps.RowSize));
        }
        rig.Check(allRows, "playerstate: every precomputed mask row is found as an exact match");
        foreach (var d in AllLists())
        {
            if (!d.List.HasBitField || d.List.RowCount == 0)
                continue;
            bool rowsOk = true;
            for (int row = 0; row < d.List.RowCount; ++row)
            {
                bool match = false;
                int idx = T6MsgDelta.GetBitFieldIndex(d.List.BitRows.AsSpan(row * d.List.RowSize, d.List.RowSize), d.List, ref match);
                rowsOk &= match && idx <= row;
            }
            rig.Check(rowsOk, $"{d.Name}: every mask row is found");
        }
    }

    // ------------------------------------------------------------------ usercmd

    sealed class MeleeWeapons(bool melee, bool dual) : IT6UsercmdWeaponInfo
    {
        public bool IsMelee(uint weaponData) => melee;
        public bool IsDualWield(uint weaponData) => dual;
    }

    static void RandomUsercmd(Random rng, Span<byte> uc, ReadOnlySpan<byte> basis, int timeBase, bool changeMore)
    {
        if (!basis.IsEmpty)
            basis.CopyTo(uc);
        PutI(uc, timeBase + rng.Next(0, rng.Next(2) == 0 ? 60 : 3000));
        if (basis.IsEmpty || changeMore || rng.Next(3) == 0)
        {
            PutI(uc[GL.usercmd_s.angles..], rng.Next(0, 65536));
            PutI(uc[(GL.usercmd_s.angles + 4)..], rng.Next(0, 65536));
        }
        if (basis.IsEmpty || changeMore)
        {
            PutI(uc[(GL.usercmd_s.angles + 8)..], rng.Next(0, 65536));
            PutI(uc[GL.usercmd_s.button_bits..], rng.Next() ^ (rng.Next(2) << 31));
            PutI(uc[(GL.usercmd_s.button_bits + 4)..], rng.Next());
            PutI(uc[GL.usercmd_s.weapon..], rng.Next(0, 1 << 26));
            PutI(uc[GL.usercmd_s.offHandWeapon..], rng.Next(0, 1 << 26));
            PutI(uc[GL.usercmd_s.lastWeaponAltModeSwitch..], rng.Next(0, 1 << 26));
            BinaryPrimitives.WriteUInt16LittleEndian(uc[GL.usercmd_s.meleeChargeEnt..], (ushort)rng.Next(0, 1024));
            uc[GL.usercmd_s.meleeChargeDist] = (byte)rng.Next(256);
            uc[GL.usercmd_s.selectedLocation] = (byte)rng.Next(256);
            uc[GL.usercmd_s.selectedLocation + 1] = (byte)rng.Next(256);
            uc[GL.usercmd_s.selectedYaw] = (byte)rng.Next(256);
            BinaryPrimitives.WriteUInt16LittleEndian(uc[GL.usercmd_s.airburstMarkDistance..], (ushort)rng.Next(65536));
        }
        else if (rng.Next(3) == 0)
        {
            // flip only the sign bit of the first button word: the compact form carries it separately
            PutI(uc[GL.usercmd_s.button_bits..], BitConverter.ToInt32(basis[GL.usercmd_s.button_bits..]) ^ int.MinValue);
        }
        if (basis.IsEmpty || rng.Next(2) == 0)
        {
            uc[GL.usercmd_s.forwardmove] = (byte)rng.Next(256);
            uc[GL.usercmd_s.rightmove] = (byte)rng.Next(256);
            uc[GL.usercmd_s.pitchmove] = (byte)rng.Next(256);
            uc[GL.usercmd_s.yawmove] = (byte)rng.Next(256);
        }
        if (basis.IsEmpty || rng.Next(2) == 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(uc[GL.usercmd_s.lastInput..], (ushort)rng.Next(65536));
            BinaryPrimitives.WriteInt16LittleEndian(uc[GL.usercmd_s.field18_0x38..], (short)rng.Next(-32768, 32768));
            BinaryPrimitives.WriteInt16LittleEndian(uc[(GL.usercmd_s.field18_0x38 + 2)..], (short)rng.Next(-32768, 32768));
        }
    }

    static void Usercmds(Rig rig, Random rng, int round)
    {
        int compact = 0, full = 0, same = 0;
        for (int sample = 0; sample < 4000; ++sample)
        {
            int key = rng.Next();
            bool forceAngles = rng.Next(2) == 0;
            var weapons = new MeleeWeapons(rng.Next(2) == 0, rng.Next(2) == 0);
            var from = new byte[GL.usercmd_s.Size];
            RandomUsercmd(rng, from, ReadOnlySpan<byte>.Empty, rng.Next(1000, 1_000_000), true);
            var to = new byte[GL.usercmd_s.Size];
            int kind = rng.Next(4);
            if (kind == 0)
                from.CopyTo(to, 0);
            else
                RandomUsercmd(rng, to, from, BitConverter.ToInt32(from, 0), kind == 3);
            if (kind == 0)
                PutI(to, BitConverter.ToInt32(from, 0) + rng.Next(0, 300));
            var msg = new T6Msg(new byte[512]);
            T6MsgDelta.WriteDeltaUsercmdKey(msg, key, from, to, forceAngles, weapons);
            rig.Check(!msg.Overflowed, "usercmd: no overflow");
            var reader = new T6Msg();
            reader.InitReadOnly(msg.Data, msg.CurSize);
            var dec = new byte[GL.usercmd_s.Size];
            T6MsgDelta.ReadDeltaUsercmdKey(reader, key, from, dec);
            rig.Check(!reader.Overflowed && reader.ReadCount == reader.CurSize, $"usercmd sample {sample}: consumed {reader.ReadCount}/{reader.CurSize}");

            CheckUsercmd(rig, $"usercmd sample {sample}", from, to, dec, msg, weapons, forceAngles, ref compact, ref full, ref same);
        }
        Console.WriteLine($"  usercmd: {same} identical, {compact} compact, {full} full forms");
        rig.Check(same > 0 && compact > 0 && full > 0, "usercmd: all three forms were exercised");
    }

    static void Copy(byte[] dst, byte[] src, int offset, int length) => src.AsSpan(offset, length).CopyTo(dst.AsSpan(offset));

    static void CheckUsercmd(Rig rig, string what, byte[] from, byte[] to, byte[] dec, T6Msg msg, IT6UsercmdWeaponInfo weapons, bool forceAngles, ref int compact, ref int full, ref int same)
    {
        int Int(byte[] b, int o) => BitConverter.ToInt32(b, o);
        rig.Check(Int(dec, 0) == Int(to, 0), $"{what}: serverTime");
        // classify like the writer
        uint fb0 = (uint)Int(from, GL.usercmd_s.button_bits), tb0 = (uint)Int(to, GL.usercmd_s.button_bits);
        bool eligible = ((fb0 ^ tb0) & 0x7fffffffu) == 0 && Int(from, GL.usercmd_s.button_bits + 4) == Int(to, GL.usercmd_s.button_bits + 4)
            && Int(from, GL.usercmd_s.weapon) == Int(to, GL.usercmd_s.weapon) && Int(from, GL.usercmd_s.offHandWeapon) == Int(to, GL.usercmd_s.offHandWeapon)
            && Int(from, GL.usercmd_s.angles + 8) == Int(to, GL.usercmd_s.angles + 8)
            && BitConverter.ToUInt16(from, GL.usercmd_s.meleeChargeEnt) == BitConverter.ToUInt16(to, GL.usercmd_s.meleeChargeEnt)
            && from[GL.usercmd_s.meleeChargeDist] == to[GL.usercmd_s.meleeChargeDist];
        bool identical = eligible && Int(from, GL.usercmd_s.angles) == Int(to, GL.usercmd_s.angles) && Int(from, GL.usercmd_s.angles + 4) == Int(to, GL.usercmd_s.angles + 4)
            && (tb0 >> 31) == (fb0 >> 31)
            && from[GL.usercmd_s.forwardmove] == to[GL.usercmd_s.forwardmove] && from[GL.usercmd_s.rightmove] == to[GL.usercmd_s.rightmove]
            && forceAngles && from[GL.usercmd_s.yawmove] == to[GL.usercmd_s.yawmove] && from[GL.usercmd_s.pitchmove] == to[GL.usercmd_s.pitchmove];
        var expect = (byte[])from.Clone();
        PutI(expect, Int(to, 0));
        if (identical)
        {
            ++same;
        }
        else
        {
            if (eligible) ++compact; else ++full;
            // the members of the compact and the full form
            Copy(expect, to, GL.usercmd_s.angles, 8);
            Copy(expect, to, GL.usercmd_s.forwardmove, 2);
            Copy(expect, to, GL.usercmd_s.pitchmove, 2);
            Copy(expect, to, GL.usercmd_s.lastInput, 2);
            Copy(expect, to, GL.usercmd_s.field18_0x38, 4);
            // the sign bit of button word 0 travels in both forms
            PutI(expect.AsSpan(GL.usercmd_s.button_bits), (int)((uint)Int(expect, GL.usercmd_s.button_bits) & 0x7fffffffu | tb0 & 0x80000000u));
            if (!eligible)
            {
                Copy(expect, to, GL.usercmd_s.angles + 8, 4);
                Copy(expect, to, GL.usercmd_s.button_bits, 8);
                Copy(expect, to, GL.usercmd_s.weapon, 12);
                if ((tb0 & 0x8000) != 0)
                    Copy(expect, to, GL.usercmd_s.selectedLocation, 3);
                uint toWeapon = (uint)Int(to, GL.usercmd_s.weapon);
                bool melee = (tb0 & 0x20000000) != 0 || (weapons.IsMelee(toWeapon) && ((tb0 & 0x80000000u) != 0 || (weapons.IsDualWield(toWeapon) && (tb0 & 0x80) != 0)));
                if (melee)
                {
                    Copy(expect, to, GL.usercmd_s.meleeChargeEnt, 2);
                    expect[GL.usercmd_s.meleeChargeDist] = to[GL.usercmd_s.meleeChargeDist];
                }
                if ((Int(to, GL.usercmd_s.button_bits + 4) & 0x1000) != 0)
                    Copy(expect, to, GL.usercmd_s.airburstMarkDistance, 2);
            }
        }
        rig.Check(dec.AsSpan().SequenceEqual(expect), $"{what}: decoded command (form: {(identical ? "identical" : eligible ? "compact" : "full")}) differs at byte {FirstDifference(dec, expect)}");
    }

    static int FirstDifference(byte[] a, byte[] b)
    {
        for (int i = 0; i < a.Length; ++i)
            if (a[i] != b[i])
                return i;
        return -1;
    }
}
