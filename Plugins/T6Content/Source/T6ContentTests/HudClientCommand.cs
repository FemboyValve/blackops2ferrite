using System.Text;
using System.Numerics;
using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.Hks;
using T6.Content.Ui;
using T6.Content.LuiCod;

/// <summary>
/// T6ContentTests hud-client &lt;install&gt; [map]: G4's client-side HUD data path (LuiCodCgameHudState, Docs/T6HudPort.md)
/// through the real in-game host: the level load, then a gamestate, server commands and snapshots delivered the way the
/// server transport delivers them, and the cgame state the LUI HUD reads checked after each. Every expected value is
/// derived from the t6mp instructions named in the checks.
/// </summary>
internal static class HudClientCommand
{
    static int failures_;
    static int passed_;

    static void Check(bool ok, string what)
    {
        if (ok)
        {
            ++passed_;
            return;
        }
        ++failures_;
        Console.WriteLine("FAIL " + what);
    }

    sealed class AssetLevelHost(XAssetDatabase database) : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) => database.LoadLevelFastFiles(mapName);
    }

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: hud-client <install> [map] [--spectating-client-only | --snapshot-admission-only | --match-menu-input-only | --scoreboard-state-only]");
            return 2;
        }
        bool spectatingOnly = args.Contains("--spectating-client-only", StringComparer.Ordinal);
        bool admissionOnly = args.Contains("--snapshot-admission-only", StringComparer.Ordinal);
        bool menuInputOnly = args.Contains("--match-menu-input-only", StringComparer.Ordinal);
        bool scoreboardOnly = args.Contains("--scoreboard-state-only", StringComparer.Ordinal);
        string[] positional = args.Where(arg => arg is not "--spectating-client-only" and not "--snapshot-admission-only" and not "--match-menu-input-only" and not "--scoreboard-state-only").ToArray();
        if ((spectatingOnly ? 1 : 0) + (admissionOnly ? 1 : 0) + (menuInputOnly ? 1 : 0) + (scoreboardOnly ? 1 : 0) > 1 || positional.Length is < 1 or > 2 || positional.Any(arg => arg.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("usage: hud-client <install> [map] [--spectating-client-only | --snapshot-admission-only | --match-menu-input-only | --scoreboard-state-only]");
            return 2;
        }
        if (scoreboardOnly)
        {
            CheckScoreboardState();
            Console.WriteLine($"{passed_} focused scoreboard-state checks passed, {failures_} failed");
            return failures_ == 0 ? 0 : 1;
        }
        string map = positional.Length > 1 ? positional[1] : "mp_raid";
        string install = positional[0];
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        if (menuInputOnly)
        {
            CheckInitialQueuedMenu(install, language, map);
            Console.WriteLine($"{passed_} focused match-menu-input checks passed, {failures_} failed");
            return failures_ == 0 ? 0 : 1;
        }
        var reports = new List<string>();
        using var client = new T6Client(ui, language, 1280, 720, reports.Add, new AssetLevelHost(database));
        int time = 1000;
        for (int f = 0; f < 3; ++f)
            client.Frame(time += 16);
        client.AddConsoleCommand("map " + map);
        client.Frame(time += 16);
        for (int f = 0; f <= 20; ++f)
        {
            client.LoadedFraction = f / 20.0f;
            client.Frame(time += 250);
        }

        LuiCodEngine engine = client.ClientEngine;
        // This transport fixture has no server startup. CG_Init's owned default registry must exist before rendering.
        using (client.Enter()) engine.Weapons.BG_ClearWeaponDef();
        Check(engine.Weapons.BG_GetWeaponVariantDef(0) == database.FindXAssetHeader(XAssetType.Weapon, "none") &&
            engine.Weapons.BG_GetWeaponVariantDef(0) != 0 && engine.Weapons.bg_weaponAttachmentDefault != 0,
            "HUD fixture runs CG_Init weapon initialization before its first snapshot");
        var hud = new LuiCodCgameHudState(engine);
        client.CgameSource = hud;

        // The gamestate: CS_GAME_ENDTIME 0xc, CS_MAP_CENTER 0xd, a minimap (0x423), objective 0 (0x168).
        string[] gamestate = new string[0xaf6];
        Array.Fill(gamestate, "");
        gamestate[3] = "16";
        gamestate[0xc] = "610000";
        gamestate[0xd] = "10 20 30";
        gamestate[0x422] = "90";
        gamestate[0x423] = "compass_map_mp_raid -100 200 300 -400";
        gamestate[0x168] = "\\ent\\5\\offs\\1 2 3\\mat\\9\\flags\\2";
        hud.ReceiveGamestate(gamestate, 0);
        Check(engine.gameState.serverId == 16, "CL_ConfigstringModified 7e8680: the gamestate's configstring 3 is the server id");

        // Snapshot 1 at server time 1000, no commands yet; the player (client 0) on team 1.
        var snap1 = new LuiCodSnapshotMessage { serverTime = 1000, serverCommandSequence = 0 };
        snap1.ps.origin[0] = 1200;
        snap1.ps.origin[1] = -350;
        snap1.ps.origin[2] = 48;
        snap1.clients.Add(new LuiCodClientStateMessage { clientIndex = 0, team = 1, ffaTeam = 0, name = Encoding.ASCII.GetBytes("Player"), clanAbbrev = Encoding.ASCII.GetBytes("TAG"), clientUIVisibilityFlags = 1 });
        snap1.clients.Add(new LuiCodClientStateMessage { clientIndex = 3, team = 2, name = Encoding.ASCII.GetBytes("Rival"), clientUIVisibilityFlags = 0 });
        hud.ReceiveSnapshot(snap1);
        client.FirstSnapshot();
        for (int f = 0; f < 3; ++f)
            client.Frame(time += 33);
        LuiCodCgame cg = engine.cgArray!;
        LuiCodCgs cgs = engine.cgsArray!;
        Check(cg.nextSnap!.ps.origin.SequenceEqual(new float[] { 1200, -350, 48 }) &&
              cg.predictedPlayerState.origin.SequenceEqual(cg.nextSnap.ps.origin),
              "nonzero player origin survives transport, snapshot ownership and predicted-state hydration for the compass");
        snap1.ps.origin[0] = -999;
        Check(cg.nextSnap.ps.origin[0] == 1200 && cg.predictedPlayerState.origin[0] == 1200,
              "the received snapshot owns the compass origin independently of its input message");
        Check(client.ConnectionState == 10, $"CL_FirstSnapshot: CA_ACTIVE ({client.ConnectionState})");
        Check(cgs.gameEndTime == 610000, $"CG_SetConfigValues 006f4d80: cgs.gameEndTime = atoi(CS 0xc) ({cgs.gameEndTime})");
        Check(engine.mapCenter[0] == 10 && engine.mapCenter[1] == 20 && engine.mapCenter[2] == 30, "CG_SetConfigValues: the map center (CS 0xd) is parsed with %f %f %f");
        Check(cg.clientinfo[0].infoValid && cg.clientinfo[0].team == 1 && Encoding.ASCII.GetString(cg.clientinfo[0].name) == "Player"
              && Encoding.ASCII.GetString(cg.clientinfo[0].clanAbbrev) == "TAG" && cg.clientinfo[0].oldteam == 1 && cg.clientinfo[0].uiVisibilityFlags == 1,
              "CG_SetNextSnap: client 0's clientState (team, name, clan tag, ui visibility flags) reaches clientinfo");
        Check(cg.clientinfo[3].infoValid && cg.clientinfo[3].team == 2, "CG_SetNextSnap: client 3's clientState reaches clientinfo");
        Check(!cg.clientinfo[5].infoValid, "a slot the snapshot does not list stays invalid");
        if (spectatingOnly || admissionOnly)
        {
            if (spectatingOnly) passed_ += SpectatingClientChecks.Run(client);
            else { using (client.Enter()) passed_ += SnapshotTransitionChecks.Run(engine); }
            string focusedSuite = spectatingOnly ? "spectating-client" : "snapshot-admission";
            Console.WriteLine($"{passed_} focused {focusedSuite}/HUD startup checks passed, {failures_} failed");
            Console.WriteLine(failures_ == 0 ? $"{focusedSuite} checks passed" : $"{focusedSuite} checks failed");
            return failures_ == 0 ? 0 : 1;
        }

        // CS_NORTHYAW (0x422) and CS_MINIMAP (0x423): CG_NorthDirectionChanged 006832e0 then CG_ParseMinimap 004959f0.
        static (float yaw, float x, float y) North(string text)
        {
            double yaw = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            float radians = (float)(yaw * (double)BitConverter.Int32BitsToSingle(0x3c8efa35));   // fmul dword 00c2a258; fstp dword
            return ((float)yaw, (float)Math.Cos(radians), (float)Math.Sin(radians));             // fsincos
        }
        static (float x, float y) MapSize(float nx, float ny, float ulx, float uly, float lrx, float lry)
        {
            float dy = lry - uly, dx = lrx - ulx;                                                 // 004959f0
            float sx = dy * -nx + dx * ny, sy = dy * -ny + dx * -nx;
            return (sx == 0.0f ? 1000.0f : sx, sy == 0.0f ? 1000.0f : sy);
        }
        var north90 = North("90");
        var size90 = MapSize(north90.x, north90.y, -100, 200, 300, -400);
        Check(cg.compassNorthYaw == 90.0f && cg.compassNorth[0] == north90.x && cg.compassNorth[1] == north90.y,
              $"CG_NorthDirectionChanged 006832e0: CS 0x422 '90' -> compassNorthYaw 90, compassNorth (cos, sin) ({cg.compassNorthYaw}, {cg.compassNorth[0]}, {cg.compassNorth[1]})");
        Check(cg.compassMapUpperLeft[0] == -100.0f && cg.compassMapUpperLeft[1] == 200.0f &&
              cg.compassMapWorldSize[0] == size90.x && cg.compassMapWorldSize[1] == size90.y,
              $"CG_ParseMinimap 004959f0: the minimap's upper left and world size along the gamestate's north ({cg.compassMapWorldSize[0]}, {cg.compassMapWorldSize[1]})");
        Check(cg.compassMapMaterial != 0 && ui.MaterialAt(cg.compassMapMaterial).Name == "compass_map_mp_raid",
              "CG_ParseMinimap 004959f0: compassMapMaterial is the configstring's material");
        CheckLocalMinimapOrigin(client);
        CheckStandaloneMinimap(database, map, client, ui);
        Check(!reports.Any(report => report.Contains("raised ", StringComparison.Ordinal)),
            "initial HUD and actual minimap draw complete without a per-frame exception");
        CheckCompassStateCopy();

        // Server commands: the north yaw, team score, a game end time change, a split configstring and an objective's configstring.
        hud.ReceiveServerCommand("2 1058 0");
        hud.ReceiveServerCommand("i 1 25");
        hud.ReceiveServerCommand("i 2 7");
        hud.ReceiveServerCommand("2 12 700000");
        hud.ReceiveServerCommand("2 22 1");
        hud.ReceiveServerCommand("% 16 first");
        hud.ReceiveServerCommand("& 16 -second");
        hud.ReceiveServerCommand("' 16 -third");
        hud.ReceiveServerCommand("2 361 \\ent\\7\\offs\\4 5 6\\offmat\\3");
        hud.ReceiveServerCommand("2 15 54321");
        var snap2 = new LuiCodSnapshotMessage { serverTime = 1050, serverCommandSequence = 10 };
        snap2.ps.origin[0] = 1350;
        snap2.ps.origin[1] = -225;
        snap2.ps.origin[2] = 52;
        float predictedX = 1375;
        hud.ViewProvider = view =>
        {
            view.predictedPlayerState.origin[0] = predictedX;
            view.predictedPlayerState.origin[1] = -210;
            view.predictedPlayerState.origin[2] = 52;
        };
        snap2.matchState.teamScores[1] = 25;
        snap2.matchState.teamScores[2] = 7;
        snap2.matchState.roundsPlayed = 2;
        snap2.ps.clientNum = 0;
        snap2.ps.hudCurrent[2].type = 1;
        snap2.ps.hudCurrent[2].text = 12;
        snap2.ps.objective[4].state = 2;
        snap2.ps.objective[4].origin[0] = 100;
        snap2.ps.objective[4].teamMask = 6;
        hud.ReceiveSnapshot(snap2);
        client.Frame(time += 33);
        Check(cg.snap!.ps.origin[0] == 1200 && cg.nextSnap!.ps.origin[0] == 1350 &&
              cg.predictedPlayerState.origin[0] == 1375 && cg.predictedPlayerState.origin[1] == -210,
              "alternating snapshots retain server origins while the compass uses the later client prediction");
        predictedX = 1400;
        client.Frame(time += 33);
        Check(cg.predictedPlayerState.origin[0] == 1400 && cg.nextSnap.ps.origin[0] == 1350,
              "the compass prediction refreshes between server snapshots without rewriting received state");
        hud.ViewProvider = null;
        var size0 = MapSize(1.0f, 0.0f, -100, 200, 300, -400);
        Check(cg.compassNorthYaw == 0.0f && cg.compassNorth[0] == 1.0f && cg.compassNorth[1] == 0.0f &&
              cg.compassMapWorldSize[0] == size0.x && cg.compassMapWorldSize[1] == size0.y,
              $"CG_ConfigStringModified 007d08b9: '2 1058 0' re-derives the north (1, 0) and, through 006832e0's tail jump, the minimap size ({cg.compassMapWorldSize[0]}, {cg.compassMapWorldSize[1]})");
        Check(cg.serverTeamScores[1] == 25 && cg.serverTeamScores[2] == 7, "CG_DeployServerCommand 007d0dc0: 'i <team> <score>' sets cg.teamScores");
        Check(cgs.gameEndTime == 700000, $"CG_ConfigStringModified 007d07b0: '2 12 700000' updates cgs.gameEndTime ({cgs.gameEndTime})");
        Check(cgs.redCrosshairs == 1, "CG_ConfigStringModified 007d0919: CS 0x16 sets cgs + 0x2c8");
        Console.WriteLine($"cs16 '{engine.gameState.GetString(16)}'");
        Check(Encoding.ASCII.GetString(cgs.voteString) == "first-second-third", $"CL_CGameNeedsServerCommand: '%' '&' ''' assemble the big configstring ('{Encoding.ASCII.GetString(cgs.voteString)}')");
        Check(cgs.voteTime == 54321, "CG_ConfigStringModified 007d0750: CS 0xf is cgs.voteTime");
        Check(cg.objectiveConfig[1].ent == 7 && cg.objectiveConfig[1].offs[0] == 4 && cg.objectiveConfig[1].offs[2] == 6 && cg.objectiveConfig[1].mat == -1 && cg.objectiveConfig[1].offmat == 3,
              "CG_ParseObjectiveInfo 005b10c0: CS 0x169 (ent, offs, mat default -1, offmat)");
        Check(cg.objectiveConfig[0].ent == 0x3ff, "the gamestate pass does not parse the objective strings (their ent stays 0x3ff until a string changes)");
        Check(cg.nextSnap!.matchState.teamScores[1] == 25 && cg.nextSnap.matchState.roundsPlayed == 2, "the snapshot's MatchState reaches nextSnap");
        Check(cg.nextSnap.ps.hudCurrent[2].type == 1 && cg.nextSnap.ps.hudCurrent[2].text == 12, "the snapshot's ps.hud reaches nextSnap");
        Check(cg.predictedObjectives[4].state == 2 && cg.predictedObjectives[4].teamMask == 6 && cg.predictedObjectives[4].origin[0] == 100,
              "ps.objective reaches the predicted player state's objectives");
        Check(cgs.serverCommandSequence == 10, "cgs.serverCommandSequence follows the snapshot's sequence");

        // The commands that reach dvars and the LUI: setclient* ('^'), luinotifyevent ('D'), openmenu ('N').
        hud.ReceiveServerCommand("2 " + (0x1e8 + 5) + " score_event");
        hud.ReceiveServerCommand("2 " + (0x80a + 2) + " class");
        hud.ReceiveServerCommand("^ 2 \"Capture the flag\"");
        hud.ReceiveServerCommand("^ 3 0");
        hud.ReceiveServerCommand("^ 8 1");
        hud.ReceiveServerCommand("^ 12 chooseclass");
        hud.ReceiveServerCommand("^ 6 1");
        hud.ReceiveServerCommand("^ 11 1");
        hud.ReceiveServerCommand("D 5 2 10 20");
        hud.ReceiveServerCommand("N 2");
        hud.ReceiveServerCommand("N 9");
        var snap4 = new LuiCodSnapshotMessage { serverTime = 1075, serverCommandSequence = 21 };
        hud.ReceiveSnapshot(snap4);
        for (int f = 0; f < 3; ++f)
            client.Frame(time += 33);
        Check(Encoding.ASCII.GetString(cg.objectiveText) == "Capture the flag", "CG_SetClientDvarFromServer 007d0119: '^ 2' is cg.objectiveText (setclientcgobjectivetext)");
        Check(Encoding.ASCII.GetString(cg.scriptMainMenu) == "chooseclass", "CG_SetClientDvarFromServer 007d01c4: '^ 12' is cg.scriptMainMenu");
        Check(!Dvars.Dvar_GetBool(client.ClientDvars.Dvar_FindVar("compass"u8)), "CG_SetClientDvarFromServer 007d012f: '^ 3 0' sets the compass dvar");
        Check(Dvars.Dvar_GetBool(client.ClientDvars.Dvar_FindVar("miniscoreboardhide"u8)), "CG_SetClientDvarFromServer 007d018c: '^ 8 1' sets miniscoreboardhide");
        Check(cgs.serverCommandSequence == 21, "the dvar / notify / menu commands all executed");

        // Unknown and unported commands.
        hud.ReceiveServerCommand("Z 1");
        hud.ReceiveServerCommand("f 1");
        var snap3 = new LuiCodSnapshotMessage { serverTime = 1100, serverCommandSequence = 23 };
        hud.ReceiveSnapshot(snap3);
        bool trapped = false;
        try
        {
            for (int f = 0; f < 3; ++f)
                client.Frame(time += 33);
        }
        catch (Exception e) when (e.Message.Contains("007d0e97", StringComparison.Ordinal))
        {
            trapped = true;
        }
        Check(trapped || reports.Any(r => r.Contains("007d0e97", StringComparison.Ordinal)), "the unported server command 'f' is a loud trap naming its case address 007d0e97");

        // Game commands own translated text and lifetime; chat and legacy menu retain explicit unsupported traps.
        int sequence = 23;
        int serverTime = 1100;
        void MessageTrap(string command, string expect, string what)
        {
            hud.ReceiveServerCommand(command);
            var snap = new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence };
            hud.ReceiveSnapshot(snap);
            bool hit = false;
            try
            {
                for (int f = 0; f < 3; ++f)
                    client.Frame(time += 33);
            }
            catch (Exception e) when (e.Message.Contains(expect, StringComparison.Ordinal))
            {
                hit = true;
            }
            Check(hit || reports.Any(r => r.Contains(expect, StringComparison.Ordinal)), what);
            Check(hud.ServerCommandTokenizationDepth == -1, "server command traps unwind their tokenizer scope");
        }
        void MessageStored(string command, int window, string expected, int flags, int duration)
        {
            hud.ReceiveServerCommand(command);
            hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
            for (int f = 0; f < 3; ++f) client.Frame(time += 33);
            var message = engine.gameMessageWindows[window].LastOrDefault();
            Check(message != null && Encoding.ASCII.GetString(message.Text) == expected && message.Flags == flags &&
                message.StartTime == serverTime && message.EndTime == serverTime + duration,
                $"{command[0]} owns translated message text, flags and server-time lifetime in window {window}");
        }
        MessageStored(") \"Round start\" 5", 1, "Round start", 0x186, 5000);
        MessageStored("< \"Bold\"", 1, "Bold", 0x186, 3000);
        MessageStored("; \"Hello\"", 0, "Hello", 0x1c7, 5000);
        CheckGameMessageRendering(client);
        MessageTrap("+ \"say hi\"", "007cfc60", "007d0b6e: '+' chat message reaches the chat ring 007cfc60");
        MessageTrap("j \"team hi\"", "007cfc60", "007d0bb2: 'j' team chat message reaches the chat ring 007cfc60");
        int notifyTime = cg.time;
        hud.ReceiveServerCommand("? 3");
        hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
        client.Frame(time += 33);
        Check(cg.compassFadeTime == notifyTime && hud.ServerCommandTokenizationDepth == -1,
              "compass menu notification updates source fade timing without trapping on absent legacy menus");
        // The source 's' command restores the active view's default FOV.
        var currentFov = client.ClientDvars.Dvar_FindVar("cg_fov"u8);
        var firstFov = client.ClientDvars.Dvar_FindVar("cg_fov_default"u8);
        var thirdFov = client.ClientDvars.Dvar_FindVar("cg_fov_default_thirdperson"u8);
        float savedFov = Dvars.Dvar_GetFloat(currentFov);
        byte savedThird = cg.renderingThirdPerson_desc;
        try
        {
            foreach (byte third in new byte[] { 0, 1 })
            {
                cg.renderingThirdPerson_desc = third;
                client.ClientDvars.Dvar_SetFloatFromSource(currentFov, 70, DvarSetSource.Internal);
                hud.ReceiveServerCommand("s");
                hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
                client.Frame(time += 33);
                Check(Dvars.Dvar_GetFloat(currentFov) == Dvars.Dvar_GetFloat(third == 0 ? firstFov : thirdFov),
                      "s restores the first/third-person default FOV through the reliable command path");
            }
        }
        finally
        {
            cg.renderingThirdPerson_desc = savedThird;
            client.ClientDvars.Dvar_SetFloatFromSource(currentFov, savedFov, DvarSetSource.Internal);
        }
        engine.PendingLocalSounds.Clear();
        foreach (string command in new[] { "c 1.5 -2 3 4 5 6", "B -1", "C -1", "B 123 extra" })
        {
            hud.ReceiveServerCommand(command);
            hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
            client.Frame(time += 33);
        }
        var sounds = engine.PendingLocalSounds.ToArray();
        Check(sounds.Length == 2 && sounds[0] is { AliasId: uint.MaxValue, LocalClient: 0, ClientEntity: 0, Stop: false, Volume: 1 } &&
            sounds[1] is { AliasId: uint.MaxValue, Stop: true },
            "B/C own numeric alias play/stop requests with nextSnap client context; invalid argument count emits no request");
        Check(engine.cgsArray!.serverCommandSequence == sequence && hud.ServerCommandTokenizationDepth == -1 &&
            engine.cgsArray.gameEndTime == 700000 && engine.cgArray!.serverTeamScores[1] == 25,
            "retail c conversions discard results and local-sound commands finish without leaking tokenizer scopes");

        // 'W' (t6zm 007cfad0): CG_SetBurn (0048bba0) / CG_ClearBurn (00529e90) with CG_SetupFlameFX (006f8550); 'r' (t6zm
        // 0068b8a0): refdef.worldFogMode.
        {
            var burnCg = engine.cgArray!;
            using (client.Enter()) burnCg.CG_ClearBurn(0);
            burnCg.flameFxEnabled = false; burnCg.flameFxDuration = 0;
            hud.ReceiveServerCommand("W 2500");
            hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
            client.Frame(time += 33);
            Check(burnCg.screenBurnEndTime - burnCg.screenBurnStartTime == 2500 && burnCg.screenBurnStartTime != 0 &&
                burnCg.flameFxEnabled && burnCg.flameFxDuration == 0 &&
                burnCg.flameFxDistortionMagnitude == Dvars.Dvar_GetFloat(client.ClientDvars.Dvar_FindVar("r_flameFX_magnitude"u8)) &&
                burnCg.flameFxFrameRate == Dvars.Dvar_GetInt(client.ClientDvars.Dvar_FindVar("r_flameFX_FPS"u8)) &&
                burnCg.flameFxDistortionScaleX == Dvars.Dvar_GetVec2(client.ClientDvars.Dvar_FindVar("r_flameFX_distortionScaleFactor"u8)).X,
                "W <ms> starts the screen burn for ms and enables the refdef flame effect from the r_flameFX dvars");
            int burnStart = burnCg.screenBurnStartTime;
            hud.ReceiveServerCommand("W 0");
            hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
            client.Frame(time += 33);
            int fade = (int)((double)Dvars.Dvar_GetFloat(client.ClientDvars.Dvar_FindVar("r_flameFX_fadeDuration"u8)) * 1000.0);
            Check(burnCg.screenBurnStartTime == 0 && burnCg.screenBurnEndTime == 0 && burnCg.flameFxDuration == fade &&
                burnCg.flameFxStartMSec >= burnStart && burnCg.flameFxEnabled,
                "W 0 clears the burn and starts the flame fade (enabled until CG_UpdateFlameFX ends it)");
            int savedTime = burnCg.time;
            using (client.Enter())
            {
                burnCg.time = burnCg.flameFxStartMSec + fade + 1;
                burnCg.CG_UpdateFlameFX(false);
                Check(!burnCg.flameFxEnabled && burnCg.flameFxCurrentTime == burnCg.time, "CG_UpdateFlameFX turns the effect off once the fade has run");
                burnCg.CG_SetBurn(0, 100);
                burnCg.time += 101;
                burnCg.CG_ExpireBurn(0);
                Check(burnCg.screenBurnEndTime == 0, "the CG_Draw2DInternal expiry clears a burn whose end time has passed");
                burnCg.time = savedTime;
            }
            burnCg.flameFxEnabled = false; burnCg.flameFxDuration = 0;
            ushort savedBank = burnCg.refdefWorldFogMode;
            hud.ReceiveServerCommand("r 3");
            hud.ReceiveSnapshot(new LuiCodSnapshotMessage { serverTime = ++serverTime, serverCommandSequence = ++sequence });
            client.Frame(time += 33);
            Check(burnCg.refdefWorldFogMode == 3 && hud.ServerCommandTokenizationDepth == -1, "r <bank> sets refdef.worldFogMode");
            burnCg.refdefWorldFogMode = savedBank;
        }

        using (client.Enter())
        {
            var ps = engine.cgArray!.nextSnap!.ps;
            uint oldFlags = ps.eFlags; int oldVehiclePos = ps.vehiclePos; short oldLocked = ps.viewlockedEntNum;
            ps.eFlags &= ~0x4000u;
            int binding = engine.keyBindings['w', 0];
            int attackBinding = engine.keyBindings['m', 0]; uint catchers = engine.keyCatchers;
            engine.keyCatchers = 0; engine.keyBindings['m', 0] = LuiCodKeys.Key_GetBindingForCmd("+attack"u8);
            client.Host.CL_ExecBinding(0, engine.keyBindings['m', 0], 'm', 1);
            Check((client.Host.TakeCommandInput(0).Word0 & 0x80000000u) != 0, "input refresh fixture holds a real attack binding before source switch" );
            client.Host.CG_UpdateVehicleBindings(0);
            var input = client.Host.TakeCommandInput(0);
            Check(input.Word0 == 0 && input.Word1 == 0 && engine.keyBindings['w', 0] == binding,
                "active on-foot input-source refresh clears stale command keys and preserves primary bindings");
            ps.eFlags |= 0x4000; ps.vehiclePos = 1; ps.viewlockedEntNum = 12;
            client.Host.CG_UpdateVehicleBindings(0);
            ps.vehiclePos = 0; ps.viewlockedEntNum = 1023;
            client.Host.CG_UpdateVehicleBindings(0);
            Check(engine.keyBindings['w', 0] == binding,
                "passenger or invalid driver entity skips vehicle binding remapping");
            ps.eFlags = oldFlags; ps.vehiclePos = oldVehiclePos; ps.viewlockedEntNum = oldLocked;
            client.Host.CL_ExecBinding(0, engine.keyBindings['m', 0] + 1, 'm', 0); engine.keyBindings['m', 0] = attackBinding; engine.keyCatchers = catchers;
        }
        using (client.Enter()) passed_ += LegacyHudNotifyChecks.Run(engine);
        WeaponPublicationFixture(client, engine, ref time);
        CheckWeaponMetadataBindings(client, engine);
        CheckMigrationBinding(client, engine);
        CheckWeaponVisibility(client, engine);
        CheckScoreboardState();
        CheckPlayerListBindings(client, engine);
        passed_ += MatchMenuInputChecks.Run(client);
        using (client.Enter()) passed_ += HudObituaryChecks.Run(engine);
        using (client.Enter()) passed_ += SnapshotTransitionChecks.Run(engine);
        passed_ += SpectatingClientChecks.Run(client);
        // The LUI host binds once per process: retire this fixture client (Dispose is idempotent) before the independent startup.
        client.Dispose();
        CheckInitialQueuedMenu(install, language, map);
        Console.WriteLine($"{passed_} checks passed, {failures_} failed");
        Console.WriteLine(failures_ == 0 ? "hud-client checks passed" : $"{failures_} hud-client check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }

    static void CheckScoreboardState()
    {
        var padded = new LuiCodClientInfo { name = new byte[32], clanAbbrev = new byte[8] };
        Encoding.ASCII.GetBytes("Player").CopyTo(padded.name, 0);
        Check(Encoding.ASCII.GetString(LuiCodMatchScoreBoard.FullGamertag(padded)) == "Player",
            "CG_GetFullGamertag fixed NUL-padded empty clan returns the complete source name");
        Encoding.ASCII.GetBytes("TAG").CopyTo(padded.clanAbbrev, 0);
        Check(Encoding.ASCII.GetString(LuiCodMatchScoreBoard.FullGamertag(padded)) == "[TAG]Player",
            "CG_GetFullGamertag source %s stops each padded buffer before composing clan and name");
        padded.clanAbbrevEV = true;
        Check(Encoding.ASCII.GetString(LuiCodMatchScoreBoard.FullGamertag(padded)) == "^7[^3TAG^7]Player",
            "CG_GetFullGamertag source validated-clan markup survives fixed-buffer NUL termination");
        var board = new LuiCodMatchScoreBoard();
        var cg = new LuiCodCgame();
        var message = new LuiCodSnapshotMessage();
        message.matchState.image = new byte[0x80];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(message.matchState.image.AsSpan(0x58), 0x1000);
        int[] types = [2, 3, 4, 12, 17];
        for (int i = 0; i < 5; ++i)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(message.matchState.image.AsSpan(0x5c + i * 4), types[i]);
        void Add(int slot, int place, int team, string name, ulong league)
        {
            var score = new LuiCodScore { place = place, value = 850 + slot, ping = 42 };
            score.columns[1] = 7; score.columns[2] = 0; score.columns[4] = int.MaxValue;
            cg.clientinfo[slot] = new LuiCodClientInfo { infoValid = true, team = team, name = Encoding.ASCII.GetBytes(name),
                rank = 12, prestige = 3, leagueTeamID = league, score = score };
            message.clients.Add(new LuiCodClientStateMessage { clientIndex = slot, team = team, score = score });
        }
        // Arrival order differs from authoritative score.place; allies are not the first rows.
        Add(5, 2, 1, "Zulu", 9); Add(2, 1, 2, "Alpha", 8); Add(8, 3, 1, "bravo", 10);
        cg.serverTeamScores[1] = 19;
        LuiCodMatchScoreBoard.Update(board, cg, message);
        Check(board.numClients == 3 && board.numAllies == 2 && board.clientNums.Take(3).SequenceEqual(new[] { 2, 5, 8 }),
            "CG_SetNextSnap/CG_UpdateMatchScoreboard source places determine row order independent of packet arrival");
        Check(board.teamScores[1] == 19 && board.leagueTeamIDs[1] == 0 && board.leagueTeamIDs[2] == 8 &&
            board.scoreboardColumnTypes.SequenceEqual(types) && cg.serverVisibilityBits == 0x1000,
            "scoreboard copies source column types/team scores and resolves differing league team IDs");
        Check(board.IndexForTeam(0, 10, 0) == 1 && board.IndexForTeam(1, 10, 0) == 2 && board.IndexForTeam(2, 10, 0) == 0,
            "TEAM_NUM_TEAMS source score order lists allies then every non-allies row");
        Check((int)board.Column(0, 0) == 852 && (string)board.Column(0, 3) == "7.00" && (int)board.Column(0, 4) == -10,
            "source scoreboard score/KD zero-death and unchecked time-column scaling");
        Check(board.IndexForTeam(0, 1, 1) == 2 && board.IndexForTeam(1, 1, 1) == 1,
            "source scoreboard case-insensitive name ordering");
        message.clients.RemoveAt(0); // place 2 disappears: first sentinel terminates the scoreboard walk.
        LuiCodMatchScoreBoard.Update(board, cg, message);
        Check(board.numClients == 1 && board.clientNums[0] == 2,
            "CG_UpdateMatchScoreboard stops on first empty source scoreOrder slot");
        message.clients.Clear();
        LuiCodMatchScoreBoard.Update(board, cg, message);
        Check(board.numClients == 0 && board.numAllies == 0, "empty authoritative snapshot clears scoreboard counts");
        var killcam = new LuiCodSnapshotMessage();
        cg.inKillCam = 1;
        cg.clientinfo[2].score.place = 1;
        cg.clientinfo[5].score.place = 2;
        killcam.clients.Add(new LuiCodClientStateMessage { clientIndex = 2, score = new LuiCodScore { place = 2, value = -100 } });
        killcam.clients.Add(new LuiCodClientStateMessage { clientIndex = 5, score = new LuiCodScore { place = 1, value = -200 } });
        LuiCodMatchScoreBoard.Update(board, cg, killcam);
        Check(board.clientNums.Take(2).SequenceEqual(new[] { 2, 5 }) && board.rows[0].score.value == 852 && board.rows[1].score.value == 855,
            "CG_CopyScoreFromClientState killcam preserves hydrated score and placement instead of historical snapshot ordering");
        cg.inKillCam = 0;
        var sparse = new LuiCodSnapshotMessage();
        sparse.clients.Add(new LuiCodClientStateMessage { clientIndex = 1, score = new LuiCodScore { place = 1 } });
        sparse.clients.Add(new LuiCodClientStateMessage { clientIndex = 2, score = new LuiCodScore { place = 2 } });
        cg.clientinfo[1].infoValid = false;
        cg.clientinfo[1].score.place = 1;
        cg.clientinfo[2].score.place = 2;
        LuiCodMatchScoreBoard.Update(board, cg, sparse);
        Check(board.numClients == 1 && !board.rows[0].infoValid && board.clientNums[1] == 2,
            "source sparse infoValid updates retain the cursor slot while counting valid rows separately");
        var fullCg = new LuiCodCgame();
        var fullMessage = new LuiCodSnapshotMessage();
        for (int slot = 17; slot >= 0; --slot)
        {
            fullCg.clientinfo[slot] = new LuiCodClientInfo { infoValid = true, team = 1,
                score = new LuiCodScore { place = slot + 1 } };
            fullMessage.clients.Add(new LuiCodClientStateMessage { clientIndex = slot });
        }
        LuiCodMatchScoreBoard.Update(board, fullCg, fullMessage);
        Check(board.numClients == 18 && board.clientNums.SequenceEqual(Enumerable.Range(0, 18)),
            "retail one-based placements include eighteenth client without a scoreboard range fault");
        fullCg.clientinfo[17].score.place = 0;
        LuiCodMatchScoreBoard.Update(board, fullCg, fullMessage);
        Check(board.numClients == 17, "retail place zero preceding field is outside observable scoreboard rows");
        foreach (int invalidPlace in new[] { -1, 19 })
        {
            fullCg.clientinfo[17].score.place = invalidPlace;
            bool rejected = false;
            try { LuiCodMatchScoreBoard.Update(board, fullCg, fullMessage); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, $"invalid retail scoreboard placement {invalidPlace} remains an explicit fault");
        }
        var selection = new LuiCodCgame { numScores = 3, selectedGamerIndex = 2 };
        selection.teamPlayers[1] = 2; selection.teamPlayers[2] = 1; selection.teamPlayers[9] = 1;
        selection.bannerLines[1] = 3; selection.bannerLines[2] = 4;
        selection.ScoreboardNext();
        Check(selection.selectedGamerIndex == 5 && selection.ScoreboardTotalLines() == 6,
            "source next gamer index skips consecutive team banners and counts two teams plus spectator banner");
        selection.ScoreboardPrevious();
        Check(selection.selectedGamerIndex == 3, "source previous gamer index keeps the ascending banner scan order without rescanning earlier banners");
    }

    static void CheckPlayerListBindings(T6Client client, LuiCodEngine engine)
    {
        using var scope = client.Enter();
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        var memory = client.Host.Memory;
        var oldCg = engine.cgArray;
        var oldBoard = engine.matchScoreBoardData[0];
        var oldMute = engine.partyMutePlayerList.ToArray();
        var oldBlocked = engine.blockedPlayerXuids.ToArray();
        int oldSignIn = engine.liveSignInState;
        uint user = LuiCodParty.g_lobbySession + 0x60 + 4 * 0x48;
        byte[] oldUser = memory.Bytes(user, 0x48).ToArray();
        uint savedTop = Hks.L_top(vm), savedBase = memory.U32(vm + HL.lua_State.@base);
        HksObject Get(HksObject obj, string field)
        {
            Hks.L_push(vm, obj); Hks.hks_getfield(vm, -1, Encoding.ASCII.GetBytes(field));
            var value = Hks.getobj(Hks.L_top(vm) - 8); Hks.L_settop(vm, Hks.L_top(vm) - 16); return value;
        }
        try
        {
            engine.cgArray = new LuiCodCgame { clientNum = 0 };
            var cg = engine.cgArray;
            var message = new LuiCodSnapshotMessage();
            foreach (var (slot, name, place) in new[] { (0, "Zulu", 1), (4, "Alpha", 2) })
            {
                var score = new LuiCodScore { place = place, value = 23, ping = 100, currentStreak = 3 };
                cg.clientinfo[slot] = new LuiCodClientInfo { infoValid = true, team = 1, name = Encoding.ASCII.GetBytes(name), score = score };
                message.clients.Add(new LuiCodClientStateMessage { clientIndex = slot, score = score });
            }
            cg.clientEntities[4].nextStateType = 0;
            engine.matchScoreBoardData[0] = new LuiCodMatchScoreBoard();
            LuiCodMatchScoreBoard.Update(engine.matchScoreBoardData[0], cg, message);
            string[] columnNames = ["", "", "MPUI_SCORE", "MPUI_KILLS", "MPUI_DEATHS", "MPUI_ASSISTS",
                "MPUI_DEFENDS", "MPUI_PLANTS", "MPUI_DEFUSES", "MPUI_RETURNS", "MPUI_CAPTURES", "MPUI_DESTRUCTIONS",
                "MPUI_RATIO", "MPUI_SURVIVED", "MPUI_STABS", "MPUI_TOMAHAWKS", "MPUI_HUMILIATED", "MPUI_X2SCORE",
                "MPUI_HEADSHOTS", "MPUI_DOWNS", "MPUI_REVIVES", "MPUI_AGRKILLS", "MPUI_HACKS", "MPUI_POINTS",
                "MPUI_KILLS_CONFIRMED", "MPUI_KILLS_DENIED"];
            for (int type = 0; type < columnNames.Length; ++type)
            {
                engine.matchScoreBoardData[0].scoreboardColumnTypes[0] = type;
                Check(Encoding.ASCII.GetString(LuiCodFunctions.CG_GetNameForScoreboardColumn(0, 0)) == columnNames[type],
                    $"retail sbColumnNames[26] source header type {type} remains valid");
            }
            Check(LuiCodFunctions.CG_GetNameForScoreboardColumn(0, -1).Length == 0 &&
                LuiCodFunctions.CG_GetNameForScoreboardColumn(0, 5).Length == 0,
                "source unsigned scoreboard-column bounds return an empty header");
            engine.matchScoreBoardData[0].scoreboardColumnTypes[0] = 26;
            bool invalidColumn = false;
            try { _ = LuiCodFunctions.CG_GetNameForScoreboardColumn(0, 0); }
            catch (HksTrapException) { invalidColumn = true; }
            Check(invalidColumn, "unknown scoreboard column type retains explicit source admission failure");
            engine.matchScoreBoardData[0].scoreboardColumnTypes[0] = 2;
            cg.serverTeamScores[1] = 41;
            LuiCodMatchScoreBoard.Update(engine.matchScoreBoardData[0], cg, message);
            Check(LuiCodFunctions.CG_GetTeamScore_desc(0, 1) == 41,
                "scoreboard reader observes snapshot-published reliable-command team score");
            cg.serverTeamScores[1] = 0;
            LuiCodMatchScoreBoard.Update(engine.matchScoreBoardData[0], cg, message);
            Check(LuiCodFunctions.CG_GetTeamScore_desc(0, 1) == 0 && engine.matchScoreBoardData[0].numClients == 2,
                "later scoreboard publication clears prior team score while retaining current player rows");
            memory.W32(vm + HL.lua_State.@base, savedTop);
            Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 1); Hks.L_push(vm, HksObject.Bool(true));
            Check(HksNatives.Call(0x0097ac90, vm) == 1, "source GetInGamePlayerList native returns an authored Lua table");
            var table = Hks.getobj(Hks.L_top(vm) - 8);
            var row = Hks.hksH_getnum(table.v, 1);
            Check(Hks.hks_tonumber_obj(vm, Get(row, "clientNum")) == 4 && Get(row, "invalidPlayer").v != 0 &&
                Hks.hks_tonumber_obj(vm, Get(row, "currentStreak")) == 3 && Hks.hks_tonumber_obj(vm, Get(row, "ping")) == 100,
                "exact-three-argument boolean name sort publishes source invalid entity, streak and ping");
            Hks.L_settop(vm, savedTop);
            Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 1); Hks.L_push(vm, HksObject.Bool(true)); Hks.hks_pushnumber(vm, 99);
            HksNatives.Call(0x0097ac90, vm);
            table = Hks.getobj(Hks.L_top(vm) - 8); row = Hks.hksH_getnum(table.v, 1);
            Check(Hks.hks_tonumber_obj(vm, Get(row, "clientNum")) == 0 && Get(row, "isSelf").v != 0 && Get(row, "invalidPlayer").v == 0,
                "extra argument disables alphabetical sorting and local player bypasses entity invalid test");
            Hks.L_settop(vm, savedTop);
            engine.partyMutePlayerList.Clear(); engine.blockedPlayerXuids.Clear();
            memory.W8(user, 1); memory.W32(user + 8, 0x11223344); memory.W32(user + 12, 0);
            engine.liveSignInState = 0;
            Check(LuiCod.CG_IsInGamePlayerListPlayerTalking_desc(0, 4) == 0,
                "registered unmuted player without Live sign-in has no in-game voice icon");
            uint voiceOff = T6.Content.Lui.Lui.LUI_Material_RegisterHandle_desc("voice_off"u8);
            Check(voiceOff != 0, "authored voice_off material resolves from the actual asset registry");
            Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 4);
            HksNatives.Call(0x0097a870, vm);
            Check(LuiCod.CL_IsPlayerMuted_desc(0, 0x11223344) == 4, "source TogglePlayerMute adds a registered remote XUID to the shared voice mute list");
            Check(LuiCod.CG_IsInGamePlayerListPlayerTalking_desc(0, 4) == voiceOff,
                "registered muted player publishes the actual voice_off material");
            Hks.L_settop(vm, savedTop); Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 4);
            Check(HksNatives.Call(0x0097a7c0, vm) == 1 && Hks.getobj(Hks.L_top(vm) - 8).v != 0,
                "source IsPlayerMuteToggled returns true for party-list muted user");
            Hks.L_settop(vm, savedTop); Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 4);
            HksNatives.Call(0x0097a870, vm);
            Check(LuiCod.CL_IsPlayerMuted_desc(0, 0x11223344) == 0, "second source mute toggle clears existing node without dropping it");
            engine.blockedPlayerXuids.Add(0x11223344);
            Check(LuiCod.CG_IsInGamePlayerListPlayerTalking_desc(0, 4) == voiceOff,
                "registered blocked player publishes the actual voice_off material");
            Hks.L_settop(vm, savedTop); Hks.hks_pushnumber(vm, 0); Hks.hks_pushnumber(vm, 4);
            Check(HksNatives.Call(0x0097a7c0, vm) == 0, "source blocked-player mute result returns no Lua value");
            memory.W8(user, 0);
            Check(LuiCod.CG_IsInGamePlayerListPlayerTalking_desc(0, 4) == 0,
                "unregistered player cannot inherit the old session XUID's voice icon");
        }
        finally
        {
            Hks.L_settop(vm, savedTop); memory.W32(vm + HL.lua_State.@base, savedBase);
            oldUser.AsSpan().CopyTo(memory.Bytes(user, 0x48));
            engine.cgArray = oldCg; engine.matchScoreBoardData[0] = oldBoard;
            engine.partyMutePlayerList.Clear(); engine.partyMutePlayerList.AddRange(oldMute);
            engine.blockedPlayerXuids.Clear(); engine.blockedPlayerXuids.AddRange(oldBlocked);
            engine.liveSignInState = oldSignIn;
        }
    }

    static void CheckWeaponVisibility(T6Client client, LuiCodEngine engine)
    {
        using var scope = client.Enter();
        var z = engine.Assets!.Database.Memory;
        var cg = engine.cgArray!;
        const uint index = 250;
        uint old = engine.Weapons.bg_weaponVariantDefs[index];
        uint oldDefault = engine.Weapons.bg_weaponAttachmentDefault;
        bool oldAds = cg.positionToAds;
        engine.Weapons.bg_weaponAttachmentDefault = engine.Assets.Database.FindXAssetHeader(XAssetType.Attachment, "defaultattachment");
        int variants = 0, unscoped = 0;
        try
        {
            foreach (var asset in engine.Assets.Database.AssetsOfType(XAssetType.Weapon))
            {
                engine.Weapons.bg_weaponVariantDefs[index] = asset.Header;
                uint def = z.U32(asset.Header + L.WeaponVariantDef.weapDef);
                var ps = new LuiCodPlayerState { weapon = index, offHandWeapon = 1, meleeWeapon = 2,
                    fWeaponPosFrac = 1f, viewlockedEntNum = 1023 };
                for (int perk = 0; perk < 64; ++perk)
                    Check(LuiCod.VisWeaponHasPerk(index, perk) == ((z.U32(asset.Header + 0x248u + (uint)(perk >> 5) * 4) & (1u << (perk & 31))) != 0),
                        "authored variant perks use registered index, including upper word");
                uint attachmentTable = z.U32(asset.Header + L.WeaponVariantDef.attachments);
                const int attachmentCount = 63; // Load_WeaponAttachmentPtrArray authored pointer count.
                for (uint attachmentIndex = 1; attachmentTable != 0 && attachmentIndex < attachmentCount; ++attachmentIndex)
                {
                    uint attachment = z.U32(attachmentTable + attachmentIndex * 4);
                    if (attachment == 0) continue;
                    uint attachedWeapon = index | (attachmentIndex << 8);
                    for (int perk = 0; perk < 64; ++perk)
                    {
                        uint word = (uint)(perk >> 5) * 4, bit = 1u << (perk & 31);
                        bool expected = ((z.U32(asset.Header + 0x248 + word) | z.U32(attachment + 0xfc + word)) & bit) != 0;
                        Check(LuiCod.VisWeaponHasPerk(attachedWeapon, perk) == expected, "authored leading attachment contributes visibility perks");
                        Check(LuiCod.VisWeaponHasPerk(index | (attachmentIndex << 14), perk) == ((z.U32(asset.Header + 0x248 + word) & bit) != 0),
                            "visibility attachment walk stops at first unselected field");
                    }
                }
                Check(LuiCod.CG_IsADSJavelin_desc(cg, ps) == (z.I32(def + 0x598) == 1), "authored ADS Javelin test reads overlay interface");
                ps.fWeaponPosFrac = .999f;
                Check(!LuiCod.CG_IsADSJavelin_desc(cg, ps), "Javelin HUD requires exactly full ADS");
                ps.weaponstate = 0x16; ps.weapFlags = 2;
                Check(LuiCod.VisViewmodelWeapon(cg, ps) == 1, "offhand start selects replicated offhand weapon");
                ps.weaponstate = 0x1d;
                Check(LuiCod.VisViewmodelWeapon(cg, ps) == 1, "offhand end selects replicated offhand weapon");
                ps.weaponstate = 0x1e;
                Check(LuiCod.VisViewmodelWeapon(cg, ps) == index, "offhand range is inclusive 0x16 through 0x1d");
                ps.weaponstate = 0x13; ps.weapFlags = 0;
                bool melee = z.U8(def + L.WeaponDef.bHasBayonet) != 0 || z.U8(def + L.WeaponDef.bUseAsMelee) != 0;
                Check(LuiCod.VisViewmodelWeapon(cg, ps) == (melee ? index : 2), "melee start respects authored bayonet or melee weapon");
                ps.weaponstate = 0x15;
                Check(LuiCod.VisViewmodelWeapon(cg, ps) == index, "melee end restores held weapon");
                ps.weaponstate = 0; ps.fWeaponPosFrac = 1;
                if (z.U32(def + 0x594) == 0 && z.U32(asset.Header + L.WeaponVariantDef.overlayMaterial) == 0)
                {
                    Check(!LuiCod.CG_IsScoped_desc(cg, ps), "ordinary fully ADS weapon without authored overlay remains unscoped");
                    ++unscoped;
                }
                else
                {
                    foreach (bool entering in new[] { false, true })
                    {
                        cg.positionToAds = entering;
                        float frac = z.F32(asset.Header + (entering ? 0x230u : 0x234u));
                        foreach (float ads in new[] { 0f, .2f, .5f, .9f, 1f })
                        {
                            ps.fWeaponPosFrac = ads;
                            float zoom = ads - (1f - frac); if (zoom > 0) zoom /= frac;
                            Check(LuiCod.CG_IsScoped_desc(cg, ps) == (ads != 0 && zoom > .01f), "authored scoped ADS transition uses direction-specific zoom threshold");
                        }
                    }
                }
                var copy = new LuiCodPlayerState(); ps.thirdPerson_desc = 1; ps.float5dc_desc = .375f; copy.CopyFrom(ps);
                Check(copy.offHandWeapon == ps.offHandWeapon && copy.meleeWeapon == ps.meleeWeapon &&
                    copy.fWeaponPosFrac == ps.fWeaponPosFrac && copy.thirdPerson_desc == 1 && copy.float5dc_desc == .375f,
                    "owned snapshot copies offhand, melee and visibility inputs");
                ++variants;
            }
        }
        finally { engine.Weapons.bg_weaponVariantDefs[index] = old; engine.Weapons.bg_weaponAttachmentDefault = oldDefault; cg.positionToAds = oldAds; }
        Check(variants > 0 && unscoped > 0, "visibility regression exercises authored variants and ordinary unscoped ADS weapons");
        Console.WriteLine($"weapon visibility fixture: {variants} authored variants, {unscoped} unscoped");
    }

    static void CheckWeaponMetadataBindings(T6Client client, LuiCodEngine engine)
    {
        using var scope = client.Enter();
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        var memory = client.Host.Memory;
        bool Call(uint address, double? weapon, string? requested = null)
        {
            uint top = Hks.L_top(vm), savedBase = memory.U32(vm + HL.lua_State.@base);
            memory.W32(vm + HL.lua_State.@base, top);
            try
            {
                if (weapon.HasValue) Hks.hks_pushnumber(vm, (float)weapon.Value);
                if (requested != null) Hks.hks_pushlstring(vm, Encoding.ASCII.GetBytes(requested));
                int count = HksNatives.Call(address, vm);
                var result = Hks.getobj(Hks.L_top(vm) - 8);
                Check(count == 1 && result.t == Hks.HKS_TBOOLEAN, "weapon metadata binding returns one boolean");
                return result.v != 0;
            }
            finally { Hks.L_settop(vm, top); memory.W32(vm + HL.lua_State.@base, savedBase); }
        }
        string[] names = ["bullet", "grenade", "projectile", "binoculars", "gas", "bomb", "mine", "melee", "riotshield"];
        var database = engine.Assets!.Database;
        // This HUD harness does not spawn a server; source BG_ClearWeaponDef's default slot is installed explicitly.
        engine.Weapons.bg_weaponVariantDefs[0] = database.FindXAssetHeader(XAssetType.Weapon, "defaultweapon_mp");
        foreach (var asset in database.AssetsOfType(XAssetType.Weapon).GroupBy(asset =>
            database.Memory.I32(database.Memory.U32(asset.Header + L.WeaponVariantDef.weapDef) + L.WeaponDef.weapType)).Select(group => group.First()))
            _ = engine.Weapons.BG_GetWeaponForName(Encoding.Latin1.GetBytes(asset.Name), null);
        var seen = new HashSet<int>();
        for (uint index = 0; index < 256; ++index)
        {
            uint variant = engine.Weapons.BG_GetWeaponVariantDef(index);
            if (variant == 0) continue;
            uint def = engine.Assets!.Database.Memory.U32(variant + L.WeaponVariantDef.weapDef);
            int type = engine.Assets.Database.Memory.I32(def + L.WeaponDef.weapType);
            if ((uint)type >= names.Length || !seen.Add(type)) continue;
            for (int requested = 0; requested < names.Length; ++requested)
                Check(Call(0x00972db0, index, names[requested]) == (type == requested),
                    "registered weapon type name " + names[type] + " against " + names[requested]);
            Check(Call(0x00972db0, index + 65536.75, names[type]), "weapon binding truncates fraction and attachment bits");
            Check(!Call(0x00972db0, index, names[type].ToUpperInvariant()), "weapon type comparison remains case-sensitive");
            Check(!Call(0x00972db0, index), "missing requested weapon type returns false");
            Check(Call(0x00972e50, index + 256) == (engine.Assets.Database.Memory.I32(def + L.WeaponDef.overheatWeapon) != 0),
                "overheat binding reads authored DWORD and low-byte index");
        }
        Check(seen.Count > 1, "weapon binding checks cover multiple authored types");
        Check(!Call(0x00972db0, null), "missing weapon/type arguments use default weapon and NULL type");
    }

    static void CheckMigrationBinding(T6Client client, LuiCodEngine engine)
    {
        using var scope = client.Enter();
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        var memory = client.Host.Memory;
        int previous = engine.clientMigrationState;
        uint top = Hks.L_top(vm), savedBase = memory.U32(vm + HL.lua_State.@base);
        try
        {
            foreach (int state in new[] { 0, 1, 2, 3, -1 })
            foreach (bool controllerPresent in new[] { false, true })
            {
                Hks.L_settop(vm, top);
                memory.W32(vm + HL.lua_State.@base, top);
                if (controllerPresent) Hks.hks_pushnumber(vm, .75f);
                engine.clientMigrationState = state;
                int count = HksNatives.Call(0x00975810, vm);
                var result = Hks.getobj(Hks.L_top(vm) - 8);
                Check(count == 1 && result.t == Hks.HKS_TBOOLEAN && (result.v != 0) == (state != 0),
                    "source IsMigrating reads actual connection migration state and returns one boolean");
            }
        }
        finally
        {
            engine.clientMigrationState = previous;
            Hks.L_settop(vm, top);
            memory.W32(vm + HL.lua_State.@base, savedBase);
        }
    }

    // Publication fixture only: weapon math is independently compared with retail.
    sealed class FixtureWeaponQueries : ILuiCodHudWeaponQueries
    {
        static int Slot(LuiCodPlayerState ps, uint weapon) => Array.IndexOf(ps.heldWeapons, weapon);
        public int AmmoInClip(LuiCodPlayerState ps, uint weapon) => Slot(ps, weapon) is int i && i >= 0 ? ps.ammoInClip[i] : 0;
        public int AmmoReserve(LuiCodPlayerState ps, uint weapon) => Slot(ps, weapon) is int i && i >= 0 ? ps.ammoNotInClip[i] : 0;
        public int WeaponAmmo(LuiCodPlayerState ps, uint weapon) => AmmoInClip(ps, weapon) + AmmoReserve(ps, weapon);
        public int ClipSize(uint weapon) => 30;
        public bool IsDualWield(uint weapon) => false;
        public uint DualWeapon(uint weapon) => 0;
        public uint AltWeapon(uint weapon) => 0;
        public bool IsWeaponValid(LuiCodPlayerState ps, uint weapon) => Slot(ps, weapon) >= 0;
        public bool HasAttachment(uint weapon, int type) => false;
        public uint ClipWeapon(uint weapon) => weapon;
        public uint PoolWeapon(uint weapon) => weapon;
    }

    static void WeaponPublicationFixture(T6Client client, LuiCodEngine engine, ref int time)
    {
        using var scope = client.Enter();
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        HksObject Get(HksObject obj, string field)
        {
            Hks.L_push(vm, obj); Hks.hks_getfield(vm, -1, Encoding.ASCII.GetBytes(field));
            var value = Hks.getobj(Hks.L_top(vm) - 8); Hks.L_settop(vm, Hks.L_top(vm) - 16); return value;
        }
        HksObject Index(HksObject obj, int key) => Hks.hksH_getnum(obj.v, key);
        double Number(HksObject obj) => Hks.hks_tonumber_obj(vm, obj);
        string Text(HksObject obj)
        {
            Hks.L_push(vm, obj); uint ptr = Hks.hks_tolstring(vm, Hks.L_top(vm) - 8, out _);
            string text = ptr == 0 ? "" : Encoding.ASCII.GetString(client.Host.Memory.CString(ptr));
            Hks.L_settop(vm, Hks.L_top(vm) - 8); return text;
        }
        var globals = Hks.getobj(vm + HL.lua_State.gt);
        string rootName = Encoding.ASCII.GetString(client.Host.Memory.CString(LuiCod.LUI_CoD_GetRootNameForController(0)));
        var root = Get(Get(Get(globals, "LUI"), "roots"), rootName);
        var original = Get(root, "processEvent");
        var saved = new LuiCodPlayerState(); saved.CopyFrom(engine.cgArray!.nextSnap!.ps);
        var savedUi = new LuiCodPlayerState(); savedUi.CopyFrom(engine.cgArray.lastUIPlayerState);
        var savedSnap = engine.cgArray.snap;
        var oldQueries = engine.HudWeaponQueries;
        var database = engine.Assets!.Database;
        var fixtureAsset = database.AssetsOfType(XAssetType.Weapon).First(asset =>
        {
            if (database.Memory.U32(asset.Header + T6.Content.Loader.L.WeaponVariantDef.dpadIcon) == 0) return false;
            uint def = database.Memory.U32(asset.Header + T6.Content.Loader.L.WeaponVariantDef.weapDef);
            if (database.Memory.I32(def + T6.Content.Loader.L.WeaponDef.offhandSlot) != 0 || database.Memory.U8(def + 0x637) == 0) return false;
            uint parent = database.Memory.U32(def + T6.Content.Loader.L.WeaponDef.parentWeaponName);
            if (parent == 0) return false;
            int index = engine.Unlockables.BG_UnlockablesGetItemIndexFromRef(Encoding.Latin1.GetBytes(database.Memory.CString(parent)));
            return engine.Unlockables.BG_UnlockablesGetItemInfo(index, 0x009830d0) >= 0;
        });
        uint weapon = engine.Weapons.BG_GetWeaponForName(Encoding.Latin1.GetBytes(fixtureAsset.Name), null);
        Console.WriteLine("HUD publication fixture weapon=" + fixtureAsset.Name);
        uint material = engine.Weapons.BG_GetDpadIcon(weapon, out int ratio);
        var ps = engine.cgArray.nextSnap.ps;
        int itemIndex = engine.Unlockables.BG_UnlockablesGetItemIndexFromRef(Encoding.Latin1.GetBytes(engine.Assets!.Database.Memory.CString(
            engine.Assets.Database.Memory.U32(engine.Weapons.BG_GetWeaponDef(weapon) + T6.Content.Loader.L.WeaponDef.parentWeaponName))));
        int item = engine.Unlockables.BG_UnlockablesGetItemInfo(itemIndex, 0x009830d0);
        int oldGroup = engine.Unlockables.I32(item + BgUnlockables.item_group);
        short oldCost = engine.Unlockables.I16(item + BgUnlockables.item_momentumCost);
        byte oldFlags = engine.Unlockables.U8(item + BgUnlockables.item_flags);
        var seen = new HashSet<string>();
        int expectedClip = 7;
        var oldErrorSink = T6.Content.Lui.Lui.ErrorSink;
        T6.Content.Lui.Lui.ErrorSink = (context, error) => Console.WriteLine("HUD publication error: " + context + " " + error);
        const uint observer = 0x0f005a39;
        HksNatives.Register(observer, lua =>
        {
            var evt = Hks.getobj(Hks.hks_index2adr(lua, 2)); string name = Text(Get(evt, "name")); seen.Add(name);
            if (name == "hud_update_ammo")
                Check(Number(Get(evt, "ammoInClip")) == expectedClip && Number(Get(evt, "ammoStock")) == 23, "owned snapshot ammo event publishes clip and reserve");
            if (name == "hud_update_inventory_weapon")
                Check(Number(Get(evt, "ammo")) == expectedClip + 23 && Number(Get(evt, "weaponIndex")) == (weapon & 255) && Get(evt, "material").v == material,
                    "inventory event publishes held weapon ammo, index and zone material");
            if (name == "hud_update_actionslots")
            {
                var slot = Index(Get(evt, "actionSlotData"), 1);
                Check(Number(Get(slot, "ammo")) == expectedClip + 23 && Get(slot, "material").v == material,
                    "action-slot indexed table publishes held weapon ammo and material");
            }
            if (name == "hud_update_rewards")
            {
                var reward = Index(evt, 1);
                if (reward.t == Hks.HKS_TNIL) { Check(false, "reward event contains a group-19 indexed entry"); return 0; }
                Check(Number(Get(reward, "momentumCost")) == 725 && Number(Get(reward, "quantity")) == 2 && Number(Get(reward, "slotIndex")) == 0 && Number(Get(reward, "ammo")) == expectedClip + 23,
                    "reward indexed table publishes group-19 momentum, packed quantity, original slot and ammo");
            }
            return 0;
        }, "HUD owned snapshot weapon publication fixture");
        try
        {
            Check(weapon != 0 && material != 0 && item >= 0, "publication fixture uses a registered nonzero zone weapon and authored material");
            engine.HudWeaponQueries = new FixtureWeaponQueries();
            ps.weapon = ps.inventoryWeapon = ps.heldWeapons[0] = weapon; ps.ammoInClip[0] = 7; ps.ammoNotInClip[0] = 23;
            ps.actionSlotType[0] = 1; ps.actionSlotWeapon[0] = weapon;
            engine.Unlockables.W32(item + BgUnlockables.item_group, 19); engine.Unlockables.W16(item + BgUnlockables.item_momentumCost, 725);
            engine.Unlockables.W8(item + BgUnlockables.item_flags, (oldFlags & ~24) | 16);
            Hks.L_push(vm, root); Hks.hks_pushcclosure(vm, observer, 0, "publication_fixture"u8.ToArray(), 0);
            Hks.hks_setfield(vm, -2, "processEvent"u8); Hks.L_settop(vm, Hks.L_top(vm) - 8);
            Hks.hks_pushcclosure(vm, 0x00972f90, 0, "ForceHUDRefresh"u8.ToArray(), 0);
            Check(Hks.hksi_lua_pcall(vm, 0, 0, 0) == 0, "nonzero weapon ForceHUDRefresh returns without a weapon table trap");
            for (int i = 0; i < 12; ++i) client.Frame(time += 16);
            Console.WriteLine("HUD publication events=" + string.Join(",", seen));
            Check(new[] { "hud_update_weapon_select", "hud_update_weapon", "hud_update_ammo", "hud_update_rewards", "hud_update_actionslots", "hud_update_inventory_weapon", "hud_update_offhand" }.All(seen.Contains),
                "nonzero weapon force refresh delivers every weapon publication event to the real LUI root");
            var previous = new LuiCodSnapshot(); previous.CopyFrom(engine.cgArray.nextSnap);
            engine.cgArray.snap = previous;
            engine.cgArray.lastUIPlayerState.CopyFrom(ps);
            expectedClip = ps.ammoInClip[0] = 6;
            seen.Clear();
            LuiCod.CG_UpdateHUD(0, false);
            Check(seen.Contains("hud_update_ammo") && seen.Contains("hud_update_actionslots_ammo") &&
                !seen.Contains("hud_update_weapon_select"),
                "subsequent owned snapshot clip change refreshes ammo and slot ammo without reselection");
            Check(engine.cgArray.lastUIPlayerState.ammoInClip[0] == 6,
                "HUD transition retains its own previous ammo state");
            seen.Clear();
            LuiCod.CG_UpdateHUD(0, false);
            Check(!seen.Any(name => name.StartsWith("hud_update_ammo", StringComparison.Ordinal) ||
                name is "hud_update_weapon_select" or "hud_update_rewards" or "hud_update_actionslots" or "hud_update_actionslots_ammo"),
                "unchanged owned weapon snapshot does not republish weapon or ammo events");
        }
        finally
        {
            engine.HudWeaponQueries = oldQueries; engine.cgArray.nextSnap.ps.CopyFrom(saved);
            engine.cgArray.snap = savedSnap; engine.cgArray.lastUIPlayerState.CopyFrom(savedUi);
            T6.Content.Lui.Lui.ErrorSink = oldErrorSink;
            engine.Unlockables.W32(item + BgUnlockables.item_group, oldGroup); engine.Unlockables.W16(item + BgUnlockables.item_momentumCost, oldCost);
            engine.Unlockables.W8(item + BgUnlockables.item_flags, oldFlags);
            Hks.L_push(vm, root); Hks.L_push(vm, original); Hks.hks_setfield(vm, -2, "processEvent"u8); Hks.L_settop(vm, Hks.L_top(vm) - 8);
        }
    }

    static void CheckInitialQueuedMenu(string install, string language, string map)
    {
        // This is an independent client startup. Its database and receipt
        // journal must share that lifetime, rather than accumulating the first
        // fixture client's map replacement without its production sound owner.
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        var reports = new List<string>();
        using var client = new T6Client(ui, language, 1280, 720, reports.Add, new AssetLevelHost(database));
        int time = 1000;
        for (int f = 0; f < 3; ++f) client.Frame(time += 16);
        client.AddConsoleCommand("map " + map); client.Frame(time += 16);
        for (int f = 0; f <= 20; ++f) { client.LoadedFraction = f / 20f; client.Frame(time += 250); }
        var engine = client.ClientEngine;
        using (client.Enter()) engine.Weapons.BG_ClearWeaponDef();
        var hud = new LuiCodCgameHudState(engine); client.CgameSource = hud;
        string[] state = new string[0xaf6]; Array.Fill(state, "");
        state[0] = "\\g_gametype\\tdm\\mapname\\" + map + "\\com_maxclients\\18";
        state[3] = "16"; state[0x80a + 2] = "changeclass"; state[0x1e8 + 5] = "close_all_ingame_menus"; state[0x1e8 + 6] = "open_ingame_menu";
        hud.ReceiveGamestate(state, 0);
        // Reliable order is preserved: config precache, main menu, notification, then actual script popup.
        hud.ReceiveServerCommand("2 2060 changeclass");
        hud.ReceiveServerCommand("^ 12 class");
        hud.ReceiveServerCommand("D 5 0");
        hud.ReceiveServerCommand("N 2");
        hud.ReceiveServerCommand("D 6 1 2"); // PlayerCmd_OpenMenu's second command opens the shipped patch HUD selector.
        var snapshot = new LuiCodSnapshotMessage { serverTime = 1000, serverCommandSequence = 5 };
        snapshot.clients.Add(new LuiCodClientStateMessage { clientIndex = 0, team = 1,
            name = "Player"u8.ToArray(), clientUIVisibilityFlags = 1 });
        snapshot.ps.pm_type = 5; // Spectator, still awaiting the real class selection; fixture does not answer it.
        hud.ReceiveSnapshot(snapshot);
        var events = new List<(string Name, string Menu, int Unpausable)>();
        using (client.Enter())
        {
            uint L = T6.Content.Lui.Lui.LUI_luaVM;
            HksObject Get(HksObject obj, string field)
            {
                Hks.L_push(L, obj); Hks.hks_getfield(L, -1, Encoding.ASCII.GetBytes(field));
                var result = Hks.getobj(Hks.L_top(L) - 8); Hks.L_settop(L, Hks.L_top(L) - 16); return result;
            }
            string Text(HksObject obj)
            {
                Hks.L_push(L, obj); uint at = Hks.hks_tolstring(L, Hks.L_top(L) - 8, out _);
                string text = at != 0 ? Encoding.ASCII.GetString(client.Host.Memory.CString(at)) : "";
                Hks.L_settop(L, Hks.L_top(L) - 8); return text;
            }
            var globals = Hks.getobj(L + HL.lua_State.gt);
            var roots = Get(Get(globals, "LUI"), "roots");
            string rootName = Encoding.ASCII.GetString(client.Host.Memory.CString(LuiCod.LUI_CoD_GetRootNameForController(0)));
            var root = Get(roots, rootName);
            var original = Get(root, "processEvent");
            // Transparent observer: the retail Lua processEvent still performs all menu construction and handling.
            Hks.L_push(L, root); Hks.L_push(L, original); Hks.hks_setfield(L, -2, "fixtureOriginalProcessEvent"u8);
            const uint observerAddress = 0x0f005a31;
            HksNatives.Register(observerAddress, vm =>
            {
                var receiver = Hks.getobj(Hks.hks_index2adr(vm, 1));
                var evt = Hks.getobj(Hks.hks_index2adr(vm, 2));
                var unpausable = Get(evt, "unpausable");
                Hks.L_push(vm, unpausable);
                int unpausableValue = (int)Hks.hks_tonumber_obj(vm, Hks.L_top(vm) - 8);
                Hks.L_settop(vm, Hks.L_top(vm) - 8);
                events.Add((Text(Get(evt, "name")), Text(Get(evt, "menuName")), unpausableValue));
                Hks.L_push(vm, original); Hks.L_push(vm, receiver); Hks.L_push(vm, evt);
                if (Hks.hksi_lua_pcall(vm, 2, 0, 0) != 0)
                    throw new InvalidOperationException("Initial menu fixture original processEvent: " + Text(Hks.getobj(Hks.L_top(vm) - 8)));
                return 0;
            }, "initial menu event observer");
            Hks.hks_pushcclosure(L, observerAddress, 0, "initial_menu_observer"u8.ToArray(), 0);
            Hks.hks_setfield(L, -2, "processEvent"u8); Hks.L_settop(L, Hks.L_top(L) - 8);
        }
        client.FirstSnapshot();
        Check(Encoding.ASCII.GetString(engine.cgsArray!.gametype).TrimEnd('\0') == "tdm",
            "actual serverinfo hydrates the active client's fixed gametype buffer at cgame initialization");
        // The shipped root processes a bounded number of queued events per ordinary layout frame.
        // Let that normal queue advance; do not retry menu commands or force event/gate state.
        for (int f = 0; f < 120; ++f) client.Frame(time += 33);
        int first = events.FindIndex(e => e.Name == "first_snapshot");
        int notify = events.FindIndex(e => e.Name == "close_all_ingame_menus");
        int popup = events.FindIndex(e => e.Name == "popup_script_menu" && e.Menu == "changeclass");
        int open = events.FindIndex(e => e.Name == "open_ingame_menu");
        Check(first >= 0 && notify > first && popup > notify && open > popup,
            "retail initial snapshot ordering: first_snapshot creates HUD before queued D and N, preserving reliable order");
        Check(engine.cgsArray!.serverCommandSequence == 5 &&
            Encoding.ASCII.GetString(engine.cgArray!.scriptMainMenu) == "class",
            "initial hydration retains the ordered config/main-menu/notification/popup commands without replay or loss");
        string[] menus;
        using (client.Enter())
            menus = Enumerable.Range(0, 16).Select(i => Encoding.ASCII.GetString(client.Host.Memory.CString(
                T6.Content.Lui.Lui.LUI_openedMenuData(i) + HL.LUIOpenedMenuData.name))).Where(n => n.Length > 0).ToArray();
        Console.WriteLine("initial menu fixture events=" + string.Join(",", events.Select(e => e.Name)) +
            " opened=" + string.Join(",", menus) + " keyCatchers=" + client.KeyCatchers.ToString("x"));
        foreach (string report in reports) Console.WriteLine("initial menu fixture: " + report);
        Check(menus.Any(n => n.Contains("class", StringComparison.OrdinalIgnoreCase)) && (client.KeyCatchers & 0x10) != 0,
            "initial queued class popup survives HUD creation and owns gameplay input until selection");
        Check(!reports.Any(r => r.Contains("LUI_CoD trap", StringComparison.Ordinal) ||
            r.Contains("LUI error:", StringComparison.Ordinal) || r.Contains("raised ", StringComparison.Ordinal)),
            "initial queued class selector completes ordinary layout without a Lua trap or frame exception");
        // The client takes the actual class-selection input, then receives the
        // authoritative server close command and spawned snapshot. Do not clear
        // catchers or the Lua controller lock to manufacture a clean menu state.
        client.Key(0x0d, true); client.Key(0x0d, false);
        for (int f = 0; f < 120; ++f) client.Frame(time += 33);
        hud.ReceiveServerCommand("@");
        var spawned = new LuiCodSnapshotMessage { serverTime = 1050, serverCommandSequence = 6 };
        spawned.clients.Add(new LuiCodClientStateMessage { clientIndex = 0, team = 1,
            name = "Player"u8.ToArray(), clientUIVisibilityFlags = 1 });
        spawned.ps.pm_type = 0;
        hud.ReceiveSnapshot(spawned);
        for (int f = 0; f < 120; ++f) client.Frame(time += 33);
        int reportStart = reports.Count, eventStart = events.Count;
        try { passed_ += MatchMenuInputChecks.RunAuthored(client, ref time); }
        catch (InvalidOperationException)
        {
            foreach (string report in reports.Skip(reportStart)) Console.WriteLine("authored menu fixture: " + report);
            Console.WriteLine("authored menu fixture events=" + string.Join(",", events.Skip(eventStart).Select(e => e.Name + ":" + e.Menu)));
            throw;
        }
        string[] guardReports = reports.Skip(reportStart).Where(r => r.Contains("LUI_CoD trap", StringComparison.Ordinal) ||
            r.Contains("LUI error:", StringComparison.Ordinal) || r.Contains("raised ", StringComparison.Ordinal)).ToArray();
        foreach (string report in guardReports) Console.WriteLine("authored menu guard: " + report);
        Check(guardReports.Length == 0,
            "authored scoreboard and pause finish complete ordinary frames without native guards or Lua errors");
        Check(events.Skip(eventStart).Any(e => e.Name == "open_ingame_menu" && e.Unpausable == 1),
            "intrinsic Escape source event explicitly marks live MP popup unpausable");
    }

    static void CheckGameMessageRendering(T6Client client)
    {
        using var scope = client.Enter();
        var engine = client.ClientEngine;
        var messages = engine.gameMessageWindows[0];
        messages.Clear();
        byte[] owned = "^2Hello wrapped message with several words"u8.ToArray();
        engine.AddGameMessage(0, 0, owned, 1, 0x1c7, 2000);
        owned[2] = (byte)'X';
        Check(messages[0].Text[2] == 'H', "message window owns a copy independent of the translating scratch buffer");
        uint font = T6.Content.Lui.Lui.R_RegisterFont("fonts/720/smallFont"u8, 3);
        float width = T6.Content.Lui.Lui.R_TextWidthLocal_desc(0, "Hello wrapped"u8, -1, font);
        var lines = LuiCod.WrapGameMessage(0, messages[0].Text, font, width).ToArray();
        Check(lines.Length > 1 && lines.All(line => T6.Content.Lui.Lui.R_TextWidthLocal_desc(0, line, -1, font) <= width) &&
            lines.Skip(1).All(line => line.AsSpan(0, 2).SequenceEqual("^2"u8)),
            "font-measured wrapping preserves the active color across every continuation line");
        var utf8 = LuiCod.WrapGameMessage(0, Encoding.UTF8.GetBytes("éééééé"), font, 1).ToArray();
        var strictUtf8 = new UTF8Encoding(false, true);
        Check(utf8.Length == 6 && utf8.All(line => strictUtf8.GetString(line).TrimStart('^', '7') == "é"),
            "long-word wrapping keeps each UTF-8 glyph intact");
        var mem = client.Host.Memory;
        uint root = mem.SysAlloc((uint)HL.LUIElement.Size, 16, "game message test root");
        uint element = mem.SysAlloc((uint)HL.LUIElement.Size, 16, "game message test element");
        var priorTexts = T6.Content.Lui.Lui.DebugDrawnTexts;
        var drawn = new List<string>();
        int priorTime = engine.cgArray!.time;
        try
        {
            mem.WF32(root + HL.LUIElement.right, 1280); mem.WF32(root + HL.LUIElement.bottom, 720);
            mem.W32(element + HL.LUIElement.font, font);
            mem.WF32(element + HL.LUIElement.globalLeft, 100);
            mem.WF32(element + HL.LUIElement.globalRight, 100 + width);
            mem.WF32(element + HL.LUIElement.globalBottom, 200);
            mem.WF32(element + HL.LUIElement.red, 1); mem.WF32(element + HL.LUIElement.green, 1);
            mem.WF32(element + HL.LUIElement.blue, 1); mem.WF32(element + HL.LUIElement.alpha, 1);
            engine.cgArray.time = 2300; // Beyond source fade-in/scroll time, before exclusive end.
            T6.Content.Lui.Lui.DebugDrawnTexts = drawn;
            client.Sink.BeginFrame(client.DisplayWidth, client.DisplayHeight);
            LuiCod.LUIElement_Console_RenderGameMessages_desc(0, element, root, 1, 0);
            client.Sink.ExecuteFrame();
            Check(drawn.Count == Math.Min(lines.Length, 4) && client.Sink.Draws.Any(d => d.Texture?.FontCoverage == true),
                "stored message lines emit real immediate font geometry through the game-message render callback");
            drawn.Clear(); engine.cgArray.time = 3000;
            LuiCod.LUIElement_Console_RenderGameMessages_desc(0, element, root, 1, 0);
            Check(messages.Count == 0 && engine.gameMessageWindowActiveLines[0] == 0 && drawn.Count == 0,
                "Con_CullFinishedLines removes messages at their exclusive end time and stops drawing");

            // Obituary inline icon (^H and flipped ^I) width measurement, single-line wrapping, and quad rendering.
            int fontHeight = engine.Assets!.Database.Memory.I32(font + L.Font_s.pixelHeight);
            int deathWidth = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("cl_deathMessageWidth"u8));
            byte[] obitNormal = LuiCodCgameHudState.FormatDeathMessage(
                "Attacker"u8.ToArray(), (byte)'8', "Victim"u8.ToArray(), (byte)'9',
                "hud_obit_death_suicide", 1.4f, 1.4f, false, ""u8.ToArray());
            byte[] obitFlipped = LuiCodCgameHudState.FormatDeathMessage(
                "Attacker"u8.ToArray(), (byte)'8', "Victim"u8.ToArray(), (byte)'9',
                "hud_obit_death_suicide", 2.8f, 1.4f, true, ""u8.ToArray());
            var obitNormalLines = LuiCod.WrapGameMessage(0, obitNormal, font, deathWidth).ToArray();
            var obitFlippedLines = LuiCod.WrapGameMessage(0, obitFlipped, font, deathWidth).ToArray();
            Check(obitNormalLines.Length == 1 && obitFlippedLines.Length == 1,
                "formatted obituary strings with ^H and ^I inline icons stay on 1 line at cl_deathMessageWidth");
            int textOnlyWidth = T6.Content.Lui.Lui.R_TextWidthLocal_desc(0, "^8Attacker^7  ^9Victim"u8, -1, font);
            int rawShaderNameWidth = T6.Content.Lui.Lui.R_TextWidthLocal_desc(0, "^8Attacker^7 hud_obit_death_suicide ^9Victim"u8, -1, font);
            byte[] iconToken = LuiCodCgameHudState.EncodeMessageIcon("hud_obit_death_suicide", 1.4f, 1.4f, false);
            int expectedIconWidth = T6.Content.Lui.Lui.R_EscapeWidth(iconToken[2], font);
            T6.Content.Lui.Lui.LUI_GetTextDimensions_desc(0, obitNormalLines[0], font, fontHeight, out _, out _, out float measuredRight, out _, -1);
            Check(MathF.Abs(measuredRight - (textOnlyWidth + expectedIconWidth)) < 0.01f && measuredRight < rawShaderNameWidth,
                "LUI_GetTextDimensions_desc measures ^H inline icon by escape width rather than raw shader name length");
            messages.Clear();
            engine.AddGameMessage(0, 0, obitNormal, 5, 0, 4000);
            engine.AddGameMessage(0, 0, obitFlipped, 5, 0, 4000);
            mem.WF32(element + HL.LUIElement.globalRight, 100 + deathWidth);
            engine.cgArray.time = 4300;
            drawn.Clear();
            client.Sink.BeginFrame(client.DisplayWidth, client.DisplayHeight);
            LuiCod.LUIElement_Console_RenderGameMessages_desc(0, element, root, 1, 0);
            client.Sink.ExecuteFrame();
            Check(drawn.Count == 2 && engine.gameMessageWindowActiveLines[0] == 2,
                "two obituary messages with ^H and ^I icons render as 2 lines total without false wrapping");
            Check(client.Sink.Draws.Any(d => d.Texture?.FontCoverage == true) &&
                  client.Sink.Draws.Any(d => d.Material == "hud_obit_death_suicide"),
                "LuiCanvasRenderSink emits both font-coverage glyph quads and the inline obituary icon material quad");
            messages.Clear();

            for (int i = 0; i < 140; ++i) engine.AddGameMessage(0, 0, "Bounded"u8.ToArray(), 1, 0, 4000);
            Check(messages.Count == 128 && messages.Sum(m => m.Text.Length) <= 4096,
                "managed console message storage remains bounded under repeated server messages");
            messages.Clear(); engine.gameMessageWindowActiveLines[0] = 0;
        }
        finally
        {
            engine.cgArray.time = priorTime;
            T6.Content.Lui.Lui.DebugDrawnTexts = priorTexts;
            mem.SysFree(element); mem.SysFree(root);
        }
    }

    static void CheckCompassStateCopy()
    {
        var incoming = new LuiCodPlayerState { weaponstate = 7, radarEnabled = 1,
            locationSelectionInfo = 123, compassPlayerInfo = 456 };
        incoming.origin[0] = 25;
        incoming.origin[1] = -50;
        incoming.origin[2] = 75;
        incoming.perks[0] = 0x80000001;
        incoming.perks[1] = 0x100;
        var copy = new LuiCodPlayerState();
        copy.CopyFrom(incoming);
        incoming.origin[0] = 999;
        incoming.perks[0] = 0;
        Check(copy.origin.SequenceEqual(new float[] { 25, -50, 75 }) &&
              copy.perks.SequenceEqual(new uint[] { 0x80000001, 0x100 }),
              "compass origin and perk arrays are copied without sharing ownership");
        Check(copy.weaponstate == 7 && copy.radarEnabled == 1 &&
              copy.locationSelectionInfo == 123 && copy.compassPlayerInfo == 456,
              "player-state snapshots preserve all compass scalar fields");
    }

    static void CheckLocalMinimapOrigin(T6Client client)
    {
        var source = new GameStateCgameSource();
        var snapshot = new LuiCodSnapshot();
        var cg = new LuiCodCgame();
        var origin = new Vector3(1234, -567, 80);
        source.SetLocalPlayerOrigin(origin);
        source.ApplyLocalPlayerOrigin(snapshot, cg, true);
        Check(snapshot.ps.origin.SequenceEqual(new[] { origin.X, origin.Y, origin.Z }) &&
              !cg.Unsourced.Contains("predictedPlayerState.origin"), "the standalone HUD receives the simulated local foot origin");
        using (client.Enter())
        {
            foreach (float degrees in new[] { 0f, 90f, 180f, 270f })
            {
                float radians = degrees * (MathF.PI / 180);
                var yaw = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
                cg.refdefVieworg[0] = origin.X;
                cg.refdefVieworg[1] = origin.Y;
                bool clipped = T6.Content.Lui.Lui.LUIX_CompassPlayerWorldPos(cg, 0, 180, 120, yaw,
                    snapshot.ps.origin[0], snapshot.ps.origin[1], out float x, out float y);
                Check(!clipped && x == 0 && y == 0, $"local minimap arrow stays centred at yaw {degrees}");
            }
        }
        source.ApplyLocalPlayerOrigin(snapshot, cg, false);
        Check(snapshot.ps.origin.All(v => v == 0) && cg.Unsourced.Contains("predictedPlayerState.origin"),
            "no pawn clears the reused snapshot origin and marks it unsourced");
        source.ApplyLocalPlayerOrigin(snapshot, cg, true);
        Check(snapshot.ps.origin.All(v => v == 0) && cg.Unsourced.Contains("predictedPlayerState.origin"),
            "a new pawn cannot inherit the previous pawn's origin before its first publish");
        source.SetLocalPlayerOrigin(origin);
        source.ResetLocalPlayer();
        source.ApplyLocalPlayerOrigin(snapshot, cg, true);
        Check(snapshot.ps.origin.All(v => v == 0) && cg.Unsourced.Contains("predictedPlayerState.origin"),
            "map travel clears the previous local player origin before the next publish");
        source.SetLocalPlayerOrigin(Vector3.Zero);
        source.ApplyLocalPlayerOrigin(snapshot, cg, true);
        Check(!cg.Unsourced.Contains("predictedPlayerState.origin"), "a valid world-zero origin is sourced");
    }

    static void CheckStandaloneMinimap(XAssetDatabase db, string map, T6Client client, T6UiAssets ui)
    {
        var aspectDvars = new Dvars();
        Check(T6UiAssets.ComHashString("scr_RequiredMapAspectratio") == T6StandaloneMinimap.AspectDvarHash,
            "loaded _load.gsc aspect hash names scr_RequiredMapAspectratio");
        Check(T6StandaloneMinimap.ResolveAspect(aspectDvars) == 1 &&
              Encoding.Latin1.GetString(Dvars.Dvar_GetVariantString(aspectDvars.Dvar_FindMalleableVar(T6StandaloneMinimap.AspectDvarHash))) == "1",
            "absent map aspect initializes the owned dvar to the retail script's string 1");
        aspectDvars.Dvar_SetFromStringByName("scr_RequiredMapAspectratio"u8, ""u8);
        Check(T6StandaloneMinimap.ResolveAspect(aspectDvars) == 1, "empty map aspect receives the retail script default");
        aspectDvars.Dvar_SetFromStringByName("scr_RequiredMapAspectratio"u8, "0"u8);
        Check(T6StandaloneMinimap.ResolveAspect(aspectDvars) == 0, "explicit zero map aspect remains disabled");
        aspectDvars.Dvar_SetFromStringByName("scr_RequiredMapAspectratio"u8, "2"u8);
        Check(T6StandaloneMinimap.ResolveAspect(aspectDvars) == 2, "nonempty map aspect override survives initialization");
        Check(T6StandaloneMinimap.ResolveAspect(new Dvars()) == 1, "a new owned dvar system cannot inherit the previous aspect override");
        bool supported = T6StandaloneMinimap.TryCreate(db, map, 0, out string north, out string config, out string reason);
        Check(supported, "standalone minimap uses the retail map main and corner entities: " + reason);
        if (map == "mp_raid" && supported)
        {
            Check(north == "0" && config == "\"compass_map_mp_raid\" 5168.000000 5352.000000 -992.000000 472.000000",
                "Raid standalone minimap material, north and bounds match its loaded script and authored corners");
            Check(T6StandaloneMinimap.TryCreate(db, map, T6StandaloneMinimap.ResolveAspect(new Dvars()),
                      out _, out string squareConfig, out _) &&
                  squareConfig == "\"compass_map_mp_raid\" 5168.000000 5992.000000 -992.000000 -168.000122",
                "the retail default expands Raid's shorter dimension around its authored centre");
            var squareBounds = T6StandaloneMinimap.Bounds(new Vector2(5168, 5352), new Vector2(-992, 472), 0, 1);
            Check(BitConverter.SingleToInt32Bits(squareBounds.LowerRight.Y) == unchecked((int)0xc3280008),
                "Raid aspect expansion retains script float rounding instead of forcing the ideal -168 corner");
            // Independent authored landmarks: GfxWorld placements/vertices, not the
            // minimap_corner entities. Pixel regions were surveyed in the original
            // 512x512 compass image; the old aspect-zero path misses them horizontally.
            var world = T6WorldExtractor.Extract(db.Zones.Single(z => z.Name == map), map);
            Vector2 Pixel(Vector3 p) => new((5992 - p.Y) / 6160 * 512, (5168 - p.X) / 6160 * 512);
            Vector2 fountain = Pixel(world.StaticMeshInstances.Single(i => i.Mesh == "mlv/p6_raid_fountain_sculpture_lrg").Origin);
            Check(Vector2.Distance(fountain, new Vector2(355.5f, 243.5f)) < 2,
                "the authored fountain placement registers with the original compass courtyard centre");
            Vector2 goal = Pixel(world.StaticMeshInstances.Single(i => i.Mesh == "com_basketball_goal").Origin);
            Check(goal.X is > 108 and < 123 && goal.Y is > 381 and < 395,
                "the authored basketball goal registers inside the original compass court");
            var water = world.Surfaces.Where(s => s.Material == "wpc/water_pool_mp_raid")
                .SelectMany(s => world.Indices.Skip((int)s.FirstIndex).Take((int)s.IndexCount))
                .Select(i => world.Vertices[(int)i].Position).Select(Pixel).ToArray();
            Check(Math.Abs(water.Min(p => p.X) - 97.68f) < 1 && Math.Abs(water.Max(p => p.X) - 155.93f) < 1,
                "the independently loaded pool edges register with the original compass water region");
            uint material = db.AssetsOfType(XAssetType.Material).Single(e => e.Name == "compass_map_mp_raid").Header;
            var texture = ui.MaterialAt(material).Textures.Single(t => t.NameHash == 0xa0ab1041); // retail UI colorMap (semantic 0)
            var pixels = ui.DecodeImage(texture.ImageName);
            Check(pixels is { Width: > 1, Height: > 1 } && pixels.Rgba.Length == pixels.Width * pixels.Height * 4 &&
                pixels.Rgba.Distinct().Take(3).Count() >= 3, "the script's minimap material binds a decoded map image");
            Check(client.Sink.Draws.Any(d => d.Material == "compass_map_mp_raid" && d.Texture?.Image == texture.ImageName),
                "the compass emits a draw bound to the actual minimap image");
            var script = db.AssetsOfType(XAssetType.ScriptParseTree).Single(e => e.Name == "maps/mp/mp_raid.gsc");
            byte[] malformed = db.Memory.Span(db.Memory.U32(script.Header + L.ScriptParseTree.buffer),
                db.Memory.I32(script.Header + L.ScriptParseTree.len)).ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(0x18, 4), (uint)malformed.Length - 2);
            bool invalidFixup = false;
            try { T6StandaloneMinimap.ReadMaterial(T6.Content.Gsc.GscObj.Parse(malformed)); }
            catch (InvalidDataException) { invalidFixup = true; }
            Check(invalidFixup, "malformed material fixup rejects cleanly before reading outside the script");
            var cg = new LuiCodCgame();
            cg.compassNorth[0] = 1;
            cg.compassMapUpperLeft[0] = 5168;
            cg.compassMapUpperLeft[1] = 5352;
            cg.compassMapWorldSize[0] = 4880;
            cg.compassMapWorldSize[1] = 6160;
            using (client.Enter())
            {
                T6.Content.Lui.Lui.LUIX_CompassPlayerWorldPos(cg, 1, 200, 100, Vector2.UnitX,
                    5168, 5352, out float ulx, out float uly);
                T6.Content.Lui.Lui.LUIX_CompassPlayerWorldPos(cg, 1, 200, 100, Vector2.UnitX,
                    -992, 472, out float lrx, out float lry);
                Check(ulx == -100 && uly == -50 && lrx == 100 && lry == 50,
                    "authored Raid corners project to opposite full-map corners");
            }
        }
        foreach (float yaw in new[] { 0f, 45f, 90f, 180f, 270f })
        {
            float radians = yaw * BitConverter.Int32BitsToSingle(0x3c8efa35);
            var n = new Vector2((float)Math.Cos(radians), (float)Math.Sin(radians));
            var w = new Vector2(-n.Y, n.X);
            Vector2 center = new(125, -260);
            Vector2 c0 = center + n * 100 + w * 200, c1 = center - n * 100 - w * 200;
            var a = T6StandaloneMinimap.Bounds(c0, c1, yaw, 0);
            var b = T6StandaloneMinimap.Bounds(c1, c0, yaw, 0);
            Check(Vector2.Distance(a.UpperLeft, b.UpperLeft) < 0.001f && Vector2.Distance(a.LowerRight, b.LowerRight) < 0.001f,
                $"minimap corner order does not change bounds at north yaw {yaw}");
            Check(Vector2.Dot(a.UpperLeft - a.LowerRight, n) > 0 && Vector2.Dot(a.UpperLeft - a.LowerRight, w) > 0,
                $"minimap north/east extents stay positive at north yaw {yaw}");
            foreach (float aspect in new[] { 1f, 4f })
            {
                var expanded = T6StandaloneMinimap.Bounds(c0, c1, yaw, aspect);
                float ratio = Vector2.Dot(expanded.UpperLeft - expanded.LowerRight, w) /
                    Vector2.Dot(expanded.UpperLeft - expanded.LowerRight, n);
                Check(Math.Abs(ratio - aspect) < 0.001f && Vector2.Distance((expanded.UpperLeft + expanded.LowerRight) * 0.5f, center) < 0.001f,
                    $"aspect {aspect} expansion keeps authored centre at north yaw {yaw}");
            }
        }
        foreach (var (c0, c1, yaw, aspect) in new[]
        {
            (Vector2.Zero, Vector2.Zero, 0f, 0f),
            (Vector2.Zero, Vector2.UnitX, 0f, 0f),
            (new Vector2(float.NaN, 0), Vector2.One, 0f, 0f),
            (Vector2.Zero, Vector2.One, float.PositiveInfinity, 0f),
            (Vector2.Zero, Vector2.One, 0f, -1f),
            (new Vector2(float.MaxValue, float.MaxValue), new Vector2(-float.MaxValue, -float.MaxValue), 0f, 0f),
            (Vector2.Zero, new Vector2(2, 2), 0f, float.MaxValue),
        })
        {
            bool rejected = false;
            try { T6StandaloneMinimap.Bounds(c0, c1, yaw, aspect); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "invalid standalone minimap geometry is rejected");
        }
        Check(!T6StandaloneMinimap.TryCreate(db, "missing_map", 0, out _, out string missing, out _) && missing == "",
            "unsupported map metadata cannot reuse a previous minimap");
    }
}
