using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Remote / Hellstorm missile (`remote_missile_mp`, MISSILE_GUIDANCE_HELLFIRE)
// server builtin and client-controlled flight mechanics, ported from retail
// CoDMPServer_s_PC:
//
//   PlayerCmd_LinkToMissile            t6mp 005f4860 / server 0058bb70 (g_client_script_cmd_mp.cpp)
//   G_SetMissileClientControlled       server 005a8320 (g_missile.cpp)
//   MissileTrajectoryClientControlled  t6mp 00836cd0 / server 005b0930 (source_part86.cpp)
//   BG_UpdateClientControlledMissile   server 00844fe0 (bg_misc.cpp) + g_active_mp.cpp:699
//
// Companion builtins already ported elsewhere:
//   unlinkfrommissile                  t6mp 0061f640 (GEntityMethods.cs)
//   setmissilecoasting                 t6mp 00848970 (GEntityMethods.cs)
//   G_ClearMissileClientControlled     t6mp 0046e350 (GMissile.cs)
//   ClientControlsGuidedMissile        t6mp 005e2020 (GMissile.cs)
//   IsMissileClientControlled          t6mp 00831180 (GMissile.cs)
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterRemoteMissileBuiltins()
    {
        // t6mp 005f4860 / server 0058bb70: player linktomissile(missile [, allowBoost])
        Method(0x005f4860, (g, e) => g.PlayerCmd_LinkToMissile(e));
    }

    // ===== t6mp 005f4860 (server 0058bb70): PlayerCmd_LinkToMissile(missile [, allowBoost]) =====
    void PlayerCmd_LinkToMissile(scr_entref_t entref)
    {
        uint player = PlayerOfEntref(entref);
        uint numParams = GscVm.Scr_GetNumParam(inst);
        if (numParams == 0)
            GscVm.Scr_Error(inst, "LinkToMissile(): invalid arguments", false);

        uint missile = Scr_GetEntity(0);
        if (mem.U8(missile + GE.r_inuse) == 0)
            GscVm.Scr_Error(inst, "LinkToMissile(): entity is invalid", false);
        if (mem.U16(missile + GE.s_eType) != 4)
            GscVm.Scr_Error(inst, "LinkToMissile(): entity is not a missile", false);

        ushort ownerNum = mem.U16(missile + GE.r_ownerNum);
        if (ownerNum == 0)
            GscVm.Scr_Error(inst, "LinkToMissile(): missile entity has no owner", false);
        if (ownerNum - 1 != mem.I32(player + GE.s_number))
            GscVm.Scr_Error(inst, "LinkToMissile(): missile entity owner is not this player", false);

        uint client = mem.U32(player + GE.client);
        if ((mem.U32(client + (uint)GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) != 0)
            GscVm.Scr_Error(inst, "LinkToMissile(): player's controls are already linked", false);

        if (WeaponDefs.Def(mem.U32(missile + (uint)GL.entityState_s.weapon)).guidedMissileType != T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE)
            GscVm.Scr_Error(inst, "LinkToMissile(): only supported for hellfire missile guidance", false);

        if (!G_SetMissileClientControlled(missile))
            GscVm.Scr_Error(inst, "LinkToMissile(): unable to link player to missile", false);

        if (numParams > 1 && GscVm.Scr_GetInt(inst, 1) != 0)
            mem.U8(missile + MissileFlags) |= 1;
        else
            mem.U8(missile + MissileFlags) &= 0xfe;
    }

    // ===== server 005a8320 (g_missile.cpp): G_SetMissileClientControlled(missile) =====
    internal bool G_SetMissileClientControlled(uint missile)
    {
        if (mem.U8(missile + GE.r_inuse) == 0)
            return false;
        ushort ownerNum = mem.U16(missile + GE.r_ownerNum);
        if (ownerNum == 0)
            return false;
        if (WeaponDefs.Def(mem.U32(missile + (uint)GL.entityState_s.weapon)).guidedMissileType != T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE)
            return false;
        uint ownerEnt = T6GameMemory.Ent(ownerNum - 1);
        uint client = mem.U32(ownerEnt + GE.client);
        if (client == 0)
            return false;

        mem.U32(client + (uint)GL.playerState_s.eFlags2) |= EntityFlags2.LinkedControl;
        mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) = (short)mem.I32(missile + GE.s_number);
        return true;
    }

    // ===== t6mp 00836cd0 (server 005b0930): MissileTrajectoryClientControlled(ent, next, owner) =====
    // Hellstorm / Hellfire client-controlled flight step:
    // - Clears clipmask bit 0x800 (CONTENTS_WATER / pass-through mask adjustment).
    // - Projects current velocity onto the missile's apos.trBase forward vector.
    // - Coasting (missile.flags & 8): speed = 750; if allowBoost (bit 0) was set, emits event 0x6f and clears bit 0.
    // - Boosting (button_bits[0] bit 20, allowBoost bit 0 set, boosted bit 2 clear): sets speed = 6000; if delta > 500,
    //   sets boosted bit 2, emits event 0x6f, and notifies owner with scr_const["missile_boost"].
    // - Normal cruise: converges speed toward 3000 (+100/tick accelerating, -25/tick decelerating).
    // - Advances pos.trBase by trDelta * 0.05 and outputs it to next.
    internal void MissileTrajectoryClientControlled(uint ent, Span<float> next, uint owner)
    {
        const float CoastingSpeed = 750.0f;         // 0x443b8000 (COASTING_SPEED)
        const float CruiseSpeed = 3000.0f;          // 0x453b8000 (DCONSTsnd_dlpf_max_distance)
        const float BoostSpeed = 6000.0f;           // 0x45bb8000 (__real_45bb8000)
        const float BoostEventThreshold = 500.0f;   // 0x43fa0000 (MY_THRESHOLD)
        const float AccelPerTick = 100.0f;          // 0x42c80000 (__real_42c80000)
        const float DecelPerTick = 25.0f;           // 0x41c80000 (DCONSTg_playerCollisionEjectSpeed)
        const float DeltaMin = 0.001f;              // delta_min
        float tick = BitConverter.Int32BitsToSingle(0x3d4ccccd); // 0.05f (DCONSTlastStandSwayAccel)

        uint ownerClient = mem.U32(owner + GE.client);
        mem.I32(ent + GE.clipmask) &= ~0x800;

        uint aposBase = ent + GE.s_apos + TrajectoryBase;
        var angles = new Vector3(mem.F32(aposBase), mem.F32(aposBase + 4), mem.F32(aposBase + 8));
        T6View.AngleVectors(angles, out Vector3 forward, out _, out _);

        uint posDelta = ent + GE.s_pos + TrajectoryDelta;
        float speed = mem.F32(posDelta) * forward.X
            + mem.F32(posDelta + 4) * forward.Y
            + mem.F32(posDelta + 8) * forward.Z;

        byte flags = mem.U8(ent + MissileFlags);
        if ((flags & 8) == 0)
        {
            uint cmdButtons0 = ownerClient != 0
                ? mem.U32(ownerClient + GC.sess_cmd + (uint)GL.usercmd_s.button_bits)
                : 0u;
            bool boostPressed = ((cmdButtons0 >> 20) & 1u) != 0;
            if (!boostPressed || (flags & 4) != 0 || (flags & 1) == 0)
            {
                float diff = CruiseSpeed - speed;
                if (diff > DeltaMin)
                {
                    speed += AccelPerTick;
                    if (speed > CruiseSpeed)
                        speed = CruiseSpeed;
                }
                else if (diff < DeltaMin)
                {
                    speed -= DecelPerTick;
                    if (speed < CruiseSpeed)
                        speed = CruiseSpeed;
                }
            }
            else
            {
                if (BoostSpeed - speed > BoostEventThreshold)
                {
                    mem.U8(ent + MissileFlags) = (byte)(flags | 4);
                    G_AddEvent(ent, 0x6f, 0);
                    GscVm.Scr_NotifyNum(inst, mem.I32(owner + GE.s_number), 0, scr_const["missile_boost"], 0);
                }
                speed = BoostSpeed;
            }
        }
        else
        {
            speed = CoastingSpeed;
            if ((flags & 1) != 0)
            {
                G_AddEvent(ent, 0x6f, 0);
                mem.U8(ent + MissileFlags) = (byte)(flags & 0xfe);
            }
        }

        float vx = forward.X * speed;
        float vy = forward.Y * speed;
        float vz = forward.Z * speed;
        mem.F32(posDelta) = vx;
        mem.F32(posDelta + 4) = vy;
        mem.F32(posDelta + 8) = vz;

        uint posBase = ent + GE.s_pos + TrajectoryBase;
        float nx = vx * tick + mem.F32(posBase);
        float ny = vy * tick + mem.F32(posBase + 4);
        float nz = vz * tick + mem.F32(posBase + 8);
        mem.F32(posBase) = nx;
        mem.F32(posBase + 4) = ny;
        mem.F32(posBase + 8) = nz;

        next[0] = nx;
        next[1] = ny;
        next[2] = nz;
    }

    // ===== server 00844fe0 (bg_misc.cpp) + g_active_mp.cpp:699: BG_UpdateClientControlledMissile =====
    // Applies usercmd pitchmove/yawmove steering to a client-controlled Hellfire missile's angles
    // during ClientThink_real and clamps pitch to [1.0, 87.0] degrees.
    internal void UpdateClientControlledMissile(uint client, int msec)
    {
        if (!ClientControlsGuidedMissile(client))
            return;

        short locked = mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum);
        uint missile = T6GameMemory.Ent(locked);

        uint cmdBase = client + GC.sess_cmd;
        sbyte pitchMove = (sbyte)mem.U8(cmdBase + (uint)GL.usercmd_s.pitchmove);
        sbyte yawMove = (sbyte)mem.U8(cmdBase + (uint)GL.usercmd_s.yawmove);
        bool mouseInput = mem.I16(cmdBase + (uint)GL.usercmd_s.lastInput) != 0;

        const float MouseRate = 35.0f;          // 0x420c0000 (MOUSE_RATE)
        const float PadPitchRate = 15.0f;       // 0x41700000 (ACTOR_NEAR_NODE_DIST)
        const float PadYawRate = 20.0f;         // 0x41a00000 (DCONSTturret_placement_feet_trace_dist_z)
        const float PitchMin = 1.0f;            // 0x3f800000 (DCONSTcg_hudSplitscreenCompassScale)
        const float PitchMax = 87.0f;           // 0x42ae0000 (PITCH_MAX_RANGE)
        float inv127Neg = BitConverter.Int32BitsToSingle(unchecked((int)0xbc010204)); // -1 / 127
        float inv360 = BitConverter.Int32BitsToSingle(0x3b360b61);                    // 1 / 360

        float pitchRate = mouseInput ? MouseRate : PadPitchRate;
        float yawRate = mouseInput ? MouseRate : PadYawRate;

        Span<float> deltaAngles = stackalloc float[3];
        deltaAngles[0] = pitchRate * msec * 0.001f * pitchMove * inv127Neg;
        deltaAngles[1] = yawRate * msec * 0.001f * yawMove * inv127Neg;
        deltaAngles[2] = 0.0f;

        uint aposBase = missile + GE.s_apos + TrajectoryBase;
        Span<float> angles = stackalloc float[3];
        angles[0] = mem.F32(aposBase);
        angles[1] = mem.F32(aposBase + 4);
        angles[2] = mem.F32(aposBase + 8);

        Span<float> deltaMtx = stackalloc float[9];
        Span<float> missileMtx = stackalloc float[9];
        Span<float> combined = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(deltaAngles, deltaMtx);
        GscBuiltinsCommon.AnglesToAxis(angles, missileMtx);

        // Retail bg_misc.cpp:5371-5379: MatrixMultiply(deltaMtx, missileMtx, combined)
        for (int row = 0; row < 3; ++row)
        {
            for (int col = 0; col < 3; ++col)
            {
                combined[row * 3 + col] =
                    deltaMtx[row * 3 + 0] * missileMtx[col]
                    + deltaMtx[row * 3 + 1] * missileMtx[3 + col]
                    + deltaMtx[row * 3 + 2] * missileMtx[6 + col];
            }
        }

        GscBuiltinsCommon.AxisToAngles(combined, angles);

        float normPitch = angles[0] * inv360;
        normPitch = (normPitch - MathF.Floor(normPitch + 0.5f)) * 360.0f;
        float clampedPitch = normPitch < PitchMax ? normPitch : PitchMax;
        angles[0] = clampedPitch > PitchMin ? clampedPitch : PitchMin;

        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(aposBase + i * 4) = angles[(int)i];
            mem.F32(missile + GE.r_currentAngles + i * 4) = angles[(int)i];
        }
    }
}
