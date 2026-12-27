using System.Numerics;

namespace T6.Game;

/// <summary>What the ground/step routines need from the player besides the pmove state.</summary>
internal interface IT6GroundEnvironment
{
    /// <summary>pmoveHandlers[handler].isEntWalkable (G_IsEntWalkable 0x0059d260).</summary>
    bool IsEntWalkable(T6Pmove pm, int entityNum);
    /// <summary>BG_AnimScriptEvent(pm, scriptEvent, isContinue, force, &amp;pml-&gt;holdrand): the ground routines' events (the jump
    /// and the landing) pass isContinue 0 and force 1.</summary>
    int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force);
    /// <summary>BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(ps), perk).</summary>
    bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk);
    /// <summary>BG_CheckProne(ps, clientNum, origin, 15, 30, ps->proneDirection, &amp;torso, &amp;waist, 1, 1, 1,
    /// handler, PCT_CLIENT, 50) for PM_VerifyPronePosition.</summary>
    bool CheckProneAt(T6Pmove pm, Vector3 origin);
    T6MovementDvars Dvars { get; }
    /// <summary>The PM_Footsteps dvars (player_footstepsThreshhold, player_runThreshhold) PM_StepSlideMove's footstep tail reads.</summary>
    T6FootstepDvars FootstepDvars { get; }
}

/// <summary>
/// The GJK ground and step routines of bg_pmove / bg_slidemove: PM_playerTrace, PM_GroundTrace (with
/// PM_GroundTraceMissed, PM_CorrectAllSolid and PM_CrashLand), PM_SlideMove and PM_StepSlideMove.
/// </summary>
internal static class T6PmoveGround
{
    const float DeltaMin = 0.001f;                  // delta_min (0x00ea2ac8)
    const float GroundLift = 0.25f;                 // 0x00aba2b8
    const float MissedProbe = 64f;                  // 0x00abcc7c
    const float AlmostGround = 0.015625f;           // 0x00b86030
    const float StepSize = 18f;                     // 0x00ad3e5c
    const float ProneStepSize = 10f;                // 0x00ad1924
    const float StepUpMaxNormalZ = 0.9f;            // 0x00ab743c (0x3f666666)
    const float StepDownProbe = 9f;                 // 0x00ab6c78
    const float JumpHeight = 39f;                   // 0x00b85e70
    /// <summary>com_maxclients: hit ids below it are clients, which PM_StepSlideMove never stands on.</summary>
    const int MaxClients = 18;
    const int AnimEtJump = 3, AnimEtLand = 4;

    // CorrectSolidDeltas (0x00ab6c98).
    static readonly Vector3[] CorrectSolidDeltas =
    [
        new(0, 0, 1), new(-1, 0, 1), new(0, -1, 1), new(1, 0, 1), new(0, 1, 1), new(-1, 0, 0), new(0, -1, 0),
        new(1, 0, 0), new(0, 1, 0), new(0, 0, -1), new(-1, 0, -1), new(0, -1, -1), new(1, 0, -1), new(0, 1, -1),
        new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1), new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0),
        new(-1, 1, 0), new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
    ];

    // Dtp_SurfaceRemapTable (0x00bc5cd8), 64 dwords as the image holds them (entries 32+ are the next data).
    static readonly int[] DtpSurfaceRemap =
    [
        0, 3, 2, 4, 4, 2, 5, 2, 7, 5, 7, 6, 4, 1, 8, 2, 2, 2, 5, 4, 8, 3, 2, 2, 2, 2, 5, 5, 1, 5, 7, 0,
        11163308, 11163288, 11163272, 11163256, 11163308, 11163288, 11163272, 11163256, 11163308, 11163288,
        11163272, 11163256, 11163308, 11163288, 11163272, 11163256, 11163308, 11163288, 11163272, 11163256,
        -1867943718, 533667057, 1635078015, -683646139, -1867943718, 533667057, 1635078015, -683646139,
        11163308, 11163288, 11163272, 11163256,
    ];

    static T6GjkContext Gjk(T6Pmove pm) =>
        pm.Gjk ?? throw new InvalidOperationException("the GJK player traces need the t6.clipmap provider data");

    /// <summary>
    /// PM_playerTrace (server 0x00846d50): gjk_player_trace, then GlassSv_ClipMoveTrace. Dynamic glass is not
    /// ported, so the glass clip adds nothing.
    /// </summary>
    internal static void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, Vector3 start, Vector3 mins, Vector3 maxs,
        Vector3 end, int passEntityNum, int contentMask) =>
        T6GjkTrace.PlayerTrace(Gjk(pm), results, start, mins, maxs, end, passEntityNum, contentMask);

    /// <summary>PM_AddTouchEnt (server 0x00846e50).</summary>
    internal static void AddTouchEnt(T6Pmove pm, int entityNum)
    {
        if (entityNum == 0x3fe || pm.Numtouch == 0x20)
            return;
        for (int i = 0; i < pm.Numtouch; ++i)
            if (pm.Touchents[i] == entityNum)
                return;
        pm.Touchents[pm.Numtouch++] = entityNum;
    }

    static int HitEntity(T6GjkTraceResult trace) => trace.HitType switch
    {
        T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass => 0x3fe,
        T6TraceHitType.Entity => trace.HitId,
        _ => 0x3ff,
    };

    // BG_AddPredictableEventToPlayerstate (0x00842680): event 0 is dropped.
    static void AddEvent(T6PlayerState ps, int newEvent, int parm)
    {
        if (newEvent != 0)
            T6PmoveEvents.AddPredictableEvent(ps, newEvent, parm);
    }

    // Dtp_CalcSurfaceType (0x00833350).
    internal static int DtpSurfaceType(T6Pmove pm, T6Pml pml)
    {
        uint sflags = pml.GroundTrace.Sflags;
        if ((sflags & 0x2000) != 0)
            return DtpSurfaceRemap[0];
        int type = (int)((int)sflags >> 0x14 & 0x3f);
        if (pm.Ps.Waterlevel != 0)
            type = 0x14;
        return DtpSurfaceRemap[type];
    }

    /// <summary>PM_GroundTrace (server 0x0084a800).</summary>
    internal static void GroundTrace(T6Pmove pm, T6Pml pml, IT6GroundEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6GjkContext gjk = Gjk(pm);
        var trace = new T6GjkTraceResult { Fraction = 0f };
        ps.GroundType = 0;
        Vector3 start = ps.Origin;
        float drop = 1f;
        if ((ps.EFlags & 0x300) == 0)
        {
            start.Z = ps.Origin.Z + GroundLift;
            drop = GroundLift;
        }
        Vector3 end = new(start.X, start.Y, ps.Origin.Z - drop);
        T6GjkTrace.GroundTrace(gjk, trace, start, pm.Mins, pm.Maxs, end, ps.ClientNum, unchecked((int)pm.Tracemask));
        pml.GroundTrace.CopyFrom(trace);
        ps.GroundType = trace.Sflags >> 0x14 & 0x3f;
        if ((pml.GroundTrace.Sflags & 2) == 0)
        {
            ps.PmFlags &= 0xffbfffff;
            if (ps.SlideTime != 0)
            {
                ps.SlideTime = 0;
                T6PmoveEvents.AddPredictableEvent(ps, 8, 0);
                if (pm.Handler == 1)
                    T6PmoveEvents.AddPredictableEvent(ps, 0xda, DtpSurfaceType(pm, pml));
            }
        }
        else
        {
            ps.PmFlags |= 0x400000;
            if (ps.SlideTime == 0)
            {
                ps.SlideTime = pm.Cmd.ServerTime;
                T6PmoveEvents.AddPredictableEvent(ps, 9, 0);
                if (pm.Handler == 1)
                    T6PmoveEvents.AddPredictableEvent(ps, 0xd9, DtpSurfaceType(pm, pml));
            }
        }
        // gjk traces always report allsolid false (fill_results), so PM_CorrectAllSolid is not reached here.
        if (trace.AllSolid && !CorrectAllSolid(pm, pml, trace))
            return;
        if (!env.IsEntWalkable(pm, trace.HitId))
            trace.Walkable = false;
        if (trace.StartSolid)
        {
            start.Z = ps.Origin.Z - DeltaMin;
            T6GjkTrace.GroundTrace(gjk, trace, start, pm.Mins, pm.Maxs, end, ps.ClientNum,
                unchecked((int)pm.Tracemask));
            if (trace.StartSolid)
            {
                ps.GroundEntityNum = HitEntity(trace);
                pml.GroundPlane = 1;
                pml.AlmostGroundPlane = 1;
                pml.Walking = trace.Walkable ? 1 : 0;
                return;
            }
            pml.GroundTrace.CopyFrom(trace);
        }
        if (trace.Fraction == 1f)
        {
            GroundTraceMissed(pm, pml, env);
            return;
        }
        if (!trace.Walkable)
        {
            ps.GroundEntityNum = 0x3ff;
            pml.GroundPlane = 1;
            pml.AlmostGroundPlane = 1;
            pml.Walking = 0;
            ps.PmFlags &= 0xffffbfff;
            ps.JumpOriginZ = 0f;
            return;
        }
        pml.GroundPlane = 1;
        pml.AlmostGroundPlane = 1;
        pml.Walking = 1;
        if (ps.GroundEntityNum == 0x3ff)
            CrashLand(pm, pml, env);
        int hit = HitEntity(trace);
        ps.GroundEntityNum = hit;
        AddTouchEnt(pm, hit);
    }

    /// <summary>PM_GroundTraceMissed (server 0x0084a6a0).</summary>
    internal static void GroundTraceMissed(T6Pmove pm, T6Pml pml, IT6GroundEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        var trace = new T6GjkTraceResult();
        Vector3 origin = ps.Origin;
        if (ps.GroundEntityNum == 0x3ff)
        {
            Vector3 end = new(origin.X, origin.Y, origin.Z - 1f);
            PlayerTrace(pm, trace, origin, pm.Mins, pm.Maxs, end, ps.ClientNum, unchecked((int)pm.Tracemask));
            pml.AlmostGroundPlane = trace.Fraction != 1f ? 1 : 0;
        }
        else
        {
            Vector3 end = new(origin.X, origin.Y, origin.Z - MissedProbe);
            PlayerTrace(pm, trace, origin, pm.Mins, pm.Maxs, end, ps.ClientNum, unchecked((int)pm.Tracemask));
            if (trace.Fraction == 1f)
            {
                if ((ps.PmFlags & 0x200000) == 0)
                    env.AnimScriptEvent(pm, pml, AnimEtJump, 0, 1);
                pml.AlmostGroundPlane = 0;
            }
            else
            {
                bool almost = AlmostGround > trace.Fraction;
                pml.AlmostGroundPlane = almost ? 1 : 0;
                if (!almost && (ps.PmFlags & 0x200000) == 0)
                    env.AnimScriptEvent(pm, pml, AnimEtJump, 0, 1);
            }
        }
        ps.GroundEntityNum = 0x3ff;
        pml.GroundPlane = 0;
        pml.Walking = 0;
    }

    /// <summary>PM_CorrectAllSolid (server 0x0084a3d0).</summary>
    internal static bool CorrectAllSolid(T6Pmove pm, T6Pml pml, T6GjkTraceResult trace)
    {
        T6PlayerState ps = pm.Ps;
        Vector3 point = default;
        foreach (Vector3 delta in CorrectSolidDeltas)
        {
            point = new(delta.X + ps.Origin.X, delta.Y + ps.Origin.Y, delta.Z + ps.Origin.Z);
            T6GjkTrace.PlayerTrace(Gjk(pm), trace, point, pm.Mins, pm.Maxs, point, ps.ClientNum,
                unchecked((int)pm.Tracemask));
            if (!trace.StartSolid)
                goto Found;
        }
        ps.GroundEntityNum = HitEntity(trace);
        pml.GroundPlane = 0;
        pml.AlmostGroundPlane = 0;
        pml.Walking = 0;
        ps.PmFlags &= 0xffffbfff;
        ps.JumpOriginZ = 0f;
        return false;
    Found:
        ps.Origin = point;
        Vector3 end = new(point.X, point.Y, ps.Origin.Z - 1f - GroundLift);
        PlayerTrace(pm, trace, ps.Origin, pm.Mins, pm.Maxs, end, ps.ClientNum, unchecked((int)pm.Tracemask));
        pml.GroundTrace.CopyFrom(trace);
        float f = trace.Fraction;
        ps.Origin = new((end.X - ps.Origin.X) * f + ps.Origin.X, (end.Y - ps.Origin.Y) * f + ps.Origin.Y,
            (end.Z - ps.Origin.Z) * f + ps.Origin.Z);
        return true;
    }

    /// <summary>
    /// PM_CrashLand's damage from the fall delta (server 0x0084a012..0x0084a071, t6mp 0x00941886..0x0094190a): 0 up to 128, 100 from 300,
    /// the linear percentage between.
    /// </summary>
    internal static int FallDamage(float delta)
    {
        if (!(delta > 128f))
            return 0;
        if (!(300f > delta))
            return 100;
        // Server (0x0084a03a): (delta - 128) * (1 / 172) * 100 in floats. t6mp (0x009418c0..0x009418e9): the numerator is stored as a
        // float, the divisor 300 - 128 and the quotient are doubles, truncated by __ftol2.
        int x = T6Arithmetic.IsClient
            ? (int)((double)(delta - 128f) / ((double)300f - (double)128f) * 100.0)
            : T6PmoveMath.Cvttss2si((delta - 128f) * 0.0058139535f * 100f);
        return x >= 100 ? 100 : x > 0 ? x : 0;
    }

    /// <summary>PM_CrashLand (server 0x00849f50): landing damage, slowdown and the land events.</summary>
    internal static void CrashLand(T6Pmove pm, T6Pml pml, IT6GroundEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if (ps.Waterlevel == 4)
            return;
        float g = (float)ps.Gravity;
        float ng = -g;
        float a = ng * 0.5f;
        float pv = pml.PreviousVelocity.Z;
        float disc = pv * pv - (pml.PreviousOrigin.Z - ps.Origin.Z) * (a * 4f);
        if (0f > disc)
            return;
        float t = (-pv - MathF.Sqrt(disc)) / (a * 2f);
        float vel = (t * ng + pv) * -1f;
        float delta = vel * vel / (g * 2f);
        int damage = FallDamage(delta);
        // Dtp_AdjustDamage (0x008333e0) acts only while diving (dtp and pm_flags 0x200000).
        damage = T6Dtp.AdjustDamage(ps, delta, damage, env.Dvars);
        bool zombies = (pm.SessionModeState & 0x10) != 0;
        // Zombies: no damage under reduced gravity (ps->gravity < (int)bg_gravity, __ftol2_sse truncation).
        if (zombies && ps.Gravity < (int)env.Dvars.BgGravity)
            damage = 0;
        if ((ps.Perks0 >> 0xe & 1) != 0 || env.ViewmodelWeaponHasPerk(ps, 0xe))
            damage = 0;
        // Zombies: BG_HasPerk(ps, 0x19) (0x00428d00) caps the damage at 1.
        if (zombies && ((ps.Perks0 >> 0x19 & 1) != 0 || env.ViewmodelWeaponHasPerk(ps, 0x19)) && damage > 0)
            damage = 1;
        if ((pml.GroundTrace.Sflags & 1) != 0 || ps.PmType >= 10)
            damage = 0;
        if (ps.Waterlevel >= 2)
            damage = T6PmoveMath.Cvttss2si((float)damage * 0.5f);
        int landParm;
        if (!(delta > 12f))
            landParm = 0;
        else
        {
            landParm = T6PmoveMath.Cvttss2si(((delta - 12f) * 0.03846154f + 1f) * 4f);
            if (landParm > 0x18)
                landParm = 0x18;
            if ((ps.PmFlags & 0x200000) == 0)
                env.AnimScriptEvent(pm, pml, AnimEtLand, 0, 1);
        }
        uint sflags = pml.GroundTrace.Sflags;
        // The land event parm, and PM_Hard/DamageLandingForSurface's offset: 0 for sflags 0x2000, else the surface
        // type, 0x14 in water.
        int surface = (sflags & 0x2000) != 0 ? 0 : ps.Waterlevel != 0 ? 0x14 : (int)((int)sflags >> 0x14 & 0x3f);
        if (damage == 0)
        {
            if (!(delta > 4f))
                return;
            if (8f > delta)
            {
                T6PmoveEvents.AddPredictableEvent(ps, 0x82, surface);
                return;
            }
            if (12f > delta)
            {
                T6PmoveEvents.AddPredictableEvent(ps, 0x81, surface);
                return;
            }
            ps.Velocity *= 0.67f;
            // PM_HardLandingForSurface (0x00849ef0).
            AddEvent(ps, surface + 0x89, landParm);
            return;
        }
        float scale = 0.67f;
        if (damage < 100 && (ps.PmFlags & 0x40000000) == 0 && (sflags & 2) == 0)
        {
            int time = damage * 0x23 + 500;
            if (time > 2000)
            {
                scale = 0.2f;
                time = 2000;
            }
            else if (time > 500)
                scale = time >= 1500 ? 0.2f : 0.5f - ((float)time - 500f) * DeltaMin * 0.3f;
            else
                scale = 0.5f;
            ps.PmTime = time;
            ps.PmFlags |= 0x80;
        }
        ps.Velocity = new(ps.Velocity.X * scale, ps.Velocity.Y * scale, ps.Velocity.Z * scale);
        // PM_DamageLandingForSurface (0x00849f20).
        AddEvent(ps, surface + 0xa9, damage);
    }

    /// <summary>setup_player_gjk_slide_move_input (server 0x008560d0).</summary>
    static T6GjkSlideMoveInput SlideInput(T6Pmove pm, T6Pml pml, int gravity) => new()
    {
        Position = pm.Ps.Origin,
        Velocity = pm.Ps.Velocity,
        Gravity = pm.Ps.Gravity,
        HasGravity = gravity != 0,
        Mins = pm.Mins,
        Maxs = pm.Maxs,
        Tracemask = unchecked((int)pm.Tracemask),
        ClientNum = pm.Ps.ClientNum,
        Frametime = pml.Frametime,
        DoStepDown = gravity == 0 && pml.GroundPlane != 0 && (pm.Ps.PmFlags & T6PmFlags.Ladder) == 0,
        // player_gjk_slide_move_input_t::custom_process: PM_AddTouchEnt of the hit (world: nothing), no glass.
        CustomProcess = _ => AddTouchEnt(pm, 0x3fe),
    };

    /// <summary>PM_SlideMove (server 0x00856140).</summary>
    internal static int SlideMove(T6Pmove pm, T6Pml pml, int gravity)
    {
        int result = T6GjkSlideMove.SlideMove(Gjk(pm), SlideInput(pm, pml, gravity), out T6GjkSlideMoveOutput output);
        pm.Ps.Origin = output.NewPosition;
        pm.Ps.Velocity = output.NewVelocity;
        return result;
    }

    /// <summary>PM_StepSlideMove (server 0x008561d0).</summary>
    internal static void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity, IT6GroundEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        var trace = new T6GjkTraceResult { Fraction = 0f };
        float stepDown = 0f;                  // local_dc
        bool jumpStep = false;                // local_e8
        bool grounded;                        // local_e4
        uint flags = ps.PmFlags;
        if ((flags & T6PmFlags.Ladder) != 0)
            goto ClearJump;
        if (pml.GroundPlane != 0)
            grounded = true;
        else
        {
            grounded = false;
            if ((flags & T6PmFlags.Jumped) != 0 && ps.PmTime != 0)
                goto ClearJump;
        }
        goto Move;
    ClearJump:
        grounded = false;
        ps.JumpOriginZ = 0f;
        ps.PmFlags = flags & 0xffffbfff;
    Move:
        Vector3 startOrigin = ps.Origin;      // local_c0
        Vector3 startVelocity = ps.Velocity;  // local_a8
        int moved = T6GjkSlideMove.SlideMove(Gjk(pm), SlideInput(pm, pml, gravity), out T6GjkSlideMoveOutput output);
        ps.Origin = output.NewPosition;
        ps.Velocity = output.NewVelocity;
        if (moved == 0 && ps.PmType == 7 && (ps.PmFlags & 0x400000) != 0)
            return;
        float stepSize = (ps.PmFlags & T6PmFlags.Prone) != 0 ? ProneStepSize : StepSize;   // local_e0
        if (ps.GroundEntityNum == 0x3ff)
        {
            if ((ps.PmFlags & T6PmFlags.Jumped) != 0 && ps.PmTime != 0)
            {
                ps.PmFlags &= 0xffffbfff;
                ps.JumpOriginZ = 0f;
            }
            if (moved == 0 || (ps.PmFlags & T6PmFlags.Jumped) == 0 || !JumpStepHeight(ps, startOrigin, env.Dvars, ref stepSize))
            {
                if ((ps.PmFlags & T6PmFlags.Ladder) == 0 || !(ps.Velocity.Z > 0f))
                    return;
            }
            else
            {
                if (1f > stepSize)
                    return;
                jumpStep = true;
            }
        }
        Vector3 slideOrigin = ps.Origin;      // local_cc
        Vector3 slideVelocity = ps.Velocity;  // local_b4
        float dx = slideOrigin.X - startOrigin.X, dy = slideOrigin.Y - startOrigin.Y;
        if (moved != 0 || (pml.GroundPlane != 0 && StepUpMaxNormalZ > pml.GroundTrace.Normal.Z))
        {
            float up = stepSize + 1f;
            Vector3 top = new(startOrigin.X, startOrigin.Y, up + startOrigin.Z);
            PlayerTrace(pm, trace, startOrigin, pm.Mins, pm.Maxs, top, ps.ClientNum, unchecked((int)pm.Tracemask));
            stepDown = up * trace.Fraction - 1f;
            if (1f > stepDown)
                stepDown = 0f;
            else
            {
                ps.Origin = new(top.X, top.Y, startOrigin.Z + stepDown);
                ps.Velocity = startVelocity;
                SlideMove(pm, pml, gravity);
            }
        }
        if (grounded || stepDown != 0f)
        {
            Vector3 down = new(ps.Origin.X, ps.Origin.Y, ps.Origin.Z - stepDown);
            if (grounded)
                down.Z -= StepDownProbe;
            T6GjkTrace.GroundTrace(Gjk(pm), trace, ps.Origin, pm.Mins, pm.Maxs, down, ps.ClientNum,
                unchecked((int)pm.Tracemask));
            int hit = HitEntity(trace);
            if (hit < MaxClients)
            {
                ps.Origin = slideOrigin;
                ps.Velocity = slideVelocity;
                return;
            }
            if (1f > trace.Fraction)
            {
                if (!trace.Walkable)
                {
                    ps.Origin = slideOrigin;
                    ps.Velocity = slideVelocity;
                    return;
                }
                float f = trace.Fraction;
                ps.Origin = new((down.X - ps.Origin.X) * f + ps.Origin.X, (down.Y - ps.Origin.Y) * f + ps.Origin.Y,
                    (down.Z - ps.Origin.Z) * f + ps.Origin.Z);
                ps.Velocity = T6PmoveMath.ProjectVelocity(ps.Velocity, trace.Normal);
            }
            else if (stepDown != 0f)
                ps.Origin.Z -= stepDown;
        }
        float steppedProgress = (ps.Origin.Y - startOrigin.Y) * startVelocity.Y + (ps.Origin.X - startOrigin.X) * startVelocity.X;
        float slideProgress = dy * startVelocity.Y + dx * startVelocity.X;
        slideProgress += DeltaMin;
        bool revert = slideProgress >= steppedProgress;
        if (!revert)
        {
            if (!jumpStep)
                goto Prone;
            revert = !(ps.JumpOriginZ + JumpHeight > ps.Origin.Z);
        }
        if (revert)
        {
            ps.Origin = slideOrigin;
            ps.Velocity = slideVelocity;
            if (grounded)
            {
                Vector3 down = new(ps.Origin.X, ps.Origin.Y, ps.Origin.Z - StepDownProbe);
                PlayerTrace(pm, trace, ps.Origin, pm.Mins, pm.Maxs, down, ps.ClientNum, unchecked((int)pm.Tracemask));
                if (1f > trace.Fraction)
                {
                    float f = trace.Fraction;
                    ps.Origin = new((down.X - ps.Origin.X) * f + ps.Origin.X, (down.Y - ps.Origin.Y) * f + ps.Origin.Y,
                        (down.Z - ps.Origin.Z) * f + ps.Origin.Z);
                    ps.Velocity = T6PmoveMath.ProjectVelocity(ps.Velocity, trace.Normal);
                }
            }
        }
        if (jumpStep)
            T6Jump.ClampVelocity(ps, slideOrigin);
    Prone:
        if (!grounded || ps.PmType >= 10 || !VerifyPronePosition(pm, startOrigin, startVelocity, env))
            return;
        float rise = ps.Origin.Z - slideOrigin.Z;
        if (!(MathF.Abs(rise) > 0.5f))
            return;
        // fld float; fadd qword 2^-30; fistp (round to nearest even at 53-bit precision).
        int step = (int)Math.Round((double)rise + 9.313225746154785e-10, MidpointRounding.ToEven);
        if (step == 0)
            return;
        if (pm.ViewChangeTime < ps.CommandTime || ps.CommandTime + 1000 < pm.ViewChangeTime)
        {
            pm.ViewChange = ps.Origin.Z - slideOrigin.Z + pm.ViewChange;
            pm.ViewChangeTime = ps.CommandTime;
        }
        SmoothLandingVelocity(pm, startOrigin, stepSize);
        int magnitude = Math.Abs(step);
        if (magnitude > 3 && ps.GroundEntityNum != 0x3ff)
        {
            int bob = magnitude / 2;
            if (bob > 4)
                bob = 4;
            int old = ps.BobCycle;
            ps.BobCycle = T6PmoveMath.Cvttss2si((float)bob * 1.25f + 7f + (float)old) & 0xff;
            // PM_StepSlideMove tail (retail bg_slidemove.cpp:1933-1935): PM_ShouldMakeFootsteps on the new bob cycle, then
            // PM_FootstepEvent when the cycle crossed a 64-step boundary.
            bool footStep = T6Footsteps.ShouldMakeFootsteps(pm, env.FootstepDvars);
            if (((ps.BobCycle ^ old) & unchecked((int)0xffffffc0)) != 0)
                T6Footsteps.FootstepEvent(pm, pml, footStep, env.FootstepDvars);
        }
    }

    /// <summary>
    /// PM_StepSlideMove's stair smoothing (server 0x00856a0f..0x00856a6f, t6mp 0x005d9d9c..0x005d9e12): scales the velocity by
    /// (1 - |dz| / stepSize) * 0.8 + 0.2 and stores the horizontal speed in pm->xyspeed.
    /// </summary>
    internal static void SmoothLandingVelocity(T6Pmove pm, Vector3 startOrigin, float stepSize)
    {
        T6PlayerState ps = pm.Ps;
        float lowScale = BitConverter.UInt32BitsToSingle(0x3f4ccccd), lowBias = BitConverter.UInt32BitsToSingle(0x3e4ccccc);
        float dz = MathF.Abs(ps.Origin.Z - startOrigin.Z);
        if (T6Arithmetic.IsClient)
        {
            // t6mp (0x005d9d9c..0x005d9df0): every step of the scale is a float (divss, subss, mulss, addss) and so is each product.
            float scaleF = (1f - dz / stepSize) * lowScale + lowBias;
            ps.Velocity = new(ps.Velocity.X * scaleF, ps.Velocity.Y * scaleF, ps.Velocity.Z * scaleF);
        }
        else
        {
            // Server (0x00856a0f..0x00856a4c), x87 at 53-bit precision: (1 - |dz| / stepSize) * 0.8f + 0.2f, then each velocity
            // product rounds to float.
            double scale = (1.0 - (double)dz / stepSize) * lowScale + (double)lowBias;
            ps.Velocity = new((float)(ps.Velocity.X * scale), (float)(ps.Velocity.Y * scale), (float)(ps.Velocity.Z * scale));
        }
        float horizontal = ps.Velocity.Y * ps.Velocity.Y + ps.Velocity.X * ps.Velocity.X;
        pm.Xyspeed = (float)Math.Sqrt(horizontal);
    }

    // Jump_GetStepHeight (0x00837b20): the step size is written only when it returns true.
    static bool JumpStepHeight(T6PlayerState ps, Vector3 origin, T6MovementDvars dvars, ref float stepSize)
    {
        if (!T6Jump.GetStepHeight(ps, origin, dvars, out float height))
            return false;
        stepSize = height;
        return true;
    }

    /// <summary>PM_VerifyPronePosition (server 0x00855de0).</summary>
    internal static bool VerifyPronePosition(T6Pmove pm, Vector3 startOrigin, Vector3 startVelocity,
        IT6GroundEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Prone) == 0)
            return true;
        if (env.CheckProneAt(pm, ps.Origin))
            return true;
        Vector3 origin = ps.Origin, velocity = ps.Velocity;
        ps.Origin = startOrigin;
        ps.Velocity = startVelocity;
        if (env.CheckProneAt(pm, ps.Origin))
            return false;
        ps.Origin = origin;
        ps.Velocity = velocity;
        return true;
    }
}
