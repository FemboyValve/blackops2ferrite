using System.Reflection;

namespace T6.Game;

// ============================================================================
// hud suite "killstreak-grant-diagnostic" (BlackOps2CSharpTests hud <install> <map> killstreak-grant-diagnostic): the
// NOT RETAIL streak grant (GKillstreakGrantDiagnostic.cs) on a server that runs the real gametype scripts: a client
// connects, answers the team and class menus, is spawned by the script, and is given the sentry gun through the
// command entry the listen server dispatches to. Needs the script stand-in root (the retail zones have no
// maps/mp/gametypes/_globallogic); without one the suite fails with that reason.
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("killstreak-grant-diagnostic")]
    static void KillstreakGrantDiagnosticSuite(T6HudRig rig)
    {
        string? standin = T6ListenServerHost.StandinRoot();
        rig.Check(standin != null, "the server script stand-in root is present (the gametype scripts cannot run without it)");
        if (standin == null)
            return;
        // The rig's environment (zone database, dvars, tables) with the stand-in root: a second server game, booted as the
        // listen server host boots one.
        var rigEnv = (T6ServerEnvironment)typeof(T6HudRig).GetField("env_", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(rig)!;
        var env = (T6ServerEnvironment)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T6ServerEnvironment));
        foreach (PropertyInfo property in typeof(T6ServerEnvironment).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            if (property.CanWrite)
                property.SetValue(env, property.Name == nameof(T6ServerEnvironment.StandinRoot) ? standin : property.GetValue(rigEnv));
        string map = rig.Game.Database.LevelZone!.Name;
        string? previous = Environment.GetEnvironmentVariable(KillstreakGrantSwitch);
        // One server game at a time: the script memory and the game memory live at fixed addresses of the zone address
        // space. The rig's own (scriptless) game is released; the runner builds a new one for the next suite.
        rig.Game.ReleaseHostResources();
        // The session the `map` console command starts (Com_SessionMode_SetMode(1, true), LuiCodHost.MapLoad.cs).
        rig.SetModes(1 << 1, 0);
        // ... and its mapname (the level script and the teamset scripts are named after it).
        var mapnameDvar = rigEnv.Dvars.Dvar_RegisterString("mapname"u8, ""u8, 0x44, "");
        string previousMap = System.Text.Encoding.Latin1.GetString(T6.Content.LuiCod.Dvars.Dvar_GetString(mapnameDvar));
        rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, System.Text.Encoding.Latin1.GetBytes(map));
        var game = new T6ServerGame(env);
        bool booted = false;
        try
        {
            game.Scr_InitSystemBoot();
            game.SV_SpawnServer(map, preloaded: false, migrate: 0);
            booted = true;
            game.Transport = new LoopbackSnapshotTransport();
            const int Slot = 0;
            string? refused = game.SV_DirectConnect(Slot, @"\name\Tester\cg_predictItems\1", localAddress: true, testClient: false);
            rig.Check(refused == null, $"the client connects ({refused})");
            game.SV_SendClientGameState(Slot);
            game.SV_ClientEnterWorld(Slot, new T6UserCmd { ServerTime = game.svs_time });
            uint client = T6GameMemory.Client(Slot);
            int frame = 0;
            void Frames(int count)
            {
                for (int i = 0; i < count; ++i, ++frame)
                {
                    if (frame == 5) game.SendMenuResponse(Slot, "team_marinesopfor", "autoassign");
                    if (frame == 10) game.SendMenuResponse(Slot, "changeclass", "class_smg");
                    game.SV_ClientThink(Slot, new T6UserCmd { ServerTime = game.svs_time + 50 });
                    game.SV_RunFrame();
                }
            }
            for (int i = 0; i < 40 && game.mem.I32(client + GC.sess_sessionState) != 0; ++i)
                Frames(10);
            rig.CheckEqual(game.mem.I32(client + GC.sess_sessionState), 0, "the gametype script spawned the player");
            Frames(20);

            uint sentry = game.G_GetWeaponForFullName("autoturret_mp");
            rig.Check(sentry != 0, "autoturret_mp is a weapon (the sentry gun's killstreak weapon)");
            bool Has(uint weapon)
            {
                for (int i = 0; i < 15; ++i)
                    if (game.mem.U32(client + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon)) == weapon)
                        return true;
                return false;
            }
            int Held()
            {
                int n = 0;
                for (int i = 0; i < 15; ++i)
                    if (game.mem.U32(client + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon)) != 0)
                        ++n;
                return n;
            }
            rig.Check(!Has(sentry), "the spawned player has no sentry gun");
            int before = Held();

            // The switch is off: the command is not the diagnostic's, and the game's ClientCommand ignores it.
            Environment.SetEnvironmentVariable(KillstreakGrantSwitch, null);
            string[] grant = [KillstreakGrantCommand, "autoturret_mp"];
            rig.Check(!game.KillstreakGrantClientCommand(Slot, grant), "without the switch the command is not consumed");
            game.ClientCommand(Slot, grant);
            Frames(2);
            rig.Check(!Has(sentry) && Held() == before, "and the retail command set does nothing with it");

            Environment.SetEnvironmentVariable(KillstreakGrantSwitch, "1");
            rig.Check(!game.KillstreakGrantClientCommand(Slot, ["mr", "0", "0", "x"]), "with the switch, other commands are not consumed");
            rig.Check(game.KillstreakGrantClientCommand(Slot, [KillstreakGrantCommand]) && !Has(sentry), "a malformed grant is consumed and gives nothing");
            rig.Check(game.KillstreakGrantClientCommand(Slot, [KillstreakGrantCommand, "no_such_streak_mp"]), "an unknown streak runs the script");
            Frames(2);
            rig.Check(Held() == before, "which gives nothing (level.killstreaks has no such type)");
            rig.Check(game.GiveKillstreakDiagnostic(5, "autoturret_mp", null) != null, "a slot without a connected client is refused");

            rig.Check(game.KillstreakGrantClientCommand(Slot, grant), "with the switch the grant is consumed");
            rig.Check(Has(sentry), "givekillstreak gave the player the sentry gun's weapon (givekillstreakweapon -> giveweapon)");
            Frames(5);
            rig.Check(Has(sentry) && game.mem.I32(client + GC.sess_sessionState) == 0, "the player keeps it and plays on");
            // The earn form: two arguments.
            uint guardian = game.G_GetWeaponForFullName("microwaveturret_mp");
            rig.Check(guardian != 0 && !Has(guardian), "microwaveturret_mp is a weapon the player does not have");
            rig.Check(game.KillstreakGrantClientCommand(Slot, [KillstreakGrantCommand, "microwaveturret_mp", "3"]) && Has(guardian),
                "the two-argument form (killstreaktype, streak) gives the streak too");
        }
        finally
        {
            Environment.SetEnvironmentVariable(KillstreakGrantSwitch, previous);
            rigEnv.Dvars.Dvar_SetStringFromSource(mapnameDvar, System.Text.Encoding.Latin1.GetBytes(previousMap));
            try { if (booted) game.G_ShutdownGame(complete: true); }
            finally { game.ReleaseHostResources(); }
        }
    }
}
