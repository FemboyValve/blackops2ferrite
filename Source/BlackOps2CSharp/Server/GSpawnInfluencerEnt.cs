using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_spawnsystem_mp: entity-bound cylinder influencers (weapon, vehicle ...): their axis follows the entity's angles and
// their length the weapon trace / the vehicle speed. Transcribed from t6mp (addresses in each banner); verified against
// t6mp's own functions by the oracle cases (Tools/spawn_oracle.py, GSpawnTests.cs).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 0085c110: SpawnSystem_CalculateCylinderAxis(influencer) (server 005f6fd0) =====
    // An entity-bound cylinder follows its entity's orientation: the angles are the entity's currentAngles (a WEAPON
    // influencer on a player: the client's viewangles); for eType 0xc / 4 the pitch is wrapped (x / 360 minus its floor
    // after +0.5, times 360, +15) and clamped to +-90. q = AnglesToQuat(angles) normalised; the influencer's own quat
    // times q, normalised, is the worldQuat; its axis gives forward / up (rows 0 / 2, swapped for eType 4 / 0xc).
    internal void SpawnSystem_CalculateCylinderAxis(uint infl)
    {
        ushort number = mem.U16(infl + SS.IN_entity);
        if (number == 0)
            return;
        uint ent = T6GameMemory.Ent(number - 1);
        uint client = mem.U32(ent + GE.client);
        uint preset = mem.U32(infl + SS.IN_preset);
        Span<float> angles = stackalloc float[3];
        if (client != 0 && mem.I32(preset + SS.PR_type) == SS.INFLUENCER_TYPE_WEAPON)
        {
            for (int i = 0; i < 3; ++i)
                angles[i] = mem.F32(client + (uint)(GL.gclient_t.ps + GL.playerState_s.viewangles + i * 4));
        }
        else
        {
            for (int i = 0; i < 3; ++i)
                angles[i] = mem.F32(ent + GE.r_currentAngles + (uint)(i * 4));
        }
        short eType = mem.I16(ent + GE.s_eType);
        if (eType == 0xc || eType == 4)
        {
            float x = angles[0] * 0.0027777778f;                                  // 00c673e8: 1 / 360
            float p = (x - SpawnFloorF(x + 0.5f)) * 360.0f + 15.0f;               // 00c364cc, 00d517e4 / 00d517e0 (15.0)
            float upper = (p - 90.0f >= 0.0f) ? 90.0f : p;                        // 00c210e0
            float below = -90.0f - p;                                             // 00be63c4
            angles[0] = (below < 0.0f || float.IsNaN(below)) ? upper : -90.0f;
        }
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                          // 00560430: AnglesToQuat
        Span<float> q = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, q);
        SpawnNormalizeQuat(q);
        float i0 = mem.F32(infl + SS.IN_quat), i1 = mem.F32(infl + SS.IN_quat + 4), i2 = mem.F32(infl + SS.IN_quat + 8), i3 = mem.F32(infl + SS.IN_quat + 12);
        Span<float> w = stackalloc float[4];
        w[0] = (i0 * q[3] + i3 * q[0] + i2 * q[1]) - i1 * q[2];
        w[1] = (i1 * q[3] - i2 * q[0]) + i3 * q[1] + i0 * q[2];
        w[2] = ((i1 * q[0] + i2 * q[3]) - i0 * q[1]) + i3 * q[2];
        w[3] = ((i3 * q[3] - i0 * q[0]) - i1 * q[1]) - i2 * q[2];
        SpawnNormalizeQuat(w);
        for (int i = 0; i < 4; ++i)
            mem.F32(infl + (uint)(SS.IN_worldQuat + i * 4)) = w[i];
        Span<float> m = stackalloc float[9];
        SpawnQuatToAxis(w, m);
        bool swapped = eType is 4 or 0xc;
        for (int i = 0; i < 3; ++i)
        {
            mem.F32(infl + (uint)(SS.IN_forward + i * 4)) = swapped ? m[6 + i] : m[i];
            mem.F32(infl + (uint)(SS.IN_up + i * 4)) = swapped ? m[i] : m[6 + i];
        }
    }

    /// <summary>q / sqrt(q1*q1 + q0*q0 + q2*q2 + q3*q3) unless the length is 0 (the order the disassembly sums in).</summary>
    static void SpawnNormalizeQuat(Span<float> q)
    {
        float len = MathF.Sqrt(q[1] * q[1] + q[0] * q[0] + q[2] * q[2] + q[3] * q[3]);
        if (len != 0.0f)
        {
            float inv = 1.0f / len;
            q[0] *= inv; q[1] *= inv; q[2] *= inv; q[3] *= inv;
        }
    }

    /// <summary>floorf by the SSE trick (t6mp 0085c1a8..0085c1fc): round to nearest through +-2^23, minus 1 when that rounded
    /// up; |x| >= 2^23 is returned as is.</summary>
    static float SpawnFloorF(float x)
    {
        float sign = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) & 0x80000000u);
        float abs = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) ^ BitConverter.SingleToUInt32Bits(sign));
        float magic = abs < 8388608.0f ? BitConverter.UInt32BitsToSingle(0x4b000000u | BitConverter.SingleToUInt32Bits(sign)) : sign;
        float rounded = (x + magic) - magic;
        return rounded - ((rounded - x) > sign ? 1.0f : 0.0f);
    }

    // ===== t6mp 00403ca0: QuatToAxis(quat, axis) =====
    static void SpawnQuatToAxis(ReadOnlySpan<float> q, Span<float> axis)
    {
        float q0 = q[0], q1 = q[1], q2 = q[2], q3 = q[3];
        float s0 = q0 * 2.0f;
        float a = q3 * s0, b = q0 * s0;
        float s1 = q1 * 2.0f;
        float c = q1 * s1, d = q1 * s0;
        float e = q2 * s0, f = q3 * s1;
        float g = q2 * s1;
        float s2 = q2 * 2.0f;
        float h = q3 * s2, i = q2 * s2;
        axis[0] = 1.0f - (i + c);
        axis[1] = h + d;
        axis[2] = e - f;
        axis[3] = d - h;
        axis[4] = 1.0f - (i + b);
        axis[5] = g + a;
        axis[6] = f + e;
        axis[7] = g - a;
        axis[8] = 1.0f - (c + b);
    }

    // ===== t6mp 0085cd60: SpawnSystem_CalculateCylinderLength(influencer) (server 005f6dc0) =====
    // Only an active influencer with the debug mode off. VEHICLE with an entity: the length comes from the vehicle's speed
    // fraction at vehicle + 0x4f4 (vehicles are not ported: a trap). WEAPON: with spawnsystem_weapon_influencer_sight_check
    // and the update interval elapsed the length is the distance of a capsule trace along the influencer's axis
    // (G_TraceCapsule 0057cc20, world collision: a trap); otherwise nothing changes.
    internal void SpawnSystem_CalculateCylinderLength(uint infl)
    {
        if (mem.U8(infl + SS.IN_active) == 0 || SpawnDebugMode != SS.SS_DEBUG_OFF)
            return;
        uint preset = mem.U32(infl + SS.IN_preset);
        int type = mem.I32(preset + SS.PR_type);
        if (type == SS.INFLUENCER_TYPE_VEHICLE && mem.U16(infl + SS.IN_entity) != 0)
            throw Trap(0x0085cd9e, "SpawnSystem_CalculateCylinderLength: a vehicle influencer reads the vehicle's speed fraction (vehicles are not ported)");
        if (type != SS.INFLUENCER_TYPE_WEAPON)
            return;
        if (!sdv.WeaponInfluencerSightCheck)
            return;
        if (!(level_time > sdv.WeaponInfluencerUpdateInterval + mem.I32(infl + SS.IN_lastUpdateTime)))
            return;
        throw Trap(0x0085ceb5, "SpawnSystem_CalculateCylinderLength: the weapon influencer's capsule trace (G_TraceCapsule 0057cc20) needs the collision world (G5)");
    }

    // ===== t6mp 004cc900 [t6zm 0051a6c0]: SpawnSystem_RegisterPlayerDamage(victim, attacker, weapon) (server 005f4bb0) =====
    // Called by G_Damage for a connected victim (and attacker, when it is a client). The victim's own positive-score
    // influencers are disabled for 5 seconds. Then the bad-spawn bookkeeping: a victim hurt within
    // spawnsystem_badspawn_damage_delay of its spawn (not by a team mate, flags not 4 / 8 / 1 yet) gets flags |= 1 (and its
    // positions marked archived); an attacker that dealt damage within spawnsystem_badspawn_aggression_delay of its own
    // spawn (flags not 2 / 8) with a weapon whose class is not WEAPCLASS_GRENADE gets flags |= 2. The weapon class is the
    // routine's only weapon read (004ccac2: BG_GetWeaponDef(weapon)->weapClass == 5; every other class takes the same arm).
    // The demo bookmark list (0048fca0) and SpawnSystem_DemoBadSpawn (0067ca70, only while the spawn-debug demo stream
    // 02477a94 runs) are telemetry nothing ported reads: PortOmitted. t6zm 0051a6c0 is instruction-identical with
    // addresses masked, its BG_GetWeaponDef 004efcd0 too (build/t6-P-13-20261011/twin_walk.log).
    internal void SpawnSystem_RegisterPlayerDamage(uint victim, uint attacker, uint weapon)
    {
        uint victimClient = mem.U32(victim + GE.client);
        if (mem.I32(victimClient + GC.sess_connected) != 2)
            return;
        uint attackerClient = attacker != 0 ? mem.U32(attacker + GE.client) : 0;
        if (attackerClient != 0 && mem.I32(attackerClient + GC.sess_connected) != 2)
            return;
        int victimNum = mem.I32(victim + GE.s_number);
        int time = level_time;
        for (int i = 0; i < SortedInfluencerCount; ++i)
        {
            uint infl = mem.U32(SSA(SS.sortedInfluencers) + (uint)(i * 4));
            ushort number = mem.U16(infl + SS.IN_entity);
            if (mem.U8(infl + SS.IN_active) != 0 && number != 0 && number - 1 == victimNum
                && 0.0f < mem.F32(mem.U32(infl + SS.IN_preset) + SS.PR_score))
                mem.I32(infl + SS.IN_disableTime) = time + 0x1388;
        }

        int victimTeam = mem.I32(victimClient + GC.sess_cs + GL.clientState_s.team);
        uint cd = ClientDataAddr(victimNum);
        int flags = mem.I32(cd + SS.CD_flags);
        if ((flags & 4) != 0)
            return;
        bool sameTeam = attackerClient != 0 && victimTeam != 0 && victimTeam == mem.I32(attackerClient + GC.sess_cs + GL.clientState_s.team);
        if (mem.I32(cd + SS.CD_lastSpawnTime) != 0 && (flags & 9) == 0 && !sameTeam
            && mem.I32(cd + SS.CD_lastSpawnTime) > time - sdv.BadspawnDamageDelay)
        {
            if (mem.U8(cd + SS.CD_clientPosDataArchived) == 0)
                mem.U8(cd + SS.CD_clientPosDataArchived) = 1;
            PortOmitted(0x004cca17, "SpawnSystem_RegisterPlayerDamage demo bookmark 0x19 (0048fca0) / DemoBadSpawn (0067ca70)",
                "demo telemetry of a bad spawn (victim); nothing ported reads the bookmark list or the spawn-debug stream");
            mem.I32(cd + SS.CD_flags) |= 1;
        }
        if (attackerClient == 0)
            return;
        uint acd = ClientDataAddr(mem.I32(attacker + GE.s_number));
        if (mem.I32(acd + SS.CD_lastSpawnTime) == 0 || (mem.I32(acd + SS.CD_flags) & 0xa) != 0)
            return;
        if (victimTeam != 0 && victimTeam == mem.I32(attackerClient + GC.sess_cs + GL.clientState_s.team))
            return;
        if (!(mem.I32(acd + SS.CD_lastSpawnTime) > time - sdv.BadspawnAggressionDelay))
            return;
        if (WeaponDefs.Def(weapon).weapClass == T6WeapClass.WEAPCLASS_GRENADE)                  // 004ccac2 005846f0, 004ccaca
            return;
        PortOmitted(0x004ccaea, "SpawnSystem_RegisterPlayerDamage demo bookmark 0x19 (0048fca0) / DemoBadSpawn (0067ca70)",
            "demo telemetry of a bad spawn (aggressor); nothing ported reads the bookmark list or the spawn-debug stream");
        mem.I32(acd + SS.CD_flags) |= 2;
    }
}
