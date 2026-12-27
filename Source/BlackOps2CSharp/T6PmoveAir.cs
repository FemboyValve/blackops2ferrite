using System.Numerics;

namespace T6.Game;

/// <summary>
/// PM_AirMove and PM_DoSlideAdjustments (PM_Accelerate, PM_Friction, PM_CmdScale and PM_SetMovementDir are
/// lane M's ports in <see cref="T6PmoveShared"/>). Each routine is checked against the
/// recovered source and the retail dedicated server (Retail/CoDMPServer_s_PC.exe) at the listed address.
/// </summary>
internal static class T6PmoveAir
{
    /// <summary>PM_AirMove's PM_Accelerate acceleration (0x00ad3b7c = 1.0, 0x008493d6).</summary>
    internal const float AirAccelerate = 1.0f;
    /// <summary>The CM_GetWaterForce / slide acceleration (0x00ad10b4 = 2.0).</summary>
    internal const float WaterForceAccelerate = 2.0f;
    /// <summary>__real@3eaa7efa (0x00b86580): PM_DoSlideAdjustments' slick blend factor.</summary>
    internal const float SlickBlend = 0.333f;

    // PM_AirMove (server 0x008490b0; source_part98.cpp:1650).
    internal static void AirMove(T6Pmove pm, T6Pml pml, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            hooks.DtpAirMove(ps, pm);
        if ((pm.SessionModeState & 0x10) != 0)
            ZombieGravity(pm, hooks);

        T6PmoveShared.Friction(ps, pml, pm, env);
        float forwardmove = pm.Cmd.Forwardmove;
        float rightmove = pm.Cmd.Rightmove;
        float scale = T6PmoveShared.CmdScale(ps, pm.Cmd, pm.Dvars);

        pml.Forward.Z = 0.0f;
        pml.Right.Z = 0.0f;
        float forwardInverse = T6PmoveMath.InverseLength(
            MathF.Sqrt(pml.Forward.X * pml.Forward.X + pml.Forward.Y * pml.Forward.Y));
        pml.Forward = new(forwardInverse * pml.Forward.X, pml.Forward.Y * forwardInverse,
            pml.Forward.Z * forwardInverse);
        float rightInverse = T6PmoveMath.InverseLength(MathF.Sqrt(
            pml.Right.X * pml.Right.X + pml.Right.Y * pml.Right.Y + pml.Right.Z * pml.Right.Z));
        pml.Right = new(pml.Right.X * rightInverse, rightInverse * pml.Right.Y, rightInverse * pml.Right.Z);

        float wishX = pml.Right.X * rightmove + pml.Forward.X * forwardmove;
        float wishY = pml.Right.Y * rightmove + pml.Forward.Y * forwardmove;
        float wishLength = MathF.Sqrt(wishY * wishY + wishX * wishX);
        float wishSpeed = wishLength * scale;
        float wishInverse = T6PmoveMath.InverseLength(wishLength);
        Vector3 wishDir = new(wishX * wishInverse, wishY * wishInverse, wishInverse * 0.0f);
        T6PmoveShared.Accelerate(ps, pml, wishDir, wishSpeed, AirAccelerate, pm.Dvars);

        if (env.GetWaterForce(ps.Origin, out Vector3 waterDir, out float waterForce))
            T6PmoveShared.Accelerate(ps, pml, waterDir, waterForce, WaterForceAccelerate, pm.Dvars);
        DoSlideAdjustments(ps, pml, pm.Dvars);

        if (pml.GroundPlane != 0)
            ClipAirVelocity(ps, pml.GroundTrace.Normal);
        hooks.StepSlideMove(pm, pml, 1);
        T6PmoveShared.SetMovementDir(pm, pml);
    }

    // PM_AirMove's ground-plane clip (0x0084945b..0x008494f3): backoff = -(d - |d| * delta_min) with
    // d = velocity . normal. The x87 part (fabsf, fmul delta_min, fsubr, fchs) keeps the unrounded backoff
    // for the y and z products; only the x product uses the float stored at 0x008494c7.
    internal static void ClipAirVelocity(T6PlayerState ps, Vector3 normal)
    {
        float d = ps.Velocity.X * normal.X + ps.Velocity.Y * normal.Y + ps.Velocity.Z * normal.Z;
        if (T6Arithmetic.IsClient)
        {
            // t6mp (0x0094731e..0x00947386): every step is a float (mulss, subss, xorps, mulss, addss).
            float clientBackoff = -(d - MathF.Abs(d) * T6PmoveSingle.DeltaMin);
            ps.Velocity.X = normal.X * clientBackoff + ps.Velocity.X;
            ps.Velocity.Y = normal.Y * clientBackoff + ps.Velocity.Y;
            ps.Velocity.Z = clientBackoff * normal.Z + ps.Velocity.Z;
            return;
        }
        double backoff = -((double)d - Math.Abs((double)d) * (double)T6PmoveSingle.DeltaMin);
        float backoffStored = (float)backoff;
        ps.Velocity.X = normal.X * backoffStored + ps.Velocity.X;
        ps.Velocity.Y = (float)((double)normal.Y * backoff + ps.Velocity.Y);
        ps.Velocity.Z = (float)((double)normal.Z * backoff + ps.Velocity.Z);
    }

    // The zombies-only gravity override at the top of PM_AirMove (0x008490db..0x008491c2). The per-client scale
    // table at 0x00bb6170 (62 floats, initialized to 1.0) comes through the hook.
    static void ZombieGravity(T6Pmove pm, IT6PmoveHooks hooks) =>
        ZombieGravity(pm.Ps, pm.Dvars.BgGravity, hooks.ZombieClientGravityScale);

    // The same body over its three inputs (the suite pmove-float-semantics drives it without a pmove host). The table is
    // read only for a client number below 62.
    internal static void ZombieGravity(T6PlayerState ps, float bgGravity, Func<int, float> clientGravityScale)
    {
        if ((ps.OtherFlags & 0x20) != 0)
        {
            ps.Gravity = T6PmoveMath.Cvttss2si(bgGravity * 0.3f); // 0x00abd120
            return;
        }
        if ((uint)ps.ClientNum >= 0x3e)
            return;
        float clientScale = clientGravityScale(ps.ClientNum);
        if (!(1.0f > clientScale))
            return;
        // Dvar_GetFloat(bg_gravity) * scale on the x87 stack (fmul 008491b6), then __ftol2_sse: the product is not
        // rounded to a float before the truncation.
        ps.Gravity = T6PmoveMath.Ftol((double)bgGravity * clientScale);
    }

    // PM_DoSlideAdjustments (server 0x00848210; source_part99.cpp:906).
    internal static void DoSlideAdjustments(T6PlayerState ps, T6Pml pml, T6MovementDvars dvars)
    {
        Vector3 normal = pml.GroundTrace.Normal;
        if ((pml.GroundTrace.Sflags & 2) != 0)
        {
            // Slide surface: accelerate down the flattened ground normal, then cap the speed.
            float inverse = T6PmoveMath.InverseLength(MathF.Sqrt(normal.Y * normal.Y + normal.X * normal.X));
            Vector3 slideDir = new(normal.X * inverse, normal.Y * inverse, inverse * 0.0f);
            T6PmoveShared.Accelerate(ps, pml, slideDir, dvars.PlayerSlidingWishspeed, WaterForceAccelerate, dvars);
            CapSpeed(ps, dvars.PlayerSlidingVelocityCap, normalizeWithGuard: true);
            return;
        }
        if ((ps.PmFlags & 0x40000000) == 0 || pml.GroundTrace.HitType == 0)
            return;
        // Slick player (pm_flags 0x40000000) on a hit surface. 1 / player_slick_invspeed is an x87 divide
        // (fld1; fdivrp) stored to float at 0x00848468.
        // t6mp (0x00941195..0x009411e2) keeps 1 / invspeed unrounded on the x87 stack for both products.
        double inverseSpeedExact = 1.0 / (double)dvars.PlayerSlickInvspeed;
        float inverseSpeed = (float)inverseSpeedExact;
        float cx = T6Arithmetic.IsClient ? (float)((double)ps.Velocity.X * inverseSpeedExact) : ps.Velocity.X * inverseSpeed;
        float cy = T6Arithmetic.IsClient ? (float)((double)ps.Velocity.Y * inverseSpeedExact) : ps.Velocity.Y * inverseSpeed;
        Vector3 d = T6PmoveMath.Normalize(new(normal.X, normal.Y, 0.0f));
        Vector3 slickDir = new((d.X * 2.0f + cx) * SlickBlend, (d.Y * 2.0f + cy) * SlickBlend,
            d.Z * 2.0f * SlickBlend);
        T6PmoveShared.Accelerate(ps, pml, slickDir, dvars.PlayerSlickWishspeed, dvars.PlayerSlickAccel, dvars);
        CapSpeed(ps, dvars.PlayerSlidingVelocityCap, normalizeWithGuard: false);
    }

    // The two speed caps of PM_DoSlideAdjustments. Retail compares the speed (not its square) against cap * cap
    // on the x87 stack (0x00848384..0x00848398 and 0x0084857f..0x00848593).
    static void CapSpeed(T6PlayerState ps, float cap, bool normalizeWithGuard)
    {
        Vector3 v = ps.Velocity;
        if (T6Arithmetic.IsClient)
        {
            // t6mp: sqrtss against the float cap * cap.
            if (!(MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z) > cap * cap))
                return;
        }
        else
        {
            double speed = Math.Sqrt((double)(v.X * v.X + v.Y * v.Y + v.Z * v.Z));
            if (!(speed > (double)cap * cap))
                return;
        }
        Vector3 unit;
        if (normalizeWithGuard)
        {
            // 0x0084839e..0x0084842d: an inlined normalize, (v * inverse) * cap per component.
            float inverse = T6PmoveMath.InverseLength(MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z));
            unit = new(v.X * inverse, v.Y * inverse, v.Z * inverse);
        }
        else
        {
            unit = T6PmoveMath.Normalize(v); // Vec3NormalizeTo (0x00448030)
        }
        ps.Velocity = new(unit.X * cap, unit.Y * cap, unit.Z * cap);
    }
}
