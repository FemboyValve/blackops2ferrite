using System.Numerics;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.Ui;

namespace T6.Content.LuiCod;

// ============================================================================
// LuiCodHost: the headless-capable driver of retail LUI (T6HksPortContract.md, "Engine seam"). It owns what one retail
// process owns for LUI -- the emulated address space and VM (HksMemory / HksVm), the dvars, the LUI_CoD engine state
// (LuiCodEngine) -- implements the engine seams LUI core reads (ILuiAssets over T6UiAssets, ILuiEngine, ILuiRenderHost)
// and exposes the client entry points that drive LUI, each the transcription of the retail client function:
//
//   new LuiCodHost(...)   the process: the address space, the VM, WinMain's Dvar_Init, the LUI globals
//   ComInit()             WinMain's registering calls and Com_Init (0088d620): the retail dvar catalog
//                         (DvarCatalog.g.cs) with its boot steps (LUI_CoD_InitMemory 004ebb10, the startup configs,
//                         the hardware profile, the gametype settings, the gamer profiles); needs Hardware
//   PrepareFrontEnd()     the frontend-assets load's LUI_CoD_AllocExtraFrontendMemory (006fa8b0)
//   Init(frontEnd)        CL_InitUI (005e05e0): LUI_CoD_Shutdown + LUI_CoD_Init(true) (frontEnd), or the level load's
//                         LUI_CoD_FreeExtraFrontendMemory(true) -> LUI_CoD_Init(false) (in game)
//   RunFrame(realTimeMs)  UI_Refresh -> LUI_CoD_RunFrame (004f58c0) for the primary local client
//   KeyEvent / CharEvent / MouseMove / MouseButton / Wheel / Stick
//                         Com_EventLoop's key / char events (CL_KeyEvent 0047d4e0, CL_CharEvent), CL_MouseEvent
//                         (005063d0), the gamepad axes UpdateStickInput reads (LuiCodHost.Input.cs)
//   SetActiveMenu(menu)   UI_SetActiveMenu (005c2cb0)
//   Shutdown()            LUI_CoD_Shutdown (005fd790)
//
// Retail has one LUI per process: the seams LUI reads are process statics (Lui.Assets / Engine / RenderHost /
// RenderSink, LuiCod.DB_IsZoneTypeLoaded) that the host sets, and the per-VM state (HksVm, Dvars, LuiCodEngine) is
// made current by Enter() around every call into LUI. One host at a time per process.
// ============================================================================
internal sealed partial class LuiCodHost : ILuiAssets, ILuiEngine, ILuiRenderHost, IHksRawFileSource, IDvarBootHost, IDisposable
{
    public readonly HksMemory Memory;
    public readonly HksVm Vm;
    public readonly Dvars Dvars;
    public readonly LuiCodEngine Engine;
    readonly T6UiAssets assets_;
    readonly XAssetDatabase db_;
    readonly ILuiRenderSink renderSink_;
    readonly Func<uint, bool> zoneLoaded_;
    bool disposed_;

    public T6ModeProfile ModeProfile { get; }
    public Action<T6ProductMode, int>? RequestFrontendMode { get; set; }

    /// <summary>The console / print sink of the LUI_CoD layer, the dvar code, Expression_Error and the trap report
    /// (retail's Com_Printf); null drops the text.</summary>
    public Action<string>? Print;

    /// <summary>Sys_Milliseconds source. Null: the host's frame clock (the time of the last RunFrame, advanced by
    /// Sys_Sleep), which makes a headless run deterministic. A real-time host passes its millisecond clock.</summary>
    public Func<int>? Clock;
    int clock_;

    /// <summary>clientUIActives[0].connectionState (connstate_t: CA_DISCONNECTED 0 on the frontend, CA_ACTIVE 10 in
    /// game).</summary>
    public int ConnectionState;

    /// <summary>cls.uiStarted (CL_InitUI sets it; CL_KeyEvent hands keys to LUI only after it).</summary>
    public bool UiStarted { get; private set; }

    /// <summary>DB_GetLoadedFraction (t6mp 007057b0): the level-load progress (the loading screen's bar). Null: a loud
    /// error when LUI asks (the frontend never does).</summary>
    public Func<float>? LoadedFraction;

    /// <summary>An override of color_allies / color_axis for a host that owns them. Null: CL_UpdateColor's own source,
    /// the g_TeamColor_Allies / g_TeamColor_Axis dvars (see <see cref="CL_UpdateColor"/>).</summary>
    public Func<bool, Vector4>? TeamColors;

    // ===== t6mp 0052c8e0: CL_UpdateColor (every CL_Frame) =====
    // color_allies (011a9e40) / color_axis (011a4e30) = Dvar_GetUnpackedColor (006d7850) of the dvars at 010aa27c /
    // 010ac188 (registered by CG_RegisterDvars as g_TeamColor_Allies / g_TeamColor_Axis, before any frame), alpha 1; the
    // renderer's packed copies (0360cb08 / 0360cb04) are what RB_LookupColor reads for ^8 / ^9. Retail refreshes them per
    // frame; the port reads the dvar when the colour is asked for, which is the same value.
    Vector4 CL_UpdateColor(bool allies)
    {
        Dvar dvar = Dvars.Dvar_FindVar(allies ? "g_TeamColor_Allies"u8 : "g_TeamColor_Axis"u8) ??
            throw new HksTrapException(0x0052c8e0, "CL_UpdateColor: the team colour dvars are not registered");
        Span<float> color = stackalloc float[4];
        global::T6.Content.LuiCod.Dvars.Dvar_GetUnpackedColor(dvar, color);
        return new Vector4(color[0], color[1], color[2], 1.0f);
    }

    /// <summary>scene.def (GfxSceneDef, t6mp 03464c80): written by the scene render (R_RenderScene); the frontend
    /// renders no scene, so it keeps its .bss zero unless an in-game host sets it.</summary>
    public LuiSceneDef SceneDef { get; set; }

    /// <summary>cgArray != NULL and cgArray-&gt;nextSnap != 0 (LuiCodEngine.cgArray, LuiCodCgame.cs): no cgame on the
    /// frontend.</summary>
    public bool CgHasSnapshot => Engine.cgArray?.nextSnap != null;

    /// <summary>cgArray-&gt;time (read only when <see cref="CgHasSnapshot"/>).</summary>
    public int CgTime => Engine.cgArray?.time ?? 0;

    /// <summary>The host's game as the cgame's snapshot source (LuiCodCgame.cs); null: no snapshot ever arrives.</summary>
    public ILuiCodCgameSource? CgameSource { get; set; }

    /// <summary>The Demonware event report of LUI_Error (dwRecordEventFormat); null drops it (Demonware is out of
    /// scope).</summary>
    public Action<int, int, string>? RecordEvent;

    /// <summary>
    /// Creates the process-equivalent LUI state: the address space, the VM, the dvars (WinMain's Dvar_Init), the
    /// LUI_CoD / LUI globals at their t6mp addresses. <see cref="ComInit"/> then runs the retail boot.
    /// </summary>
    /// <param name="assets">The XAsset database's UI view (the front-end zones must be loaded before Init).</param>
    /// <param name="renderSink">Where LUI's render commands go (LuiRenderRecordingSink headless).</param>
    /// <param name="language">SEH_GetCurrentLanguage (the install's language index; 0 = English).</param>
    /// <param name="displayWidth">cls.vidConfig.displayWidth.</param>
    /// <param name="displayHeight">cls.vidConfig.displayHeight.</param>
    public LuiCodHost(T6UiAssets assets, ILuiRenderSink renderSink, int language = 0, uint displayWidth = 1280,
                      uint displayHeight = 720, T6ModeProfile? profile = null, ILuiCodPlayersFiles? playersFiles = null)
    {
        assets_ = assets;
        db_ = assets.Database;
        ModeProfile = profile ?? db_.ModeProfile;
        renderSink_ = renderSink;
        zoneLoaded_ = flags => db_.IsZoneTypeLoaded(flags);
        if (Lui.Lui.Assets != null || Lui.Lui.Engine != null || Lui.Lui.RenderHost != null)
            throw new InvalidOperationException("A live LUI host must retire before another host can bind");
        Memory = new HksMemory();
        Vm = new HksVm(Memory);
        Dvars = new Dvars();
        Engine = new LuiCodEngine
        {
            Assets = assets,
            ModeProfile = ModeProfile,
            sessionModeState = ModeProfile.IsZombies ? 0x10 : 0,
            PlayersFiles = playersFiles ?? new LuiCodMemoryPlayersFiles(),
            Dvars = Dvars,
            displayWidth = displayWidth,
            displayHeight = displayHeight,
            aspectRatioWindow = (float)displayWidth / displayHeight,
            currentLanguage = language,
            // The Zombies client's GUMP commands (CL_LoadGump / FlushGump) run DB_LoadGump / DB_FlushGump on its database.
            RuntimeGump = ModeProfile.IsZombies ? new LuiCodRuntimeGump(db_) : null,
        };
        Dvars.Print = text => Print?.Invoke(text);
        Engine.Print = text => Print?.Invoke(text);
        Engine.CbufAddText = (lcn, text) => CommandBuffer.Add((lcn, text));
        Engine.PartyClient = this;
        Engine.ConnectionStateProvider = () => ConnectionState;
        Engine.Cmd.Print = text => Print?.Invoke(text);
        InitKbuttons();

        try
        {
            Lui.Lui.Assets = this;
            Lui.Lui.Engine = this;
            Lui.Lui.RenderHost = this;
            Lui.Lui.RenderSink = renderSink;
            LuiCod.DB_IsZoneTypeLoaded = zoneLoaded_;

            Hks.Hks.hks_bindRawFileSource(Memory, this);
            Dvars.ConfigureCsv = () => assets_.FindRawFile("configure.csv")?.Bytes;
            using (Enter())
            {
                Lui.Lui.LUI_MapGlobals(Memory);
                LuiCod.LUI_CoD_MapGlobals(Memory);
                LuiCod.RegisterHeapCallbacks();
                Lui.Lui.LUI_RegisterPart2Natives();   // LUI part 2's C functions (process-wide, before LUI_Init)
                Lui.Lui.LUI_RegisterHudElementNatives();   // the in-game HUD element methods (LuiElementHud.cs)
                Lui.Lui.LUI_RegisterCompassElementNatives();   // the compass element methods (LuiElementCompass.cs)
                Lui.Lui.LUI_RegisterEntityContainerNatives();   // the entity container methods (LuiElementEntityContainer.cs)
                Lui.Lui.LUI_RegisterObjectiveProgressNatives();   // setupObjectiveProgress (LuiElementObjectiveProgress.cs)
                Lui.Lui.LUI_RegisterBombTimerNatives();   // setupBombTimer (LuiElementBombTimer.cs)
            }
        }
        catch
        {
            DetachOwnedSeams();
            throw;
        }
    }

    /// <summary>The machine facts the retail boot reads (display modes, CPU, sound devices, paths); set before
    /// <see cref="ComInit"/>.</summary>
    public IT6HardwareFacts? Hardware { get; set; }

    bool comInitDone_;
    bool booted_;

    /// <summary>
    /// The retail boot up to the front end, in t6mp order (DvarCatalog.g.cs): WinMain's registering calls after
    /// Dvar_Init (Con_InitChannels, Live_Base_Init), then Com_Init's try body (t6mp 0088d620) with its boot steps at
    /// their retail positions -- GamerProfile_InitOnce, LUI_CoD_InitMemory ("LUI_Main"), the startup configs, the
    /// hardware profile, the renderer's R_Init, Live_Init (BG_UnlockableItemsInit), the gamer profiles (006d8e50) -- and
    /// com_fullyInitialized (0088df85). The front end follows: <see cref="PrepareFrontEnd"/> (the frontend-assets
    /// load), the host's front-end zone load, <see cref="Init"/>(true) (CL_StartHunkUsers -> CL_InitUI).
    /// </summary>
    public void ComInit()
    {
        if (Hardware == null)
            throw new InvalidOperationException("LuiCodHost.ComInit: the host supplies the machine facts (Hardware) first");
        using (Enter())
        {
            BgParse.Com_InitParse();   // WinMain's second call (0055d6c0 -> 00582650), before its registering calls
            Dvars.Boot(this, Dvars.WinMain_RegisterDvars);
            Dvars.Boot(this, Dvars.Com_Init_Try_Block_Function);
            // Live_Init's MatchMakingInfo and its dwNetStart(0) (006d8f3e..006d8f83; Live_Base_Init's 0052f788 call
            // started the same LAN net earlier), the party console commands (Party_Init 0055d990, the client list
            // 00693aa0, Live_Init's "leaveAllParties"), then the Live user pump the try body runs after Live_Init
            // (0067e600 at 0088d697 ..: WIN_STATUS_NOT_CONNECTED becomes offline (0xc) without a Steam user).
            LuiCodParty.Live_Init_MatchMakingInfo(Memory, DedicatedValue() != 0);
            LuiCodParty.Party_RegisterCommands(Engine.Cmd);
            // Retail popup/direct routes converge here; retirement occurs only after this callback unwinds.
            Engine.Cmd.Cmd_AddCommand("startZombies", 0x0061f6e0, cmd => SubmitModeRequest(T6ProductMode.Zombies, cmd));
            Engine.Cmd.Cmd_AddCommand("startMultiplayer", 0x004c4700, cmd => SubmitModeRequest(T6ProductMode.Multiplayer, cmd));
            // Com_Init's "loadcommonff" (0088dda6: Com_LoadCommonFastFile 0088d0b0), the database's (XAssetDatabase).
            Engine.Cmd.Cmd_AddCommand("loadcommonff", 0x0088d0b0, _ => db_.LoadCommonFastFile());
            // The client's "clearKeyStates" (registered by 00693f60 at 006940b5; the key-binding menus exec it):
            // t6mp 00670410 is Key_ClearStates(0) (004584b0).
            Engine.Cmd.Cmd_AddCommand("clearKeyStates", 0x00670410, _ => Key_ClearStates(0));
            Engine.Cmd.Cmd_AddCommand("execcontrollerbindings", 0x004af030, _ => Engine.GamerProfile.GamerProfile_ExecControllerBindings(0, CG_UpdateVehicleBindings));
            LuiCodParty.Live_UserPump_desc(0);
            // CL_Init(0) (005b4430, from Com_Init): the catalog replays its dvar statements; its last statement marks
            // the local client's UI as initialised (005b44b2: clientUIActives[0].flags |= 2), the bit CL_InitLoad,
            // CL_StartHunkUsers and CL_MapLoading look for.
            Engine.clientUIActiveFlags |= 2;
            SystemLinkAlways_NotRetail();
            Com_StartupVariable_NotRetail();
        }
        ComInitComplete();
        booted_ = true;
    }

    /// <summary>
    /// NOT RETAIL: the host's startup variables (`+set name value` / `+seta name value` of a command line), applied at
    /// the end of Com_Init's try body. t6mp compiled the command line out: WinMain (0055d6c0) reads lpCmdLine only for
    /// "nosnd", "shield" (0055d770 / 0055d78a, 005f7b20 = strstr) and FriendXuidToJoinOnBoot (008d8ac0), and Com_Init
    /// (00563ad0) passes "" (00c18f98) with no Com_ParseCommandLine / Com_StartupVariable / Com_AddStartupCommands in
    /// its try body (0088d620) or tail. The dedicated compile keeps them (server Com_ParseCommandLine 00666ce0:
    /// console lines split at '+' and '\n', at most 0x20; Com_StartupVariable 006670f0 with a NULL match: each line
    /// tokenized, "set" -> Dvar_Set_f, "seta" -> Dvar_SetA_f); this is that behaviour for a host that needs a dvar the
    /// retail PC client has no user route to (e.g. `developer`, which gates MainMenu's SYSTEM LINK entry). Null: none.
    /// Other '+' commands are the host console's (the Ferrite engine runs its own startup commands).
    /// </summary>
    public string? StartupCommandLine { get; set; }

    /// <summary>
    /// NOT RETAIL (port decision, T6FrontEndScope.md "Party and system-link lobby"): MainMenu always offers SYSTEM LINK.
    /// Retail adds the entry only when `developer` &gt; 0 (mainmenu.lua main/3 instructions 684..709:
    /// `Dvar.developer:get() &gt; 0` and not Engine.IsBetaBuild()), and t6mp has no user route to `developer`, so a retail
    /// PC launch never shows it. With this set, Com_Init's end runs `set developer 1` BEFORE the startup variables
    /// (<see cref="StartupCommandLine"/>), so `+set developer 0` on the command line restores the retail menu. In the
    /// port `developer` is read only by the LUI scripts' `Dvar.developer:get()` (the C# engine and GSC VM read no
    /// developer dvar; nothing prints through Com_DPrintf). The Ferrite client sets it (T6Client); the headless hosts
    /// keep the retail default (false), which the front-end goldens are recorded with.
    /// </summary>
    public bool SystemLinkAlways { get; set; }

    void SystemLinkAlways_NotRetail()
    {
        if (SystemLinkAlways)
            Engine.Cmd.Cbuf_ExecuteBuffer(0, 0, "set developer 1"u8);
    }

    void Com_StartupVariable_NotRetail()
    {
        if (string.IsNullOrEmpty(StartupCommandLine))
            return;
        // server 00666ce0: com_consoleLines[0] is the text before the first '+'; a new line starts after each '+' / '\n'.
        var lines = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (char c in StartupCommandLine)
        {
            if (c == '+' || c == '\n')
            {
                if (lines.Count + 1 == 0x20)
                    break;
                lines.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        lines.Add(current.ToString());
        foreach (string line in lines)
        {
            string trimmed = line.TrimStart(' ', '\t');
            int space = trimmed.IndexOfAny([' ', '\t']);
            string command = space < 0 ? trimmed : trimmed[..space];
            if (string.Equals(command, "set", StringComparison.OrdinalIgnoreCase))
                Engine.Cmd.Cbuf_ExecuteBuffer(0, 0, System.Text.Encoding.Latin1.GetBytes(line));
            else if (string.Equals(command, "seta", StringComparison.OrdinalIgnoreCase))
                throw new HksTrapException(0x006670f0, "Com_StartupVariable: `seta` (Dvar_SetA_f) is not transcribed yet");
        }
    }

    void RequireBoot(string what)
    {
        if (!booted_)
            throw new InvalidOperationException($"LuiCodHost.{what}: the retail boot (ComInit) has not run");
    }

    /// <summary>A record of the text Cbuf_AddText queued (Engine.Exec and friends): (local client, bytes). The
    /// command system (<see cref="LuiCodEngine.Cmd"/>) executes it at the next <see cref="Cbuf_Execute"/>.</summary>
    public readonly List<(int LocalClientNum, byte[] Text)> CommandBuffer = [];

    /// <summary>
    /// Com_Init's startup configs (t6mp 0088d717..0088d7cd, after CL_InitKeyCommands): the local client's controller
    /// (005bc840: clientGameStates[0].controllerIndex = 0), "exec default_mp.cfg", "exec default_mp_controls_&lt;language&gt;.cfg"
    /// when that RawFile exists (the language name 005a9250: "english" on a dedicated server, else the one
    /// localization_mp.txt names) else "exec default_mp_controls.cfg", "binds bindings_mp.bdg" (the players
    /// directory) and "updateMustHaveBindings", queued, then Com_Frame's command execution (0056d1b0) twice.
    /// </summary>
    public void ExecStartupConfigs()
    {
        using (Enter())
        {
            Engine.clientGameStates[0].controllerIndex = 0;
            var cmd = Engine.Cmd;
            cmd.Cbuf_AddText(0, "exec default_mp.cfg\n"u8);
            string language = Loader.T6Languages.Name(Engine.currentLanguage);
            string controls = $"default_mp_controls_{language}.cfg";
            if (controls.Length > 0x3f)
                controls = controls[..0x3f];
            if (Engine.Assets!.FindRawFile(controls) != null)
                cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes($"exec {controls}\n"));
            else
                cmd.Cbuf_AddText(0, "exec default_mp_controls.cfg\n"u8);
            cmd.Cbuf_AddText(0, System.Text.Encoding.Latin1.GetBytes($"binds {ModeProfile.BindingFile}\n"));
            cmd.Cbuf_AddText(0, "updateMustHaveBindings\n"u8);
        }
        Cbuf_Execute();
        Cbuf_Execute();
    }

    /// <summary>The end of Com_Init (t6mp 0088df85: com_fullyInitialized = 1): from then on a missing exec file is
    /// silent.</summary>
    public void ComInitComplete()
    {
        using (Enter())
            Engine.comFullyInitialized = true;
    }

    /// <summary>
    /// Com_Init's hardware-profile step (t6mp 0088d7de): HardwareProfile_Init + HardwareProfile_Load (004de8d0:
    /// 008d8010, 008d8240 from players/hardware_mp.chp, the dvars' reset values when it is missing) and, when a valid
    /// file was loaded, HardwareProfile_ApplyToDvars (00441d50). Needs the startup zones (ddl/profile_hardware.ddl)
    /// and the boot dvars; the host runs it once at boot, before the UI starts.
    /// </summary>
    public void InitHardwareProfile()
    {
        using (Enter())
        {
            var profile = Engine.HardwareProfile;
            profile.HardwareProfile_Init();
            if (profile.HardwareProfile_Load())
                profile.HardwareProfile_ApplyToDvars();
        }
    }

    /// <summary>
    /// t6mp 0056d1b0: Com_Frame's per-client command execution (Com_Frame 0088cb8e / 0088cd8c / ...): the client's
    /// "inside Cbuf_Execute" byte (0253dd40) around Cbuf_Execute(lcn, controller) (00889290), then 004ccd30, which runs
    /// the second command buffer (0253dd34) that nothing in the image writes after Cbuf_Init: empty. The host calls
    /// this once per frame, as Com_Frame does, with PC's local client 0 and its controller.
    /// </summary>
    public void Cbuf_Execute()
    {
        using (Enter())
        {
            Engine.cmdInsideCbufExecute = true;
            try
            {
                Engine.Cmd.Cbuf_Execute(0, LuiCodSeam.Com_LocalClient_GetControllerIndex(0));
            }
            finally
            {
                Engine.cmdInsideCbufExecute = false;
            }
        }
    }

    /// <summary>Makes this host's VM, dvars and engine state current on the calling thread until disposed.</summary>
    public Scope Enter() => new(Vm.Enter(), Dvars.Enter(), Engine.Enter());

    public readonly struct Scope(HksVm.Scope vm, Dvars.Scope dvars, LuiCodEngine.Scope engine) : IDisposable
    {
        public void Dispose()
        {
            engine.Dispose();
            dvars.Dispose();
            vm.Dispose();
        }
    }

    /// <summary>Sets the frame clock (the retail frame's Sys_Milliseconds) without running a frame.</summary>
    public void SetTime(int realTimeMs) => clock_ = realTimeMs;

    // ===========================================================================================================
    // Lifecycle
    // ===========================================================================================================

    /// <summary>
    /// The frontend-assets load's LUI_CoD_AllocExtraFrontendMemory (t6mp 006fa8b0): "LUIExtra" and the frontend pools.
    /// Retail calls it before the frontend zones are queued, so its LUI_CoD_Init(true) fails the patch_ui_mp test and
    /// shuts the state down again; call it before the front-end zones are loaded to reproduce that.
    /// </summary>
    public void PrepareFrontEnd()
    {
        RequireBoot(nameof(PrepareFrontEnd));
        using (Enter())
        {
            // t6mp 00649f20's registrations and dvar sets (DB_LoadXAssets' gump dvars, com_maxclients) come first: its
            // LUI_CoD_AllocExtraFrontendMemory follows the unload of the previous zones.
            Dvars.Boot(this, Dvars.CL_Client_InitFrontendXAssets_desc);
            LuiCod.LUI_CoD_AllocExtraFrontendMemory();
            // 00649fe2..0064a01f: R_UI3D_OnetimeInit(vidConfig.displayWidth, displayHeight, 1, 1) (00738630), then
            // R_UI3D_SetupTextureWindow(0, 0, 0, 1, 1) (00738ba0): window 0 is the whole $ui3d target. The window's
            // scrPlaceFull copy (00738600 / 0049de00) is not modelled (LuiUi3d.cs).
            Lui.Lui.R_UI3D_OnetimeInit((int)Engine.displayWidth, (int)Engine.displayHeight, 1, true);
            Lui.Lui.R_UI3D_SetupTextureWindow(0, 0.0f, 0.0f, 1.0f, 1.0f);
        }
    }

    /// <summary>
    /// frontEnd: CL_InitUI (t6mp 005e05e0): under the LUI critical section LUI_CoD_Shutdown and LUI_CoD_Init(true);
    /// cls.uiStarted = 1 (UI_InitOnceForAllClients, the remote-screen bracket, Sys_SyncDatabase and DB_PostLoadXZone
    /// belong to the renderer / database). Needs the "LUIExtra" memory: PrepareFrontEnd runs first if it has not.
    /// In game: the level load's LUI_CoD_FreeExtraFrontendMemory(true) (006a7640 from Com_Client_UnloadFrontEnd),
    /// which ends in LUI_CoD_Init(false) (the not-frontend branch builds the HUD root).
    /// </summary>
    /// <summary>
    /// The Zombies client's UI dvars that the t6mp catalog does not hold [recomp source_part130 UI_Project_Zombie_RegisterDvars and source_part32 (the sSessionModeState & 0x10 block of the
    /// client init): ui_mapstartlocation's twin ui_zm_mapstartlocation, tu6_startMovieEarly]; the gamemodegroup list zclassic / zsurvival / zencounter is [t6zm-data] (the enum table in t6zm.exe's
    /// data). The lobby Lua reads them (Dvar.ui_zm_mapstartlocation:get() ...: "Dvar ... doesn't exist" otherwise).
    /// </summary>
    void RegisterZombieUiDvars_desc()
    {
        var d = Dvars;
        if (d.Dvar_FindVar("ui_zm_useloadingmovie"u8) == null)
            d.Dvar_RegisterBool("ui_zm_useloadingmovie"u8, false, 0x0, "Play and render a loading movie instead of static screen (mapname_load)");
        if (d.Dvar_FindVar("ui_zm_outromovie"u8) == null)
            d.Dvar_RegisterString("ui_zm_outromovie"u8, ""u8, 0x4000, "Play specified movie when loading back to the frontend");
        if (d.Dvar_FindVar("ui_zm_gamemodegroup"u8) == null)
            d.Dvar_RegisterEnum("ui_zm_gamemodegroup"u8, ["zclassic"u8.ToArray(), "zsurvival"u8.ToArray(), "zencounter"u8.ToArray()], 0, 0x0,
                "Current zombie gamemode group name, like zclassic, zsurvival or zencounter");
        if (d.Dvar_FindVar("ui_zm_playtest"u8) == null)
            d.Dvar_RegisterBool("ui_zm_playtest"u8, false, 0x0, "indicate if it is for play test");
        if (d.Dvar_FindVar("ui_zm_mapstartlocation"u8) == null)
            d.Dvar_RegisterString("ui_zm_mapstartlocation"u8, ""u8, 0x0, "Current zombie map start location");
        if (d.Dvar_FindVar("tu6_startMovieEarly"u8) == null)
            d.Dvar_RegisterBool("tu6_startMovieEarly"u8, true, 0x20000, "start zm_highrise load movie earlier");
    }

    public void Init(bool frontEnd)
    {
        RequireBoot(nameof(Init));
        using (Enter())
        {
            if (ModeProfile.IsZombies)
                RegisterZombieUiDvars_desc();
            if (frontEnd)
            {
                if (LuiCod.g_luiExtraMemory == 0)
                    LuiCod.LUI_CoD_AllocExtraFrontendMemory();
                // CL_InitUI (005e05e0) starts with UI_InitOnceForAllClients (UI_RegisterDvars, UI_LoadMaps, ...).
                Dvars.Boot(this, Dvars.CL_InitUI);
                RegisterConnectScreenDvars_desc();
                Engine.InitializeLegacyUiMenus();
                Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
                try
                {
                    LuiCod.LUI_CoD_Shutdown();
                    LuiCod.LUI_CoD_Init(true);
                }
                finally
                {
                    Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
                }
                UiStarted = true;
                hunkUsersStarted_ = true;   // CL_StartHunkUsers (004316a0), the boot's caller of CL_InitUI
                ComInitTail();
            }
            else
            {
                if (LuiCod.g_luiExtraMemory != 0)
                {
                    LuiCod.LUI_CoD_FreeExtraFrontendMemory(true);
                }
                else
                {
                    LuiCod.LUI_CoD_Shutdown();
                    LuiCod.LUI_CoD_Init(false);
                }
                UiStarted = true;
            }
        }
    }

    /// <summary>
    /// Test entry: LUI_CoD_Init(<paramref name="frontEnd"/>) on a process with no LUI state yet and no "LUIExtra"
    /// block, without CL_InitUI's LUI_CoD_Shutdown (so no lua_close runs). Not a retail sequence: it lets a check reach
    /// the frontend while a close-time VM path is still a trap. Sets cls.uiStarted like CL_InitUI.
    /// </summary>
    public void InitWithoutClose(bool frontEnd)
    {
        RequireBoot(nameof(InitWithoutClose));
        using (Enter())
        {
            if (frontEnd)
                Dvars.Boot(this, Dvars.CL_InitUI);
            LuiCod.LUI_CoD_Init(frontEnd);
        }
        UiStarted = true;
        if (frontEnd)
            ComInitTail();
    }

    // Com_Init's statements after CL_StartHunkUsers (00563bf4..00563c32), once, after the first front-end UI start.
    void ComInitTail()
    {
        if (comInitDone_)
            return;
        comInitDone_ = true;
        using (Enter())
            Dvars.Boot(this, Dvars.Com_Init_Tail);
    }

    // =============================================================================================================
    // IDvarBootHost: the boot steps the dvar catalog reaches
    // =============================================================================================================

    IT6HardwareFacts IDvarBootHost.Hardware =>
        Hardware ?? throw new InvalidOperationException("the boot dvar catalog needs the host's machine facts (LuiCodHost.Hardware)");

    int IDvarBootHost.LanguageIndex => Engine.currentLanguage;

    int IDvarBootHost.SessionModeState => Engine.sessionModeState;

    byte[] IDvarBootHost.LanguageName => System.Text.Encoding.Latin1.GetBytes(Loader.T6Languages.Name(Engine.currentLanguage));

    void IDvarBootHost.GamerProfile_InitOnce() => Engine.GamerProfile.GamerProfile_InitOnce();

    void IDvarBootHost.LUI_CoD_InitMemory() => LuiCod.LUI_CoD_InitMemory();

    void IDvarBootHost.ExecStartupConfigs() => ExecStartupConfigs();

    void IDvarBootHost.InitHardwareProfile() => InitHardwareProfile();

    void IDvarBootHost.Cbuf_AddText(int localClientNum, ReadOnlySpan<byte> text) => Engine.Cmd.Cbuf_AddText(localClientNum, text);

    void IDvarBootHost.Cbuf_Execute() => Cbuf_Execute();

    void IDvarBootHost.Perks_CalculateStringHashes() => BgPerks.Perks_CalculateStringHashes();

    void IDvarBootHost.LiveStats_SetupStates() => Engine.LiveStats_SetupStates();

    void IDvarBootHost.BG_UnlockableItemsInit() => Engine.Unlockables.BG_UnlockableItemsInit();

    void IDvarBootHost.Com_GametypeSettings_Init() => Engine.GametypeSettings.Com_GametypeSettings_Init();

    // UI_InitOnceForAllClients' list loads (005010c0), which the catalog reaches at UI_LoadMaps' position:
    // 0050111c UI_LoadGameTypes_desc (00450900, the gametype lists from maps/mp/gametypes/*.txt), 00501121
    // UI_LoadGametypesTable_desc (005b44f0, the gametypesTable.csv list at 0295c47c..), 00501126 UI_LoadMaps (006a1e10,
    // the map list from mp/mapsTable.csv and ui_mapCount), then the three talking icons (00501136..0050116c). The loads
    // are independent of each other.
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005cdf90 (Content_Init): its first call 004ccf30 frees the 48 content-pack slots. The catalog reaches this
    // step there; Content_Init's seven Content_AddPack calls (005cdf9f..005cdfd4, after the two dvar registrations of
    // 00699590 and the mtx_* commands of 00526200) run here with it: they read only the `dedicated` dvar and the Steam
    // client, neither of which those two calls touch, so the slots are the same.
    // ---------------------------------------------------------------------------------------------------------------
    void IDvarBootHost.Content_InitPacks()
    {
        LuiCodContent.Content_InitSlots();
        LuiCodContent.Content_AddKnownPacks();
    }

    void IDvarBootHost.UI_LoadMaps()
    {
        UiLists.UI_LoadGameTypes_desc();
        UiLists.UI_LoadGametypesTable_desc();
        UiLists.UI_LoadMaps(Dvars);
        LuiCod.UI_RegisterTalkingIcons_desc();   // 00501136..0050116c
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006d8e50 (Com_Init 0088df3c, descriptive): nothing with G_ExitAfterConnectPaths (g_connectpaths >= 2);
    // GamerProfile_InitAllProfiles (006f1000); Com_ResetControllerFlags(0) (00420e10); the per-controller Live
    // sign-in pass (0050b870): controller 0 in sign-in state 0 signs in locally (005e07c0 -> 00924610: state 1, then
    // the profile half 004cd1e0 Live_ProfileSignedInLocally_desc); then the primary controller's flags are reset when
    // it is not initialised (004239f0 / 00420e10).
    // ---------------------------------------------------------------------------------------------------------------
    void IDvarBootHost.InitGamerProfiles()
    {
        if (Dvars.Dvar_GetInt(Dvars.Dvar_FindVar("g_connectpaths"u8)) >= 2)
            return;
        var profile = Engine.GamerProfile;
        profile.GamerProfile_InitAllProfiles();
        profile.Com_ResetControllerFlags(0);
        // The port's Live user record starts signed in locally (state 1, LuiCodSeam.Core.cs), so the local profile
        // is logged in and loads persisted players/user_mp.cgp (or user_zm.cgp) and players/user_common.cgp.
        profile.isLoggedIn = true;
        profile.GamerProfile_LoadFromPlayersFiles(0);
        LuiCodParty.Live_SignInLocally_Identity_desc(0);
        if (Engine.liveSignInState == 0)
        {
            Engine.liveSignInState = 1;
            profile.Live_ProfileSignedInLocally_desc(0);
        }
        int primary = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (!profile.Com_GetControllerFlag(primary))
            profile.Com_ResetControllerFlags(primary);
    }

    /// <summary>True while a LUI state exists (LUI::luaVM != NULL).</summary>
    public bool IsRunning
    {
        get
        {
            using (Enter())
                return Lui.Lui.LUI_luaVM != 0;
        }
    }

    /// <summary>
    /// One client frame of LUI: Sys_Milliseconds = <paramref name="realTimeMs"/> (unless <see cref="Clock"/> is set),
    /// then LUI_CoD_RunFrame (t6mp 004f58c0) for the primary local client, as UI_Refresh calls it from
    /// SCR_DrawScreenField.
    /// </summary>
    /// <summary>
    /// Com_Frame's client statements up to the screen update (t6mp 0088c890): the task pump (0088cb73), the command
    /// buffer (0088cb8e), CL_RunOncePerClientFrame's Live half (0088cd78) and the command buffer again (0088cd8c).
    /// </summary>
    public void ComFrame(int realTimeMs)
    {
        FlushModifiedBindings();
        TaskFrame();
        Cbuf_Execute();
        ApplyPendingVidRestart();
        ClientFrame(realTimeMs);
        Cbuf_Execute();
        ApplyPendingVidRestart();
    }

    // t6mp 0088c8a3..0088c8c5 (com_frame_client.cpp:377-384): once Com_Init finished, flush dirty keybindings to
    // players/bindings_mp.bdg (or bindings_zm.bdg) on the next frame.
    void FlushModifiedBindings()
    {
        using (Enter())
        {
            if (Engine.comFullyInitialized && Engine.bindingsModified)
                SaveBindings();
        }
    }

    // t6mp 00736210: consume dx.vidRestart queued by CL_Vid_Restart_f: commit latched video dvars so Current matches
    // Latched (preventing SyncHardwareProfileWithDvars from reverting them), refresh window aspect dvars, and notify
    // the host renderer/window to apply the new mode.
    void ApplyPendingVidRestart()
    {
        using (Enter())
        {
            if (!Engine.dxVidRestart)
                return;
            Engine.dxVidRestart = false;
            Dvars.Dvar_MakeLatchedValueCurrent(Dvars.Dvar_FindVar("r_mode"u8));
            Dvars.Dvar_MakeLatchedValueCurrent(Dvars.Dvar_FindVar("r_fullscreen"u8));
            Dvars.Dvar_MakeLatchedValueCurrent(Dvars.Dvar_FindVar("r_aaSamples"u8));
            Dvars.Dvar_MakeLatchedValueCurrent(Dvars.Dvar_FindVar("r_monitor"u8));
            Dvars.Dvar_MakeLatchedValueCurrent(Dvars.Dvar_FindVar("r_texFilterQuality"u8));
            int width = (int)Engine.displayWidth;
            int height = (int)Engine.displayHeight;
            if (Dvars.Dvar_FindVar("r_mode"u8) is { } modeDvar &&
                TryParseResolution(System.Text.Encoding.Latin1.GetString(Dvars.Dvar_DisplayableValue(modeDvar)), out int mw, out int mh))
            {
                width = mw;
                height = mh;
            }
            bool fullscreen = Dvars.Dvar_GetInt(Dvars.Dvar_FindVar("r_fullscreen"u8)) != 0;
            Dvars.RefreshWindowSettings(width, height, fullscreen);
            Engine.OnVideoSettingsApplied?.Invoke();
        }
    }

    /// <summary>NOT RETAIL: the host window's size changed (a resize, or a video mode applied). Updates the vidConfig
    /// display size, the window aspect dvars and the LUI roots' bounds so the UI lays out at the real size instead of the
    /// size it booted with.</summary>
    public void ResizeDisplay(int width, int height, bool fullscreen)
    {
        if (width <= 0 || height <= 0 || (Engine.displayWidth == (uint)width && Engine.displayHeight == (uint)height))
            return;
        using (Enter())
        {
            Engine.displayWidth = (uint)width;
            Engine.displayHeight = (uint)height;
            Engine.aspectRatioWindow = (float)width / height;
            if (Dvars.Dvar_FindVar("r_aspectRatio"u8) is not null)
                Dvars.RefreshWindowSettings(width, height, fullscreen);
            if (IsRunning)
                LuiCod.LUI_CoD_ResizeRoots(Engine);
        }
    }

    internal static bool TryParseResolution(string text, out int width, out int height)
    {
        width = height = 0;
        int x = text.IndexOf('x');
        if (x < 0)
            x = text.IndexOf('X');
        if (x <= 0 || x >= text.Length - 1)
            return false;
        return int.TryParse(text.AsSpan(0, x).Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out width) &&
               int.TryParse(text.AsSpan(x + 1).Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out height) &&
               width > 0 && height > 0;
    }

    /// <summary>Com_Frame's task pump (t6mp 0088cb73: TaskManager2_TaskFrame(0) 004cd410), before its first command
    /// buffer execution.</summary>
    public void TaskFrame()
    {
        using (Enter())
        {
            Engine.GumpCompletionCheck?.Invoke();
            LuiCodParty.TaskManager2_TaskFrame(0);
        }
    }

    /// <summary>
    /// CL_RunOncePerClientFrame's Live half (t6mp 0047d1e0 -> 006fa530 / 006a2cf0: the Live user pump, the Live frame,
    /// the prober and both parties' frames) for the primary local client, with the milliseconds since the previous
    /// call. Com_Frame runs it (0088cd78) between its two command buffer executions (0088cb8e / 0088cd8c), before the
    /// screen update.
    /// </summary>
    public void ClientFrame(int realTimeMs)
    {
        int msec = clientFrameTime_ < 0 ? 0 : realTimeMs - clientFrameTime_;
        clientFrameTime_ = realTimeMs;
        using (Enter())
            LuiCodParty.CL_RunOncePerClientFrame_desc(Engine.primaryLocalClient, msec);
    }

    int clientFrameTime_ = -1;

    public void RunFrame(int realTimeMs)
    {
        clock_ = realTimeMs;
        using (Enter())
        {
            Engine.uiDcRealTime = realTimeMs;   // UI_UpdateTime (00533a20), as SCR_DrawScreenField runs it first
            Lui.Lui.LUI_CoD_RunFrame(Engine.primaryLocalClient);
        }
    }

    /// <summary>The cgame's native 2D hud elem pass (t6mp CG_Draw2dHudElems 006ff2f0): CG_DrawActive (0079b910) runs the
    /// background pass (foreground false) before and the foreground pass (true, 007ee549) after the scene, ahead of the
    /// frame's LUI render. The caller owns that order and the view placement (<c>Engine.hudDraw.scrPlaceView</c>).</summary>
    public void DrawHudElems(bool foreground)
    {
        using (Enter())
            Engine.hudDraw.CG_Draw2dHudElems(Engine.primaryLocalClient, foreground);
    }

    /// <summary>LUI_CoD_Shutdown (t6mp 005fd790).</summary>
    public void Shutdown()
    {
        using (Enter())
            LuiCod.LUI_CoD_Shutdown();
        UiStarted = false;
    }

    /// <summary>Close the VM before releasing any database-backed seams. A failed close remains owned and retryable.</summary>
    public void Dispose()
    {
        if (disposed_)
            return;
        if (!ReferenceEquals(Lui.Lui.Assets, this))
            throw new InvalidOperationException("Cannot close a LUI host after another owner has replaced its seams");
        Quiesce(requireIdleFrontend: false);
        Shutdown();
        DetachOwnedSeams();
        disposed_ = true;
    }

    void DetachOwnedSeams()
    {
        if (ReferenceEquals(Lui.Lui.Assets, this)) Lui.Lui.Assets = null;
        if (ReferenceEquals(Lui.Lui.Engine, this)) Lui.Lui.Engine = null;
        if (ReferenceEquals(Lui.Lui.RenderHost, this)) Lui.Lui.RenderHost = null;
        if (ReferenceEquals(Lui.Lui.RenderSink, renderSink_)) Lui.Lui.RenderSink = null;
        if (ReferenceEquals(LuiCod.DB_IsZoneTypeLoaded, zoneLoaded_)) LuiCod.DB_IsZoneTypeLoaded = null;
        Hks.Hks.hks_bindRawFileSource(Memory, null);
        Dvars.ConfigureCsv = null;
        Engine.CbufAddText = null;
        Engine.CbufExecuteBuffer = null;
        Engine.ConnectionStateProvider = null;
        Engine.UIPlaySound = null;
        Engine.SndSetFrontendMusic = null;
        Engine.Print = null;
        Engine.Cmd.Print = null;
        Dvars.Print = null;
        Engine.Assets = null;
        Engine.ClientCommands = null;
        Engine.ServerCommands = null;
        Engine.PartyClient = null;
        // These globe flags are mode-owned, and only the serialized active host may reset them.
        Lui.Lui.s_completedPlaylistPopulation = false;
        Lui.Lui.s_PlaylistPopulationTextureReady = false;
        Engine.ClearKeys = null;
        Engine.ClearToggleAds = null;
        Engine.ActionSlotSelectWeapon = null;
        Engine.SwitchToInventoryWeapon = null;
        Engine.ScoreboardClose = null;
        Engine.ScoreboardToggle = null;
        Engine.OnHardwareSettingsApplied = null;
        Engine.OnVideoSettingsApplied = null;
        Engine.OnAudioSettingsApplied = null;
        Dvars.ClearBootHost();
        RequestFrontendMode = null;
        CgameSource = null;
        ClientViewAngles = null;
        LevelHost = null;
        LoadedFraction = null;
        Clock = null;
        Print = null;
        RecordEvent = null;
        TeamColors = null;
        ExecBinding = null;
        PreferredStanceIsStand = null;
    }

    void SubmitModeRequest(T6ProductMode target, LuiCodCmd cmd)
    {
        // Retail opened the other product's Steam app (another process). Here the game starts again with the other --product, so the
        // process, its Steam app id and its platform session all belong to the new product; only where the engine cannot relaunch (Play
        // In Editor, a headless harness) does the in-process switch below run.
        if (T6.Content.FerriteUi.T6ProductRelaunch.TryRequest(target, text => Print?.Invoke(text + "\n")))
            return;
        if (RequestFrontendMode is { } request)
            request(target, cmd.Cmd_ControllerIndex());
        else
            ShowFrontendMessage("Product switching is unavailable in this frontend host.");
    }

    internal string? FrontendIdentityFailure { get; private set; }

    internal bool ValidateFrontendIdentity()
    {
        using var scope = Enter();
        FrontendIdentityFailure = null;
        bool Fail(string reason)
        {
            FrontendIdentityFailure = reason;
            Print?.Invoke("Frontend readiness: " + reason);
            return false;
        }
        if (!IsRunning) return Fail("LUI VM is closed");
        if (((Engine.sessionModeState & 0x10) != 0) != ModeProfile.IsZombies) return Fail("session product bit disagrees with selected profile");
        foreach (var zone in ModeProfile.FrontendZones)
            if (zone.Name is not { } name || !db_.IsZoneLoaded(name)) return Fail("required frontend zone is absent: " + zone.Name);
        uint L = Lui.Lui.LUI_luaVM;
        uint top = Hks.Hks.L_top(L);
        try
        {
            Hks.Hks.hks_getfield(L, Hks.Hks.HKS_GLOBALSINDEX, "CoD"u8);
            Hks.Hks.hks_getfield(L, -1, "isZombie"u8);
            if ((Hks.Hks.hks_toboolean(L, -1) != 0) != ModeProfile.IsZombies) return Fail("CoD.isZombie disagrees with selected profile");
            uint root = Lui.Lui.LUI_GetRootElement(L, "UIRootFull"u8);
            if (root == 0) return Fail("UIRootFull is absent");
            var menuIds = new List<string>();
            return HasMainMenu(root, menuIds) || Fail("MainMenu is absent; element ids: " + string.Join(", ", menuIds));
        }
        finally { Hks.Hks.L_settop(L, top); }

        bool HasMainMenu(uint element, List<string> ids)
        {
            uint saved = Hks.Hks.L_top(L);
            try
            {
                Lui.Lui.LUI_PutElementOnTopOfStack(element, L);
                Hks.Hks.hks_getfield(L, -1, "id"u8);
                uint id = Hks.Hks.hks_tolstring(L, Hks.Hks.L_top(L) - 8, out _);
                if (id != 0)
                {
                    string text = System.Text.Encoding.Latin1.GetString(Memory.CString(id));
                    ids.Add(text);
                    if (text == "Menu.MainMenu") return true;
                }
            }
            finally { Hks.Hks.L_settop(L, saved); }
            for (uint child = Memory.U32(element + Hks.HL.LUIElement.firstChild); child != 0;
                child = Memory.U32(child + Hks.HL.LUIElement.nextSibling))
                if (HasMainMenu(child, ids)) return true;
            return false;
        }
    }

    internal bool HasUnsafeFrontendSession
    {
        get
        {
            if (!booted_) return false;
            using var scope = Enter();
            if (ConnectionState != 0 || Engine.demoPlaying || (Engine.sessionModeState & 4) != 0 ||
                (Engine.gameModeState & (1 << 5)) != 0 || Memory.U32(LuiCodParty.s_taskListHead) != 0)
                return true;
            foreach (uint party in new[] { LuiCodParty.g_lobbyData, LuiCodParty.g_partyData })
            {
                if (Memory.I32(party + 0x9588) != 0) return true; // joiningAnotherParty
                if (Memory.I32(party + 0x958c) == 0) continue;
                if (Memory.I32(party + 0x9584) == 0) return true; // remote host
                if (LuiCodParty.Party_CountMembersEvenIfInactive(party) != LuiCodParty.Party_CountLocalMembers_desc(party)) return true;
            }
            return false;
        }
    }

    internal void Quiesce() => Quiesce(requireIdleFrontend: true);

    void Quiesce(bool requireIdleFrontend)
    {
        using var scope = Enter();
        SaveBindings();
        if (booted_)
        {
            Engine.GamerProfile.GamerProfile_SaveChanges(0);
            LuiCodParty.Live_SaveLocalStats_NotRetail(true);
            if (requireIdleFrontend && HasUnsafeFrontendSession)
                throw new InvalidOperationException("A frontend session operation must finish before retirement");
            LuiCodParty.Party_StopParty(LuiCodParty.g_lobbyData, false);
            LuiCodParty.Party_StopParty(LuiCodParty.g_partyData, false);
        }
        Key_ClearStates(0);
        ResetClientInput();
        Engine.Cmd.ClearPending();
        CommandBuffer.Clear();
    }

    internal void ShowFrontendMessage(string message)
    {
        using var scope = Enter();
        LuiCodParty.Com_SetErrorMessage_desc(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(message)));
        UI_OpenErrorPopup(0);
    }

    void SaveBindings()
    {
        if (!Engine.bindingsModified) return;
        var text = new System.Text.StringBuilder("unbindall\nunbindallaxis\n");
        for (int key = 0; key < 256; ++key)
        {
            for (int slot = 0; slot < 2; ++slot)
            {
                int binding = Engine.keyBindings[key, slot];
                if (binding <= 0 || binding >= LuiCodKeys.s_bindingCommands.Length) continue;
                string name = System.Text.Encoding.Latin1.GetString(LuiCodKeys.Key_KeynumToString(key, false));
                text.Append(slot == 0 ? "bind " : "bind2 ").Append('"').Append(name).Append("\" \"")
                    .Append(LuiCodKeys.s_bindingCommands[binding]).Append("\"\n");
            }
        }
        for (int axis = 0; axis < Engine.gpadVirtualAxisReal.Length; ++axis)
        {
            int real = Engine.gpadVirtualAxisReal[axis], map = Engine.gpadVirtualAxisMap[axis];
            if (real < 0) continue;
            if ((uint)real >= LuiCodKeys.s_realAxisNames.Length || (uint)map >= LuiCodKeys.s_axisMapNames.Length)
                throw new InvalidOperationException("Cannot persist an invalid gamepad axis binding");
            text.Append("bindaxis ").Append(LuiCodKeys.s_realAxisNames[real]).Append(' ')
                .Append(LuiCodKeys.s_virtualAxisNames[axis]).Append(' ').Append(LuiCodKeys.s_axisMapNames[map]).Append('\n');
        }
        Engine.PlayersFiles.Write(ModeProfile.BindingFile, System.Text.Encoding.Latin1.GetBytes(text.ToString()));
        Engine.bindingsModified = false;
    }

    // ===========================================================================================================
    // ILuiAssets (DB_FindXAssetHeader over the plugin's database; zone memory is the database's address space)
    // ===========================================================================================================

    uint ILuiAssets.DefaultMaterial => db_.FindXAssetHeader(XAssetType.Material, "$default");

    uint ILuiAssets.FindMaterial(ReadOnlySpan<byte> name) =>
        db_.FindXAssetHeader(XAssetType.Material, System.Text.Encoding.Latin1.GetString(name));

    uint ILuiAssets.FindFont(ReadOnlySpan<byte> name) =>
        db_.FindXAssetHeader(XAssetType.Font, System.Text.Encoding.Latin1.GetString(name));

    byte ILuiAssets.ZoneU8(uint address) => assets_.Memory.U8(address);
    sbyte ILuiAssets.ZoneI8(uint address) => (sbyte)assets_.Memory.U8(address);
    ushort ILuiAssets.ZoneU16(uint address) => assets_.Memory.U16(address);
    int ILuiAssets.ZoneI32(uint address) => assets_.Memory.I32(address);
    uint ILuiAssets.ZoneU32(uint address) => assets_.Memory.U32(address);
    float ILuiAssets.ZoneF32(uint address) => assets_.Memory.F32(address);
    ReadOnlySpan<byte> ILuiAssets.ZoneCString(uint address) => assets_.CStringBytes(address);

    // ===========================================================================================================
    // IHksRawFileSource (the package loader's LUI_CoD_GetRawFile 00579380 and hks_RawFileReader's
    // lui_checksum_enabled read)
    // ===========================================================================================================

    byte[]? IHksRawFileSource.Find(string lowercasedPath) => assets_.FindRawFile(lowercasedPath)?.Bytes;

    bool IHksRawFileSource.ChecksumEnabled => Dvars.Dvar_GetBool(Dvars.lui_checksum_enabled);

    // ===========================================================================================================
    // ILuiEngine
    // ===========================================================================================================

    int ILuiEngine.Sys_Milliseconds() => Clock != null ? Clock() : clock_;

    void ILuiEngine.Sys_Sleep(int milliseconds)
    {
        if (Clock != null)
        {
            Thread.Sleep(milliseconds);
            T6ProfileFrameClock.Process?.Slept(milliseconds);        // NOT RETAIL: null outside a fixed-clock benchmark
            // Retail's wait loops (LiveStorage_WaitOnStats: the `map` command's stats wait runs up to waitOnStatsTimeout seconds on the
            // main thread) pump the window every turn. The engine cannot read the window's messages while this callback runs, so without
            // this the window is marked "Not Responding" for the whole wait.
            T6WindowPump.Service();
        }
        else
            clock_ += milliseconds;   // the frame clock advances by the time slept
    }

    bool ILuiEngine.Dvar_GetBool(ReadOnlySpan<byte> name) =>
        Dvars.Dvar_GetBool(Dvars.Dvar_FindVar(name) ?? throw UnknownDvar(name));

    int ILuiEngine.Dvar_GetInt(ReadOnlySpan<byte> name) =>
        Dvars.Dvar_GetInt(Dvars.Dvar_FindVar(name) ?? throw UnknownDvar(name));

    static InvalidOperationException UnknownDvar(ReadOnlySpan<byte> name) =>
        new($"LUI read the dvar '{System.Text.Encoding.Latin1.GetString(name)}', which the port does not register");

    // G_ExitAfterConnectPaths: the game module's g_connectpaths test; no server game runs in the LUI host.
    bool ILuiEngine.G_ExitAfterConnectPaths() => false;

    int ILuiEngine.Com_ControllerIndexes_GetPrimary() => LuiCodSeam.Com_ControllerIndexes_GetPrimary();

    int ILuiEngine.Com_ControllerIndex_GetLocalClientNum(int controllerIndex) =>
        LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);

    void ILuiEngine.dwRecordEventFormat(int controllerIndex, int eventType, string text) =>
        RecordEvent?.Invoke(controllerIndex, eventType, text);

    // ===========================================================================================================
    // ILuiRenderHost
    // ===========================================================================================================

    LuiFontIconInfo ILuiRenderHost.R_GetFontIconEntryInfo(ReadOnlySpan<byte> fontIconName, int size)
    {
        var info = assets_.GetFontIconEntryInfo(System.Text.Encoding.Latin1.GetString(fontIconName), size);
        return new LuiFontIconInfo(info.Material.Header, info.Width, info.Height);
    }

    float ILuiRenderHost.DB_GetLoadedFraction() =>
        LoadedFraction?.Invoke() ?? throw new HksTrapException(0x007057b0, "DB_GetLoadedFraction: the host provides no level load");

    bool ILuiRenderHost.Sys_IsMainThread() => true;

    int ILuiRenderHost.ClientConnectionState => ConnectionState;

    Vector4 ILuiRenderHost.TeamColor(bool allies) =>
        TeamColors?.Invoke(allies) ?? CL_UpdateColor(allies);

    void ILuiRenderHost.QueueWorker(Action work) => work();

    /// <summary>The C functions that ran and the traps that fired since <see cref="LuiCodCallReport.Reset"/>.</summary>
    public static IReadOnlyList<KeyValuePair<string, int>> CallReport => LuiCodCallReport.Calls;

    public static IReadOnlyList<KeyValuePair<string, int>> TrapReport => LuiCodCallReport.Traps;
}
