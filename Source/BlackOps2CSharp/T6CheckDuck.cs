using System.Numerics;

namespace T6.Game;

/// <summary>
/// PM_CheckDuck (bg_pmove, server 0x0084b4e0) and its callees: the stance state machine that turns the usercmd's stance
/// buttons and the playerState's pm_flags into the stance flags, the view-height target, the collision hull and the stance
/// events. It reads the command and the player state only; clearance is asked of the GJK player trace
/// (<see cref="IT6MoveEnvironment.PlayerTrace"/>) and of BG_CheckProne (<see cref="T6BgCheckProne"/>), never of a Ferrite
/// query, so the server's Pmove and the client's prediction share it.
///
/// The retail routine is a goto-linked block (about 530 lines in the recovered source). It is transcribed here as flat
/// labelled code, one label per retail address, so every branch can be read against the disassembly. Labels are named
/// <c>L_xxxx</c> for the 0x0084xxxx instruction they begin at.
/// </summary>
internal static class T6CheckDuck
{
    // Retail event ids the routine raises through BG_AddPredictableEventToPlayerstate (the EV_STANCE_* family).
    const int EvStanceForceStand = 8, EvStanceForceCrouch = 9, EvStanceForceProne = 10;
    const int EvStanceBlockedProne = 0xea;
    // Anim script events (BG_AnimScriptEvent's scriptAnimEventTypes_t).
    const int AnimEtProneToCrouch = 0xa, AnimEtProneToStand = 0xd, AnimEtProneToSprint = 0xe;
    const int AnimEtStandToLastStand = 0x1c, AnimEtCrouchToLastStand = 0x1d, AnimEtProneToLastStand = 0x1e;
    // Stance view heights (playerState viewHeightTarget): 0x16 is the transition marker, 8 the dead height.
    const int AnimBodyPartTorso = 2;                    // animBodyPart_t ANIM_BP_TORSO
    const int ViewHeightLastStandMarker = 0x16, ViewHeightDead = 8;
    // pm_flags the routine toggles, beyond T6PmFlags's stance bits.
    const uint StanceMask = T6PmFlags.Prone | T6PmFlags.Ducked;
    const uint SessionStanceMask = T6PmFlags.StanceDisallowA | T6PmFlags.StanceDisallowB | T6PmFlags.GametypeCondition;
    // usercmd button_bits[0] masks (bit n of the retail MSB-first bitarray maps to 0x80000000 >> n).
    const uint ButtonProne = T6ButtonBits.Prone, ButtonCrouch = T6ButtonBits.Crouch, ButtonStanceHeld = T6ButtonBits.StanceHeld;
    // The mask clearance traces use (tracemask with 0x02000000 and 0x8000 removed).
    const uint ClearanceMaskClear = 0xfdff7fff;
    // PM_CheckDuck's prone-entry settle: the proximity mask of the three placement traces and their lifts.
    const int ProximityMask = T6GjkContext.ProximityMask;
    const float ProneSettleRise = 10f;                  // con_outputBarSize 0x00ad1924
    const float ProneGroundProbe = 0.25f;               // 0x00aba2b8
    const float PronePitchHalfRange = 45f;              // 0x00aba830 (PEEKOUT_FORWARD_OFFSET)
    const int ProneAfterJumpTime = 0x708;               // pm_time given to a prone landing without one

    internal static void Run(T6Pmove pm, T6Pml pml, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        T6MovementDvars dvars = pm.Dvars;
        pm.ProneChange = 0;

        // Spectator: a small box, no stance, the prone button consumed.
        if (ps.PmType == (int)T6PmType.Spectator)
        {
            pm.Mins = new(T6PlayerHull.SpectatorMins);
            pm.Maxs = new(T6PlayerHull.SpectatorMaxsXY, T6PlayerHull.SpectatorMaxsXY, T6PlayerHull.SpectatorMaxsZ);
            ps.PmFlags &= 0xfffffffc;
            if ((cmd.ButtonBits0 & ButtonProne) != 0)
            {
                cmd.ButtonBits0 &= 0xff7fffff;
                Event(ps, EvStanceForceStand, 0);
            }
            ps.ViewHeightTarget = 0;
            ps.ViewHeightCurrent = 0f;
            return;
        }

        uint wasProne = ps.PmFlags & 1;
        T6PlayerHull.SetStanding(pm);
        int pmType = ps.PmType;
        uint flagsSnap;
        uint v;                                         // the flags register the L_be5b/L_be5e/L_be61 chain stores

        // Dead: the dead view height and the hull of whatever stance the body fell in.
        if (pmType == (int)T6PmType.Dead)
        {
            ps.ViewHeightTarget = ViewHeightDead;
            uint dead = ps.PmFlags;
            if ((dead & T6PmFlags.Ducked) != 0)
                pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ;
            else if ((dead & T6PmFlags.Prone) != 0)
                pm.Maxs.Z = T6PlayerHull.ProneMaxsZ;
            T6ViewHeightAdjust.Adjust(pm, pml);
            return;
        }

        // L_b669: a prone player in the water stands to crouch (deeper water, to the standing height).
        if (wasProne == 0 || ps.Waterlevel < 1)
            goto L_b75f;
        ps.ViewHeightTarget = T6Prone.CrouchViewHeight;
        Event(ps, EvStanceForceCrouch, 0);
        if (!IsLastStandFamily(ps.PmType))
            env.AnimScriptEvent(pm, pml, AnimEtProneToCrouch, 0, 1);
        ps.PmFlags = (ps.PmFlags & 0xfffffffe) | T6PmFlags.ProneBlocked;
        if (ps.Waterlevel < 4)
            goto L_b74b;
        goto L_b6ff;

    L_b6ff:
        ps.PmFlags &= 0xfffffffc;
        ps.ViewHeightTarget = dvars.PlayerStandingViewHeight;
        Event(ps, EvStanceForceStand, 0);
    L_b74b:
        T6ViewHeightAdjust.Adjust(pm, pml);
        return;

    L_b75f:
        flagsSnap = ps.PmFlags;
        if ((flagsSnap & StanceMask) != 0)
        {
            if ((ps.EFlags & T6EFlags.Vehicle) != 0)
                goto L_b6ff;
            if (ps.Waterlevel >= 3)
                goto L_b6ff;
        }
        // L_b77f: sprinting stands the player up.
        if ((flagsSnap & T6PmFlags.Sprint) == 0)
            goto L_b80f;
        if ((flagsSnap & T6PmFlags.Prone) != 0)
            env.AnimScriptEvent(pm, pml, AnimEtProneToSprint, 0, 1);
        ps.EFlags &= 0xfffffff3;
        ps.PmFlags &= 0xfffffffc;
        ps.ViewHeightTarget = dvars.PlayerStandingViewHeight;
        Event(ps, EvStanceForceStand, 0);
        T6ViewHeightAdjust.Adjust(pm, pml);
        return;

    L_b80f:
        // On a gunner / turret position (eFlags 0x300) the position fixes the stance: 0x100 prone, 0x200 crouch.
        if ((ps.EFlags & (T6EFlags.TurretProne | T6EFlags.TurretCrouch)) == 0 || (ps.EFlags2 & T6EFlags2.Flag28) != 0)
            goto L_b85e;
        {
            uint gunner = ps.EFlags & T6EFlags.TurretProne;
            v = flagsSnap;
            if (gunner != 0)
            {
                if ((ps.EFlags & T6EFlags.TurretCrouch) == 0)
                {
                    v = (v & 0xfffffffd) | 1;
                    goto L_be61;
                }
                v = v & 0xfffffffc;
                goto L_be61;
            }
            if ((ps.EFlags & T6EFlags.TurretCrouch) == 0)
            {
                v &= 0xfffffffc;
                goto L_be61;
            }
            goto L_be5b;
        }

    L_b85e:
        if ((ps.EFlags & T6EFlags.Vehicle) == 0)
            goto L_b86e;
        v = flagsSnap & 0xfffffffc;
        goto L_be61;

    L_b86e:
        if (ShouldLeaveStanceAlone(ps, hooks))
            goto L_be64;
        if (IsLastStandOrRevivee(pmType))
        {
            v = flagsSnap;
            goto L_be5b;
        }
        if ((flagsSnap & T6PmFlags.Dive) != 0 || !DtpCanMove(pm, hooks))
            goto L_be0b;

        // On a ladder a stance request is consumed with a force-stand event.
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0 && (cmd.ButtonBits0 & (ButtonProne | ButtonCrouch)) != 0)
        {
            cmd.ButtonBits0 &= 0xff3fffff;
            Event(ps, EvStanceForceStand, 0);
        }

        // Multiplayer script-restricted stances (a zombies session): the disallow flags bounce a request back.
        if ((pm.SessionModeState & 0x10) != 0)
        {
            uint disallow = ps.PmFlags & SessionStanceMask;
            if (disallow != 0)
            {
                if (disallow == SessionStanceMask)
                    throw new InvalidOperationException("Com_Error(ERR_DROP): All stances disallowed for player");
                int forced;
                uint buttons = cmd.ButtonBits0;
                uint f = ps.PmFlags;
                if ((buttons & ButtonProne) != 0)
                {
                    if ((f & T6PmFlags.GametypeCondition) == 0)
                        goto L_ba0d;
                    if (((f & StanceMask) == 0 && (f & T6PmFlags.StanceDisallowA) == 0) || (f & T6PmFlags.StanceDisallowB) != 0)
                        forced = EvStanceForceStand;
                    else
                        forced = EvStanceForceCrouch;
                }
                else if ((buttons & ButtonCrouch) != 0)
                {
                    if ((f & T6PmFlags.StanceDisallowB) == 0)
                        goto L_ba0d;
                    if (((f & StanceMask) != 0 || (f & T6PmFlags.GametypeCondition) != 0) && (f & T6PmFlags.StanceDisallowA) == 0)
                        forced = EvStanceForceStand;
                    else
                        forced = EvStanceForceProne;
                }
                else
                {
                    if ((f & T6PmFlags.StanceDisallowA) == 0)
                        goto L_ba0d;
                    if ((((f & T6PmFlags.Prone) == 0) || (f & T6PmFlags.GametypeCondition) != 0) && (f & T6PmFlags.StanceDisallowB) == 0)
                        forced = EvStanceForceCrouch;
                    else
                        forced = EvStanceForceProne;
                }
                // bitarray<64>(8, 9): clear both stance request buttons, then press the forced one.
                cmd.ButtonBits0 &= ~(ButtonProne | ButtonCrouch);
                if (forced == EvStanceForceProne)
                    cmd.ButtonBits0 |= ButtonProne;
                else if (forced == EvStanceForceCrouch)
                    cmd.ButtonBits0 |= ButtonCrouch;
                Event(ps, forced, 0);
            }
        }

    L_ba0d:
        // A prone request (and the weapon is not mid-reload-frozen, pm_flags 0x400).
        if ((cmd.ButtonBits0 & ButtonProne) == 0 || (ps.PmFlags & T6PmFlags.WeaponFrozen) != 0)
            goto L_bb4a;
        if (T6BgCheckProne.PlayerProneAllowed(pm, hooks, env))
        {
            v = (ps.PmFlags & 0xfffffffd) | 1;
            goto L_be61;
        }
        if (ps.GroundEntityNum == 0x3ff)
            goto L_be64;
        ps.PmFlags |= T6PmFlags.ProneBlocked;
        if (ps.PmType != (int)T6PmType.LastStand)
            Event(ps, EvStanceBlockedProne, 3);
        if ((cmd.ButtonBits0 & ButtonStanceHeld) != 0)
            goto L_be64;
        if ((ps.PmFlags & T6PmFlags.Prone) != 0)
            Event(ps, EvStanceForceCrouch, 0);
        else if ((ps.PmFlags & T6PmFlags.Ducked) != 0)
            Event(ps, EvStanceForceCrouch, 0);
        else
            Event(ps, EvStanceForceStand, 0);
        goto L_be64;

    L_bb4a:
        // A crouch request.
        if ((cmd.ButtonBits0 & ButtonCrouch) == 0)
            goto L_bc88;
        if (ps.Waterlevel >= 3)
        {
            Event(ps, EvStanceForceStand, 0);
            goto L_be64;
        }
        v = ps.PmFlags;
        if ((v & T6PmFlags.Prone) == 0)
        {
            // Not prone: crouch unless the player is on a vehicle.
            if ((ps.EFlags & T6EFlags.Vehicle) != 0)
                goto L_be64;
            goto L_be5e;
        }
        {
            // Prone to crouch: the 50-unit hull must fit.
            float saved = pm.Maxs.Z;
            pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ;
            bool fits = IsNotPenetrating(pm, env, ps.Origin, pm.Mins, pm.Maxs, pm.Tracemask & ClearanceMaskClear);
            pm.Maxs.Z = saved;
            if (fits)
            {
                if (!IsLastStandFamily(ps.PmType) && ps.GroundEntityNum != 0x3ff)
                    env.AnimScriptEvent(pm, pml, AnimEtProneToCrouch, 0, 1);
                v = ps.PmFlags;
                goto L_be5b;
            }
            if ((cmd.ButtonBits0 & ButtonStanceHeld) != 0)
                goto L_be64;
            Event(ps, EvStanceForceProne, 2);
            goto L_be64;
        }

    L_bc88:
        // No stance request: a prone player tries to stand, then to crouch.
        v = ps.PmFlags;
        if ((v & T6PmFlags.Prone) == 0)
            goto L_bdb4;
        if (IsNotPenetrating(pm, env, ps.Origin, pm.Mins, pm.Maxs, pm.Tracemask & ClearanceMaskClear))
        {
            env.AnimScriptEvent(pm, pml, AnimEtProneToStand, 0, 1);
            ps.PmFlags &= 0xfffffffc;
            goto L_be64;
        }
        {
            float saved = pm.Maxs.Z;
            pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ;
            bool fits = IsNotPenetrating(pm, env, ps.Origin, pm.Mins, pm.Maxs, pm.Tracemask & ClearanceMaskClear);
            pm.Maxs.Z = saved;
            if (fits)
            {
                if (!IsLastStandFamily(ps.PmType))
                    env.AnimScriptEvent(pm, pml, AnimEtProneToCrouch, 0, 1);
                ps.PmFlags = (ps.PmFlags & 0xfffffffe) | T6PmFlags.Ducked;
                goto L_be64;
            }
            if ((cmd.ButtonBits0 & ButtonStanceHeld) != 0)
                goto L_be64;
            Event(ps, EvStanceForceProne, 1);
            goto L_be64;
        }

    L_bdb4:
        // A crouched player tries to stand.
        if ((v & T6PmFlags.Ducked) == 0)
            goto L_be64;
        if (IsNotPenetrating(pm, env, ps.Origin, pm.Mins, pm.Maxs, pm.Tracemask & ClearanceMaskClear))
        {
            ps.PmFlags &= 0xfffffffd;
            goto L_be64;
        }
        if ((cmd.ButtonBits0 & ButtonStanceHeld) != 0)
            goto L_be64;
        Event(ps, EvStanceForceCrouch, 1);
        goto L_be64;

    L_be0b:
        // Diving or unable to move: forced prone, the request buttons rewritten.
        cmd.ButtonBits0 = (cmd.ButtonBits0 & 0xbfbfffff) | ButtonProne;
        ps.EFlags &= 0xfffffffb;
        ps.PmFlags &= 0xfffffffd;
        ps.ViewHeightTarget = T6Prone.ProneViewHeight;
        Event(ps, EvStanceForceProne, 0);
        goto L_be64;

    L_be5b:
        v &= 0xfffffffe;
    L_be5e:
        v |= 2;
    L_be61:
        ps.PmFlags = v;

    L_be64:
        // The view-height target follows the stance flags, unless a view-height lerp is already running.
        if (ps.ViewHeightLerpTime != 0)
            goto L_bfc3;
        if (IsLastStandOrRevivee(ps.PmType))
            goto L_bf5e;
        v = ps.PmFlags;
        if ((v & T6PmFlags.Prone) == 0)
            goto L_bf02;
        {
            int target = ps.ViewHeightTarget;
            if (target == dvars.PlayerStandingViewHeight)
            {
                ps.ViewHeightTarget = T6Prone.CrouchViewHeight;
                goto L_bfc3;
            }
            if (target == T6Prone.ProneViewHeight)
                goto L_bfc3;
            ps.ViewHeightTarget = T6Prone.ProneViewHeight;
            pm.ProneChange = 1;
            env.PlayAnim(ps, 0, AnimBodyPartTorso, 0, 0, 1, 1);
            if (ps.PmTime == 0)
            {
                ps.PmFlags |= T6PmFlags.Jumped;
                ps.PmTime = ProneAfterJumpTime;
            }
            goto L_bfc3;
        }

    L_bf02:
        if (ps.ViewHeightTarget == T6Prone.ProneViewHeight)
        {
            ps.ViewHeightTarget = T6Prone.CrouchViewHeight;
            pm.ProneChange = 1;
            env.PlayAnim(ps, 0, AnimBodyPartTorso, 0, 0, 1, 1);
            goto L_bfc3;
        }
        ps.ViewHeightTarget = (v & T6PmFlags.Ducked) != 0 ? T6Prone.CrouchViewHeight : dvars.PlayerStandingViewHeight;
        goto L_bfc3;

    L_bf5e:
        {
            int target = ps.ViewHeightTarget;
            if (target == dvars.PlayerStandingViewHeight)
                env.AnimScriptEvent(pm, pml, AnimEtStandToLastStand, 0, 1);
            else if (target == T6Prone.CrouchViewHeight)
                env.AnimScriptEvent(pm, pml, AnimEtCrouchToLastStand, 0, 1);
            else if (target == T6Prone.ProneViewHeight)
                env.AnimScriptEvent(pm, pml, AnimEtProneToLastStand, 0, 1);
            ps.ViewHeightTarget = ViewHeightLastStandMarker;
        }

    L_bfc3:
        T6ViewHeightAdjust.Adjust(pm, pml);
        ApplyEffectiveStance(pm);

        // On the frame a player becomes prone, settle the body onto the ground it landed on.
        if ((ps.PmFlags & T6PmFlags.Prone) == 0)
            return;
        if (wasProne == 0)
            SettleProne(pm, hooks, env);
        if (ps.PmType == (int)T6PmType.LastStand)
            ps.ProneDirection = ps.ViewanglesYaw;
    }

    // L_c0b4..L_c409: the prone-entry placement. A prone request with movement drops aim down sights; the body is moved
    // up to 10 units clear, back down to rest, then probed 0.25 below for the slope the first-frame pitches take.
    static void SettleProne(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        int clientNum = ps.ClientNum;
        uint traceMask = pm.Tracemask & ClearanceMaskClear;

        if (cmd.Forwardmove != 0 || cmd.Rightmove != 0)
        {
            ps.PmFlags &= 0xfffffdff;
            T6MoveWeapons.ExitAimDownSight(ps);
        }

        Vector3 end = new(ps.Origin.X, ps.Origin.Y, ps.Origin.Z + ProneSettleRise);
        T6Trace up = TraceWithProximity(pm, env, ps.Origin, pm.Mins, pm.Maxs, end, clientNum, traceMask);
        end = new((end.X - ps.Origin.X) * up.Fraction + ps.Origin.X,
            (end.Y - ps.Origin.Y) * up.Fraction + ps.Origin.Y,
            (end.Z - ps.Origin.Z) * up.Fraction + ps.Origin.Z);

        T6Trace down = TraceWithProximity(pm, env, end, pm.Mins, pm.Maxs, ps.Origin, clientNum, traceMask);
        ps.Origin = new((ps.Origin.X - end.X) * down.Fraction + end.X,
            (ps.Origin.Y - end.Y) * down.Fraction + end.Y,
            (ps.Origin.Z - end.Z) * down.Fraction + end.Z);

        ps.ProneDirection = ps.ViewanglesYaw;

        Vector3 probe = new(ps.Origin.X, ps.Origin.Y, ps.Origin.Z - ProneGroundProbe);
        T6Trace ground = TraceWithProximity(pm, env, ps.Origin, pm.Mins, pm.Maxs, probe, clientNum, traceMask);

        float pitch = !ground.StartSolid && 1f > ground.Fraction && ps.PmType != (int)T6PmType.LastStand
            ? T6Angles.PitchForYawOnNormal(ps.ProneDirection, ground.Normal)
            : 0f;
        ps.ProneDirectionPitch = pitch;
        float viewPitch = ps.ViewanglesPitch;
        double delta = T6Angles.AngleSubtract(pitch, viewPitch);
        float deltaStored = (float)delta;
        float torso;
        if (-PronePitchHalfRange > delta)
            torso = viewPitch - PronePitchHalfRange;
        else if (deltaStored > PronePitchHalfRange)
            torso = viewPitch + PronePitchHalfRange;
        else
            torso = pitch;
        ps.ProneTorsoPitch = torso;
    }

    // The proximity-updating trace the prone placement uses: colgeom_visitor update with the player proximity mask
    // (0x3818813), then the handler trace with the stance trace mask.
    static T6Trace TraceWithProximity(T6Pmove pm, IT6MoveEnvironment env, Vector3 start, Vector3 mins, Vector3 maxs,
        Vector3 end, int clientNum, uint contentMask)
    {
        pm.Gjk?.Proximity.UpdateTrace(start, end, mins, maxs, ProximityMask);
        return env.HandlerTrace(start, mins, maxs, end, clientNum, contentMask);
    }

    /// <summary>
    /// The retail stance epilogue (server 0x0084bfd3..0x0084c09d): PM_ViewHeightAdjust has run, the effective stance selects
    /// the hull top (pm->maxs.z) and the stance flags (eFlags 4/8, pm_flags 1/2). While diving (pm_flags 0x200000) the hull
    /// follows viewHeightCurrent instead.
    /// </summary>
    internal static void ApplyEffectiveStance(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        int stance = T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel);
        if (stance == 1)
        {
            pm.Maxs.Z = T6PlayerHull.ProneMaxsZ;
            ps.EFlags = (ps.EFlags & 0xfffffffb) | 8;
            ps.PmFlags = (ps.PmFlags & 0xfffffffd) | T6PmFlags.Prone;
        }
        else if (stance == 2)
        {
            pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ;
            ps.EFlags = (ps.EFlags & 0xfffffff7) | 4;
            ps.PmFlags = (ps.PmFlags & 0xfffffffe) | T6PmFlags.Ducked;
        }
        else
        {
            pm.Maxs.Z = T6PlayerHull.StandMaxsZ;
            ps.EFlags &= 0xfffffff3;
            ps.PmFlags &= 0xfffffffc;
        }
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
        {
            // comiss with jbe: an unordered height falls through to the standing hull.
            float height = ps.ViewHeightCurrent;
            pm.Maxs.Z = T6PlayerHull.ProneMaxsZ > height ? T6PlayerHull.ProneMaxsZ
                : T6PlayerHull.CrouchMaxsZ > height ? T6PlayerHull.CrouchMaxsZ : T6PlayerHull.StandMaxsZ;
        }
    }

    static bool IsLastStandOrRevivee(int pmType) =>
        pmType == (int)T6PmType.LastStand || pmType == (int)T6PmType.Revivee;

    // Anim events and the prone-to-crouch animation are skipped for pm_type 9, 7 and 8 (the transition and the two states).
    static bool IsLastStandFamily(int pmType) =>
        pmType == (int)T6PmType.LastStandTransition || pmType == (int)T6PmType.LastStand || pmType == (int)T6PmType.Revivee;

    static void Event(T6PlayerState ps, int eventType, int parm) => T6PmoveEvents.AddPredictableEvent(ps, eventType, parm);

    /// <summary>
    /// PM_ShouldLeaveStanceAlone (server 0x0084b4a0): weapon-frozen pm_flags (0xc00), the otherFlags 0x400 gate, a movement
    /// freezing weapon state, the revive-hold weapon state 0x2c, or a vehicle seat leave the stance as it is.
    /// </summary>
    internal static bool ShouldLeaveStanceAlone(T6PlayerState ps, IT6PmoveHooks hooks) =>
        (ps.PmFlags & (T6PmFlags.WeaponFrozen | T6PmFlags.WeaponFrozen2)) != 0 || (ps.OtherFlags & 0x400) != 0 ||
        T6MoveWeapons.IsPlayerFrozenByWeapon(ps, hooks) || ps.Weaponstate == 0x2c || ps.VehicleStateEntity != 0x3ff;

    /// <summary>
    /// is_not_penetrating (server 0x008476b0): a point test with the given hull at the given origin through
    /// PM_playerTrace (the GJK player trace); true when the start is not inside solid.
    /// </summary>
    internal static bool IsNotPenetrating(T6Pmove pm, IT6MoveEnvironment env, Vector3 origin, Vector3 mins, Vector3 maxs,
        uint contentMask)
    {
        var results = new T6GjkTraceResult();
        env.PlayerTrace(pm, results, origin, mins, maxs, origin, pm.Ps.ClientNum, unchecked((int)contentMask));
        return !results.StartSolid;
    }

    /// <summary>
    /// PM_CanCrouch (server 0x008476f0): a player that is not prone can crouch; a prone one can when the 50-unit crouch hull
    /// at its origin is not inside solid (pm.mins / pm.maxs with maxs.z 50, the GJK player trace).
    /// </summary>
    internal static bool CanCrouch(T6Pmove pm, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Prone) == 0)
            return true;
        float saved = pm.Maxs.Z;
        pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ;
        bool fits = IsNotPenetrating(pm, env, ps.Origin, pm.Mins, pm.Maxs, pm.Tracemask & ClearanceMaskClear);
        pm.Maxs.Z = saved;
        return fits;
    }

    /// <summary>
    /// PM_CanStand (server 0x00847780): a standing player can stand; a crouched or prone one can when the standing hull
    /// (playerMins / playerMaxs) at its origin is not inside solid.
    /// </summary>
    internal static bool CanStand(T6Pmove pm, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & StanceMask) == 0)
            return true;
        return IsNotPenetrating(pm, env, ps.Origin, new(-T6PlayerHull.Radius, -T6PlayerHull.Radius, 0f),
            new(T6PlayerHull.Radius, T6PlayerHull.Radius, T6PlayerHull.StandMaxsZ), pm.Tracemask & ClearanceMaskClear);
    }

    /// <summary>
    /// Dtp_CanMove (bg_dtp, server 0x00833a10): false inside the post-dive pause. A diving player in the water is
    /// interrupted unless the new trajectory is still rising. The dive flag is set by T6Dtp.Start (via
    /// Dtp_Update in PM_WalkMove) and cleared by the dive end paths, so both branches below are live.
    /// </summary>
    internal static bool DtpCanMove(T6Pmove pm, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = pm.Dvars;
        if (dvars.Dtp && (ps.PmFlags & T6PmFlags.Dive) != 0 && ps.Waterlevel >= 1 &&
            !(dvars.DtpNewTrajectory && ps.Velocity.Z > 0f))
            hooks.DtpInterrupt(pm);
        if (dvars.Dtp && (ps.PmFlags & T6PmFlags.Dive) == 0 && ps.LastDtpEnd != 0)
        {
            float elapsed = pm.Cmd.ServerTime - ps.LastDtpEnd;
            if (dvars.DtpPostMovePause > elapsed)
                return false;
        }
        return true;
    }
}

/// <summary>
/// Dive-to-prone (bg_dtp.obj), transcribed from the dedicated-server image: Dtp_IsDtp 0x00833b20, Dtp_Start 0x00833520,
/// Dtp_Update 0x00833bf0, Dtp_Interrupt 0x00833620, Dtp_CheckForEnd 0x008336c0, Dtp_ReduceFriction 0x008337b0, Dtp_AirMove 0x00833980,
/// Dtp_IsSliding 0x00833390 and Dtp_AdjustDamage 0x008333e0. The arithmetic is float with x87 speed-squared compares; t6mp's
/// counterparts (CheckForEnd 0x0051b2b0) have the same x87 shape, and no composite harness covers this module yet.
/// </summary>
internal static class T6Dtp
{
    /// <summary>pm_flags 0x200000: the player is diving.</summary>
    const uint Diving = T6PmFlags.Dive;
    const int AnimEtDiveStart = 0x1a, AnimEtDiveEnd = 0x1b;
    const int EvDiveEnd = 0xd8, EvDiveStart = 0xd7;

    /// <summary>Dtp_IsSliding (0x00833390): dtp on, diving, and the dive has started (jumpTime negative).</summary>
    internal static bool IsSliding(T6PlayerState ps, T6MovementDvars dvars) =>
        dvars.Dtp && (ps.PmFlags & Diving) != 0 && ps.JumpTime < 0;

    /// <summary>
    /// Dtp_IsDtp (0x00833b20): the dive button is down on the frame the sprint ended, the weapon allows prone, and the speed is above
    /// dtp_min_speed (a zombies session also refuses with pm_flags 0x2000000).
    /// </summary>
    internal static bool IsDtp(T6Pmove pm, T6PlayerState ps, IT6PmoveHooks hooks)
    {
        T6MovementDvars dvars = pm.Dvars;
        if (!dvars.Dtp)
            return false;
        if (hooks.WeaponDef(ps.WeaponData).BlocksProne)
            return false;
        if (ps.SprintState.LastSprintEnd != pm.Cmd.ServerTime)
            return false;
        if ((pm.Cmd.ButtonBits1 & T6ButtonBits.Dive) == 0)
            return false;
        float speedSquared = ps.Velocity.Y * ps.Velocity.Y + ps.Velocity.X * ps.Velocity.X;
        if ((double)dvars.DtpMinSpeed * dvars.DtpMinSpeed >= speedSquared)
            return false;
        if ((pm.SessionModeState & 0x10) != 0 && (ps.PmFlags & 0x2000000) != 0)
            return false;
        return true;
    }

    /// <summary>Dtp_Start (0x00833520): leaves the ground with a vertical speed of sqrt(gravity * 78), times the new-trajectory multiplier.</summary>
    internal static void Start(T6Pml pml, T6Pmove pm, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        pml.GroundPlane = 0;
        pml.AlmostGroundPlane = 0;
        pml.Walking = 0;
        float vz = MathF.Sqrt((float)ps.Gravity * 78f);
        ps.GroundEntityNum = 0x3ff;
        ps.JumpTime = pm.Cmd.ServerTime;
        if (pm.Dvars.DtpNewTrajectory)
            vz *= pm.Dvars.DtpNewTrajectoryMultiplier;
        ps.Velocity.Z = vz;
        ps.PmFlags |= Diving;
        env.AnimScriptEvent(pm, pml, AnimEtDiveStart, 0, 1);
        ps.PmFlags &= 0xf7ffbe7f;
        ps.PmTime = 0;
        ps.JumpOriginZ = ps.Origin.Z;
    }

    /// <summary>Dtp_Update (0x00833bf0): nonzero sends PM_WalkMove to PM_AirMove. While diving it plays the end event once, otherwise it starts a dive.</summary>
    internal static int Update(T6Pmove pm, T6Pml pml, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6MovementDvars dvars = pm.Dvars;
        T6PlayerState ps = pm.Ps;
        if (!dvars.Dtp)
            return 0;
        if ((ps.PmFlags & Diving) != 0)
        {
            if (ps.JumpTime > 0)
            {
                T6PmoveEvents.AddPredictableEvent(ps, EvDiveEnd, T6PmoveGround.DtpSurfaceType(pm, pml));
                env.AnimScriptEvent(pm, pml, AnimEtDiveEnd, 1, 1);
                ps.JumpTime = -pm.Cmd.ServerTime;
            }
            return 1;
        }
        if (!IsDtp(pm, ps, hooks))
            return 0;
        int sinceDtp = pm.Cmd.ServerTime - ps.LastDtpEnd;
        if (!((float)sinceDtp > dvars.DtpExhaustionWindow || sinceDtp < 0))
            return 0;
        if (!((float)(pm.Cmd.ServerTime - ps.SprintState.LastSprintStart) > dvars.DtpStartupDelay))
            return 0;
        Start(pml, pm, env);
        T6PmoveEvents.AddPredictableEvent(ps, EvDiveStart, T6PmoveGround.DtpSurfaceType(pm, pml));
        return 1;
    }

    /// <summary>Dtp_Interrupt (0x00833620): the dive ends, the pause before the next one is measured from now less dtp_post_move_pause.</summary>
    internal static void Interrupt(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        ps.PmFlags &= 0xffdfffff;
        ps.JumpTime = 0;
        ps.Velocity = Vector3.Zero;
        int pause = T6PmoveMath.Cvttss2si(pm.Dvars.DtpPostMovePause);
        ps.LastDtpEnd = pm.Cmd.ServerTime - pause - 1;
        if (ps.LastDtpEnd < 0)
            ps.LastDtpEnd = 0;
        ps.SprintState.SprintButtonUpRequired = 0;
    }

    /// <summary>Dtp_CheckForEnd (0x008336c0): a dive that has started and slowed below dtp_min_speed ends.</summary>
    internal static void CheckForEnd(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        T6MovementDvars dvars = pm.Dvars;
        if (!dvars.Dtp || (ps.PmFlags & Diving) == 0 || ps.JumpTime >= 0)
            return;
        float speedSquared = ps.Velocity.Y * ps.Velocity.Y + ps.Velocity.X * ps.Velocity.X + ps.Velocity.Z * ps.Velocity.Z;
        if ((double)dvars.DtpMinSpeed * dvars.DtpMinSpeed <= speedSquared)
            return;
        EndDive(pm);
    }

    static void EndDive(T6Pmove pm)
    {
        T6PlayerState ps = pm.Ps;
        ps.PmFlags &= 0xffdfffff;
        ps.JumpTime = 0;
        ps.Velocity = Vector3.Zero;
        ps.LastDtpEnd = pm.Cmd.ServerTime;
        ps.SprintState.SprintButtonUpRequired = 0;
    }

    /// <summary>
    /// Dtp_ReduceFriction (0x008337b0): friction scale of a dive. Before the dive starts 1; while it slides on a surface (a 2-unit trace
    /// down hits) 0 until dtp_max_slide_duration + dtp_max_slide_addition have passed; afterwards elapsed / duration, and at the end of
    /// the duration the dive ends (scale 1).
    /// </summary>
    internal static double ReduceFriction(T6Pmove pm, T6PlayerState ps, IT6MoveEnvironment env)
    {
        T6MovementDvars dvars = pm.Dvars;
        if (ps.JumpTime >= 0)
            return 1f;
        int elapsed = ps.JumpTime + pm.Cmd.ServerTime;
        float duration = dvars.DtpMaxSlideDuration;
        Vector3 origin = ps.Origin;
        T6Trace trace = env.Trace(pm, new(origin.X, origin.Y, origin.Z + 1f), pm.Mins, pm.Maxs, new(origin.X, origin.Y, origin.Z - 1f),
            ps.ClientNum, 0x1000000);
        // t6mp (0x00652640) keeps the dvar sum and the elapsed time on the x87 stack and returns the quotient unrounded in st0
        // (the caller, PM_Friction, multiplies it into the control speed before the float store); the server (0x008337b0) rounds the
        // sum and the quotient to float.
        bool client = T6Arithmetic.IsClient;
        if (1f > trace.Fraction && (client ? (double)dvars.DtpMaxSlideAddition + duration > elapsed
                                           : dvars.DtpMaxSlideAddition + duration > (float)elapsed))
            return 0f;
        if (duration > (float)elapsed)
            return client ? (double)(float)elapsed / duration : (float)elapsed / duration;
        EndDive(pm);
        return 1f;
    }

    /// <summary>Dtp_AirMove (0x00833980): with the new trajectory, a dive that has risen 39 units flattens its apex for dtp_max_apex_duration and then falls only.</summary>
    internal static void AirMove(T6PlayerState ps, T6Pmove pm)
    {
        T6MovementDvars dvars = pm.Dvars;
        if (!dvars.DtpNewTrajectory)
            return;
        // The origin (ps +0x30) must have risen 39 units above the jump origin. t6mp (0x0050eb50) adds 39 to jumpOriginZ on the x87 stack
        // and compares the unrounded sum; the server (0x008339a9) rounds the sum to float.
        if (T6Arithmetic.IsClient ? (double)ps.Origin.Z < (double)ps.JumpOriginZ + 39.0 : ps.Origin.Z < ps.JumpOriginZ + 39f)
            return;
        if (pm.Cmd.ServerTime - ps.JumpTime < dvars.DtpMaxApexDuration)
        {
            ps.Velocity.Z = 0f;
            return;
        }
        float vz = ps.Velocity.Z;
        ps.Velocity.Z = -vz >= 0f ? vz : 0f;
    }

    /// <summary>Dtp_AdjustDamage (0x008333e0): a landing out of a dive scales the fall damage by the fall height between the two dtp_fall_damage heights.</summary>
    internal static int AdjustDamage(T6PlayerState ps, float height, int damage, T6MovementDvars dvars)
    {
        if (!dvars.Dtp || (ps.PmFlags & Diving) == 0)
            return damage;
        float min = dvars.DtpFallDamageMinHeight, max = dvars.DtpFallDamageMaxHeight;
        if (min >= height)
            return 0;
        if (height >= max)
            return 100;
        int scaled = T6PmoveMath.Cvttss2si((height - min) / (max - min) * 100f);
        return scaled >= 100 ? 100 : scaled > 0 ? scaled : 0;
    }
}
