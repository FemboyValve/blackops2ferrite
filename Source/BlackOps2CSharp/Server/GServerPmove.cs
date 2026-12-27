using System.Numerics;

namespace T6.Game;

// ============================================================================
// The server's Pmove: lane H's shared driver (T6PmoveDriver -> T6PmoveHost) over the server's world. The movement code is
// the same as the client prediction's; what differs is IT6PmoveWorld, here the level's collision extracted from the zone
// the server loaded (GSvCollision.cs): the CM traces over the provider query geometry, the GJK player traces over the
// t6.clipmap, and the weapon definitions the weapon lane registered.
// ============================================================================

/// <summary>
/// pmoveHandlers[1] (the server thread's handler) services for PmoveSingle: lane H's static world (the T6 CM over the level's
/// provider geometry) plus what only the server game has: the entity half of G_TraceCapsule (GSvTrace.cs), entity movers
/// (entity_is_a_mover) and the weapon definitions the weapon lane registered.
/// </summary>
internal sealed class ServerPmoveWorld(T6ServerGame game) : T6StaticPmoveWorld(game.LevelCollision.Geometry), IT6PmoveWorld
{
    public override IT6MantleAnims? MantleAnims => game.MantleAnimations;
    public override T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask)
    {
        T6Trace trace = base.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
        game.SV_TraceCapsuleEntities(start, mins, maxs, end, passEntityNum, contentMask, ref trace);
        return trace;
    }

    // entity_is_a_mover (0087fa60).
    public bool EntityIsAMover(int entityNum) => game.EntityIsAMover(entityNum);

    // Pmove's mover head and tail with handler 1 (GMoverAdjust.cs, GMoverInfo.cs): the player carried from ps.commandTime to
    // cmd.serverTime by ps.moverEntityNum (any entity, mover or not, but 0x3ff / 0x3fe), sv_movers rewound to cmd.serverTime
    // around the move without relinking.
    public void AdjustPositionForMover(T6Pmove pm, ref Vector3 origin, ref Vector3 angles)
    {
        Span<float> o = [origin.X, origin.Y, origin.Z], a = [angles.X, angles.Y, angles.Z];
        game.BG_AdjustPositionForMover(pm.Ps.MoverEntityNum, pm.Ps.CommandTime, pm.Cmd.ServerTime, o, a);
        origin = new Vector3(o[0], o[1], o[2]);
        angles = new Vector3(a[0], a[1], a[2]);
    }
    public void AdjustMovers(T6Pmove pm, int serverTime) => game.AdjustMovers(serverTime, link: false);
    public void RestoreMovers(T6Pmove pm) => game.RestoreMovers(link: false);

    public override bool IsEntWalkable(T6Pmove pm, int entityNum) => game.PmoveEntityIsWalkable(entityNum);

    public bool GetEntityOriginAngles(int localClientNum, int entityNum, out Vector3 origin, out Vector3 angles) =>
        game.PmoveEntityOriginAngles(entityNum, out origin, out angles);
    public bool GetEntityVelocity(int localClientNum, int entityNum, out Vector3 velocity) =>
        game.PmoveEntityVelocity(entityNum, out velocity);
    public void MeleeChargeRewind(T6Pmove pm) => game.PmoveMeleeChargeRewind(pm.Ps.ClientNum);
    public void MeleeChargeRestore(T6Pmove pm) => game.PmoveMeleeChargeRestore();

    // The bgs clientInfo footstep turn state lives in the game's level_bgs.clientinfo[n] (t6mp 0234b808 + n * 0x808): the two
    // words at +0x680 (hold time, direction byte), the "turn animation active" word at +0x4f0 (the animation system's), the
    // bgs time is level.time, com_maxclients bounds the clients PM_Footsteps clears. ClientConnect's clientinfo memset resets them.
    const uint ClientInfoTurnOffset = 0x680, ClientInfoTurnAnimActiveOffset = 0x4f0;

    public ref T6ClientInfoTurn ClientInfoTurn(int clientNum) =>
        ref game.mem.R<T6ClientInfoTurn>(T6GameMemory.ClientInfoAddress + (uint)clientNum * 0x808 + ClientInfoTurnOffset);
    public void ClearFootstepState(int clientNum) => ClientInfoTurn(clientNum).Turn0 = 0;
    public bool ClientInfoTurnAnimActive(int clientNum) =>
        game.mem.I32(T6GameMemory.ClientInfoAddress + (uint)clientNum * 0x808 + ClientInfoTurnAnimActiveOffset) != 0;
    public int MaxClients => game.MaxClientsForPmove;
    public int AnimationTime(T6Pmove pm) => game.LevelTimeForPmove;

    public override T6MoveWeaponDef WeaponDef(uint weaponData) => game.WeaponDefs.MoveDef(weaponData);
    public override T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => game.WeaponDefs.MoveAttachment(weaponData, index);
    public override T6MoveWeaponAttachment DefaultWeaponAttachment() => game.WeaponDefs.MoveDefaultAttachment();
    public override int AmmoInClip(T6PlayerState ps, uint weaponData) => T6BgWeaponsAmmo.GetAmmoInClip(game.WeaponDefs, ps, weaponData);
    public override bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => game.WeaponDefs.Def(ps.WeaponData).freezeMovementWhenFiring;
}

/// <summary>bg_pmove::Pmove for the server's clients, over <see cref="ServerPmoveWorld"/>.</summary>
internal sealed class T6ServerPmove : IServerPmove
{
    readonly T6PmoveHost host;
    readonly T6ServerGame game;
    T6CollisionMap? map;

    public T6ServerPmove(T6ServerGame game)
    {
        this.game = game;
        host = new T6PmoveHost(new ServerPmoveWorld(game), new T6MovementDvars());
        host.BindShellShockParameters(game.ShellShockParameters);
    }

    public void Pmove(int clientNum, T6Pmove pm)
    {
        // The weapon state machine over the server's weapon definitions and live dvars (attached once the definitions exist; the
        // permissive weapon hooks are for hosts without weapons only).
        if (host.Weapons is null)
        {
            host.AttachWeapons(game.WeaponDefs, game.LiveWeaponDvars.Values);
            // G_GetPlayerWeapon (t6mp 006087a0): g_entities[ps.viewlocked_entNum].s.weapon while ps.viewlocked is set.
            host.TurretWeapon = ps =>
            {
                uint client = T6GameMemory.Client(ps.ClientNum);
                return game.mem.I32(client + GL.playerState_s.viewlocked) == 0 ? 0
                    : game.mem.U32(T6GameMemory.Ent(game.mem.I16(client + GL.playerState_s.viewlocked_entNum)) + GL.gentity_t.s + GL.entityState_s.weapon);
            };
            host.VehicleWeapon = game.G_GetPlayerVehicleWeapon;
        }
        game.LiveWeaponDvars.Refresh();
        game.RefreshMeleeMovementDvars(host.Dvars);
        host.SessionModeState = game.SessionModeStateForPmove;
        T6AnimScriptFactory.Attach(host, game.Database, game.WeaponRegistry, game.WeaponDefs);
        pm.Dvars = host.Dvars;
        pm.SessionModeState = host.SessionModeState;
        // The GJK player traces walk the retail clipMap (the t6.clipmap blob); the context persists per client (g_pmove[n]).
        map ??= new T6CollisionMap(T6ClipMap.Parse(game.LevelCollision.ClipMapBlob));
        pm.Gjk ??= new T6GjkContext(map, pm.Ps.Origin);
        // The player's gjkcc query (setup_gjkcc_input 00846b90: query flags 3) includes the server entity domain: the
        // gentities in the query box (SV_AreaEntities over the content mask: script brushmodels such as closed zombie
        // doors, DObj collmaps) collide with the player as with an actor (GGjkEntities.cs).
        pm.Gjk.QueryOutput.EntitySource ??= game.ServerCollisionSource;
        T6PmoveDriver.Pmove(pm, host, host);
    }

    public int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand)
    {
        T6AnimScriptFactory.Attach(host, game.Database, game.WeaponRegistry, game.WeaponDefs);
        return host.AnimScripts?.AnimScriptEvent(pm, scriptEvent, isContinue, force, ref holdrand) ?? -1;
    }
}

internal sealed partial class T6ServerGame
{
    // G_IsEntWalkable (t6mp 00485560; dedicated source 0059d260, g_main_common.cpp): client entities are never
    // walkable ground. Script movers use bit 0 of the player union's meleeWeaponCamo byte;
    // actor species 1 (AI_SPECIES_BIGDOG) is also not walkable. Ordinary entities, including
    // ENTITYNUM_WORLD, take the same final true branch without a fabricated entity default.
    // Retail pmoveHandlers[1].isEntWalkable is at 01049914; helpers 00683790/006e79e0
    // authenticate eType +0xd8, mover byte +0x70, actor +0x158 and species +0xc.
    internal bool PmoveEntityIsWalkable(int entityNum)
    {
        if ((uint)entityNum >= T6GameMemory.MAX_GENTITIES)
            throw new ArgumentOutOfRangeException(nameof(entityNum));
        uint ent = T6GameMemory.Ent(entityNum);
        if (mem.U32(ent + GE.client) != 0)
            return false;
        if (mem.I16(ent + GE.s_eType) == 6 && (mem.U8(ent + GE.s_lerp + GL.LerpEntityState.u + 28) & 1) != 0)
            return false;
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        return actor == 0 || mem.I32(actor + 12) != 1;
    }

    T6MovementDvars? cachedMeleeDvars0_, cachedMeleeDvars1_;
    long cachedMeleeVersion0_ = long.MinValue, cachedMeleeVersion1_ = long.MinValue;
    uint cachedMeleeSession0_, cachedMeleeSession1_;

    internal void RefreshMeleeMovementDvars(T6MovementDvars dvars)
    {
        long version = Dvars.Version;
        uint session = SessionModeStateForPmove;
        if (ReferenceEquals(dvars, cachedMeleeDvars0_) && cachedMeleeVersion0_ == version && cachedMeleeSession0_ == session)
            return;
        if (ReferenceEquals(dvars, cachedMeleeDvars1_) && cachedMeleeVersion1_ == version && cachedMeleeSession1_ == session)
            return;
        dvars.PlayerMeleeCalcSpeedFromTarget = DvarBool("player_meleeCalcSpeedFromTarget");
        dvars.PlayerMeleeChargeFriction = DvarFloat("player_meleeChargeFriction");
        dvars.PlayerMeleeChargeMaxSpeed = DvarFloat("player_meleeChargeMaxSpeed");
        dvars.ClampMeleeChargeJumping = DvarBool("tu7_clampMeleeChargeJumping");
        dvars.ClampMeleeChargeHorzLaunch = DvarBool("tu7_clampMeleeChargeHorzLaunch");
        dvars.ClampMeleeChargeJumpingMaxZVel = DvarFloat("tu7_clampMeleeChargeJumpingMaxZVel");
        if ((session & 0x10) != 0)
        {
            // This refresh is shared by authoritative and prediction hosts.
            dvars.HatchMantleUp = DvarFloat("hatch_mantle_up");
            dvars.HatchMantleFwd = DvarFloat("hatch_mantle_fwd");
            dvars.MantleCheckRadius = DvarFloat("mantle_check_radius");
        }
        if (cachedMeleeDvars0_ is null || ReferenceEquals(dvars, cachedMeleeDvars0_))
        {
            cachedMeleeDvars0_ = dvars;
            cachedMeleeVersion0_ = version;
            cachedMeleeSession0_ = session;
        }
        else
        {
            cachedMeleeDvars1_ = dvars;
            cachedMeleeVersion1_ = version;
            cachedMeleeSession1_ = session;
        }
    }

    // PM_MeleeChargeUpdate with the server's handler (server 00850a80): G_AntiLagRewindClientPos(level.clients[clientNum]
    // .lastServerTime) and actors_rewind_context_t::rewind before the charge is aimed, the restores after
    // PM_MeleeChargeCatchupVelocity.
    readonly AntilagClientStore pmoveMeleeChargeStore = new();
    readonly ActorRewindContext pmoveMeleeChargeActors = new();

    // t6zm 00940b40: the client rewind, then actors_rewind_context_t::rewind(level.time, lastServerTime) (00940c40 005fbf70).
    internal void PmoveMeleeChargeRewind(int clientNum)
    {
        int lastServerTime = mem.I32(T6GameMemory.Client(clientNum) + (uint)GC.AfterSess(GL.gclient_t.lastServerTime));
        G_AntiLagRewindClientPos(lastServerTime, pmoveMeleeChargeStore);
        try { Actor_RewindContextRewind(pmoveMeleeChargeActors, level_time, lastServerTime); }
        catch
        {
            Actor_RewindContextRestore(pmoveMeleeChargeActors);
            G_AntiLag_RestoreClientPos(pmoveMeleeChargeStore);
            throw;
        }
    }

    // t6zm 00940cf4 0049f7b0 / 00940d0a: the context restore, then the clients'.
    internal void PmoveMeleeChargeRestore()
    {
        Actor_RewindContextRestore(pmoveMeleeChargeActors);
        G_AntiLag_RestoreClientPos(pmoveMeleeChargeStore);
    }

    internal bool PmoveEntityVelocity(int entityNum, out Vector3 velocity)
    {
        velocity = default;
        if ((uint)entityNum >= T6GameMemory.MAX_GENTITIES) return false;
        uint at = T6GameMemory.Ent(entityNum) + GE.s_pos + GL.trajectory_t.trDelta;
        velocity = new(mem.F32(at), mem.F32(at + 4), mem.F32(at + 8));
        return true; // Retail 00416510 always returns true for the handler's valid entity index.
    }

    internal bool PmoveEntityOriginAngles(int entityNum, out Vector3 origin, out Vector3 angles)
    {
        origin = angles = default;
        if ((uint)entityNum >= (uint)level_num_entities)
            return false;
        uint ent = T6GameMemory.Ent(entityNum);
        if (mem.U8(ent + GE.r_inuse) == 0)
            return false; // G_GetEntityOriginAngles (0059d2a0).
        origin = new(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
        angles = new(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8));
        return true;
    }

    /// <summary>sSessionModeState as Pmove reads it (bit 0x10: zombies).</summary>
    internal uint SessionModeStateForPmove => env_.SessionModeState();
    /// <summary>com_maxclients (PM_Footsteps clears the turn state of the clients below it).</summary>
    internal int MaxClientsForPmove => level_maxclients;
    /// <summary>bgs->time on the server: level.time.</summary>
    internal int LevelTimeForPmove => level_time;

}
