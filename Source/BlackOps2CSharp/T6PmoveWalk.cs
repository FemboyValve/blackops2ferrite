using System.Numerics;

namespace T6.Game;

/// <summary>
/// PM_WalkMove and its private scale helpers. Checked against the recovered source and the retail dedicated
/// server (Retail/CoDMPServer_s_PC.exe) at the listed addresses. PM_Friction, PM_Accelerate and
/// PM_SetMovementDir are shared with the ladder/swim paths and live in <see cref="T6PmoveShared"/>.
/// </summary>
internal static class T6PmoveWalk
{
    /// <summary>__real@3f2ac083 (0x00b85e6c): the sprint rightmove scale. PM_WalkMove uses this literal,
    /// not player_sprintStrafeSpeedScale.</summary>
    internal static readonly float SprintStrafeScale = BitConverter.Int32BitsToSingle(0x3f2ac083);
    /// <summary>The walk accelerations (0x00849bbf..0x00849c0a): 2.0 on slick ground or for a slick player,
    /// 1.0 while pm_flags 0x100 is set, 19.0 prone, 12.0 crouched, 9.0 standing.</summary>
    internal const float SlickAccelerate = 2.0f;
    internal const float KnockbackAccelerate = 1.0f;
    internal const float ProneAccelerate = 19.0f;
    internal const float CrouchAccelerate = 12.0f;
    internal const float StandAccelerate = 9.0f;
    /// <summary>0x00aba2b8 = 0.25: the acceleration scale while pm_flags 0x80 (damaged) is set.</summary>
    internal const float DamagedAccelerateScale = 0.25f;
    /// <summary>__real@c47a0000 = -1000.0 (0x00b8611c): damageTimer += (int)(frametime * -1000).</summary>
    internal const float DamageTimerScale = -1000.0f;

    // PM_WalkMove (server 0x008498f0; source_part100.cpp:2170).
    internal static void WalkMove(T6Pmove pm, T6Pml pml, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Jumped) != 0)
            T6Jump.ApplySlowdown(ps, pm.Dvars);
        if ((ps.PmFlags & T6PmFlags.Sprint) != 0)
            // 0x00849920..0x00849937: the scaled rightmove is written back into pm->cmd (it persists into oldcmd).
            pm.Cmd.Rightmove = SprintStrafe(pm.Cmd.Rightmove);
        if (T6Jump.Check(pm, pml, hooks) || hooks.DtpUpdate(pm, pml) != 0)
        {
            T6PmoveAir.AirMove(pm, pml, hooks, env);
            return;
        }

        T6PmoveShared.Friction(ps, pml, pm, env);
        float forwardmove = pm.Cmd.Forwardmove;
        float rightmove = pm.Cmd.Rightmove;
        // t6mp (0x0094747d) multiplies PM_DamageScale_Walk's unrounded st0 by the command scale before the float store; a float
        // times a float is exact in a double, so the server's mulss gives the same value.
        float moveScale = (float)(DamageScaleWalkExact(ps.DamageTimer, pm.Dvars) * (double)CmdScaleWalk(pm, pm.Cmd, hooks));
        ps.DamageTimer += T6PmoveMath.Cvttss2si(pml.Frametime * DamageTimerScale);
        if (ps.DamageTimer <= 0)
            ps.DamageTimer = 0;

        pml.Forward.Z = 0.0f;
        pml.Right.Z = 0.0f;
        float forwardInverse = T6PmoveMath.InverseLength(
            MathF.Sqrt(pml.Forward.X * pml.Forward.X + pml.Forward.Y * pml.Forward.Y));
        pml.Forward.X *= forwardInverse;
        pml.Forward.Y *= forwardInverse;
        float rightInverse = T6PmoveMath.InverseLength(
            MathF.Sqrt(pml.Right.X * pml.Right.X + pml.Right.Y * pml.Right.Y));
        pml.Right.X *= rightInverse;
        pml.Right.Y *= rightInverse;

        float wishX = pml.Forward.X * forwardmove + rightmove * pml.Right.X;
        float wishY = pml.Right.Y * rightmove + pml.Forward.Y * forwardmove;
        float wishLength = MathF.Sqrt(wishY * wishY + wishX * wishX);
        float wishSpeed = wishLength * moveScale;
        float wishInverse = T6PmoveMath.InverseLength(wishLength);
        Vector3 wishDir = new(wishInverse * wishX, wishY * wishInverse, wishInverse * 0.0f);
        wishDir = T6PmoveMath.ProjectVelocity(wishDir, pml.GroundTrace.Normal);

        int stance = T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel);
        float accelerate;
        if ((pml.GroundTrace.Sflags & 2) != 0 || (ps.PmFlags & 0x40000000) != 0)
            accelerate = SlickAccelerate;
        else if ((ps.PmFlags & T6PmFlags.KnockbackGate) != 0)
            accelerate = KnockbackAccelerate;
        else
            accelerate = stance == 1 ? ProneAccelerate : stance == 2 ? CrouchAccelerate : StandAccelerate;
        if ((ps.PmFlags & T6PmFlags.Damaged) != 0)
            accelerate *= DamagedAccelerateScale;
        T6PmoveShared.Accelerate(ps, pml, wishDir, wishSpeed, accelerate, pm.Dvars);

        if (env.GetWaterForce(ps.Origin, out Vector3 waterDir, out float waterForce))
            T6PmoveShared.Accelerate(ps, pml, waterDir, waterForce, T6PmoveAir.WaterForceAccelerate, pm.Dvars);
        T6PmoveAir.DoSlideAdjustments(ps, pml, pm.Dvars);
        if ((pml.GroundTrace.Sflags & 2) != 0 || (ps.PmFlags & 0x40000100) != 0)
            ps.Velocity.Z -= (float)ps.Gravity * pml.Frametime;
        ps.Velocity = T6PmoveMath.ProjectVelocity(ps.Velocity, pml.GroundTrace.Normal);
        hooks.StepSlideMove(pm, pml, 0);
        T6PmoveShared.SetMovementDir(pm, pml);
    }

    /// <summary>
    /// The sprint strafe scale applied to the command's rightmove (server 0x00849920..0x00849937, t6mp 0x009473db..0x009473f4): the server
    /// rounds the product to float and truncates it; t6mp loads the constant on the x87 stack (0x00485d80), multiplies by the byte
    /// and truncates the exact product (__ftol2). The result is stored back as a byte.
    /// </summary>
    internal static sbyte SprintStrafe(sbyte rightmove) => (sbyte)(T6Arithmetic.IsClient
        ? (int)((double)rightmove * SprintStrafeScale)
        : T6PmoveMath.Cvttss2si((float)rightmove * SprintStrafeScale));

    // PM_DamageScale_Walk (server 0x00848b30 returns a float in xmm0; t6mp 0x004b09d0 computes the chain on the x87 stack at 53-bit
    // precision and returns it unrounded in st0).
    internal static float DamageScaleWalk(int damageTimer, T6MovementDvars dvars) => (float)DamageScaleWalkExact(damageTimer, dvars);

    /// <summary>The scale as the image produces it: a float on the server, the unrounded double on t6mp.</summary>
    internal static double DamageScaleWalkExact(int damageTimer, T6MovementDvars dvars)
    {
        if (damageTimer == 0)
            return 1.0;
        float maxTime = dvars.PlayerDmgtimerMaxTime;
        if (maxTime == 0.0f)
            return 1.0;
        if (T6Arithmetic.IsClient)
            return -1.0 / (double)maxTime * dvars.PlayerDmgtimerMinScale * damageTimer + 1.0;
        return -1.0f / maxTime * dvars.PlayerDmgtimerMinScale * (float)damageTimer + 1.0f;
    }

    // PM_CmdScale_Walk (server 0x00848820; source_part99.cpp:251).
    internal static float CmdScaleWalk(T6Pmove pm, T6UserCmd cmd, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = pm.Dvars;
        bool proneWeaponRaise = (ps.PmFlags & 1) != 0 && ps.FWeaponPosFrac > 0.0f;
        int forward = cmd.Forwardmove, right = cmd.Rightmove;
        float total = MathF.Sqrt((float)(forward * forward + right * right));
        float fmove = MathF.Abs(forward < 0 ? (float)forward * dvars.PlayerBackSpeedScale : (float)forward);
        float smove = MathF.Abs((float)right * dvars.PlayerStrafeSpeedScale);
        float max = 0.0f <= fmove - smove ? fmove : smove;
        if (max == 0.0f)
            return 0.0f;
        float scale = (float)ps.Speed * max / (total * 127.0f);
        if ((ps.PmFlags & 0x40) != 0 || ps.Leanf != 0.0f || proneWeaponRaise)
            scale *= 0.4f; // 0x00ab63c0
        if ((ps.PmFlags & T6PmFlags.Sprint) != 0 && ps.ViewHeightTarget == dvars.PlayerStandingViewHeight)
            scale *= 1.5f; // 0x00ad1a50
        scale = CmdScaleForStance(pm) * scale;
        if (ps.Waterlevel >= 1)
            // 0x00b8613c = 0x3eaaaaab, 0x00b8657c = 0x3ecccccc (one ULP below 0.4f).
            scale *= 1.0f - (float)ps.Waterlevel * BitConverter.Int32BitsToSingle(0x3eaaaaab) *
                BitConverter.Int32BitsToSingle(0x3ecccccc);
        if ((((ps.Perks1 >> 10) & 1) != 0 ||
             T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(ps, hooks), 0x2a, hooks)) &&
            (pm.SessionModeState & 0x10) != 0)
            // Dvar_GetFloat * scale on the x87 stack, stored to float (0x00848a93..0x00848a9c).
            scale = (float)((double)((ps.PmFlags & T6PmFlags.Sprint) != 0
                ? dvars.PlayerZombieSprintSpeedScale : dvars.PlayerZombieSpeedScale) * scale);
        uint weapon = ps.WeaponData;
        if (weapon != 0 && (weapon & 0xff) != 0)
        {
            T6MoveWeaponDef def = hooks.WeaponDef(weapon);
            // comiss moveSpeedScale, 0; jbe (t6mp 0x00944386): a NaN scale takes the ADS scale as well as a non-positive one.
            float weaponScale = !(def.MoveSpeedScale > 0.0f) || (ps.PmFlags & 0x40) != 0 || proneWeaponRaise
                ? T6MoveWeapons.AdsMoveSpeedScale(weapon, hooks)
                : MoveSpeedScale(pm, def, hooks);
            scale *= weaponScale;
        }
        if ((ps.PmFlags & 0x10000) != 0)
            scale *= hooks.ShellshockMovementScale(ps.ShellshockIndex);
        return ps.MoveSpeedScaleMultiplier * scale;
    }

    // PM_GetMoveSpeedScale (server 0x00846c00, t6mp 0x009408f0; source_part99.cpp:2072); PM_CmdScale_Walk (t6mp 0x00944170) and
    // PM_GetMaxSpeed (t6mp 0x009446f0) both call it.
    internal static float MoveSpeedScale(T6Pmove pm, T6MoveWeaponDef def, IT6MoveWeaponDefs hooks)
    {
        if ((pm.SessionModeState & 0x10) == 0)
            return def.MoveSpeedScale;
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Sprint) != 0 &&
            (((ps.Perks1 >> 5) & 1) != 0 ||
             T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(ps, hooks), 0x25, hooks)))
        {
            float minimum = BitConverter.Int32BitsToSingle(0x3f8ccccd); // __real@3f8ccccd = 1.1
            return def.MoveSpeedScale - minimum >= 0.0f ? def.MoveSpeedScale : minimum;
        }
        return def.MoveSpeedScale;
    }

    // PM_CmdScaleForStance (server 0x008473c0; source_part99.cpp:448) over PM_GetViewHeightLerp (0x0084ae80),
    // both ported in T6Prone, fed from the playerState view-height lerp fields.
    internal static float CmdScaleForStance(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        bool down = ps.ViewHeightLerpDown != 0;
        return T6Prone.SpeedFactor((ps.PmFlags & T6PmFlags.Dive) != 0,
            T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel),
            T6Prone.ViewHeightLerp(T6Prone.CrouchViewHeight, T6Prone.ProneViewHeight, ps.ViewHeightLerpTarget, down,
                ps.ViewHeightLerpTime, pm.Cmd.ServerTime, pm.Dvars.PlayerStandingViewHeight),
            T6Prone.ViewHeightLerp(T6Prone.ProneViewHeight, T6Prone.CrouchViewHeight, ps.ViewHeightLerpTarget, down,
                ps.ViewHeightLerpTime, pm.Cmd.ServerTime, pm.Dvars.PlayerStandingViewHeight));
    }
}
