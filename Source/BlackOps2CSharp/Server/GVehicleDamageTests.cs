using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle-damage" (BlackOps2CSharpTests hud <install> <map> vehicle-damage): GVehicleDamage.cs against the
// t6mp bodies named there. G_Damage's vehicle arm and the arguments of CodeCallback_VehicleDamage /
// CodeCallback_VehicleRadiusDamage (recorded by a TEST DOUBLE script runner: the rig loads no gametype script), the
// "from underneath" flag, finishvehicledamage / finishvehicleradiusdamage, VEH_IsImmune, and the pain / die handlers.
// Expected values are the bodies' arithmetic, not the port's output.
// ============================================================================

internal static class GVehicleDamageTests
{
    /// <summary>TEST DOUBLE: records the arguments a gametype callback is started with and drops them.</summary>
    sealed class RecordingRunner(T6HudRig rig) : IServerScriptRunner
    {
        public readonly List<string> Calls = [];

        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }

        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
        {
            scrVmPub_t vm = game.inst.gScrVmPub;
            var values = new List<string>();
            for (uint i = 0; i < paramcount; ++i)
                values.Add(System.Text.RegularExpressions.Regex.Replace(rig.Format(game.inst.vmValues[vm.top - i]), @"^object\d+$", "object"));
            Calls.Add($"ent {entnum} args {string.Join(" | ", values)}");
            new NoServerScriptRunner().ExecEntThreadAndFree(game, entnum, handle, paramcount);
        }
    }

    static T6HudRig.EntityArg Ent(int n) => new(n);

    [HudSuite("vehicle-damage")]
    static void Damage(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        var z = g.Database.Memory;
        using var isolation = rig.Isolate();                                                // the suite connects players and mutates entities
        g.G_ParseHitLocDmgTable();
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        string? heliDef = GVehicleMethodsTests.DefOfType(g, 6, 3);
        rig.Check(heliDef != null, $"a helicopter / plane VehicleDef is loaded: {heliDef}");
        if (heliDef == null)
            return;
        var (ent, veh) = GVehicleMethodsTests.Vehicle(rig, 62, heliDef);
        uint def = g.VehicleDefs.Def(mem.I16(veh + VH.defIndex));
        var self = Ent(62);
        uint attacker = T6GameMemory.Ent(1), rider = T6GameMemory.Ent(0);
        const byte vehicleHandler = 0x1a;
        mem.U8(ent + GE.handler) = vehicleHandler;
        mem.U8(ent + GE.takedamage) = 1;
        mem.I32(ent + GE.health) = 100;
        // The vehicle at (1000, 2000, 300), half extents (40, 50, 60).
        float[] origin = [1000f, 2000f, 300f];
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(veh + VH.phys + VP.origin + i * 4) = origin[i];
            mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[i];
        }
        mem.F32(ent + GE.r_maxs) = 40f; mem.F32(ent + GE.r_maxs + 4) = 50f; mem.F32(ent + GE.r_maxs + 8) = 60f;

        var runner = new RecordingRunner(rig);
        IServerScriptRunner saved = g.Scripts;
        g.Scripts = runner;
        var handlers = new List<string>();
        var pending = new List<string>();
        try
        {
            // ---- G_DamageVehicle (004ca930) and Scr_VehicleDamage (005d5b20) ----
            g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 30, 8, T6ServerGame.Mod.RifleBullet, 0, 2, 0, 0, 7, 0);
            rig.CheckEqual(runner.Calls.Count, 1, "G_Damage on a vehicle starts one callback");
            rig.CheckEqual(runner.Calls.FirstOrDefault(""),
                "ent 62 args object | object | int:30 | int:8 | string:MOD_RIFLE_BULLET | string:none | vector:(1, 2, 3) | vector:(0, 0, 1) | string:head | int:7 | int:0 | int:0 | string:unknown_location",
                "CodeCallback_VehicleDamage(inflictor, attacker, damage, flags, mod, weapon, point, dir, hitLoc, timeOffset, underneath, modelIndex, partName)");
            rig.CheckEqual(mem.I32(ent + GE.health), 100, "the health is the script's to change (finishvehicledamage)");
            runner.Calls.Clear();
            g.G_Damage(ent, 0, 0, null, null, 30, 0, T6ServerGame.Mod.Melee, 0, 0, 3, g.scr_const["tag_origin"], 0, 0);
            rig.CheckEqual(runner.Calls.FirstOrDefault(""),
                "ent 62 args undefined | undefined | int:30 | int:0 | string:MOD_MELEE | string:none | undefined | undefined | string:none | int:0 | int:0 | int:3 | string:tag_origin",
                "no inflictor / attacker / point / direction are undefined; the model index and part name pass through");
            runner.Calls.Clear();
            mem.U8(ent + GE.takedamage) = 0;
            g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 30, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 0, 0, 0, 0);
            mem.U8(ent + GE.takedamage) = 1;
            g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 0, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 0, 0, 0, 0);
            mem.I32(ent + GE.health) = 0;
            g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 30, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 0, 0, 0, 0);
            mem.I32(ent + GE.health) = 100;
            rig.CheckEqual(runner.Calls.Count, 0, "no callback without takedamage, for no damage, or for a vehicle without health");
            g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 30, 0, T6ServerGame.Mod.RifleBullet, 0, T6ServerGame.HitLocShield, 0, 0, 0, 0);
            rig.CheckEqual(runner.Calls.Count, 0, "G_Damage drops a shield hit before the vehicle arm");

            // ---- the "from underneath" flag (006e6c20) ----
            string Underneath(int mod, float[] point)
            {
                runner.Calls.Clear();
                g.G_Damage(ent, attacker, attacker, [0f, 0f, 1f], point, 30, 0, mod, 0, 0, 0, 0, 0, 0);
                return runner.Calls.Count == 1 ? runner.Calls[0].Split(" | ")[10] : "no callback";
            }
            // top = maxs[2] * 0.5 + origin z = 330; the point must be below 340. reach = maxs[1] * 0.8 = 40.
            rig.CheckEqual(Underneath(T6ServerGame.Mod.GrenadeSplash, [1000f, 2000f, 280f]), "int:1", "a grenade splash 20 under the origin: from underneath");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.GrenadeSplash, [1000f, 2030f, 280f]), "int:1", "36.06 away (< 40): from underneath");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.GrenadeSplash, [1000f, 2040f, 300f]), "int:0", "exactly 40 away: not (reach^2 > dist^2 fails)");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.GrenadeSplash, [1000f, 2000f, 339f]), "int:1", "39 above the origin, below top + 10");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.GrenadeSplash, [1000f, 2000f, 340f]), "int:0", "at top + 10: not (top > z - 10 fails)");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.ProjectileSplash, [1000f, 2000f, 280f]), "int:0", "a projectile splash never sets it");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.Burned, [1000f, 2000f, 280f]), "int:0", "MOD_BURNED returns first");
            rig.CheckEqual(Underneath(T6ServerGame.Mod.RifleBullet, [1000f, 2000f, 280f]), "int:0", "a bullet never sets it");
            runner.Calls.Clear();

            // ---- Scr_VehicleRadiusDamage (00627e40) ----
            g.Scr_VehicleRadiusDamage(ent, attacker, attacker, 55, 100f, 20f, 5, T6ServerGame.Mod.GrenadeSplash, 0xff, [4f, 5f, 6f], 256f, 0.5f, null, 0);
            rig.CheckEqual(runner.Calls.FirstOrDefault(""),
                "ent 62 args object | object | int:55 | float:100 | float:20 | int:5 | string:MOD_GRENADE_SPLASH | string:none | vector:(4, 5, 6) | float:256 | float:0.5 | undefined | int:0",
                "CodeCallback_VehicleRadiusDamage(inflictor, attacker, damage, inner, outer, flags, mod, weapon, point, radius, coneAngleCos, coneDirection, timeOffset)");
            runner.Calls.Clear();

            // ---- finishvehicledamage (006f69b0) ----
            g.DamageHandlerHook = (kind, address, targ) => handlers.Add($"{kind} {address:x8} {mem.I32(targ + GE.health)}");
            g.VehiclePendingTestHook = (address, e) => pending.Add($"{address:x8} {(e == 0 ? -1 : mem.I32(e + GE.s_number))}");
            var point = new T6HudRig.VectorArg(1f, 2f, 3f);
            var dir = new T6HudRig.VectorArg(0f, 0f, 2f);
            rig.CheckResult(rig.CallMethod(0x006f69b0, Ent(0), Ent(1), Ent(1), 30, 0, "MOD_RIFLE_BULLET", "none", point, dir, "none", 0, 0, 0, "", 0),
                "error:entity 0 is not a script_vehicle\n", "finishvehicledamage on a player");
            rig.CheckResult(rig.CallMethod(0x006f69b0, self, Ent(1), Ent(1), 0, 0, "MOD_RIFLE_BULLET", "none", point, dir, "none", 0, 0, 0, "", 0), "none", "no damage");
            rig.CheckEqual(mem.I32(ent + GE.health), 100, "finishvehicledamage(0): nothing");
            rig.CheckResult(rig.CallMethod(0x006f69b0, self, Ent(1), Ent(1), 30, 0, "MOD_RIFLE_BULLET", "none", point, dir, "none", 0, 0, 0, "", 0), "none", "finishvehicledamage(30)");
            rig.CheckEqual(mem.I32(ent + GE.health), 70, "the health drops by the damage");
            rig.CheckEqual(string.Join(",", handlers), "pain 00485e50 70", "a surviving vehicle runs entityHandlers[0x1a].pain");
            handlers.Clear();
            // A killing hit with the eject flag: the occupants other than the attacker are unlinked first.
            mem.I32(veh + VH.seats) = 0;                                                         // the driver seat: entity 0
            mem.I32(veh + VH.seats + 4) = 1;                                                     // gunner 1: entity 1, the attacker
            rig.CheckResult(rig.CallMethod(0x006f69b0, self, Ent(1), Ent(1), 5000, 0, "MOD_PROJECTILE", "none", point, dir, "none", 9, 1, 0, "", 1), "none", "a killing hit");
            rig.CheckEqual(mem.I32(ent + GE.health), -999, "the health is clamped to -999");
            rig.CheckEqual(string.Join(",", pending), "00563d20 0", "the eject flag unlinks every occupant but the attacker (VEH_UnlinkPlayer)");
            rig.CheckEqual(string.Join(",", handlers), "die 0053b190 -999", "a dead vehicle runs entityHandlers[0x1a].die");
            handlers.Clear();
            pending.Clear();
            rig.CheckResult(rig.CallMethod(0x006f69b0, self, Ent(1), Ent(1), 30, 0, "MOD_RIFLE_BULLET", "none", point, dir, "none", 0, 0, 0, "", 0), "none", "damage to a dead vehicle");
            rig.CheckEqual(mem.I32(ent + GE.health), -999, "a vehicle without health takes no more");
            rig.CheckEqual(handlers.Count, 0, "and runs no handler");
            mem.I32(ent + GE.health) = 100;
            mem.I32(veh + VH.seats) = 0x3ff;
            mem.I32(veh + VH.seats + 4) = 0x3ff;
            rig.CheckResult(rig.CallMethod(0x006f69b0, self, Ent(1), Ent(1), 30, 0, "MOD_BOGUS", "none", point, dir, "none", 0, 0, 0, "", 0),
                "error:Unknown means of death \"MOD_BOGUS\"\n", "an unknown means of death");

            // ---- the real handlers: Scr_Vehicle_Pain (00485e50), Scr_Vehicle_Die (0053b190) ----
            g.DamageHandlerHook = null;
            uint rocket = g.G_GetWeaponForFullName("smaw_mp");
            rig.Check(rocket != 0, "the projectile weapon smaw_mp is loaded");
            bool jolts = z.I32(def + VD.isNitrous) == 0 && z.I32(def + VD.joltVehicle) != 0;
            mem.F32(veh + VH.joltTime) = 0f;
            g.Scr_Vehicle_Pain(ent, attacker, 30, [1f, 2f, 3f], T6ServerGame.Mod.Projectile, [1f, 0f, 0f], 0, rocket);
            rig.CheckEqual(mem.F32(veh + VH.joltTime) > 0f, jolts, $"a projectile hit jolts a def with joltVehicle ({jolts})");
            mem.F32(veh + VH.joltTime) = 0f;
            g.Scr_Vehicle_Pain(ent, attacker, 30, [1f, 2f, 3f], T6ServerGame.Mod.RifleBullet, [1f, 0f, 0f], 0, 0);
            rig.CheckEqual(mem.F32(veh + VH.joltTime), 0f, "a bullet weapon does not jolt");

            mem.I32(ent + GE.health) = -5;
            mem.I32(ent + (uint)GL.gentity_t.clipmask) = 0x2800491;
            mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un2)) = 0xffff;
            mem.U32(ent + GE.flags) = 0;
            mem.I32(veh + VH.seats) = 0;                                                         // the rider: entity 0, alive
            mem.I32(rider + GE.health) = 100;
            g.DamageHandlerHook = (kind, address, targ) => handlers.Add($"{kind} {address:x8} ent {mem.I32(targ + GE.s_number)}");
            // player_die of the rider is not under test: the rider is marked dead first so that only the notify and unlink run.
            mem.I32(rider + GE.health) = 0;
            g.Scr_Vehicle_Die(ent, attacker, attacker, 5000, T6ServerGame.Mod.RifleBullet, 0, [1f, 0f, 0f], 0, 0);
            rig.CheckEqual(mem.I32(ent + (uint)GL.gentity_t.clipmask), 1, "a dead aircraft clips against solids only");
            rig.CheckEqual(string.Join(",", pending), "00563d20 0", "the seat's occupant is unlinked (VEH_UnlinkPlayer)");
            rig.CheckEqual(mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un2)), (ushort)0xfe1f, "s.un2 loses bits 0x1e0");
            rig.CheckEqual(mem.U32(ent + GE.flags), 0x40000u, "flags |= 0x40000");
            pending.Clear();
            // vehicle flags 0x100: the riders stay.
            mem.U32(veh + VH.flags) |= 0x100;
            mem.U32(ent + GE.flags) = 0;
            g.Scr_Vehicle_Die(ent, attacker, attacker, 5000, T6ServerGame.Mod.RifleBullet, 0, [1f, 0f, 0f], 0, 0);
            rig.CheckEqual(pending.Count, 0, "vehicle flags 0x100: nobody is unlinked");
            rig.CheckEqual(mem.U32(ent + GE.flags), 0x40000u, "still flagged dead");
            mem.U32(veh + VH.flags) &= ~0x100u;
            mem.I32(veh + VH.seats) = 0x3ff;
            mem.I32(rider + GE.health) = 100;

            // ---- VEH_IsImmune (00458f80) through isvehicleimmunetodamage (00601c50) ----
            int[] savedSwitches = new int[7];
            for (int i = 0; i < 7; ++i)
                savedSwitches[i] = z.I32(def + (uint)(VD.remoteControl + i * 4));
            short savedCamera = z.I16(def + VD.cameraMode);
            try
            {
                void Switches(int remote, int bullet, int armor, int grenade, int projectile, int splash, int heavy)
                {
                    z.W32(def + VD.remoteControl, (uint)(remote)); z.W32(def + VD.bulletDamage, (uint)(bullet)); z.W32(def + VD.armorPiercingDamage, (uint)(armor));
                    z.W32(def + VD.grenadeDamage, (uint)(grenade)); z.W32(def + VD.projectileDamage, (uint)(projectile));
                    z.W32(def + VD.projectileSplashDamage, (uint)(splash)); z.W32(def + VD.heavyExplosiveDamage, (uint)(heavy));
                }
                string Immune(int dflags, string mod) => rig.CallMethod(0x00601c50, self, dflags, mod, "none").ToString();
                Switches(0, 0, 0, 0, 0, 0, 0);
                rig.CheckEqual(Immune(0, "MOD_RIFLE_BULLET"), "int:1", "no bulletDamage: immune to bullets");
                rig.CheckEqual(Immune(2, "MOD_PISTOL_BULLET"), "int:1", "armor piercing without armorPiercingDamage: immune");
                rig.CheckEqual(Immune(0, "MOD_GRENADE"), "int:1", "no grenadeDamage: immune to grenades");
                rig.CheckEqual(Immune(0, "MOD_PROJECTILE"), "int:1", "no projectileDamage: immune to projectiles");
                rig.CheckEqual(Immune(0, "MOD_IMPACT"), "int:1", "MOD_IMPACT reads projectileDamage");
                rig.CheckEqual(Immune(0, "MOD_PROJECTILE_SPLASH"), "int:1", "no projectileSplashDamage: immune to its splash");
                rig.CheckEqual(Immune(0, "MOD_BURNED"), "int:1", "MOD_BURNED reads the def's first switch (+8)");
                rig.CheckEqual(Immune(0, "MOD_UNKNOWN"), "int:0", "MOD_UNKNOWN is never immune");
                rig.CheckEqual(Immune(0, "MOD_EXPLOSIVE"), "int:0", "MOD_EXPLOSIVE is never immune");
                rig.CheckEqual(Immune(0, "MOD_GAS"), "int:0", "MOD_GAS is never immune");
                rig.CheckEqual(Immune(0, "MOD_MELEE"), "int:1", "melee is always immune");
                rig.CheckEqual(Immune(0, "MOD_FALLING"), "int:1", "falling is always immune");
                Switches(0, 0, 1, 0, 0, 0, 0);
                rig.CheckEqual(Immune(0, "MOD_RIFLE_BULLET"), "int:1", "armorPiercingDamage alone: an ordinary bullet is still stopped");
                rig.CheckEqual(Immune(2, "MOD_RIFLE_BULLET"), "int:0", "an armor piercing bullet (dflags 2) gets through");
                rig.CheckEqual(Immune(2, "MOD_GRENADE_SPLASH"), "int:0", "and an armor piercing grenade");
                rig.CheckEqual(Immune(2, "MOD_PROJECTILE"), "int:0", "and an armor piercing projectile");
                rig.CheckEqual(Immune(2, "MOD_PROJECTILE_SPLASH"), "int:1", "the projectile splash ignores armor piercing");
                Switches(1, 1, 0, 1, 1, 1, 0);
                rig.CheckEqual(Immune(0, "MOD_RIFLE_BULLET"), "int:0", "bulletDamage");
                rig.CheckEqual(Immune(0, "MOD_GRENADE"), "int:0", "grenadeDamage");
                rig.CheckEqual(Immune(0, "MOD_PROJECTILE"), "int:0", "projectileDamage");
                rig.CheckEqual(Immune(0, "MOD_PROJECTILE_SPLASH"), "int:0", "projectileSplashDamage");
                rig.CheckEqual(Immune(0, "MOD_BURNED"), "int:0", "the first switch set: burns");
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(def + VD.cameraMode, 2), (short)(4));
                rig.CheckEqual(Immune(0, "MOD_CRUSH"), "int:0", "MOD_CRUSH: only the word at def + 0x24 == 4 is not immune");
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(def + VD.cameraMode, 2), (short)(3));
                rig.CheckEqual(Immune(0, "MOD_CRUSH"), "int:1", "MOD_CRUSH: any other value is immune");
            }
            finally
            {
                for (int i = 0; i < 7; ++i)
                    z.W32(def + (uint)(VD.remoteControl + i * 4), (uint)(savedSwitches[i]));
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(def + VD.cameraMode, 2), (short)(savedCamera));
            }
        }
        finally
        {
            g.Scripts = saved;
            g.DamageHandlerHook = null;
            g.VehiclePendingTestHook = null;
            mem.I32(veh + VH.seats) = 0x3ff;
            mem.I32(veh + VH.seats + 4) = 0x3ff;
        }
    }
}
