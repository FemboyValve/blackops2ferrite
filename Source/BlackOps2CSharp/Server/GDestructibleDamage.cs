using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Isolated original-image replay substitutes only external world ownership.
    // Normal gameplay always calls the real entity allocator and DObj rebuild.
    Func<float[], int, uint>? DestructibleEventTestBoundary;
    Action<uint>? DestructibleModelTestBoundary;
    void DestructibleUpdateModel(uint ent)
    { if (DestructibleModelTestBoundary is { } test) test(ent); else G_DObjUpdate(ent); }
    // Paired client 006f2760. A nonmatching name deliberately selects base
    // piece zero and succeeds; only a nonzero attachment model rejects.
    static bool DestructiblePieceForBone(XMemory z, XMemory g, uint instance,
        uint modelIndex, uint boneName, out byte index)
    {
        index = 0;
        if (modelIndex != 0) return false;
        uint def = g.U32(instance + 0x14), pieces = z.U32(def + 0x10);
        for (int p = 0; p < z.I32(def + 0xc); ++p)
        {
            uint piece = pieces + (uint)(p * L.DestructiblePiece.Size);
            uint state = g.U32(instance + 4) + (uint)(p * 24);
            int stage = Destructible_StageIndex(z, def, p, g.I16(state));
            uint name;
            if (stage != 5) name = z.U16(piece + (uint)(stage * 48));
            else
            {
                int s = 0;
                while (s < 5 && z.U16(piece + (uint)(s * 48)) != 0) ++s;
                s = s == 5 ? 0 : s == 0 ? 5 : s - 1;
                uint last = piece + (uint)(s * 48);
                name = z.U32(last + 44) != 0 && g.U32(state + 4) != 0 ? z.U16(last) : 0u;
            }
            if (name == boneName) { index = (byte)p; return true; }
        }
        return true;
    }

    // Full direct damage owner: client 006a98e0, server 0072a2c0.
    int DestructibleDamage(uint ent, uint attacker, ReadOnlySpan<float> direction,
        ReadOnlySpan<float> point, int damage, int mod, uint modelIndex, uint partName, uint weapon)
    {
        uint instance = mem.U32(ent + GL.gentity_t.destructible);
        if (instance == 0) return 0;
        XMemory z = Database.Memory;
        uint def = mem.U32(instance + 0x14);
        if (z.I32(def + 0x14) != 0) return 0;
        float[] dir = direction.ToArray();
        float square = dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2];
        if (square < 0.001f) dir = [0, 0, 1];
        if (mod is 3 or 5 or 16)
        {
            square = dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2];
            float inverse = BitConverter.Int32BitsToSingle(unchecked(0x5f3759df - (BitConverter.SingleToInt32Bits(square) >> 1)));
            inverse = (1.5f - square * 0.5f * inverse * inverse) * inverse;
            for (int i = 0; i < 3; ++i) dir[i] *= inverse;
        }
        if (mod == 17)
        {
            bool changed = false;
            for (byte p = 0; p < z.I32(def + 0xc); ++p)
            {
                animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
                changed |= DestructibleDamagePiece(ent, p, (int)(animHoldrand_ >> 17) % damage + 1,
                    point, dir, mod, false, 5, attacker, 0, weapon);
            }
            if (changed) { DestructibleBulletDamageEvent(ent, point, dir, mod); DestructibleUpdateModel(ent); }
            return damage;
        }
        if (!DestructiblePieceForBone(z, mem.Space, instance, modelIndex, partName, out byte index)) return 0;
        uint piece = z.U32(def + 0x10) + (uint)(index * L.DestructiblePiece.Size);
        uint scaleOffset = mod is 3 or 5 or 15 ? 0xfcu : mod == 7 ? 0x100u : mod == 16 ? 0x104u : 0xf8u;
        int applied = DestructibleCvtt((float)damage * z.F32(piece + scaleOffset));
        float transfer = z.F32(piece + 0x108);
        int result = mod != 7 && transfer > 0 ? DestructibleCvtt((float)applied * transfer) : 0;
        if (DestructibleDamagePiece(ent, index, applied, point, dir, mod, true, 5, attacker, 0, weapon))
        { DestructibleBulletDamageEvent(ent, point, dir, mod); DestructibleUpdateModel(ent); }
        return result;
    }

    static int DestructibleCvtt(float value) => !float.IsFinite(value) || value >= 2147483648f || value < -2147483648f
        ? int.MinValue : (int)value;

    // Unchanged source ordering matters: callbacks observe already written health,
    // parent/child recursion runs afterwards, and damage subtraction wraps int16.
    bool DestructibleDamagePiece(uint ent, byte index, int damage, ReadOnlySpan<float> point,
        ReadOnlySpan<float> dir, int mod, bool children, int ignoredParent, uint attacker, int recursion, uint weapon)
    {
        if (recursion > 20) return false; // 008e90f7: paired MP client returns without the server warning.
        XMemory z = Database.Memory;
        uint instance = mem.U32(ent + GL.gentity_t.destructible), def = mem.U32(instance + 0x14);
        uint pieces = z.U32(def + 0x10), piece = pieces + (uint)(index * L.DestructiblePiece.Size);
        uint state = mem.U32(instance + 4) + (uint)(index * 24);
        short next = unchecked((short)(mem.I16(state) - (short)Math.Clamp(damage, -32768, 32767)));
        if (next < -1) next = -1;
        int oldStage = Destructible_StageIndex(z, def, index, mem.I16(state));
        int newStage = Destructible_StageIndex(z, def, index, next);
        uint old = oldStage == 5 ? 0 : piece + (uint)(oldStage * 48);
        uint current = newStage == 5 ? 0 : piece + (uint)(newStage * 48);
        if (mod == 7 && old != 0 && (z.U32(old + 12) & 8) == 0) return false;
        if (mod is not (4 or 6 or 15))
        {
            if (old != 0 && (z.U32(old + 12) & 1) != 0) return false;
            for (int s = oldStage + 1; s <= newStage; ++s)
                if ((z.U32(piece + (uint)(s * 48) + 12) & 1) != 0)
                {
                    next = unchecked((short)(DestructibleCvtt((float)z.I32(piece + 0x110) * z.F32(piece + (uint)(s * 48) + 4)) + 1));
                    newStage = Destructible_StageIndex(z, def, index, next);
                    current = piece + (uint)(newStage * 48);
                    break;
                }
        }
        byte parent = z.U8(piece + 0xf0);
        if (oldStage != newStage && old != 0 && z.U32(old + 44) != 0 && (z.U32(old + 12) & 4) != 0 &&
            parent < z.I32(def + 0xc) && mem.I16(mem.U32(instance + 4) + (uint)(parent * 24)) > 0) return false;
        bool forward = old != 0 && (z.U32(old + 12) & 2) != 0;
        mem.I16(state) = next;
        bool changed = oldStage != newStage;
        if (!changed)
        {
            uint sound = z.U32(piece + 0x114);
            if (oldStage != 5 && z.I32(def + 0x14) == 0 && sound != 0 && damage >= DvarFloat("vehicle_piece_damagesfx_threshold"))
            {
                Span<float> matrix = stackalloc float[12]; DestructibleTagTransform(ent, def, index, matrix);
                G_SoundAtPosition(matrix[9..12], SoundAliasHash(ZoneString(sound)));
            }
        }
        else
        {
            for (int s = oldStage; s < 5; ++s)
            {
                uint stage = piece + (uint)(s * 48), label = z.U32(stage + 24);
                if (z.U16(stage) != 0 && (s < newStage || newStage == 5) && label != 0)
                    ScrDestructibleBroken(ent, ZoneString(label), attacker, weapon);
            }
            if (old != 0 && newStage != 5 && z.F32(current + 8) > 0)
                ScrDestructibleBreakAfter(ent, index, z.F32(current + 8),
                    mem.I16(state) - unchecked((short)DestructibleCvtt((float)z.I32(piece + 0x110) * z.F32(current + 4))) + 1);
            if (index == 0)
            {
                mem.U32(ent + GL.entityState_s.loopSoundId) = 0;
                mem.U16(ent + GL.entityState_s.loopSoundFade) = 0;
                if (newStage != 5 && z.U32(current + 28) != 0)
                {
                    mem.U32(ent + GL.entityState_s.loopSoundId) = SoundAliasHash(ZoneString(z.U32(current + 28)));
                    mem.U16(ent + GL.entityState_s.loopSoundFade) = 1000;
                }
                if (mem.I16(mem.U32(instance + 4)) < 1)
                {
                    if (attacker == 0) GscVm.Scr_AddUndefined(inst); else Scr_AddEntity(attacker);
                    GscVm.Scr_NotifyNum(inst, mem.I32(ent), 0, scr_const["destructible_base_piece_death"], 1);
                }
            }
        }
        if (index == 0 && mem.U16(ent + GE.s_eType) == 6 && current != 0 && z.U32(z.U32(def + 4) + 0xd8) != 0)
        {
            float force = mod == 17 ? 0.1f : DvarFloat(mod is 3 or 4 or 5 or 6 or 15 ? "dynEnt_explodeForce" : "dynEnt_bulletForce");
            ScriptMover_SetupPhysicsLaunch(ent + GE.s_pos, ent + GE.s_apos, point,   // 006735e0 (GPhysLaunch.cs)
                [dir[0] * force, dir[1] * force, dir[2] * force]);
        }
        if (mod == 17)
        {
            if (level_time - mem.I32(instance + 8) > 30000) mem.I32(instance + 8) = level_time;
            mem.I32(state + 12) = level_time;
        }
        if (index == 0 && mem.I16(mem.U32(instance + 4)) < 0) mem.U32(ent + 8) |= 0x8000000;
        if (children)
            for (byte p = 0; p < z.I32(def + 0xc); ++p)
                if (z.U8(pieces + (uint)(p * L.DestructiblePiece.Size) + 0xf0) == index && index != ignoredParent)
                {
                    int amount = DestructibleCvtt((float)damage * z.F32(pieces + (uint)(p * L.DestructiblePiece.Size) + 0xf4));
                    if (amount != 0) changed |= DestructibleDamagePiece(ent, p, amount, point, dir, mod, true, ignoredParent, attacker, recursion + 1, weapon);
                }
        if (forward && parent < z.I32(def + 0xc))
            changed |= DestructibleDamagePiece(ent, parent, damage, point, dir, mod, true, index, attacker, recursion + 1, weapon);
        return changed;
    }

    void ScrDestructibleBroken(uint ent, string label, uint attacker, uint weapon)
    {
        if (g_scr_data.destructible_callback == 0) return;
        uint count = 3;
        if ((weapon & 255) != 255) { GscVm.Scr_AddString(inst, B(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon))); count = 4; }
        if (attacker == 0) GscVm.Scr_AddUndefined(inst); else Scr_AddEntity(attacker);
        GscVm.Scr_AddString(inst, B(label)); GscVm.Scr_AddConstString(inst, scr_const["broken"]);
        Scripts.ExecEntThreadAndFree(this, mem.I32(ent), g_scr_data.destructible_callback, count);
    }

    void ScrDestructibleBreakAfter(uint ent, int piece, float time, int damage)
    {
        if (g_scr_data.destructible_callback == 0) return;
        GscVm.Scr_AddInt(inst, damage); GscVm.Scr_AddFloat(inst, time); GscVm.Scr_AddInt(inst, piece);
        GscVm.Scr_AddConstString(inst, scr_const["breakafter"]);
        Scripts.ExecEntThreadAndFree(this, mem.I32(ent), g_scr_data.destructible_callback, 4);
    }

    void DestructibleTagTransform(uint ent, uint def, int index, Span<float> matrix)
    {
        XMemory z = Database.Memory;
        uint model = z.U32(def + 4), parents = z.U32(model + 12), names = z.U32(model + 8);
        ushort tag = 0, shown = z.U16(z.U32(def + 16) + (uint)(index * L.DestructiblePiece.Size));
        if (parents != 0)
            for (uint p = 0; p < z.U8(model + 4); ++p)
                if (z.U16(names + p * 2) == shown) { tag = z.U16(names + (uint)z.U8(parents + p) * 2); break; }
        if (tag != 0 && G_DObjGetWorldTagMatrix(ent, tag, matrix)) return;
        GscBuiltinsCommon.AnglesToAxis(ReadVec(ent + GE.r_currentAngles), matrix);
        for (uint p = 0; p < 3; ++p) matrix[(int)p + 9] = mem.F32(ent + GE.r_currentOrigin + p * 4);
    }

    void DestructibleBulletDamageEvent(uint ent, ReadOnlySpan<float> point, ReadOnlySpan<float> direction, int mod)
    {
        uint temp = DestructibleEventTestBoundary is { } test ? test(point.ToArray(), 0x45) : G_TempEntity(point, 0x45);
        mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(temp + GE.s_pos + 12 + i * 4) = point[(int)i];
            mem.F32(temp + GE.s_pos + 24 + i * 4) = direction[(int)i];
            mem.F32(temp + GE.s_apos + 12 + i * 4) = 0; mem.F32(temp + GE.s_apos + 24 + i * 4) = 0;
            mem.U32(temp + 0x54 + i * 4) = 0;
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
