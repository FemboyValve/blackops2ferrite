using System.Diagnostics;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

/// <summary>
/// T6ContentTests lui-cod: the LUI_CoD layer end to end (Source/T6Content/LuiCod: LuiCodHost, LuiCodInit,
/// LuiCodMemory, LuiCodRegister, LuiCodEvents, LuiCodDvar, Dvars).
///   lui-cod &lt;install&gt; [--frames N] [--log] [--calls]
///       Boots the retail client as t6mp does: the startup zones, Com_Init's dvars and LUI_CoD_InitMemory ("LUI_Main"),
///       the frontend-assets load's LUI_CoD_AllocExtraFrontendMemory (006fa8b0) BEFORE the front-end zones (its
///       LUI_CoD_Init(true) must fail the patch_ui_mp test and shut down), the front-end zones, CL_InitUI (LUI_CoD_Init
///       front end: require T6.CoDRoot, the UIRootFull root, require T6.main / T6.ffotdmp, LUI_AddMenu "main"), then
///       UI_SetActiveMenu(1) ("open_menu" MainMenu) and N frames (LUI_CoD_RunFrame, 16 ms apart; default 4), then the
///       input path: mouse moves / buttons, a wheel notch, arrow keys and Enter / Escape through CL_KeyEvent, each
///       checked to reach Lua (LUI_eventCount). Prints the Engine.* calls that ran and every trap that fired; exit 1
///       when a check fails.
///       --standalone-dvars: the reference headless run's dvar test double (unknown names answer a zeroed type-0
///       record, Dvars.StandaloneUnknownDvars) until the engine's boot dvar catalog is ported.
///       --rawfile NAME: print a RawFile asset of the loaded zones (repeatable; e.g. the boot configs).
///       --survey: `+set lui_error_report 0` (LUI_Error only logs), so the run lists every Engine.* trap the session
///       reaches instead of stopping at the first (the retail default is fatal: EXE_UI_ERROR).
///       --no-close: skip every lua_close (the retail PrepareFrontEnd / CL_InitUI shutdowns), for while the VM's
///       close-time io finalizer (FILE*:__gc 00960650) is a trap; LUI_CoD_Init runs once on a fresh process.
/// </summary>
internal static class LuiCodCommand
{
    static int failures_;

    public static int Run(string[] args)
    {
        try
        {
            return RunChecks(args);
        }
        catch (Exception e) when (e is LuiComErrorException or T6.Content.Hks.HksTrapException)
        {
            // Retail PC turns a LUI error into Com_Error(ERR_FATAL, "EXE_UI_ERROR") (LUI_Error 0063e670); a port gap
            // is an HksTrapException. Either ends the run: report what fired.
            Console.WriteLine($"FATAL {e.Message}");
            Console.WriteLine(e.StackTrace);
            PrintTraps();
            return 1;
        }
    }

    static void PrintTraps()
    {
        var traps = LuiCodHost.TrapReport;
        Console.WriteLine($"traps that fired: {traps.Count}");
        foreach (var (label, n) in traps)
            Console.WriteLine($"  TRAP {label} x{n}");
        if (dvars_ != null)
        {
            // Dvar_FindVar misses (retail answers NULL too; with --standalone-dvars they are the names the test double
            // answered): a name a later boot step registered was only looked up early (a config `set`, the hardware
            // profile's defaults before R_Init), as in retail; the names no registration ever made are listed.
            var missed = dvars_.MissedNamesInOrder.ToList();
            var early = new List<string>();
            var never = new List<string>();
            using (dvars_.Enter())
            {
                foreach (string name in missed)
                    (dvars_.Dvar_FindVar(Encoding.Latin1.GetBytes(name)) is { Flags: var flags } && (flags & Dvars.DVAR_EXTERNAL) == 0 ? early : never).Add(name);
            }
            Console.WriteLine($"dvars looked up before their registration: {early.Count} ({string.Join(", ", early)})");
            Console.WriteLine($"dvars looked up that no registration made: {never.Count}");
            foreach (string name in never)
                Console.WriteLine($"  UNREGISTERED {name}");
        }
    }

    static Dvars? dvars_;

    static int RunChecks(string[] args)
    {
        int frames = 4;
        bool log = false, calls = false, noClose = false, standaloneDvars = false, survey = false, lobby = false, zm = false;
        var rawFiles = new List<string>();
        var positional = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--frames" && i + 1 < args.Length)
                frames = int.Parse(args[++i]);
            else if (args[i] == "--log")
                log = true;
            else if (args[i] == "--calls")
                calls = true;
            else if (args[i] == "--no-close")
                noClose = true;
            else if (args[i] == "--standalone-dvars")
                standaloneDvars = true;
            else if (args[i] == "--survey")
                survey = true;
            else if (args[i] == "--zm")
                zm = true;
            else if (args[i] == "--lobby")
                lobby = true;
            else if (args[i] == "--rawfile" && i + 1 < args.Length)
                rawFiles.Add(args[++i]);
            else
                positional.Add(args[i]);
        }
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests lui-cod <install> [--frames N] [--log] [--calls] [--no-close] [--standalone-dvars]");
            return 2;
        }
        string install = positional[0];
        string language = TestInstall.Language(install);
        failures_ = 0;

        var modeProfile = zm ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;   // --zm: the t6zm product (front-end Lua of patch_ui_zm)
        using var images = new T6ImageSource(install, language, modeProfile);
        using var database = new XAssetDatabase(install, language, modeProfile) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        Console.WriteLine($"startup zones in {watch.ElapsedMilliseconds} ms");

        var sink = new LuiRenderRecordingSink();
        LuiCodCallReport.Reset();
        using var host = new LuiCodHost(ui, sink);
        host.Dvars.StandaloneUnknownDvars = standaloneDvars;
        // --survey: `set lui_error_report 0` from a config (retail's own switch: LUI_Error 0063e670 then only logs), so
        // a Lua error from an Engine.* trap is logged and the navigation session goes on, listing every gap in one run.
        if (survey)
        {
            using (host.Enter())
            {
                // A config-file `set` (0x20000 is a config dvar: settable while the startup configs execute).
                host.Dvars.s_canSetConfigDvars = true;
                host.Dvars.Dvar_SetCommand("lui_error_report"u8, "0"u8);
                host.Dvars.s_canSetConfigDvars = false;
                Check(!Dvars.Dvar_GetBool(host.Dvars.Dvar_FindVar("lui_error_report")), "--survey: lui_error_report 0");
            }
        }
        dvars_ = host.Dvars;
        // The host's command system: this check only records what LUI executes (Cbuf_ExecuteBuffer 004e78c0).
        var executed = new List<string>();
        host.Engine.CbufExecuteBuffer = (lcn, controller, text) =>
            executed.Add(text == null ? "(null)" : Encoding.Latin1.GetString(text).TrimEnd('\n'));
        host.Print = text => Console.Write(text.EndsWith('\n') ? text : text + "\n");
        Lui.ErrorSink = (message, text) => Console.WriteLine($"LUI error: {message}: {text}");
        if (log)
            host.Vm.LogSink = text => Console.Write(text);
        int time = 1000;
        host.SetTime(time);
        float loadedFraction = 0.0f;

        // The retail boot (WinMain + Com_Init, DvarCatalog.g.cs): the machine's facts, the install as the working
        // directory, the test's 1280x720 window.
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        // --lobby: the host's startup variable `developer 1` (LuiCodHost.StartupCommandLine, NOT RETAIL: t6mp reads no
        // `+set` from its command line), the dvar MainMenu's SYSTEM LINK entry needs on PC.
        if (lobby)
            host.StartupCommandLine = "+set developer 1";
        var levelHost = new RecordingLevelHost();
        host.LevelHost = levelHost;
        host.LoadedFraction = () => loadedFraction;
        host.Engine.ServerCommands = host;   // the server commands (`map`) are the host's (as T6Client)
        // --rawfile names the startup zones hold are printed before the boot executes them (the rest after the
        // front-end load).
        foreach (string name in rawFiles.ToList())
        {
            if (ui.FindRawFile(name) is { } startupRaw)
            {
                Console.WriteLine($"rawfile {name} ({startupRaw.Length} bytes, startup zones):" + (char)10 + Encoding.Latin1.GetString(startupRaw.Bytes));
                rawFiles.Remove(name);
            }
        }
        watch.Restart();
        host.ComInit();
        using (host.Enter())
            Console.WriteLine($"Com_Init: {host.Dvars.Count} dvars registered in {watch.ElapsedMilliseconds} ms");

        using (host.Enter())
        {
            Check(host.Dvars.Dvar_FindVar("lui_timescale") is { } ts && Dvars.Dvar_GetFloat(ts) == 1.0f, "lui_timescale registered 1.0");
            Check(LuiCod.g_luiMainMemory == T6.Content.Hks.HksMemory.LuiMainBase, "LUI_CoD_InitMemory: LUI_Main at 0x2fa00000");
        }

        // Com_Init's hardware profile (0088d7de): no players/hardware_mp.chp in the test's players directory, so the
        // profile takes the dvars' reset values.
        using (host.Enter())
        {
            int bound = 0;
            for (int k = 0; k < 256; ++k)
                bound += (host.Engine.keyBindings[k, 0] != 0 ? 1 : 0) + (host.Engine.keyBindings[k, 1] != 0 ? 1 : 0);
            Console.WriteLine($"startup configs: {bound} key bindings");
            Check(host.Engine.keyBindings['w', 0] == LuiCodKeys.Key_GetBindingForCmd("+forward"u8), "default_mp_controls.cfg: bind w +forward");
        }
        using (host.Enter())
        {
            var profile = host.Engine.HardwareProfile;
            Check(profile.loaded && profile.ddl != 0, "hardware profile: ddl/profile_hardware.ddl loaded");
            var leaves = profile.LeafNames();
            int found = leaves.Count(n => !profile.HardwareProfile_GetValueAsString(Encoding.Latin1.GetBytes(n)).IsNull);
            Console.WriteLine($"hardware profile: {leaves.Count} leaves, {found} readable by name, dirty {profile.dirty}" +
                (log ? ": " + string.Join(", ", leaves.Select(n => n + "=" + Encoding.Latin1.GetString(profile.HardwareProfile_GetValueAsString(Encoding.Latin1.GetBytes(n)).Bytes))) : ""));
            Check(leaves.Count > 0 && found == leaves.Count, "hardware profile: every leaf reads back by name");
        }

        // Com_Init's gamer profile (LuiCodGamerProfile): GamerProfile_InitOnce (0088d654), then (retail order) the perk
        // name hashes (Perks_CalculateStringHashes 005ca120, from CL_RegisterCommands -> CG_RegisterDvars) and
        // Live_Init's BG_UnlockableItemsInit (00481f60), then 006d8e50's profile part (0088df3c):
        // GamerProfile_InitAllProfiles, Com_ResetControllerFlags(0), whose exe reset execs
        // mp/reset_classes_offline.cfg (equipdefaultclasstoprofile). A trap is reported and the run goes on.
        using (host.Enter())
        {
            var gamerProfile = host.Engine.GamerProfile;
            gamerProfile.GamerProfile_InitOnce();
            BgPerks.Perks_CalculateStringHashes();
            host.Engine.Unlockables.BG_UnlockableItemsInit();
            gamerProfile.GamerProfile_InitAllProfiles();
            Check(gamerProfile.exeProfileDef != 0 && gamerProfile.commonProfileDef != 0, "gamer profile: ddl_mp/profile_mp.ddl and ddl/profile_common.ddl loaded");
            try
            {
                gamerProfile.Com_ResetControllerFlags(0);
                Console.WriteLine("gamer profile: Com_ResetControllerFlags(0) complete");
            }
            catch (T6.Content.Hks.HksTrapException e)
            {
                Console.WriteLine($"gamer profile: Com_ResetControllerFlags(0) stopped at TRAP {e.Message}");
            }
        }

        // The frontend-assets load: LUIExtra before the front-end zones are loaded.
        if (!noClose)
        {
            host.PrepareFrontEnd();
            Check(!host.IsRunning, "LUI_CoD_AllocExtraFrontendMemory's LUI_CoD_Init(true) fails the patch_ui_mp test (no state)");
            using (host.Enter())
                Check(LuiCod.g_luiExtraMemory == T6.Content.Hks.HksMemory.LuiExtraBase, "LUIExtra allocated");
        }

        watch.Restart();
        database.LoadMpFrontEnd();
        foreach (string name in rawFiles)
        {
            var raw = ui.FindRawFile(name);
            Console.WriteLine(raw == null ? $"rawfile {name}: not found" : $"rawfile {name} ({raw.Length} bytes):" + (char)10 + Encoding.Latin1.GetString(raw.Bytes));
        }
        Console.WriteLine($"front end loaded in {watch.ElapsedMilliseconds} ms (patch_ui_mp loaded: {database.IsZoneTypeLoaded(0x8000000)})");

        // CL_InitUI.
        watch.Restart();
        if (noClose)
            host.InitWithoutClose(frontEnd: true);
        else
            host.Init(frontEnd: true);
        Console.WriteLine($"CL_InitUI (LUI_CoD_Init front end) in {watch.ElapsedMilliseconds} ms");
        Check(host.IsRunning, "LUI_CoD_Init(true) built the LUI state");
        using (host.Enter())
        {
            Check(LuiCod.LUI_CoD_isFrontend_desc, "LUI_CoD_isFrontend_desc set");
            Check(LuiCod.LUI_CoD_rootActive(0), "UIRootFull active");
            Check(Encoding.ASCII.GetString(Lui.CStr(LuiCod.LUI_CoD_rootName(0))) == "UIRootFull", "root 0 name UIRootFull");
            Check(LuiCod.LUI_CoD_whiteMaterial_desc != 0 && LuiCod.LUI_CoD_defaultFont_desc != 0, "white material and default font registered");
            Console.WriteLine($"  elements after init: {Lui.LUI_elementCount}, events: {Lui.LUI_eventCount}, trapped C functions: {LuiCod.TrappedFunctions.Count}");
        }

        // Frame 1 draws the "main" menu; then Com_Frame's UI_SetActiveMenu(lc, 1) (0088cdfa -> 005c2cb0) queues
        // "open_menu" {menuName = "MainMenu"}, which frame 2's process_events builds (the reference acceptance: frame 2
        // builds MainMenu with 49 elements under UIRootFull and draws 14 DrawUIQuads).
        for (int f = 0; f < frames; ++f)
        {
            if (f == 1)
            {
                int opened = host.SetActiveMenu(1);
                Check(opened == 1, "UI_SetActiveMenu(1) returns 1");
            }
            sink.Commands.Clear();
            time += 16;
            ComFrame(host, time);
            using (host.Enter())
            {
                int quads = sink.Commands.Count(c => c.Kind == LuiRenderCommandKind.DrawUIQuads);
                int tree = TreeElementCount();
                Console.WriteLine($"  frame {f + 1}: {sink.Commands.Count} render commands, {quads} DrawUIQuads, " +
                    $"{tree} elements under UIRootFull ({Lui.LUI_elementCount} alive), key catchers 0x{host.Engine.keyCatchers:x}");
                // The goldens are the retail front end with developer 0 (--lobby sets developer 1, which adds SYSTEM LINK).
                if (f == 1 && !lobby)
                {
                    Check(tree == 49, "frame 2 builds MainMenu with 49 elements under UIRootFull");
                    Check(quads == 14, "frame 2 draws 14 DrawUIQuads");
                }
            }
        }

        // The input path. Every event that begins on a root runs LUI_EndEvent (LUI_eventCount + 1).
        Input(host, "mouse move", () => host.MouseMove(640, 360, 5, 5));
        Input(host, "MOUSE1 down", () => host.MouseButton(0, true));
        Input(host, "MOUSE1 up", () => host.MouseButton(0, false));
        Input(host, "wheel", () => host.Wheel(-1));
        Input(host, "DOWNARROW", () => { host.KeyEvent(0x9b, true); host.KeyEvent(0x9b, false); });
        Input(host, "UPARROW", () => { host.KeyEvent(0x9a, true); host.KeyEvent(0x9a, false); });
        host.Stick(0.0f, 0.75f, 0.0f, 0.0f);
        time += 16;
        ComFrame(host, time);
        time += 16;
        ComFrame(host, time);

        // The scripted navigation session: from the first MainMenu button, ENTER (and a few frames for what it
        // opens), ESCAPE back (and a few frames), DOWNARROW to the next button, over every button and once more
        // around. Each step prints the C functions / UIExpressions that ran for the first time, the direct children
        // of UIRootFull (the menu stack) and the tree size.
        var seen = new HashSet<string>(LuiCodHost.CallReport.Select(p => p.Key), StringComparer.Ordinal);
        void Frames(int n)
        {
            for (int i = 0; i < n; ++i)
            {
                time += 16;
                ComFrame(host, time);
            }
        }
        void Step(string what, int key)
        {
            int execBefore = executed.Count, addBefore = host.CommandBuffer.Count;
            Input(host, what, () => { host.KeyEvent(key, true); host.KeyEvent(key, false); });
            Frames(4);
            foreach (string c in executed.Skip(execBefore))
                Console.WriteLine($"    ExecNow: {c}");
            foreach (var (_, text) in host.CommandBuffer.Skip(addBefore))
                Console.WriteLine($"    Exec: {Encoding.Latin1.GetString(text).TrimEnd((char)10)}");
            var fresh = LuiCodHost.CallReport.Select(p => p.Key).Where(k => seen.Add(k)).ToList();
            int children, tree;
            using (host.Enter())
            {
                children = RootChildCount();
                tree = TreeElementCount();
            }
            Console.WriteLine($"    -> {children} menu(s) under UIRootFull, {tree} elements" +
                (fresh.Count > 0 ? $"; first calls: {string.Join(", ", fresh)}" : ""));
        }
        // The title screen: ENTER opens the main menu (disableallclients; setclientbeingusedandprimary; the lobby).
        Step("title screen: ENTER", 0x0d);
        if (lobby)
            return LobbySession(host, Step, Frames, levelHost, executed, f => loadedFraction = f);
        for (int button = 0; button < 8; ++button)
        {
            Step($"button {button}: ENTER", 0x0d);
            if (button == 0)
            {
                // Button 0 opens OPTIONS (ui/t6/options.lua; its close runs updategamerprofile and the hardware
                // profile's apply / save): on each category tab (shoulderr: 'd'), a value change (RIGHTARROW) and the
                // next entry (DOWNARROW) three times, then the next tab.
                for (int tab = 0; tab < 5; ++tab)
                {
                    for (int entry = 0; entry < 3; ++entry)
                    {
                        Step($"button 0, tab {tab}, entry {entry}: RIGHTARROW", 0x9d);
                        Step($"button 0, tab {tab}, entry {entry}: DOWNARROW", 0x9b);
                    }
                    Step($"button 0, tab {tab}: next tab ('d')", 'd');
                }
            }
            Step($"button {button}: ESCAPE", 0x1b);
            Step($"button {button}: DOWNARROW", 0x9b);
        }
        // ESCAPE on the main menu opens the quit popup; ESCAPE again closes it (ENTER on its default would quit).
        Step("main menu: ESCAPE", 0x1b);
        Step("quit popup: ESCAPE", 0x1b);

        Console.WriteLine();
        foreach (string c in executed)
            Console.WriteLine($"  Cbuf_ExecuteBuffer: {c}");
        foreach (var (lcn, text) in host.CommandBuffer)
            Console.WriteLine($"  Cbuf_AddText: {Encoding.Latin1.GetString(text).TrimEnd('\n')}");
        var report = LuiCodHost.CallReport;
        Console.WriteLine($"LUI_CoD C functions that ran: {report.Count}");
        if (calls)
        {
            foreach (var (label, n) in report)
                Console.WriteLine($"  {label} x{n}");
        }
        PrintTraps();

        if (noClose)
        {
            Console.WriteLine(failures_ == 0 ? "lui-cod: OK (--no-close: no shutdown)" : $"lui-cod: {failures_} FAILED");
            Environment.Exit(failures_ == 0 ? 0 : 1);
        }
        host.Shutdown();
        Check(!host.IsRunning, "LUI_CoD_Shutdown closed the state");
        Console.WriteLine(failures_ == 0 ? "lui-cod: OK" : $"lui-cod: {failures_} FAILED");
        return failures_ == 0 ? 0 : 1;
    }

    /// <summary>The level travel of a headless run: records Com_LoadLevelFastFiles' map.</summary>
    sealed class RecordingLevelHost : ILuiCodLevelHost
    {
        public readonly List<string> Loaded = [];
        public void LoadLevel(string mapName) => Loaded.Add(mapName);
    }

    /// <summary>
    /// --lobby: retail's offline route into a match (PC, developer 1): MainMenu's SYSTEM LINK -> CREATE GAME
    /// (CoD.MainMenu.OpenSystemLinkLobby: SwitchToSystemLinkLobby, PrivateLocalGameLobby) -> SETUP GAME -> CHANGE MAP
    /// -> STANDARD -> RAID -> START MATCH (PartyHost_StartMatch after the countdown) -> the map preload's
    /// Com_LoadLevelFastFiles(mp_raid) -> `map mp_raid 1 0` once the host's load completes.
    /// </summary>
    static int LobbySession(LuiCodHost host, Action<string, int> step, Action<int> frames, RecordingLevelHost levelHost,
                            List<string> executed, Action<float> setLoadedFraction)
    {
        void Dump(string what)
        {
            using (host.Enter())
            {
                Console.WriteLine($"  texts after {what}: {string.Join(" | ", VisibleTexts())}");
                var mm = T6.Content.Hks.HksVm.Current.Memory;
                int n = 0;
                for (int i = 0; i < 18; ++i)
                    if (mm.U8(0x012a7000 + 0x208 + (uint)i * 0x148) != 0) ++n;
                Console.WriteLine($"  lobby members {n} flags 0x{mm.U8(0x012a7000 + 0x9620):x2} active {mm.I32(0x012a7000 + 0x9590)}");
            }
        }
        Dump("title ENTER");
        foreach (var (what, key) in LobbyKeys)
        {
            step(what, key);
            Dump(what);
        }
        // The countdown (party_gameStartTimerLengthPrivate 5 s + the private pre-start 0 s at 16 ms a frame), then
        // PartyHost_StartMatch's preload hands the level to the host (Com_LoadLevelFastFiles).
        for (int i = 0; i < 600 && levelHost.Loaded.Count == 0; ++i)
            frames(1);
        Dump("the countdown");
        using (host.Enter())
        {
            var m = T6.Content.Hks.HksVm.Current.Memory;
            foreach (uint party in new uint[] { 0x012a7000, 0x012b2308 })
                Console.WriteLine($"  party {party:x8}: active {m.I32(party + 0x9590)} inParty {m.I32(party + 0x958c)} host {m.I32(party + 0x9584)} " +
                    $"lobbyFlags 0x{m.U8(party + 0x9620):x2} readyToStart {m.U8(party + 0x955d)} gameStartTime {m.I32(party + 0x9604)} " +
                    $"partyTimer {m.I32(party + 0x9610)} preloading {m.U8(party + 0x9559)} member0 status {m.U8(party + 0x208)}");
            Console.WriteLine($"  liveFrameRan {host.Engine.liveFrameRan} firstFrame {host.Engine.clRanFirstClientFrame} dedicated {T6.Content.LuiCod.Dvars.Dvar_GetInt(host.Dvars.Dvar_FindVar("dedicated"u8))} live_service {T6.Content.LuiCod.Dvars.Dvar_GetBool(host.Dvars.Dvar_FindVar("live_service"u8))} dw_party_active {T6.Content.LuiCod.Dvars.Dvar_GetBool(host.Dvars.Dvar_FindVar("dw_party_active"u8))}");
            for (int i = 0; i < 18; ++i)
                if (m.U8(0x012a7000 + 0x208 + (uint)i * 0x148) != 0)
                    Console.WriteLine($"  lobby member {i}: status {m.U8(0x012a7000 + 0x208 + (uint)i * 0x148)} addrtype {m.I32(0x012a7000 + 0x208 + (uint)i * 0x148 + 0xa4)}");
            Console.WriteLine($"  prober state {m.I32(0x012be3c8 + 0x1db8)} mode {m.I32(0x012be3c8 + 0x1db4)} controller {m.I32(0x012be3c8 + 0x1dbc)}");
        }
        // The host finishes the preload's zones (g_loadingAssets 0): Party_RunFrame issues `map <ui_mapname> 1 0`.
        setLoadedFraction(1.0f);
        int execBefore = host.CommandBuffer.Count;
        for (int i = 0; i < 8; ++i)
            frames(1);
        foreach (var (_, text) in host.CommandBuffer.Skip(execBefore))
            Console.WriteLine($"    Cbuf_AddText after the preload: {Encoding.Latin1.GetString(text).TrimEnd((char)10)}");
        Check(host.CommandBuffer.Skip(execBefore).Any(c => Encoding.Latin1.GetString(c.Text).TrimEnd((char)10) == "map mp_raid 1 0"),
              "the loaded preload issues `map mp_raid 1 0`");
        using (host.Enter())
        {
            Console.WriteLine($"level travel: {string.Join(", ", levelHost.Loaded)}; ui_mapname '{Encoding.Latin1.GetString(Dvars.Dvar_GetString(host.Dvars.Dvar_FindVar("ui_mapname"u8)))}', " +
                $"ui_gametype '{Encoding.Latin1.GetString(Dvars.Dvar_GetString(host.Dvars.Dvar_FindVar("ui_gametype"u8)))}'");
        }
        Check(levelHost.Loaded.Count == 1 && levelHost.Loaded[0] == "mp_raid", "START MATCH reaches Com_LoadLevelFastFiles(mp_raid) once");
        foreach (string c in executed)
            Console.WriteLine($"  Cbuf_ExecuteBuffer: {c}");
        PrintTraps();
        Console.WriteLine(failures_ == 0 ? "lui-cod --lobby: OK" : $"lui-cod --lobby: {failures_} FAILED");
        return failures_ == 0 ? 0 : 1;
    }

    // The keys of the lobby route, from the main menu.
    static readonly (string What, int Key)[] LobbyKeys =
    [
        ("main menu (SYSTEM LINK flyout, CREATE GAME focused): ENTER", 0x0d),
        ("lobby: DOWNARROW (the first key switches the prompts to the keyboard)", 0x9b),
        ("lobby: DOWNARROW (SETUP GAME)", 0x9b),
        ("lobby (SETUP GAME focused): ENTER", 0x0d),
        ("setup game flyout (CHANGE MAP focused): ENTER", 0x0d),
        ("change map (STANDARD focused): ENTER", 0x0d),
        ("map list: DOWNARROW (CARGO)", 0x9b),
        ("map list: DOWNARROW (CARRIER)", 0x9b),
        ("map list: DOWNARROW (DRONE)", 0x9b),
        ("map list: DOWNARROW (EXPRESS)", 0x9b),
        ("map list: DOWNARROW (HIJACKED)", 0x9b),
        ("map list: DOWNARROW (MELTDOWN)", 0x9b),
        ("map list: DOWNARROW (OVERFLOW)", 0x9b),
        ("map list: DOWNARROW (PLAZA)", 0x9b),
        ("map list: DOWNARROW (RAID)", 0x9b),
        ("map list (RAID focused): ENTER", 0x0d),
        ("setup game flyout: ESCAPE", 0x1b),
        ("lobby: UPARROW (START MATCH)", 0x9a),
        ("lobby (START MATCH focused): ENTER", 0x0d),
    ];

    /// <summary>The text of every element under UIRootFull that has one (registry string ref +0xfc), depth first, with
    /// its alpha. Call inside host.Enter().</summary>
    static List<string> VisibleTexts()
    {
        var m = T6.Content.Hks.HksVm.Current.Memory;
        uint L = Lui.LUI_luaVM;
        uint registry = m.U32(T6.Content.Hks.Hks.L_G(L) + T6.Content.Hks.HL.global_State.registry + T6.Content.Hks.HL.HksObject.v);
        uint root = Lui.LUI_GetRootElement(L, "UIRootFull"u8);
        var texts = new List<string>();
        void Walk(uint e)
        {
            int reference = m.I32(e + T6.Content.Hks.HL.LUIElement.textRef);
            if (reference != -2)
            {
                var o = T6.Content.Hks.Hks.hksH_getint(registry, (uint)reference);
                if ((o.t & 0xf) == T6.Content.Hks.Hks.HKS_TSTRING)
                {
                    string text = Encoding.Latin1.GetString(T6.Content.Hks.Hks.hks_strbytes(o.v));
                    float a = m.F32(e + T6.Content.Hks.HL.LUIElement.alpha);
                    float r = m.F32(e + T6.Content.Hks.HL.LUIElement.red), g = m.F32(e + T6.Content.Hks.HL.LUIElement.green), b = m.F32(e + T6.Content.Hks.HL.LUIElement.blue);
                    if (text.Length > 0)
                        texts.Add($"{text}({r:0.##},{g:0.##},{b:0.##},{a:0.##})");
                }
            }
            for (uint c = m.U32(e + T6.Content.Hks.HL.LUIElement.firstChild); c != 0; c = m.U32(c + T6.Content.Hks.HL.LUIElement.nextSibling))
                Walk(c);
        }
        if (root != 0)
            Walk(root);
        return texts;
    }

    /// <summary>The elements under UIRootFull (every descendant, the root itself not counted), walked through
    /// firstChild / nextSibling. LUI_elementCount is not this number: it also counts the root and every element Lua
    /// dropped that the incremental GC has not collected yet (LUIElement_GC decrements it). Call inside host.Enter().</summary>
    static int TreeElementCount()
    {
        var m = T6.Content.Hks.HksVm.Current.Memory;
        uint root = Lui.LUI_GetRootElement(Lui.LUI_luaVM, "UIRootFull"u8);
        int Walk(uint e)
        {
            int n = 1;
            for (uint c = m.U32(e + T6.Content.Hks.HL.LUIElement.firstChild); c != 0; c = m.U32(c + T6.Content.Hks.HL.LUIElement.nextSibling))
                n += Walk(c);
            return n;
        }
        return root == 0 ? 0 : Walk(root) - 1;
    }

    /// <summary>The direct children of UIRootFull (the open menus). Call inside host.Enter().</summary>
    static int RootChildCount()
    {
        var m = T6.Content.Hks.HksVm.Current.Memory;
        uint root = Lui.LUI_GetRootElement(Lui.LUI_luaVM, "UIRootFull"u8);
        int n = 0;
        if (root != 0)
            for (uint c = m.U32(root + T6.Content.Hks.HL.LUIElement.firstChild); c != 0; c = m.U32(c + T6.Content.Hks.HL.LUIElement.nextSibling))
                ++n;
        return n;
    }

    static void Input(LuiCodHost host, string what, Action send)
    {
        int before;
        using (host.Enter())
            before = Lui.LUI_eventCount;
        send();
        int after;
        using (host.Enter())
            after = Lui.LUI_eventCount;
        Console.WriteLine($"  {what}: {after - before} LUI event(s)");
        Check(after > before, $"{what} reached Lua");
    }

    /// <summary>One Com_Frame of the client as the test drives it: the command buffer (0056d1b0 -> Cbuf_Execute),
    /// then SCR_UpdateScreen's LUI_CoD_RunFrame.</summary>
    // One Com_Frame (t6mp 0088c890): the task pump, the command buffer, CL_RunOncePerClientFrame's Live half (the Live
    // and party frames), the command buffer again, the screen.
    static void ComFrame(LuiCodHost host, int time)
    {
        host.ComFrame(time);
        host.RunFrame(time);
    }

    static void Check(bool ok, string what)
    {
        if (ok)
            return;
        ++failures_;
        Console.WriteLine($"FAIL {what}");
    }
}

// zm-lobby: NOT RETAIL, a diagnostic. The Zombies front end's main lobby (UI_SetActiveMenu case 2, as party_updateActiveMenu opens it) with a real mouse
// click on a lobby button, printing the Engine.* calls and Lua errors the click causes.
//   zm-lobby <install> [button text, default PUBLIC MATCH]
internal static class ZmLobbyCommand
{
    sealed class Actions : ILuiCodHostActions
    {
        public byte[] GetModuleFileName() => "FerriteLauncher.exe"u8.ToArray();
        public void Shutdown() { }
        public void ShellExecuteOpen(byte[] url) { }
        public void ExitProcess(int code) { }
    }

    sealed class Levels : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) => Console.WriteLine("LEVEL " + mapName);
    }

    internal static int Run(string[] args)
    {
        string install = args[0], language = TestInstall.Language(install);
        string button = args.Length > 1 ? args[1] : "PUBLIC MATCH";
        int Dt = int.TryParse(Environment.GetEnvironmentVariable("ZM_DT"), out int dt) ? dt : 50;
        var profile = T6ModeProfile.Zombies;
        using var images = new T6ImageSource(install, language, profile);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
        database.LoadStartupZones();
        var assets = new T6UiAssets(database, images);
        assets.InitFontIconHandles();
        IT6Online? fake = null;
        if (Environment.GetEnvironmentVariable("ZM_FAKE_ONLINE") is { Length: > 0 })
        {
            var hubLag = T6FakeOnlineHub.Get("zmlobby");
            if (int.TryParse(Environment.GetEnvironmentVariable("ZM_LAG"), out int lag)) hubLag.OperationLagSteps = lag;
            fake = hubLag.Attach("alice");
            if (Environment.GetEnvironmentVariable("ZM_SIGNEDOUT") == "1") ((T6FakeOnline)fake).SetSignInState(Ferrite.Managed.SignInState.SignedOut);
            T6Online.Install(fake);
        }
        var sink = new LuiRenderRecordingSink();
        using var host = new LuiCodHost(assets, sink, T6Languages.Index(language), 1280, 720, profile, new LuiCodMemoryPlayersFiles());
        host.Engine.HostActions = new Actions();
        if (T6Online.Current is { } seam)
        {
            var seamUser = new T6.Content.FerriteUi.T6PlatformSteamUser(new T6.Content.FerriteUi.T6OnlineSeamIdentity(seam), install);
            host.Engine.SteamUser = seamUser;
            host.Engine.steamUserLoggedOn = seamUser.LoggedOn;
        }
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, false);
        host.LevelHost = new Levels();
        host.Engine.ServerCommands = host;
        host.SystemLinkAlways = true;
        host.Print = text => Console.WriteLine("  | " + text.TrimEnd());
        Lui.ErrorSink = (message, text) => Console.WriteLine($"LUI ERROR: {message}: {text}");
        LuiCodCallReport.Reset();
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadFrontEnd();
        host.Init(frontEnd: true);
        host.SetActiveMenu(1);
        int time = 1000;
        void Frames(int n)
        {
            for (int i = 0; i < n; ++i)
            {
                sink.Clear();
                T6Online.Pump();
                host.ComFrame(time += Dt);
                host.RunFrame(time);
            }
        }
        void Script(string text)
        {
            var session = new LuiCodScriptedSession(text, Console.WriteLine);
            for (int frame = 0; frame < 600 && !session.Done; ++frame)
            {
                session.Tick(host, time += Dt);
                sink.Clear();
                T6Online.Pump();
                host.ComFrame(time);
                host.RunFrame(time);
            }
        }
        Frames(8);
        string? zmScript = Environment.GetEnvironmentVariable("ZM_SCRIPT");
        if (zmScript == null) host.SetActiveMenu(2);
        Frames(120);
        if (zmScript != null) Script(File.ReadAllText(zmScript));
        IDisposable? retailScope = null;
        if (Environment.GetEnvironmentVariable("ZM_POP") == "1")
        {
            var counts = new Dictionary<uint, uint>();
            for (uint g = 0; g < 600; ++g) counts[g] = 100 + g;
            ((T6FakeOnline)fake!).PopulationCounts = counts;
            retailScope = T6RetailWire.Override(true);
            Script("frames 200" + (char)10 + "menus" + (char)10);
        }
        if (Environment.GetEnvironmentVariable("ZM_SCRIPT2") is { Length: > 0 } zm2)
        {
            ((T6FakeOnline)fake!).SetSignInState(Ferrite.Managed.SignInState.SignedIn);
            Script(File.ReadAllText(zm2));
        }
        Script("dump\n");
        if (Environment.GetEnvironmentVariable("ZM_LOBBY_PRE") is { Length: > 0 } pre)
            Script(pre.Replace(";", "\n") + "\nframes 60\ndump\n");
        Console.WriteLine($"session 0x{host.Engine.sessionModeState:x} game 0x{host.Engine.gameModeState:x}");
        LuiCodCallReport.Reset();
        Script($"click {button}\nframes 60\ndump\n");
        foreach (var (name, count) in LuiCodHost.CallReport)
            Console.WriteLine($"  CALL {name} x{count}");
        foreach (var (name, count) in LuiCodHost.TrapReport)
            Console.WriteLine($"  TRAP {name} x{count}");
        return 0;
    }
}
