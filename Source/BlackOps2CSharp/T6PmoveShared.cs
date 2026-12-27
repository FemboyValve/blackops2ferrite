using System.Numerics;

namespace T6.Game;

/// <summary>
/// The single home of PM_CmdScale, PM_Accelerate (both branches), PM_Friction and PM_SetMovementDir,
/// shared by the walk/air (lane W) and ladder/swim (lane M) paths.
/// Constants are the server image values (DCONSTcg_hudSplitscreenCompassScale @00ad3b7c = 1.0,
/// DCONSThud_flash_period_offhand @00ad1a6c = 0.5, ACTOR_MAX_PRONE_YAW_RATE @00abb4cc = 360).
/// </summary>
internal static class T6PmoveShared
{
    // ===== PM_MeleeChargeUpdate (server 0x00850a80) =====
    internal static void MeleeChargeUpdate(T6Pmove pm, T6Pml pml, IT6PmoveWorld world, T6WeaponDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if (!IsValidMeleeCharge(pm))
        {
            MeleeChargeClear(ps, dvars);
            return;
        }
        world.MeleeChargeRewind(pm);
        try
        {
        if (ps.MeleeChargeTime == 0)
        {
            float yaw = 0f;
            if (world.GetEntityOriginAngles(pm.LocalClientNum, ps.MeleeChargeEnt, out var target, out _))
            {
                float x = target.X - ps.Origin.X, y = target.Y - ps.Origin.Y;
                if (x != 0f || y != 0f)
                    yaw = VecToYaw(y, x);
            }
            float radians = yaw * BitConverter.UInt32BitsToSingle(0x3c8efa35);
            float friction = pm.Dvars.PlayerMeleeChargeFriction;
            float speed = MathF.Sqrt(ps.MeleeChargeDist * 2f * friction);
            ps.Velocity = new((float)Math.Cos(radians) * speed, speed * (float)Math.Sin(radians), ps.Velocity.Z);
            ps.MeleeChargeTime = (int)(speed / friction * 1000f);
        }
        MeleeChargeCatchupVelocity(pm, pml, world, dvars);
        }
        finally { world.MeleeChargeRestore(pm); }
        ps.MeleeChargeTime -= pml.Msec;
        if (ps.MeleeChargeTime < 1) MeleeChargeClear(ps, dvars);
    }

    // PM_IsValidCharge (00850590), including TU7's jump/launch clamp.
    internal static bool IsValidMeleeCharge(T6Pmove pm)
    {
        var ps = pm.Ps;
        bool valid = (ps.PmFlags & T6PmFlags.MeleeCharge) != 0 && ps.PmType == 0 &&
            (ps.EFlags & 0x300) == 0 && (ps.PmFlags & 0xc) == 0;
        if (valid && pm.Dvars.ClampMeleeChargeJumping && ps.GroundEntityNum == 0x3ff &&
            ps.Velocity.Z > pm.Dvars.ClampMeleeChargeJumpingMaxZVel)
        {
            if (pm.Dvars.ClampMeleeChargeHorzLaunch && ps.Speed * (float)ps.Speed < ps.Velocity.LengthSquared())
            {
                Vector3 v = ps.Velocity;
                float length = MathF.Sqrt((v.X * v.X + v.Y * v.Y) + v.Z * v.Z);
                float inverse = 1f / (length > 0f ? length : 1f);
                ps.Velocity = new((v.X * inverse) * ps.Speed, (v.Y * inverse) * ps.Speed, (v.Z * inverse) * ps.Speed);
            }
            return false;
        }
        return valid;
    }

    // PM_MeleeChargeCatchupVelocity (008506b0). A missing pose/velocity handler takes the retail return path.
    static void MeleeChargeCatchupVelocity(T6Pmove pm, T6Pml pml, IT6PmoveWorld world, T6WeaponDvars dvars)
    {
        var ps = pm.Ps;
        if (!pm.Dvars.PlayerMeleeCalcSpeedFromTarget || !IsValidMeleeCharge(pm) || ps.MeleeChargeEnt == 0x3ff) return;
        int delay;
        if (ps.Weaponstate is 0x13 or 0x14 or 0x15) delay = ps.WeaponDelay;
        else if (ps.WeaponstateLeft is 0x13 or 0x14 or 0x15) delay = ps.WeaponDelayLeft;
        else return;
        float seconds = delay * 0.001f;
        if (seconds <= 0f || !world.GetEntityOriginAngles(pm.LocalClientNum, ps.MeleeChargeEnt, out var target, out _) ||
            !world.GetEntityVelocity(pm.LocalClientNum, ps.MeleeChargeEnt, out var targetVelocity)) return;
        Vector3 delta = target - ps.Origin;
        float squared = delta.LengthSquared();
        float range = dvars.PlayerMeleeRange;
        if (squared <= range * range) return;
        float distance = MathF.Sqrt(squared), fraction = (distance - range) / distance;
        float scale = pml.Frametime * pm.Dvars.PlayerMeleeChargeFriction + 1f;
        float x = (targetVelocity.X * seconds - ps.Origin.X + delta.X * fraction + ps.Origin.X) * (1f / seconds) * scale;
        float y = (targetVelocity.Y * seconds - ps.Origin.Y + delta.Y * fraction + ps.Origin.Y) * (1f / seconds) * scale;
        float speedSquared = y * y + x * x, maximum = pm.Dvars.PlayerMeleeChargeMaxSpeed;
        if (speedSquared > maximum * maximum)
        {
            float inverse = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(speedSquared) >> 1));
            inverse = (1.5f - speedSquared * 0.5f * inverse * inverse) * inverse;
            x = x * inverse * maximum;
            y = y * inverse * maximum;
        }
        ps.Velocity = new(x, y, ps.Velocity.Z);
    }

    internal static void MeleeChargeClear(T6PlayerState ps, T6WeaponDvars dvars)
    {
        ps.PmFlags &= 0xfffdffff;
        ps.MeleeChargeDist = ps.MeleeChargeTime = 0;
        ps.MeleeChargeEnt = 0x3ff;
        if (dvars.PlayerBayonetLaunchProof)
            ps.Velocity = new(ps.Velocity.X, ps.Velocity.Y, MathF.Min(ps.Velocity.Z, dvars.PlayerBayonetLaunchZCap));
    }

    /// <summary>PM_GetMeleeChargeFriction (server 00847b80, client 00940a90): stop at the target's 15-unit near distance.</summary>
    internal static float MeleeChargeFriction(T6Pmove pm, T6Pml pml, IT6PmoveWorld world)
    {
        T6PlayerState ps = pm.Ps;
        int delay = ps.Weaponstate is 0x13 or 0x14 or 0x15 ? ps.WeaponDelay : ps.WeaponDelayLeft;
        if (pm.Dvars.PlayerMeleeCalcSpeedFromTarget && delay < 1 && ps.MeleeChargeTime > 0 &&
            ps.MeleeChargeEnt != 0x3ff &&
            world.GetEntityOriginAngles(pm.LocalClientNum, ps.MeleeChargeEnt, out Vector3 target, out _))
        {
            float dy = ps.Origin.Y - target.Y, dx = ps.Origin.X - target.X;
            float distance = MathF.Sqrt(dy * dy + dx * dx) - 15f;
            float seconds = (float)ps.MeleeChargeTime * 0.001f;
            float vx = ps.Velocity.X, vy = ps.Velocity.Y;
            float speed = MathF.Sqrt(vx * vx + vy * vy);
            if (distance < speed * seconds)
                // Client returns the x87 divide/subtract chain; PM_Friction spills it once at 00940d3b.
                return T6Arithmetic.IsClient ? (float)((double)speed - (double)distance / (double)seconds)
                    : speed - distance / seconds;
        }
        return T6Arithmetic.IsClient ? (float)((double)pml.Frametime * pm.Dvars.PlayerMeleeChargeFriction)
            : pml.Frametime * pm.Dvars.PlayerMeleeChargeFriction;
    }

    internal const float InvPi = 0.31830987334251404f;        // ___real_3ea2f983
    internal const float Inv360 = 0.0027777778450399637f;     // __real_3b360b61
    internal const float DegToRad = 0.01745329238474369f;     // __real_3c8efa35
    internal const float RadToDeg = 57.2957763671875f;        // ___real_42652ee0

    /// <summary>
    /// The inlined "len = sqrtf(..); if (0 &lt;= -len) len = 1; v *= 1 / len" normalisation
    /// (e.g. PM_LadderMove 0084fbb3..0084fc0d). sqrtf goes through the x87 at the MSVC default
    /// 53-bit precision and is stored as float, which equals a correctly rounded float sqrt.
    /// </summary>
    internal static float InverseLength(float lengthSquared, out float length)
    {
        length = MathF.Sqrt(lengthSquared);
        float divisor = 0f <= -length ? 1f : length;
        return 1f / divisor;
    }

    /// <summary>
    /// vectoyaw (server 006f5d40, com_math.cpp:2301): atan2f scaled by 180 and 1/pi on the x87
    /// stack with one rounding, the sign tested on the unstored product (unordered is negative).
    /// The MSVC x87 control word is 53-bit, so double arithmetic reproduces the product.
    /// </summary>
    internal static float VecToYaw(float y, float x)
    {
        if (y == 0f && x == 0f)
            return 0f;
        if (T6Arithmetic.IsClient)
        {
            // t6mp 0x005d9310: the CRT double atan2 rounded to float, SSE mulss by 180 and 1/pi, +360 when negative.
            float yaw = (float)T6Sse2Atan2.Atan2((double)y, (double)x);
            yaw = yaw * 180f;
            yaw = yaw * InvPi;
            return (yaw >= 0f ? 0f : 360f) + yaw;
        }
        double radians = Math.Atan2((double)y, (double)x);
        double product = radians * 180.0 * (double)InvPi;
        bool negative = !(product >= 0.0);
        return (negative ? 360f : 0f) + (float)product;
    }

    /// <summary>AngleSubtract (com_math.cpp:56), returned on the x87 stack unrounded.</summary>
    internal static double AngleSubtractX87(float a1, float a2)
    {
        float turns = (a1 - a2) * Inv360;
        return T6Angles.SignedWrapDegrees(turns);
    }

    /// <summary>_ftol2: truncation toward zero.</summary>
    internal static int Ftol(double value) => (int)value;

    /// <summary>The "if |v| &gt; limit: v = v &lt;= 0 ? -limit : limit" clamp then (char) cast.</summary>
    internal static int ClampMovementDir(int value, int limit)
    {
        if (Math.Abs(value) > limit)
            value = value < 1 ? -limit : limit;
        return (sbyte)value;
    }

    // ===== PM_CmdScale (server 00848710; source_part99.cpp:177) =====
    internal static float CmdScale(T6PlayerState ps, T6UserCmd cmd, T6MovementDvars dvars)
    {
        int forward = cmd.Forwardmove;
        int right = cmd.Rightmove;
        float total = MathF.Sqrt((float)(forward * forward + right * right));
        int max = Math.Max(Math.Abs(forward), Math.Abs(right));
        if (max == 0)
            return 0f;
        float scale = ((float)ps.Speed * (float)max) / (total * 127f);
        if ((ps.PmFlags & 0x40) != 0 || ps.Leanf != 0f || (ps.PmFlags & 0x200000) != 0)
            scale *= 0.4f;
        if (ps.PmType == (int)T6PmType.Spectator)
            return scale * dvars.PlayerSpectateSpeedScale;
        return scale;
    }

    // ===== PM_DeadMove (server 0x00849d00, t6mp 0x009415c0) =====
    // A dead player on the ground slows by 20 units/s per call (not while pm_flags 0x400000), stopping at zero. SSE float ops with
    // sqrtss / sqrtf (the same value), so both images agree.
    internal static void DeadMove(T6PlayerState ps)
    {
        Vector3 v = ps.Velocity;
        float speed = MathF.Sqrt(v.Y * v.Y + v.X * v.X + v.Z * v.Z);
        float newSpeed = (ps.PmFlags & 0x400000) != 0 ? speed : speed - 20f;
        if (!(0f < newSpeed))
        {
            ps.Velocity = Vector3.Zero;
            return;
        }
        float length = MathF.Sqrt(v.Y * v.Y + v.X * v.X + v.Z * v.Z);
        float inverse = 1f / (-length < 0f ? length : 1f);
        ps.Velocity.X = v.X * inverse * newSpeed;
        ps.Velocity.Y = v.Y * inverse * newSpeed;
        ps.Velocity.Z = v.Z * inverse * newSpeed;
    }

    // ===== PM_MoveScale (server 0x008485e0) =====
    // Its three float arguments are the constants the retail call site leaves (every axis at full deflection, 127), so the scale is
    // speed * 127 / (sqrt(16129) * 127) = speed / 127, with the lean / ADS 0.4 and the spectator scale of PM_CmdScale. Server: the
    // product and the quotient stay on the x87 stack (one rounding each); t6mp inlines it in PM_FlyMove (0x00944522..0x009445f3)
    // as SSE float ops (cvtsi2ss, mulss, divss).
    internal static float MoveScale(T6PlayerState ps, T6MovementDvars dvars)
    {
        float scale;
        if (T6Arithmetic.IsClient)
            scale = (float)ps.Speed * 127f / 16129f;
        else
            scale = (float)((double)(float)((double)ps.Speed * 127.0) / 16129.0);
        if ((ps.PmFlags & 0x40) != 0 || ps.Leanf != 0f)
            scale *= 0.4f;
        if (ps.PmType == (int)T6PmType.Spectator)
            scale *= dvars.PlayerSpectateSpeedScale;
        return scale;
    }

    // ===== PM_FlyMove (server 0x00848e60, t6mp 0x00944420) =====
    // Free-flying movement (spectators, noclip): friction, the wish velocity from the command along the flattened forward (cross(up,
    // right)) and right axes scaled by PM_CmdScale, the up / down buttons added at PM_MoveScale * 127, Accelerate at 8, StepSlideMove.
    internal static void FlyMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        FlyMoveAccelerate(pm, pml, env);
        env.StepSlideMove(pm, pml, 0);
    }

    /// <summary>PM_FlyMove up to (excluding) its PM_StepSlideMove call: everything the velocity depends on without the world.</summary>
    internal static void FlyMoveAccelerate(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        Friction(ps, pml, pm, env);
        float scale = CmdScale(ps, pm.Cmd, env.Dvars);
        float wx, wy, wz;
        if (scale == 0f)
        {
            wx = wy = wz = 0f;
        }
        else
        {
            Vector3 right = pml.Right;
            float fm = pm.Cmd.Forwardmove, rm = pm.Cmd.Rightmove;
            // cross(up, right) written out as the retail multiplies it (the products with the constant zeros keep a NaN or an
            // infinity of the right vector flowing through).
            float fx = right.Z * 0f - right.Y;
            float fy = right.X - right.Z * 0f;
            float fz = right.Y * 0f - right.X * 0f;
            wx = (fm * fx + rm * right.X) * scale;
            wy = (right.Y * rm + fm * fy) * scale;
            wz = (right.Z * rm + fm * fz) * scale;
        }
        if (ps.Speed != 0)
        {
            float moveScale = MoveScale(ps, env.Dvars);
            uint buttons = pm.Cmd.ButtonBits0;
            if (pm.Cmd.LastInput != 0)
            {
                if (((buttons >> 0x19) & 1) != 0)
                    wz -= moveScale * 127f;
                if (((buttons >> 0x18) & 1) != 0)
                    wz = moveScale * 127f + wz;
            }
            else
            {
                if (((buttons >> 0x1f) & 1) != 0)
                    wz = moveScale * 127f + wz;
                if (((buttons >> 0x14) & 1) != 0)
                    wz -= moveScale * 127f;
            }
        }
        float length = MathF.Sqrt(wy * wy + wx * wx + wz * wz);
        float inverse = 1f / (-length < 0f ? length : 1f);
        Vector3 wishdir = new(wx * inverse, wy * inverse, wz * inverse);
        Accelerate(ps, pml, wishdir, length, 8f, env.Dvars);
    }

    // ===== PM_Accelerate (server 00848010; source_part98.cpp:1537) =====
    internal static void Accelerate(T6PlayerState ps, T6Pml pml, Vector3 wishdir, float wishspeed,
        float accel, T6MovementDvars dvars)
    {
        if ((ps.PmFlags & T6PmFlags.Ladder) == 0)
        {
            float addspeed = wishspeed - (wishdir.X * ps.Velocity.X + ps.Velocity.Y * wishdir.Y +
                ps.Velocity.Z * wishdir.Z);
            if (0f < addspeed)
            {
                if (wishspeed < dvars.StopSpeed)
                    wishspeed = dvars.StopSpeed;
                float accelspeed = pml.Frametime * accel * wishspeed;
                if (addspeed < accelspeed)
                    accelspeed = addspeed;
                ps.Velocity.X = wishdir.X * accelspeed + ps.Velocity.X;
                ps.Velocity.Y = wishdir.Y * accelspeed + ps.Velocity.Y;
                ps.Velocity.Z = wishdir.Z * accelspeed + ps.Velocity.Z;
            }
            return;
        }
        // Ladder branch: accelerate toward wishdir * wishspeed.
        float dy = wishdir.Y * wishspeed - ps.Velocity.Y;
        float vx = ps.Velocity.X;
        float dz = wishdir.Z * wishspeed - ps.Velocity.Z;
        float dx = wishdir.X * wishspeed - vx;
        float inv = InverseLength(dy * dy + dx * dx + dz * dz, out float length);
        float step = pml.Frametime * accel * wishspeed;
        if (length < step)
            step = length;
        ps.Velocity.X = dx * inv * step + vx;
        ps.Velocity.Y = dy * inv * step + ps.Velocity.Y;
        ps.Velocity.Z = dz * inv * step + ps.Velocity.Z;
    }

    // ===== PM_Friction (server 00847d70; source_part99.cpp:1685) =====
    // Water friction applies only while pml.walking (retail 00847f13 cmp [pml+0x2c],0 / 00847f5f je).
    internal static void Friction(T6PlayerState ps, T6Pml pml, T6Pmove pm, IT6MoveEnvironment env)
    {
        float vx = ps.Velocity.X, vy = ps.Velocity.Y, vz = ps.Velocity.Z;
        int walking = pml.Walking;
        if (walking != 0)
            vz = 0f;
        float speed = MathF.Sqrt(vy * vy + vx * vx + vz * vz);
        float drop = 0f;
        if (speed < 1f)
        {
            ps.Velocity = Vector3.Zero;
            return;
        }
        float groundDrop = 0f;
        if ((ps.PmFlags & T6PmFlags.MeleeCharge) != 0)
        {
            drop = env.MeleeChargeFriction(pm, pml);
        }
        else if (ps.Waterlevel <= 1)
        {
            bool slick = (pml.GroundTrace.Sflags & 2) != 0;
            if (walking != 0 && (ps.PmFlags & 0x40000100) == 0 && !slick)
            {
                float stop = env.Dvars.StopSpeed;
                float control = speed < stop ? stop : speed;
                uint flags = ps.PmFlags;
                if ((flags & 0x80) != 0)
                    control *= 0.3f; // DCONSTphys_impact_silence_window @00abd120
                else if ((flags & T6PmFlags.Jumped) != 0)
                {
                    float factor;
                    if (ps.PmTime < 0x709)
                        factor = T6Jump.GetSlowdownFriction(ps, env.Dvars);
                    else
                    {
                        ps.JumpOriginZ = 0f;
                        factor = 1f;
                        ps.PmFlags = flags & 0xffffbfff;
                    }
                    control = factor * control;
                }
                if ((ps.PmFlags & T6PmFlags.Dive) != 0)
                    control = (float)(env.DtpReduceFrictionScale(pm, ps) * (double)control); // st0 x float store (t6mp 0x00940cfd), a float product on the server
                // Server: SSE (control * 5.5) then * frametime, two float roundings. t6mp (0x00940d08): 5.5 (0x005dd580), control and
                // frametime multiplied on the x87 stack, one rounding when stored.
                groundDrop = T6Arithmetic.IsClient ? (float)(5.5 * (double)control * (double)pml.Frametime)
                    : control * 5.5f * pml.Frametime; // __real_40b00000
            }
            drop = groundDrop;
            if (slick)
                // Both images: fld dvar; fmul speed; fmul frametime; fadd groundDrop; fstp (server 0x00847eed, t6mp 0x00940d21).
                drop = (float)((double)env.Dvars.PlayerSlidingFriction * (double)speed * (double)pml.Frametime + (double)groundDrop);
        }
        int waterlevel = ps.Waterlevel;
        if (waterlevel != 0 && pml.Walking != 0)
        {
            float factor = waterlevel == 2 ? 1.7f : WaterFrictionTable[waterlevel]; // DCONSThud_fade_sprint @00ad3d88
            // Server: SSE float chain. t6mp (0x00940d99..0x00940dc7): 5.5 * speed * factor * frametime + drop on the x87 stack.
            drop = T6Arithmetic.IsClient
                ? (float)(5.5 * (double)speed * (double)factor * (double)pml.Frametime + (double)drop)
                : speed * 5.5f * factor * pml.Frametime + drop;
        }
        if (ps.PmType == (int)T6PmType.Spectator)
            drop = speed * 5f * pml.Frametime + drop; // originCorrection @00ad3ca8
        float newspeed = speed - drop;
        if (newspeed < 0f)
            newspeed = 0f;
        newspeed /= speed;
        ps.Velocity.X *= newspeed;
        ps.Velocity.Y *= newspeed;
        ps.Velocity.Z *= newspeed;
    }

    // PM_Friction's stack table {0, 1, 2, 2, 3, 3, 3} (00847f17..00847f4d); index 2 is overridden by 1.7.
    static readonly float[] WaterFrictionTable = [0f, 1f, 2f, 2f, 3f, 3f, 3f];

    // ===== PM_SetMovementDir (server 00848c00; source_part100.cpp:196, x87 tail from retail bytes) =====
    internal static void SetMovementDir(T6Pmove pm, T6Pml pml)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Prone) != 0 && (ps.EFlags & 0x300) == 0)
        {
            ps.MovementDir = ClampMovementDir(Ftol(T6Angles.AngleSubtract(ps.ProneDirection, ps.ViewanglesYaw)), 0x5a);
            return;
        }
        int dir;
        if ((ps.PmFlags & T6PmFlags.Ladder) == 0)
        {
            Vector3 moved = ps.Origin - pml.PreviousOrigin;
            ps.MovementDir = 0;
            sbyte forward = pm.Cmd.Forwardmove;
            if (forward == 0 && pm.Cmd.Rightmove == 0)
                return;
            if (ps.GroundEntityNum == 0x3ff)
                return;
            float length = MathF.Sqrt(moved.Y * moved.Y + moved.X * moved.X + moved.Z * moved.Z);
            if (length == 0f || length <= pml.Frametime * 5f)
                return;
            float inv = InverseLength(moved.X * moved.X + moved.Y * moved.Y + moved.Z * moved.Z, out _);
            Vector3 normal = new(moved.X * inv, inv * moved.Y, inv * moved.Z);
            float yaw = VecToYaw(normal.Y, normal.X);
            dir = Ftol(T6Angles.AngleSubtract(yaw, ps.ViewanglesYaw));
            if (forward < 0)
            {
                // Server 00848dde..00848e1b: AngleNormalize180(dir + 180) inline on the x87. t6mp 0x0094156a: (float)dir + 180
                // through the AngleNormalize180 routine 0x004def60 (the AngleSubtract chain on one argument).
                if (T6Arithmetic.IsClient)
                {
                    float arg = (float)dir + 180f;
                    double p = (double)arg * (double)Inv360;
                    dir = Ftol(((double)(float)p - Math.Floor(p + 0.5)) * 360.0);
                }
                else
                {
                float turns = (float)dir * Inv360 + 0.5f;
                float floor = MathF.Floor(turns + 0.5f);
                dir = Ftol(((double)turns - floor) * 360.0);
                }
            }
        }
        else
        {
            float yaw = VecToYaw(ps.VLadderVec.Y, ps.VLadderVec.X);
            dir = Ftol(T6Angles.AngleSubtract(yaw + 180f, ps.ViewanglesYaw));
        }
        ps.MovementDir = ClampMovementDir(dir, 0x5a);
    }
}
