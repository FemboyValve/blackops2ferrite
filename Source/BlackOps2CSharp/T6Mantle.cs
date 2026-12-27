using System.Numerics;

namespace T6.Game;

/// <summary>
/// MantleResults (ghidra_types.h:47320): dir, startPos, ledgePos, endPos, flags, entityNum, duration.
/// flags: 1 over (SURF_MANTLEOVER), 2 on (SURF_MANTLEON), 4 ledge blocks a standing hull,
/// 8 end position fits a standing hull, 0x10 available, 0x20 mount surface, 0x80 mount available,
/// 0x1000 hatch, 0x2000 mantle-reduction perk.
/// </summary>
internal struct T6MantleResults
{
    public Vector3 Dir;
    public Vector3 StartPos;
    public Vector3 LedgePos;
    public Vector3 EndPos;
    public int Flags;
    public int EntityNum;
    public int Duration;
}

/// <summary>
/// Mantling: Mantle_Check, Mantle_FindMantleSurface, Mantle_CheckLedge, Mantle_CalcEndPos,
/// Mantle_Start, Mantle_Move, Mantle_CapView, the transition table and the XAnim timeline.
/// Mantle surfaces carry CONTENTS_MANTLE (0x1000000) and one of SURF_MANTLEON (0x4000000),
/// SURF_MANTLEOVER (0x8000000) or SURF_MOUNT (0x10000000).
/// </summary>
internal static class T6Mantle
{
    internal const uint ContentsMantle = 0x1000000;
    internal const uint SurfMantleOn = 0x4000000;
    internal const uint SurfMantleOver = 0x8000000;
    internal const uint SurfMount = 0x10000000;

    /// <summary>MantleAnimTransition s_mantleTrans[7] (server 00bb5558): upAnimIndex, overAnimIndex, height.</summary>
    internal static readonly (int Up, int Over, float Height)[] Transitions =
    [
        (1, 8, 57f), (2, 8, 51f), (3, 9, 45f), (4, 9, 39f), (5, 9, 33f), (6, 10, 27f), (7, 10, 21f),
    ];

    /// <summary>s_mantleAnimNames[11] (server 00bb5064).</summary>
    internal static readonly string[] AnimNames =
    [
        "mp_mantle_root", "mp_mantle_up_57", "mp_mantle_up_51", "mp_mantle_up_45", "mp_mantle_up_39",
        "mp_mantle_up_33", "mp_mantle_up_27", "mp_mantle_up_21", "mp_mantle_over_high",
        "mp_mantle_over_mid", "player_mantle_over_low",
    ];

    /// <summary>Mantle_CheckLedge heights, tried in order (bg_mantle:270-278).</summary>
    internal static readonly float[] LedgeHeights =
    [
        60f, // ACTOR_PLAYER_PUSH_MIN_SPEED @00abcca0
        40f, // TEST_bullet_step @00ad8e64
        20f, // DCONSTturret_placement_feet_trace_dist_z @00ab7340
    ];

    const int AnimMtMantleRoot = 8;     // ANIM_MT_MANTLE_ROOT
    const int AnimEtJump = 3;           // ANIM_ET_JUMP
    const float PlayerRadius = 15f;     // playerMaxs.x / ACTOR_NEAR_NODE_DIST @00abcc88
    const float PlayerHeight = 70f;     // playerMaxs.z @00ab6c5c
    const float ForwardProbe = 16f;     // DCONSTcompassObjectiveIconWidthZombie @00ad3e70
    const float LedgeDropTop = 18f;     // DCONSTcompassObjectiveIconWidth @00ad3e5c
    const float ProneHeight = 30f;      // gunnerXYradius @00ea2960
    const float CrouchHeight = 50f;     // DCONSTriotshield_placement_maxs @00ab6ae4
    const float OverForward = 31f;      // __real_41f80000
    const float VerticalNormal = 1e-4f; // [0xb0326c]
    static readonly Vector3 PlayerMins = new(-15f, -15f, 0f);
    static readonly Vector3 PlayerMaxs = new(15f, 15f, 70f);

    // ===== Mantle_FindTransition (server 00838a40; source_part84.cpp:2513) =====
    internal static int FindTransition(float curHeight, float goalHeight)
    {
        float delta = goalHeight - curHeight;
        float best = MathF.Abs(Transitions[0].Height - delta);
        int index = 0;
        for (int i = 1; i < Transitions.Length; ++i)
        {
            float distance = MathF.Abs(Transitions[i].Height - delta);
            if (distance < best)
            {
                index = i;
                best = distance;
            }
        }
        return index;
    }

    /// <summary>(int)((float)numframes / framerate * 1000) (e.g. Mantle_GetDuration 0083b020).</summary>
    internal static int AnimLength(IT6MantleAnims anims, int animIndex) =>
        (int)(((float)anims.NumFrames(animIndex) / anims.Framerate(animIndex)) * 1000f);

    // ===== Mantle_GetUpLength (server 008387c0; source_part84.cpp:2593) =====
    internal static int GetUpLength(T6PlayerState ps, IT6MantleAnims anims, T6MovementDvars dvars)
    {
        int length = AnimLength(anims, Transitions[ps.MantleTransIndex].Up);
        if ((ps.MantleStateFlags & 0x2000) == 0)
            return length;
        return (int)((float)length * dvars.PerkMantleReduction);
    }

    static int OverLength(T6PlayerState ps, IT6MantleAnims anims) =>
        (ps.MantleStateFlags & 1) == 0 ? 0 : AnimLength(anims, Transitions[ps.MantleTransIndex].Over);

    // ===== Mantle_GetDuration (server 0083b020; bg_mantle:455) =====
    internal static int GetDuration(T6PlayerState ps, IT6MantleAnims anims, T6MovementDvars dvars) =>
        (ps.MantleStateFlags & 1) == 0
            ? GetUpLength(ps, anims, dvars)
            : GetUpLength(ps, anims, dvars) + AnimLength(anims, Transitions[ps.MantleTransIndex].Over);

    // ===== Mantle_GetMantleFrac (server 0083b080; bg_mantle:478) =====
    internal static float GetMantleFrac(T6PlayerState ps, IT6MantleAnims anims, T6MovementDvars dvars) =>
        (float)ps.MantleTimer / (float)(GetUpLength(ps, anims, dvars) + OverLength(ps, anims));

    // ===== Mantle_GetAnimDelta (server 00838890; source_part84.cpp:2544) =====
    internal static Vector3 GetAnimDelta(T6PlayerState ps, int time, IT6MantleAnims anims,
        T6MovementDvars dvars)
    {
        int upLength = GetUpLength(ps, anims, dvars);
        int overLength = OverLength(ps, anims);
        var transition = Transitions[ps.MantleTransIndex];
        Vector3 delta;
        if (upLength < time)
        {
            Vector3 up = anims.AbsDeltaTranslation(transition.Up, 1f);
            delta = anims.AbsDeltaTranslation(transition.Over,
                (float)(time - upLength) / (float)overLength);
            delta = new(delta.X + up.X, delta.Y + up.Y, delta.Z + up.Z);
        }
        else
            delta = anims.AbsDeltaTranslation(transition.Up, (float)time / (float)upLength);
        // x87 fcos/fsin of yaw * (pi/180), stored to float.
        double radians = (double)(ps.MantleYaw * T6PmoveShared.DegToRad);
        float c = (float)Math.Cos(radians);
        float s = (float)Math.Sin(radians);
        float y = delta.Y;
        return new(delta.X * c - y * s, y * c + delta.X * s, delta.Z);
    }

    // ===== Mantle_IsWeaponEquipped (server 0083af50; bg_mantle:508) =====
    internal static bool IsWeaponEquipped(T6PlayerState ps, T6MovementDvars dvars)
    {
        if ((ps.PmFlags & T6PmFlags.Mantle) == 0)
            return false;
        return !(dvars.MantleEnable && (ps.MantleStateFlags & 0x40) == 0);
    }

    // ===== Mantle_IsWeaponInactive (server 0083af10; bg_mantle:537) =====
    internal static bool IsWeaponInactive(T6PlayerState ps, T6MovementDvars dvars) =>
        dvars.MantleEnable && (ps.PmFlags & T6PmFlags.Mantle) != 0 && (ps.MantleStateFlags & 0x40) == 0;

    // ===== Mantle_DoAnim (server 0083afa0; bg_mantle:423) =====
    internal static bool DoAnim(T6PlayerState ps, T6MovementDvars dvars) =>
        dvars.MantleWeaponAnimHeight < Transitions[ps.MantleTransIndex].Height;

    // ===== Mantle_Check (server 0083a860; bg_mantle:186) =====
    internal static void Check(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        T6MovementDvars dvars = env.Dvars;
        pm.Ps.MantleStateFlags &= unchecked((int)0xfffffeff);
        pm.Ps.MountAvailable = false;
        if (!dvars.MantleEnable)
            return;
        T6PlayerState ps = pm.Ps;
        ps.MantleStateFlags &= unchecked((int)0xffffff6f);
        if (9 < ps.PmType)
            return; // "Mantle Failed: Player is dead"
        if ((ps.PmFlags & T6PmFlags.Mantle) != 0)
            return; // "Mantle Failed: Player already mantling"
        if ((ps.EFlags & 0xc) != 0)
            return; // "Mantle Failed: Player not standing"; Mount_CheckProne (prone bipod) not ported.
        if (HatchCheck(pm, pml, env))
            return;
        if (!FindMantleSurface(pm, pml, out T6Trace trace, out Vector3 mantleDir, env))
            return;
        var results = new T6MantleResults
        {
            Dir = mantleDir,
            StartPos = ps.Origin,
        };
        if ((trace.Sflags & SurfMantleOver) == 0)
        {
            if ((trace.Sflags & SurfMantleOn) != 0)
                results.Flags |= 2;
        }
        else
            results.Flags |= 1;
        if ((trace.Sflags & SurfMount) != 0)
            results.Flags |= 0x20;
        foreach (float height in LedgeHeights)
            if (CheckLedge(pm, ref results, height, env))
                return;
    }

    // ===== Hatch_Check (server 00839e20; bg_mantle:13) =====
    // Zombies only (sSessionModeState & 0x10). The hatch surface search and Hatch_CheckHatch run
    // through the environment; on failure retail clears mantleState.flags 0x800.
    static bool HatchCheck(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        if (!env.ZombieSessionMode)
            return false;
        if (env.HatchCheck(pm, pml))
            return true;
        pm.Ps.MantleStateFlags &= unchecked((int)0xfffff7ff);
        return false;
    }

    // Paired ZM004c3a90 / 0093c010 / 0093d180. A surface hit suppresses
    // ordinary mantle even when the release-to-arm hatch input has not started it.
    internal static bool CheckHatchSurface(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env)
    {
        if (!env.ZombieSessionMode) return false;
        float up = env.Dvars.HatchMantleUp, forward = env.Dvars.HatchMantleFwd;
        float radius = env.Dvars.MantleCheckRadius;
        var mins = new Vector3(-radius, -radius, up * 2f + 0f);
        var maxs = new Vector3(radius, radius, PlayerHeight);
        float length = MathF.Sqrt((pml.Up.Y * pml.Up.Y + pml.Up.X * pml.Up.X) + pml.Up.Z * pml.Up.Z);
        float scale = 1f / (0f <= -length ? 1f : length);
        Vector3 direction = pml.Up * scale;
        Vector3 start = pm.Ps.Origin - direction * 10f;
        Vector3 end = direction * up + pm.Ps.Origin;
        T6Trace trace = env.Trace(pm, start, mins, maxs, end, pm.Ps.ClientNum, ContentsMantle);
        if (trace.StartSolid || trace.AllSolid || trace.Fraction == 1f ||
            (trace.Sflags & (SurfMantleOn | SurfMantleOver | SurfMount)) == 0)
        {
            pm.Ps.MantleStateFlags &= unchecked((int)0xfffff7ff);
            return false;
        }
        // Native's normalized surface direction is overwritten by view-forward
        // before constructing the final hatch result.
        Vector3 surface = (end - start) * trace.Fraction + start;
        float horizontal = MathF.Sqrt(pml.Forward.Y * pml.Forward.Y + pml.Forward.X * pml.Forward.X);
        float horizontalScale = 1f / (0f <= -horizontal ? 1f : horizontal);
        Vector3 dir = new(pml.Forward.X * horizontalScale, pml.Forward.Y * horizontalScale, horizontalScale * 0f);
        Vector3 ledge = new(dir.X * forward + surface.X, dir.Y * forward + surface.Y,
            dir.Z * forward + (surface.Z + (up + 77f)));
        var results = new T6MantleResults { StartPos = pm.Ps.Origin, Dir = dir,
            LedgePos = ledge, EndPos = ledge, Flags = 0x1000 };
        bool pressed = (pm.Cmd.ButtonBits0 & 0x200000) != 0;
        if (!pressed)
        {
            pm.Ps.MantleStateFlags |= 0x1800;
            results.Flags |= 0x800;
        }
        if ((pm.Ps.MantleStateFlags & 0x800) != 0 && pressed)
        {
            results.Flags |= 0xa;
            Start(pm, pm.Ps, ref results, env);
        }
        return true;
    }

    // ===== Mantle_FindMantleSurface (server 0083a4b0; source_part84.cpp:2363) =====
    internal static bool FindMantleSurface(T6Pmove pm, T6Pml pml, out T6Trace trace,
        out Vector3 mantleDir, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = env.Dvars;
        mantleDir = default;
        float radius = dvars.MantleCheckRadius;
        Vector3 maxs = new(radius, radius, PlayerHeight);
        Vector3 mins = new(-radius, -radius, 0f);
        float back = PlayerRadius - radius;
        float range = (dvars.AdjustmentTu(env.ZombieSessionMode) ? dvars.MantleCheckRangeMp
            : dvars.MantleCheckRange) + back;
        float fx = pml.Forward.X, fy = pml.Forward.Y;
        float inv = T6PmoveShared.InverseLength(fy * fy + fx * fx, out _);
        float negBack = -back;
        Vector3 start = new(fx * inv * negBack + ps.Origin.X, fy * inv * negBack + ps.Origin.Y,
            inv * 0f * negBack + ps.Origin.Z);
        Vector3 end = new(fx * inv * range + ps.Origin.X, fy * inv * range + ps.Origin.Y,
            inv * 0f * range + ps.Origin.Z);
        trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, ContentsMantle);
        if (trace.StartSolid || trace.AllSolid)
            return false; // "Mantle brush is too thick"
        if (trace.Fraction == 1f)
            return false; // "No mantle surface found"
        if ((trace.Sflags & (SurfMantleOn | SurfMantleOver | SurfMount)) == 0)
            return false; // "No mantle surface with MANTLE_ON, MANTLE_OVER or MOUNT found"
        Vector3 dir = new(-trace.Normal.X, -trace.Normal.Y, 0f);
        float length = MathF.Sqrt(dir.X * dir.X + dir.Y * dir.Y + dir.Z * dir.Z);
        // Vec3Normalize: v *= 1 / (length or 1).
        float ninv = 1f / (0f <= -length ? 1f : length);
        mantleDir = new(dir.X * ninv, dir.Y * ninv, dir.Z * ninv);
        if (length < VerticalNormal)
            return false; // "Mantle surface has vertical normal"
        // 0083a7bd..0083a7f2: acos on the x87 (53-bit) times 57.2958, compared with mantle_check_angle.
        float traceDirX = fx * inv, traceDirY = fy * inv, traceDirZ = inv * 0f;
        float dot = traceDirX * mantleDir.X + mantleDir.Y * traceDirY + mantleDir.Z * traceDirZ;
        float angle = (float)(Math.Acos((double)dot) * (double)T6PmoveShared.RadToDeg);
        return angle <= dvars.MantleCheckAngle; // else "Player is not facing mantle surface"
    }

    // ===== Mantle_CheckLedge (server 00839540; source_part84.cpp:2177) =====
    internal static bool CheckLedge(T6Pmove pm, ref T6MantleResults results, float height,
        IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = env.Dvars;
        Vector3 mins = PlayerMins;
        Vector3 maxs = new(PlayerRadius, PlayerRadius, ProneHeight);
        Vector3 start = new(results.StartPos.X, results.StartPos.Y, results.StartPos.Z + height);
        Vector3 end = new(results.Dir.X * ForwardProbe + start.X, results.Dir.Y * ForwardProbe + start.Y,
            results.Dir.Z * ForwardProbe + start.Z);
        uint contentMask = pm.Tracemask & 0xfdff7fff;
        T6Trace trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, contentMask);
        if (trace.StartSolid || trace.Fraction < 1f)
            return false; // "Forward movement is blocked"

        start = end;
        end.Z = results.StartPos.Z + LedgeDropTop;
        trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, contentMask);
        if (trace.StartSolid || trace.Fraction == 1f)
            return false; // "Can't find ledge"
        if (!trace.Walkable)
            return false; // "Ledge is too steep"
        results.EntityNum = trace.HitType == T6TraceHitType.Entity ? trace.HitId : 0x3fe;
        results.LedgePos = new(end.X, end.Y, (end.Z - start.Z) * trace.Fraction + start.Z);

        maxs.Z = CrouchHeight;
        trace = env.Trace(pm, results.LedgePos, mins, maxs, results.LedgePos, ps.ClientNum, pm.Tracemask);
        if (trace.StartSolid)
            return false; // "Player can't fit crouched on ledge"

        start = new(results.StartPos.X, results.StartPos.Y, results.StartPos.Z + height);
        float glassRange = dvars.MantleCheckGlassExtraRange + ForwardProbe;
        end = new(results.Dir.X * glassRange + start.X, results.Dir.Y * glassRange + start.Y,
            glassRange * results.Dir.Z + start.Z);
        maxs.Z = ProneHeight;
        trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, contentMask);
        if (trace.StartSolid || (trace.Fraction < 1f && trace.HitType == T6TraceHitType.Glass))
            return false; // "Glass is no the way"

        if ((ps.MantleStateFlags & 0x200) == 0)
            MountCheckLedge(pm, ref results, env);
        if ((results.Flags & 3) == 0)
            return false;
        ps.MantleStateFlags |= 0x10;
        results.Flags |= 0x10;
        CalcEndPos(pm, ref results, env);
        if (((pm.Cmd.ButtonBits0 >> 0x15) & 1) != 0)
        {
            if ((ps.EFlags & 4) == 0)
            {
                trace = env.Trace(pm, results.LedgePos, PlayerMins, PlayerMaxs, results.LedgePos,
                    ps.ClientNum, pm.Tracemask);
                if (trace.StartSolid)
                    results.Flags |= 4;
                trace = env.Trace(pm, results.EndPos, PlayerMins, PlayerMaxs, results.EndPos,
                    ps.ClientNum, pm.Tracemask);
                if (!trace.StartSolid)
                    results.Flags |= 8;
            }
            Start(pm, ps, ref results, env);
        }
        return true;
    }

    // ===== Mantle_CalcEndPos (server 00838ad0; source_part84.cpp:2116) =====
    internal static void CalcEndPos(T6Pmove pm, ref T6MantleResults results, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((results.Flags & 1) != 0)
        {
            Vector3 start = results.LedgePos;
            Vector3 maxs = new(PlayerRadius, PlayerRadius, CrouchHeight);
            Vector3 end = new(results.Dir.X * OverForward + start.X, results.Dir.Y * OverForward + start.Y,
                results.Dir.Z * OverForward + start.Z);
            T6Trace trace = env.Trace(pm, start, PlayerMins, maxs, end, ps.ClientNum, pm.Tracemask);
            if (!trace.StartSolid && 1f <= trace.Fraction)
            {
                start = end;
                end.Z -= LedgeDropTop;
                trace = env.Trace(pm, start, PlayerMins, maxs, end, ps.ClientNum, pm.Tracemask);
                if (!trace.StartSolid && 1f <= trace.Fraction)
                {
                    results.EndPos = new(end.X, end.Y, (end.Z - start.Z) * trace.Fraction + start.Z);
                    return;
                }
            }
            results.Flags &= unchecked((int)0xfffffffc);
        }
        results.EndPos = results.LedgePos;
    }

    // ===== Mount_CheckLedge (server 00839260; source_part87.cpp:1133) =====
    internal static void MountCheckLedge(T6Pmove pm, ref T6MantleResults results, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if (!env.WeaponMountable(ps) || (results.Flags & 0x20) == 0)
            return;
        if (!(MathF.Abs(results.LedgePos.Z - ps.Origin.Z) < CrouchHeight))
            return;
        if (!CanPlayerDeployTurret(ps, env))
            return;
        float viewYaw = AngleNormalize360(ps.ViewanglesYaw);
        double viewRadians = (double)(viewYaw * T6PmoveShared.DegToRad);
        float c = (float)Math.Cos(viewRadians);
        float s = (float)Math.Sin(viewRadians);
        Vector3 toLedge = new(results.LedgePos.X - ps.Origin.X, results.LedgePos.Y - ps.Origin.Y, 0f);
        float length = MathF.Sqrt(toLedge.X * toLedge.X + toLedge.Y * toLedge.Y + toLedge.Z * toLedge.Z);
        float inv = 1f / (0f <= -length ? 1f : length);
        toLedge = new(toLedge.X * inv, toLedge.Y * inv, toLedge.Z * inv);
        float dot = toLedge.Y * s + toLedge.X * c + toLedge.Z * 0f;
        if (!(MathF.Acos(dot) * T6PmoveShared.RadToDeg < ProneHeight)) // gunnerXYradius (30 degrees)
            return;
        float dirYaw = VecToAnglesYaw(results.Dir);
        double backRadians = (double)((dirYaw + 180f) * T6PmoveShared.DegToRad);
        const float TurretTestDist = 36f;  // turretTestDist @00b64e68
        const float TestPad = 6f;          // con_outputTextPad
        Vector3 start = new((float)Math.Cos(backRadians) * TurretTestDist + results.LedgePos.X,
            (float)Math.Sin(backRadians) * TurretTestDist + results.LedgePos.Y, ps.Origin.Z + TestPad);
        Vector3 end = new(start.X, start.Y, ps.Origin.Z - TestPad);
        Vector3 mins = new(-2f, -2f, 0f);   // DCONSTcg_gun_fovcomp_x
        Vector3 maxs = new(2f, 2f, 4f);     // DCONSTcg_hudLegacySplitscreenScale, con_screenPadding
        T6Trace trace = env.Trace(pm, start, mins, maxs, end, ps.ClientNum, pm.Tracemask);
        if (trace.Fraction < 1f)
        {
            ps.MountAvailable = true;
            ps.CursorHintEntIndex = 0x3ff;
            ps.MountPos = results.LedgePos;
            ps.MountDir = dirYaw;
            ps.MantleStateFlags = ps.MantleStateFlags & unchecked((int)0xfffffbff) | 0x80;
            results.Flags |= 0x80;
        }
    }

    // vectoangles' yaw (com_math.cpp:2186) for a non-vertical direction.
    static float VecToAnglesYaw(Vector3 direction) =>
        direction.Y == 0f && direction.X == 0f ? 0f : T6PmoveShared.VecToYaw(direction.Y, direction.X);

    // AngleNormalize360 (com_math): (a / 360 - floor(a / 360)) * 360, wrapped below 360.
    static float AngleNormalize360(float angle)
    {
        float turns = angle * T6PmoveShared.Inv360;
        float value = T6Angles.WrapUnsignedTurns(turns);
        float wrapped = value - 360f;
        return wrapped < 0f ? value : wrapped;
    }

    // ===== Mount_CanPlayerDeployTurret (server 0083b100; bg_mantle:855) =====
    internal static bool CanPlayerDeployTurret(T6PlayerState ps, IT6MoveEnvironment env)
    {
        int w = ps.Weaponstate;
        bool blocked = w == 0xb || w == 0xd || w == 0xe || w == 0x10 || w == 0xf || w == 0xc ||
            w == 0x11 || w == 0x12 || w == 0x13 || w == 0x14 || w == 0x15 || w == 1 || w == 2 ||
            w == 3 || w == 4 || w == 5 || (0x24 <= w && w <= 0x26) || w == 0x2c || w == 0x2d ||
            w == 0x2e || (0x16 <= w && w <= 0x1d) || (0x1e <= w && w <= 0x22) ||
            (ps.EFlags & 0x300) != 0;
        if (blocked || env.AmmoInClip(ps) <= 0)
            return false;
        uint flags = ps.PmFlags;
        if ((flags & 1) != 0)
            flags &= 0xffffbfff;
        return (flags & 0x2e00c) == 0;
    }

    // ===== Mantle_Start (server 00838cb0; source_part84.cpp:2625) =====
    internal static void Start(T6Pmove pm, T6PlayerState ps, ref T6MantleResults results,
        IT6MoveEnvironment env)
    {
        IT6MantleAnims anims = env.MantleAnims ??
            throw new InvalidOperationException("Mantle_Start requires the PLAYER_MANTLE XAnims (s_mantleAnims).");
        T6MovementDvars dvars = env.Dvars;
        float yaw = 0f;
        if (results.Dir.Y != 0f || results.Dir.X != 0f)
            yaw = T6PmoveShared.VecToYaw(results.Dir.Y, results.Dir.X);
        ps.MantleYaw = yaw;
        ps.MantleTimer = 0;
        ps.MantleTransIndex = (results.Flags & 0x1000) == 0
            ? FindTransition(results.StartPos.Z, results.LedgePos.Z) : 0;
        int flags = results.Flags;
        ps.MantleStateFlags = flags;
        if (((ps.Perks0 >> 0x12) & 1) != 0 || env.ViewmodelWeaponHasPerk(ps, 0x12))
            ps.MantleStateFlags = flags | 0x2000;
        int duration = GetUpLength(ps, anims, dvars) + OverLength(ps, anims);
        Vector3 delta = GetAnimDelta(ps, duration, anims, dvars);
        ps.Origin = new(results.EndPos.X - delta.X, results.EndPos.Y - delta.Y, results.EndPos.Z - delta.Z);
        ps.PmFlags |= T6PmFlags.Mantle;
        if (0 < results.EntityNum && results.EntityNum != 0x3fe)
            ps.MoverEntityNum = results.EntityNum;
        T6PmoveEvents.AddPredictableEvent(ps, 0x87, 0);
        ps.EFlags |= 0x8000;
        pm.MantleEndPos = results.EndPos;
        pm.MantleDuration = duration;
        pm.MantleStarted = true;
    }

    // ===== Mantle_Move (server 0083aae0; bg_mantle:563) =====
    internal static void Move(T6Pmove pm, T6PlayerState ps, T6Pml pml, IT6MoveEnvironment env)
    {
        T6MovementDvars dvars = env.Dvars;
        ps.MantleStateFlags &= unchecked((int)0xffffffef);
        if (!dvars.MantleEnable)
        {
            ps.PmFlags &= 0xfffffffb;
            ps.EFlags &= 0xffff7fff;
            pm.MantleStarted = false;
            return;
        }
        IT6MantleAnims anims = env.MantleAnims ??
            throw new InvalidOperationException("Mantle_Move requires the PLAYER_MANTLE XAnims (s_mantleAnims).");
        ps.MoverTimestamp = pm.Cmd.ServerTime;
        if ((ps.MantleStateFlags & 4) != 0)
            T6PmoveEvents.AddPredictableEvent(ps, 9, 0);
        int duration = OverLength(ps, anims) + GetUpLength(ps, anims, dvars);
        int previous = ps.MantleTimer;
        ps.MantleTimer = pml.Msec + previous;
        if (duration < ps.MantleTimer)
            ps.MantleTimer = duration;
        int current = ps.MantleTimer;
        Vector3 from = GetAnimDelta(ps, previous, anims, dvars);
        Vector3 to = GetAnimDelta(ps, ps.MantleTimer, anims, dvars);
        var transition = Transitions[ps.MantleTransIndex];
        int anim = GetUpLength(ps, anims, dvars) < ps.MantleTimer ? transition.Over : transition.Up;
        env.AnimScriptAnimation(pm, anim + AnimMtMantleRoot, 1);
        ps.Origin = new(ps.Origin.X + (to.X - from.X), (to.Y - from.Y) + ps.Origin.Y,
            (to.Z - from.Z) + ps.Origin.Z);
        float scale = 1f / ((float)(current - previous) * T6PmoveSingle.DeltaMin);
        ps.Velocity = new((to.X - from.X) * scale, (to.Y - from.Y) * scale, (to.Z - from.Z) * scale);
        if (ps.MantleTimer != duration)
            return;
        ps.PmFlags &= 0xfffffffb;
        if (dvars.AdjustmentTu(env.ZombieSessionMode) && (ps.MantleStateFlags & 2) != 0)
            ps.Velocity = Vector3.Zero;
        pm.MantleStarted = false;
        if ((ps.MantleStateFlags & 1) != 0)
            env.AnimScriptEvent(pm, pml, AnimEtJump, 0, 1);
        if ((ps.MantleStateFlags & 8) != 0)
        {
            T6PmoveEvents.AddPredictableEvent(ps, 8, 0);
            ps.EFlags &= 0xffff7fff;
        }
        ps.MantleStateFlags |= 0x100;
    }

    // ===== Mantle_CapView (server 0083ad90; bg_mantle:121) =====
    // PM_UpdateViewAngles calls it instead of the ladder/prone clamps while pm_flags & 4 (bg_pmove:1027).
    internal static void CapView(T6PlayerState ps, T6MovementDvars dvars)
    {
        if (!dvars.MantleEnable)
            return;
        // Server 0x0083ad90 wraps inline, t6mp 0x00605c00 calls AngleSubtract / AngleNormalize360: both go through the switch.
        float delta = (float)T6Angles.AngleSubtract(ps.MantleYaw, ps.ViewanglesYaw);
        float cap = dvars.MantleViewYawcap;
        float negCap = -cap;
        if (!(delta < negCap) && !(cap < delta))
            return;
        while (delta < negCap)
            delta += cap;
        while (cap < delta)
            delta -= cap;
        float limit = 0f < delta ? negCap : cap;
        ps.DeltaAnglesYaw = delta + ps.DeltaAnglesYaw;
        ps.ViewanglesYaw = T6Angles.Normalize360(limit + ps.MantleYaw);
    }
}
