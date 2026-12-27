using System.Reflection;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// hud suite "gun-game" (BlackOps2CSharpTests hud <install> <map> gun-game):
// 1) Unit checks for PlayerCmd_setOffhandPrimaryClass (t6mp 005f6550), the one
//    unported builtin called by maps/mp/gametypes/_wager.gsc.
// 2) Full end-to-end Gun Game (g_gametype=gun) match on the real retail scripts
//    (maps/mp/gametypes/gun.gsc + _wager.gsc + stand-in _globallogic.gsc) with
//    two clients: automatic spawn into tier 0, promotion through all 20 weapon
//    tiers, melee humiliation demotion, suicide demotion, and final-tier win
//    condition (onendgame / onwagerawards / intermission).
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("gun-game")]
    static void GunGameSuite(T6HudRig rig)
    {
        // --- 1. Unit checks: setoffhandprimaryclass (t6mp 005f6550) ---
        {
            rig.ConnectPlayer(0, 1);
            uint ent = T6GameMemory.Ent(0);
            uint client = rig.Game.mem.U32(ent + GE.client);
            rig.Check(client != 0, "connected slot 0 has a gclient_t");
            rig.Game.mem.I32(client + GL.playerState_s.offhandPrimary) = 99;

            // Test a slot-1 frag weapon (class 1), a slot-1 gear weapon (class 4), and a slot-2 weapon.
            string fragWeapon = "frag_grenade_mp", gearWeapon = "claymore_mp", secondaryWeapon = "concussion_grenade_mp";
            uint fragIdx = rig.Game.G_GetWeaponForFullName(fragWeapon);
            uint gearIdx = rig.Game.G_GetWeaponForFullName(gearWeapon);
            uint secIdx = rig.Game.G_GetWeaponForFullName(secondaryWeapon);
            rig.Check(fragIdx != 0, "frag_grenade_mp is registered");
            var playerArg = new T6HudRig.EntityArg(0);
            if (fragIdx != 0)
            {
                var res = rig.CallMethod(0x005f6550, playerArg, fragWeapon);
                rig.CheckEqual(res.Error, null, "setoffhandprimaryclass(frag) succeeds");
                rig.CheckEqual(res.Value, "string:frag", "setoffhandprimaryclass(frag) returns 'frag'");
                rig.CheckEqual(rig.Game.mem.I32(client + GL.playerState_s.offhandPrimary), 0, "setoffhandprimaryclass(frag) sets offhandPrimary=0");
            }
            if (gearIdx != 0 && rig.Game.WeaponDefs.Def(gearIdx).offhandSlot == 1 && rig.Game.WeaponDefs.Def(gearIdx).offhandClass == 4)
            {
                var res = rig.CallMethod(0x005f6550, playerArg, gearWeapon);
                rig.CheckEqual(res.Error, null, "setoffhandprimaryclass(gear) succeeds");
                rig.CheckEqual(res.Value, "string:gear", "setoffhandprimaryclass(gear) returns 'gear'");
                rig.CheckEqual(rig.Game.mem.I32(client + GL.playerState_s.offhandPrimary), 1, "setoffhandprimaryclass(gear) sets offhandPrimary=1");
            }
            if (secIdx != 0)
            {
                int before = rig.Game.mem.I32(client + GL.playerState_s.offhandPrimary);
                var res = rig.CallMethod(0x005f6550, playerArg, secondaryWeapon);
                rig.CheckEqual(res.Error, null, "setoffhandprimaryclass(slot2) does not error");
                rig.CheckEqual(res.Pushed, 0, "setoffhandprimaryclass(slot2) is a no-op");
                rig.CheckEqual(rig.Game.mem.I32(client + GL.playerState_s.offhandPrimary), before, "setoffhandprimaryclass(slot2) preserves offhandPrimary");
            }
        }

        // --- 2. End-to-end Gun Game match on real retail scripts ---
        string? standin = T6ListenServerHost.StandinRoot();
        rig.Check(standin != null, "the server script stand-in root is present");
        if (standin == null)
            return;

        var rigEnv = (T6ServerEnvironment)typeof(T6HudRig).GetField("env_", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rig)!;
        var env = (T6ServerEnvironment)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T6ServerEnvironment));
        foreach (PropertyInfo property in typeof(T6ServerEnvironment).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            if (property.CanWrite)
                property.SetValue(env, property.Name == nameof(T6ServerEnvironment.StandinRoot) ? standin : property.GetValue(rigEnv));

        string map = rig.Game.Database.LevelZone!.Name;
        rig.Game.ReleaseHostResources();
        rig.ClientEngine.Weapons.BG_ShutdownWeaponDefFiles();
        rig.SetModes(1 << 1, 0);

        var mapnameDvar = rigEnv.Dvars.Dvar_RegisterString("mapname"u8, ""u8, 0x44, "");
        string previousMap = Encoding.Latin1.GetString(Dvars.Dvar_GetString(mapnameDvar));
        rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, Encoding.Latin1.GetBytes(map));

        var gametypeDvar = rigEnv.Dvars.Dvar_FindVar("g_gametype"u8)!;
        string previousGametype = Encoding.Latin1.GetString(Dvars.Dvar_GetString(gametypeDvar));
        rigEnv.Dvars.Dvar_SetFromStringByNameFromSource("g_gametype"u8, "gun"u8, DvarSetSource.Internal);
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetGametype("gun"u8, true, false);
        // Deterministic standard weapon order (gunSelection = 0) and setbacks = 1.
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetUInt("gunSelection"u8.ToArray(), 0);
        LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetUInt("setbacks"u8.ToArray(), 1);

        var game = new T6ServerGame(env);
        bool booted = false;
        try
        {
            game.Scr_InitSystemBoot();
            game.SV_SpawnServer(map, preloaded: false, migrate: 0);
            booted = true;
            var transport = new LoopbackSnapshotTransport();
            game.Transport = transport;

            for (int slot = 0; slot < 2; ++slot)
            {
                string? refused = game.SV_DirectConnect(slot, $@"\name\GunPlayer{slot}\cg_predictItems\1", localAddress: slot == 0, testClient: false);
                rig.Check(refused == null, $"client {slot} connects ({refused})");
                game.SV_SendClientGameState(slot);
                game.SV_ClientEnterWorld(slot, new T6UserCmd { ServerTime = game.svs_time });
            }

            uint client0 = T6GameMemory.Client(0), client1 = T6GameMemory.Client(1);
            uint ent0 = T6GameMemory.Ent(0), ent1 = T6GameMemory.Ent(1);

            uint[] selectedWeapon = [0, 0];

            void PollWeaponSelect(int slot)
            {
                while (transport.TryReceive(slot, out var msg))
                {
                    // G_SelectWeapon sends "h <weaponId>" (0x68, t6mp 0067d510 -> SV_SendServerCommand).
                    if (msg is LoopbackSnapshotTransport.ServerCommand sc &&
                        sc.Text.StartsWith("h ", StringComparison.Ordinal) &&
                        int.TryParse(sc.Text.AsSpan(2), out int w))
                        selectedWeapon[slot] = unchecked((uint)w);
                }
            }

            void Step(int count)
            {
                for (int i = 0; i < count; ++i)
                {
                    PollWeaponSelect(0);
                    PollWeaponSelect(1);
                    int cmdTime = game.svs_time + 50;
                    game.SV_ClientThink(0, new T6UserCmd { ServerTime = cmdTime, WeaponData = selectedWeapon[0] });
                    game.SV_ClientThink(1, new T6UserCmd { ServerTime = cmdTime, WeaponData = selectedWeapon[1] });
                    game.SV_RunFrame();
                }
            }

            bool IsPlaying(uint c) => game.mem.I32(c + GC.sess_sessionState) == 0 && game.mem.I32(c + GL.playerState_s.stats) > 0;
            uint CurrentWeapon(uint c) => game.mem.U32(c + GL.playerState_s.weapon);
            string CurrentWeaponName(uint c) => T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, CurrentWeapon(c));
            int Score(uint c) => game.mem.I32(c + CsScore + GL.score_s.score);

            // Wait for prematch + automatic Gun Game spawn (no class menu needed).
            for (int i = 0; i < 60 && (!IsPlaying(client0) || !IsPlaying(client1)); ++i)
                Step(10);
            rig.Check(IsPlaying(client0), "player 0 spawned automatically in Gun Game");
            rig.Check(IsPlaying(client1), "player 1 spawned automatically in Gun Game");

            // Wait past the Gun Game prematch countdown until freezecontrols (pm_flags 0x800) clears.
            for (int i = 0; i < 400 && (game.mem.U32(client0 + GL.playerState_s.pm_flags) & 0x800u) != 0; ++i)
                Step(1);
            rig.Check((game.mem.U32(client0 + GL.playerState_s.pm_flags) & 0x800u) == 0, "prematch countdown completed and unfroze player 0");
            string[] expectedProgression =
            [
                "beretta93r_mp+tacknife",
                "kard_dw_mp",
                "judge_mp+steadyaim",
                "ksg_mp+fastads",
                "srm1216_mp+extclip",
                "insas_mp+grip",
                "evoskorpion_mp+steadyaim",
                "qcw05_mp+reflex",
                "hk416_mp+mms",
                "xm8_mp+holo",
                "saritch_mp+acog",
                "qbb95_mp+rangefinder",
                "mk48_mp+dualoptic",
                "svu_mp+ir",
                "dsr50_mp+vzoom",
                "ballista_mp+is",
                "smaw_mp",
                "usrpg_mp",
                "crossbow_mp",
                "knife_ballistic_mp",
            ];

            bool HasWeapon(uint c, string expected)
            {
                for (int i = 0; i < 15; ++i)
                {
                    uint w = game.mem.U32(c + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon));
                    if (w != 0 && T6BgWeaponsAttach.GetWeaponName(game.WeaponDefs, w) == expected)
                        return true;
                }
                return false;
            }

            void WaitForRespawn(uint c)
            {
                for (int i = 0; i < 40 && !IsPlaying(c); ++i)
                    Step(5);
            }

            rig.Check(HasWeapon(client0, expectedProgression[0]), $"tier 0 weapon is {expectedProgression[0]} (got '{CurrentWeaponName(client0)}')");

            float[] hitDir = [1f, 0f, 0f];
            float[] hitPoint = [0f, 0f, 50f];

            // Kill 1: Player 0 kills Player 1 with tier 0 weapon -> promotes to tier 1.
            uint w0 = game.G_GetWeaponForFullName(expectedProgression[0]);
            game.G_Damage(ent1, ent0, ent0, hitDir, hitPoint, 1000, 0, 1 /* MOD_PISTOL_BULLET */, w0, 0, 0, 0, 0, 0);
            for (int i = 0; i < 80 && HasWeapon(client0, expectedProgression[0]); ++i)
                Step(1);
            rig.Check(HasWeapon(client0, expectedProgression[1]), $"promotion to tier 1 gives {expectedProgression[1]} (got '{CurrentWeaponName(client0)}')");
            rig.Check(!HasWeapon(client0, expectedProgression[0]), $"promotion strips previous tier 0 weapon (current='{CurrentWeaponName(client0)}', selected={selectedWeapon[0]})");
            rig.Check(Score(client0) > 0, $"promotion awards Gun Game score (got {Score(client0)})");
            WaitForRespawn(client1);

            // Humiliation: Player 1 kills Player 0 with MOD_MELEE -> demotes Player 0 back to tier 0, Player 1 does not advance.
            game.G_Damage(ent0, ent1, ent1, hitDir, hitPoint, 1000, 0, 7 /* MOD_MELEE */, 0, 0, 0, 0, 0, 0);
            Step(10);
            WaitForRespawn(client0);
            rig.Check(HasWeapon(client0, expectedProgression[0]), $"melee humiliation demotes player 0 back to tier 0 (got '{CurrentWeaponName(client0)}')");
            rig.Check(HasWeapon(client1, expectedProgression[0]), $"melee kill does not promote player 1 (got '{CurrentWeaponName(client1)}')");

            // Suicide demotion: promote to tier 1, then suicide -> back to tier 0.
            game.G_Damage(ent1, ent0, ent0, hitDir, hitPoint, 1000, 0, 1 /* MOD_PISTOL_BULLET */, w0, 0, 0, 0, 0, 0);
            Step(30);
            rig.Check(HasWeapon(client0, expectedProgression[1]), "re-promoted to tier 1 before suicide check");
            WaitForRespawn(client1);
            game.G_Damage(ent0, ent0, ent0, hitDir, hitPoint, 1000, 0, 13 /* MOD_SUICIDE */, 0, 0, 0, 0, 0, 0);
            Step(10);
            WaitForRespawn(client0);
            rig.Check(HasWeapon(client0, expectedProgression[0]), $"suicide demotes player 0 back to tier 0 (got '{CurrentWeaponName(client0)}')");

            // Full 20-tier progression from tier 0 through tier 19 (knife_ballistic_mp) to match victory.
            for (int tier = 0; tier < expectedProgression.Length; ++tier)
            {
                string tierWeaponName = expectedProgression[tier];
                rig.Check(HasWeapon(client0, tierWeaponName), $"tier {tier}: player 0 holds {tierWeaponName}");
                uint tierWeapon = game.G_GetWeaponForFullName(tierWeaponName);
                rig.Check(tierWeapon != 0, $"tier {tier}: weapon '{tierWeaponName}' resolves in registry");
                WaitForRespawn(client1);
                game.G_Damage(ent1, ent0, ent0, hitDir, hitPoint, 1000, 0, 1 /* MOD_PISTOL_BULLET */, tierWeapon, 0, 0, 0, 0, 0);
                Step(30);
            }

            // After tier 19 kill, match should end (intermission / gameOver).
            for (int i = 0; i < 60 && game.mem.I32(client0 + GL.playerState_s.pm_type) != 6; ++i)
                Step(10);
            rig.CheckEqual(game.mem.I32(client0 + GL.playerState_s.pm_type), 6, "final tier kill ends the Gun Game match (intermission pm_type=6)");
        }
        finally
        {
            rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, Encoding.Latin1.GetBytes(previousMap));
            rigEnv.Dvars.Dvar_SetFromStringByNameFromSource("g_gametype"u8, Encoding.Latin1.GetBytes(previousGametype), DvarSetSource.Internal);
            LuiCodEngine.Current.GametypeSettings.Com_GametypeSettings_SetGametype(Encoding.Latin1.GetBytes(previousGametype), true, false);
            try { if (booted) game.G_ShutdownGame(complete: true); }
            finally { game.ReleaseHostResources(); }
        }
    }
}
