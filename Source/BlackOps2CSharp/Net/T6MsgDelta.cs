using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace T6.Game;

// ============================================================================
// The retail snapshot delta coding as the recomp reconstructs it [recomp] (sv_msg_write.obj / sv_msg_write_mp.obj / msg.obj /
// msg_mp.obj), over the port's byte images at the NetField offsets of Net/T6NetFields.g.cs (the layout of GL, which is also t6mp's:
// the tables are read from the Steam t6mp.exe, see the header of T6NetFields.g.cs). The recovered C++
// (Game/Server/src/ServerCore/sv_msg_write*.cpp, Engine/src/Network/*.cpp) is the source of the logic; the addresses below are the
// recomp's function labels (its "// ===== ADDR: name" banners), not addresses of an image this port reads. No retail wire vectors are
// kept: the retail encoder's code is only available in the dedicated-server binary (not an allowed source) and encrypted in the client exes,
// so the byte-for-byte proof against retail is lost (Docs/T6OnlinePlan.md "Wire proof status"); T6MsgDeltaTests round-trips instead.
// The retail client path (task G7: T6RetailGamestate / T6RetailSnapshot / T6RetailServerMessage, Docs/RetailInGameWire.md) decodes a retail
// server with these readers; its acceptance against captured retail traffic (Tests/Wire/, task R0) is the pending byte-exact proof.
//
// The writers take the server's view (from = the client's last acknowledged state or a zero baseline, to = the new state); the
// readers take the client's. Sizes of the images: entityState_s 248, clientState_s 288, actorState_s 100, MatchState 128,
// playerState_s 10760, usercmd_s 68, hudelem_s 124, objective_t 48.
//
// NOT RETAIL (apply to the whole file):
//  * Demo / archive recording variants (SnapshotInfo_s.demoSnapshot, Demo_GetNetFieldListForType, the demo-rounded floats
//    -0x68..-0x65, MSG_WriteDeltaArchivedEntity) are not ported: the lists are the live ones (s_entityNetFieldList,
//    s_otherNetFieldList). Archived (SnapshotInfo_s.archived) playerState deltas are supported.
//  * UpdateEntTimesForTimeDelta (MSG_WriteEntity's timeDeltaFrom / timeDeltaTo copies) is not ported: the caller passes entity
//    images whose times are already adjusted; the snapshot time delta is zero in MP.
//  * A reader's destination image is first made a copy of its source image (retail leaves the members that are in no NetField
//    list untouched in the destination, i.e. stale); when an entity changes eType the destination starts zeroed.
//  * Field codings no NetField table of the t6mp / t6zm images uses (-0x69, -0x68..-0x65, -0x54..-0x52 ranged floats that are "often 0 or 1",
//    -0x4e, -0x5f, -0x59, -0x4f, -0x4c) are written / read only where the retail reader exists (-0x69 -0x5f -0x59 -0x4f -0x4c);
//    the rest throw NotSupportedException.
// ============================================================================

/// <summary>SnapshotInfo_s (what the delta writers read) plus the client_t prediction record MSG_WriteDeltaPlayerstate reads through snapInfo->client.</summary>
internal sealed class T6SnapshotInfo
{
    /// <summary>SnapshotInfo_s.fromBaseline: the "from" entity is the zero baseline.</summary>
    public bool FromBaseline;
    /// <summary>SnapshotInfo_s.archived: the snapshot goes to the archive: the playerState is written whole, with no prediction.</summary>
    public bool Archived;
    /// <summary>SnapshotInfo_s.packetIsDelta.</summary>
    public bool PacketIsDelta;
    /// <summary>SnapshotInfo_s.entJustUnlinked: set by WriteEntity.</summary>
    public bool EntJustUnlinked;
    /// <summary>SnapshotInfo_s.entNeverChanges: eFlags bit 25 of the entity (SV_EmitPacketEntities).</summary>
    public bool EntNeverChanges;

    /// <summary>svsHeader.clientArchive: when false the playerState always carries origin / velocity and the vehicle state.</summary>
    public bool ClientArchive;
    /// <summary>clientHeader_t.predictedOrigin / predictedOriginServerTime: the origin the client reported for the command time.</summary>
    public float PredictedOriginX, PredictedOriginY, PredictedOriginZ;
    public int PredictedOriginServerTime;
    /// <summary>clientHeader_t.predictedVehicle (PlayerVehicleState: serverTime + origin).</summary>
    public int PredictedVehicleServerTime;
    public float PredictedVehicleOriginX, PredictedVehicleOriginY, PredictedVehicleOriginZ;
}

/// <summary>The client's own prediction history (CL_GetPredictedPlayerInformationForServerTime / CL_GetPredictedVehicleForServerTime), which MSG_ReadDeltaPlayerstate asks when the server did not send origin / velocity / the vehicle.</summary>
internal interface IT6PsPredictionSource
{
    /// <summary>Fill origin, velocity, bobCycle and movementDir (the hint-3 members) of <paramref name="ps"/> for <paramref name="serverTime"/>; false when the history has no such command.</summary>
    bool GetPredictedPlayer(int serverTime, Span<byte> ps);
    /// <summary>Fill the PlayerVehicleState <paramref name="vehicleState"/> (84 bytes) for <paramref name="serverTime"/>; false when unknown.</summary>
    bool GetPredictedVehicle(int serverTime, Span<byte> vehicleState);
}

/// <summary>What MSG_WriteDeltaUsercmdKey needs from the weapon definitions (bg_weaponVariantDefs): the melee-charge slot of the command is present for a melee weapon in some states.</summary>
internal interface IT6UsercmdWeaponInfo
{
    /// <summary>bg_weaponVariantDefs[weaponData &amp; 0xff]-&gt;weapDef-&gt;weapType == WEAPTYPE_MELEE (7).</summary>
    bool IsMelee(uint weaponData);
    /// <summary>BG_IsDualWield (00875fb0).</summary>
    bool IsDualWield(uint weaponData);
}

internal sealed class T6NoMeleeUsercmdWeapons : IT6UsercmdWeaponInfo
{
    public static readonly T6NoMeleeUsercmdWeapons Instance = new();
    public bool IsMelee(uint weaponData) => false;
    public bool IsDualWield(uint weaponData) => false;
}

internal static class T6MsgDelta
{
    // ---------------------------------------------------------------- image access

    static readonly byte[] ZeroField = new byte[16];
    static readonly byte[] ZeroPlayerState = new byte[GL.playerState_s.Size];
    static readonly byte[] ZeroEntity = new byte[GL.entityState_s.Size];
    static readonly byte[] ZeroClient = new byte[GL.clientState_s.Size];
    static readonly byte[] ZeroMatch = new byte[GL.MatchState.Size];
    public const int ActorStateSize = 100;
    static readonly byte[] ZeroActor = new byte[ActorStateSize];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int I32(ReadOnlySpan<byte> s) => s.Length >= 4 ? MemoryMarshal.Read<int>(s) : ReadShort4(s);

    static int ReadShort4(ReadOnlySpan<byte> s)
    {
        int v = 0;
        for (int i = 0; i < s.Length; ++i)
            v |= s[i] << (8 * i);
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float F32(ReadOnlySpan<byte> s) => BitConverter.Int32BitsToSingle(I32(s));

    static void StoreI32(Span<byte> s, int v) => MemoryMarshal.Write(s, in v);

    static void StoreF32(Span<byte> s, float v) => MemoryMarshal.Write(s, in v);

    /// <summary>MSG_GetField 00671e00: a signed 1, 2 or 4 byte member (0 for any other size).</summary>
    public static int GetField(ReadOnlySpan<byte> s, int size) => size switch
    {
        1 => (sbyte)s[0],
        2 => MemoryMarshal.Read<short>(s),
        4 => I32(s),
        _ => 0,
    };

    /// <summary>MSG_GetField64 00671e20.</summary>
    public static long GetField64(ReadOnlySpan<byte> s, int size) => size == 8 ? MemoryMarshal.Read<long>(s) : GetField(s, size);

    static void SetField(Span<byte> s, int size, int value)
    {
        switch (size)
        {
            case 1: s[0] = (byte)value; break;
            case 2: BinaryPrimitives.WriteInt16LittleEndian(s, (short)value); break;
            case 4: StoreI32(s, value); break;
        }
    }

    /// <summary>MSG_CopyFieldOver 00673470.</summary>
    public static void CopyFieldOver(T6NetField[] fields, ReadOnlySpan<byte> from, Span<byte> to, int field)
    {
        int offset = fields[field].Offset;
        int size = fields[field].Size;
        if (size is 1 or 2 or 4 or 8)
            from.Slice(offset, size).CopyTo(to.Slice(offset));
    }

    static ReadOnlySpan<byte> ZeroOr(ReadOnlySpan<byte> image, byte[] zero) => image.IsEmpty ? zero : image;

    // ---------------------------------------------------------------- MSG_ValuesAreEqual / MSG_CompareRangedFloat

    static float C(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    static readonly float K_0x40360b61 = C(0x40360b61), K_0x43360b61 = C(0x43360b61), K_0x38000100 = C(0x38000100),
        K_0x3bb40168 = C(0x3bb40168), K_0x3b360b61 = C(0x3b360b61), K_0x3eb40000 = C(0x3eb40000),
        K_0x3bb40000 = C(0x3bb40000), K_0x46fffe00 = C(0x46fffe00), K_0x433609f5 = C(0x433609f5), K_0x3dcccccd = C(0x3dcccccd);

    /// <summary>MSG_CompareRangedFloat 0067cf37..: both values quantised as MSG_WriteRangedFloat does, compared.</summary>
    public static bool CompareRangedFloat(float oldValue, float value, float begin, float end, int precision)
    {
        float precF = precision;
        float range = (end - begin) * precF;
        int a = T6MsgMath.TruncLow(T6MsgMath.RangedQuantize(value, begin, end, precF, range));
        int b = T6MsgMath.TruncLow(T6MsgMath.RangedQuantize(oldValue, begin, end, precF, range));
        return a == b;
    }

    /// <summary>MSG_ValuesAreEqual 0067cd90: "is the client's copy of this member already right", per the member's coding.</summary>
    public static bool ValuesAreEqual(int bits, int size, ReadOnlySpan<byte> f, ReadOnlySpan<byte> t)
    {
        switch (size)
        {
            case 1: if ((sbyte)f[0] == (sbyte)t[0]) return true; break;
            case 2: if (MemoryMarshal.Read<short>(f) == MemoryMarshal.Read<short>(t)) return true; break;
            case 4: if (I32(f) == I32(t)) return true; break;
            case 8: if (I32(f) == I32(t) && I32(f[4..]) == I32(t[4..])) return true; break;
        }
        switch (bits)
        {
            case -0x6b: return CompareRangedFloat(F32(f), F32(t), 0.0f, 70.0f, 100);
            case -0x6a: return CompareRangedFloat(F32(f), F32(t), 0.0f, 255.0f, 100);
            case -0x69: return ((T6MsgMath.TruncInt(F32(f) * K_0x40360b61) ^ T6MsgMath.TruncInt(F32(t) * K_0x40360b61)) & 0x3ff) == 0;
            case -0x68: case -0x67: case -0x66: case -0x65:
            case -0x5c: case -0x5b: case -0x5a: case -0x42: case -0x41: case -0x40:
                return T6MsgMath.RoundBiased(F32(f)) == T6MsgMath.RoundBiased(F32(t));
            case -100: case -0x57: case -0x3e:
                return ((T6MsgMath.TruncInt(F32(f) * K_0x43360b61) ^ T6MsgMath.TruncInt(F32(t) * K_0x43360b61)) & 0xffff) == 0;
            case -0x62: return ((I32(f) ^ I32(t)) & 0xffffff) == 0;
            case -0x5f: return I32(f) / 100 == I32(t) / 100;
            case -0x56:
                return T6MsgMath.RoundBiased((F32(f) - 1.0f) * 10.0f) == T6MsgMath.RoundBiased((F32(t) - 1.0f) * 10.0f);
            case -0x55:
                return f[0] == t[0] && f[1] == t[1] && f[2] == t[2] && ((f[3] ^ t[3]) & 0xf8) == 0;
            case -0x54: case -0x50: return CompareRangedFloat(F32(f), F32(t), 0.0f, 1.0f, 1000);
            case -0x53: return CompareRangedFloat(F32(f), F32(t), 0.0f, 1.5f, 10);
            case -0x52: return CompareRangedFloat(F32(f), F32(t), 0.0f, 3.0f, 100);
            case -0x51: return CompareRangedFloat(F32(f), F32(t), 0.0f, 1.0f, 100);
            case -0x4d: return CompareRangedFloat(F32(f), F32(t), -1.0f, 1.0f, 100);
            case -0x4c:
                return CompareRangedFloat(MemoryMarshal.Read<short>(f) * K_0x38000100, MemoryMarshal.Read<short>(t) * K_0x38000100, -1.0f, 1.0f, 10);
            case -0x4b:
                return CompareRangedFloat(MemoryMarshal.Read<short>(f) * K_0x3bb40168, MemoryMarshal.Read<short>(t) * K_0x3bb40168, -90.0f, 90.0f, 10);
            case -0x4a:
                return CompareRangedFloat(MemoryMarshal.Read<short>(f) * K_0x3bb40168, MemoryMarshal.Read<short>(t) * K_0x3bb40168, -180.0f, 180.0f, 10);
            case -0x49: return CompareRangedFloat(F32(f), F32(t), -12.0f, 12.0f, 10);
            case -0x48: return CompareRangedFloat(F32(f), F32(t), -6000.0f, 6000.0f, 10);
            default: return false;
        }
    }

    // ---------------------------------------------------------------- field writers (MSG_WriteDeltaField_Internal and its callees)

    /// <summary>MSG_WriteRangedFloat 0067d650 (not the "often zero or one" variants, which no table uses): the XOR of the two quantised values in bit-length(range) bits.</summary>
    public static uint WriteRangedFloat(T6Msg? msg, float oldValue, float value, float begin, float end, int precision)
    {
        float precF = precision;
        float range = (end - begin) * precF;
        if (range > 4294967296.0f)
        {
            uint raw = T6MsgMath.AsBits(oldValue) ^ T6MsgMath.AsBits(value);
            msg?.WriteLong((int)raw);
            return raw;
        }
        uint rangeI = (uint)T6MsgMath.TruncLow(range);
        int numBits = rangeI == 0 ? 0 : 32 - BitOperations.LeadingZeroCount(rangeI);
        uint newI = (uint)T6MsgMath.TruncLow(T6MsgMath.RangedQuantize(value, begin, end, precF, range));
        uint oldI = (uint)T6MsgMath.TruncLow(T6MsgMath.RangedQuantize(oldValue, begin, end, precF, range));
        uint xor = oldI ^ newI;
        msg?.WriteBits((int)xor, numBits);
        return xor;
    }

    /// <summary>MSG_ReadRangedFloat 00673000.</summary>
    public static float ReadRangedFloat(T6Msg msg, float oldValue, float begin, float end, int precision)
    {
        float precF = precision;
        float range = (end - begin) * precF;
        if (range > 4294967296.0f)
        {
            uint word = (uint)msg.ReadLong() ^ T6MsgMath.AsBits(oldValue);
            return T6MsgMath.AsFloat(word);
        }
        uint maximum = (uint)T6MsgMath.TruncLow(range);
        int width = 0;
        for (uint r = maximum; r != 0; r >>= 1)
            ++width;
        float scaled = T6MsgMath.RangedQuantize(oldValue, begin, end, precF, range);
        uint wire = (uint)msg.ReadBits(width);
        uint value = wire ^ (uint)T6MsgMath.TruncLow(scaled);
        // fild (signed) + 2^32 when negative, fdiv precision, fadd begin, stored as float
        double d = (double)value / precF + begin;
        return (float)d;
    }

    /// <summary>MSG_WriteDeltaTime 0067d3b0 (timeBase = the snapshot's server time).</summary>
    static void WriteDeltaTime(T6Msg msg, int timeBase, int time)
    {
        int delta = time - timeBase;
        if ((uint)(delta + 0xff) < 0x100)
        {
            msg.WriteBit0();
            msg.WriteBits(-delta, 8);
            return;
        }
        msg.WriteBit1();
        msg.WriteLong(time);
    }

    /// <summary>MSG_WriteEFlags 0067d570.</summary>
    static void WriteEFlags(T6Msg msg, int oldFlags, int newFlags)
    {
        uint diff = (uint)(oldFlags ^ newFlags) & 0xffffff;
        if (diff == 0 || (diff & (diff - 1)) != 0)
        {
            msg.WriteBit1();
            msg.WriteBits(newFlags, 24);
            return;
        }
        msg.WriteBit0();
        msg.WriteBits(BitOperations.TrailingZeroCount(diff), 5);
    }

    /// <summary>MSG_WriteDeltaAngle 0067db40.</summary>
    static void WriteDeltaAngle(T6Msg msg, float oldFloat, float fullFloat)
    {
        short full = unchecked((short)T6MsgMath.TruncInt(fullFloat * K_0x43360b61));
        int delta = full - unchecked((short)T6MsgMath.TruncInt(oldFloat * K_0x43360b61));
        int abs = Math.Abs(delta);
        short[] common = T6NetFields.CommonAngleDeltas;
        for (int i = 0; i < 7; ++i)
        {
            if (common[i] != abs)
                continue;
            msg.WriteBit1();
            msg.WriteBit(delta < 0);
            msg.WriteBits(i, 3);
            return;
        }
        msg.WriteBit0();
        if (abs != 0 && abs < 0x1000)
        {
            msg.WriteBit1();
            msg.WriteBit(delta < 0);
            msg.WriteBits(abs, 12);
            return;
        }
        msg.WriteBit0();
        msg.WriteShort(full);
    }

    /// <summary>MSG_ReadDeltaAngle 006732c0.</summary>
    static float ReadDeltaAngle(T6Msg msg, float oldValue)
    {
        int value;
        if (msg.ReadBit() == 1)
        {
            int sign = msg.ReadBit() != 0 ? -1 : 1;
            int index = msg.ReadBits(3);
            int delta = index == -1 ? -1 : index == 7 ? 0 : T6NetFields.CommonAngleDeltas[index];
            value = delta * sign;
        }
        else if (msg.ReadBit() == 0)
        {
            return msg.ReadShort() * K_0x3bb40000;
        }
        else
        {
            int sign = msg.ReadBit() != 0 ? -1 : 1;
            value = msg.ReadBits(12) * sign;
        }
        int oldUnits = T6MsgMath.TruncInt(oldValue * C(0xc3360b61));
        uint word = ((uint)value - (uint)oldUnits) & 0xffff;
        int signed = word < 0x8000 ? (int)word : (int)word - 0x10000;
        return signed * K_0x3bb40000;
    }

    static int ReadEFlags(T6Msg msg, int oldFlags)
    {
        if (msg.ReadBit() == 1)
            return msg.ReadBits(24);
        int bit = msg.ReadBits(5) & 31;
        return oldFlags ^ (1 << bit);
    }

    /// <summary>MSG_WriteGroundEntityNum 00680ad0.</summary>
    static void WriteGroundEntityNum(T6Msg msg, int groundEntityNum)
    {
        if (groundEntityNum == 0x3fe)
        {
            msg.WriteBit1();
            return;
        }
        msg.WriteBit0();
        if (groundEntityNum == 0)
        {
            msg.WriteBit1();
            return;
        }
        msg.WriteBit0();
        msg.WriteBits(groundEntityNum, 2);
        msg.WriteByte(groundEntityNum >> 2);
    }

    static int ReadGroundEntity(T6Msg msg)
    {
        if (msg.ReadBit() == 1)
            return 1022;
        if (msg.ReadBit() == 1)
            return 0;
        int low = msg.ReadBits(2);
        return (msg.ReadByte() << 2) | low;
    }

    /// <summary>MSG_WriteOriginFloat 0067ca50 (k = 5) / MSG_WriteOriginZFloat 0067caa0 (k = 3).</summary>
    static void WriteOriginFloat(T6Msg msg, float value, float oldValue, int lowBits) =>
        msg.WriteSignedExpGolomb(T6MsgMath.RoundBiased(value) - T6MsgMath.RoundBiased(oldValue), lowBits);

    static float ReadOriginFloat(T6Msg msg, float oldValue, int lowBits)
    {
        uint value = msg.ReadExpGolomb0() << lowBits;
        value |= (uint)msg.ReadBits(lowBits);
        if (value != 0 && msg.ReadBit() != 0)
            value = 0u - value;
        return (int)value + oldValue;
    }

    /// <summary>MSG_WriteDeltaField_Default 00680b80 + MSG_WriteValue 0067dad0.</summary>
    static void WriteDeltaFieldDefault(T6Msg msg, in T6NetField field, ReadOnlySpan<byte> fromF, ReadOnlySpan<byte> toF)
    {
        int size = field.Size;
        int toValue;
        if (size == 1) toValue = (sbyte)toF[0];
        else if (size == 2) toValue = MemoryMarshal.Read<short>(toF);
        else if (size == 4) toValue = I32(toF);
        else
        {
            msg.WriteBit0();
            return;
        }
        if (toValue == 0)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        int fromValue = size == 1 ? (sbyte)fromF[0] : size == 2 ? MemoryMarshal.Read<short>(fromF) : I32(fromF);
        uint x = (uint)(toValue ^ fromValue);
        int count = Math.Abs(field.Bits);
        if (count != 32)
            x &= (1u << count) - 1u;
        msg.WriteValueNoXor((int)x, field.Bits);
    }

    /// <summary>MSG_ReadValue 00673240.</summary>
    static int ReadValue(T6Msg msg, ReadOnlySpan<byte> oldField, int width, int size)
    {
        bool isSigned = width < 0;
        if (isSigned)
            width = -width;
        uint value = (uint)msg.ReadValueNoXor(width);
        uint mask = width == 32 ? 0xffffffffu : (1u << (width & 31)) - 1u;
        value ^= (uint)GetField(oldField, size) & mask;
        if (isSigned && (value & (1u << ((width - 1) & 31))) != 0)
            value |= ~mask;
        return (int)value;
    }

    /// <summary>
    /// MSG_WriteDeltaField_Internal 0067dda0: writes one member. <paramref name="fromF"/> / <paramref name="toF"/> start at the member.
    /// Returns true (retail's "something was written").
    /// </summary>
    public static bool WriteDeltaFieldInternal(T6Msg msg, int time, in T6NetField field, ReadOnlySpan<byte> fromF, ReadOnlySpan<byte> toF)
    {
        int bits = field.Bits;
        switch (bits)
        {
            case 0:
            {
                int fromI = T6MsgMath.TruncInt(F32(fromF));
                float toV = F32(toF);
                int toI = T6MsgMath.TruncInt(toV);
                if (toV == 0.0f)
                {
                    msg.WriteBit0();
                    if (T6MsgMath.AsBits(toV) == 0x80000000u)
                        msg.WriteBit1();
                    else
                        msg.WriteBit0();
                    return true;
                }
                msg.WriteBit1();
                if (T6MsgMath.AsBits(toV) != 0x80000000u && (float)toI == toV && (uint)(toI + 0x1000) < 0x2000 && (uint)(fromI + 0x1000) < 0x2000)
                {
                    msg.WriteBit0();
                    uint u = (uint)((fromI + 0x1000) ^ (toI + 0x1000));
                    msg.WriteBits((int)u, 5);
                    msg.WriteByte((int)u >> 5);
                    return true;
                }
                msg.WriteBit1();
                msg.WriteLong(I32(fromF) ^ I32(toF));
                return true;
            }
            case -0x6c:
                if (I32(toF) == 0)
                {
                    msg.WriteBit0();
                    return true;
                }
                msg.WriteBit1();
                msg.WriteData(toF[..4]);
                return true;
            case -0x6b: WriteRangedFloat(msg, F32(fromF), F32(toF), 0.0f, 70.0f, 100); return true;
            case -0x6a: WriteRangedFloat(msg, F32(fromF), F32(toF), 0.0f, 255.0f, 100); return true;
            case -0x69:
            {
                float toV = F32(toF) * 1024.0f * K_0x3b360b61;
                msg.WriteBits(T6MsgMath.TruncInt(toV) & 0x3ff, 10);
                return true;
            }
            case -0x68: case -0x67: case -0x66: case -0x65:
                throw new NotSupportedException("demo-rounded float coding (MSG_WriteDemoRoundedFloat) is not ported");
            case -100: case -0x3e:
                WriteDeltaAngle(msg, F32(fromF), F32(toF));
                return true;
            case -99:
            {
                int fromI = T6MsgMath.TruncInt(F32(fromF));
                float toV = F32(toF);
                int toI = T6MsgMath.TruncInt(toV);
                if (toV == 0.0f && T6MsgMath.AsBits(toV) != 0x80000000u)
                {
                    msg.WriteBit0();
                    return true;
                }
                msg.WriteBit1();
                if (T6MsgMath.AsBits(toV) != 0x80000000u && (float)toI == toV && (uint)(toI + 0x800) < 0x1000)
                {
                    msg.WriteBit0();
                    uint u = (uint)((fromI + 0x800) ^ (toI + 0x800));
                    msg.WriteBits((int)u, 4);
                    msg.WriteByte((int)u >> 4);
                    return true;
                }
                msg.WriteBit1();
                msg.WriteLong(I32(fromF) ^ I32(toF));
                return true;
            }
            case -0x62: WriteEFlags(msg, I32(fromF), I32(toF)); return true;
            case -0x61: case -0x47: case -0x46: case -0x44:
                WriteDeltaTime(msg, time, I32(toF));
                return true;
            case -0x60: WriteGroundEntityNum(msg, GetField(toF, field.Size)); return true;
            case -0x5f: msg.WriteBits(I32(toF) / 100, 7); return true;
            case -0x5e: msg.WriteByte(GetField(toF, field.Size)); return true;
            case -0x5d: msg.WriteBits(GetField(toF, field.Size), 26); return true;
            case -0x5c: case -0x5b: case -0x42: case -0x41:
                WriteOriginFloat(msg, F32(toF), F32(fromF), 5);
                return true;
            case -0x5a: case -0x40:
                WriteOriginFloat(msg, F32(toF), F32(fromF), 3);
                return true;
            case -0x59:
            {
                int fromI = T6MsgMath.TruncInt(F32(fromF));
                float toV = F32(toF);
                int toI = T6MsgMath.TruncInt(toV);
                if ((float)toI == toV && T6MsgMath.AsBits(toV) != 0x80000000u && (uint)(toI + 0x1000) < 0x2000)
                {
                    msg.WriteBit0();
                    uint u = (uint)((fromI + 0x1000) ^ (toI + 0x1000));
                    msg.WriteBits((int)u, 5);
                    msg.WriteByte((int)u >> 5);
                    return true;
                }
                msg.WriteBit1();
                msg.WriteLong(I32(fromF) ^ I32(toF));
                return true;
            }
            case -0x58: msg.WriteLong(I32(fromF) ^ I32(toF)); return true;
            case -0x57: msg.WriteAngle16(F32(toF)); return true;
            case -0x56:
                msg.WriteBits(T6MsgMath.RoundBiased((F32(toF) - 1.0f) * 10.0f), 6);
                return true;
            case -0x55:
            {
                byte fa = fromF[3], ta = toF[3];
                bool rgbSame = fromF[0] == toF[0] && fromF[1] == toF[1] && fromF[2] == toF[2];
                if (((fa == 0xff && ta == 0) || (fa == 0 && ta == 0xff)) && rgbSame)
                {
                    msg.WriteBit1();
                    return true;
                }
                msg.WriteBit0();
                if (rgbSame)
                {
                    msg.WriteBit1();
                }
                else
                {
                    msg.WriteBit0();
                    msg.WriteByte(toF[0]);
                    msg.WriteByte(toF[1]);
                    msg.WriteByte(toF[2]);
                }
                msg.WriteBits(ta >> 3, 5);
                return true;
            }
            case -0x54: case -0x53: case -0x52:
                throw new NotSupportedException("ranged float coding with the often-zero-or-one flag has no retail reader and no table uses it");
            case -0x51: WriteRangedFloat(msg, F32(fromF), F32(toF), 0.0f, 1.0f, 100); return true;
            case -0x50: WriteRangedFloat(msg, F32(fromF), F32(toF), 0.0f, 1.0f, 1000); return true;
            case -0x4f:
            {
                int d = I32(toF) - I32(fromF);
                if ((uint)(d + 0x40) < 0x80)
                {
                    msg.WriteBits(0, 2);
                    msg.WriteBits(d, 7);
                }
                else if ((uint)(d + 0x1000) < 0x2000)
                {
                    msg.WriteBits(1, 2);
                    msg.WriteBits(d, 13);
                }
                else if ((uint)(d + 0x800000) < 0x1000000)
                {
                    msg.WriteBits(2, 2);
                    msg.WriteByte(d);
                    msg.WriteShort(d >> 8);
                }
                else
                {
                    msg.WriteBits(3, 2);
                    msg.WriteLong(d);
                }
                return true;
            }
            case -0x4e:
                throw new NotSupportedException("MSG_WriteDeltaFrameTime coding: no table uses it and the retail reader has no case for it");
            case -0x4d: WriteRangedFloat(msg, F32(fromF), F32(toF), -1.0f, 1.0f, 100); return true;
            case -0x4c:
                WriteRangedFloat(msg, MemoryMarshal.Read<short>(fromF) * K_0x38000100, MemoryMarshal.Read<short>(toF) * K_0x38000100, -1.0f, 1.0f, 10);
                return true;
            case -0x4b:
                WriteRangedFloat(msg, MemoryMarshal.Read<short>(fromF) * K_0x3bb40168, MemoryMarshal.Read<short>(toF) * K_0x3bb40168, -90.0f, 90.0f, 10);
                return true;
            case -0x4a:
                WriteRangedFloat(msg, MemoryMarshal.Read<short>(fromF) * K_0x3bb40168, MemoryMarshal.Read<short>(toF) * K_0x3bb40168, -180.0f, 180.0f, 10);
                return true;
            case -0x49: WriteRangedFloat(msg, F32(fromF), F32(toF), -12.0f, 12.0f, 10); return true;
            case -0x48: WriteRangedFloat(msg, F32(fromF), F32(toF), -6000.0f, 6000.0f, 10); return true;
            case -0x45: case -0x43: msg.WriteLong(I32(toF)); return true;
            case -0x3f: case -0x3d:
            {
                float toV = F32(toF);
                if (toV == 0.0f)
                {
                    msg.WriteBit0();
                    msg.WriteBit0();
                    return true;
                }
                msg.WriteBit1();
                int toI = T6MsgMath.TruncInt(toV);
                if ((float)toI == toV)
                {
                    msg.WriteBit0();
                    msg.WriteSignedNonZeroExpGolomb(toI);
                    return true;
                }
                msg.WriteBit1();
                msg.WriteLong(I32(toF));
                return true;
            }
            case -0x3c: msg.WriteSignedNonZeroExpGolomb0(I32(toF) - I32(fromF)); return true;
            case -0x3b:
                msg.WriteSignedExpGolomb0((-1 - GetField(fromF, field.Size)) + GetField(toF, field.Size));
                return true;
            case -0x3a: msg.WriteValueNoXor(GetField(toF, field.Size), 8); return true;
            case -0x39: msg.WriteBits((int)GetField64(toF, field.Size), 0x1f); return true;
            default:
                WriteDeltaFieldDefault(msg, field, fromF, toF);
                return true;
        }
    }

    /// <summary>MSG_ReadDeltaField 00675500: <paramref name="noXor"/> reads the member against zero (the writer zeroed the "from" of a member it sent whole).</summary>
    public static void ReadDeltaField(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, in T6NetField field, bool noXor)
    {
        ReadOnlySpan<byte> old = noXor ? ZeroField : from[field.Offset..];
        Span<byte> output = to[field.Offset..];
        int bits = field.Bits;
        switch (bits)
        {
            case 0:
                if (msg.ReadBit() == 0)
                    StoreI32(output, msg.ReadBit() << 31);
                else if (msg.ReadBit() == 0)
                    ReadCompactFloat(msg, old, output, 5, 4096u);
                else
                    ReadRawFloat(msg, old, output);
                return;
            case -63: case -61:
                if (msg.ReadBit() == 0)
                    StoreI32(output, msg.ReadBit() != 0 ? int.MinValue : 0);
                else if (msg.ReadBit() != 0)
                    StoreI32(output, msg.ReadLong());
                else
                    StoreF32(output, msg.ReadSignedNonZeroExpGolomb());
                return;
            case -89:
                if (msg.ReadBit() == 0)
                    ReadCompactFloat(msg, old, output, 5, 4096u);
                else
                    ReadRawFloat(msg, old, output);
                return;
            case -88: ReadRawFloat(msg, old, output); return;
            case -99:
                if (msg.ReadBit() == 0)
                    StoreI32(output, 0);
                else if (msg.ReadBit() != 0)
                    ReadRawFloat(msg, old, output);
                else
                    ReadCompactFloat(msg, old, output, 4, 2048u);
                return;
            case -76: case -75: case -74: ReadShortFloat(msg, old, output, bits); return;
            case -81: StoreF32(output, ReadRangedFloat(msg, F32(old), 0.0f, 1.0f, 100)); return;
            case -80: StoreF32(output, ReadRangedFloat(msg, F32(old), 0.0f, 1.0f, 1000)); return;
            case -77: StoreF32(output, ReadRangedFloat(msg, F32(old), -1.0f, 1.0f, 100)); return;
            case -73: StoreF32(output, ReadRangedFloat(msg, F32(old), -12.0f, 12.0f, 10)); return;
            case -72: StoreF32(output, ReadRangedFloat(msg, F32(old), -6000.0f, 6000.0f, 10)); return;
            case -106: StoreF32(output, ReadRangedFloat(msg, F32(old), 0.0f, 255.0f, 100)); return;
            case -107: StoreF32(output, ReadRangedFloat(msg, F32(old), 0.0f, 70.0f, 100)); return;
            case -98: StoreI32(output, ReadEFlags(msg, I32(old))); return;
            case -97: case -70: case -68: case -71:
            {
                int v = msg.ReadBit() != 0 ? msg.ReadLong() : time - msg.ReadBits(8);
                StoreI32(output, v);
                return;
            }
            case -69: case -67: StoreI32(output, msg.ReadLong()); return;
            case -96: SetField(output, field.Size, ReadGroundEntity(msg)); return;
            case -94: SetField(output, field.Size, msg.ReadByte()); return;
            case -93: SetField(output, field.Size, msg.ReadBits(26)); return;
            case -58: SetField(output, field.Size, msg.ReadValueNoXor(8)); return;
            case -59:
            {
                int previous = GetField(old, field.Size);
                int value = msg.ReadSignedExpGolomb0();
                SetField(output, field.Size, previous + value + 1);
                return;
            }
            case -95: StoreI32(output, msg.ReadBits(7) * 100); return;
            case -92: case -91: case -66: case -65:
                StoreF32(output, ReadOriginFloat(msg, F32(old), 5));
                return;
            case -90: case -64:
                StoreF32(output, ReadOriginFloat(msg, F32(old), 3));
                return;
            case -103: case -102: case -101: case -104:
                throw new NotSupportedException("demo-rounded float coding (MSG_ReadDemoRoundedFloat) is not ported");
            case -105:
                StoreF32(output, msg.ReadBits(10) * K_0x3eb40000);
                return;
            case -87:
                StoreF32(output, msg.ReadShort() * K_0x3bb40000);
                return;
            case -100: case -62:
                StoreF32(output, ReadDeltaAngle(msg, F32(old)));
                return;
            case -60:
            {
                uint delta = msg.ReadExpGolomb0() + 1u;
                if (msg.ReadBit() != 0)
                    delta = 0u - delta;
                int previous = GetField(old, field.Size);
                SetField(output, field.Size, (int)(delta + (uint)previous));
                return;
            }
            case -86:
                StoreF32(output, msg.ReadBits(6) * K_0x3dcccccd + 1.0f);
                return;
            case -85: ReadColor(msg, old, output); return;
            case -79:
            {
                int value = ReadSignedDelta(msg);
                StoreI32(output, I32(old) + value);
                return;
            }
            case -108:
                if (msg.ReadBit() != 0)
                    msg.ReadData(output[..4]);
                else
                    StoreI32(output, 0);
                return;
            case -57:
            {
                int value = msg.ReadBits(31);
                StoreI32(output[4..], value < 0 ? -1 : 0);
                StoreI32(output, value);
                return;
            }
            case -84: case -83: case -82: case -78:
                throw new NotSupportedException("coding without a retail reader case");
            default:
                SetField(output, field.Size, msg.ReadBit() == 0 ? 0 : ReadValue(msg, old, field.Bits, field.Size));
                return;
        }
    }

    static void ReadCompactFloat(T6Msg msg, ReadOnlySpan<byte> old, Span<byte> output, int lowBits, uint bias)
    {
        uint encoded = (uint)msg.ReadBits(lowBits);
        encoded += (uint)msg.ReadByte() << lowBits;
        int oldI = T6MsgMath.TruncInt(F32(old));
        int decoded = (int)((encoded ^ ((uint)oldI + bias)) - bias);
        StoreF32(output, decoded);
    }

    static void ReadRawFloat(T6Msg msg, ReadOnlySpan<byte> old, Span<byte> output)
    {
        uint encoded = (uint)msg.ReadLong();
        StoreI32(output, I32(old) ^ (int)encoded);
    }

    static void ReadShortFloat(T6Msg msg, ReadOnlySpan<byte> old, Span<byte> output, int bits)
    {
        short oldShort = MemoryMarshal.Read<short>(old);
        float oldScale = bits == -76 ? K_0x38000100 : K_0x3bb40168;
        float oldValue = oldShort * oldScale;
        float decoded;
        if (bits == -76) decoded = ReadRangedFloat(msg, oldValue, -1.0f, 1.0f, 10);
        else if (bits == -75) decoded = ReadRangedFloat(msg, oldValue, -90.0f, 90.0f, 10);
        else decoded = ReadRangedFloat(msg, oldValue, -180.0f, 180.0f, 10);
        float scale = bits == -76 ? K_0x46fffe00 : K_0x433609f5;
        float scaled = decoded * scale;
        float input = scaled + 0.5f;
        int rounded = (int)Math.Floor((double)input);
        BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)rounded);
    }

    static void ReadColor(T6Msg msg, ReadOnlySpan<byte> old, Span<byte> output)
    {
        if (msg.ReadBit() != 0)
        {
            old[..4].CopyTo(output);
            output[3] = (byte)((old[3] != 0 ? 1 : 0) - 1);
            return;
        }
        if (msg.ReadBit() == 0)
        {
            output[0] = (byte)msg.ReadByte();
            output[1] = (byte)msg.ReadByte();
            output[2] = (byte)msg.ReadByte();
        }
        byte alpha = (byte)(msg.ReadBits(5) << 3);
        output[3] = (byte)((alpha >> 5) | alpha);
    }

    static int ReadSignedDelta(T6Msg msg)
    {
        uint value;
        switch (msg.ReadBits(2))
        {
            case 0:
                value = (uint)msg.ReadBits(7);
                if ((value & 0x40) != 0) value |= 0xffffff80u;
                break;
            case 1:
                value = (uint)msg.ReadBits(13);
                if ((value & 0x1000) != 0) value |= 0xffffe000u;
                break;
            case 2:
                value = (uint)msg.ReadByte();
                value |= (uint)msg.ReadShort() << 8;
                if ((value & 0x800000) != 0) value |= 0xff000000u;
                break;
            default:
                value = (uint)msg.ReadLong();
                break;
        }
        return (int)value;
    }

    // ---------------------------------------------------------------- field list level (msg.obj / sv_msg_write.obj)

    /// <summary>MSG_EncodeSkippedFields 0067d9b0.</summary>
    public static void EncodeSkippedFields(T6Msg msg, int numFieldsSkipped, int skippedFieldBits)
    {
        if (skippedFieldBits == 1)
        {
            for (int n = numFieldsSkipped - 1; n > 0; --n)
                msg.WriteBit0();
            msg.WriteBit1();
            return;
        }
        if (numFieldsSkipped == 1)
        {
            msg.WriteBit1();
            return;
        }
        msg.WriteBit0();
        int k = 1 << skippedFieldBits;
        int rest = numFieldsSkipped - 1;
        for (; k - 1 <= rest; rest += 1 - k)
            msg.WriteBits(-1, skippedFieldBits);
        msg.WriteBits(rest, skippedFieldBits);
    }

    /// <summary>MSG_ReadNumFieldsSkipped 006733b0.</summary>
    public static int ReadNumFieldsSkipped(T6Msg msg, int width)
    {
        if (width == 1)
        {
            int count = 0;
            do { ++count; } while (msg.ReadBit() == 0);
            return count;
        }
        if (msg.ReadBit() != 0)
            return 1;
        int total = 1;
        int chunk = msg.ReadBits(width);
        int maximum = (1 << width) - 1;
        while (chunk == maximum)
        {
            total += maximum;
            chunk = msg.ReadBits(width);
        }
        return total + chunk;
    }

    /// <summary>MSG_GetLastChangedField 0067ef80: index + 1 of the last member that differs, 0 when none.</summary>
    public static int GetLastChangedField(ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, int numFields, T6NetField[] fields)
    {
        for (int i = numFields - 1; i >= 0; --i)
        {
            ref readonly T6NetField f = ref fields[i];
            if (!ValuesAreEqual(f.Bits, f.Size, from[f.Offset..], to[f.Offset..]))
                return i + 1;
        }
        return 0;
    }

    /// <summary>MSG_WriteDeltaFields 0067e880 (objectives, clients, actors, match state).</summary>
    public static void WriteDeltaFields(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to,
        bool force, int lastChanged, int numFields, T6NetField[] fields, int skippedFieldBits)
    {
        int last = lastChanged;
        if (!force && lastChanged < 0)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        msg.WriteBit0();
        int countBits = numFields == 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)numFields);
        msg.WriteBits(lastChanged, countBits);
        int lastWritten = -1;
        if (last >= 0)
        {
            for (int i = 0; i <= last; ++i)
            {
                ref readonly T6NetField f = ref fields[i];
                if (f.Hint == 2 && i != last)
                    continue;
                bool unlinkedZero = info.EntJustUnlinked && (uint)(f.Bits + 0x42) <= 5;
                ReadOnlySpan<byte> fromF = unlinkedZero ? ZeroField : from[f.Offset..];
                if (unlinkedZero || !ValuesAreEqual(f.Bits, f.Size, from[f.Offset..], to[f.Offset..]))
                {
                    EncodeSkippedFields(msg, i - lastWritten, skippedFieldBits);
                    if (WriteDeltaFieldInternal(msg, time, in f, fromF, to[f.Offset..]))
                        lastWritten = i;
                }
            }
        }
        for (int i = 0; i < last; ++i)
        {
            ref readonly T6NetField f = ref fields[i];
            if (f.Hint != 2)
                continue;
            bool unlinkedZero = info.EntJustUnlinked && (uint)(f.Bits + 0x42) <= 5;
            WriteDeltaFieldInternal(msg, time, in f, unlinkedZero ? ZeroField : from[f.Offset..], to[f.Offset..]);
        }
    }

    /// <summary>The reader of MSG_WriteDeltaFields (DeltaFieldReader::ReadFields, MSG_ReadDeltaFields 00673580). <paramref name="to"/> is made a copy of <paramref name="from"/> first.</summary>
    public static void ReadDeltaFields(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, int count, T6NetField[] fields, int skipWidth)
    {
        from.CopyTo(to);
        if (msg.ReadBit() == 0)
        {
            for (int i = 0; i < count; ++i)
                CopyFieldOver(fields, from, to, i);
            return;
        }
        msg.ReadBit();
        int width = count == 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)count);
        int lastChanged = msg.ReadBits(width);
        if (lastChanged > count || lastChanged < 0)
        {
            msg.Overflowed = true;
            return;
        }
        if (lastChanged != -1)
        {
            int previous = -1;
            int changed;
            do
            {
                changed = previous + ReadNumFieldsSkipped(msg, skipWidth);
                previous++;
                while (previous < changed)
                {
                    CopyFieldOver(fields, from, to, previous);
                    previous++;
                }
                if (changed >= count)
                {
                    msg.Overflowed = true;
                    return;
                }
                ReadDeltaField(msg, time, from, to, in fields[changed], false);
                previous = changed;
            }
            while (changed != lastChanged && !msg.Overflowed);
        }
        for (int i = 0; i < lastChanged; ++i)
        {
            if (fields[i].Hint == 2)
                ReadDeltaField(msg, time, from, to, in fields[i], false);
        }
        for (int i = lastChanged + 1; i < count; ++i)
            CopyFieldOver(fields, from, to, i);
    }

    /// <summary>MSG_WriteEntityIndex 0067d330 (index bits 10 for entities, 5 for clients and actors, 0 for the match state).</summary>
    public static void WriteEntityIndex(T6Msg msg, int index, int indexBits)
    {
        if (index - msg.LastEntityRef == 1)
        {
            msg.WriteBit1();
            msg.LastEntityRef = index;
            return;
        }
        msg.WriteBit0();
        if (indexBits == 10)
        {
            if (index - msg.LastEntityRef < 0x10)
            {
                msg.WriteBit0();
                msg.WriteBits(index - msg.LastEntityRef, 4);
                msg.LastEntityRef = index;
                return;
            }
            msg.WriteBit1();
        }
        msg.WriteBits(index, indexBits);
        msg.LastEntityRef = index;
    }

    /// <summary>The reader of MSG_WriteEntityIndex (CL_ParsePacketEntities 004e81f0 / CL_ParsePacketClients 004e6b90): the next index, or -1 when the message ended.</summary>
    public static int ReadEntityIndex(T6Msg msg, int indexBits)
    {
        int bit = msg.ReadBit();
        if (bit < 0)
            return -1;
        if (bit != 0)
        {
            msg.LastEntityRef++;
        }
        else if (indexBits == 10)
        {
            int second = msg.ReadBit();
            if (second == 0)
                msg.LastEntityRef += msg.ReadBits(4);
            else
                msg.LastEntityRef = msg.ReadBits(10);
        }
        else
        {
            msg.LastEntityRef = msg.ReadBits(indexBits);
        }
        return msg.Overflowed ? -1 : msg.LastEntityRef;
    }

    /// <summary>MSG_WriteDeltaStruct 00680c00: the index of <paramref name="to"/> (its first int), the "not removed" bit and the fields. Returns the bits written.</summary>
    public static int WriteDeltaStruct(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool force,
        int numFields, int indexBits, T6NetField[] fields, bool changeBit, int skippedFieldBits)
    {
        int start = msg.BitPosition;
        int last = GetLastChangedField(from, to, numFields, fields);
        if (last == 0)
        {
            if (!force)
                return 0;
            if (changeBit)
                msg.WriteBit1();
            WriteEntityIndex(msg, I32(to), indexBits);
            msg.WriteBit0();
            msg.WriteBit0();
        }
        else
        {
            if (changeBit)
                msg.WriteBit1();
            WriteEntityIndex(msg, I32(to), indexBits);
            msg.WriteBit0();
            WriteDeltaFields(info, msg, time, from, to, force, last - 1, numFields, fields, skippedFieldBits);
        }
        return msg.BitPosition - start;
    }

    /// <summary>MSG_WriteDeltaClient 0067ecf0. <paramref name="to"/> empty = the client left (removal); <paramref name="from"/> empty = a zero baseline.</summary>
    public static void WriteDeltaClient(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool force)
    {
        T6NetFieldList list = T6NetFields.ClientState;
        from = ZeroOr(from, ZeroClient);
        if (!to.IsEmpty)
        {
            WriteDeltaStruct(info, msg, time, from, to, force, list.Count, 5, list.Fields, true, 1);
            return;
        }
        msg.WriteBit1();
        WriteEntityIndex(msg, I32(from), 5);
        msg.WriteBit1();
    }

    /// <summary>MSG_WriteDeltaActor 0067ee40 (actorState_s: 100 bytes, 5 index bits, 3 skip bits).</summary>
    public static void WriteDeltaActor(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool force)
    {
        T6NetFieldList list = T6NetFields.ActorState;
        from = ZeroOr(from, ZeroActor);
        if (!to.IsEmpty)
        {
            WriteDeltaStruct(info, msg, time, from, to, force, list.Count, 5, list.Fields, true, 3);
            return;
        }
        msg.WriteBit1();
        WriteEntityIndex(msg, I32(from), 5);
        msg.WriteBit1();
    }

    /// <summary>MSG_WriteDeltaMatchState 006809a0 (always forced; no leading change bit; the index bits are 0).</summary>
    public static void WriteDeltaMatchState(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
    {
        T6NetFieldList list = T6NetFields.MatchState;
        WriteDeltaStruct(info, msg, time, ZeroOr(from, ZeroMatch), to, true, list.Count, 0, list.Fields, false, 1);
    }

    /// <summary>MSG_ReadDeltaClient 006737e0 (the caller read the index: <paramref name="number"/>); returns 1 when the client was removed.</summary>
    public static int ReadDeltaClient(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, int number)
    {
        T6NetFieldList list = T6NetFields.ClientState;
        from = ZeroOr(from, ZeroClient);
        if (msg.ReadBit() == 1)
            return 1;
        ReadDeltaFields(msg, time, from, to, list.Count, list.Fields, 1);
        StoreI32(to, number);
        return 0;
    }

    /// <summary>MSG_ReadDeltaActor 006738b0.</summary>
    public static int ReadDeltaActor(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, int number)
    {
        T6NetFieldList list = T6NetFields.ActorState;
        from = ZeroOr(from, ZeroActor);
        if (msg.ReadBit() == 1)
            return 1;
        ReadDeltaFields(msg, time, from, to, list.Count, list.Fields, 3);
        StoreI32(to, number);
        return 0;
    }

    /// <summary>MSG_ReadDeltaMatchState 00673700 (reads the index bit itself).</summary>
    public static void ReadDeltaMatchState(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to)
    {
        T6NetFieldList list = T6NetFields.MatchState;
        if (msg.ReadBit() == 0)
            msg.LastEntityRef = msg.ReadBits(0);
        else
            msg.LastEntityRef++;
        from = ZeroOr(from, ZeroMatch);
        if (msg.ReadBit() == 1)
            return;
        ReadDeltaFields(msg, time, from, to, list.Count, list.Fields, 1);
        StoreI32(to, 0);
    }

    // ---------------------------------------------------------------- entities

    const int EfiIsLinked = 1, EfiPosTrDelta = 2, EfiPosTrDuration = 4, EfiAposTrDelta = 8, EfiAposTrDuration = 16;

    static int TrTypeFlags(byte trType, int delta, int duration) => trType switch
    {
        0 or 1 or 3 or 6 or 10 or 12 or 13 or 14 => delta,
        _ => delta | duration,
    };

    /// <summary>MSG_GetEntityFieldInfoFlags 0067ebb0.</summary>
    static int GetEntityFieldInfoFlags(ReadOnlySpan<byte> es)
    {
        int linked = MemoryMarshal.Read<ushort>(es[GL.entityState_s.clientLinkInfo..]) != 0 ? EfiIsLinked : 0;
        int flags = linked | TrTypeFlags(es[GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trType], EfiPosTrDelta, EfiPosTrDuration);
        flags |= TrTypeFlags(es[GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trType], EfiAposTrDelta, EfiAposTrDuration);
        return flags;
    }

    /// <summary>MSG_ShouldEntityFieldBeForcedSent 0067eb10.</summary>
    static bool ShouldEntityFieldBeForcedSent(T6SnapshotInfo info, in T6NetField field, int fromFlags, int toFlags)
    {
        switch (field.Bits)
        {
            case -0x45:
                return !info.FromBaseline && (fromFlags & EfiAposTrDuration) == 0 && (toFlags & EfiAposTrDuration) != 0;
            case -0x43:
                return !info.FromBaseline && (fromFlags & EfiPosTrDuration) == 0 && (toFlags & EfiPosTrDuration) != 0;
            case -0x42: case -0x41: case -0x40: case -0x3e:
                return info.EntJustUnlinked;
            case -0x3f:
                return info.EntJustUnlinked && (toFlags & EfiPosTrDelta) != 0;
            case -0x3d:
                return info.EntJustUnlinked && (toFlags & EfiAposTrDelta) != 0;
            default:
                return false;
        }
    }

    /// <summary>MSG_ShouldSendEntityField 0067ec40.</summary>
    static bool ShouldSendEntityField(T6SnapshotInfo info, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, in T6NetField field, int fromFlags, int toFlags)
    {
        if (ShouldEntityFieldBeForcedSent(info, in field, fromFlags, toFlags))
            return true;
        bool skip;
        switch (field.Bits)
        {
            case -0x45:
                if ((toFlags & EfiIsLinked) != 0) goto compare;
                skip = (toFlags & EfiAposTrDuration) == 0;
                break;
            case -0x43:
                if ((toFlags & EfiIsLinked) != 0) goto compare;
                skip = (toFlags & EfiPosTrDuration) == 0;
                break;
            case -0x42: case -0x41: case -0x40: case -0x3e:
                if ((toFlags & EfiIsLinked) != 0)
                    return false;
                goto compare;
            case -0x3f:
                if ((toFlags & EfiIsLinked) != 0) goto compare;
                skip = (toFlags & EfiPosTrDelta) == 0;
                break;
            case -0x3d:
                if ((toFlags & EfiIsLinked) != 0) goto compare;
                skip = (toFlags & EfiAposTrDelta) == 0;
                break;
            default:
                goto compare;
        }
        if (skip)
            return false;
    compare:
        return !ValuesAreEqual(field.Bits, field.Size, from[field.Offset..], to[field.Offset..]);
    }

    /// <summary>MSG_GetBitFieldIndex 0067f3f0: the row of the list's precomputed masks that equals <paramref name="fieldsChanged"/> (match = true), else the row with the fewest differing bits among the first 128 (match = false); -1 only when <paramref name="match"/> is already set on entry.</summary>
    public static int GetBitFieldIndex(ReadOnlySpan<uint> fieldsChanged, T6NetFieldList list, ref bool match)
    {
        int rowSize = list.RowSize;
        int count = list.RowCount;
        uint[] rows = list.BitRows;
        for (int row = 0; row < count; ++row)
        {
            int w = 0;
            int baseIndex = row * rowSize;
            for (; w < rowSize; ++w)
            {
                if (rows[baseIndex + w] != fieldsChanged[w])
                    break;
            }
            if (w == rowSize)
            {
                match = true;
                return row;
            }
        }
        if (match)
            return -1;
        int limit = Math.Min(count, 0x80);
        int best = 999;
        int bestIndex = 0;
        for (int row = 0; row < limit; ++row)
        {
            int baseIndex = row * rowSize;
            int pop = 0;
            int w = 0;
            bool skipped = false;
            if (rowSize != 0)
            {
                do
                {
                    if (best <= pop)
                    {
                        skipped = true;
                        break;
                    }
                    pop += BitOperations.PopCount(rows[baseIndex + w] ^ fieldsChanged[w]);
                    ++w;
                }
                while (w < rowSize);
            }
            if (skipped)
                continue;
            if (pop < best)
            {
                bestIndex = row;
                best = pop;
                if (pop < 2)
                    return row;
            }
        }
        return bestIndex;
    }

    /// <summary>MSG_WriteEntityDeltaFields 00680e30: the changed-member bit mask against the list's rows, then the members.</summary>
    static void WriteEntityDeltaFields(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to,
        bool force, int lastChanged, int numFields, T6NetFieldList list, Span<uint> mask)
    {
        if (!force && lastChanged < 0)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        if (!info.EntJustUnlinked)
            msg.WriteBit0();
        else
            msg.WriteBit1();
        short eType = MemoryMarshal.Read<short>(to[GL.entityState_s.eType..]);
        if ((mask[0] & 1) == 0)
        {
            msg.WriteBit0();
        }
        else
        {
            msg.WriteBit1();
            msg.WriteValueNoXor(eType, 8);
        }
        bool match = false;
        int rowIndex = 0;
        if (list.HasBitField)
        {
            rowIndex = GetBitFieldIndex(mask, list, ref match);
            if (rowIndex < 0)
                rowIndex = 0;
        }
        msg.WriteRiceGolomb((uint)rowIndex, list.MBits);
        if (!match)
        {
            int words = list.RowSize;
            if (words == 0)
                words = ((numFields - 1) >> 5) + 1;
            uint gap = 0;
            for (int w = 0; w < words; ++w)
            {
                uint rowWord = list.RowSize == 0 ? 0u : list.BitRows[rowIndex * list.RowSize + w];
                uint diff = rowWord ^ mask[w];
                if (diff == 0)
                {
                    gap += 32;
                    continue;
                }
                for (uint bit = 1; bit != 0; bit <<= 1)
                {
                    if ((diff & bit) != 0)
                    {
                        msg.WriteBit1();
                        msg.WriteRiceGolomb(gap, 3);
                        gap = 0xffffffffu;
                    }
                    ++gap;
                }
            }
        }
        msg.WriteBit0();
        mask[0] &= 0xfffffffeu;
        T6NetField[] fields = list.Fields;
        for (int i = 1; i < numFields; ++i)
        {
            if ((mask[i >> 5] & (1u << (i & 31))) == 0)
                continue;
            ref readonly T6NetField f = ref fields[i];
            bool unlinkedZero = info.EntJustUnlinked && (uint)(f.Bits + 0x42) <= 5;
            WriteDeltaFieldInternal(msg, time, in f, unlinkedZero ? ZeroField : from[f.Offset..], to[f.Offset..]);
        }
    }

    /// <summary>MSG_WriteEntityDelta 00681170: one entity against its previous state. Returns the bits written (0 when nothing changed and not forced).</summary>
    static int WriteEntityDelta(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool force, T6NetFieldList list)
    {
        int start = msg.BitPosition;
        Span<uint> mask = stackalloc uint[3];
        int last = -1;
        int toFlags = GetEntityFieldInfoFlags(to);
        int fromFlags = GetEntityFieldInfoFlags(from);
        T6NetField[] fields = list.Fields;
        int numFields = fields.Length;
        for (int i = 0; i < numFields; ++i)
        {
            if (ShouldSendEntityField(info, from, to, in fields[i], fromFlags, toFlags))
            {
                mask[i >> 5] |= 1u << (i & 31);
                last = i;
            }
        }
        int number = I32(to);
        if (last >= 0)
        {
            WriteEntityIndex(msg, number, 10);
            msg.WriteBit0();
            WriteEntityDeltaFields(info, msg, time, from, to, force, last, numFields, list, mask);
        }
        else
        {
            if (!force)
                return 0;
            WriteEntityIndex(msg, number, 10);
            msg.WriteBit0();
            msg.WriteBit0();
        }
        return msg.BitPosition - start;
    }

    /// <summary>The list MSG_WriteEntityDeltaForEType 0067eab0 picks: s_entityNetFieldList[min(eType, 21)].</summary>
    public static T6NetFieldList EntityListForEType(int eType) => T6NetFields.Entity[Math.Clamp(eType, 0, 21)];

    /// <summary>
    /// MSG_WriteEntity 00681510: <paramref name="to"/> empty = the entity is removed (its index and a removal bit); otherwise the delta
    /// from <paramref name="from"/> (the zero image with the number set for an entity new to the client; SV_EmitPacketEntities
    /// sets <see cref="T6SnapshotInfo.FromBaseline"/> for those). Returns the bits written. <paramref name="force"/> = DELTA_FLAGS_FORCE.
    /// </summary>
    public static int WriteEntity(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool force)
    {
        if (info.PacketIsDelta && info.EntNeverChanges)
            return 0;
        if (!to.IsEmpty)
        {
            bool unlinked = !from.IsEmpty && MemoryMarshal.Read<ushort>(to[GL.entityState_s.clientLinkInfo..]) == 0
                && MemoryMarshal.Read<ushort>(from[GL.entityState_s.clientLinkInfo..]) != 0;
            info.EntJustUnlinked = unlinked;
            short eType = MemoryMarshal.Read<short>(to[GL.entityState_s.eType..]);
            return WriteEntityDelta(info, msg, time, ZeroOr(from, ZeroEntity), to, force, EntityListForEType(eType));
        }
        int start = msg.BitPosition;
        WriteEntityIndex(msg, I32(from), 10);
        msg.WriteBit1();
        return msg.BitPosition - start;
    }

    /// <summary>SV_EmitPacketEntities's terminator (index 0x3ff).</summary>
    public static void WriteEntityEnd(T6Msg msg) => WriteEntityIndex(msg, 0x3ff, 10);

    /// <summary>
    /// MSG_ReadDeltaEntityStruct 00675e90 (EntityDeltaDecoder::Read): the caller read the index (<see cref="ReadEntityIndex"/>); returns 1 when the entity was removed.
    /// </summary>
    public static int ReadDeltaEntity(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, int number)
    {
        from = ZeroOr(from, ZeroEntity);
        if (msg.ReadBit() == 1)
            return 1;
        if (msg.ReadBit() == 0)
        {
            from[..GL.entityState_s.Size].CopyTo(to);
            return 0;
        }
        bool compressed = msg.ReadBit() != 0;
        short fromType = MemoryMarshal.Read<short>(from[GL.entityState_s.eType..]);
        short eType = msg.ReadBit() == 0 ? fromType : (short)msg.ReadValueNoXor(8);
        if (eType == fromType)
            from[..GL.entityState_s.Size].CopyTo(to);
        else
            to[..GL.entityState_s.Size].Clear();
        MemoryMarshal.Write(to[GL.entityState_s.eType..], in eType);
        T6NetFieldList list = EntityListForEType(eType);
        StoreI32(to, number);
        Span<uint> mask = stackalloc uint[3];
        uint row = msg.ReadRiceGolomb(list.MBits);
        int words = list.RowSize;
        if (row >= (uint)Math.Max(list.RowCount, 1) || words > 3)
        {
            msg.Overflowed = true;
            return 0;
        }
        list.BitRows.AsSpan((int)row * words, words).CopyTo(mask);
        uint next = 0;
        while (msg.ReadBit() > 0)
        {
            int index = (int)(next + msg.ReadRiceGolomb(3));
            if (index < 0 || index >= words * 32) // retail does not check; a row of the image can have bits past the list's last member
            {
                msg.Overflowed = true;
                return 0;
            }
            mask[index >> 5] ^= 1u << (index & 31);
            next = (uint)index + 1;
        }
        mask[0] &= 0xfffffffeu;
        T6NetField[] fields = list.Fields;
        for (int i = 1; i < fields.Length; ++i)
        {
            if ((mask[i >> 5] & (1u << (i & 31))) == 0)
            {
                CopyFieldOver(fields, from, to, i);
            }
            else
            {
                bool noXor = compressed && (uint)(fields[i].Bits + 66) <= 5;
                ReadDeltaField(msg, time, from, to, in fields[i], noXor);
            }
            if (msg.Overflowed)
                break;
        }
        return 0;
    }

    // ---------------------------------------------------------------- player state

    static int PsInt(ReadOnlySpan<byte> ps, int offset) => MemoryMarshal.Read<int>(ps[offset..]);
    static float PsFloat(ReadOnlySpan<byte> ps, int offset) => MemoryMarshal.Read<float>(ps[offset..]);
    const int HudElemSize = GL.hudelem_s.Size;
    const int HudElemCount = 31;
    const int HudCurrent = GL.playerState_s.hud;
    const int HudArchival = GL.playerState_s.hud + HudElemCount * HudElemSize;
    const int HeldWeaponCount = 15;
    const int ObjectiveCount = 32;

    /// <summary>
    /// True when MSG_ShouldSendPsViewAngles 0067d200 returns false WITHOUT looking at the member values (the early "return 0" path): a live,
    /// unlocked, non-spectating, normal-movement player. Retail then never puts viewangles[0..2] on the wire; the client uses the view
    /// angles of its own usercmds (CL_PredictPlayerState). Same conditions as ShouldSendPsViewAngles, for the snapshot writer to flag it.
    /// </summary>
    public static bool PsViewAnglesSuppressed(T6SnapshotInfo info, ReadOnlySpan<byte> ps, ReadOnlySpan<byte> oldPs)
    {
        oldPs = ZeroOr(oldPs, ZeroPlayerState);
        int otherFlags = PsInt(ps, GL.playerState_s.otherFlags) & 2;
        short viewlocked = MemoryMarshal.Read<short>(ps[GL.playerState_s.viewlocked_entNum..]);
        if ((otherFlags != 0 && (PsInt(oldPs, GL.playerState_s.otherFlags) & 2) == 0 && PsInt(oldPs, GL.playerState_s.clientNum) == PsInt(ps, GL.playerState_s.clientNum))
            || (viewlocked != 0x3ff && viewlocked != MemoryMarshal.Read<short>(oldPs[GL.playerState_s.viewlocked_entNum..])))
            return false;
        int pmType = PsInt(ps, GL.playerState_s.pm_type);
        return !info.Archived && otherFlags == 0 && ((PsInt(ps, GL.playerState_s.eFlags) ^ PsInt(oldPs, GL.playerState_s.eFlags)) & 2) == 0
            && viewlocked == 0x3ff && pmType != 6 && pmType != 1 && PsInt(oldPs, GL.playerState_s.pm_type) != 1;
    }

    /// <summary>MSG_ShouldSendPsViewAngles 0067d200.</summary>
    static bool ShouldSendPsViewAngles(T6SnapshotInfo info, ReadOnlySpan<byte> ps, ReadOnlySpan<byte> oldPs, in T6NetField field)
    {
        int otherFlags = PsInt(ps, GL.playerState_s.otherFlags) & 2;
        short viewlocked = MemoryMarshal.Read<short>(ps[GL.playerState_s.viewlocked_entNum..]);
        if ((otherFlags != 0 && (PsInt(oldPs, GL.playerState_s.otherFlags) & 2) == 0 && PsInt(oldPs, GL.playerState_s.clientNum) == PsInt(ps, GL.playerState_s.clientNum))
            || (viewlocked != 0x3ff && viewlocked != MemoryMarshal.Read<short>(oldPs[GL.playerState_s.viewlocked_entNum..])))
            return true;
        int pmType = PsInt(ps, GL.playerState_s.pm_type);
        if (!info.Archived && otherFlags == 0 && ((PsInt(ps, GL.playerState_s.eFlags) ^ PsInt(oldPs, GL.playerState_s.eFlags)) & 2) == 0
            && viewlocked == 0x3ff && pmType != 6 && pmType != 1 && PsInt(oldPs, GL.playerState_s.pm_type) != 1)
            return false;
        return !ValuesAreEqual(field.Bits, field.Size, oldPs[field.Offset..], ps[field.Offset..]);
    }

    /// <summary>MSG_ShouldSendPSField 0067d2a0.</summary>
    static bool ShouldSendPSField(T6SnapshotInfo info, bool sendOriginAndVel, bool sendVehicleState, ReadOnlySpan<byte> ps, ReadOnlySpan<byte> oldPs, in T6NetField field)
    {
        int bits = field.Bits;
        if (bits == -0x57)
            return ShouldSendPsViewAngles(info, ps, oldPs, in field);
        if (bits == -0x47 && PsFloat(ps, GL.playerState_s.fWeaponPosFrac) != 0.0f)
            return true;
        if (!info.Archived)
        {
            if (field.Hint == 3)
                return sendOriginAndVel;
            if (field.Hint == 6)
                return sendVehicleState;
        }
        return !ValuesAreEqual(bits, field.Size, oldPs[field.Offset..], ps[field.Offset..]);
    }

    /// <summary>MSG_WriteDeltaHudElems_LastChangedField 00680a40: the index of the last changed member of element i, -1 when none.</summary>
    static int HudElemLastChangedField(T6NetField[] fields, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, int i)
    {
        int baseOffset = i * HudElemSize;
        for (int k = fields.Length - 1; k >= 0; --k)
        {
            ref readonly T6NetField f = ref fields[k];
            if (!ValuesAreEqual(f.Bits, f.Size, from[(baseOffset + f.Offset)..], to[(baseOffset + f.Offset)..]))
                return k;
        }
        return -1;
    }

    /// <summary>MSG_WriteDeltaHudElems 006816b0 (one of the two arrays of 31 elements).</summary>
    static void WriteDeltaHudElems(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
    {
        T6NetField[] fields = T6NetFields.HudElems.Fields;
        int count = 0;
        while (count < HudElemCount && to[count * HudElemSize + GL.hudelem_s.type] != 0)
            ++count;
        msg.WriteBits(count, 5);
        for (int e = 0; e < count; ++e)
        {
            int last = HudElemLastChangedField(fields, from, to, e);
            msg.WriteBits(last + 1, 6);
            int lastWritten = -1;
            int baseOffset = e * HudElemSize;
            for (int k = 0; k <= last; ++k)
            {
                ref readonly T6NetField f = ref fields[k];
                ReadOnlySpan<byte> fromF = from[(baseOffset + f.Offset)..];
                ReadOnlySpan<byte> toF = to[(baseOffset + f.Offset)..];
                if (ValuesAreEqual(f.Bits, f.Size, fromF, toF))
                    continue;
                EncodeSkippedFields(msg, k - lastWritten, 3);
                if (WriteDeltaFieldInternal(msg, time, in f, fromF, toF))
                    lastWritten = k;
            }
        }
    }

    static void ReadHudElements(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to)
    {
        T6NetField[] fields = T6NetFields.HudElems.Fields;
        int count = fields.Length;
        int elements = msg.ReadBits(5);
        if (elements < 0 || elements > HudElemCount)
        {
            msg.Overflowed = true;
            return;
        }
        for (int e = 0; e < elements && !msg.Overflowed; ++e)
        {
            int lastPlusOne = msg.ReadBits(6);
            int baseOffset = e * HudElemSize;
            ReadOnlySpan<byte> elementFrom = from.Slice(baseOffset, HudElemSize);
            Span<byte> elementTo = to.Slice(baseOffset, HudElemSize);
            int previous = -1;
            if (lastPlusOne > 0)
            {
                do
                {
                    int changed = previous + ReadNumFieldsSkipped(msg, 3);
                    if (changed >= count || msg.Overflowed)
                    {
                        msg.Overflowed = true;
                        return;
                    }
                    for (int i = previous + 1; i < changed; ++i)
                        CopyFieldOver(fields, elementFrom, elementTo, i);
                    ReadDeltaField(msg, time, elementFrom, elementTo, in fields[changed], false);
                    previous = changed;
                }
                while (previous < lastPlusOne - 1);
            }
            for (int i = previous + 1; i < count; ++i)
                CopyFieldOver(fields, elementFrom, elementTo, i);
        }
        for (int e = elements; e < HudElemCount; ++e)
        {
            Span<byte> tail = to.Slice(e * HudElemSize, HudElemSize);
            if (tail[GL.hudelem_s.type] == 0)
                return;
            tail.Clear();
        }
    }

    /// <summary>
    /// MSG_WriteDeltaPlayerstate 0067f570. <paramref name="from"/> empty = a full state (zero baseline). The state is written as: the two
    /// prediction bits (is origin/velocity sent, is the vehicle state sent), the changed members as a row of the list's mask table
    /// plus a diff list, the members, the stats, the 15 held weapons, the ammo, the 32 objectives and the two hudelem arrays.
    /// </summary>
    public static void WriteDeltaPlayerState(T6SnapshotInfo info, T6Msg msg, int time, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
    {
        from = ZeroOr(from, ZeroPlayerState);
        bool sendOrigin, sendVehicle;
        if (!info.Archived)
        {
            float dy = PsFloat(to, GL.playerState_s.origin + 4) - info.PredictedOriginY;
            float dx = PsFloat(to, GL.playerState_s.origin) - info.PredictedOriginX;
            float dz = PsFloat(to, GL.playerState_s.origin + 8) - info.PredictedOriginZ;
            float d = dy * dy + dx * dx + dz * dz;
            int commandTime = PsInt(to, GL.playerState_s.commandTime);
            if (!info.ClientArchive)
            {
                sendOrigin = true;
            }
            else
            {
                sendOrigin = false;
                if ((PsInt(to, GL.playerState_s.eFlags) & 0x4000) == 0)
                {
                    if (!(d <= 0.01f))
                        sendOrigin = true;
                }
                else if (!(100.0f >= d))
                {
                    sendOrigin = true;
                }
                if (!sendOrigin && info.PredictedOriginServerTime != commandTime)
                    sendOrigin = true;
            }
            msg.WriteBit(sendOrigin);
            int vehicleBase = GL.playerState_s.vehicleState;
            if (PsInt(to, vehicleBase + GL.PlayerVehicleState.entity) == 0x3ff)
            {
                sendVehicle = false;
            }
            else if (!info.ClientArchive || info.PredictedVehicleServerTime != commandTime)
            {
                sendVehicle = true;
            }
            else
            {
                float vy = PsFloat(to, vehicleBase + GL.PlayerVehicleState.origin + 4) - info.PredictedVehicleOriginY;
                float vx = PsFloat(to, vehicleBase + GL.PlayerVehicleState.origin) - info.PredictedVehicleOriginX;
                float vz = PsFloat(to, vehicleBase + GL.PlayerVehicleState.origin + 8) - info.PredictedVehicleOriginZ;
                sendVehicle = 0.01f < vy * vy + vx * vx + vz * vz;
            }
            msg.WriteBit(sendVehicle);
        }
        else
        {
            sendOrigin = sendVehicle = true;
            msg.WriteBit1();
            msg.WriteBit1();
        }

        T6NetFieldList list = T6NetFields.PlayerState;
        T6NetField[] fields = list.Fields;
        int numFields = fields.Length;
        Span<uint> mask = stackalloc uint[13];
        int last = -1;
        for (int i = 0; i < numFields; ++i)
        {
            if (ShouldSendPSField(info, sendOrigin, sendVehicle, to, from, in fields[i]))
            {
                mask[i >> 5] |= 1u << (i & 31);
                last = i;
            }
        }
        // The list always has its mask rows, so retail always takes the row path (the legacy "last changed index" form below it is unreachable on the writer).
        bool match = false;
        int rowIndex = GetBitFieldIndex(mask, list, ref match);
        msg.WriteBit1();
        msg.WriteRiceGolomb((uint)rowIndex, list.MBits);
        if (!match)
        {
            uint gap = 0;
            for (int w = 0; w < list.RowSize; ++w)
            {
                uint diff = list.BitRows[rowIndex * list.RowSize + w] ^ mask[w];
                if (diff == 0)
                {
                    gap += 32;
                    continue;
                }
                for (uint bit = 1; bit != 0; bit <<= 1)
                {
                    if ((diff & bit) != 0)
                    {
                        msg.WriteBit1();
                        msg.WriteRiceGolomb(gap, 3);
                        gap = 0xffffffffu;
                    }
                    ++gap;
                }
            }
        }
        msg.WriteBit0();
        for (int i = 0; i < numFields; ++i)
        {
            if ((mask[i >> 5] & (1u << (i & 31))) == 0)
                continue;
            ref readonly T6NetField f = ref fields[i];
            bool zeroFrom = !info.Archived && (f.Hint == 3 || f.Hint == 6);
            WriteDeltaFieldInternal(msg, time, in f, zeroFrom ? ZeroField : from[f.Offset..], to[f.Offset..]);
        }
        _ = last;

        // stats[4]
        int statsMask = 0;
        for (int i = 0; i < 4; ++i)
        {
            if (PsInt(to, GL.playerState_s.stats + 4 * i) != PsInt(from, GL.playerState_s.stats + 4 * i))
                statsMask |= 1 << i;
        }
        if (statsMask == 0)
        {
            msg.WriteBit0();
        }
        else
        {
            msg.WriteBit1();
            msg.WriteBits(statsMask, 4);
            if ((statsMask & 1) != 0) msg.WriteShort(PsInt(to, GL.playerState_s.stats));
            if ((statsMask & 2) != 0) msg.WriteShort(PsInt(to, GL.playerState_s.stats + 4));
            if ((statsMask & 4) != 0) msg.WriteShort(PsInt(to, GL.playerState_s.stats + 8));
            if ((statsMask & 8) != 0) msg.WriteByte(PsInt(to, GL.playerState_s.stats + 12));
        }

        // heldWeapons[15]
        Span<bool> changed = stackalloc bool[HeldWeaponCount];
        bool anyWeapon = false;
        for (int i = 0; i < HeldWeaponCount; ++i)
        {
            int o = GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size;
            if (!from.Slice(o, GL.PlayerHeldWeapon.Size).SequenceEqual(to.Slice(o, GL.PlayerHeldWeapon.Size)))
            {
                changed[i] = true;
                anyWeapon = true;
            }
        }
        if (!anyWeapon)
        {
            msg.WriteBit0();
        }
        else
        {
            msg.WriteBit1();
            for (int i = 0; i < HeldWeaponCount; ++i)
            {
                if (!changed[i])
                {
                    msg.WriteBit0();
                    continue;
                }
                msg.WriteBit1();
                int o = GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size;
                if (PsInt(from, o + GL.PlayerHeldWeapon.weapon) == PsInt(to, o + GL.PlayerHeldWeapon.weapon))
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteBits(PsInt(to, o + GL.PlayerHeldWeapon.weapon), 26);
                }
                if (from[o + GL.PlayerHeldWeapon.model] == to[o + GL.PlayerHeldWeapon.model])
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteBits(to[o + GL.PlayerHeldWeapon.model], 4);
                }
                if (PsInt(from, o + GL.PlayerHeldWeapon.options) == PsInt(to, o + GL.PlayerHeldWeapon.options))
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteBits(PsInt(to, o + GL.PlayerHeldWeapon.options), 27);
                }
                if (PsFloat(from, o + GL.PlayerHeldWeapon.heatPercent) == PsFloat(to, o + GL.PlayerHeldWeapon.heatPercent))
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteLong(PsInt(to, o + GL.PlayerHeldWeapon.heatPercent));
                }
                if (PsInt(from, o + GL.PlayerHeldWeapon.fuelTankTime) == PsInt(to, o + GL.PlayerHeldWeapon.fuelTankTime))
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteBits(PsInt(to, o + GL.PlayerHeldWeapon.fuelTankTime), 32);
                }
                if (PsInt(from, o + GL.PlayerHeldWeapon.adsZoomSelect) == PsInt(to, o + GL.PlayerHeldWeapon.adsZoomSelect))
                {
                    msg.WriteBit0();
                }
                else
                {
                    msg.WriteBit1();
                    msg.WriteBits(PsInt(to, o + GL.PlayerHeldWeapon.adsZoomSelect), 3);
                }
                msg.WriteBit(to[o + GL.PlayerHeldWeapon.overHeating] != 0);
                msg.WriteBit(to[o + GL.PlayerHeldWeapon.needsRechamber] != 0);
                msg.WriteBit(to[o + GL.PlayerHeldWeapon.heldBefore] != 0);
                msg.WriteBit(to[o + GL.PlayerHeldWeapon.quickReload] != 0);
            }
        }

        // ammoNotInClip[15], ammoInClip[15]
        WriteAmmo(msg, from, to, GL.playerState_s.ammoNotInClip);
        WriteAmmo(msg, from, to, GL.playerState_s.ammoInClip);

        // objective[32]
        if (!from.Slice(GL.playerState_s.objective, ObjectiveCount * GL.objective_t.Size).SequenceEqual(to.Slice(GL.playerState_s.objective, ObjectiveCount * GL.objective_t.Size)))
        {
            msg.WriteBit1();
            T6NetFieldList objectives = T6NetFields.Objective;
            for (int i = 0; i < ObjectiveCount; ++i)
            {
                int o = GL.playerState_s.objective + i * GL.objective_t.Size;
                ReadOnlySpan<byte> fo = from.Slice(o, GL.objective_t.Size);
                ReadOnlySpan<byte> tn = to.Slice(o, GL.objective_t.Size);
                msg.WriteBits(I32(tn), 3);
                int lastChanged = GetLastChangedField(fo, tn, objectives.Count, objectives.Fields);
                WriteDeltaFields(info, msg, time, fo, tn, false, lastChanged - 1, objectives.Count, objectives.Fields, 1);
            }
        }
        else
        {
            msg.WriteBit0();
        }

        // hud: current[31], archival[31]
        int hudSize = 2 * HudElemCount * HudElemSize;
        if (!from.Slice(HudCurrent, hudSize).SequenceEqual(to.Slice(HudCurrent, hudSize)))
        {
            msg.WriteBit1();
            WriteDeltaHudElems(info, msg, time, from.Slice(HudArchival, HudElemCount * HudElemSize), to.Slice(HudArchival, HudElemCount * HudElemSize));
            WriteDeltaHudElems(info, msg, time, from.Slice(HudCurrent, HudElemCount * HudElemSize), to.Slice(HudCurrent, HudElemCount * HudElemSize));
        }
        else
        {
            msg.WriteBit0();
        }
    }

    static void WriteAmmo(T6Msg msg, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, int offset)
    {
        for (int i = 0; i < HeldWeaponCount; ++i)
        {
            int toCount = PsInt(to, offset + 4 * i);
            if (toCount == PsInt(from, offset + 4 * i))
                continue;
            msg.WriteBit1();
            msg.WriteBits(i, 4);
            msg.WriteBits(toCount > 0x3ff ? 0x3ff : toCount, 10);
        }
        msg.WriteBit0();
    }

    /// <summary>
    /// MSG_ReadDeltaPlayerstate 00676260. <paramref name="to"/> starts as a copy of <paramref name="from"/> (zero when empty).
    /// <paramref name="ignorePredictedXor"/> is true for a live snapshot (the writer zeroed the "from" of the origin / velocity / vehicle members it sent), false for an archived one.
    /// Returns false when the message is damaged (retail's "lastChanged" check).
    /// </summary>
    public static bool ReadDeltaPlayerState(T6Msg msg, int time, ReadOnlySpan<byte> from, Span<byte> to, bool ignorePredictedXor, IT6PsPredictionSource? prediction)
    {
        from = ZeroOr(from, ZeroPlayerState);
        from[..GL.playerState_s.Size].CopyTo(to);
        bool playerSent = msg.ReadBit() > 0;
        bool vehicleSent = msg.ReadBit() > 0;
        T6NetFieldList list = T6NetFields.PlayerState;
        T6NetField[] fields = list.Fields;
        int count = fields.Length;
        if (list.HasBitField && msg.ReadBit() != 0)
        {
            Span<uint> mask = stackalloc uint[13];
            uint row = msg.ReadRiceGolomb(list.MBits);
            int words = list.RowSize;
            if (row >= (uint)Math.Max(list.RowCount, 1) || words > mask.Length)
            {
                msg.Overflowed = true;
                return false;
            }
            list.BitRows.AsSpan((int)row * words, words).CopyTo(mask);
            int previousExclusive = 0;
            while (msg.ReadBit() > 0)
            {
                int index = previousExclusive + (int)msg.ReadRiceGolomb(3);
                if (index < 0 || index >= words * 32)
                {
                    msg.Overflowed = true;
                    return false;
                }
                mask[index >> 5] ^= 1u << (index & 31);
                previousExclusive = index + 1;
            }
            for (int i = 0; i < count; ++i)
            {
                if ((mask[i >> 5] & (1u << (i & 31))) != 0)
                    ReadDeltaField(msg, time, from, to, in fields[i], PsNoXor(fields[i], playerSent, vehicleSent, ignorePredictedXor));
                else
                    CopyFieldOver(fields, from, to, i);
                if (msg.Overflowed)
                    return false;
            }
        }
        else
        {
            int limit = count + 1;
            int lastBits = 32 - BitOperations.LeadingZeroCount((uint)limit);
            int last = msg.ReadBits(lastBits);
            if (last > limit || last < 0)
            {
                msg.Overflowed = true;
                return false;
            }
            int previous = -1;
            if (last > 0)
            {
                last--;
                do
                {
                    int changed = previous + ReadNumFieldsSkipped(msg, 4);
                    if (changed >= count || msg.Overflowed)
                    {
                        msg.Overflowed = true;
                        return false;
                    }
                    for (int i = previous + 1; i < changed; ++i)
                    {
                        if (fields[i].Hint != 2)
                            CopyFieldOver(fields, from, to, i);
                    }
                    ReadDeltaField(msg, time, from, to, in fields[changed], PsNoXor(fields[changed], playerSent, vehicleSent, ignorePredictedXor));
                    previous = changed;
                }
                while (previous < last);
            }
            for (int i = previous + 1; i < count; ++i)
                CopyFieldOver(fields, from, to, i);
            for (int i = 0; i < last; ++i)
            {
                if (fields[i].Hint == 2)
                    ReadDeltaField(msg, time, from, to, in fields[i], false);
            }
        }

        // Prediction: members the server did not send come from the client's own history.
        if (!playerSent)
        {
            if (prediction is null || !prediction.GetPredictedPlayer(PsInt(to, GL.playerState_s.commandTime), to))
            {
                // "Unable to find the origin we sent, delta is not going to work"
                from.Slice(GL.playerState_s.origin, 12).CopyTo(to[GL.playerState_s.origin..]);
                from.Slice(GL.playerState_s.velocity, 12).CopyTo(to[GL.playerState_s.velocity..]);
                from.Slice(GL.playerState_s.bobCycle, 4).CopyTo(to[GL.playerState_s.bobCycle..]);
                from.Slice(GL.playerState_s.movementDir, 4).CopyTo(to[GL.playerState_s.movementDir..]);
            }
        }
        int vehicleBase = GL.playerState_s.vehicleState;
        if (!vehicleSent && PsInt(to, vehicleBase + GL.PlayerVehicleState.entity) != 1023)
        {
            if (prediction is null || !prediction.GetPredictedVehicle(PsInt(to, GL.playerState_s.commandTime), to.Slice(vehicleBase, GL.PlayerVehicleState.Size)))
            {
                StoreI32(to[(vehicleBase + GL.PlayerVehicleState.flags)..], PsInt(from, vehicleBase + GL.PlayerVehicleState.flags));
                from.Slice(vehicleBase, 64).CopyTo(to[vehicleBase..]);
            }
        }

        // stats
        if (msg.ReadBit() != 0)
        {
            uint statsMask = (uint)msg.ReadBits(4);
            for (int i = 0; i < 3; ++i)
            {
                if ((statsMask & (1u << i)) != 0)
                    StoreI32(to[(GL.playerState_s.stats + 4 * i)..], msg.ReadShort());
            }
            if ((statsMask & 8) != 0)
                StoreI32(to[(GL.playerState_s.stats + 12)..], msg.ReadByte());
        }

        // held weapons
        if (msg.ReadBit() != 0)
        {
            for (int i = 0; i < HeldWeaponCount; ++i)
            {
                if (msg.ReadBit() == 0)
                    continue;
                int o = GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size;
                if (msg.ReadBit() != 0) StoreI32(to[(o + GL.PlayerHeldWeapon.weapon)..], msg.ReadBits(26));
                if (msg.ReadBit() != 0) to[o + GL.PlayerHeldWeapon.model] = (byte)msg.ReadBits(4);
                if (msg.ReadBit() != 0) StoreI32(to[(o + GL.PlayerHeldWeapon.options)..], msg.ReadBits(27));
                if (msg.ReadBit() != 0)
                {
                    int word = msg.ReadLong();
                    if (word == -1)
                        msg.Overflowed = true; // retail: -1 is the read-failure value; the member then takes a fixed constant (NOT RETAIL: the word as read)
                    StoreI32(to[(o + GL.PlayerHeldWeapon.heatPercent)..], word);
                }
                if (msg.ReadBit() != 0) StoreI32(to[(o + GL.PlayerHeldWeapon.fuelTankTime)..], msg.ReadBits(32));
                if (msg.ReadBit() != 0) StoreI32(to[(o + GL.PlayerHeldWeapon.adsZoomSelect)..], msg.ReadBits(3));
                to[o + GL.PlayerHeldWeapon.overHeating] = (byte)(msg.ReadBit() != 0 ? 1 : 0);
                to[o + GL.PlayerHeldWeapon.needsRechamber] = (byte)(msg.ReadBit() != 0 ? 1 : 0);
                to[o + GL.PlayerHeldWeapon.heldBefore] = (byte)(msg.ReadBit() != 0 ? 1 : 0);
                to[o + GL.PlayerHeldWeapon.quickReload] = (byte)(msg.ReadBit() != 0 ? 1 : 0);
            }
        }

        // ammo
        while (msg.ReadBit() > 0)
        {
            int slot = msg.ReadBits(4);
            int amount = msg.ReadBits(10);
            if (slot < 0 || slot >= HeldWeaponCount)
            {
                msg.Overflowed = true;
                return false;
            }
            StoreI32(to[(GL.playerState_s.ammoNotInClip + 4 * slot)..], amount);
        }
        while (msg.ReadBit() > 0)
        {
            int slot = msg.ReadBits(4);
            int amount = msg.ReadBits(10);
            if (slot < 0 || slot >= HeldWeaponCount)
            {
                msg.Overflowed = true;
                return false;
            }
            StoreI32(to[(GL.playerState_s.ammoInClip + 4 * slot)..], amount);
        }

        // objectives
        if (msg.ReadBit() != 0)
        {
            T6NetFieldList objectives = T6NetFields.Objective;
            for (int i = 0; i < ObjectiveCount; ++i)
            {
                int o = GL.playerState_s.objective + i * GL.objective_t.Size;
                int state = msg.ReadBits(3);
                ReadDeltaFields(msg, time, from.Slice(o, GL.objective_t.Size), to.Slice(o, GL.objective_t.Size), objectives.Count, objectives.Fields, 1);
                StoreI32(to[o..], state);
                if (msg.Overflowed)
                    return false;
            }
        }

        // hud
        if (msg.ReadBit() != 0)
        {
            int span = HudElemCount * HudElemSize;
            ReadHudElements(msg, time, from.Slice(HudArchival, span), to.Slice(HudArchival, span));
            ReadHudElements(msg, time, from.Slice(HudCurrent, span), to.Slice(HudCurrent, span));
        }
        return !msg.Overflowed;
    }

    static bool PsNoXor(in T6NetField field, bool playerSent, bool vehicleSent, bool ignorePredictedXor) =>
        ignorePredictedXor && ((playerSent && field.Hint == 3) || (vehicleSent && field.Hint == 6));

    // ---------------------------------------------------------------- usercmd (msg_mp.obj 00674060 / 00674be0)

    static int UcInt(ReadOnlySpan<byte> uc, int offset) => MemoryMarshal.Read<int>(uc[offset..]);
    static int UcShort(ReadOnlySpan<byte> uc, int offset) => MemoryMarshal.Read<short>(uc[offset..]);
    static uint KBitMask(int width) => width >= 32 ? 0xffffffffu : (1u << width) - 1u;

    static void WriteDeltaKeyByte(T6Msg msg, int key, int oldV, int newV)
    {
        if ((byte)oldV == (byte)newV)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        msg.WriteByte(key ^ newV);
    }

    static void WriteDeltaKeyShort(T6Msg msg, int key, int oldV, int newV)
    {
        if ((ushort)oldV == (ushort)newV)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        msg.WriteShort((ushort)(key ^ newV));
    }

    static void WriteDeltaKeyBits(T6Msg msg, int key, uint oldValue, uint newValue, int width)
    {
        if (oldValue == newValue)
        {
            msg.WriteBit0();
            return;
        }
        msg.WriteBit1();
        msg.WriteBits((int)(newValue ^ (uint)key), width);
    }

    static void WriteUsercmdFields(T6Msg msg, int key, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
    {
        WriteDeltaKeyShort(msg, key, UcInt(from, GL.usercmd_s.angles), UcInt(to, GL.usercmd_s.angles));
        WriteDeltaKeyShort(msg, key, UcInt(from, GL.usercmd_s.angles + 4), UcInt(to, GL.usercmd_s.angles + 4));
        WriteDeltaKeyByte(msg, key, (sbyte)from[GL.usercmd_s.forwardmove], (sbyte)to[GL.usercmd_s.forwardmove]);
        WriteDeltaKeyByte(msg, key, (sbyte)from[GL.usercmd_s.rightmove], (sbyte)to[GL.usercmd_s.rightmove]);
        WriteDeltaKeyByte(msg, key, (sbyte)from[GL.usercmd_s.pitchmove], (sbyte)to[GL.usercmd_s.pitchmove]);
        WriteDeltaKeyByte(msg, key, (sbyte)from[GL.usercmd_s.yawmove], (sbyte)to[GL.usercmd_s.yawmove]);
        // (the Wii U members are not written on PC)
        WriteDeltaKeyShort(msg, key, (ushort)UcShort(from, GL.usercmd_s.lastInput), (ushort)UcShort(to, GL.usercmd_s.lastInput));
        WriteDeltaKeyShort(msg, key, UcShort(from, GL.usercmd_s.field18_0x38), UcShort(to, GL.usercmd_s.field18_0x38));
        WriteDeltaKeyShort(msg, key, UcShort(from, GL.usercmd_s.field18_0x38 + 2), UcShort(to, GL.usercmd_s.field18_0x38 + 2));
    }

    /// <summary>
    /// MSG_WriteDeltaUsercmdKey 00674060: <paramref name="key"/> is the XOR key of the connection (its low bit is the tamper flag the server checks).
    /// Time as a byte delta or a full long; a "nothing changed" bit; a compact form (angles, moves, kick) when buttons / weapons are unchanged; else the whole command.
    /// </summary>
    public static void WriteDeltaUsercmdKey(T6Msg msg, int key, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, bool forceSendAngles, IT6UsercmdWeaponInfo weapons)
    {
        int fromTime = UcInt(from, GL.usercmd_s.serverTime);
        int toTime = UcInt(to, GL.usercmd_s.serverTime);
        uint timeDelta = (uint)(toTime - fromTime);
        if (timeDelta < 256)
        {
            msg.WriteBit1();
            msg.WriteByte((int)timeDelta);
        }
        else
        {
            msg.WriteBit0();
            msg.WriteLong(toTime);
        }
        bool sameMovement = from[GL.usercmd_s.forwardmove] == to[GL.usercmd_s.forwardmove] && from[GL.usercmd_s.rightmove] == to[GL.usercmd_s.rightmove];
        bool sameLook = forceSendAngles && from[GL.usercmd_s.yawmove] == to[GL.usercmd_s.yawmove] && from[GL.usercmd_s.pitchmove] == to[GL.usercmd_s.pitchmove];
        // The compact form needs: every button but the top bit of word 0 equal ("bitarray(0, -1)" is bit 0 = 0x80000000 of word 0), the three weapons,
        // angles[2], the melee charge unchanged.
        uint fb0 = (uint)UcInt(from, GL.usercmd_s.button_bits), fb1 = (uint)UcInt(from, GL.usercmd_s.button_bits + 4);
        uint tb0 = (uint)UcInt(to, GL.usercmd_s.button_bits), tb1 = (uint)UcInt(to, GL.usercmd_s.button_bits + 4);
        bool compactEligible = ((fb0 ^ tb0) & 0x7fffffffu) == 0 && fb1 == tb1
            && UcInt(from, GL.usercmd_s.weapon) == UcInt(to, GL.usercmd_s.weapon)
            && UcInt(from, GL.usercmd_s.offHandWeapon) == UcInt(to, GL.usercmd_s.offHandWeapon)
            && UcInt(from, GL.usercmd_s.angles + 8) == UcInt(to, GL.usercmd_s.angles + 8)
            && UcShort(from, GL.usercmd_s.meleeChargeEnt) == UcShort(to, GL.usercmd_s.meleeChargeEnt)
            && from[GL.usercmd_s.meleeChargeDist] == to[GL.usercmd_s.meleeChargeDist];
        int signBit = (int)(tb0 >> 31);
        if (compactEligible)
        {
            bool sameSign = (tb0 >> 31) == (fb0 >> 31);
            if (UcInt(from, GL.usercmd_s.angles) == UcInt(to, GL.usercmd_s.angles) && UcInt(from, GL.usercmd_s.angles + 4) == UcInt(to, GL.usercmd_s.angles + 4)
                && sameSign && sameMovement && sameLook)
            {
                msg.WriteBits(key, 1);
                return;
            }
            msg.WriteBits(key ^ 1, 1);
            msg.WriteBits(key, 1);
            int timeKey = toTime ^ key;
            msg.WriteBits(timeKey ^ signBit, 1);
            WriteUsercmdFields(msg, timeKey, from, to);
            return;
        }
        msg.WriteBits(key ^ 1, 1);
        msg.WriteBits(key ^ 1, 1);
        msg.WriteBits(key ^ signBit, 1);
        WriteUsercmdFields(msg, key, from, to);
        int tail = toTime ^ key;
        WriteDeltaKeyShort(msg, tail, UcInt(from, GL.usercmd_s.angles + 8), UcInt(to, GL.usercmd_s.angles + 8));
        WriteDeltaKeyBits(msg, tail, fb0, tb0, 32);
        WriteDeltaKeyBits(msg, tail, fb1, tb1, 32);
        uint toWeapon = (uint)UcInt(to, GL.usercmd_s.weapon);
        WriteDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.weapon), toWeapon, 26);
        WriteDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.offHandWeapon), (uint)UcInt(to, GL.usercmd_s.offHandWeapon), 26);
        WriteDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.lastWeaponAltModeSwitch), (uint)UcInt(to, GL.usercmd_s.lastWeaponAltModeSwitch), 26);
        if ((tb0 & 0x8000) != 0)
        {
            WriteDeltaKeyByte(msg, tail, (sbyte)from[GL.usercmd_s.selectedLocation], (sbyte)to[GL.usercmd_s.selectedLocation]);
            WriteDeltaKeyByte(msg, tail, (sbyte)from[GL.usercmd_s.selectedLocation + 1], (sbyte)to[GL.usercmd_s.selectedLocation + 1]);
            WriteDeltaKeyByte(msg, tail, (sbyte)from[GL.usercmd_s.selectedYaw], (sbyte)to[GL.usercmd_s.selectedYaw]);
        }
        bool meleeSlot = (tb0 & 0x20000000) != 0
            || (weapons.IsMelee(toWeapon) && ((tb0 & 0x80000000u) != 0 || (weapons.IsDualWield(toWeapon) && (tb0 & 0x80) != 0)));
        if (!meleeSlot)
        {
            msg.WriteBit0();
        }
        else
        {
            msg.WriteBit1();
            WriteDeltaKeyBits(msg, tail, (ushort)UcShort(from, GL.usercmd_s.meleeChargeEnt), (ushort)UcShort(to, GL.usercmd_s.meleeChargeEnt), 10);
            WriteDeltaKeyBits(msg, tail, from[GL.usercmd_s.meleeChargeDist], to[GL.usercmd_s.meleeChargeDist], 8);
        }
        if ((tb1 & 0x1000) != 0)
            WriteDeltaKeyBits(msg, tail, (ushort)UcShort(from, GL.usercmd_s.airburstMarkDistance), (ushort)UcShort(to, GL.usercmd_s.airburstMarkDistance), 16);
    }

    static int ReadDeltaKeyByte(T6Msg msg, int key)
    {
        int b = msg.ReadByte();
        if (b < 0)
            return (key & 0xff) ^ 0xff;
        return (key & 0xff) ^ b;
    }

    static int ReadDeltaKeyShort(T6Msg msg, int key, int oldValue)
    {
        if (msg.ReadBit() != 0)
            return (msg.ReadShort() ^ key) & 0xffff;
        return oldValue & 0xffff;
    }

    static int ReadDeltaKeyByteField(T6Msg msg, int key, int oldValue) => msg.ReadBit() != 0 ? ReadDeltaKeyByte(msg, key) : oldValue;

    static uint ReadDeltaKeyBits(T6Msg msg, int key, uint oldValue, int width)
    {
        if (msg.ReadBit() == 0)
            return oldValue;
        return (uint)msg.ReadBits(width) ^ (KBitMask(width) & (uint)key);
    }

    static void ReadUsercmdFields(T6Msg msg, int key, ReadOnlySpan<byte> from, Span<byte> to)
    {
        StoreI32(to[GL.usercmd_s.angles..], ReadDeltaKeyShort(msg, key, UcInt(from, GL.usercmd_s.angles)));
        StoreI32(to[(GL.usercmd_s.angles + 4)..], ReadDeltaKeyShort(msg, key, UcInt(from, GL.usercmd_s.angles + 4)));
        to[GL.usercmd_s.forwardmove] = (byte)ReadDeltaKeyByteField(msg, key, (sbyte)from[GL.usercmd_s.forwardmove]);
        to[GL.usercmd_s.rightmove] = (byte)ReadDeltaKeyByteField(msg, key, (sbyte)from[GL.usercmd_s.rightmove]);
        to[GL.usercmd_s.pitchmove] = (byte)ReadDeltaKeyByteField(msg, key, (sbyte)from[GL.usercmd_s.pitchmove]);
        to[GL.usercmd_s.yawmove] = (byte)ReadDeltaKeyByteField(msg, key, (sbyte)from[GL.usercmd_s.yawmove]);
        BinaryPrimitives.WriteUInt16LittleEndian(to[GL.usercmd_s.lastInput..], (ushort)ReadDeltaKeyShort(msg, key, (ushort)UcShort(from, GL.usercmd_s.lastInput)));
        BinaryPrimitives.WriteInt16LittleEndian(to[GL.usercmd_s.field18_0x38..], (short)ReadDeltaKeyShort(msg, key, UcShort(from, GL.usercmd_s.field18_0x38)));
        BinaryPrimitives.WriteInt16LittleEndian(to[(GL.usercmd_s.field18_0x38 + 2)..], (short)ReadDeltaKeyShort(msg, key, UcShort(from, GL.usercmd_s.field18_0x38 + 2)));
    }

    /// <summary>MSG_ReadDeltaUsercmdKey 00674be0: members that are not on the wire keep the previous command's values.</summary>
    public static void ReadDeltaUsercmdKey(T6Msg msg, int key, ReadOnlySpan<byte> from, Span<byte> to)
    {
        from[..GL.usercmd_s.Size].CopyTo(to);
        if (msg.ReadBit() == 0)
        {
            StoreI32(to[GL.usercmd_s.serverTime..], msg.ReadLong());
        }
        else
        {
            int delta = msg.ReadByte();
            StoreI32(to[GL.usercmd_s.serverTime..], UcInt(from, GL.usercmd_s.serverTime) + delta);
        }
        int toTime = UcInt(to, GL.usercmd_s.serverTime);
        if ((uint)msg.ReadBits(1) == (KBitMask(1) & (uint)key))
            return;
        uint tb0 = (uint)UcInt(to, GL.usercmd_s.button_bits) & 0x7fffffffu;
        bool compact = (uint)msg.ReadBits(1) == (KBitMask(1) & (uint)key);
        if (compact)
        {
            int timeKey = key ^ toTime;
            if ((uint)msg.ReadBits(1) != (KBitMask(1) & (uint)timeKey))
                tb0 |= 0x80000000u;
            StoreI32(to[GL.usercmd_s.button_bits..], (int)tb0);
            ReadUsercmdFields(msg, timeKey, from, to);
            return;
        }
        uint sign = (uint)msg.ReadBits(1);
        uint originalKeyBit = KBitMask(1) & (uint)key;
        ReadUsercmdFields(msg, key, from, to);
        int tail = key ^ toTime;
        StoreI32(to[(GL.usercmd_s.angles + 8)..], ReadDeltaKeyShort(msg, tail, UcInt(from, GL.usercmd_s.angles + 8)));
        uint b0 = ReadDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.button_bits), 32);
        uint b1 = ReadDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.button_bits + 4), 32);
        if (sign != originalKeyBit)
            b0 |= 0x80000000u;
        StoreI32(to[GL.usercmd_s.button_bits..], (int)b0);
        StoreI32(to[(GL.usercmd_s.button_bits + 4)..], (int)b1);
        StoreI32(to[GL.usercmd_s.weapon..], (int)ReadDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.weapon), 26));
        StoreI32(to[GL.usercmd_s.offHandWeapon..], (int)ReadDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.offHandWeapon), 26));
        StoreI32(to[GL.usercmd_s.lastWeaponAltModeSwitch..], (int)ReadDeltaKeyBits(msg, tail, (uint)UcInt(from, GL.usercmd_s.lastWeaponAltModeSwitch), 26));
        if ((b0 & 0x8000) != 0)
        {
            to[GL.usercmd_s.selectedLocation] = (byte)ReadDeltaKeyByteField(msg, tail, (sbyte)from[GL.usercmd_s.selectedLocation]);
            to[GL.usercmd_s.selectedLocation + 1] = (byte)ReadDeltaKeyByteField(msg, tail, (sbyte)from[GL.usercmd_s.selectedLocation + 1]);
            to[GL.usercmd_s.selectedYaw] = (byte)ReadDeltaKeyByteField(msg, tail, from[GL.usercmd_s.selectedYaw]);
        }
        if (msg.ReadBit() != 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(to[GL.usercmd_s.meleeChargeEnt..], (ushort)ReadDeltaKeyBits(msg, tail, (ushort)UcShort(from, GL.usercmd_s.meleeChargeEnt), 10));
            to[GL.usercmd_s.meleeChargeDist] = (byte)ReadDeltaKeyBits(msg, tail, from[GL.usercmd_s.meleeChargeDist], 8);
        }
        if ((b1 & 0x1000) != 0)
            BinaryPrimitives.WriteUInt16LittleEndian(to[GL.usercmd_s.airburstMarkDistance..], (ushort)ReadDeltaKeyBits(msg, tail, (ushort)UcShort(from, GL.usercmd_s.airburstMarkDistance), 16));
    }
}
