using System.Numerics;

namespace T6.Game;

/// <summary>
/// bg_jump (recovered Game/Shared/Modules/bg_jump.obj_f8673bd1/source.cpp and
/// Engine/src/CIL_library/source_part79.cpp). Each routine is checked against the retail dedicated server
/// (Retail/CoDMPServer_s_PC.exe) at the listed address. The recovered decompile names .rdata literals after
/// unrelated symbols that share their address, so every constant below is the value read from the retail image.
/// </summary>
internal static class T6Jump
{
    /// <summary>__real@421c0000 (0x00b85e70): the jump height Jump_Check passes to Jump_Start and the apex
    /// constant of Jump_ClampVelocity/Jump_GetStepHeight. Retail uses this literal, not the jump_height dvar.</summary>
    internal const float JumpHeight = 39.0f;
    /// <summary>ANIM_ET_JUMP, the event type Jump_Check passes to BG_AnimScriptEvent (push 3 at 0x0083821e).</summary>
    internal const int AnimEtJump = 3;
    /// <summary>EV_JUMP (0x88) and the ladder surface parm 0x15 (Jump_AddSurfaceEvent 0x008380a0).</summary>
    internal const int EvJump = 0x88;
    internal const int JumpLadderSurface = 0x15;
    internal const int JumpWaterSurface = 0x14;
    /// <summary>__real@3a1a33cd (0x00b86258), the Jump_GetSlowdownFriction lerp scale (about 1/1700).</summary>
    static readonly float SlowdownLerpScale = BitConverter.Int32BitsToSingle(0x3a1a33cd);

    // Jump_Check (server 0x00838140; bg_jump.obj source.cpp:65).
    internal static bool Check(T6Pmove pm, T6Pml pml, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        uint pmFlags = ps.PmFlags;
        if ((pmFlags & T6PmFlags.JumpBlock) != 0 || pm.Cmd.ServerTime - ps.JumpTime < 500 ||
            (pmFlags & T6PmFlags.WeaponFrozen) != 0 || (pmFlags & T6PmFlags.Mantle) != 0 || ps.PmType >= 10)
            return false;
        if (T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel) != 0 && ps.GroundEntityNum != 0x3ff)
            return false;
        uint buttons = pm.Cmd.ButtonBits0;
        if (((buttons >> 0x15) & 1) == 0)
            return false;
        if (((pm.Oldcmd.ButtonBits0 >> 0x15) & 1) != 0)
        {
            // 0x008381a7: a held +jump is consumed so a later edge is needed.
            pm.Cmd.ButtonBits0 = buttons & 0xffdfffff;
            return false;
        }
        if ((pml.GroundTrace.Sflags & 2) != 0)
            return false;
        if (ps.GroundEntityNum != 0x3ff && !hooks.IsEntWalkable(pm, ps.GroundEntityNum))
            return false;
        Start(pm, pml, JumpHeight);
        AddSurfaceEvent(ps, pml);
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
            PushOffLadder(ps, pml, pm.Dvars);
        hooks.AnimScriptEvent(pm, pml, AnimEtJump, 0, 1);
        return true;
    }

    // Jump_Start (server 0x00837d80; source_part79.cpp:783).
    internal static void Start(T6Pmove pm, T6Pml pml, float height)
    {
        T6PlayerState ps = pm.Ps;
        // 0x00837d81..0x00837da5: (float)gravity * (height * 2.0).
        float speedSquared = (float)ps.Gravity * (height * 2.0f);
        if ((ps.PmFlags & T6PmFlags.Jumped) != 0 && ps.PmTime <= 0x708)
            speedSquared /= GetSlowdownFriction(ps, pm.Dvars);
        pml.GroundPlane = 0;
        pml.AlmostGroundPlane = 0;
        pml.Walking = 0;
        ps.GroundEntityNum = 0x3ff;
        ps.JumpTime = pm.Cmd.ServerTime;
        ps.JumpOriginZ = ps.Origin.Z;
        ps.Velocity.Z = MathF.Sqrt(speedSquared);
        ps.PmFlags = (ps.PmFlags & 0xfffffe7f) | T6PmFlags.Jumped;
        ps.PmTime = 0;
        ps.SprintState.SprintButtonUpRequired = 0;
        // 0x00837e65..0x00837e86: aimSpreadScale += jump_spreadAdd, clamped to __real@437f0000 = 255.
        ps.AimSpreadScale += pm.Dvars.JumpSpreadAdd;
        if (ps.AimSpreadScale > 255.0f)
            ps.AimSpreadScale = 255.0f;
    }

    // Jump_ApplySlowdown (server 0x00837bc0; bg_jump.obj source.cpp:11). PM_WalkMove calls it while
    // pm_flags 0x4000 (jumped) is set.
    internal static void ApplySlowdown(T6PlayerState ps, T6MovementDvars dvars)
    {
        float scale = 1.0f;
        if (ps.PmTime > 0x708)
        {
            ps.PmFlags &= 0xffffbfff;
            ps.JumpOriginZ = 0.0f;
            scale = 0.65f; // __real@3f266666
        }
        else if (ps.PmTime == 0)
        {
            // 0x00837bf8: jumpOriginZ + 18.0 (0x00ad3e5c) against origin.z.
            if (ps.JumpOriginZ + 18.0f > ps.Origin.Z)
            {
                scale = 0.65f;
                ps.PmTime = 0x708;
            }
            else
            {
                scale = 0.5f; // 0x00ad1a6c
                ps.PmTime = 0x4b0;
            }
        }
        if (dvars.JumpSlowdownEnable)
        {
            ps.Velocity.X *= scale;
            ps.Velocity.Y *= scale;
            ps.Velocity.Z *= scale;
        }
    }

    // Jump_GetSlowdownFriction (server 0x00837c90, which the map also names Jump_GetLandFactor). PM_Friction
    // multiplies its control speed by it and Jump_Start divides the launch speed by it.
    internal static float GetSlowdownFriction(T6PlayerState ps, T6MovementDvars dvars)
    {
        if (!dvars.JumpSlowdownEnable)
            return 1.0f;
        if (ps.PmTime >= 0x6a4)
            return 2.5f; // 0x00ea296c
        return (float)ps.PmTime * 1.5f * SlowdownLerpScale + 1.0f;
    }

    // Jump_ClampVelocity (server 0x00837d00; bg_jump.obj source.cpp:106). Called by PM_StepSlideMove
    // (lane G) while the jumped flag is set; origin is the pre-move origin.
    internal static void ClampVelocity(T6PlayerState ps, Vector3 origin)
    {
        if (!(ps.Origin.Z - origin.Z > 0.0f))
            return;
        float remaining = ps.JumpOriginZ + JumpHeight - ps.Origin.Z;
        if (remaining < 0.1f) // 0x00ab63ac
        {
            ps.Velocity.Z = 0.0f;
            return;
        }
        // 0x00837d3e..0x00837d75: sqrtf((float)gravity * (remaining * 2)) stays on the x87 stack for the
        // compare (53-bit precision control) and is stored to float only when it wins.
        double speed = Math.Sqrt((double)((float)ps.Gravity * (remaining * 2.0f)));
        if (ps.Velocity.Z > speed)
            ps.Velocity.Z = (float)speed;
    }

    // Jump_GetStepHeight (server 0x00837b20; bg_jump.obj source.cpp:131). Called by PM_StepSlideMove (lane G).
    internal static bool GetStepHeight(T6PlayerState ps, Vector3 origin, T6MovementDvars dvars, out float stepSize)
    {
        float apex = ps.JumpOriginZ + JumpHeight;
        if (!(apex > origin.Z))
        {
            stepSize = 0;
            return false;
        }
        stepSize = dvars.JumpStepSize;
        if (origin.Z + stepSize > apex)
            stepSize = apex - origin.Z;
        return true;
    }

    // Jump_AddSurfaceEvent (server 0x008380a0; source_part79.cpp:644).
    internal static void AddSurfaceEvent(T6PlayerState ps, T6Pml pml)
    {
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
        {
            T6PmoveEvents.AddPredictableEvent(ps, EvJump, JumpLadderSurface);
            return;
        }
        uint sflags = pml.GroundTrace.Sflags;
        if ((sflags & 0x2000) != 0)
            return;
        int surface = (int)((sflags >> 0x14) & 0x3f);
        if (ps.Waterlevel != 0)
            surface = JumpWaterSurface;
        else if (surface == 0)
            return;
        T6PmoveEvents.AddPredictableEvent(ps, EvJump, surface);
    }

    // Jump_PushOffLadder (server 0x00837ea0; source_part79.cpp:720).
    internal static void PushOffLadder(T6PlayerState ps, T6Pml pml, T6MovementDvars dvars)
    {
        ps.Velocity.Z *= 0.75f; // 0x00abcc84
        float fx = pml.Forward.X, fy = pml.Forward.Y;
        float length = MathF.Sqrt(fy * fy + fx * fx);
        float inverse = 1.0f / (0.0f <= -length ? 1.0f : length);
        Vector3 ladder = ps.VLadderVec;
        float facing = ladder.X * fx + ladder.Y * fy + pml.Forward.Z * ladder.Z;
        float dirX = fx * inverse, dirY = fy * inverse, dirZ = inverse * 0.0f;
        if (facing < 0.0f)
        {
            // 0x00837f7a..0x00838023: reflect the flattened view direction off the ladder plane.
            float reflect = (ladder.X * dirX + ladder.Y * dirY + ladder.Z * dirZ) * -2.0f;
            float nx = ladder.X * reflect + dirX;
            float ny = ladder.Y * reflect + dirY;
            float nz = ladder.Z * reflect + dirZ;
            float reflectedLength = MathF.Sqrt(ny * ny + nx * nx + nz * nz);
            float reflectedInverse = 1.0f / (0.0f <= -reflectedLength ? 1.0f : reflectedLength);
            dirX = nx * reflectedInverse;
            dirY = ny * reflectedInverse;
        }
        ps.Velocity.X = dirX * dvars.JumpLadderPushVel;
        ps.Velocity.Y = dirY * dvars.JumpLadderPushVel;
        ps.PmFlags &= 0xfffffff7;
    }
}

/// <summary>The playerState predictable-event ring the BG helpers write (BG_AddPredictableEventToPlayerstate).</summary>
internal static class T6PmoveEvents
{
    internal static void AddPredictableEvent(T6PlayerState ps, int eventType, int parm)
    {
        int slot = ps.PredictableEventSequence & 3;
        ps.PredictableEvents[slot] = eventType;
        ps.PredictableEventParms[slot] = parm;
        ps.PredictableEventSequence = (ps.PredictableEventSequence + 1) & 0xff;
    }
}
