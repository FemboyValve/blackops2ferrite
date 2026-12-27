using System.Numerics;

namespace T6.Game;

/// <summary>
/// The routines PmoveSingle calls that are not yet ported or that need game/engine support.
/// Each member maps to a recovered retail routine; stubs are marked and preserve the
/// dispatch ordering so later subsystem ports only replace the hook body.
/// </summary>
internal interface IT6PmoveHooks : IT6MoveWeaponDefs
{
    // Pre-dispatch weapon gates.
    bool OverlayReticleBlocksMove(T6PlayerState ps) => false;
    bool WeaponAmmoAvailable(T6PlayerState ps) => true;
    bool WeaponOverheating(T6PlayerState ps) => false;
    bool IsDualWield(T6PlayerState ps) => false;
    uint DualWieldWeaponData(T6PlayerState ps) => 0;
    int AmmoInClip(T6PlayerState ps, uint weaponData) => 1;
    /// <summary>BG_UnlimitedAmmo for the given gun (the right gun's weaponData, or the left gun's when dual wielding).</summary>
    bool WeaponUnlimitedAmmo(T6PlayerState ps, uint weaponData) => false;
    bool PlayerDisableWeaponsOnVehicle() => false;
    bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => false;
    bool WeaponOffhandSlotIsEquipment(T6PlayerState ps) => false;

    // Movement-state gates.
    void VehicleMove(T6Pmove pm, T6Pml pml) { }
    bool GametypeCondition(T6Pmove pm) => false;
    void MeleeChargeUpdate(T6Pmove pm, T6Pml pml) { }

    // Per-command view/water. PM_UpdateViewAngles, PM_CheckDuck and PM_UpdatePronePitch are shared code (T6ViewAngles,
    // T6CheckDuck): they read only the usercmd and the playerState, so no host hook stands in for them.
    void AdjustAimSpreadScale(T6Pmove pm, T6Pml pml) { }
    float GetWaterHeight(Vector3 origin);

    // Ground and stance room. PM_UpdateSprint asks PM_CanCrouch / PM_CanStand (the stance code's clearance tests); the host
    // answers through T6CheckDuck, which needs the host's trace.
    void GroundTrace(T6Pmove pm, T6Pml pml);
    bool CanCrouch(T6Pmove pm);
    bool CanStand(T6Pmove pm);

    // pm_type branches.
    void UpdateScriptedAnim(T6Pmove pm, T6Pml pml) { }
    void UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml) { }
    void UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml) { }
    void UpdateSpinLerp(T6Pmove pm, T6Pml pml) { }
    void FlyMove(T6Pmove pm, T6Pml pml) { }
    void ClipCameraToHeliPatch(T6Pmove pm) { }
    void WeaponIdle(T6PlayerState ps) { }
    void WeaponTurret(T6Pmove pm, T6Pml pml) { }
    void TurretNvgTrigger(T6Pmove pm) { }
    void VehicleDrive(T6Pmove pm) { }
    void DtpInterrupt(T6Pmove pm) { }

    // Normal-path movement.
    void UpdateVisionAnims(T6Pmove pm, T6Pml pml) { }
    void DeadMove(T6PlayerState ps) { }
    void CheckLadderMove(T6Pmove pm, T6Pml pml);
    void WeaponThrustCheck(T6Pmove pm, T6Pml pml) { }
    void DtpCheckForEnd(T6Pmove pm) { }
    void AirMove(T6Pmove pm, T6Pml pml);
    void WalkMove(T6Pmove pm, T6Pml pml);
    void SwimMove(T6Pmove pm, T6Pml pml);
    void LadderMove(T6Pmove pm, T6Pml pml);
    void UpdatePush(T6Pmove pm) { }
    void Footsteps(T6Pmove pm, T6Pml pml);
    void Weapon(T6Pmove pm, T6Pml pml) { }
    void FoliageSounds(T6Pmove pm, T6Pml pml) { }
    void FootstepsNotMoving(T6Pmove pm, T6Pml pml, bool p);
    void StepSlideMove(T6Pmove pm, T6Pml pml, uint groundPlane);
    void MantleCheck(T6Pmove pm, T6Pml pml);
    void MantleMove(T6Pmove pm, T6PlayerState ps, T6Pml pml);

    // Entity movers (Pmove's head and tail). A mover carries a player standing on it; the entity system is the game's, so
    // the defaults handle only "no mover": the position and view are unchanged and nothing is rewound.
    /// <summary>BG_AdjustPositionForMover (server 0x0087f1f0): moves origin / angles with ps.moverEntityNum.</summary>
    void AdjustPositionForMover(T6Pmove pm, ref Vector3 origin, ref Vector3 angles)
    {
        if (pm.Ps.MoverEntityNum != 0x3ff && pm.Ps.MoverEntityNum != 0)
            throw new NotSupportedException(
                $"BG_AdjustPositionForMover: ground entity {pm.Ps.MoverEntityNum} (entity movers are not ported)");
    }
    /// <summary>AdjustMovers (server 0x00880610): rewinds the movers to the command time.</summary>
    void AdjustMovers(T6Pmove pm, int serverTime, bool restore) { }
    /// <summary>RestoreMovers (server 0x00880950).</summary>
    void RestoreMovers(T6Pmove pm, bool restore) { }

    // Events.
    /// <summary>BG_AnimScriptEvent(pm, scriptEvent, isContinue, force, &amp;pml-&gt;holdrand) (see <see cref="IT6MoveEnvironment.AnimScriptEvent"/>).</summary>
    int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force) => -1;

    // The weapon-def surface (lane W) is the inherited IT6MoveWeaponDefs: the bg_weaponVariantDefs reads of the movement code.

    // Walk/air/jump callees (lane W).
    /// <summary>pmoveHandlers[pm->handler].isEntWalkable (server G_IsEntWalkable 0x0059d260).</summary>
    bool IsEntWalkable(T6Pmove pm, int entityNum);
    /// <summary>Dtp_Update (server 0x00833bf0): nonzero sends PM_WalkMove to PM_AirMove.</summary>
    int DtpUpdate(T6Pmove pm, T6Pml pml);
    /// <summary>Dtp_AirMove (server 0x00833980).</summary>
    void DtpAirMove(T6PlayerState ps, T6Pmove pm);
    /// <summary>The zombies per-client gravity scale table PM_AirMove reads (server 0x00bb6170, 62 floats).</summary>
    float ZombieClientGravityScale(int clientNum);
    /// <summary>bg_shellshockParms[index].movement.scale (PM_CmdScale_Walk 0x00848b0f).</summary>
    float ShellshockMovementScale(int shellshockIndex);
}

/// <summary>
/// bg_pmove::PmoveSingle (server 0x008510b0; recovered source_part102.cpp:579-1114).
/// The dispatch order, flag transitions, button masks and command-time semantics are
/// transcribed from the recovered source. Routines not yet ported run through
/// <see cref="IT6PmoveHooks"/> so their call sites stay in retail order.
/// </summary>
internal static class T6PmoveSingle
{
    // delta_min from the server initialized data image (established 0.001).
    internal const float DeltaMin = 0.001f;
    // CM_GetWaterHeight's vertical range is +200 / -200 (__real@43480000 / __real@c3480000, 0x00851854..0x00851867);
    // the hook body (lane M's T6Water.GetWaterHeight) owns it.
    // __real@c47a0000 = -1000.0 (0x00b8611c): the vehicle path's damageTimer += (int)(frametime * -1000)
    // (0x008520e6). The base had +1000.
    internal const float DamageTimerScale = -1000.0f;
    // 0x00aba2b8 = 0.25 (the recovery's DCONSTsnd_pitch_timescale): the velocity-from-delta test at 0x00851fea
    // compares |delta|^2 / frametime^2 against |velocity|^2 * 0.25. The base had 0.001.
    internal const float VelocityCorrectionScale = 0.25f;

    internal static void Run(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        T6UserCmd oldcmd = pm.Oldcmd;
        T6Pml pml = new();

        SetStance(pm);
        ps.Waterlevel = 0;
        if ((ps.EFlags2 & 0x10000000) != 0)
            ps.Velocity = Vector3.Zero;
        if ((ps.PmFlags & T6PmFlags.MeleeCharge) != 0)
        {
            cmd.Forwardmove = 127;
            cmd.Rightmove = 0;
        }
        if (((ps.PmFlags & T6PmFlags.WeaponFrozen2) == 0) && ps.Weaponstate != 0x2c &&
            ((ps.OtherFlags & 0x400) == 0))
        {
            if ((ps.PmFlags & T6PmFlags.WeaponFrozen) == 0)
            {
                if (T6MoveWeapons.IsPlayerFrozenByWeapon(ps, hooks) ||
                    ((ps.EFlags2 & 0x10000000) != 0 && (ps.EFlags & 0x4000) == 0))
                {
                    cmd.Forwardmove = 0;
                    cmd.Rightmove = 0;
                    cmd.ButtonBits0 &= ~T6ButtonBits.FrozenByWeaponMask;
                    cmd.ButtonBits1 &= 0;
                    ClearPlayerVelocity(ps);
                }
                else if ((ps.LinkFlags & 4) != 0)
                {
                    cmd.Forwardmove = 0;
                    cmd.Rightmove = 0;
                    cmd.ButtonBits0 &= ~T6ButtonBits.LinkMask;
                    cmd.ButtonBits1 &= 0;
                }
            }
            else
            {
                cmd.ButtonBits0 &= T6ButtonBits.WeaponFrozenMask;
                cmd.ButtonBits1 &= 0;
                cmd.Forwardmove = 0;
                cmd.Rightmove = 0;
                ClearPlayerVelocity(ps);
            }
        }
        else
        {
            cmd.ButtonBits0 &= T6ButtonBits.WeaponFrozen2Mask;
            cmd.ButtonBits1 &= 0;
            // tu11_player_keepZVelocity dvar not ported; retail default keeps z velocity
            // only when the dvar is enabled, so the port zeroes it here.
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
            ps.Velocity.Z = 0;
            ps.Velocity.Y = 0;
            ps.Velocity.X = 0;
            if (ps.VehicleStateEntity != 0x3ff)
                ps.VehicleStateVelocity = Vector3.Zero;
        }
        if (((cmd.ButtonBits0 >> 2) & 1) != 0)
        {
            cmd.ButtonBits0 &= T6ButtonBits.UseLocationMask;
            cmd.ButtonBits1 &= 0;
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        ps.PmFlags &= 0xffffefff;
        uint uVar10 = ps.PmFlags;
        // The retail if/else with gotos at 008513a9/008513ec/00851490 crosses block
        // boundaries; the equivalent decision is computed here. clearProneRaise is the
        // LAB_00851490 action, interruptWeapon the LAB_008513ec action, and the two are
        // mutually exclusive.
        bool clearProneRaise = false;
        bool interruptWeapon = false;
        // Retail 0x00851480: a player who is NOT prone (pm_flags bit 0) always takes LAB_00851490; only a prone
        // player reaches the interrupt tests, so a standing sprinter's weapon is never reset by a strafe press.
        bool notGunnerNotAdsNotVehicle = (uVar10 & T6PmFlags.Prone) != 0 && !hooks.OverlayReticleBlocksMove(ps) &&
            (ps.EFlags & 0x300) == 0 && ps.VehicleStateEntity == 0x3ff;
        if (!notGunnerNotAdsNotVehicle)
        {
            clearProneRaise = true;
        }
        else
        {
            bool forwardUnchanged = cmd.Forwardmove == oldcmd.Forwardmove;
            bool rightIncreased = cmd.Rightmove != oldcmd.Rightmove &&
                MathF.Abs((float)cmd.Rightmove) > MathF.Abs((float)oldcmd.Rightmove);
            bool weaponstateOk = (uVar10 & T6PmFlags.Ads) == 0 && WeaponstateAllowsProneInterrupt(ps) &&
                DualWieldAllowsProneInterrupt(ps, hooks);
            bool forwardIncreased = MathF.Abs((float)cmd.Forwardmove) > MathF.Abs((float)oldcmd.Forwardmove);
            if (forwardUnchanged)
            {
                interruptWeapon = rightIncreased;
                clearProneRaise = !rightIncreased && weaponstateOk;
            }
            else if (forwardIncreased)
            {
                interruptWeapon = true;
                clearProneRaise = false;
            }
            else
            {
                interruptWeapon = rightIncreased;
                clearProneRaise = !rightIncreased && weaponstateOk;
            }
        }
        if (interruptWeapon && (uVar10 & T6PmFlags.Dive) == 0 && InterruptWeaponWithProneMove(ps, hooks))
        {
            ps.PmFlags &= 0xfffffdff;
            T6MoveWeapons.ExitAimDownSight(ps);
        }
        if (clearProneRaise)
            ps.PmFlags &= 0xfffffdff;

        // PM_GetEffectiveStance inlined (bg_pmove:252). Reads ps->waterlevel, which the
        // entry zeroed above, so the viewHeightTarget==22 branch always sees level 0 here.
        int stanceChar;
        if (ps.ViewHeightTarget == 0x16)
        {
            if (ps.Waterlevel < 3)
                stanceChar = (ps.Waterlevel != 0 ? 1 : 0) + 1;
            else
                stanceChar = 0;
        }
        else if (ps.ViewHeightTarget == 0x28)
            stanceChar = 2;
        else
            stanceChar = ps.ViewHeightTarget == 0xb ? 1 : 0;

        if (((ps.PmFlags & T6PmFlags.Ads) != 0) && stanceChar == 1 &&
            !hooks.OverlayReticleBlocksMove(ps))
        {
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        if (ps.FWeaponPosFrac == 0)
            ps.WeaponIdleTime = ps.CommandTime;
        if ((((cmd.ButtonBits0 >> 2) & 1) == 0) || ps.LocationSelectionType != 0)
            ps.EFlags &= 0xffdfffff;
        else
            ps.EFlags |= 0x200000;
        ps.EFlags &= 0xffffffbf;

        // The retail weapon-fire eFlags block gotos to LAB_008515ec/LAB_0085170a across
        // if/else boundaries; the equivalent decision is computed here.
        bool skipWeaponFire = ps.PmType == (int)T6PmType.Intermission ||
            (ps.PmFlags & T6PmFlags.WeaponFrozen) != 0;
        bool setWeaponFire = false;
        if (!skipWeaponFire)
        {
            bool normalPath = (ps.EFlags & 0x4000) == 0 || !hooks.PlayerDisableWeaponsOnVehicle();
            if (normalPath)
            {
                // LAB_008515ec
                if ((ps.EFlags & 0x300) == 0)
                {
                    int weaponstate = ps.Weaponstate;
                    bool primaryWeaponReady = (weaponstate == 0 || weaponstate == 6 || weaponstate == 0x28) &&
                        (hooks.WeaponAmmoAvailable(ps) || hooks.WeaponUnlimitedAmmo(ps, ps.WeaponData)) &&
                        !hooks.WeaponOverheating(ps) && (ps.WeapFlags & 8) == 0;
                    bool primaryFiring = ((int)cmd.ButtonBits0 < 0 && ps.Waterlevel < 4) || 0 < ps.WeaponTime;
                    if (primaryWeaponReady && primaryFiring)
                        setWeaponFire = true;
                    int weaponstateLeft = ps.WeaponstateLeft;
                    bool leftWeaponBusy = weaponstateLeft != 0 && weaponstateLeft != 6 && weaponstateLeft != 0x28;
                    bool leftWeaponFails = leftWeaponBusy || !hooks.IsDualWield(ps);
                    if (!leftWeaponFails)
                    {
                        uint weapon = hooks.DualWieldWeaponData(ps);
                        int ammoInClip = hooks.AmmoInClip(ps, weapon);
                        leftWeaponFails = (ammoInClip == 0 && !hooks.WeaponUnlimitedAmmo(ps, weapon)) ||
                            hooks.WeaponOverheating(ps) ||
                            ((((cmd.ButtonBits0 >> 7) & 1) == 0 || 3 < ps.Waterlevel) &&
                             ps.WeaponTimeLeft < 1);
                    }
                    if (!leftWeaponFails)
                        setWeaponFire = true;
                }
            }
            else
            {
                uint vehicleButtons = cmd.ButtonBits1;
                bool fireButtonsPressed = ((vehicleButtons >> 0x1d & 1) != 0) ||
                    ((vehicleButtons >> 0x1c & 1) != 0);
                if (fireButtonsPressed || (int)cmd.ButtonBits0 < 0)
                    setWeaponFire = true;
            }
        }
        if (setWeaponFire)
            ps.EFlags |= 0x40;
        if (((ps.PmType < 10) && (-1 < (int)cmd.ButtonBits0)) &&
            ((cmd.ButtonBits0 >> 0x17 & 1) == 0))
        {
            ps.PmFlags &= 0xfffffbff;
        }

        pml.Holdrand = unchecked((uint)((((((int)ps.ViewanglesYaw + cmd.ServerTime) * 0x343fd + 0x269ec3) *
            0x343fd + 0x269ec3) * 0x343fd + 0x269ec3) * 0x343fd + 0x269ec3));
        pml.Msec = cmd.ServerTime - ps.CommandTime;
        if (pml.Msec < 1)
            pml.Msec = 1;
        else if (pml.Msec > 200)
            pml.Msec = 200;
        ps.CommandTime = cmd.ServerTime;
        pml.PreviousOrigin = ps.Origin;
        pml.PreviousVelocity = ps.Velocity;
        pml.Frametime = pml.Msec * DeltaMin;
        hooks.AdjustAimSpreadScale(pm, pml);
        T6ViewAngles.Update(pm, (float)pml.Msec, hooks, env);
        float waterHeight = hooks.GetWaterHeight(ps.Origin);
        ps.Waterlevel = T6Prone.WaterLevel(ps.Origin.Z, waterHeight);
        AngleVectors(ps.ViewanglesPitch, ps.ViewanglesYaw, out pml.Forward, out pml.Right, out pml.Up);
        if (cmd.Forwardmove < 0)
            ps.PmFlags |= T6PmFlags.BackwardOrStationary;
        else if ((cmd.Forwardmove > 0) || ((cmd.Forwardmove == 0 && (cmd.Rightmove != 0))))
            ps.PmFlags &= ~T6PmFlags.BackwardOrStationary;
        if (hooks.GametypeCondition(pm))
            ps.PmFlags |= T6PmFlags.GametypeCondition;
        if ((7 < ps.PmType) && ((ps.EFlags2 & 0x10000000) == 0))
        {
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        if ((stanceChar == 1) && ((ps.PmFlags & T6PmFlags.WeaponProneRaise) != 0))
        {
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        if (!T6CheckDuck.DtpCanMove(pm, hooks))
        {
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
        }
        if ((0x11 < ps.VehicleStateEntity) && (ps.VehicleStateEntity != 0x3ff))
            hooks.VehicleMove(pm, pml);
        ps.MantleStateFlags &= ~0x90;
        // localClientConditionUpdateFunc table (25 client handlers) not ported; retail
        // iterates it here between the mantle-flag clear and PM_MeleeChargeUpdate.
        hooks.MeleeChargeUpdate(pm, pml);

        switch ((T6PmType)ps.PmType)
        {
            case T6PmType.NormalLinked:
            case T6PmType.DeadLinked:
                if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                    ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
                pml.GroundPlane = 0;
                pml.AlmostGroundPlane = 0;
                pml.Walking = 0;
                ps.GroundEntityNum = 0x3ff;
                ps.Velocity = Vector3.Zero;
                hooks.UpdateScriptedAnim(pm, pml);
                hooks.UpdateAimDownSightFlag(pm, pml);
                T6Sprint.Update(pm, hooks);
                UpdatePlayerWalkingFlag(pm, hooks);
                DropTimers(pm, pml);
                T6CheckDuck.Run(pm, pml, hooks, env);
                hooks.Footsteps(pm, pml);
                hooks.Weapon(pm, pml);
                ps.BRunLeftGun = true;
                hooks.Weapon(pm, pml);
                ps.BRunLeftGun = false;
                if ((ps.EFlags & 0x4000) != 0)
                    hooks.VehicleDrive(pm);
                if (((ps.PmFlags & T6PmFlags.Dive) != 0) && ps.PmType == (int)T6PmType.NormalLinked)
                {
                    hooks.DtpInterrupt(pm);
                    return;
                }
                break;
            case T6PmType.Spectator:
                if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                    ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
                hooks.UpdateAimDownSightFlag(pm, pml);
                T6Sprint.Update(pm, hooks);
                UpdatePlayerWalkingFlag(pm, hooks);
                T6CheckDuck.Run(pm, pml, hooks, env);
                DropTimers(pm, pml);
                hooks.FlyMove(pm, pml);
                hooks.UpdateAimDownSightLerp(pm, pml);
                hooks.ClipCameraToHeliPatch(pm);
                return;
            case T6PmType.Intermission:
                if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                    ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
                hooks.UpdateAimDownSightFlag(pm, pml);
                T6Sprint.Update(pm, hooks);
                hooks.UpdateAimDownSightLerp(pm, pml);
                return;
            case T6PmType.LastStand:
            case T6PmType.Revivee:
                if (ps.Weaponstate == 0x2c)
                    hooks.WeaponIdle(ps);
                if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                    ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
                ps.EFlags &= 0xfffffcff;
                goto Default;
            default:
            Default:
                if ((ps.Weaponstate == 0x2c) && ((ps.EFlags & 0x300) != 0))
                    ps.Weaponstate = 0x2d;
                if ((ps.Weaponstate == 0x2d) && ((ps.WeapFlags & 0x2000) == 0) &&
                    ((hooks.AmmoInClip(ps, ps.WeaponData) < 1) || ((ps.EFlags & 0x300) == 0)))
                {
                    ps.WeapFlags |= 0x2000;
                    T6PmoveEvents.AddPredictableEvent(ps, 0x2b, 0);
                }
                if ((ps.EFlags & 0x300) != 0)
                {
                    if ((ps.PmFlags & T6PmFlags.Ladder) != 0)
                        ps.PmFlags = ps.PmFlags & 0xfffffff7 | T6PmFlags.LadderWas;
                    ps.GroundEntityNum = 0x3ff;
                    pml.GroundPlane = 0;
                    pml.AlmostGroundPlane = 0;
                    pml.Walking = 0;
                    ps.Velocity = Vector3.Zero;
                    hooks.UpdateAimDownSightFlag(pm, pml);
                    T6Sprint.Update(pm, hooks);
                    UpdatePlayerWalkingFlag(pm, hooks);
                    hooks.TurretNvgTrigger(pm);
                    DropTimers(pm, pml);
                    T6CheckDuck.Run(pm, pml, hooks, env);
                    hooks.UpdateAimDownSightLerp(pm, pml);
                    hooks.Footsteps(pm, pml);
                    if ((ps.EFlags2 & 0x10000000) != 0)
                    {
                        hooks.Weapon(pm, pml);
                        hooks.WeaponTurret(pm, pml);
                        return;
                    }
                    if (ps.Weaponstate != 0x2c && ps.Weaponstate != 0x2d && ps.Weaponstate != 0x2e)
                        hooks.WeaponIdle(ps);
                    hooks.WeaponTurret(pm, pml);
                    return;
                }
                if (((ps.EFlags2 & 0x10000000) == 0) &&
                    ((ps.VehicleStateEntity < 0x12 || (ps.VehicleStateEntity == 0x3ff)) ||
                     ((ps.VehicleStateFlags & 4) == 0)))
                {
                    if ((ps.PmFlags & T6PmFlags.Mantle) == 0)
                    {
                        T6PlayerHull.SetStanding(pm);
                        hooks.UpdateAimDownSightFlag(pm, pml);
                        T6Sprint.Update(pm, hooks);
                        UpdatePlayerWalkingFlag(pm, hooks);
                        T6CheckDuck.Run(pm, pml, hooks, env);
                        hooks.GroundTrace(pm, pml);
                    }
                    hooks.MantleCheck(pm, pml);
                    uVar10 = ps.PmFlags;
                    if ((uVar10 & T6PmFlags.Mantle) != 0)
                    {
                        if ((uVar10 & T6PmFlags.Ladder) != 0)
                            ps.PmFlags = uVar10 & 0xfffffff7 | T6PmFlags.LadderWas;
                        pml.GroundPlane = 0;
                        pml.Walking = 0;
                        ps.GroundEntityNum = 0x3ff;
                        hooks.UpdateAimDownSightFlag(pm, pml);
                        T6Sprint.Update(pm, hooks);
                        UpdatePlayerWalkingFlag(pm, hooks);
                        T6CheckDuck.Run(pm, pml, hooks, env);
                        hooks.MantleMove(pm, ps, pml);
                        hooks.Weapon(pm, pml);
                        ps.BRunLeftGun = true;
                        hooks.Weapon(pm, pml);
                        ps.BRunLeftGun = false;
                        return;
                    }
                    hooks.UpdateScriptedAnim(pm, pml);
                    hooks.UpdateVisionAnims(pm, pml);
                    T6ViewAngles.UpdatePronePitch(pm, pml, env);
                    DropTimers(pm, pml);
                    if ((6 < ps.PmType) && (pml.Walking != 0))
                        hooks.DeadMove(ps);
                    hooks.CheckLadderMove(pm, pml);
                    hooks.WeaponThrustCheck(pm, pml);
                    hooks.DtpCheckForEnd(pm);
                    if ((ps.PmFlags & T6PmFlags.Ladder) == 0)
                    {
                        if (ps.Waterlevel < 4)
                        {
                            if (pml.Walking == 0)
                                hooks.AirMove(pm, pml);
                            else
                                hooks.WalkMove(pm, pml);
                        }
                        else
                            hooks.SwimMove(pm, pml);
                    }
                    else
                        hooks.LadderMove(pm, pml);
                    hooks.UpdatePush(pm);
                    hooks.GroundTrace(pm, pml);
                    hooks.Footsteps(pm, pml);
                    hooks.Weapon(pm, pml);
                    ps.BRunLeftGun = true;
                    hooks.Weapon(pm, pml);
                    ps.BRunLeftGun = false;
                    hooks.FoliageSounds(pm, pml);
                    CorrectVelocityFromDelta(pm, pml);
                    return;
                }
                hooks.GroundTrace(pm, pml);
                hooks.UpdateAimDownSightFlag(pm, pml);
                T6Sprint.Update(pm, hooks);
                DropTimers(pm, pml);
                hooks.UpdateSpinLerp(pm, pml);
                if ((ps.EFlags & 0x4000) != 0)
                    hooks.VehicleDrive(pm);
                hooks.UpdateAimDownSightLerp(pm, pml);
                hooks.StepSlideMove(pm, pml, (uint)(pml.GroundPlane == 0 ? 1 : 0));
                ps.DamageTimer += T6PmoveMath.Cvttss2si(pml.Frametime * DamageTimerScale);
                if (ps.DamageTimer < 1)
                    ps.DamageTimer = 0;
                hooks.FootstepsNotMoving(pm, pml, true);
                hooks.Weapon(pm, pml);
                ps.BRunLeftGun = true;
                hooks.Weapon(pm, pml);
                ps.BRunLeftGun = false;
                break;
        }
    }

    // set_stance (server 0x00851020; source_part123.cpp:353).
    static void SetStance(T6Pmove pm)
    {
        T6PlayerHull.SetStanding(pm);
        if ((pm.Ps.PmFlags & T6PmFlags.Prone) != 0)
        {
            pm.Maxs.Z = T6PlayerHull.ProneMaxsZ; // the prone hull (set_stance 0x0085107d)
            return;
        }
        if ((pm.Ps.PmFlags & T6PmFlags.Ducked) != 0)
            pm.Maxs.Z = T6PlayerHull.CrouchMaxsZ; // the crouch hull (set_stance 0x00851093)
    }

    // ClearPlayerVelocity (server 0x00850e90; source_part29.cpp:525).
    static void ClearPlayerVelocity(T6PlayerState ps)
    {
        ps.Velocity.X = 0;
        ps.Velocity.Y = 0;
        ps.Velocity.Z = 0;
    }

    // AngleVectors (server 0x006f9470, com_math_anglevectors.cpp:65; t6mp 0x0056bdc0) of the viewangles PmoveSingle passes
    // (source_part102.cpp:850), with the roll the port's playerState does not carry (0: sr = 0, cr = 1):
    //   forward = (cp*cy, cp*sy, -sp)
    //   right   = (cr*sy - sr*sp*cy, -cr*cy - sr*sp*sy, -sr*cp) = (sy, -cy, -0)
    //   up      = (cr*sp*cy + sr*sy, cr*sp*sy - sr*cy, cr*cp)   = (sp*cy, sp*sy, cp)
    // Quake axes: +y is the player's left, so at yaw 0 right is -y. (The port once had right and up negated, which turned
    // +moveright into a move to the left: A and D were swapped in game.)
    internal static void AngleVectors(float pitch, float yaw, out Vector3 forward,
        out Vector3 right, out Vector3 up)
    {
        float radians = pitch * (MathF.PI / 180f);
        float sp = MathF.Sin(radians), cp = MathF.Cos(radians);
        float radians2 = yaw * (MathF.PI / 180f);
        float sy = MathF.Sin(radians2), cy = MathF.Cos(radians2);
        forward = new(cp * cy, cp * sy, -sp);
        right = new(sy, -cy, -0.0f);
        up = new(sp * cy, sp * sy, cp);
    }

    // PM_DropTimers (server 0x0084da30; source_part99.cpp:1015).
    static void DropTimers(T6Pmove pm, T6Pml pml)
    {
        T6PlayerState ps = pm.Ps;
        if (ps.PmTime != 0)
        {
            if (((ps.PmFlags & T6PmFlags.LadderTop) != 0) && ps.GroundEntityNum == 0x3fe)
            {
                ps.PmFlags &= 0xf7ffffff;
                ps.PmTime = 0;
            }
            if (pml.Msec < ps.PmTime)
                ps.PmTime -= pml.Msec;
            else
            {
                if ((ps.PmFlags & T6PmFlags.Jumped) != 0)
                {
                    ps.PmFlags &= 0xffffbfff;
                    ps.JumpOriginZ = 0;
                }
                ps.PmFlags &= 0xf7ffbe7f;
                ps.PmTime = 0;
            }
        }
        // source_part99.cpp:1036-1045: legsTimer / torsoTimer (the base decremented weaponTime here).
        if (ps.LegsTimer > 0 && (ps.LegsTimer -= pml.Msec) < 0)
            ps.LegsTimer = 0;
        if (ps.TorsoTimer > 0 && (ps.TorsoTimer -= pml.Msec) < 0)
            ps.TorsoTimer = 0;
    }

    // PM_UpdatePlayerWalkingFlag (server 0x0084f620; source_part100.cpp:959).
    static void UpdatePlayerWalkingFlag(T6Pmove pm, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        ps.PmFlags &= 0xffffffbf;
        uint uVar1 = ps.PmFlags;
        if ((((ps.PmType < 10) && (((pm.Cmd.ButtonBits0 >> 0x14 & 1) != 0)) &&
             ((uVar1 & 1) == 0)) &&
            (((((uVar1 & T6PmFlags.Ads) != 0 && ps.Weaponstate != 0xb) &&
               (ps.Weaponstate != 0xd && (ps.Weaponstate != 0xe && (ps.Weaponstate != 0x10)))) &&
              (ps.Weaponstate != 0xf))) &&
             ((ps.Weaponstate != 0xc && (ps.Weaponstate != 0x11)) && (ps.Weaponstate != 0x12))))
        {
            if (!T6MoveWeapons.HasPerk(ps, 0x3b, hooks))
                ps.PmFlags = uVar1 | T6PmFlags.WalkingAds;
        }
    }

    // PM_InteruptWeaponWithProneMove (server 0x00864e50; bg_weapons:1965).
    static bool InterruptWeaponWithProneMove(T6PlayerState ps, IT6PmoveHooks hooks)
    {
        int weaponstate = ps.Weaponstate;
        bool inInterruptibleState = weaponstate != 0 && weaponstate != 1 && weaponstate != 2 &&
            weaponstate != 3 && weaponstate != 4 && weaponstate != 5 &&
            weaponstate != 0xb && weaponstate != 0xd && weaponstate != 0xe &&
            weaponstate != 0x10 && weaponstate != 0xf && weaponstate != 0xc &&
            weaponstate != 0x11 && weaponstate != 0x12 && weaponstate != 7 && weaponstate != 8;
        if (inInterruptibleState)
        {
            bool busyState = (weaponstate == 0x23 || weaponstate == 6 || weaponstate == 0x28 ||
                weaponstate == 0x13 || weaponstate == 0x14 || weaponstate == 0x15 ||
                (0x15 < weaponstate && weaponstate < 0x1e) || weaponstate == 0x2a ||
                weaponstate == 0x2b || (0x1d < weaponstate && weaponstate < 0x23));
            if (busyState)
                return false;
            if (weaponstate < 0x3b || 0x40 < weaponstate)
                hooks.WeaponIdle(ps);
        }
        return true;
    }

    static bool WeaponstateAllowsProneInterrupt(T6PlayerState ps)
    {
        int weaponstate = ps.Weaponstate;
        return weaponstate == 0 || weaponstate == 1 || weaponstate == 2 || weaponstate == 3 ||
            weaponstate == 4 || weaponstate == 5 || weaponstate == 0xb;
    }

    static bool DualWieldAllowsProneInterrupt(T6PlayerState ps, IT6PmoveHooks hooks)
    {
        int weaponstate = ps.Weaponstate;
        return !hooks.IsDualWield(ps) || ps.WeaponstateLeft == 0 ||
            ps.WeaponstateLeft == 0xb || weaponstate == 1 || weaponstate == 2 ||
            weaponstate == 3 || weaponstate == 4 || weaponstate == 5 ||
            (0x3b < weaponstate && weaponstate < 0x40);
    }

    // PmoveSingle's closing velocity correction and snap (server 0x00851f6a..0x00852060). If the command moved the
    // player less than half as far as its velocity implies (|delta|^2 / frametime^2 < |velocity|^2 * 0.25),
    // the velocity becomes delta * (1 / frametime). Then, unless this is a zombies session with otherFlags 0x20,
    // every velocity component is truncated toward zero (cvttss2si / cvtsi2ss).
    internal static void CorrectVelocityFromDelta(T6Pmove pm, T6Pml pml)
    {
        T6PlayerState ps = pm.Ps;
        float dx = ps.Origin.X - pml.PreviousOrigin.X;
        float dy = ps.Origin.Y - pml.PreviousOrigin.Y;
        float dz = ps.Origin.Z - pml.PreviousOrigin.Z;
        float moved = dy * dy + dx * dx + dz * dz;
        float speed = ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y +
            ps.Velocity.Z * ps.Velocity.Z;
        float frametime = pml.Frametime;
        if (speed * VelocityCorrectionScale > moved / (frametime * frametime))
        {
            float inverse = 1.0f / frametime;
            ps.Velocity = new(dx * inverse, dy * inverse, dz * inverse);
        }
        if ((pm.SessionModeState & 0x10) != 0 && (ps.OtherFlags & 0x20) != 0)
            return;
        ps.Velocity = new(T6PmoveMath.Cvttss2si(ps.Velocity.X), T6PmoveMath.Cvttss2si(ps.Velocity.Y),
            T6PmoveMath.Cvttss2si(ps.Velocity.Z));
    }
}
