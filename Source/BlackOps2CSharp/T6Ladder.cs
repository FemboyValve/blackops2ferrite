using System.Numerics;

namespace T6.Game;

/// <summary>
/// Ladder movement: PM_CheckLadderMove, PM_ClearLadderFlag, PM_LadderMove,
/// and PM_UpdateViewAngles_LadderClamp (Jump_PushOffLadder is lane W's T6Jump.PushOffLadder). A ladder is a surface whose trace
/// sflags carry SURF_LADDER (0x8, infoParms "ladder"). PM_LadderMove's PM_CmdScale return and
/// x87 movementDir tail are taken from the retail bytes (0084fde2, 008502db..00850378),
/// where the recovery dropped them.
/// </summary>
internal static class T6Ladder
{
    internal const uint SurfLadder = 0x8;
    const float WalkingCheckDistance = 8f;   // DCONSTcon_errormessagetime @00ad15a0
    const float AirCheckDistance = 30f;      // gunnerXYradius @00ea2960
    const float HullInset = 6f;              // con_outputTextPad @00ad1920
    const float HullMinZ = 8f;               // DCONSTcon_errormessagetime
    const float ClimbPitchBias = 0.25f;      // DCONSTsnd_pitch_timescale @00aba2b8
    const float ClimbPitchScale = 2.5f;      // MYJAVELINOFFSET_RIGHT @00ea296c
    const float StrafeScale = 0.2f;          // DCONSTshardShatterSizeLimitScale @00ab73c0
    const float LateralFriction = 16f;       // DCONSTcompassObjectiveIconWidthZombie @00ad3e70
    const float PushAway = 50f;              // DCONSTriotshield_placement_maxs @00ab6ae4
    const float Accel = 9f;                  // pm_accelerate @00ab6c78

    // ===== PM_ClearLadderFlag (server 0084f690; source_part99.cpp:158) =====
    internal static void ClearLadderFlag(T6PlayerState ps)
    {
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
            ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
    }

    // ===== PM_CheckLadderMove (server 0084f6b0; source_part99.cpp:13) =====
    internal static void CheckLadderMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if (pml.Walking != 0 || 3 < ps.Waterlevel)
            ps.PmFlags &= 0xffffdfff;
        if (ps.PmTime != 0 && (ps.PmFlags & T6PmFlags.Ladder) == 0 && (ps.PmFlags & 0x180) != 0)
            return;

        float distance = pml.Walking == 0 ? AirCheckDistance : WalkingCheckDistance;
        uint flags = ps.PmFlags;
        bool wasOnLadderInAir;
        Vector3 direction;
        if ((flags & T6PmFlags.Ladder) == 0 || ps.GroundEntityNum != 0x3ff)
        {
            wasOnLadderInAir = false;
            float fx = pml.Forward.X, fy = pml.Forward.Y;
            float inv = T6PmoveShared.InverseLength(fy * fy + fx * fx, out _);
            direction = new(fx * inv, fy * inv, inv * 0f);
        }
        else
        {
            wasOnLadderInAir = true;
            direction = -ps.VLadderVec;
        }

        if (ps.PmType >= 10)
        {
            ps.GroundEntityNum = 0x3ff;
            pml.GroundPlane = 0;
            pml.AlmostGroundPlane = 0;
            pml.Walking = 0;
            if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
            return;
        }

        if ((flags & T6PmFlags.LadderWas) != 0 ||
            T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel) == 1 ||
            pm.Cmd.ServerTime - ps.JumpTime <= 299)
        {
            if ((flags & T6PmFlags.Ladder) != 0)
                ps.PmFlags = flags & 0xfffffff7 | T6PmFlags.LadderWas;
            return;
        }
        if (0x1d < ps.Weaponstate && ps.Weaponstate < 0x23)
        {
            ClearLadderFlag(ps);
            return;
        }

        Vector3 maxs = new(pm.Maxs.X - HullInset, pm.Maxs.Y - HullInset, pm.Maxs.Z);
        Vector3 mins = new(pm.Mins.X + HullInset, pm.Mins.Y + HullInset, HullMinZ);
        if (maxs.Z < HullMinZ)
            maxs.Z = HullMinZ;
        Vector3 start = ps.Origin;
        Vector3 end = new(direction.X * distance + start.X, direction.Y * distance + start.Y,
            direction.Z * distance + start.Z);
        T6Trace trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, pm.Tracemask);
        if (trace.Fraction < 1f && (trace.Sflags & SurfLadder) != 0 &&
            (pml.Walking == 0 || 0 < pm.Cmd.Forwardmove))
        {
            uint current = ps.PmFlags;
            if ((current & T6PmFlags.Ladder) != 0)
            {
                if (trace.HitType == T6TraceHitType.Entity)
                    ps.MoverEntityNum = trace.HitId;
                ps.PmFlags = current | T6PmFlags.Ladder;
                return;
            }
            ps.VLadderVec = trace.Normal;
            end = new(-ps.VLadderVec.X * distance + start.X, -ps.VLadderVec.Y * distance + start.Y,
                -ps.VLadderVec.Z * distance + start.Z);
            trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, pm.Tracemask);
            if (trace.Fraction < 1f && (trace.Sflags & SurfLadder) != 0)
            {
                if (trace.HitType == T6TraceHitType.Entity)
                    ps.MoverEntityNum = trace.HitId;
                ps.PmFlags |= T6PmFlags.Ladder;
                return;
            }
        }
        ClearLadderFlag(ps);
        if (wasOnLadderInAir)
            env.AnimScriptEvent(pm, pml, 3, 0, 1); // ANIM_ET_JUMP, isContinue 0, force 1 (0x0084fad7)
    }

    // ===== PM_LadderMove (server 0084faf0; source_part99.cpp:2651) =====
    internal static void LadderMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = env.Dvars;
        ps.MoverTimestamp = pm.Cmd.ServerTime;
        if (env.JumpCheck(pm, pml))
        {
            env.AirMove(pm, pml);
            return;
        }

        float climb;
        if (dvars.IsConsolePlatform)
            climb = 1f;
        else
        {
            climb = (pml.Forward.Z + ClimbPitchBias) * ClimbPitchScale;
            if (1f < climb)
                climb = 1f;
            else if (climb < -1f)
                climb = -1f;
        }

        // pml.forward flattened and normalised.
        pml.Forward.Z = 0f;
        float inv = T6PmoveShared.InverseLength(pml.Forward.X * pml.Forward.X +
            pml.Forward.Y * pml.Forward.Y, out _);
        pml.Forward = new(pml.Forward.X * inv, pml.Forward.Y * inv, pml.Forward.Z * inv);

        if (dvars.IsConsolePlatform)
        {
            pml.Right = new(ps.VLadderVec.Y, -ps.VLadderVec.X, 0f);
            float rinv = T6PmoveShared.InverseLength(pml.Right.X * pml.Right.X +
                pml.Right.Y * pml.Right.Y + pml.Right.Z * pml.Right.Z, out _);
            pml.Right = new(-(pml.Right.X * rinv), -(pml.Right.Y * rinv), -(pml.Right.Z * rinv));
        }
        else
        {
            pml.Right.Z = 0f;
            float rinv = T6PmoveShared.InverseLength(pml.Right.X * pml.Right.X +
                pml.Right.Y * pml.Right.Y + pml.Right.Z * pml.Right.Z, out _);
            float rx = pml.Right.X * rinv, rz = pml.Right.Z * rinv, ry = pml.Right.Y * rinv;
            Vector3 ladder = ps.VLadderVec;
            float along = -(ry * ladder.Y + ladder.X * rx + rz * ladder.Z);
            pml.Right = new(ladder.X * along + rx, ladder.Y * along + ry, ladder.Z * along + rz);
        }

        float scale = T6PmoveShared.CmdScale(ps, pm.Cmd, dvars);
        if (((ps.Perks0 >> 0x11) & 1) != 0 || env.ViewmodelWeaponHasPerk(ps, 0x11))
            climb = dvars.PerkFastLadderClimbMultiplier * climb;

        float wishX = 0f, wishY = 0f, wishZ = 0f;
        sbyte forward = pm.Cmd.Forwardmove;
        if (forward != 0)
            wishZ = climb * 0.5f * scale * (float)forward;
        sbyte right = pm.Cmd.Rightmove;
        if (right != 0)
        {
            float strafe = scale * StrafeScale * (float)right;
            if (!dvars.IsConsolePlatform)
                wishZ = pml.Right.Z * strafe + wishZ;
            wishY = pml.Right.Y * strafe;
            wishX = pml.Right.X * strafe;
        }
        float winv = T6PmoveShared.InverseLength(wishY * wishY + wishX * wishX + wishZ * wishZ,
            out float wishspeed);
        Vector3 wishdir = new(wishX * winv, wishY * winv, wishZ * winv);
        T6PmoveShared.Accelerate(ps, pml, wishdir, wishspeed, Accel, dvars);

        if (pm.Cmd.Forwardmove == 0)
        {
            // ps->gravity is an int in retail (cvtdq2ps at 00850000).
            float gravity = (float)(int)ps.Gravity * pml.Frametime;
            if (ps.Velocity.Z > 0f)
            {
                ps.Velocity.Z -= gravity;
                if (0f > ps.Velocity.Z)
                    ps.Velocity.Z = 0f;
            }
            else
            {
                ps.Velocity.Z = gravity + ps.Velocity.Z;
                if (ps.Velocity.Z > 0f)
                    ps.Velocity.Z = 0f;
            }
        }

        if (pm.Cmd.Rightmove == 0)
        {
            float lx = pml.Right.X, ly = pml.Right.Y;
            float linv = T6PmoveShared.InverseLength(ly * ly + lx * lx, out _);
            lx *= linv;
            ly *= linv;
            float vx = ps.Velocity.X;
            float lateral = vx * lx + ps.Velocity.Y * ly;
            if (lateral != 0f)
            {
                ps.Velocity.X = lx * -lateral + vx;
                ps.Velocity.Y = ly * -lateral + ps.Velocity.Y;
                float drop = pml.Frametime * lateral * LateralFriction;
                if (MathF.Abs(drop) < MathF.Abs(lateral))
                {
                    if (!(1f <= MathF.Abs(drop)))
                        drop = drop >= 0f ? 1f : -1f;
                    ps.Velocity.X = lx * (lateral - drop) + ps.Velocity.X;
                    ps.Velocity.Y = ly * (lateral - drop) + ps.Velocity.Y;
                }
            }
        }

        if (pml.Walking == 0)
        {
            Vector3 ladder = ps.VLadderVec;
            float into = -(ps.Velocity.X * ladder.X + ps.Velocity.Y * ladder.Y);
            ps.Velocity.X = ladder.X * into + ps.Velocity.X;
            ps.Velocity.Y = into * ladder.Y + ps.Velocity.Y;
            if ((ps.Velocity.X != 0f || ps.Velocity.Y != 0f || ps.Velocity.Z != 0f) &&
                !(ps.Velocity.Z * ps.Velocity.Z < ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y))
            {
                ps.Velocity.X -= ladder.X * PushAway;
                ps.Velocity.Y -= ladder.Y * PushAway;
            }
        }

        env.StepSlideMove(pm, pml, 0);

        // 0085029d..00850378: movementDir from the ladder facing, x87 AngleNormalize180, +-75.
        float ladderYaw = T6PmoveShared.VecToYaw(ps.VLadderVec.Y, ps.VLadderVec.X);
        int dir = T6PmoveShared.Ftol(T6PmoveShared.AngleSubtractX87(ladderYaw + 180f, ps.ViewanglesYaw));
        ps.MovementDir = T6PmoveShared.ClampMovementDir(dir, 0x4b);
    }

    // ===== PM_UpdateViewAngles_LadderClamp (server 0084e480; source_part100.cpp:1352) =====
    // PM_UpdateViewAngles calls it when (pm_flags & 8) && groundEntityNum == 0x3ff && bg_ladder_yawcap != 0,
    // after the mantle cap (bg_pmove:1027-1034).
    internal static void UpdateViewAnglesLadderClamp(T6PlayerState ps, T6MovementDvars dvars)
    {
        float cap = dvars.BgLadderYawcap;
        float yaw = T6PmoveShared.VecToYaw(ps.VLadderVec.Y, ps.VLadderVec.X) + 180f;
        if (T6Arithmetic.IsClient)
        {
            // t6mp 0x00942e90: AngleSubtract's x87 value is compared with the cap unrounded; everything after works on its float copy.
            double exact = T6Angles.AngleSubtract(yaw, ps.ViewanglesYaw);
            float d = (float)exact;
            float adjust;
            if (exact > cap)
                adjust = d - cap;
            else if (-cap > d)
                adjust = d > cap ? d - cap : d + cap;
            else
                return;
            ps.DeltaAnglesYaw += adjust;
            yaw = adjust <= 0f ? yaw + cap : yaw - cap;
            ps.ViewanglesYaw = T6Angles.Normalize360(yaw);
            return;
        }
        // Server 0084e575..0084e5bb: the wrapped difference is stored (fst) and ALSO compared with the cap while still
        // unrounded on the x87 stack (fcompi / ja); the lower bound and the adjustment use the stored float.
        float turns = (yaw - ps.ViewanglesYaw) * T6PmoveShared.Inv360;
        double exactDelta = T6Angles.SignedWrapDegrees(turns);
        float delta = (float)exactDelta;
        if (exactDelta > cap)
            delta -= cap;
        else if (-cap > delta)
            delta = delta > cap ? delta - cap : delta + cap;
        else
            return;
        ps.DeltaAnglesYaw += delta;
        yaw = delta <= 0f ? yaw + cap : yaw - cap;
        float t = yaw * T6PmoveShared.Inv360;
        float view = T6Angles.WrapUnsignedTurns(t);
        float wrapped = view - 360f;
        ps.ViewanglesYaw = wrapped < 0f ? view : wrapped;
    }
}
