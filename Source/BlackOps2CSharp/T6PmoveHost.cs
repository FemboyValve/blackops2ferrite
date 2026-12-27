using System.Numerics;

namespace T6.Game;

/// <summary>
/// What a pmove host needs from the world it runs in: the capsule trace over the static world and the entities, the
/// point traces of the water code, entity ground, undertow, the mantle animations and the weapon definitions. The client
/// implements it over the Ferrite world (<see cref="FerritePmoveWorld"/>), the dedicated server over its entity and clip
/// map world. Everything else a Pmove needs is shared code (<see cref="T6PmoveHost"/> and the ported routines).
/// </summary>
internal interface IT6PmoveWorld
{
    bool GetEntityVelocity(int localClientNum, int entityNum, out Vector3 velocity)
    {
        velocity = default;
        return false;
    }
    /// <summary>PM_MeleeChargeUpdate's lag compensation (the server handler only): G_AntiLagRewindClientPos before the
    /// charge is aimed, G_AntiLag_RestoreClientPos after the catch-up velocity.</summary>
    void MeleeChargeRewind(T6Pmove pm) { }
    void MeleeChargeRestore(T6Pmove pm) { }
    /// <summary>pmoveHandlers[handler].getEntityOriginAngles; unavailable handlers take the retail friction fallback.</summary>
    bool GetEntityOriginAngles(int localClientNum, int entityNum, out Vector3 origin, out Vector3 angles)
    {
        origin = angles = default;
        return false;
    }
    /// <summary>pmoveHandlers[handler].trace (G_TraceCapsule on the server): the static world and the entities.</summary>
    T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask);
    /// <summary>CM_TracePointDown's world point trace.</summary>
    T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask);
    /// <summary>SV_TracePointToEntity (CM_GetWaterHeight's waterbrush path).</summary>
    T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum);
    /// <summary>pmoveHandlers[handler].isEntWalkable (G_IsEntWalkable, server 0x0059d260).</summary>
    bool IsEntWalkable(T6Pmove pm, int entityNum);
    /// <summary>CM_GetWaterForce: the undertow volume at a point.</summary>
    bool GetWaterForce(Vector3 point, out Vector3 direction, out float force);
    /// <summary>s_mantleAnims (PLAYER_MANTLE XAnims); null until the animation data is available.</summary>
    IT6MantleAnims? MantleAnims { get; }

    /// <summary>bg_weaponVariantDefs[weaponData &amp; 0xff] and its weapDef, the fields movement reads.</summary>
    T6MoveWeaponDef WeaponDef(uint weaponData);
    /// <summary>variant->attachments[index] of the weapon's variant.</summary>
    T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index);
    /// <summary>bg_weaponAttachmentDefault.</summary>
    T6MoveWeaponAttachment DefaultWeaponAttachment();
    /// <summary>BG_GetAmmoInClip(ps, weaponData): the clip of the given gun (the right gun's, or the left gun's when dual wielding).</summary>
    int AmmoInClip(T6PlayerState ps, uint weaponData);
    /// <summary>
    /// entity_is_a_mover(entityNum, num_entities) (server 0x0087fa60): 0 &lt;= n &lt; level.num_entities and the entity's
    /// s.lerp.eFlags2 has 0x80000000. Gates BG_AdjustPositionForMover / AdjustMovers / RestoreMovers; a world without entity
    /// movers answers false (the default).
    /// </summary>
    bool EntityIsAMover(int entityNum) => false;
    /// <summary>
    /// Pmove's BG_AdjustPositionForMover(pm-&gt;handler, ..., ps.moverEntityNum, ps.commandTime, cmd.serverTime, &amp;ps.origin,
    /// viewangles) (t6zm 00655d90 / t6mp 004713c0). The server world carries the player with the mover's pose history
    /// (T6ServerGame.BG_AdjustPositionForMover). The default (a client world: the cg mover_info map and cg_entities prevState
    /// are not ported) leaves the pose as it is and refuses a real mover.
    /// </summary>
    void AdjustPositionForMover(T6Pmove pm, ref Vector3 origin, ref Vector3 angles)
    {
        if (EntityIsAMover(pm.Ps.MoverEntityNum))
            throw new NotSupportedException($"BG_AdjustPositionForMover: mover entity {pm.Ps.MoverEntityNum} (the client mover_info map is not ported)");
    }
    /// <summary>AdjustMovers(pm-&gt;handler, ..., cmd.serverTime, false) (t6mp 0056a600): the listed movers rewound to the time.
    /// The server world rewinds sv_movers; the default (client: cg.movers) refuses a player on a real mover.</summary>
    void AdjustMovers(T6Pmove pm, int serverTime)
    {
        if (EntityIsAMover(pm.Ps.MoverEntityNum))
            throw new NotSupportedException($"AdjustMovers: mover entity {pm.Ps.MoverEntityNum} (the client movers are not ported)");
    }
    /// <summary>RestoreMovers(pm-&gt;handler, ..., false) (t6mp 004d2920).</summary>
    void RestoreMovers(T6Pmove pm)
    {
        if (EntityIsAMover(pm.Ps.MoverEntityNum))
            throw new NotSupportedException($"RestoreMovers: mover entity {pm.Ps.MoverEntityNum} (the client movers are not ported)");
    }
    /// <summary>The weapon's freezeMovementWhenFiring (WeaponDef +0x740).</summary>
    bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => false;

    // ---- the per-client footstep animation state (bgs clientInfo_t; PM_Footsteps_TurnAnim / PM_Footsteps_NotMoving) ----
    /// <summary>The turn-in-place words of clientInfo[clientNum] (+0x680 / +0x684). The default is a per-world array of 18.</summary>
    ref T6ClientInfoTurn ClientInfoTurn(int clientNum) => ref T6DefaultClientInfoStore.For(this).Turn[clientNum];
    /// <summary>PM_Footsteps' reset of clientInfo[clientNum] + 0x680 (every client below com_maxclients, each Pmove).</summary>
    void ClearFootstepState(int clientNum) => T6DefaultClientInfoStore.For(this).Turn[clientNum].Turn0 = 0;
    /// <summary>clientInfo[clientNum] + 0x4f0: nonzero while a turn animation is playable (set by the animation system).</summary>
    bool ClientInfoTurnAnimActive(int clientNum) => T6DefaultClientInfoStore.For(this).TurnAnimActive[clientNum] != 0;
    /// <summary>com_maxclients (the clientInfo array bound).</summary>
    int MaxClients => T6DefaultClientInfoStore.Clients;
    /// <summary>The bgs time the turn hold is measured on (bgs->time; level time on the server, the client time on a client).</summary>
    int AnimationTime(T6Pmove pm) => pm.Ps.CommandTime;
    /// <summary>player_turnAnims.</summary>
    bool PlayerTurnAnims => true;
}

/// <summary>
/// The retail routines of one Pmove that are not world services: PmoveSingle's hooks, the water, ladder, mantle, walk, air,
/// jump and ground environments, wired to the shared ports (T6PmoveWalk, T6PmoveAir, T6Ladder, T6Water, T6Mantle,
/// T6PmoveGround, T6Dtp, T6Footsteps). One instance serves every <see cref="T6Pmove"/> of a host (the server's 18 clients, the
/// client's local player); the only host-specific part is the <see cref="IT6PmoveWorld"/>. Routines whose subsystem is not
/// ported (zombies' hatches and gravity table, shellshock) are loud traps.
/// </summary>
internal sealed partial class T6PmoveHost : IT6PmoveHooks, IT6MoveEnvironment, IT6GroundEnvironment // G5a: partial (T6PmoveHostWeapons.cs)
{
    readonly IT6PmoveWorld world;
    readonly T6FootstepDvars footstepDvars;

    internal T6PmoveHost(IT6PmoveWorld world, T6MovementDvars dvars, T6FootstepDvars? footstepDvars = null)
    {
        this.world = world ?? throw new ArgumentNullException(nameof(world));
        Dvars = dvars ?? throw new ArgumentNullException(nameof(dvars));
        this.footstepDvars = footstepDvars ?? new T6FootstepDvars();
    }

    /// <summary>The retail dvar globals; every <see cref="T6Pmove.Dvars"/> of this host's clients is this instance.</summary>
    public T6MovementDvars Dvars { get; }

    /// <summary>sSessionModeState (server 0x026647c8): bit 0x10 is the zombies session.</summary>
    public uint SessionModeState { get; set; }

    /// <summary>
    /// The player animation script (T6AnimScriptHost), null until the game has the script data (the plugin's playeranim.script).
    /// BG_AnimScriptEvent / BG_AnimScriptAnimation / BG_PlayAnim route through it; without it they choose nothing.
    /// </summary>
    public IT6PlayerAnimScript? AnimScripts { get; set; }

    // ---- IT6PmoveHooks: the PmoveSingle routines. ----
    // Entity movers: Pmove's BG_AdjustPositionForMover / AdjustMovers / RestoreMovers are the world's (the server world
    // carries the player and rewinds sv_movers; see IT6PmoveWorld).
    void IT6PmoveHooks.AdjustPositionForMover(T6Pmove pm, ref Vector3 origin, ref Vector3 angles) =>
        world.AdjustPositionForMover(pm, ref origin, ref angles);
    void IT6PmoveHooks.AdjustMovers(T6Pmove pm, int serverTime, bool restore) => world.AdjustMovers(pm, serverTime);
    void IT6PmoveHooks.RestoreMovers(T6Pmove pm, bool restore) => world.RestoreMovers(pm);

    // CM_GetWaterHeight (server 0x0065c150): PmoveSingle passes +200 / -200 (__real@43480000 / __real@c3480000).
    float IT6PmoveHooks.GetWaterHeight(Vector3 origin) =>
        T6Water.GetWaterHeight(origin, T6Water.HeightUp, T6Water.HeightDown, this);

    void IT6PmoveHooks.GroundTrace(T6Pmove pm, T6Pml pml) => T6PmoveGround.GroundTrace(pm, pml, this);
    bool IT6PmoveHooks.CanCrouch(T6Pmove pm) => T6CheckDuck.CanCrouch(pm, this);
    bool IT6PmoveHooks.CanStand(T6Pmove pm) => T6CheckDuck.CanStand(pm, this);
    void IT6PmoveHooks.WalkMove(T6Pmove pm, T6Pml pml) => T6PmoveWalk.WalkMove(pm, pml, this, this);
    void IT6PmoveHooks.AirMove(T6Pmove pm, T6Pml pml) => T6PmoveAir.AirMove(pm, pml, this, this);
    void IT6PmoveHooks.StepSlideMove(T6Pmove pm, T6Pml pml, uint gravity) =>
        T6PmoveGround.StepSlideMove(pm, pml, (int)gravity, this);
    void IT6PmoveHooks.CheckLadderMove(T6Pmove pm, T6Pml pml) => T6Ladder.CheckLadderMove(pm, pml, this);
    void IT6PmoveHooks.DeadMove(T6PlayerState ps) => T6PmoveShared.DeadMove(ps);
    void IT6PmoveHooks.FlyMove(T6Pmove pm, T6Pml pml) => T6PmoveShared.FlyMove(pm, pml, this);
    void IT6PmoveHooks.SwimMove(T6Pmove pm, T6Pml pml) => T6Water.SwimMove(pm, pml, this);
    void IT6PmoveHooks.LadderMove(T6Pmove pm, T6Pml pml) => T6Ladder.LadderMove(pm, pml, this);
    // PM_Footsteps (server 0x0084d140): the bob cycle and xyspeed the view bobs with (T6Footsteps is the port).
    void IT6PmoveHooks.Footsteps(T6Pmove pm, T6Pml pml) => T6Footsteps.Footsteps(pm, pml, this, footstepDvars);
    void IT6PmoveHooks.FootstepsNotMoving(T6Pmove pm, T6Pml pml, bool p) => T6Footsteps.NotMoving(pm, pml, p, this, footstepDvars);
    // Mantle_Start needs the PLAYER_MANTLE XAnims (G6); until a provider exists mantling is unavailable, not faked.
    void IT6PmoveHooks.MantleCheck(T6Pmove pm, T6Pml pml)
    {
        if (world.MantleAnims is not null)
            T6Mantle.Check(pm, pml, this);
    }
    void IT6PmoveHooks.MantleMove(T6Pmove pm, T6PlayerState ps, T6Pml pml) => T6Mantle.Move(pm, ps, pml, this);

    // The weapon-def surface (T6MoveWeapons reads weapon data only through it).
    // (shared by IT6PmoveHooks and IT6MoveEnvironment: PM_Footsteps reads the same bg_weaponVariantDefs as the walk code)
    T6MoveWeaponDef IT6MoveWeaponDefs.WeaponDef(uint weaponData) => world.WeaponDef(weaponData);
    T6MoveWeaponAttachment IT6MoveWeaponDefs.WeaponAttachment(uint weaponData, uint index) =>
        world.WeaponAttachment(weaponData, index);
    T6MoveWeaponAttachment IT6MoveWeaponDefs.DefaultWeaponAttachment() => world.DefaultWeaponAttachment();
    bool IT6PmoveHooks.WeaponFreezeMovementWhenFiring(T6PlayerState ps) => world.WeaponFreezeMovementWhenFiring(ps);
    int IT6PmoveHooks.AmmoInClip(T6PlayerState ps, uint weaponData) => world.AmmoInClip(ps, weaponData);

    bool IT6PmoveHooks.IsEntWalkable(T6Pmove pm, int entityNum) => world.IsEntWalkable(pm, entityNum);

    // Dive-to-prone (bg_dtp, T6Dtp): Dtp_Update 0x00833bf0, Dtp_AirMove 0x00833980, Dtp_Interrupt 0x00833620, Dtp_CheckForEnd 0x008336c0.
    int IT6PmoveHooks.DtpUpdate(T6Pmove pm, T6Pml pml) => T6Dtp.Update(pm, pml, this, this);
    void IT6PmoveHooks.DtpAirMove(T6PlayerState ps, T6Pmove pm) => T6Dtp.AirMove(ps, pm);
    void IT6PmoveHooks.DtpInterrupt(T6Pmove pm) => T6Dtp.Interrupt(pm);
    void IT6PmoveHooks.DtpCheckForEnd(T6Pmove pm) => T6Dtp.CheckForEnd(pm);
    internal T6EntityAnimRates EntityAnimRates { get; set; } = new();
    float IT6PmoveHooks.ZombieClientGravityScale(int clientNum) => EntityAnimRates.Client(clientNum);
    byte[][]? shellShockParameters;
    internal void BindShellShockParameters(byte[][] parameters)
    {
        if(parameters.Length!=16 || parameters.Any(x=>x.Length!=0x204))
            throw new InvalidDataException("BG_GetShellShockParms requires the actual sixteen source parameter blocks");
        shellShockParameters=parameters;
    }
    /// <summary>bg_shellshockParms[index].animation.affect (shellshock_parms_t +0x1d8: the .shock file's "animation").</summary>
    internal bool ShellshockAnimationAffect(int shellshockIndex)
    {
        if((uint)shellshockIndex>=16)throw new InvalidDataException("BG_GetShellShockParms index outside source table");
        var parms=(shellShockParameters ?? throw new NotSupportedException("BG_GetShellShockParms requires the authored source parameter owner"))[shellshockIndex];
        return parms[0x1d8]!=0;
    }
    // PM_UpdateVisionAnims (server 008477e0).
    void IT6PmoveHooks.UpdateVisionAnims(T6Pmove pm, T6Pml pml) => T6VisionAnims.Update(pm, pml, ShellshockAnimationAffect, AnimScripts);
    float IT6PmoveHooks.ShellshockMovementScale(int shellshockIndex)
    {
        if((uint)shellshockIndex>=16)throw new InvalidDataException("BG_GetShellShockParms index outside source table");
        var parms=(shellShockParameters ?? throw new NotSupportedException("BG_GetShellShockParms requires the authored source parameter owner"))[shellshockIndex];
        return System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(parms.AsSpan(0x1d4));
    }

    // ---- IT6MoveEnvironment: the world services and the routines the lane M ports call back into. ----

    bool IT6MoveEnvironment.ZombieSessionMode => (SessionModeState & 0x10) != 0;

    // PM_trace (server 0x00846c80): refresh the shared proximity prims for the swept box, then the handler's trace.
    T6Trace IT6MoveEnvironment.Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, uint contentMask)
    {
        pm.Gjk?.Proximity.UpdateTrace(start, end, mins, maxs, unchecked((int)contentMask));
        return world.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
    }
    T6Trace IT6MoveEnvironment.HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum,
        uint contentMask) => world.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
    T6Trace IT6MoveEnvironment.TracePointWorld(Vector3 start, Vector3 end, uint contentMask) =>
        world.TracePointWorld(start, end, contentMask);
    T6Trace IT6MoveEnvironment.TracePointToEntity(Vector3 start, Vector3 end, int entityNum) =>
        world.TracePointToEntity(start, end, entityNum);
    void IT6MoveEnvironment.StepSlideMove(T6Pmove pm, T6Pml pml, int gravity) =>
        T6PmoveGround.StepSlideMove(pm, pml, gravity, this);
    bool IT6MoveEnvironment.JumpCheck(T6Pmove pm, T6Pml pml) => T6Jump.Check(pm, pml, this);
    void IT6MoveEnvironment.AirMove(T6Pmove pm, T6Pml pml) => T6PmoveAir.AirMove(pm, pml, this, this);
    // The player animation script (BG_AnimScriptEvent / BG_AnimScriptAnimation / BG_PlayAnim): the host's animation script
    // host (T6AnimScriptHost), when the game provides one. Without one nothing is chosen, as before the animation layer.
    int IT6MoveEnvironment.AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force) =>
        AnimScripts?.AnimScriptEvent(pm, scriptEvent, isContinue, force, ref pml.Holdrand) ?? -1;
    int IT6MoveEnvironment.AnimScriptAnimation(T6Pmove pm, int moveType, int force) =>
        AnimScripts?.AnimScriptAnimation(pm, moveType, force) ?? -1;
    int IT6MoveEnvironment.PlayAnim(T6PlayerState ps, int animNum, int bodyPart, int forceDuration, int setTimer, int isContinue,
        int force) => AnimScripts?.PlayAnim(ps, animNum, bodyPart, forceDuration, setTimer, isContinue, force) ?? -1;
    bool IT6MoveEnvironment.ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) =>
        T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(ps, this), (uint)perk, this);
    bool IT6MoveEnvironment.WeaponMountable(T6PlayerState ps) => world.WeaponDef(ps.WeaponData).MountableWeapon;
    int IT6MoveEnvironment.AmmoInClip(T6PlayerState ps) => world.AmmoInClip(ps, ps.WeaponData);
    int IT6MoveEnvironment.WeaponType(uint weaponData) => world.WeaponDef(weaponData).WeaponType;
    ref T6ClientInfoTurn IT6MoveEnvironment.ClientInfoTurn(int clientNum) => ref world.ClientInfoTurn(clientNum);
    void IT6MoveEnvironment.ClearFootstepState(int clientNum) => world.ClearFootstepState(clientNum);
    bool IT6MoveEnvironment.ClientInfoTurnAnimActive(int clientNum) => world.ClientInfoTurnAnimActive(clientNum);
    int IT6MoveEnvironment.MaxClients => world.MaxClients;
    int IT6MoveEnvironment.AnimationTime(T6Pmove pm) => world.AnimationTime(pm);
    bool IT6MoveEnvironment.PlayerTurnAnims => world.PlayerTurnAnims;
    bool IT6MoveEnvironment.GetWaterForce(Vector3 point, out Vector3 direction, out float force) =>
        world.GetWaterForce(point, out direction, out force);
    float IT6MoveEnvironment.MeleeChargeFriction(T6Pmove pm, T6Pml pml) =>
        T6PmoveShared.MeleeChargeFriction(pm, pml, world);
    float IT6MoveEnvironment.DtpReduceFriction(T6Pmove pm, T6PlayerState ps) => (float)T6Dtp.ReduceFriction(pm, ps, this);
    double IT6MoveEnvironment.DtpReduceFrictionScale(T6Pmove pm, T6PlayerState ps) => T6Dtp.ReduceFriction(pm, ps, this);
    bool IT6MoveEnvironment.HatchCheck(T6Pmove pm, T6Pml pml) =>
        T6Mantle.CheckHatchSurface(pm, pml, this);
    IT6MantleAnims? IT6MoveEnvironment.MantleAnims => world.MantleAnims;

    // ---- IT6GroundEnvironment: T6PmoveGround's view of the player. ----

    bool IT6GroundEnvironment.IsEntWalkable(T6Pmove pm, int entityNum) => world.IsEntWalkable(pm, entityNum);
    T6FootstepDvars IT6GroundEnvironment.FootstepDvars => footstepDvars;
    int IT6GroundEnvironment.AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force) =>
        ((IT6MoveEnvironment)this).AnimScriptEvent(pm, pml, scriptEvent, isContinue, force);
    bool IT6GroundEnvironment.ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) =>
        ((IT6MoveEnvironment)this).ViewmodelWeaponHasPerk(ps, perk);
    // PM_VerifyPronePosition's BG_CheckProne(origin, 15, 30, proneDirection, &fTorsoPitch, &fWaistPitch, already prone,
    // on ground, walkable, handler, PCT_CLIENT, 50) (server 0x00855de0).
    bool IT6GroundEnvironment.CheckProneAt(T6Pmove pm, Vector3 origin) =>
        T6BgCheckProne.Check(pm, this, T6BgCheckProne.Args(origin, pm.Ps.ProneDirection, true, true, true,
            T6BgCheckProne.BodyLengthStationary), true);
}
