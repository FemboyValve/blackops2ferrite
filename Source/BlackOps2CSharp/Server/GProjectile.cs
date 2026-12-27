using T6.Content.Loader;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The grenade family of the server's weapon firing, from the t6mp image (the client executable is the arithmetic authority; the
// recovered server source g_missile.cpp / g_weapon.cpp is the map and was corrected wherever the t6mp instructions differ):
//
//   Weapon_Throw_Grenade        004cdc70   FireWeapon's grenade / mine case.
//   Weapon_GrenadeLauncher_Fire 004d1850   FireWeapon's projectile case of weapon class 5.
//   G_FireGrenade               005ed5b0   the grenade entity of a throw / launch.
//   G_InitGrenadeEntity         006f91e0, G_InitGrenadeMovement 005fc210, InitGrenadeTimer 008344b0.
//
// Arithmetic is t6mp's: float (SSE) products and sums in the instruction order, the x87 values (the mover push speed, the random
// ranges) at the width the instructions keep them. The game's random numbers are the t6mp global holdrand (00d51934, the server's
// animHoldrand_): irand 0067b260, flrand 00641670.
//
// Not ported (loud traps): throwing from a vehicle gun (a vehicle's velocity needs the vehicle physics), a thrower standing on a
// script mover that carries entities (mover_info 005f39a0), a rigid-body launch off such a mover (ScriptMover_SetupPhysicsLaunch
// 006735e0). Omitted by name: VM_SetTime (66d0d0, script-time accounting), the actor / mover lag rewinds (54f6c0 / 56a600) while
// no actor and no registered mover exists.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // t6mp 0081cbe0 (recovered server 0056a210): EV_SWITCH_OFFHAND also reaches
    // this routine for an ordinary frag pull. The cursor's ENTITYNUM_NONE must
    // simply fail the missile test, rather than faulting the player's tick.
    internal void AttemptLiveGrenadePickup(uint player)
    {
        uint client = mem.U32(player + GE.client);
        int index = mem.I32(client + GL.playerState_s.cursorHintEntIndex);
        if (!DvarBoolOrFalse("throwback_enabled")) return;
        uint grenade = T6GameMemory.Ent(index);
        if (mem.I16(grenade + GE.s_eType) != 4) return;
        uint weapon = mem.U32(grenade + GL.entityState_s.weapon);
        var def = WeaponDefs.Def(weapon);
        if (!def.bThrowBack || mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) == 0) return;
        uint touch = EntityTouch(mem.U8(grenade + GE.handler));
        if (touch == 0) return;

        ushort parent = mem.U16(grenade + GL.gentity_t.parent);
        mem.I32(client + GL.playerState_s.throwBackGrenadeOwner) = parent == 0 ? 0x3fe : parent - 1;
        int remaining = mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft);
        mem.I32(client + GL.playerState_s.grenadeTimeLeft) = BG_HasPerk(LoadPlayerState(player), 0x2e)
            ? Math.Max(remaining, DvarInt("perk_grenadeTossBackTimer")) : remaining;
        uint replacement = def.throwBackType is null ? 0 : G_GetWeaponForFullName(def.throwBackType);
        if (def.throwBackType is not null && (replacement & 0xff) != 0 &&
            (replacement & 0xff) != (weapon & 0xff))
            weapon = (weapon & ~0xffu) | (G_GetWeaponForFullName(def.throwBackType) & 0xff);

        EntityTouchCall(touch, grenade, player, touched: false);
        // The touch can publish player state and destroy the picked-up entity;
        // use its captured weapon and the current player state afterward.
        var ps = LoadPlayerState(player);
        if (ps.OffHandWeaponData != weapon)
        {
            T6PmoveEvents.AddPredictableEvent(ps, 0x31, unchecked((int)weapon));
            ps.OffHandWeaponData = weapon;
            StorePlayerState(player, ps);
        }
    }

    // gentity_t members of the missile / grenade (the missile union at +0x22c and the entity state's missile union at +0x54), t6mp offsets.
    const uint GrenadeStateLaunchTime = 0x54;       // s.lerp.u.missile.launchTime
    const uint GrenadeStateOwnerClient = 0x58;      // s.lerp.u + 4: the thrower's client number
    const uint GrenadeStateFuse = 0x5c;             // s.lerp.u + 8: the fuse time the client sees
    const uint GrenadeStateTurretOwner = 0x60;      // s.lerp.u + 0xc: cleared by G_FireGrenade
    const uint GrenadeMoveFlag = 0x238;             // missile union item[1].ammoCount: cleared by G_InitGrenadeMovement
    const uint GrenadeSpawnTime = 0x234;            // set by InitGrenadeTimer to level.time + lag
    const uint GrenadeTeam = 0x248;                 // item[2].clipAmmoCount: the thrower's team
    const uint GrenadeLagTime = 0x250;              // item[3].ammoCount: the thrower's client time - level.time
    const uint GrenadeSmokeColor = 0x25c;           // item[4].ammoCount

    /// <summary>G_CheckPlayerGroundMover: the ground entity of a client is a script mover that carries entities (006fce70 with the 0x3ff /
    /// 0x3fe tests) and has a pose history (sv_get_mover_info 005f39a0); null otherwise.</summary>
    MoverInfo? PlayerGroundMoverInfo(uint client)
    {
        int ground = mem.I32(client + (uint)GL.playerState_s.groundEntityNum);
        if (!EntityIsAMover(ground) || ground == 0x3ff || ground == 0x3fe)
            return null;
        return SvGetMoverInfo(T6GameMemory.Ent(ground));
    }

    bool PlayerStandsOnCarryingMover(uint client) => PlayerGroundMoverInfo(client) != null;

    // ===== t6mp 004cdf2b..004ce050 (Weapon_Throw_Grenade) / 004d1a5a..004d1b7f (Weapon_GrenadeLauncher_Fire) =====
    // A client standing on a carrying mover with a pose history adds the mover's push: its origins at level.time - 200 and
    // level.time (get_position 005d0350), d = later - earlier normalised (Vec3Normalize 004299a0: (x*x + y*y) + z*z, sqrtss,
    // 1 / len unless -len is not below 0), speed = (float)(len * 1000 * 0.005f) on the x87 stack (53-bit), delta += d * speed.
    // Weapon_RocketLauncher_Fire (00652e7f..00652fa8) adds the same push to its gunVelAdj before G_FireRocket: MoverPushVelocity.
    void AddMoverPushVelocity(uint client, uint grenade)
    {
        uint delta = grenade + GE.s_pos + TrajectoryDelta;
        WriteVector(delta, MoverPushVelocity(client, ReadVector(delta)));
    }

    /// <summary>velocity plus the push of the carrying mover the client stands on (velocity unchanged when there is none).</summary>
    Vector3 MoverPushVelocity(uint client, Vector3 velocity)
    {
        if (PlayerGroundMoverInfo(client) is not { } mi)
            return velocity;
        Span<float> earlier = stackalloc float[3], later = stackalloc float[3], angles = stackalloc float[3];
        mi.GetPosition(level_time - 200, earlier, angles);
        mi.GetPosition(level_time, later, angles);
        float dx = later[0] - earlier[0], dy = later[1] - earlier[1], dz = later[2] - earlier[2];
        float len = MathF.Sqrt((dx * dx + dy * dy) + dz * dz);
        float divisor = -len < 0f ? len : 1f;
        float inv = 1f / divisor;
        dx *= inv; dy = inv * dy; dz = inv * dz;
        float speed = (float)((double)len * 1000.0 * (double)0.005f);                            // fmul c163dc, fmul bde2f0, fstp
        return new Vector3(dx * speed + velocity.X, dy * speed + velocity.Y, dz * speed + velocity.Z);
    }

    /// <summary>The vehicle the client rides as a gunner (eFlags 0x4000, viewlocked_entNum on a vehicle entity): its velocity is added to
    /// the projectile's (the vehicle physics is not ported: a loud trap when there is one).</summary>
    void AddVehicleVelocity(uint client)
    {
        if ((mem.U32(client + (uint)GL.playerState_s.eFlags) & 0x4000) == 0)
            return;
        ushort locked = mem.U16(client + (uint)GL.playerState_s.viewlocked_entNum);
        if (locked == 0x3ff)
            return;
        if (mem.U32(T6GameMemory.Ent(locked) + (uint)GL.gentity_t.vehicle) != 0)
            throw Trap(0x004cdef5, "projectile launch: the velocity of the vehicle the thrower rides (vehicle physics) is not ported");
    }

    // ===== t6mp 005ed5b0: G_FireGrenade(ent, start, dir, weapon, weaponModel, rotate, fuseTime) =====
    internal uint G_FireGrenade(uint parent, ReadOnlySpan<float> start, ReadOnlySpan<float> dir, uint weapon, byte weaponModel, bool rotate, int fuseTime)
    {
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 005ed5be 005846f0
        uint grenade = G_Spawn();                                                               // 005ed5c5 00593230
        sl.Scr_SetString(ref mem.U16(grenade + GE.classname), scr_const["grenade"]);           // 005ed5db 0045c740
        mem.U32(grenade + (uint)GL.entityState_s.weapon) = weapon;                              // 005ed5f5
        mem.U8(grenade + (uint)GL.entityState_s.weaponModel) = weaponModel;                     // 005ed5fb
        mem.U32(grenade + GrenadeStateTurretOwner) = 0;                                         // 005ed601
        uint client = mem.U32(parent + GE.client);
        mem.I32(grenade + GrenadeSmokeColor) = 0x37;                                            // 005ed608
        if (client != 0)
            mem.I32(grenade + GrenadeSmokeColor) = mem.I32(client + (uint)GL.playerState_s.smokeColorIndex);   // 005ed61f
        mem.U16(grenade + (uint)GL.entityState_s.attackerEntityNum) =
            client == 0 ? (ushort)0xffff : mem.U8(parent + GE.s_clientNum);                    // 005ed637 / 005ed647
        G_InitGrenadeEntity(parent, grenade);                                                   // 005ed650 006f91e0
        G_InitGrenadeMovement(grenade, start, dir, rotate && def.rotate, def.rotateType);       // 005ed68e 005fc210
        if (client != 0)
            mem.I32(grenade + GrenadeStateLaunchTime) += T6GrenadeMath.LaunchDelay(new Vector3(dir[0], dir[1], dir[2]));   // 005ed69f..005ed6f7
        InitGrenadeTimer(grenade, parent, def, fuseTime);                                       // 005ed705 008344b0
        if (def.projectileModel != 0)
            G_SetModel(grenade, ZoneString(Database.Memory.U32(def.projectileModel)));          // 005ed715 00ae68d0 004a8b40
        G_DObjUpdate(grenade);                                                                  // 005ed725 004bd5e0
        G_AddDObjContentsAndBounds(grenade);                                                    // 005ed72d..005ed756
        if (def.bUseRigidBodyOnVehicle && client != 0 && PlayerStandsOnCarryingMover(client))
            throw Trap(0x006735e0, "G_FireGrenade: ScriptMover_SetupPhysicsLaunch (a rigid-body launch off a mover) is not ported");
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 005ed7cc 00458190 005ed7d4 0048f350
        Scr_AddEntity(grenade);                                                                 // 005ed7dc 006a4790
        GscVm.Scr_NotifyNum(inst, mem.I32(parent + GE.s_number), 0,
            scr_const[def.iProjectileActivateDist == 0 ? "grenade_fire" : "grenade_launcher_fire"], 2);   // 005ed7f0 00415b40
        return grenade;
    }

    // ===== t6mp 006f91e0: G_InitGrenadeEntity(parent, grenade) =====
    void G_InitGrenadeEntity(uint parent, uint grenade)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(grenade + (uint)GL.entityState_s.weapon));     // 006f91e6 005846f0
        uint client = parent == 0 ? 0 : mem.U32(parent + GE.client);
        mem.I32(grenade + GrenadeLagTime) = client != 0
            ? mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)) - level_time    // 006f920a: client + 0x57c4 - level.time
            : 0;                                                                                // 006f921e
        mem.U16(grenade + GE.s_eType) = 4;                                                      // 006f9233
        mem.I32(grenade + GE.s_eFlags) = 0x1000000;                                             // 006f923a
        mem.I32(grenade + GrenadeStateLaunchTime) = mem.I32(grenade + GrenadeLagTime) + level_time;   // 006f9247
        mem.I32(grenade + GrenadeStateFuse) = client != 0 ? def.fuseTime : def.aiFuseTime;      // 006f924a..006f926b
        mem.I32(grenade + GE.r_contents) = 0x2180;                                              // 006f926e
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(grenade + GE.r_mins + i * 4) = -1.5f;                                       // 006f9278
            mem.F32(grenade + GE.r_maxs + i * 4) = 1.5f;                                        // 006f9290
        }
        int throwBackOwner = client != 0 ? mem.I32(client + (uint)GL.playerState_s.throwBackGrenadeOwner) : 0x3ff;
        bool throwBack = false;
        if (client != 0 && throwBackOwner != 0x3ff)
        {
            Scr_AddEntity(grenade);                                                             // 006f92cc 006a4790
            Scr_AddEntity(T6GameMemory.Ent(throwBackOwner));                                    // 006f92eb
            GscVm.Scr_NotifyNum(inst, mem.I32(parent + GE.s_number), 0, scr_const["grenade_throwback"], 2);   // 006f92fb 00415b40
            throwBack = mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft) < 0;           // 006f9309
        }
        if (throwBack)
        {
            EntHandle_SetEnt(grenade + GE.r_ownerNum, T6GameMemory.Ent(throwBackOwner));        // 006f931f
            ushort owner = mem.U16(grenade + GE.r_ownerNum);
            EntHandle_SetEnt(grenade + (uint)GL.gentity_t.parent, owner == 0 ? 0 : T6GameMemory.Ent(owner - 1));   // 006f9338 / 006f9355
        }
        else
        {
            EntHandle_SetEnt(grenade + GE.r_ownerNum, parent);                                  // 006f9363
            EntHandle_SetEnt(grenade + (uint)GL.gentity_t.parent, parent);                      // 006f936f
            mem.U32(grenade + GrenadeStateOwnerClient) = mem.U8(parent + GE.s_clientNum);       // 006f937a (parent's client entity: never null here)
        }
        mem.I32(grenade + GE.clipmask) = 0x280e893;                                             // 006f93a8
        if (def.plantable)
        {
            if (def.iProjectileSpeedUp > 0)
                mem.I32(grenade + GE.clipmask) = 0x280ec93;                                     // 006f93c5
            else
                mem.I32(grenade + GE.clipmask) = 0x281e893;                                     // 006f93d5
        }
        if (def.plantable && def.stickiness == 4)
            mem.I32(grenade + GE.clipmask) &= unchecked((int)0xfdffffff);                       // 006f93f1
        mem.U8(grenade + GE.handler) = 0xa;                                                     // 006f93fc
        mem.U8(grenade + GE.r_svFlags) = 8;                                                     // 006f9403 0059cfb0
        mem.U8(grenade + GE.r_svFlags) = 4;                                                     // 006f940b
        if (def.bThrowBack && DvarBoolOrFalse("throwback_enabled"))                             // 006f9412 00478710
        {
            for (uint i = 0; i < 3; ++i)
            {
                mem.F32(grenade + GE.r_mins + i * 4) = -1.0f;                                   // 006f9436
                mem.F32(grenade + GE.r_maxs + i * 4) = 1.0f;                                    // 006f944e
            }
            mem.I32(grenade + GE.r_contents) |= 0x200000;                                       // 006f946e
            mem.U8(grenade + GE.s_clientNum) = 0x12;                                            // 006f9478
        }
        mem.I32(grenade + GrenadeTeam) = client != 0 ? mem.I32(client + GCH.ClientStateTeam) : 0;   // 006f9489 / 006f949a
    }

    // ===== t6mp 005fc210: G_InitGrenadeMovement(grenade, start, dir, rotate, rotateType) =====
    // The arithmetic is T6GrenadeMath.InitMovement; this writes its result into the entity's fields.
    void G_InitGrenadeMovement(uint grenade, ReadOnlySpan<float> start, ReadOnlySpan<float> dir, bool rotate, int rotateType)
    {
        mem.F32(grenade + GrenadeMoveFlag) = 0.0f;                                              // 005fc21e
        T6GrenadeMath.Movement m = T6GrenadeMath.InitMovement(mem.I32(grenade + GrenadeLagTime), level_time,
            new Vector3(start[0], start[1], start[2]), new Vector3(dir[0], dir[1], dir[2]), rotate, rotateType, ref animHoldrand_);
        mem.U8(grenade + GE.s_pos) = 6;                                                         // 005fc226: trType = TR_GRAVITY
        mem.I32(grenade + GE.s_pos + TrajectoryTime) = m.PosTime;
        WriteVector(grenade + GE.s_pos + TrajectoryBase, m.PosBase);
        WriteVector(grenade + GE.s_pos + TrajectoryDelta, m.PosDelta);
        WriteVector(grenade + GE.r_currentOrigin, m.Origin);
        mem.U8(grenade + GE.s_apos) = m.AposType;
        mem.I32(grenade + GE.s_apos + TrajectoryTime) = m.AposTime;
        if (!rotate)
            mem.I32(grenade + GE.s_apos + TrajectoryDuration) = 0;                              // 00429a54
        WriteVector(grenade + GE.s_apos + TrajectoryBase, m.AposBase);
        WriteVector(grenade + GE.s_apos + TrajectoryDelta, m.AposDelta);
        WriteVector(grenade + GE.r_currentAngles, m.Angles);
    }

    static void WriteVector(T6GameMemory memory, uint address, Vector3 v)
    {
        memory.F32(address) = v.X;
        memory.F32(address + 4) = v.Y;
        memory.F32(address + 8) = v.Z;
    }

    void WriteVector(uint address, Vector3 v) => WriteVector(mem, address, v);

    // ===== t6mp 008344b0: InitGrenadeTimer(grenade, parent, weapDef, fuseTime) (register call) =====
    // nextthink (+0x1a4): a weapon with an activation distance and no fuse is left alone; a timed-detonation weapon thrown by a client
    // takes the client's cooked time (grenadeTimeLeft, then cleared) when it has one; else level.time + fuse. Never 0 (30 s) and never
    // more than a minute past the spawn time.
    void InitGrenadeTimer(uint grenade, uint parent, T6WeaponDef def, int fuseTime)
    {
        uint client = mem.U32(parent + GE.client);
        int grenadeTimeLeft = client != 0 ? mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft) : 0;
        int nextthink = mem.I32(grenade + GE.nextthink);
        T6GrenadeMath.InitTimer(def.iProjectileActivateDist, fuseTime, client != 0, def.timedDetonation, ref grenadeTimeLeft, level_time,
            mem.I32(grenade + GrenadeLagTime), ref nextthink, out int spawnTime);
        if (client != 0)
            mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft) = grenadeTimeLeft;
        mem.I32(grenade + GE.nextthink) = nextthink;
        mem.I32(grenade + GrenadeSpawnTime) = spawnTime;
    }

    /// <summary>The catch-up run of a projectile fired with a lag compensation time: the actor and mover rewinds (54f6c0 / 56a600)
    /// around the missile's run from its older launch time to now.</summary>
    void RunMissileForLagCompensation(uint missile, bool pumpScripts)
    {
        if (mem.I32(missile + GrenadeLagTime) == 0)
            return;
        if (pumpScripts)
            PortOmitted(0x0066d0d0, "VM_SetTime", "script-time accounting only (gScrNextElapsedTime / gScrExecuteTime)");
        // t6zm 00462a21 005fbf70: actors_rewind_context_t::rewind(level.time, level.time + the lag time).
        var actorRewind = new ActorRewindContext();
        try
        {
            Actor_RewindContextRewind(actorRewind, level_time, level_time + mem.I32(missile + GrenadeLagTime));
            int lagTime = level_time + mem.I32(missile + GrenadeLagTime);
            AdjustMovers(lagTime, link: true);                                                  // 0056a600 (GMoverInfo.cs)
            try { G_RunMissileInternal(missile); }                                              // 004ce0a4 006a29b0
            finally { RestoreMovers(link: true); }                                              // 004d2920
        }
        finally { Actor_RewindContextRestore(actorRewind); }                                   // t6zm 00462a4a 0049f7b0
    }

    // ===== t6mp 004cdc70: Weapon_Throw_Grenade(ent, grenType, grenModel, wp, pumpScripts) =====
    internal uint Weapon_Throw_Grenade(uint ent, uint grenType, byte grenModel, T6WeaponParms wp, bool pumpScripts)
    {
        T6WeaponDef def = wp.Def;
        Vector3 velocity = T6GrenadeMath.ThrowVelocity(def.iProjectileSpeed, def.iProjectileSpeedUp, def.iProjectileSpeedRelativeUp,
            def.iProjectileSpeedForward, wp.Forward, wp.Up);                                    // 004cdc7f..004cdd95
        uint client = mem.U32(ent + GE.client);
        int fuse = client != 0 ? def.fuseTime : def.aiFuseTime;                                 // 004cddb5 / 004cddbd
        uint grenade = G_FireGrenade(ent, [wp.MuzzleTrace.X, wp.MuzzleTrace.Y, wp.MuzzleTrace.Z], [velocity.X, velocity.Y, velocity.Z],
            grenType, grenModel, true, fuse);                                                   // 004cdde0 005ed5b0

        // 004cde14..004cdeb7: the thrower inherits its own velocity along the throw into the grenade. A thrower without a client is
        // not handled by retail (it reads the client's velocity through NULL).
        if (client == 0)
            throw Trap(0x004cde63, "Weapon_Throw_Grenade: a thrower without a client (retail reads the client's velocity through NULL)");
        uint ps = client + (uint)GL.playerState_s.velocity;
        Vector3 delta = T6GrenadeMath.ThrowInherit(velocity, new Vector3(mem.F32(ps), mem.F32(ps + 4), mem.F32(ps + 8)),
            new Vector3(mem.F32(grenade + GE.s_pos + TrajectoryDelta), mem.F32(grenade + GE.s_pos + TrajectoryDelta + 4), mem.F32(grenade + GE.s_pos + TrajectoryDelta + 8)));
        WriteVector(grenade + GE.s_pos + TrajectoryDelta, delta);
        AddVehicleVelocity(client);                                                             // 004cdebc..004cdf26
        AddMoverPushVelocity(client, grenade);                                                  // 004cdf2b..004ce050
        RunMissileForLagCompensation(grenade, pumpScripts);                                     // 004ce055..004ce0b7
        return grenade;
    }

    // ===== t6mp 004d1850: Weapon_GrenadeLauncher_Fire(ent, grenType, grenModel, wp, pumpScripts) =====
    // A launched grenade (weapon class 5): the aim direction times the projectile speed, the up speed added on z, fired from the muzzle
    // with no spin (rotate off), flagged 0x20000. A client's launch inherits the shooter's velocity along the shot as Weapon_Throw_Grenade
    // does (the same normalise / dot / add); a launch by anything without a client adds nothing (the multiplier stays 0).
    internal uint Weapon_GrenadeLauncher_Fire(uint ent, uint grenType, byte grenModel, T6WeaponParms wp, bool pumpScripts)
    {
        T6WeaponDef def = wp.Def;
        Vector3 velocity = T6GrenadeMath.LauncherVelocity(def.iProjectileSpeed, def.iProjectileSpeedUp, wp.Forward);   // 004d186d..004d18be
        float vx = velocity.X, vy = velocity.Y, vz = velocity.Z;
        uint client = mem.U32(ent + GE.client);
        int fuse = client != 0 ? def.fuseTime : def.aiFuseTime;                                 // 004d18b0..004d18ce
        uint grenade = G_FireGrenade(ent, [wp.MuzzleTrace.X, wp.MuzzleTrace.Y, wp.MuzzleTrace.Z], [vx, vy, vz],
            grenType, grenModel, false, fuse);                                                  // 004d18f1 005ed5b0
        mem.I32(grenade + GE.flags) |= 0x20000;                                                 // 004d18f8

        uint delta = grenade + GE.s_pos + TrajectoryDelta;
        uint ps = client + (uint)GL.playerState_s.velocity;
        Vector3 inherited = T6GrenadeMath.LauncherInherit(velocity, client != 0,
            client != 0 ? new Vector3(mem.F32(ps), mem.F32(ps + 4), mem.F32(ps + 8)) : Vector3.Zero,
            new Vector3(mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8)));              // 004d1919..004d19e2
        WriteVector(delta, inherited);
        if (client != 0)
        {
            AddVehicleVelocity(client);                                                         // 004d19e7..004d1a55
            AddMoverPushVelocity(client, grenade);                                              // 004d1a5a..004d1b7f
        }
        RunMissileForLagCompensation(grenade, pumpScripts);                                     // 004d1b84..004d1be6
        return grenade;
    }

    // ===== t6mp 0064a720 -> 004420e0: BG_GetPlayerWeaponModel(ps, weapon) =====
    // The weapon model byte of the held-weapon record (15 records of 0x1c bytes at client + 0x248, its first word the weapon, the model
    // at +0x19); 0 for no weapon or a weapon that is not held.
    byte BG_GetPlayerWeaponModel(uint client, uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return 0;                                                                           // 004420e4..004420ea
        for (uint i = 0; i < 15; ++i)
        {
            uint record = client + 0x248 + i * 0x1c;
            if (mem.U32(record) == weapon)
                return mem.U8(record + 0x19);                                                   // 0064a739
        }
        return 0;
    }

    // ===== t6mp 00416640: G_UseOffHand(ent) (server 0062cbd0) =====
    // The offhand weapon (a grenade) is thrown from the muzzle point with no spread: its muzzle points, the visible-offhand flag of
    // the session cleared, Weapon_Throw_Grenade with the weapon model the player holds it with.
    internal void G_UseOffHand(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint weapon = mem.U32(client + (uint)GL.playerState_s.offHandWeapon);                   // 0041664f
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 00416655..00416664
        G_CalcMuzzlePoints(ent, wp, 0);                                                         // 00416675 006d82e0
        mem.I32(T6GameMemory.Client(mem.I32(ent + GE.s_number)) + (uint)(GC.sess_cs + GL.clientState_s.offhandWeaponVisible)) = 0;   // 0041667d..00416682 00642860
        byte model = BG_GetPlayerWeaponModel(client, mem.U32(client + (uint)GL.playerState_s.offHandWeapon));   // 0041669a 004420e0
        Weapon_Throw_Grenade(ent, mem.U32(client + (uint)GL.playerState_s.offHandWeapon), model, wp, true);   // 004166c7 004cdc70
    }

    /// <summary>crandom (t6mp 00472600) as the x87 value it leaves: (holdrand &gt;&gt; 17) * 2^-15 * 2 - 1.</summary>
    double GameCrandomX87()
    {
        animHoldrand_ = animHoldrand_ * 0x343fdu + 0x269ec3u;
        double r = (double)(int)(animHoldrand_ >> 17) * (double)BitConverter.Int32BitsToSingle(0x38000000);
        return (r + r) - 1.0;
    }

    /// <summary>The random toss velocity of a cooked grenade that is let go: 160 * (crandom, crandom, crandom), the first two rounded to
    /// float before the product and the third kept at 53 bits (t6mp 006b3703..006b3770 / 0082b01f..0082b07f).</summary>
    Vector3 CookedGrenadeVelocity()
    {
        float r1 = (float)GameCrandomX87();
        float r2 = (float)GameCrandomX87();
        double r3 = GameCrandomX87();
        return new Vector3((float)((double)r1 * 160.0), (float)((double)r2 * 160.0), (float)(r3 * 160.0));
    }

    // ===== t6mp 0082afd0: DeathGrenadeDrop(ent) (server 0058e760) =====
    // A player dying while cooking a grenade (grenadeTimeLeft != 0, not on a vehicle) lets go of it: the weapon in hand (the offhand one
    // while throwing it), from the player's origin (40 up unless it sticks to everything), at a random toss velocity.
    void DeathGrenadeDropImpl(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft) == 0 || (mem.U32(client + (uint)GL.playerState_s.eFlags) & 0x4000) != 0)
            return;                                                                             // 0082afd9..0082afed
        uint weapon = (mem.U32(client + (uint)GL.playerState_s.weapFlags) & 2) != 0
            ? mem.U32(client + (uint)GL.playerState_s.offHandWeapon) : mem.U32(client + (uint)GL.playerState_s.weapon);   // 0082aff3..0082b008
        if (weapon == 0 || (weapon & 0xff) == 0)
            return;                                                                             // 0082b00e..0082b018
        Vector3 velocity = CookedGrenadeVelocity();                                             // 0082b01f..0082b07f
        Vector3 start = EntOrigin(ent);
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 0082b083
        if (def.stickiness != 1)
            start.Z += 40.0f;                                                                   // 0082b08d..0082b0a4
        if (def.offhandSlot == 3)
            return;                                                                             // 0082b0aa
        if (DvarBoolOrFalse("tu_dontDropKillstreakOnDeath") && def.inventoryType == 2)
            return;                                                                             // 0082b0b0..0082b0c6
        byte model = BG_GetPlayerWeaponModel(client, weapon);                                   // 0082b0d6
        G_FireGrenade(ent, [start.X, start.Y, start.Z], [velocity.X, velocity.Y, velocity.Z], weapon, model, true,
            mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft));                          // 0082b0ee 005ed5b0
    }

    // ===== t6mp 006b36ed: the cooked grenade drop event (ClientEvents event 0x6a) =====
    // A client with a cooked grenade (grenadeTimeLeft != 0) drops its offhand grenade 40 units above its origin at a random velocity.
    void CookedGrenadeDropEvent(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft) == 0)
            return;                                                                             // 006b36f3..006b36f7
        uint weapon = mem.U32(client + (uint)GL.playerState_s.offHandWeapon);                   // 006b36fd
        Vector3 velocity = CookedGrenadeVelocity();                                             // 006b3703..006b3770
        Vector3 start = EntOrigin(ent);
        start.Z = mem.F32(ent + GE.r_currentOrigin + 8) + 40.0f;                                // 006b375a
        byte model = BG_GetPlayerWeaponModel(client, weapon);                                   // 006b377c
        G_FireGrenade(ent, [start.X, start.Y, start.Z], [velocity.X, velocity.Y, velocity.Z], weapon, model, true,
            mem.I32(client + (uint)GL.playerState_s.grenadeTimeLeft));                          // 006b3794 005ed5b0
    }
}
