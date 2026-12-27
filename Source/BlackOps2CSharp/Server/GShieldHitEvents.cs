using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired client 0081b780 (server reading reference 00566370).
    internal void BroadcastShieldHitEvent(Vector3 hit, Vector3 normal, uint surface, uint weapon, int attacker, int victim)
    {
        uint temp = G_TempEntity([hit.X, hit.Y, hit.Z], 0x3f);
        mem.U8(temp + GL.entityState_s.surfType) = (byte)((surface >> 20) & 63);
        mem.U32(temp + GL.entityState_s.weapon) = weapon;
        mem.U8(temp + GL.entityState_s.un1) = 0;
        mem.U16(temp + GL.entityState_s.otherEntityNum) = unchecked((ushort)attacker);
        mem.U16(temp + GL.entityState_s.groundEntityNum) = unchecked((ushort)victim);
        mem.I32(temp + GL.entityState_s.eventParm) = DirToByte(normal);
        if (victim is 0x3ff or 0x3fe) return;
        uint client = mem.U32(T6GameMemory.Ent(victim) + GE.client);
        if (client == 0) return;
        int number = mem.I32(client + GL.playerState_s.clientNum);
        mem.U32(temp + GL.entityState_s.clientMask + (uint)(number >> 5) * 4) |= 1u << (number & 31);
    }

    // Paired client 0081b820 excludes BOTH entity sentinels (the recovered server differs).
    internal void BroadcastShieldHitEventToVictim(Vector3 hit, Vector3 start, uint weapon, int attacker, int victim)
    {
        if (victim is 0x3ff or 0x3fe) return;
        uint client = mem.U32(T6GameMemory.Ent(victim) + GE.client);
        if (client == 0) return;
        int number = mem.I32(client + GL.playerState_s.clientNum);
        uint temp = G_TempEntity([hit.X, hit.Y, hit.Z], 0x40);
        mem.U32(temp + GL.entityState_s.weapon) = weapon;
        mem.U8(temp + GL.entityState_s.surfType) = 31;
        mem.I32(temp + GL.entityState_s.eventParm) = EncodeShieldHitPos(victim, hit, start);
        mem.U16(temp + GL.entityState_s.otherEntityNum) = unchecked((ushort)attacker);
        mem.U8(temp + GL.entityState_s.clientNum) = unchecked((byte)number);
        mem.U32(temp + GL.entityState_s.clientMask) = uint.MaxValue;
        mem.U32(temp + GL.entityState_s.clientMask + (uint)(number >> 5) * 4) &= ~(1u << (number & 31));
    }

    // 004755a0 selects the real shield attachment tag, then the existing posed DObj matrix owner.
    byte EncodeShieldHitPos(int victim, Vector3 hit, Vector3 start)
    {
        uint ent = T6GameMemory.Ent(victim), client = mem.U32(ent + GE.client);
        ushort tag = IsShieldEntity(ent) ? scr_const["tag_weapon"] : mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName));
        Span<float> matrix = stackalloc float[12];
        if (!G_DObjGetWorldTagMatrix(ent, tag, matrix)) return 0; // 0081b4c0 returns false directly.
        var width = T6.Content.LuiCod.Dvars.Dvar_GetVec2(Dvars.Dvar_FindVar("bg_shieldHitEncodeWidthWorld"));
        var height = T6.Content.LuiCod.Dvars.Dvar_GetVec2(Dvars.Dvar_FindVar("bg_shieldHitEncodeHeightWorld"));
        return EncodeShieldHitMatrix(matrix, hit, start, width.X, width.Y, height.X, height.Y);
    }

    // 0081b4a0 / inverse 004e7060 / BG_ShieldHitEncode 00662c40.
    internal static byte EncodeShieldHitMatrix(ReadOnlySpan<float> m, Vector3 hit, Vector3 start,
        float widthMin, float widthMax, float heightMin, float heightMax)
    {
        float a = m[4] * m[8] - m[5] * m[7], b = m[1] * m[8] - m[2] * m[7], c = m[1] * m[5] - m[2] * m[4];
        float inv = 1f / ((a * m[0] - b * m[3]) + c * m[6]);
        Span<float> inverse = stackalloc float[9]
        {
            a * inv, -b * inv, c * inv,
            -(m[3] * m[8] - m[6] * m[5]) * inv, (m[0] * m[8] - m[6] * m[2]) * inv, -(m[0] * m[5] - m[3] * m[2]) * inv,
            (m[3] * m[7] - m[6] * m[4]) * inv, -(m[0] * m[7] - m[6] * m[1]) * inv, (m[0] * m[4] - m[3] * m[1]) * inv
        };
        Vector3 origin = new(m[9], m[10], m[11]);
        hit -= origin; start -= origin;
        float y = (hit.Y * inverse[4] + hit.X * inverse[1]) + hit.Z * inverse[7];
        float z = (hit.Y * inverse[5] + hit.X * inverse[2]) + hit.Z * inverse[8];
        float front = (start.Y * inverse[3] + start.X * inverse[0]) + start.Z * inverse[6];
        static int Cell(float coordinate, float minimum, float maximum, float scale)
        {
            float step = (maximum - minimum) * scale;
            float value = maximum - step * .5f;
            if (!(coordinate - value >= 0f)) value = coordinate;
            if (minimum - coordinate >= 0f) value = minimum;
            return T6PmoveMath.Cvttss2si((value - minimum) / step);
        }
        int horizontal = Cell(y, widthMin, widthMax, .0625f);
        int vertical = Cell(z, heightMin, heightMax, .125f);
        return unchecked((byte)(((vertical | (byte)(horizontal << 3)) << 1) | (front > 0f ? 1 : 0)));
    }
}
