using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

internal static class SessionExitCommand
{
    sealed class LevelHost(XAssetDatabase database) : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) => database.LoadLevelFastFiles(mapName);
    }

    internal static int Run(string[] args)
    {
        if (args.Length < 1) return 2;
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            ++checks;
        }
        var owner = new object();
        var stale = new object();
        var exit = new T6SessionExit();
        Check(!exit.CanRestart(false, 8), "idle exit cannot reboot");
        Check(exit.Request(owner, "EXE_MATCHENDED"), "current owner requests exit");
        Check(!exit.Request(stale, "hostquit") && exit.Reason == "EXE_MATCHENDED", "foreign request cannot replace owner or reason");
        exit.ServerReleased(stale);
        Check(!exit.ServerStopped, "stale server completion cannot unlock database retirement");
        exit.SubmitDisconnect(7);
        Check(!exit.CanRestart(false, 8), "world retirement alone cannot free live server data");
        exit.ServerReleased(owner);
        Check(!exit.CanRestart(true, 8), "server release alone cannot free a published world");
        Check(!exit.CanRestart(false, 7), "unconfirmed world generation cannot unlock restart");
        Check(exit.CanRestart(false, 8), "admitted no-world viewport plus server release allows restart");
        exit.Reset();
        exit.ServerReleased(owner);
        Check(!exit.ServerStopped && exit.Owner is null, "late completion after reset has no authority");
        Check(exit.Request(stale, "") && exit.Reason == "EXE_SERVERKILLED", "replacement session owns its fallback reason");

        string install = args[0], language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        using var client = new T6Client(ui, language, 1280, 720, Console.WriteLine, new LevelHost(database));
        int time = 1000;
        client.Frame(time += 16);
        client.AddConsoleCommand("map " + (args.Length > 1 ? args[1] : "mp_raid"));
        client.Frame(time += 16);
        client.LoadedFraction = 1;
        for (int f = 0; f < 24; ++f) client.Frame(time += 250);
        client.FirstSnapshot();
        client.Frame(time += 16);
        Check(client.ConnectionState == 10, "real level-load UI reached active client before shutdown");
        using (client.Enter())
        {
            client.ClientEngine.keyCatchers = 0x19;
            client.Host.ShutdownLocalMatch();
            Check(client.ConnectionState == 0, "offline connected CL_Disconnect reaches CA_DISCONNECTED");
            Check((client.KeyCatchers & ~1u) == 0, "disconnect retains console catcher only before UI shutdown");
            Check(!client.Host.UiStarted, "Com_Shutdown releases in-game LUI before borrowed server database");
            client.Host.ShutdownLocalMatch();
            Check(client.ConnectionState == 0 && !client.Host.UiStarted, "duplicate local shutdown stays disconnected");
        }
        // Z-17: the rest of Com_ShutdownInternal / Com_Shutdown on the same client, then Com_Frame's front-end menu: the
        // menu UI_GetFrontendMenu answers for the party state the client kept (a system-link lobby party: 0x14, the game
        // lobby; none: MainMenu), never a rebooted client's MainMenu. The flows check the lobby (`until menu 0x14`).
        client.CompleteLocalMatchShutdown();
        Check(client.Host.UiStarted && client.ConnectionState == 0, "CL_StartHunkUsers restarts the front end's LUI on the same client");
        client.Frame(time += 16);
        using (client.Enter())
        {
            int expected = Math.Max(client.Host.FrontendMenu, 1), menu = client.ClientEngine.currentMenuType;
            Check(menu == expected, $"Com_Frame's front-end menu is UI_GetFrontendMenu's (uiMenuCommand 0x{menu:x}, expected 0x{expected:x})");
            Console.WriteLine($"session-exit: back on the front end with uiMenuCommand 0x{menu:x} (session 0x{client.ClientEngine.sessionModeState:x}, game 0x{client.ClientEngine.gameModeState:x})");
        }
        client.Frame(time += 16);
        Check(client.ConnectionState == 0, "the front end keeps running after the match");
        Console.WriteLine($"session-exit: {checks} checks passed");
        return 0;
    }
}
