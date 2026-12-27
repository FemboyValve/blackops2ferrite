using T6.Content.Gsc;
using T6.Content.Loader;
using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Paired MP client 006cd2f0. Radius damage uses each piece's current
    // shown bone and authored XBoneInfo offset, then the existing recursive
    // DamagePiece owner. It is distinct from direct-hit bone selection.
    float DestructibleRadiusDamage(uint ent, ReadOnlySpan<float> point,
        float inner, float outer, float radius, int mod, uint attacker, uint weapon)
    {
        XMemory z = Database.Memory;
        uint instance = mem.U32(ent + GL.gentity_t.destructible), def = mem.U32(instance + 20);
        if (z.I32(def + 20) != 0) return 0;
        uint pieces = z.U32(def + 16), states = mem.U32(instance + 4);
        int count = z.I32(def + 12), left = -1, right = -1;
        float transferred = 0, shielding = 0, leftDamage = 0, rightDamage = 0;
        float baseDistance = 0, nearestLiveDistance = float.MaxValue;
        float[] leftPoint = [0, 0, 0], rightPoint = [0, 0, 0], leftDir = [0, 0, 0], rightDir = [0, 0, 0];
        bool changed = false;
        for (byte p = 0; p < count; ++p)
        {
            uint piece = pieces + (uint)(p * L.DestructiblePiece.Size);
            ushort tag = DestructibleShowBone(instance, def, p);
            if (z.U8(piece + 0xf0) < count &&
                (tag == scr_const["tag_fx_front"] || tag == scr_const["tag_fx_right"] || tag == scr_const["tag_fx_left"])) continue;
            float[] position = ReadVec(ent + GE.r_currentOrigin);
            if (tag == 0 && p == 0 && mem.U32(ent + GL.gentity_t.vehicle) != 0)
                throw Trap(0x00707c10, "DestructibleRadiusDamage: VEH_ClampPointToBoundingBox is not ported");
            if (tag != 0)
            {
                uint model = z.U32(def + 4), names = z.U32(model + 8);
                for (uint bone = 0; bone < z.U8(model + 4); ++bone)
                    if (z.U16(names + bone * 2) == tag)
                    {
                        Span<float> matrix = stackalloc float[12];
                        // Client skips a piece whose named bone exists but has
                        // no local DObj matrix; absent names use entity origin.
                        int index = SV_DObjGetBoneIndex(ent, tag);
                        if (index < 0) { position = []; break; }
                        var pose = ServerDObjBoneSample(ent, index);
                        uint offset = z.U32(model + 0xa4) + bone * 0x2c + 0x18;
                        float x = z.F32(offset), y = z.F32(offset + 4), zz = z.F32(offset + 8);
                        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), matrix);
                        for (int axis = 0; axis < 3; ++axis) matrix[9 + axis] = position[axis];
                        Vector3 world = DestructibleRadiusBonePosition(pose, new(x, y, zz), matrix);
                        position = [world.X, world.Y, world.Z];
                        break;
                    }
                if (position.Length == 0) continue;
            }
            float[] dir = [position[0] - point[0], position[1] - point[1], position[2] - point[2]];
            float squared = dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2];
            if (!(squared < radius * radius)) continue;
            float distance = MathF.Sqrt(squared);
            ushort label = z.U16(piece + 0x120);
            bool isLeft = label == scr_const["left_tread"], isRight = label == scr_const["right_tread"];
            bool live = mem.I16(states + (uint)(p * 24)) > 0;
            if (p == 0) baseDistance = distance;
            else if (live && !isLeft && !isRight && distance < nearestLiveDistance) nearestLiveDistance = distance;
            float damage = ((1f - distance / radius) * (inner - outer) + outer) * z.F32(piece + 0xfc);
            if (distance <= 0.001f) dir = [0, 0, 1];
            else { float inverse = 1f / distance; for (int axis = 0; axis < 3; ++axis) dir[axis] *= inverse; }
            float transfer = z.F32(piece + 0x108);
            if (transfer > 0 && transfer * damage > transferred) transferred = transfer * damage;
            if (isLeft) { left = p; leftDamage = damage; leftPoint = position; leftDir = dir; }
            else if (isRight) { right = p; rightDamage = damage; rightPoint = position; rightDir = dir; }
            else
            {
                if (p != 0 && live) shielding = MathF.Max(shielding, MathF.Max(0, damage - transfer * damage));
                changed |= DestructibleDamagePiece(ent, p, DestructibleCvtt(damage), position, dir, mod, true, -1, attacker, 0, weapon);
            }
        }
        float maxShield = MathF.Min(z.I32(pieces + 0x110), DvarFloat("vehicle_damage_max_shielding") * transferred);
        if (maxShield < shielding) shielding = maxShield;
        if (left >= 0)
        {
            leftDamage = MathF.Max(0, leftDamage - shielding);
            changed |= DestructibleDamagePiece(ent, (byte)left, DestructibleCvtt(leftDamage), leftPoint, leftDir, mod, true, 5, attacker, 0, weapon);
        }
        if (right >= 0)
        {
            rightDamage = MathF.Max(0, rightDamage - shielding);
            changed |= DestructibleDamagePiece(ent, (byte)right, DestructibleCvtt(rightDamage), rightPoint, rightDir, mod, true, 5, attacker, 0, weapon);
        }
        if (changed) { DestructibleExplosiveDamageEvent(ent, point, radius, mod); DestructibleUpdateModel(ent); }
        if (mem.U32(ent + GL.gentity_t.vehicle) == 0) return transferred;
        // Client uses the left tread's transfer for the larger tread damage.
        float tread = MathF.Max(leftDamage, rightDamage);
        tread = MathF.Max(0, tread - z.F32(pieces + unchecked((uint)(left * L.DestructiblePiece.Size)) + 0x108) * tread);
        if (!(nearestLiveDistance < 1 || baseDistance > 1)) shielding = 0;
        return MathF.Max(0, transferred - MathF.Max(shielding, tread));
    }

    // 006bd3f0 then005f0230. Preserve the raw quaternion/transWeight and
    // two separately rounded transforms; composing matrices first differs.
    static Vector3 DestructibleRadiusBonePosition(T6DObjAnimMat pose, Vector3 offset, ReadOnlySpan<float> axis)
    {
        var q = pose.Rotation;
        float xw = q.X * pose.TransWeight, yw = q.Y * pose.TransWeight, zw = q.Z * pose.TransWeight;
        float xx = q.X * xw, yy = q.Y * yw, zz = q.Z * zw;
        float xy = q.Y * xw, xz = q.Z * xw, yz = q.Z * yw;
        float wx = q.W * xw, wy = q.W * yw, wz = q.W * zw;
        float x = ((offset.X * (1 - (zz + yy)) + offset.Y * (xy - wz)) + offset.Z * (xz + wy)) + pose.Translation.X;
        float y = ((offset.X * (wz + xy) + offset.Y * (1 - (zz + xx))) + offset.Z * (yz - wx)) + pose.Translation.Y;
        float z = ((offset.X * (xz - wy) + offset.Y * (yz + wx)) + offset.Z * (1 - (yy + xx))) + pose.Translation.Z;
        return new((axis[3] * y + axis[0] * x) + axis[6] * z + axis[9],
            (axis[4] * y + axis[1] * x) + axis[7] * z + axis[10],
            (axis[5] * y + axis[2] * x) + axis[8] * z + axis[11]);
    }

    ushort DestructibleShowBone(uint instance, uint def, int index)
    {
        XMemory z = Database.Memory;
        uint piece = z.U32(def + 16) + (uint)(index * L.DestructiblePiece.Size);
        uint state = mem.U32(instance + 4) + (uint)(index * 24);
        int stage = Destructible_StageIndex(z, def, index, mem.I16(state));
        if (stage != 5) return z.U16(piece + (uint)(stage * 48));
        int last = 0;
        while (last < 5 && z.U16(piece + (uint)(last * 48)) != 0) ++last;
        last = last == 5 ? 0 : last == 0 ? 5 : last - 1;
        uint previous = piece + (uint)(last * 48);
        return z.U32(previous + 44) != 0 && mem.U32(state + 4) != 0 ? z.U16(previous) : (ushort)0;
    }

    // Paired client 0054e1f0: event0x46, blast origin and packed piece stages.
    // Radius is a source argument but the event deliberately does not store it.
    void DestructibleExplosiveDamageEvent(uint ent, ReadOnlySpan<float> point, float radius, int mod)
    {
        uint temp = DestructibleEventTestBoundary is { } test ? test(point.ToArray(), 0x46) : G_TempEntity(point, 0x46);
        if (temp == 0) return;
        mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent);
        for (uint axis = 0; axis < 3; ++axis)
        {
            mem.F32(temp + GE.s_pos + 12 + axis * 4) = point[(int)axis];
            mem.F32(temp + GE.s_pos + 24 + axis * 4) = 0;
            mem.F32(temp + GE.s_apos + 12 + axis * 4) = 0; mem.F32(temp + GE.s_apos + 24 + axis * 4) = 0;
            mem.U32(temp + 0x54 + axis * 4) = 0;
        }
        mem.U8(temp + 0xf6) = (byte)mod;
        uint instance = mem.U32(ent + GL.gentity_t.destructible), def = mem.U32(instance + 20);
        XMemory z = Database.Memory;
        for (byte p = 0; p < z.I32(def + 12); ++p)
        {
            uint piece = z.U32(def + 16) + (uint)(p * L.DestructiblePiece.Size);
            int stage = Destructible_LabelEnabled(z.U16(piece + 0x120)) ? 5 :
                Destructible_StageIndex(z, def, p, mem.I16(mem.U32(instance + 4) + (uint)(p * 24)));
            for (int bit = 0; bit < 3; ++bit)
            {
                int offset = p * 3 + bit;
                mem.U32(temp + 0x54 + (uint)(offset >> 5) * 4) |= (uint)((stage >> bit) & 1) << (offset & 31);
            }
        }
    }
}
