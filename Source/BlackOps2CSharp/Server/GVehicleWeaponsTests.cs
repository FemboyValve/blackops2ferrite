using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// hud suites of the vehicle weapons (BlackOps2CSharpTests hud <install> <map> ...; GVehicleWeapons.cs,
// GVehicleWeaponMethods.cs):
//   vehicle-weapons      the escort drone (heli_guard_mp): the driver / gunner weapon timers, fireweapon and
//                        firegunnerweapon firing real bullets at a rig player (the player damage callback is observed),
//                        the heat of an overheat weapon, the body jolt, the seat / heat / firing script methods with
//                        their script errors, the helicopter turret sight traces; the VTOL's rocket gunner.
//   vehicle-heli-think   heli_guard_mp and heli_player_gunner_mp thinking idle and with turret / gunner targets while
//                        flying to a goal and firing, 200 server frames each without a trap; qrdrone_mp idle; the
//                        predicted crash check (vehHelicopterLookaheadTime).
// Expected values are the t6mp bodies' arithmetic (addresses in the messages) and the level's own assets.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Records the player damage callbacks (the arguments, top of the stack first: inflictor, attacker, damage,
    /// flags, mod, weapon, point, direction, hit location, time offset, bone index).</summary>
    sealed class VehDamageRecorder(T6HudRig rig) : IServerScriptRunner
    {
        public readonly List<string> Calls = [];

        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }

        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
        {
            scrVmPub_t vm = game.inst.gScrVmPub;
            var values = new List<string>();
            for (uint i = 0; i < paramcount; ++i)
                values.Add(rig.Format(game.inst.vmValues[vm.top - i]));
            Calls.Add($"ent {entnum}: {string.Join(" | ", values)}");
            new NoServerScriptRunner().ExecEntThreadAndFree(game, entnum, handle, paramcount);
        }
    }

    /// <summary>The newest event of an entity: (event, parameter).</summary>
    static (int Event, int Parm) TestLastEvent(T6ServerGame g, uint ent)
    {
        int slot = (g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - 1) & 3;
        return (g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.events + (uint)slot),
            g.mem.I32(ent + GL.gentity_t.s + GL.entityState_s.eventParms + (uint)slot * 4));
    }

    static void TestBulletDvars(T6ServerGame g)
    {
        // the dvars the server registers at SV_Init (the rig does not run that stage), as the suite "fire" does
        g.Dvars.Dvar_RegisterFloat("bulletrange"u8, 8192.0f, 0.0f, 65536.0f, 0x100, "");
        g.Dvars.Dvar_RegisterInt("penetrationCount"u8, 5, 0, 5, 0x100, "");
        g.Dvars.Dvar_RegisterBool("sv_clientSideBullets"u8, true, 0x100, "");
        // the spawn system a damaged player is registered with (G_DamageClient), as the suite "combat" sets it up
        g.SpawnTestDvars = new Dictionary<string, double>
        {
            ["com_maxclients"] = 4, ["spawnsystem_allow_culling"] = 0, ["spawnsystem_friend_influencer_stacking"] = 0,
            ["spawnsystem_enemy_influencer_stacking"] = 1, ["spawnsystem_enemy_spawned_influencer_stacking"] = 0,
            ["spawnsystem_allow_non_team_spawns"] = 0, ["spawnsystem_badspawn_force_record"] = 0, ["spawnsystem_danger_time"] = 1000,
            ["spawnsystem_score_cull_time_max"] = 1000, ["spawnsystem_score_cull_time_min"] = 200, ["spawnsystem_score_cull_percent"] = 50,
            ["spawnsystem_score_cull_min_points"] = 12, ["spawnsystem_demo_max_written"] = 0, ["spawnsystem_old_vis_mask"] = 0,
            ["spawnsystem_sight_check_max_distance"] = 2600, ["spawnsystem_sight_height_offset"] = 65,
            ["spawnsystem_badspawn_damage_delay"] = 2000, ["spawnsystem_badspawn_aggression_delay"] = 2000,
        };
        g.SpawnSystem_Init(false);
        g.G_ParseHitLocDmgTable();
        // a player holds a weapon (BG_HasPerk reads the held weapon's perks when a blast reaches him)
        uint held = g.G_GetWeaponForFullName("fiveseven_mp");
        for (int i = 0; i < 3; ++i)
            g.mem.U32(T6GameMemory.Client(i) + GL.playerState_s.weapon) = held;
    }

    [HudSuite("vehicle-weapons")]
    static void CheckVehicleWeapons(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();
        GVehicleSpawnTests.Prepare(rig);
        rig.RegisterServerDvars();
        TestBulletDvars(g);
        rig.ConnectPlayer(0, 2);
        rig.ConnectPlayer(2, 1);
        var mem = g.mem;
        XMemory z = g.Database.Memory;
        int number = TestSpawnHelicopter(rig, 2, GVehicleAimTests.GuardDef, GVehicleAimTests.GuardModel, new Vector3(0, 0, 6000));
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number), veh = g.VehicleOf(ent), def = g.VehDefOf(veh);
        var self = new T6HudRig.EntityArg(number);
        uint tags = veh + VH.boneIndex, turret = veh + VH.turret, gunnerState = VehGunnerTurret(veh, 0);
        int barrel = mem.I32(tags + VT.barrel), flash = mem.I32(tags + VT.flash);
        int gunnerBarrel = mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.barrel), gunnerFlash = mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.flash);
        uint weapon = mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        uint gunnerWeapon = (uint)(z.U16(def + VD.gunnerWeaponIndex) & 0xff);
        string turretWeaponName = z.CString(z.U32(def + VD.turretWeapon)), gunnerWeaponName = z.CString(z.U32(def + VD.gunnerWeapon));
        rig.Check((weapon & 0xff) != 0 && gunnerWeapon != 0 && barrel >= 0 && flash >= 0 && gunnerBarrel >= 0 && gunnerFlash >= 0,
            $"heli_guard_mp: turret weapon {turretWeaponName} ({weapon:x}), gunner weapon {gunnerWeaponName} ({gunnerWeapon:x}), flash tags {flash} / {gunnerFlash}");
        if ((weapon & 0xff) == 0 || gunnerWeapon == 0 || flash < 0 || gunnerFlash < 0)
            return;
        T6WeaponDef weapDef = g.WeaponDefs.Def(weapon), gunnerDef = g.WeaponDefs.Def(gunnerWeapon);
        int fireTime = T6BgWeapons.GetFireTime(g.WeaponDefs, weapon), gunnerFireTime = T6BgWeapons.GetFireTime(g.WeaponDefs, gunnerWeapon);
        Console.WriteLine($"vehicle-weapons: turret weapon type {weapDef.weapType} fire type {T6BgWeapons.GetFireType(g.WeaponDefs, weapon)} fire time {fireTime} ai spread {weapDef.aiSpread} overheat {weapDef.overheatWeapon}; " +
            $"gunner weapon type {gunnerDef.weapType} fire type {T6BgWeapons.GetFireType(g.WeaponDefs, gunnerWeapon)} fire time {gunnerFireTime} ai spread {gunnerDef.aiSpread} overheat {gunnerDef.overheatWeapon} barrels {gunnerDef.barrelType}");
        var notifies = new List<string>();
        g.VehicleNotifyHook = (_, name, count) => notifies.Add(count == 0 ? name : $"{name}/{count}");
        var recorder = new VehDamageRecorder(rig);
        IServerScriptRunner savedScripts = g.Scripts;
        g.Scripts = recorder;
        byte[] savedDef = z.Span(def, VD.Size).ToArray();
        uint previousTime = T6GameMemory.Level(GL.level_locals_t.previousTime);
        uint eFlags2 = ent + GE.s_lerp + GL.LerpEntityState.eFlags2;
        var saved = (gunnerDef.overheatWeapon, gunnerDef.cooldownRate, gunnerDef.overheatRate, gunnerDef.overheatEndVal, gunnerDef.coolWhileFiring, gunnerDef.overheatSound);
        try
        {
            // ---- VEH_UpdateDriverWeapons (00863670) of a vehicle without an owner: the turret weapon's fire timer ----
            int reloadTime = g.WeaponDefs.Variant(weapon).iReloadTime;
            int sequence = mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence);
            mem.I32(turret + VTU.fireTime) = reloadTime + 20;
            mem.U32(eFlags2) |= 0x400000;
            g.VEH_UpdateDriverWeapons(ent);
            rig.CheckEqual(mem.I32(turret + VTU.fireTime), reloadTime - 30, "the turret fire timer runs down 50 ms a think");
            rig.Check(reloadTime - 30 <= 0 || (mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - sequence == 1 && TestLastEvent(g, ent).Event == 0x14),
                $"crossing the reload time (variant iReloadTime {reloadTime}) from above is event 0x14: {TestLastEvent(g, ent)}");
            rig.CheckEqual(mem.U32(eFlags2) & 0x400000u, 0u, "a vehicle without an owner clears s.lerp.eFlags2 0x400000");
            mem.I32(turret + VTU.fireTime) = 30;
            mem.I32(ent + GE.s_eFlags) |= 0x40;
            g.VEH_UpdateDriverWeapons(ent);
            rig.Check(mem.I32(turret + VTU.fireTime) == -20 && TestLastEvent(g, ent).Event == 0x15, $"the timer reaching 0 is event 0x15: {mem.I32(turret + VTU.fireTime)} {TestLastEvent(g, ent)}");
            rig.CheckEqual(mem.I32(ent + GE.s_eFlags) & 0x40, 0x40, "a running timer keeps s.lerp.eFlags 0x40");
            g.VEH_UpdateDriverWeapons(ent);
            rig.CheckEqual(mem.I32(ent + GE.s_eFlags) & 0x40, 0, "an idle timer clears s.lerp.eFlags 0x40");
            mem.I32(turret + VTU.fireTime) = 0;

            // ---- the seat methods: seatgetweapon (004dc0d0), getseatfiringorigin (0048faf0), getseatfiringangles (004202d0) ----
            rig.CheckResult(rig.CallMethod(0x004dc0d0, self, 0), "string:" + T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, weapon), "seatgetweapon(0) is the turret weapon's name");
            rig.Check(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, weapon) == turretWeaponName, $"which is the def's turretWeapon: {turretWeaponName}");
            int gunners = z.I32(def + VD.numberOfGunners);
            rig.CheckResult(rig.CallMethod(0x004dc0d0, self, 1), gunners >= 1 ? "string:" + gunnerWeaponName : "undefined", $"seatgetweapon(1) of a def with numberOfGunners {gunners}");
            rig.CheckResult(rig.CallMethod(0x004dc0d0, self, 7), "undefined", "seatgetweapon(7)");
            Span<float> m = stackalloc float[12], angles = stackalloc float[3];
            g.G_DObjGetWorldBoneIndexMatrix(ent, flash, m);
            GscVmMath.vectoangles(m[..3], angles);
            rig.CheckResult(rig.CallMethod(0x0048faf0, self, 0), TestVec(new Vector3(m[9], m[10], m[11])), "getseatfiringorigin(0) is tag_flash");
            rig.CheckResult(rig.CallMethod(0x004202d0, self, 0), TestVec(new Vector3(angles[0], angles[1], angles[2])), "getseatfiringangles(0) are the angles of tag_flash's forward axis");
            if (gunners == 0)
            {
                rig.CheckResult(rig.CallMethod(0x0048faf0, self, 1), "error:Can't get firing origin for a seat that has no weapon or no flash tag (seat 1).", "getseatfiringorigin(1) of a def without gunner seats");
                rig.CheckResult(rig.CallMethod(0x004202d0, self, 1), "error:Can't get firing angles for a seat that has no weapon or no flash tag (seat 1).", "getseatfiringangles(1)");
            }
            g.ZoneW32(def + VD.numberOfGunners, 1);
            g.G_DObjGetWorldBoneIndexMatrix(ent, gunnerFlash, m);
            GscVmMath.vectoangles(m[..3], angles);
            rig.CheckResult(rig.CallMethod(0x004dc0d0, self, 1), "string:" + gunnerWeaponName, "seatgetweapon(1) with a gunner seat is the gunner weapon");
            rig.CheckResult(rig.CallMethod(0x0048faf0, self, 1), TestVec(new Vector3(m[9], m[10], m[11])), "getseatfiringorigin(1) is tag_flash_gunner1");
            rig.CheckResult(rig.CallMethod(0x004202d0, self, 1), TestVec(new Vector3(angles[0], angles[1], angles[2])), "getseatfiringangles(1)");
            rig.CheckResult(rig.CallMethod(0x0048faf0, self, 3), "error:Can't get firing origin for a seat that has no weapon or no flash tag (seat 3).", "getseatfiringorigin(3)");
            savedDef.CopyTo(z.Span(def, VD.Size));

            // ---- fireweapon (00531e30): the turret aimed at a player 700 units away fires real bullets at him ----
            g.G_DObjGetWorldBoneIndexPos(ent, barrel, out Vector3 barrelPos);
            TestPlacePlayer(rig, 0, barrelPos + TestAngleDir(25.0f, 0.0f) * 700.0f);
            uint player = T6GameMemory.Ent(0);
            rig.CheckResult(rig.CallMethod(0x00685ca0, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35)), "none", "setturrettargetent(player, (0, 0, 35))");
            for (int i = 0; i < 40; ++i)
                g.TestVehRunThink(ent);
            rig.Check(notifies.Count > 0 && notifies[^1] == "turret_on_vistarget", $"the turret is on the player: {string.Join(", ", notifies.TakeLast(2))}");
            notifies.Clear();
            recorder.Calls.Clear();
            sequence = mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence);
            mem.I32(turret + VTU.weaponShotCount) = 0;
            BG_GetWeaponFireBarrelInfo(weapDef, mem.I32(turret + VTU.fireBarrel), out int firstBarrel, out int numBarrels);
            var fired = rig.CallMethod(0x00531e30, self);
            rig.CheckResult(fired, "none", "fireweapon() of a bullet weapon returns nothing");
            rig.CheckEqual(mem.I32(turret + VTU.fireTime), fireTime, "fireweapon: the fire timer is the weapon's fire time (BG_GetFireTime 005d24b0)");
            rig.CheckEqual(mem.I32(turret + VTU.weaponShotCount), 1, "fireweapon: weaponShotCount");
            rig.CheckEqual(mem.I32(turret + VTU.fireBarrel), firstBarrel + numBarrels - 1, "fireweapon: fireBarrel is the last barrel fired");
            rig.CheckEqual(mem.I32(ent + GE.s_eFlags) & 0x40, 0x40, "fireweapon sets s.lerp.eFlags 0x40");
            rig.CheckEqual(mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - sequence, numBarrels, "one fire event per barrel");
            rig.CheckEqual(TestLastEvent(g, ent).Event, 0x3a + firstBarrel + numBarrels - 1, "the fire event is 0x3a + the barrel");
            rig.Check(notifies.SequenceEqual(["weapon_fired"]), $"fireweapon notifies weapon_fired (no projectile parameter for a bullet): {string.Join(", ", notifies)}");
            int hits = recorder.Calls.Count;
            for (int shot = 0; shot < 9; ++shot)
            {
                g.level_time += 50;
                rig.CallMethod(0x00531e30, self);
            }
            rig.Check(recorder.Calls.Count > 0, $"ten turret shots (AI spread {weapDef.aiSpread}) at a player 700 units away: {recorder.Calls.Count} player damage callbacks (the first shot: {hits})");
            if (recorder.Calls.Count > 0)
            {
                string call = recorder.Calls[0];
                rig.Check(call.StartsWith("ent 0: object") && call.Contains("| string:MOD_") && call.Contains("| string:" + turretWeaponName + " |"),
                    $"the callback is the player's, from the helicopter with its turret weapon: {call}");
                string[] fields = call.Split(" | ");
                rig.Check(fields.Length == 11 && fields[2].StartsWith("int:") && int.Parse(fields[2][4..]) > 0, $"with damage: {fields[2]}");
            }
            rig.CheckEqual(mem.I32(turret + VTU.weaponShotCount), 10, "ten shots counted");

            // eventOnly: only the fire event.
            recorder.Calls.Clear();
            notifies.Clear();
            sequence = mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence);
            rig.CheckResult(rig.CallMethod(0x00531e30, self, T6HudRig.Undefined.Value, T6HudRig.Undefined.Value, 1), "none", "fireweapon(undefined, undefined, 1)");
            rig.Check(recorder.Calls.Count == 0 && mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - sequence == numBarrels && notifies.SequenceEqual(["weapon_fired"]),
                "eventOnly: the fire events and the notify, no shot");
            // stopfireweapon (0044d6c0), isturretready (00489960).
            mem.I32(veh + VH.flags) |= VEH_FLAG_FLAME_FIRING;
            rig.CheckResult(rig.CallMethod(0x0044d6c0, self), "none", "stopfireweapon");
            rig.Check((mem.I32(ent + GE.s_eFlags) & 0x40) == 0 && (mem.I32(veh + VH.flags) & VEH_FLAG_FLAME_FIRING) == 0, "stopfireweapon clears s.lerp.eFlags 0x40 and vehicle flag 0x80");
            rig.CheckResult(rig.CallMethod(0x00489960, self), "error:Must be called on a player controlled vehicle", "isturretready on a vehicle no player drives");
            mem.U8(ent + VehUn2) |= 1;
            rig.CheckResult(rig.CallMethod(0x00489960, self), "int:0", "isturretready while the fire timer runs");
            mem.I32(turret + VTU.fireTime) = 0;
            rig.CheckResult(rig.CallMethod(0x00489960, self), "int:1", "isturretready with the timer at 0");
            mem.U8(ent + VehUn2) &= 0xfe;
            // The weapon errors; setvehweapon (006f1fe0).
            rig.CheckResult(rig.CallMethod(0x006f1fe0, self, "no_such_weapon_mp"), "none", "setvehweapon(unknown)");
            rig.CheckEqual(mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon), 0u, "an unknown weapon name is weapon 0");
            var invalid = rig.CallMethod(0x00531e30, self);
            rig.Check(invalid.Error != null && invalid.Error.StartsWith("Invalid weapon specified for ["), $"fireweapon without a weapon: {invalid}");
            uint knife = g.G_GetWeaponForFullName("knife_mp");
            if ((knife & 0xff) != 0 && g.WeaponDefs.Def(knife).weapType is not (0 or 1 or 2 or 4 or 5))
            {
                rig.CheckResult(rig.CallMethod(0x006f1fe0, self, "knife_mp"), "none", "setvehweapon(knife_mp)");
                rig.CheckResult(rig.CallMethod(0x00531e30, self), "error:Vehicles only support bullet, bomb, gas, grenade and projectile weapons\n", "fireweapon with a melee weapon");
            }
            rig.CheckResult(rig.CallMethod(0x006f1fe0, self, turretWeaponName), "none", "setvehweapon(the turret weapon)");
            rig.Check(mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon) == weapon && mem.U8(ent + GL.gentity_t.s + GL.entityState_s.weaponModel) == 0, "setvehweapon: s.weapon, weaponModel 0");
            rig.CheckResult(rig.CallMethod(0x0045fff0, self), "none", "clearturrettarget");

            // ---- firegunnerweapon (00703e20) -> VEH_FireGunnerWeapon (00515b30) ----
            rig.CheckEqual(g.G_TraceBulletPathForVehTurret(ent, 0), 1.0f, "G_TraceBulletPathForVehTurret (0062de60): the gunner's muzzle line is clear of its own model");
            rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35)), "none", "setgunnertargetent(player, (0, 0, 35))");
            for (int i = 0; i < 40; ++i)
                g.TestVehRunThink(ent);
            g.G_DObjGetWorldBoneIndexMatrix(ent, gunnerFlash, m);
            Vector3 chest = GVehicleAimTests.Vec(g, player + GE.r_currentOrigin) + new Vector3(0, 0, 35);
            float dot = Vector3.Dot(new Vector3(m[0], m[1], m[2]), Vector3.Normalize(chest - new Vector3(m[9], m[10], m[11])));
            rig.Check(dot > 0.999f, $"the gunner turret is on the player (cos {dot})");
            recorder.Calls.Clear();
            mem.I32(gunnerState + VTU.fireTime) = 0;
            mem.I32(gunnerState + VTU.weaponShotCount) = 0;
            sequence = mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence);
            BG_GetWeaponFireBarrelInfo(gunnerDef, mem.I32(gunnerState + VTU.fireBarrel), out int gunnerFirst, out int gunnerBarrels);
            rig.CheckResult(rig.CallMethod(0x00703e20, self, 0), "none", "firegunnerweapon(0) of a bullet weapon returns nothing");
            rig.CheckEqual(mem.I32(gunnerState + VTU.fireTime), gunnerFireTime, "firegunnerweapon: the gunner's fire timer is its weapon's fire time");
            rig.CheckEqual(mem.I32(gunnerState + VTU.weaponShotCount), 1, "firegunnerweapon: weaponShotCount");
            rig.CheckEqual(mem.U16(ent + VehUn2) & 0x20, 0x20, "firegunnerweapon sets the gunner's firing bit (s.un2 0x20 << gunner)");
            rig.CheckEqual(mem.U8(ent + GL.gentity_t.s + GL.entityState_s.eventSequence) - sequence, gunnerBarrels, "one gunner fire event per barrel");
            rig.Check(TestLastEvent(g, ent) == (gunnerFirst + gunnerBarrels - 1 > 0 ? 0xce : 0xca, number), $"the event is 0xca + gunner (0xce + gunner for a later barrel) carrying the shooter, the vehicle itself: {TestLastEvent(g, ent)}");
            rig.CheckResult(rig.CallMethod(0x00591a20, self, 0), "int:1", "isgunnerfiring(0) while the timer runs");
            for (int shot = 0; shot < 9; ++shot)
            {
                g.level_time += 50;
                rig.CallMethod(0x00703e20, self);
            }
            rig.Check(recorder.Calls.Count > 0, $"ten gunner shots (AI spread {gunnerDef.aiSpread}) at the player: {recorder.Calls.Count} player damage callbacks");
            if (recorder.Calls.Count > 0)
                rig.Check(recorder.Calls[0].StartsWith("ent 0: object") && recorder.Calls[0].Contains("| string:" + gunnerWeaponName + " |"), $"from the gunner weapon: {recorder.Calls[0]}");
            rig.CheckEqual(mem.I32(gunnerState + VTU.weaponShotCount), 10, "ten gunner shots counted (firegunnerweapon() defaults to gunner 0)");
            // disablegunnerfiring (00685720).
            rig.CheckResult(rig.CallMethod(0x00685720, self, 0, 1), "none", "disablegunnerfiring(0, true)");
            rig.CheckEqual(mem.I32(gunnerState + VTU.flags) & 2, 2, "VehicleTurret.flags bit 2");
            recorder.Calls.Clear();
            rig.CheckResult(rig.CallMethod(0x00703e20, self, 0), "none", "firegunnerweapon(0) of a disabled gunner");
            rig.Check(mem.I32(gunnerState + VTU.weaponShotCount) == 10 && recorder.Calls.Count == 0, "a disabled gunner does not fire");
            rig.CheckResult(rig.CallMethod(0x00685720, self, 0, 0), "none", "disablegunnerfiring(0, false)");
            rig.CheckEqual(mem.I32(gunnerState + VTU.flags) & 2, 0, "the bit is cleared");
            rig.CheckResult(rig.CallMethod(0x00703e20, self, 4), "error:Invalid gunner index set in FireGunnerWeapon", "firegunnerweapon(4)");
            // VEH_UpdateGunnerWeapons (00863230): the timer runs down by the frame; at 0 the next think clears the firing bit.
            mem.I32(gunnerState + VTU.fireTime) = 70;
            g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.Check(mem.I32(gunnerState + VTU.fireTime) == 20 && (mem.U16(ent + VehUn2) & 0x20) != 0, "the gunner fire timer runs down by msec; the firing bit stays while it ran");
            g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.Check(mem.I32(gunnerState + VTU.fireTime) == 0 && (mem.U16(ent + VehUn2) & 0x20) != 0, "it stops at 0");
            g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.CheckEqual(mem.U16(ent + VehUn2) & 0x20, 0, "an idle gunner timer clears the firing bit");
            rig.CheckResult(rig.CallMethod(0x00591a20, self, 0), "int:0", "isgunnerfiring(0) with the timer at 0");
            rig.CheckResult(rig.CallMethod(0x006eca80, self), "none", "cleargunnertarget()");

            // ---- the heat of an overheat gunner weapon (00863160 cool, 008631d0 heat) ----
            // (registering a weapon rebuilds the weapon definitions: the gunner weapon's current definition)
            gunnerDef = g.WeaponDefs.Def(gunnerWeapon);
            saved = (gunnerDef.overheatWeapon, gunnerDef.cooldownRate, gunnerDef.overheatRate, gunnerDef.overheatEndVal, gunnerDef.coolWhileFiring, gunnerDef.overheatSound);
            gunnerDef.overheatWeapon = 1;
            gunnerDef.cooldownRate = 200.0f;
            gunnerDef.overheatRate = 1200.0f;
            gunnerDef.overheatEndVal = 50.0f;
            gunnerDef.coolWhileFiring = false;
            gunnerDef.overheatSound = "";
            mem.I32(previousTime) = g.level_time - 50;
            float dt = 50.0f;
            mem.F32(gunnerState + VTU.heatVal) = 60.0f;
            mem.I32(gunnerState + VTU.overheating) = 1;
            notifies.Clear();
            g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.CheckEqual(mem.F32(gunnerState + VTU.heatVal), 60.0f - dt * 200.0f * 0.001f, "an unmanned gunner weapon cools by dt * cooldownRate * 0.001");
            rig.Check(mem.I32(gunnerState + VTU.overheating) == 0 && notifies.SequenceEqual(["gunner_turret_stop_overheat"]), $"falling to overheatEndVal ends the overheat: gunner_turret_stop_overheat: {string.Join(", ", notifies)}");
            notifies.Clear();
            for (int i = 0; i < 8; ++i)
                g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.Check(mem.F32(gunnerState + VTU.heatVal) == 0.0f && notifies.Count == 0, "the heat stops at 0; the notify is sent once");
            rig.CheckResult(rig.CallMethod(0x00637170, self, 1), "float:0", "getturretheatvalue(1) is gunner 0's heat");
            mem.F32(gunnerState + VTU.heatVal) = 42.5f;
            mem.F32(turret + VTU.heatVal) = 17.25f;
            mem.I32(turret + VTU.overheating) = 1;
            rig.CheckResult(rig.CallMethod(0x00637170, self, 1), "float:42.5", "getturretheatvalue(1)");
            rig.CheckResult(rig.CallMethod(0x00637170, self, 0), "float:17.25", "getturretheatvalue(0) is the turret's heat");
            rig.CheckResult(rig.CallMethod(0x005b66c0, self, 0), "int:1", "isvehicleturretoverheating(0)");
            rig.CheckResult(rig.CallMethod(0x005b66c0, self, 1), "int:0", "isvehicleturretoverheating(1)");
            rig.CheckResult(rig.CallMethod(0x00637170, self, 5), "error:Invalid gunner index set in GetTurretHeatValue", "getturretheatvalue(5)");
            rig.CheckResult(rig.CallMethod(0x005b66c0, self, -1), "error:Invalid gunner index set in GetTurretHeatValue", "isvehicleturretoverheating(-1) (retail's text)");
            mem.F32(turret + VTU.heatVal) = 0.0f;
            mem.I32(turret + VTU.overheating) = 0;
            // A player on the gun (seat 1) holding the trigger heats it; at 100 it overheats. ps.eFlags 0x10000 keeps him from firing.
            uint client = mem.U32(player + GE.client);
            mem.I32(veh + VH.seats + 4) = 0;
            mem.U32(client + GL.playerState_s.eFlags) |= 0x10000;
            mem.F32(client + GL.playerState_s.leanf) = 0.0f;
            mem.U32(VehClientButtons(client)) |= 0x80000000u;
            mem.F32(gunnerState + VTU.heatVal) = 42.5f;
            notifies.Clear();
            g.VEH_UpdateGunnerWeapons(ent, 0, 50);
            rig.CheckEqual(mem.F32(gunnerState + VTU.heatVal), dt * 1200.0f * 0.001f + 42.5f >= 100.0f ? 100.0f : dt * 1200.0f * 0.001f + 42.5f, "a held trigger heats by dt * overheatRate * 0.001 (and does not cool a weapon that does not cool while firing)");
            rig.Check(mem.I32(gunnerState + VTU.overheating) == 1 && notifies.SequenceEqual(["gunner_turret_overheat"]), $"at 100 the gun overheats: gunner_turret_overheat: {string.Join(", ", notifies)}");
            mem.U32(VehClientButtons(client)) &= 0x7fffffffu;
            mem.U32(client + GL.playerState_s.eFlags) &= ~0x10000u;
            mem.I32(veh + VH.seats + 4) = 0x3ff;
            mem.F32(gunnerState + VTU.heatVal) = 0.0f;
            mem.I32(gunnerState + VTU.overheating) = 0;
            (gunnerDef.overheatWeapon, gunnerDef.cooldownRate, gunnerDef.overheatRate, gunnerDef.overheatEndVal, gunnerDef.coolWhileFiring, gunnerDef.overheatSound) = saved;

            // ---- joltbody (0049bb10) -> VEH_JoltBody (00674b20), VEH_UpdateBody (00860270) ----
            Vector3 origin = GVehicleAimTests.Vec(g, ent + GE.r_currentOrigin);
            rig.CheckResult(rig.CallMethod(0x0049bb10, self, TestArg(origin - new Vector3(100, 0, 0)), 2.0f), "none", "joltbody on a def without joltVehicle");
            rig.CheckEqual(mem.F32(veh + VH.joltTime), 0.0f, $"a def without joltVehicle ({z.I32(def + VD.joltVehicle)}) is not jolted");
            g.ZoneW32(def + VD.joltVehicle, 1);
            g.ZoneW32(def + VD.joltTime, BitConverter.SingleToUInt32Bits(0.5f));
            g.ZoneW32(def + VD.joltMaxTime, BitConverter.SingleToUInt32Bits(0.75f));
            g.ZoneW32(def + VD.joltWaves, 0);
            g.ZoneW32(def + VD.maxBodyPitch, BitConverter.SingleToUInt32Bits(10.0f));
            g.ZoneW32(def + VD.maxBodyRoll, BitConverter.SingleToUInt32Bits(6.0f));
            for (uint i = 0; i < 3; ++i)
                mem.F32(veh + VH.phys + VP.angles + i * 4) = 0.0f;
            mem.F32(veh + VH.speed) = 200.0f;
            mem.F32(veh + VH.joltWave) = 99.0f;
            rig.CheckResult(rig.CallMethod(0x0049bb10, self, TestArg(origin - new Vector3(100, 0, 0)), 2.0f), "none", "joltbody(a point behind, 2)");
            rig.Check(mem.F32(veh + VH.joltDir) == 10.0f * 2.0f * 1.0f && mem.F32(veh + VH.joltDir + 4) == 6.0f * 2.0f * -0.0f, $"joltDir = (maxBodyPitch, maxBodyRoll) * intensity * the direction in the vehicle's frame: {mem.F32(veh + VH.joltDir)} {mem.F32(veh + VH.joltDir + 4)}");
            rig.Check(mem.F32(veh + VH.joltTime) == 0.5f && mem.F32(veh + VH.joltWave) == 0.0f && mem.F32(veh + VH.joltSpeed) == 0.0f && mem.F32(veh + VH.joltDecel) == 0.0f, "joltTime += the def's joltTime, the wave restarts, no speed / deceleration without the parameters");
            rig.CheckResult(rig.CallMethod(0x0049bb10, self, TestArg(origin - new Vector3(0, 100, 0)), 1.0f, 0.5f, 2.0f), "none", "joltbody(a point to the right, 1, 0.5, 2)");
            rig.Check(mem.F32(veh + VH.joltDir) == 10.0f * 1.0f * 0.0f && mem.F32(veh + VH.joltDir + 4) == 6.0f * 1.0f * -1.0f, $"a jolt from the right rolls: {mem.F32(veh + VH.joltDir)} {mem.F32(veh + VH.joltDir + 4)}");
            rig.CheckEqual(mem.F32(veh + VH.joltTime), 0.75f, "joltTime is capped at joltMaxTime");
            rig.CheckEqual(mem.F32(veh + VH.joltSpeed), 200.0f * 0.5f, "joltSpeed = speed * the speed fraction");
            rig.CheckEqual(mem.F32(veh + VH.joltDecel), (float)((double)2.0f * (double)17.6f), "joltDecel = the deceleration * 17.6");
            var fraction = rig.CallMethod(0x0049bb10, self, TestArg(origin), 1.0f, 1.5f, 2.0f);
            rig.Check(fraction.Error != null && fraction.Error.Contains("Speed fraction must be between [0,1]"), $"a speed fraction above 1: {fraction}");
            var negative = rig.CallMethod(0x0049bb10, self, TestArg(origin), 1.0f, 0.5f, -2.0f);
            rig.Check(negative.Error != null && negative.Error.Contains("Deceleration can't be negative"), $"a negative deceleration: {negative}");
            // VEH_UpdateBody: the body roll is the jolt direction times the remaining fraction of joltMaxTime.
            mem.F32(veh + VH.joltDir) = 9.0f;
            mem.F32(veh + VH.joltDir + 4) = -6.0f;
            mem.F32(veh + VH.joltTime) = 0.75f;
            mem.F32(veh + VH.joltWave) = 0.0f;
            g.VEH_UpdateBody(ent, def);
            rig.CheckEqual((int)mem.I16(ent + VehLerp + 0x18), (int)(short)VehAngleToShort(9.0f * (0.75f / 0.75f)), "VEH_UpdateBody: the body pitch short = ANGLE2SHORT(joltDir[0] * joltTime / joltMaxTime)");
            rig.CheckEqual(mem.F32(ent + VehLerp + 4), -6.0f * (0.75f / 0.75f), "the body roll float");
            rig.CheckEqual(mem.F32(veh + VH.joltTime), 0.75f - 0.05f, "the jolt time runs down 0.05 a think");
            g.ZoneW32(def + VD.joltWaves, BitConverter.SingleToUInt32Bits(2.0f));
            mem.F32(veh + VH.joltWave) = 30.0f;
            float joltTime = mem.F32(veh + VH.joltTime);
            g.VEH_UpdateBody(ent, def);
            float waveScale = SpawnLibm.sinf(30.0f * 0.017453292f) * (joltTime / 0.75f);
            rig.CheckEqual(mem.F32(ent + VehLerp + 4), -6.0f * waveScale, "a def with jolt waves scales by the sine of the wave (the CRT sinf 00a742b4)");
            rig.CheckEqual(mem.F32(veh + VH.joltWave), 2.0f * 0.05f * 360.0f + 30.0f, "the wave advances by joltWaves * 0.05 * 360 degrees");
            mem.F32(veh + VH.joltTime) = 0.0f;
            mem.I16(ent + VehLerp + 0x18) = 0;
            mem.F32(ent + VehLerp + 4) = 0.0f;
            savedDef.CopyTo(z.Span(def, VD.Size));

            // ---- heliturretsighttrace (0084fe00) / heliturretdogtrace (0084fec0) ----
            // The hit cache is the trace's first argument and its value after the trace is returned: a clear line leaves it,
            // a line through the map's floor (the turret suites' floor point) does not.
            Vector3 eye = GVehicleAimTests.Vec(g, client + GL.playerState_s.origin);
            mem.F32(client + GL.playerState_s.viewHeightCurrent) = 60.0f;
            var clear = rig.CallMethod(0x0084fe00, self, TestArg(origin), new T6HudRig.EntityArg(0), 0);
            var dogClear = rig.CallMethod(0x0084fec0, self, TestArg(origin), new T6HudRig.EntityArg(0), 0);
            TestPlacePlayer(rig, 0, new Vector3(1644.5f, 1414.72f, 300.0f));
            var blocked = rig.CallMethod(0x0084fe00, self, new T6HudRig.VectorArg(1644.5f, 1414.72f, -600.0f), new T6HudRig.EntityArg(0), 0);
            var dogBlocked = rig.CallMethod(0x0084fec0, self, new T6HudRig.VectorArg(1644.5f, 1414.72f, -600.0f), new T6HudRig.EntityArg(0), 0);
            rig.Check(clear.Error == null && clear.Value.StartsWith("int:") && blocked.Error == null && blocked.Value.StartsWith("int:") && clear.Value != blocked.Value,
                $"heliturretsighttrace: a clear line {clear}, a line through the floor {blocked}");
            rig.Check(dogClear.ToString() == clear.ToString() && dogBlocked.ToString() == blocked.ToString(), $"heliturretdogtrace (from the entity's origin + 24): clear {dogClear}, blocked {dogBlocked}");

            // ---- the VTOL's gunner 0: a rocket pod with two flash tags ----
            int vtol = TestSpawnHelicopter(rig, 2, GVehicleAimTests.GunnerDef, GVehicleAimTests.GunnerModel, new Vector3(3000, 0, 6000));
            if (vtol >= 0)
            {
                uint vent = T6GameMemory.Ent(vtol), vveh = g.VehicleOf(vent), vdef = g.VehDefOf(vveh);
                uint rockets = (uint)(z.U16(vdef + VD.gunnerWeaponIndex) & 0xff);
                T6WeaponDef rocketDef = g.WeaponDefs.Def(rockets);
                uint vstate = VehGunnerTurret(vveh, 0);
                Console.WriteLine($"vehicle-weapons: the VTOL's gunner weapon {z.CString(z.U32(vdef + VD.gunnerWeapon))}: type {rocketDef.weapType}, barrel type {rocketDef.barrelType}, fire time {T6BgWeapons.GetFireTime(g.WeaponDefs, rockets)}, self trace {g.G_TraceBulletPathForVehTurret(vent, 0)}");
                string? trap = null;
                T6HudRig.Result? rocket = null;
                try
                {
                    rocket = rig.CallMethod(0x00703e20, new T6HudRig.EntityArg(vtol), 0);
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8} {e.Message}";
                }
                rig.Check(trap == null, $"firegunnerweapon(0) of the VTOL's rocket pod runs without a trap: {trap}");
                if (rocket != null && rocketDef.weapType == T6WeapType.WEAPTYPE_PROJECTILE)
                {
                    rig.Check(rocket.Error == null && rocket.Pushed == 1 && rocket.Value.StartsWith("object"), $"it returns the rocket entity: {rocket}");
                    rig.Check(mem.I32(vstate + VTU.fireTime) == T6BgWeapons.GetFireTime(g.WeaponDefs, rockets) && mem.I32(vstate + VTU.weaponShotCount) == 1 && (mem.U16(vent + VehUn2) & 0x20) != 0,
                        "the gunner's fire timer, shot count and firing bit");
                }
            }
        }
        finally
        {
            (gunnerDef.overheatWeapon, gunnerDef.cooldownRate, gunnerDef.overheatRate, gunnerDef.overheatEndVal, gunnerDef.coolWhileFiring, gunnerDef.overheatSound) = saved;
            savedDef.CopyTo(z.Span(def, VD.Size));
            g.Scripts = savedScripts;
            g.SpawnTestDvars = null;
            g.VehicleNotifyHook = null;
        }
    }

    void ZoneW32(uint address, uint value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(Database.Memory.Span(address, 4), value);

    [HudSuite("vehicle-heli-think")]
    static void CheckVehicleHeliThink(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();
        GVehicleSpawnTests.Prepare(rig);
        rig.RegisterServerDvars();
        TestBulletDvars(g);
        rig.ConnectPlayer(0, 2);
        rig.ConnectPlayer(2, 1);
        var mem = g.mem;
        IServerScriptRunner savedScripts = g.Scripts;
        var recorder = new VehDamageRecorder(rig);
        g.Scripts = recorder;
        var notifies = new List<string>();
        g.VehicleNotifyHook = (_, name, _) => notifies.Add(name);
        try
        {
            (string Def, string Model, bool Fire)[] streaks =
            [
                (GVehicleAimTests.GuardDef, GVehicleAimTests.GuardModel, true),
                (GVehicleAimTests.GunnerDef, GVehicleAimTests.GunnerModel, true),
            ];
            float x = 0.0f;
            foreach (var (defName, model, fire) in streaks)
            {
                int number = TestSpawnHelicopter(rig, 2, defName, model, new Vector3(x, 0, 6000));
                x += 4000.0f;
                if (number < 0)
                    continue;
                uint ent = T6GameMemory.Ent(number), veh = g.VehicleOf(ent);
                var self = new T6HudRig.EntityArg(number);
                string? trap = null;
                int ticks = 0;
                try
                {
                    for (; ticks < 200; ++ticks)
                        g.TestVehRunThink(ent);
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8} {e.Message}";
                }
                rig.Check(trap == null && mem.U8(ent + GE.handler) == VehicleHandler, $"{defName} thinks idle for 200 server frames without a trap: {ticks} {trap}");

                // With a target: the turret and gunner 0 on a player below, flying to a goal, firing every tenth frame.
                Vector3 origin = GVehicleAimTests.Vec(g, ent + GE.r_currentOrigin);
                TestPlacePlayer(rig, 0, origin + new Vector3(600, 100, -500));
                notifies.Clear();
                recorder.Calls.Clear();
                rig.CheckResult(rig.CallMethod(0x00685ca0, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35)), "none", $"{defName}: setturrettargetent(player)");
                rig.CheckResult(rig.CallMethod(0x00469430, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 35), 0), "none", $"{defName}: setgunnertargetent(player)");
                rig.CheckResult(rig.CallMethod(0x0064a220, self, 20.0f, 10.0f, 10.0f), "none", $"{defName}: setspeed(20, 10, 10)");
                rig.CheckResult(rig.CallMethod(0x00641ec0, self, TestArg(origin + new Vector3(800, 0, 100)), 1), "int:1", $"{defName}: setvehgoalpos");
                int turretShots = 0, gunnerShots = 0, rocketsFired = 0;
                trap = null;
                try
                {
                    for (ticks = 0; ticks < 200; ++ticks)
                    {
                        g.TestVehRunThink(ent);
                        if (!fire || ticks % 10 != 9)
                            continue;
                        if (mem.I32(veh + VH.turret + VTU.fireTime) <= 0 && rig.CallMethod(0x00531e30, self).Error == null)
                            ++turretShots;
                        if (mem.I32(VehGunnerTurret(veh, 0) + VTU.fireTime) <= 0)
                        {
                            var shot = rig.CallMethod(0x00703e20, self, 0);
                            if (shot.Error == null)
                                ++gunnerShots;
                            if (shot.Pushed == 1)
                                ++rocketsFired;
                        }
                    }
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8} {e.Message}";
                }
                rig.Check(trap == null, $"{defName} thinks with a turret target, a gunner target and a goal for 200 server frames, firing, without a trap: {ticks} {trap}");
                rig.Check(notifies.Contains("turret_on_target") && notifies.Contains("goal"), $"{defName}: its turret got on target and it reached its goal: {string.Join(", ", notifies.Distinct())}");
                rig.Check(turretShots > 0 && gunnerShots > 0, $"{defName}: {turretShots} turret shots, {gunnerShots} gunner shots ({rocketsFired} rockets), {recorder.Calls.Count} player damage callbacks");
                rig.CheckResult(rig.CallMethod(0x0083c7f0, self), "none", $"{defName}: freehelicopter");
            }

            // ---- the dragonfire's def: a quad rotor with a collision map ----
            int drone = TestSpawnHelicopter(rig, 2, GVehicleAimTests.QrDroneDef, GVehicleAimTests.QrDroneModel, new Vector3(x, 0, 6000));
            if (drone >= 0)
            {
                uint ent = T6GameMemory.Ent(drone), veh = g.VehicleOf(ent), def = g.VehDefOf(veh);
                string? trap = null;
                int ticks = 0;
                try
                {
                    for (; ticks < 200; ++ticks)
                        g.TestVehRunThink(ent);
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8} {e.Message}";
                }
                rig.Check(trap == null, $"qrdrone_mp (vehicle flags {mem.I32(veh + VH.flags):x}) thinks idle for 200 server frames without a trap: {ticks} {trap}");
                // BG_CalculateRotorArms (00417df0) of the idle drone: no speed, no yaw rate: the four arms at 0.
                rig.Check(g.Database.Memory.I32(def + VD.vehHelicopterQuadRotor) != 0 && mem.I16(ent + VehLerp + 0xa) == 0 && mem.I16(ent + VehLerp + 0xe) == 0
                    && mem.I16(ent + VehLerp + 0x12) == 0 && mem.I16(ent + VehLerp + 0x16) == 0, "a quad rotor at rest has its four rotor arms at 0");
                // Flying forward at half its top speed: the arms take half the movement angle (front two +, back two -).
                var z = g.Database.Memory;
                float maxSpeed = z.F32(def + VD.maxSpeed), moveAngle = z.F32(def + VD.maxRotorArmMovementAngle);
                uint phys = veh + VH.phys;
                for (uint i = 0; i < 3; ++i)
                {
                    mem.F32(phys + VP.angles + i * 4) = 0.0f;
                    mem.F32(phys + VP.rotVel + i * 4) = 0.0f;
                    mem.F32(phys + VP.vel + i * 4) = 0.0f;
                }
                mem.F32(phys + VP.vel) = maxSpeed * 0.5f;
                g.VEH_UpdateRotorArms(ent);
                float forwardTerm = moveAngle * VehClamp(1.0f / maxSpeed * (maxSpeed * 0.5f) * 1.0f, -1.0f, 1.0f) * 1.0f;
                int plus = (int)T6Angles.SseFloor(forwardTerm * AngleToShortScale + 0.0f * AngleToShortScale + 0.5f);
                int minus = (int)T6Angles.SseFloor((0.0f - forwardTerm) * AngleToShortScale + 0.0f * AngleToShortScale + 0.5f);
                rig.Check(mem.I16(ent + VehLerp + 0xa) == (short)plus && mem.I16(ent + VehLerp + 0xe) == (short)minus && mem.I16(ent + VehLerp + 0x12) == (short)plus && mem.I16(ent + VehLerp + 0x16) == (short)minus,
                    $"flying forward at half its top speed: arms {mem.I16(ent + VehLerp + 0xa)} {mem.I16(ent + VehLerp + 0xe)} {mem.I16(ent + VehLerp + 0x12)} {mem.I16(ent + VehLerp + 0x16)} (movement angle {moveAngle}: {plus} / {minus})");
                mem.F32(phys + VP.vel) = 0.0f;
                // A moving collision-map vehicle takes the GJK slide move, which is not ported: the documented trap.
                mem.F32(phys + VP.vel) = 50.0f;
                trap = null;
                try
                {
                    g.VEH_SlideMove(ent, false, 0.05f, out _);
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8}";
                }
                rig.CheckEqual(trap, "0047f6e0", "a moving collmap vehicle (flags 0x200) reaches the GJK slide move trap (documented)");
                mem.F32(phys + VP.vel) = 0.0f;
            }

            // ---- VEH_CheckForPredictedCrash (0054ecf0): vehHelicopterLookaheadTime seconds along the velocity ----
            rig.CheckEqual(g.DvarFloat("vehHelicopterLookaheadTime"), 1.0f, "vehHelicopterLookaheadTime is registered (Helicopter_RegisterDvars 006b8510), default 1");
            int crash = TestSpawnHelicopter(rig, 2, GVehicleAimTests.GuardDef, GVehicleAimTests.GuardModel, new Vector3(1644.5f, 1414.72f, 1500.0f));
            if (crash >= 0)
            {
                uint ent = T6GameMemory.Ent(crash), veh = g.VehicleOf(ent), phys = veh + VH.phys;
                T6Trace floor = g.G_LocationalTrace(new Vector3(1644.5f, 1414.72f, 1500.0f), new Vector3(1644.5f, 1414.72f, -500.0f), mem.I32(ent + GE.s_number), 0x2081);
                rig.Check(floor.Fraction < 1.0f, $"the map has a floor below the test point (fraction {floor.Fraction})");
                float floorZ = 1500.0f - 2000.0f * floor.Fraction;
                var sent = new List<(string Name, int Count)>();
                g.VehicleNotifyHook = (_, name, count) => sent.Add((name, count));
                mem.F32(phys + VP.vel) = 0.0f;
                mem.F32(phys + VP.vel + 4) = 0.0f;
                mem.F32(phys + VP.vel + 8) = 0.0f;
                g.VEH_CheckForPredictedCrash(ent);
                rig.CheckEqual(sent.Count, 0, "a vehicle at rest predicts no crash");
                mem.F32(phys + VP.vel + 8) = -(1500.0f - floorZ) * 0.25f;
                g.VEH_CheckForPredictedCrash(ent);
                rig.CheckEqual(sent.Count, 0, "sinking a quarter of the way to the floor in the lookahead second: no crash predicted");
                mem.F32(phys + VP.vel + 8) = -(1500.0f - floorZ) * 2.0f;
                g.VEH_CheckForPredictedCrash(ent);
                rig.Check(sent.SequenceEqual([("veh_predictedcollision", 2)]), $"sinking twice the distance to the floor in the lookahead second: veh_predictedcollision with the normal and the velocity: {string.Join(", ", sent)}");
                // Through the think: VEH_Update runs the check for a vehicle with flag 0x1000.
                sent.Clear();
                mem.I32(veh + VH.flags) |= VEH_FLAG_PREDICTED_CRASH;
                string? trap = null;
                try
                {
                    g.TestVehRunThink(ent);
                }
                catch (T6GameTrap e)
                {
                    trap = $"{e.Address:x8} {e.Message}";
                }
                rig.Check(trap == null, $"a vehicle with flag 0x1000 thinks with the registered dvar without a trap: {trap}");
            }
        }
        finally
        {
            g.Scripts = savedScripts;
            g.SpawnTestDvars = null;
            g.VehicleNotifyHook = null;
        }
    }
}
