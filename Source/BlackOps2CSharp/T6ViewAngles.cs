using System.Numerics;

namespace T6.Game;

/// <summary>
/// PM_UpdateViewAngles (bg_pmove, server 0x0084efd0) and its subroutines: the playerState's view angles from the usercmd's
/// angles (plus delta_angles), their pitch / yaw clamps, the prone body-turn limits, the lean and the prone slope pitch.
/// Everything reads the usercmd and the playerState (and traces through the pmove environment); the client's look input
/// reaches it only as usercmd angles, so the server's Pmove and the client's prediction run the same code.
///
/// Each routine is transcribed from the retail disassembly (addresses in the banners); the recovered decompile loses x87
/// values and several constants, so every constant here is the value read from the server image.
/// </summary>
internal static class T6ViewAngles
{
    // __real@3b23d70a, 3b6a0ea1, 3b3b3ee7 (PM_UpdateLean's per-millisecond rates).
    static readonly float VehicleLeanRate = BitConverter.Int32BitsToSingle(0x3b23d70a);
    static readonly float LeanReturnRate = BitConverter.Int32BitsToSingle(0x3b6a0ea1);
    static readonly float LeanRate = BitConverter.Int32BitsToSingle(0x3b3b3ee7);
    // 0.8 (0x00abb4c0), the lean trace's pull-in.
    const float LeanTraceBias = 0.800000011920929f;
    const float LeanBoxHalf = 8f;                       // 0x00ad15a0 (and -8 at 0x00b8656c)
    const int LeanTraceMask = 0x3818813;
    const float ProneYawCapMargin = 5f;                 // originCorrection 0x00ad3ca8
    const float ProneTurnRate = 55f;                    // 0x00ab7460, degrees per second of a body turn
    const float ProneStep = 1f;
    const float PronePitchHalfRange = 45f;              // 0x00aba830
    const float PronePitchRate = 70f;                   // playerMaxs.z 0x00ab6c64 reused as degrees per second
    const float ProneYawBlockedDamp = 0.98f;            // __real@3f7ae148
    const float PronePitchSlopeEps = 0.125f;            // PT_AC_EPS 0x00ab6c2c

    /// <summary>
    /// PM_UpdateViewAngles(localClientNum, ps, msec, cmd, handler). <paramref name="msec"/> is the slice's
    /// <c>(float)pml.msec</c>.
    /// </summary>
    internal static void Update(T6Pmove pm, float msec, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        T6MovementDvars dvars = pm.Dvars;
        if (ps.PmType == (int)T6PmType.Intermission)
            return;

        bool aliveBranch = ps.PmType < (int)T6PmType.Dead || (ps.EFlags2 & T6EFlags2.Flag28) != 0 || (ps.LinkFlags & 4) != 0;
        if (!aliveBranch)
        {
            // A dead (or linked-dead) player: only the yaw statistic and the lean.
            if (ps.Stats1 == 999)
            {
                float yaw = T6Angles.Normalize360((float)cmd.AnglesYaw * T6Angles.ShortToAngle + ps.DeltaAnglesYaw);
                ps.Stats1 = T6PmoveMath.Cvttss2si(yaw * T6Angles.ShortToAngle);
            }
            UpdateLean(pm, msec, env);
            return;
        }

        float oldViewYaw = ps.ViewanglesYaw;
        Clamp(ps, cmd, dvars);
        LockedEnt(pm);

        bool linkedView = (ps.PmType == (int)T6PmType.NormalLinked && (ps.LinkFlags & 1) == 0) || (ps.LinkFlags & 4) != 0;
        if ((ps.EFlags & T6EFlags.TurretOrVehicle) != 0 || linkedView)
        {
            bool seated = ps.VehiclePos >= 1 && ps.VehiclePos <= 4;
            if ((ps.EFlags & T6EFlags.Vehicle) != 0 && seated)
                UpdateLean(pm, msec, env);
            if (pm.Handler == 1 && seated)
                return;
            RangeLimited(ps);
            return;
        }
        if ((ps.PmFlags & T6PmFlags.Mantle) != 0)
        {
            T6Mantle.CapView(ps, dvars);
            return;
        }
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0 && ps.GroundEntityNum == 0x3ff && dvars.BgLadderYawcap != 0f)
            T6Ladder.UpdateViewAnglesLadderClamp(ps, dvars);
        if ((ps.PmFlags & T6PmFlags.Prone) != 0 && ps.VehicleStateEntity == 0x3ff && !env.ClientNeedsRevive(ps.ClientNum))
            Prone(pm, msec, env, oldViewYaw);
        if (ps.PmType == (int)T6PmType.Spectator)
            return;
        UpdateLean(pm, msec, env);
    }

    // ===== PM_UpdateViewAngles_Clamp (server 0x0084e160) =====
    // viewangles = wrap((cmd.angles * 360/65536 + delta_angles) / 360). The pitch is limited to player_view_pitch_down
    // (positive, looking down) and -player_view_pitch_up; a limit hit moves delta_angles.x so the usercmd angle can keep
    // moving while the player state stays at the limit.
    internal static void Clamp(T6PlayerState ps, T6UserCmd cmd, T6MovementDvars dvars)
    {
        float up = dvars.PlayerViewPitchUp, down = dvars.PlayerViewPitchDown;
        ps.ViewanglesPitch = ClampAxis(ps, cmd.AnglesPitch, ps.DeltaAnglesPitch, true, up, down, out float deltaPitch);
        ps.DeltaAnglesPitch = deltaPitch;
        ps.ViewanglesYaw = ClampAxis(ps, cmd.AnglesYaw, ps.DeltaAnglesYaw, false, up, down, out float deltaYaw);
        ps.DeltaAnglesYaw = deltaYaw;
    }

    static float ClampAxis(T6PlayerState ps, int commandAngle, float delta, bool pitch, float up, float down,
        out float deltaOut)
    {
        float angle = (float)commandAngle * T6Angles.ShortToAngle;
        float v = T6Angles.WrapSignedTurns((angle + delta) * T6Angles.Inv360);
        deltaOut = delta;
        if (pitch)
        {
            float limit = 0f;
            bool hit = false;
            if (v > down)
            {
                limit = down;
                hit = true;
            }
            else if (-up > v)
            {
                limit = -up;
                hit = true;
            }
            if (hit)
            {
                deltaOut = limit - angle;
                v = limit;
            }
        }
        return T6Angles.WrapSignedTurns(v * T6Angles.Inv360);
    }

    // ===== PM_UpdateViewLockedEnt (server 0x0084e020) =====
    // player_viewLockEnt (default 0) pins the view to an entity's origin. Entity positions are the server game's (G5/G6),
    // so a nonzero dvar is a loud trap rather than a guess.
    static void LockedEnt(T6Pmove pm)
    {
        if (pm.Dvars.PlayerViewLockEnt != 0)
            throw new NotSupportedException(
                $"PM_UpdateViewLockedEnt: player_viewLockEnt {pm.Dvars.PlayerViewLockEnt} needs the entity origin (not ported)");
    }

    // ===== PM_UpdateViewAngles_RangeLimited (server 0x0084e2f0) =====
    // A turret, vehicle or linked player's view stays within viewAngleClampRange of viewAngleClampBase.
    internal static void RangeLimited(T6PlayerState ps)
    {
        float pitch = ps.ViewanglesPitch, yaw = ps.ViewanglesYaw;
        float dp = ps.DeltaAnglesPitch, dy = ps.DeltaAnglesYaw;
        RangeLimitedAxis(ref pitch, ps.ViewAngleClampBase.X, ps.ViewAngleClampRange.X, ref dp);
        RangeLimitedAxis(ref yaw, ps.ViewAngleClampBase.Y, ps.ViewAngleClampRange.Y, ref dy);
        ps.ViewanglesPitch = pitch;
        ps.ViewanglesYaw = yaw;
        ps.DeltaAnglesPitch = dp;
        ps.DeltaAnglesYaw = dy;
    }

    static void RangeLimitedAxis(ref float view, float clampBase, float range, ref float delta)
    {
        if (!(range < 180f))
            return;
        float d = T6Angles.AngleSubtractFloat(clampBase, view);
        if (!(d > range) && !(-range > d))
            return;
        d = d > range ? d - range : d + range;
        delta += d;
        view = d > 0f ? T6Angles.Normalize360(clampBase - range) : T6Angles.Normalize360(clampBase + range);
    }

    // ===== PM_UpdateViewAngles_Prone (server 0x0084e970) =====
    // The body of a prone player turns at 55 degrees per second behind the view: the view may lead it by bg_prone_yawcap,
    // and every body direction is first checked with BG_CheckProneTurned. A blocked turn pushes the view back and sets the
    // prone-blocked flag (through ProneYawClamp).
    static void Prone(T6Pmove pm, float msec, IT6MoveEnvironment env, float oldViewYaw)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        float cap = pm.Dvars.BgProneYawcap;
        float newViewYaw = ps.ViewanglesYaw;
        float proneDirection = ps.ProneDirection;
        float delta = T6Angles.WrapSignedTurns((proneDirection - newViewYaw) * T6Angles.Inv360);
        bool blocked = false;
        float capMargin = cap - ProneYawCapMargin;
        bool over = delta > capMargin || -capMargin > delta;
        bool moving = (cmd.Forwardmove != 0 || cmd.Rightmove != 0) && delta != 0f;

        if (over || moving)
        {
            float turnAmount = (float)((double)msec * ProneTurnRate * (double)T6PmoveSingle.DeltaMin);
            float candidate = turnAmount <= MathF.Abs(delta)
                ? (delta > 0f ? proneDirection - turnAmount : proneDirection + turnAmount)
                : newViewYaw;
            bool canRetry = true;
            while (!T6BgCheckProne.CheckProneTurned(pm, env, candidate))
            {
                if (!canRetry)
                    goto L_ed07;
                float back = T6Angles.WrapSignedTurns((ps.ProneDirection - candidate) * T6Angles.Inv360);
                float step;
                if (!(MathF.Abs(back) > 1f))
                {
                    canRetry = false;
                    blocked = true;
                    step = back;
                }
                else
                {
                    canRetry = true;
                    step = back > 0f ? ProneStep : -ProneStep;
                }
                candidate = T6Angles.Wrap360OfTurns((candidate + step) * T6Angles.Inv360);
            }
            if (T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(ps.Origin, ps.ViewanglesYaw, true,
                    ps.GroundEntityNum != 0x3ff, true, T6BgCheckProne.BodyLengthTurning), false) &&
                T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(ps.Origin, candidate, true,
                    ps.GroundEntityNum != 0x3ff, true, T6BgCheckProne.BodyLengthTurning), false))
                ps.ProneDirection = candidate;
            else
                blocked = true;
        }

    L_ed07:
        {
            float direction = ps.ProneDirection;
            delta = T6Angles.WrapSignedTurns((direction - ps.ViewanglesYaw) * T6Angles.Inv360);
            if (delta != 0f)
            {
                bool canRetry = true;
                float candidate = direction;
                while (true)
                {
                    bool bodyOk = T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(ps.Origin, candidate, true,
                        ps.GroundEntityNum != 0x3ff, true, T6BgCheckProne.BodyLengthTurning), false);
                    if (bodyOk && T6BgCheckProne.CheckProneTurned(pm, env, candidate))
                    {
                        ps.ProneDirection = candidate;
                        break;
                    }
                    if (!canRetry)
                        break;
                    float step;
                    if (!(MathF.Abs(delta) > 1f))
                    {
                        canRetry = false;
                        step = delta;
                    }
                    else
                    {
                        canRetry = true;
                        step = delta > 0f ? ProneStep : -ProneStep;
                    }
                    ps.DeltaAnglesYaw += step;
                    blocked = true;
                    float yaw = T6Angles.Wrap360OfTurns((ps.ViewanglesYaw + step) * T6Angles.Inv360);
                    ps.ViewanglesYaw = yaw;
                    delta = T6Angles.WrapSignedTurns((ps.ProneDirection - yaw) * T6Angles.Inv360);
                    if (!bodyOk)
                        candidate = T6Angles.Wrap360OfTurns((candidate + delta) * T6Angles.Inv360);
                }
            }
        }
        // The slice's remaining turn: the view yaw against the (possibly moved) body direction.
        ProneYawClamp(ps, delta, blocked, oldViewYaw, newViewYaw, pm.Dvars);
        PronePitchClamp(ps);
    }

    // ===== PM_UpdateViewAngles_ProneYawClamp (server 0x0084e640) =====
    internal static void ProneYawClamp(T6PlayerState ps, float delta, bool proneBlocked, float oldViewYaw, float newViewYaw,
        T6MovementDvars dvars)
    {
        float cap = dvars.BgProneYawcap;
        if (delta > cap || -cap > delta)
        {
            float over = delta > cap ? delta - cap : cap + delta;
            ps.DeltaAnglesYaw += over;
            float baseYaw = over > 0f ? ps.ProneDirection - cap : ps.ProneDirection + cap;
            ps.ViewanglesYaw = T6Angles.Wrap360OfTurns(baseYaw * T6Angles.Inv360);
        }
        if (!proneBlocked)
            return;
        ps.PmFlags |= T6PmFlags.ProneBlocked;
        if (ps.PmType != (int)T6PmType.LastStand)
            T6PmoveEvents.AddPredictableEvent(ps, 0xea, 3);
        float yaw = ps.ViewanglesYaw;
        float back = T6Angles.WrapSignedTurns((oldViewYaw - yaw) * T6Angles.Inv360);
        if (!(MathF.Abs(back) <= 1f))
            return;
        // x87: the unrounded wrapped turn toward the new yaw times the stored (float) wrap of the old.
        float t = (newViewYaw - yaw) * T6Angles.Inv360;
        double toward = T6Angles.SignedWrapDegrees(t) * (double)back;
        if (!(toward > 0.0))
            return;
        float damped = back * ProneYawBlockedDamp;
        ps.ViewanglesYaw = T6Angles.Normalize360(yaw + damped);
        ps.DeltaAnglesYaw += damped;
    }

    // ===== PM_UpdateViewAngles_PronePitchClamp (server 0x0084e880) =====
    // The view pitch stays within 45 degrees of the body's torso pitch.
    internal static void PronePitchClamp(T6PlayerState ps)
    {
        double exact = T6Angles.AngleSubtract(ps.ProneTorsoPitch, ps.ViewanglesPitch);   // both images call AngleSubtract
        float x = (float)exact;
        float adjust;
        if (exact > PronePitchHalfRange)
            adjust = x - PronePitchHalfRange;
        else if (-PronePitchHalfRange > x)
            adjust = x + PronePitchHalfRange;
        else
            return;
        ps.DeltaAnglesPitch += adjust;
        if (T6Arithmetic.IsClient)
        {
            // t6mp 0x009430d0: the limit is the torso pitch -+ 45 degrees in both directions (no slope epsilon).
            float limit = adjust > 0f ? ps.ProneTorsoPitch - PronePitchHalfRange : ps.ProneTorsoPitch + PronePitchHalfRange;
            ps.ViewanglesPitch = T6Angles.WrapSignedTurns(limit * T6Angles.Inv360);
            return;
        }
        float t = adjust > 0f
            ? (ps.ProneTorsoPitch - PronePitchHalfRange) * T6Angles.Inv360
            : ps.ProneTorsoPitch * T6Angles.Inv360 + PronePitchSlopeEps;
        ps.ViewanglesPitch = T6Angles.WrapSignedTurns(t);
    }

    // ===== PM_UpdateLean (server 0x0084dad0) =====
    // The lean (-1..1) follows the lean buttons: toward the signed limit while a lean button is held, back to zero
    // otherwise. A vehicle seat steers it with the crouch button instead. A leaning body is limited by a trace from the
    // eye toward the lean offset, so a wall stops the lean.
    internal static void UpdateLean(T6Pmove pm, float msec, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        int lean = 0;
        if (ps.Weaponstate != 0x2c)
        {
            uint buttons = cmd.ButtonBits0;
            bool negative = (buttons & T6ButtonBits.LeanNegative) != 0, positive = (buttons & T6ButtonBits.LeanPositive) != 0;
            if ((negative || positive) && (ps.OtherFlags & 0x400) == 0 && (ps.PmFlags & 0x800) == 0 &&
                ps.PmType < (int)T6PmType.Dead && (ps.GroundEntityNum != 0x3ff || ps.PmType == (int)T6PmType.NormalLinked))
            {
                if (negative)
                    lean = -1;
                if (positive)
                    ++lean;
            }
        }

        if ((ps.EFlags & T6EFlags.TurretOrVehicle) != 0)
        {
            lean = 0;
            if ((ps.EFlags & T6EFlags.Vehicle) != 0 && ps.VehiclePos >= 1 && ps.VehiclePos <= 4 &&
                ps.VehicleType != 6)
            {
                float step = msec * VehicleLeanRate;
                ps.Leanf = (cmd.ButtonBits0 & T6ButtonBits.Crouch) != 0 ? step + ps.Leanf : ps.Leanf - step;
                ps.Leanf = FClamp(ps.Leanf, 0f, 1f);
                return;
            }
        }

        // The lean limit by stance: a quarter while prone (or in last stand out of water), otherwise a half.
        float limit = 0.5f;
        int target = ps.ViewHeightTarget;
        if (target == 0x16)
        {
            if (ps.Waterlevel == 0)
                limit = 0.25f;
        }
        else if (target == T6Prone.ProneViewHeight)
            limit = 0.25f;

        float leanf = ps.Leanf;
        if (lean == 0)
        {
            if (leanf > 0f)
            {
                leanf -= msec * LeanReturnRate * limit;
                if (0f > leanf)
                    leanf = 0f;
            }
            else if (0f > leanf)
            {
                leanf = msec * LeanReturnRate * limit + leanf;
                if (leanf > 0f)
                    leanf = 0f;
            }
        }
        else if (lean > 0)
        {
            if (limit > leanf)
                leanf = msec * LeanRate * limit + leanf;
            if (leanf > limit)
                leanf = limit;
        }
        else
        {
            float negLimit = -limit;
            if (leanf > negLimit)
                leanf -= msec * LeanRate * limit;
            if (negLimit > leanf)
                leanf = negLimit;
        }
        ps.Leanf = leanf;
        if (leanf == 0f)
            return;

        float sign = leanf < 0f || float.IsNaN(leanf) ? -1f : 1f;
        float eyeZ = ps.ViewHeightCurrent + ps.Origin.Z;
        Vector3 start = new(ps.Origin.X, ps.Origin.Y, eyeZ);
        Vector3 end = start;
        T6Angles.AddLeanToPosition(ref end, ps.ViewanglesYaw, sign);
        T6Trace trace = env.HandlerTrace(start, new(-LeanBoxHalf), new(LeanBoxHalf), end, ps.ClientNum, LeanTraceMask);
        float fraction = trace.Fraction;
        if (1f > fraction)
            fraction -= LeanTraceBias;
        float room;
        if (0f < fraction)
            room = (float)(1.0 - Math.Sqrt((double)(1f - fraction)));
        else
            room = 0f;
        if (MathF.Abs(ps.Leanf) > room)
            ps.Leanf = (ps.Leanf >= 0f ? 1f : -1f) * room;
    }

    // I_fclamp (server 0x00401040): min wins over max wins over the value, with the comparisons as the retail code orders them.
    static float FClamp(float value, float min, float max)
    {
        float m = value - max >= 0f ? max : value;
        return min - value >= 0f ? min : m;
    }

    // ===== PM_UpdatePronePitch (server 0x0084f1e0) =====
    // For a prone player: re-validate the body on the ground it is over (BG_CheckProne with the standing-still length)
    // and chase the ground slope's pitch for the body and the torso at 70 degrees per second.
    internal static void UpdatePronePitch(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Prone) == 0)
            return;
        bool forceCrouchEvent = false;
        if (ps.GroundEntityNum == 0x3ff)
        {
            if (ps.ViewHeightTarget != 0x16)
            {
                bool walkable = pml.GroundPlane != 0 ? pml.GroundTrace.Walkable : true;
                bool ok = T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(ps.Origin, ps.ProneDirection, true, false,
                    walkable, T6BgCheckProne.BodyLengthStationary), true);
                if (!ok || ps.Waterlevel >= 2)
                {
                    T6PmoveEvents.AddPredictableEvent(ps, 9, 0);
                    ps.PmFlags |= T6PmFlags.ProneBlocked;
                }
            }
            else
                forceCrouchEvent = true;
        }
        else if (pml.GroundPlane != 0 && !pml.GroundTrace.Walkable)
            forceCrouchEvent = true;
        else if (ps.ViewHeightTarget == 0x16 && (MathF.Abs(ps.FTorsoPitch) > 50f || MathF.Abs(ps.FWaistPitch) > 50f))
            forceCrouchEvent = true;
        if (forceCrouchEvent)
            T6PmoveEvents.AddPredictableEvent(ps, 9, 0);

        float directionTarget = pml.GroundPlane == 0
            ? 0f
            : T6Angles.PitchForYawOnNormal(
                ps.PmType == (int)T6PmType.LastStand ? ps.ViewanglesYaw : ps.ProneDirection, pml.GroundTrace.Normal);
        ps.ProneDirectionPitch = ChasePitch(ps.ProneDirectionPitch, directionTarget, pml.Frametime);
        float torsoTarget = pml.GroundPlane == 0 ? 0f : T6Angles.PitchForYawOnNormal(ps.ViewanglesYaw, pml.GroundTrace.Normal);
        ps.ProneTorsoPitch = ChasePitch(ps.ProneTorsoPitch, torsoTarget, pml.Frametime);
    }

    // The pitch step both prone pitches take: the wrapped difference, limited to frametime * 70 degrees, re-wrapped.
    static float ChasePitch(float current, float target, float frametime)
    {
        // t6mp (0x0047bb23) calls AngleSubtract(target, current) (0x006801b0, whose whole chain is on the x87 stack); the server
        // inlines (target - current) * (1/360) and its own wrap.
        double exact = T6Arithmetic.IsClient
            ? T6Angles.AngleSubtract(target, current)
            : T6Angles.SignedWrapDegrees((target - current) * T6Angles.Inv360);
        float stored = (float)exact;
        if (exact == 0.0)
            return current;
        float limit = (float)((double)frametime * PronePitchRate);
        float next = MathF.Abs(stored) <= limit
            ? current + stored
            : limit * (stored < 0f ? -1f : 1f) + current;
        return T6Angles.WrapSignedTurns(next * T6Angles.Inv360);
    }
}
