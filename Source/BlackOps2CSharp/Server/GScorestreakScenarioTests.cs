using System.Numerics;
using System.Reflection;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// hud suite "scorestreak-scenarios" (BlackOps2CSharpTests hud <install> mp_raid scorestreak-scenarios):
// end-to-end headless verification of the Black Ops II scorestreaks whose builtins are registered, on a
// real scripted mp_raid server (stand-in _globallogic.gsc). Grants and activates UAV (radar_mp),
// Counter-UAV (counteruav_mp), Orbital VSAT (radardirection_mp), Sentry Gun (autoturret_mp), Guardian
// (microwaveturret_mp), Stealth Chopper (helicopter_comlink_mp), Escort Drone (helicopter_guard_mp),
// Death Machine (minigun_mp), War Machine (m32_mp), and EMP Systems (emp_mp), verifying their live
// server state (spawned planes, satellite, turrets, helicopters, held-weapon ammo, and enemy EMP jam)
// with zero traps.
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("scorestreak-scenarios")]
    static void ScorestreakScenariosSuite(T6HudRig rig)
    {
        string? standin = T6ListenServerHost.StandinRoot();
        rig.Check(standin != null, "the server script stand-in root is present (the gametype scripts cannot run without it)");
        if (standin == null)
            return;

        var rigEnv = (T6ServerEnvironment)typeof(T6HudRig).GetField("env_", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rig)!;
        var env = (T6ServerEnvironment)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T6ServerEnvironment));
        foreach (PropertyInfo property in typeof(T6ServerEnvironment).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            if (property.CanWrite)
                property.SetValue(env, property.Name == nameof(T6ServerEnvironment.StandinRoot) ? standin : property.GetValue(rigEnv));

        string map = rig.Game.Database.LevelZone!.Name;
        string? previous = Environment.GetEnvironmentVariable(KillstreakGrantSwitch);
        rig.Game.ReleaseHostResources();
        rig.SetModes(1 << 1, 0);

        var mapnameDvar = rigEnv.Dvars.Dvar_RegisterString("mapname"u8, ""u8, 0x44, "");
        string previousMap = System.Text.Encoding.Latin1.GetString(T6.Content.LuiCod.Dvars.Dvar_GetString(mapnameDvar));
        rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, System.Text.Encoding.Latin1.GetBytes(map));

        var game = new T6ServerGame(env);
        bool booted = false;
        try
        {
            Environment.SetEnvironmentVariable(KillstreakGrantSwitch, "1");
            game.Scr_InitSystemBoot();
            game.SV_SpawnServer(map, preloaded: false, migrate: 0);
            booted = true;
            game.Transport = new LoopbackSnapshotTransport();

            const int Slot = 0, EnemySlot = 1;
            string? refused0 = game.SV_DirectConnect(Slot, @"\name\Tester\cg_predictItems\1", localAddress: true, testClient: false);
            rig.Check(refused0 == null, $"player 0 connects ({refused0})");
            game.SV_SendClientGameState(Slot);
            game.SV_ClientEnterWorld(Slot, new T6UserCmd { ServerTime = game.svs_time });

            string? refused1 = game.SV_DirectConnect(EnemySlot, @"\name\Enemy\cg_predictItems\1", localAddress: true, testClient: true);
            rig.Check(refused1 == null, $"enemy client 1 connects ({refused1})");
            game.SV_SendClientGameState(EnemySlot);
            game.SV_ClientEnterWorld(EnemySlot, new T6UserCmd { ServerTime = game.svs_time });

            uint client0 = T6GameMemory.Client(Slot);
            uint client1 = T6GameMemory.Client(EnemySlot);
            uint ent0 = T6GameMemory.Ent(Slot);
            int frame = 0;
            int yaw0 = 0;

            void StepFrames(int count, uint? weaponOverride = null, uint buttons0 = 0, uint buttons1 = 0,
                sbyte locX = 0, sbyte locY = 0, byte locYaw = 0)
            {
                for (int i = 0; i < count; ++i, ++frame)
                {
                    if (frame == 5)
                    {
                        game.SendMenuResponse(Slot, "team_marinesopfor", "autoassign");
                        game.SendMenuResponse(EnemySlot, "team_marinesopfor", "autoassign");
                    }
                    if (frame == 10)
                    {
                        game.SendMenuResponse(Slot, "changeclass", "class_smg");
                        game.SendMenuResponse(EnemySlot, "changeclass", "class_smg");
                    }
                    uint w0 = weaponOverride ?? game.mem.U32(client0 + GL.playerState_s.weapon);
                    uint w1 = game.mem.U32(client1 + GL.playerState_s.weapon);
                    game.SV_ClientThink(Slot, new T6UserCmd
                    {
                        ServerTime = game.svs_time + 50,
                        WeaponData = w0,
                        ButtonBits0 = buttons0,
                        ButtonBits1 = buttons1,
                        AnglesYaw = yaw0,
                        SelectedLocationX = locX,
                        SelectedLocationY = locY,
                        SelectedYaw = locYaw,
                    });
                    game.SV_ClientThink(EnemySlot, new T6UserCmd
                    {
                        ServerTime = game.svs_time + 50,
                        WeaponData = w1,
                    });
                    game.SV_RunFrame();
                }
            }

            // Wait for both clients to spawn and for prematch weapon-freeze (if any) to clear.
            for (int i = 0; i < 40 && (game.mem.I32(client0 + GC.sess_sessionState) != 0 || game.mem.I32(client1 + GC.sess_sessionState) != 0); ++i)
                StepFrames(10);
            rig.CheckEqual(game.mem.I32(client0 + GC.sess_sessionState), 0, "player 0 spawned");
            rig.CheckEqual(game.mem.I32(client1 + GC.sess_sessionState), 0, "enemy client 1 spawned");

            for (int i = 0; i < 60 && (game.mem.U32(client0 + GL.playerState_s.pm_flags) & (T6PmFlags.WeaponFrozen | 0x800u)) != 0; ++i)
                StepFrames(10);
            StepFrames(10);

            int team0 = game.mem.I32(client0 + GC.sess_cs + GL.clientState_s.team);
            int team1 = game.mem.I32(client1 + GC.sess_cs + GL.clientState_s.team);
            rig.Check(team0 != 0 && team1 != 0 && team0 != team1, $"players joined opposing teams ({team0} vs {team1})");

            uint primaryWeapon = game.mem.U32(client0 + GL.playerState_s.weapon);
            if (primaryWeapon == 0)
            {
                for (int i = 0; i < 15; ++i)
                {
                    uint w = game.mem.U32(client0 + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon));
                    if (w != 0 && game.WeaponDefs.Def(w).inventoryType == 0)
                    {
                        primaryWeapon = w;
                        break;
                    }
                }
                if (primaryWeapon != 0)
                    for (int i = 0; i < 30 && game.mem.U32(client0 + GL.playerState_s.weapon) != primaryWeapon; ++i)
                        StepFrames(1, weaponOverride: primaryWeapon);
            }
            rig.Check(primaryWeapon != 0, "player 0 holds a starting primary weapon");

            // ---- Server-state query helpers ----
            int CountOwnedPlanes()
            {
                ushort expectedFaction = (ushort)((Slot << 4) | team0);
                ushort scriptModel = game.scr_const["script_model"];
                int count = 0;
                for (int i = 0; i < T6GameMemory.MAX_GENTITIES; ++i)
                {
                    uint e = T6GameMemory.Ent(i);
                    if (game.mem.U8(e + GE.r_inuse) == 0)
                        continue;
                    if (game.mem.U16(e + GE.classname) == scriptModel &&
                        game.mem.U16(e + GE.s_lerp + GL.LerpEntityState.faction) == expectedFaction)
                        ++count;
                }
                return count;
            }

            int CountTargetname(string name)
            {
                int count = 0;
                for (int i = 0; i < T6GameMemory.MAX_GENTITIES; ++i)
                {
                    uint e = T6GameMemory.Ent(i);
                    if (game.mem.U8(e + GE.r_inuse) == 0)
                        continue;
                    ushort tn = game.mem.U16(e + GE.targetname);
                    if (tn != 0 && string.Equals(game.ScriptStringForFormat(tn), name, StringComparison.OrdinalIgnoreCase))
                        ++count;
                }
                return count;
            }

            int CountActiveTurrets()
            {
                int count = 0;
                for (int i = 0; i < T6GameMemory.MAX_GENTITIES; ++i)
                {
                    uint e = T6GameMemory.Ent(i);
                    if (game.mem.U8(e + GE.r_inuse) != 0 &&
                        game.mem.I16(e + GE.s_eType) == ET_TURRET &&
                        game.mem.U32(e + (uint)GL.gentity_t.pTurretInfo) != 0)
                        ++count;
                }
                return count;
            }

            // Grants a scorestreak and selects its inventory weapon while holding ScriptButtons.Inventory
            // (word 1 bit 10, 0x400) through the drop-to-raise transition so _killstreaks::killstreakwaiter
            // observes inventorybuttonpressed() == 1 on the weapon_change frame.
            uint GrantAndActivate(string streakType)
            {
                rig.Check(game.KillstreakGrantClientCommand(Slot, [KillstreakGrantCommand, streakType]),
                    $"grant {streakType} consumed");
                StepFrames(2, weaponOverride: primaryWeapon);
                uint invWeapon = game.mem.U32(client0 + GL.playerState_s.inventoryWeapon);
                rig.Check(invWeapon != 0, $"{streakType}: setinventoryweapon populated ps.inventoryWeapon");
                for (int i = 0; i < 30 && game.mem.U32(client0 + GL.playerState_s.weapon) != invWeapon; ++i)
                    StepFrames(1, weaponOverride: invWeapon, buttons1: ScriptButtons.Inventory);
                // Keep inventory button pressed across the weapon_change notify + waittillframeend tick.
                StepFrames(3, weaponOverride: invWeapon, buttons1: ScriptButtons.Inventory);
                return invWeapon;
            }

            void ReturnToPrimary()
            {
                for (int i = 0; i < 120 && ((game.mem.U32(client0 + GL.playerState_s.weapFlags) & 0x80u) != 0 || game.mem.U32(client0 + GL.playerState_s.weapon) != primaryWeapon); ++i)
                    StepFrames(1, weaponOverride: primaryWeapon);
                StepFrames(5, weaponOverride: primaryWeapon);
            }

            // ---- 1. UAV (radar_mp) ----
            int planesBeforeUav = CountOwnedPlanes();
            GrantAndActivate("radar_mp");
            StepFrames(10, weaponOverride: primaryWeapon);
            rig.Check(game.mem.I32(T6GameMemory.Level(GL.level_locals_t.teamHasSpyplane + team0 * 4)) != 0,
                "UAV: level.teamHasSpyplane[team] set");
            rig.Check(game.mem.I32(client0 + GL.playerState_s.spyplaneTypeEnabled) != 0,
                "UAV: ps.spyplaneTypeEnabled replicated to player");
            rig.Check(CountOwnedPlanes() > planesBeforeUav, "UAV: spawnplane created a spyplane entity");
            ReturnToPrimary();

            // ---- 2. Counter-UAV (counteruav_mp) ----
            int planesBeforeCuav = CountOwnedPlanes();
            GrantAndActivate("counteruav_mp");
            StepFrames(10, weaponOverride: primaryWeapon);
            rig.Check(CountOwnedPlanes() > planesBeforeCuav, "Counter-UAV: spawnplane created a counter-UAV plane entity");
            ReturnToPrimary();

            // ---- 3. Orbital VSAT (radardirection_mp) ----
            int satBefore = CountTargetname("satellite");
            GrantAndActivate("radardirection_mp");
            StepFrames(10, weaponOverride: primaryWeapon);
            rig.Check(game.mem.I32(T6GameMemory.Level(GL.level_locals_t.teamHasSatellite + team0 * 4)) != 0,
                "Orbital VSAT: level.teamHasSatellite[team] set");
            rig.Check(game.mem.I32(client0 + GL.playerState_s.satelliteTypeEnabled) != 0,
                "Orbital VSAT: ps.satelliteTypeEnabled replicated to player");
            rig.Check(CountTargetname("satellite") > satBefore, "Orbital VSAT: satellite entity spawned");
            ReturnToPrimary();

            // ---- 4. Stealth Chopper (helicopter_comlink_mp) ----
            int vehiclesBeforeChopper = game.G_GetNumVehicles();
            uint chopperWeapon = GrantAndActivate("helicopter_comlink_mp");
            for (int i = 0; i < 20 && game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo) == 0; ++i)
                StepFrames(1, weaponOverride: chopperWeapon);
            rig.Check(game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo) != 0,
                "Stealth Chopper: location selector opened");
            StepFrames(2, weaponOverride: chopperWeapon, buttons0: 1u << ButtonConfirmLocation);
            StepFrames(25, weaponOverride: primaryWeapon);
            rig.CheckEqual(game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo), 0,
                "Stealth Chopper: location selector closed after confirm");
            rig.Check(game.G_GetNumVehicles() > vehiclesBeforeChopper,
                "Stealth Chopper: spawned active helicopter vehicle");
            ReturnToPrimary();

            // ---- 4b. Lightning Strike (planemortar_mp) ----
            int planesBeforeLightning = CountOwnedPlanes();
            uint mortarWeapon = GrantAndActivate("planemortar_mp");
            for (int i = 0; i < 20 && game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo) == 0; ++i)
                StepFrames(1, weaponOverride: mortarWeapon);
            rig.Check(game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo) != 0,
                "Lightning Strike: location selector opened");
            rig.CheckEqual(game.mem.I32(client0 + GL.playerState_s.locationSelectionType), 3,
                "Lightning Strike: locationSelectionType is mortar (3)");
            (sbyte X, sbyte Y)[] mortarTargets = [(-40, -20), (0, 0), (40, 20)];
            for (int click = 0; click < mortarTargets.Length; ++click)
            {
                StepFrames(1, weaponOverride: mortarWeapon, buttons0: 1u << ButtonConfirmLocation,
                    locX: mortarTargets[click].X, locY: mortarTargets[click].Y);
                StepFrames(2, weaponOverride: mortarWeapon);
            }
            for (int i = 0; i < 30 && game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo) != 0; ++i)
                StepFrames(1, weaponOverride: primaryWeapon);
            rig.CheckEqual(game.mem.I32(client0 + GL.playerState_s.locationSelectionInfo), 0,
                "Lightning Strike: location selector closed after 3 confirmed clicks");
            StepFrames(30, weaponOverride: primaryWeapon);
            rig.Check(CountOwnedPlanes() > planesBeforeLightning,
                "Lightning Strike: spawned strike plane entities after 3 mortar targets");
            ReturnToPrimary();

            // ---- 5. Escort Drone (helicopter_guard_mp) ----
            int vehiclesBeforeGuard = game.G_GetNumVehicles();
            GrantAndActivate("helicopter_guard_mp");
            StepFrames(25, weaponOverride: primaryWeapon);
            rig.Check(game.G_GetNumVehicles() > vehiclesBeforeGuard,
                "Escort Drone: spawned active helicopter_guard vehicle");
            ReturnToPrimary();

            // ---- 6. Death Machine (minigun_mp) ----
            uint minigunWeapon = GrantAndActivate("minigun_mp");
            StepFrames(10, weaponOverride: minigunWeapon);
            var psMinigun = game.LoadPlayerState(ent0);
            rig.CheckEqual(psMinigun.WeaponData, minigunWeapon, "Death Machine: player holds minigun_mp");
            rig.Check(T6BgWeaponsAmmo.GetAmmoInClip(game.WeaponDefs, psMinigun, minigunWeapon) > 0,
                "Death Machine: minigun_mp has loaded clip ammo");
            StepFrames(8, weaponOverride: minigunWeapon, buttons0: ScriptButtons.Attack);
            ReturnToPrimary();

            // ---- 7. War Machine (m32_mp) ----
            uint m32Weapon = GrantAndActivate("m32_mp");
            StepFrames(10, weaponOverride: m32Weapon);
            var psM32 = game.LoadPlayerState(ent0);
            rig.CheckEqual(psM32.WeaponData, m32Weapon, "War Machine: player holds m32_mp");
            rig.Check(T6BgWeaponsAmmo.GetAmmoInClip(game.WeaponDefs, psM32, m32Weapon) > 0,
                "War Machine: m32_mp has loaded clip ammo");
            StepFrames(6, weaponOverride: m32Weapon, buttons0: ScriptButtons.Attack);
            ReturnToPrimary();

            // ---- 8. EMP Systems (emp_mp) ----
            const uint EmpJammedFlag = 1u << 6; // GPlayerBuiltins.cs: ps.otherFlags bit 6
            rig.Check((game.mem.U32(client1 + GL.playerState_s.otherFlags) & EmpJammedFlag) == 0,
                "EMP: enemy client 1 is not jammed before activation");
            GrantAndActivate("emp_mp");
            StepFrames(15, weaponOverride: primaryWeapon);
            rig.Check((game.mem.U32(client1 + GL.playerState_s.otherFlags) & EmpJammedFlag) != 0,
                "EMP: enemy client 1 has ps.otherFlags EMP-jammed bit set");
            rig.Check((game.mem.U32(client0 + GL.playerState_s.otherFlags) & EmpJammedFlag) == 0,
                "EMP: friendly player 0 is not EMP-jammed");
            ReturnToPrimary();

            // ---- 9. Sentry Gun (autoturret_mp) on player 0 ----
            int turretsBeforeSentry = CountActiveTurrets();
            uint sentryWeapon = GrantAndActivate("autoturret_mp");
            for (int attempt = 0; attempt < 8 && CountActiveTurrets() == turretsBeforeSentry; ++attempt)
            {
                StepFrames(4, weaponOverride: sentryWeapon, buttons0: ScriptButtons.Attack);
                StepFrames(6, weaponOverride: sentryWeapon);
                yaw0 += 0x2000;
            }
            rig.Check(CountActiveTurrets() > turretsBeforeSentry, "Sentry Gun: placed active ET_TURRET entity");
            ReturnToPrimary();

            // ---- 10. Guardian (microwaveturret_mp) on enemy client 1 (unobstructed spawn, independent carry slot) ----
            // Clear EMP jam on client 1 so client 1 can activate their own Guardian.
            game.mem.U32(client1 + GL.playerState_s.otherFlags) &= ~EmpJammedFlag;
            int turretsBeforeGuardian = CountActiveTurrets();
            rig.Check(game.KillstreakGrantClientCommand(EnemySlot, [KillstreakGrantCommand, "microwaveturret_mp"]),
                "grant microwaveturret_mp on client 1 consumed");
            StepFrames(2, weaponOverride: primaryWeapon);
            uint guardianWeapon = game.mem.U32(client1 + GL.playerState_s.inventoryWeapon);
            rig.Check(guardianWeapon != 0, "microwaveturret_mp: setinventoryweapon populated client 1 ps.inventoryWeapon");
            int yaw1 = 0;
            for (int i = 0; i < 30 && game.mem.U32(client1 + GL.playerState_s.weapon) != guardianWeapon; ++i)
            {
                game.SV_ClientThink(Slot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = primaryWeapon });
                game.SV_ClientThink(EnemySlot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = guardianWeapon, ButtonBits1 = ScriptButtons.Inventory, AnglesYaw = yaw1 });
                game.SV_RunFrame();
            }
            for (int attempt = 0; attempt < 8 && CountActiveTurrets() == turretsBeforeGuardian; ++attempt)
            {
                for (int f = 0; f < 4; ++f)
                {
                    game.SV_ClientThink(Slot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = primaryWeapon });
                    game.SV_ClientThink(EnemySlot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = guardianWeapon, ButtonBits0 = ScriptButtons.Attack, AnglesYaw = yaw1 });
                    game.SV_RunFrame();
                }
                for (int f = 0; f < 6; ++f)
                {
                    game.SV_ClientThink(Slot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = primaryWeapon });
                    game.SV_ClientThink(EnemySlot, new T6UserCmd { ServerTime = game.svs_time + 50, WeaponData = guardianWeapon, AnglesYaw = yaw1 });
                    game.SV_RunFrame();
                }
                yaw1 += 0x2000;
            }
            rig.Check(CountActiveTurrets() > turretsBeforeGuardian, "Guardian: placed active ET_TURRET entity");

            // ---- 11. Client location-selector unit checks ----
            VerifyLocationSelectorClientChecks(rig);
        }
        finally
        {
            Environment.SetEnvironmentVariable(KillstreakGrantSwitch, previous);
            rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, System.Text.Encoding.Latin1.GetBytes(previousMap));
            try { if (booted) game.G_ShutdownGame(complete: true); }
            finally { game.ReleaseHostResources(); }
        }
    }

    static void VerifyLocationSelectorClientChecks(T6HudRig rig)
    {
        var host = (LuiCodHost)typeof(T6HudRig).GetField("host_", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rig)!;
        var engine = rig.ClientEngine;
        var priorCg = engine.cgArray;
        uint priorCatchers = engine.keyCatchers;
        int priorLocState = engine.locSelInputState;
        int priorMigration = engine.clientMigrationState;
        int priorMouseBind = engine.keyBindings[200, 0];
        int priorActionBind = engine.keyBindings[0x34, 0];
        using var scope = host.Enter();
        try
        {
            var cg = new LuiCodCgame();
            engine.cgArray = cg;

            // 1. CG_IsSelectingLocation_desc: no trap when locationSelectionInfo != 0; respects clientMigrationState.
            cg.predictedPlayerState.locationSelectionInfo = 0;
            engine.clientMigrationState = 0;
            rig.Check(!LuiCod.CG_IsSelectingLocation_desc(cg, cg.predictedPlayerState),
                "CG_IsSelectingLocation_desc returns false when locationSelectionInfo == 0");
            cg.predictedPlayerState.locationSelectionInfo = 0x51;
            rig.Check(LuiCod.CG_IsSelectingLocation_desc(cg, cg.predictedPlayerState),
                "CG_IsSelectingLocation_desc returns true when locationSelectionInfo != 0 and not migrating");
            engine.clientMigrationState = 1;
            rig.Check(!LuiCod.CG_IsSelectingLocation_desc(cg, cg.predictedPlayerState),
                "CG_IsSelectingLocation_desc returns false while migrating");
            engine.clientMigrationState = 0;

            // 2. CL_KeyEvent catcher 4 state machine (CONFIRM / YAW / CANCEL).
            engine.keyCatchers = 4u;
            engine.keyBindings[200, 0] = 1;    // BIND_ATTACK1
            engine.keyBindings[0x34, 0] = 0x17; // BIND_ACTIONSLOT41
            cg.predictedPlayerState.locationSelectionType = 3; // mortar
            rig.Check(host.KeyEvent(200, true), "CL_KeyEvent swallows attack keydown under catcher 4");
            rig.CheckEqual(host.LocationSelectionInputState, 1, "mortar attack down sets CONFIRM (1)");
            rig.CheckEqual(host.TakeLocationSelectionInput(), 1, "TakeLocationSelectionInput consumes CONFIRM");
            rig.CheckEqual(host.LocationSelectionInputState, 0, "CONFIRM state cleared after consume");
            host.KeyEvent(200, false);

            cg.predictedPlayerState.locationSelectionType = 2; // directional yaw
            rig.Check(host.KeyEvent(200, true), "CL_KeyEvent swallows directional attack keydown");
            rig.CheckEqual(host.LocationSelectionInputState, 2, "directional attack down sets YAW (2)");
            host.KeyEvent(200, false);
            rig.CheckEqual(host.LocationSelectionInputState, 1, "directional attack release transitions YAW -> CONFIRM (1)");
            rig.CheckEqual(host.TakeLocationSelectionInput(), 1, "TakeLocationSelectionInput consumes YAW-confirmed state");

            rig.Check(host.KeyEvent(0x1b, true), "CL_KeyEvent swallows ESC under catcher 4");
            rig.CheckEqual(host.LocationSelectionInputState, 3, "ESC sets CANCEL (3)");
            rig.CheckEqual(host.TakeLocationSelectionInput(), 3, "TakeLocationSelectionInput consumes CANCEL");

            rig.Check(host.KeyEvent(0x34, true), "CL_KeyEvent swallows BIND_ACTIONSLOT41 under catcher 4");
            rig.CheckEqual(host.LocationSelectionInputState, 3, "BIND_ACTIONSLOT41 sets CANCEL (3)");
            _ = host.TakeLocationSelectionInput();

            // 3. T6UserCmdBuilder location packing: freezes view/move, moves cursor, packs coords and confirm/cancel bits.
            cg.ResetLocationSelection();
            cg.predictedPlayerState.locationSelectionType = 3;
            var builder = new T6UserCmdBuilder();
            builder.SetViewAngles(12f, 45f);
            builder.LocationSelectionStage = (in T6InputSample sample, T6UserCmd c) =>
                T6ClientConnection.ApplyLocationSelection(engine, sample, c, 0.05);

            engine.locSelInputState = 1; // CONFIRM
            var moveInput = new T6InputSample(
                MoveForward: 1f, MoveRight: 1f, LookPitchDown: 18f, LookYawLeft: -36f,
                Sprint: false, JumpPressed: false, JumpHeld: false, StanceHeld: false,
                StancePressed: false, StanceReleased: false, TogglePronePressed: false);
            T6UserCmd cmd = builder.Build(moveInput, 1000, sprinting: false);
            rig.CheckEqual((int)cmd.Forwardmove, 0, "location selector freezes Forwardmove");
            rig.CheckEqual((int)cmd.Rightmove, 0, "location selector freezes Rightmove");
            rig.Check(MathF.Abs(builder.ViewPitch - 12f) < 1e-4f && MathF.Abs(builder.ViewYaw - 45f) < 1e-4f,
                "location selector freezes ViewPitch and ViewYaw");
            rig.Check((cmd.ButtonBits0 & 0x8000u) != 0, "location selector emits 0x8000 confirm bit");
            rig.Check(cg.selectedLocation[0] > 0.5f && cg.selectedLocation[1] > 0.5f,
                "location selector moved cursor right/down from mouse+WASD");
            rig.Check(cmd.SelectedLocationX > 0 && cmd.SelectedLocationY > 0,
                "location selector packed positive SelectedLocationX/Y");
            rig.Check(cg.selectedLocations[0] == new Vector2(cg.selectedLocation[0], cg.selectedLocation[1]),
                "mortar confirm recorded marker in cg.selectedLocations[0]");

            engine.locSelInputState = 3; // CANCEL
            T6UserCmd cancelCmd = builder.Build(default, 1050, sprinting: false);
            rig.Check((cancelCmd.ButtonBits0 & 0x4000u) != 0, "location selector emits 0x4000 cancel bit");
        }
        finally
        {
            engine.cgArray = priorCg;
            engine.keyCatchers = priorCatchers;
            engine.locSelInputState = priorLocState;
            engine.clientMigrationState = priorMigration;
            engine.keyBindings[200, 0] = priorMouseBind;
            engine.keyBindings[0x34, 0] = priorActionBind;
        }
    }
}
