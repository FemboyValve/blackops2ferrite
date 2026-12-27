using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Content.FerriteUi;

// ============================================================================
// T6Client: the retail t6mp client's UI over one XAssetDatabase -- the front end, the level load's loading screen
// and the in-game LUI -- in the retail order (T6FrontEndScope.md "Init" and "Loading screen and menu -> match";
// Docs/T6ZoneLoadOrder.md "Front end"):
//   boot: LoadMpStartupZones (Com_InitCodeXAssets + DB_LoadGraphicsAssetsForPC) and R_Init's font-icon snapshot (the
//   caller, which owns the database), then LuiCodHost.ComInit (WinMain's Dvar_Init and registering calls, Com_Init's
//   try body 0088d620 with its boot steps), PrepareFrontEnd (CL_Client_InitFrontendXAssets_desc 00649f20 ->
//   LUI_CoD_AllocExtraFrontendMemory), LoadMpFrontEnd (DB_InitFrontendXAssets), Init(true) (CL_StartHunkUsers ->
//   CL_InitUI), then Com_Frame's front-end menu (LuiCodHost.ComFrameTail: with no party UI_GetFrontendMenu answers
//   none and UI_SetActiveMenu(1) sends "open_menu" MainMenu, opened on the next frame);
//   per client frame: Com_Frame's command execution (0056d1b0 -> Cbuf_Execute), then the screen field's LUI
//   (LuiCodHost.DrawScreenField: the front end's LUI_CoD_RunFrame, the connect screen, the in-game HUD) into the
//   canvas sink, then Com_Frame's front-end menu again (once per LUI state: t6mp 0088cdd5 / t6zm 0088b525).
//   match end: ShutdownLocalMatch (Com_ShutdownInternal's statements before SV_Shutdown), the host retires its server
//   and world, then CompleteLocalMatchShutdown (the statements after it and Com_Shutdown's): the same client, with
//   its party memory, returns to the front end, and Com_Frame's front-end menu opens the lobby the match started from.
//   level load: the retail `map` / `devmap` command (Engine.Exec, the host's console) runs the client transition
//   (LuiCodHost.MapLoad.cs: the front end unloaded, the in-game LUI with the retail loading screen) and hands the
//   level to the host at Com_LoadLevelFastFiles (ILuiCodLevelHost); the host's load progress is DB_GetLoadedFraction
//   and its live world the first snapshot (CL_FirstSnapshot: "first_snapshot", the loading screen closes).
// The machine facts the boot reads come from T6SystemHardwareFacts (the install directory as the working directory,
// the host's display size, windowed). The process actions of quit / startSingleplayer (ILuiCodHostActions) map to
// the Ferrite engine's quit.
// Traps and LUI errors raised by untranscribed engine functions during frames and input are reported (once per
// distinct message) and the client keeps running; a trap during the boot fails the boot.
// ============================================================================
internal sealed class T6Client : IDisposable
{
    static readonly bool ResidencyTraceEnabled =
        Environment.GetEnvironmentVariable("T6_RESIDENCY_TRACE") == "1" ||
        Environment.GetEnvironmentVariable("T6_HITCH_TRACE") == "1";

    IT6Online? online_;   // the engine facade this client installed (null: none, or the harness's)
    readonly T6UiAssets assets_;
    readonly XAssetDatabase database_;
    Func<int, bool>? contentPackEnabled_;
    readonly Action<string> report_;
    readonly HashSet<string> reported_ = new(StringComparer.Ordinal);
    readonly int language_;
    readonly LuiCodHost host_;
    readonly Action<string, string?> errorSink_;
    int luiErrorCount_;
    bool disposed_;
    bool quiesced_;
    bool residencySeen_;
    ulong lastPressureEvents_, lastEvictRequests_, lastTextureFallbackBinds_;
    bool lastDeviceLost_;
    public bool HasSuccessfulFrontendFrame { get; private set; }
    internal bool HasUnsafeFrontendSession => host_.HasUnsafeFrontendSession;
    public T6ModeProfile ModeProfile => host_.ModeProfile;
    internal ILuiCodPlayersFiles PlayersFiles => host_.Engine.PlayersFiles;

    public LuiCanvasRenderSink Sink { get; }
    public int DisplayWidth { get; private set; }
    public int DisplayHeight { get; private set; }

    /// <summary>NOT RETAIL: follows the host window's size (a resolution change in the options, a window resize, a new
    /// monitor) so the LUI is laid out and rendered at the real size, not the size it booted with.</summary>
    public void ResizeDisplay(int width, int height)
    {
        if (disposed_ || quiesced_ || width <= 0 || height <= 0 || (width == DisplayWidth && height == DisplayHeight))
            return;
        bool fullscreen = UserSettings.IsAvailable && UserSettings.WindowMode != WindowMode.Windowed;
        Guard("ResizeDisplay", () => host_.ResizeDisplay(width, height, fullscreen));
        DisplayWidth = width;
        DisplayHeight = height;
        report_($"T6 client: display resized to {width}x{height}");
    }

    /// <param name="assets">The database's UI view; the startup zones must be loaded (and the font icons snapshot).</param>
    /// <param name="language">The install's zone language name (english, french, ...).</param>
    /// <param name="levelHost">The level travel the client hands a level to (Com_LoadLevelFastFiles).</param>
    /// <param name="clock">Sys_Milliseconds of a live host (real time); null keeps the frame clock (headless).</param>
    public T6Client(T6UiAssets assets, string language, int displayWidth, int displayHeight, Action<string> report,
        ILuiCodLevelHost levelHost, Func<int>? clock = null, T6ModeProfile? profile = null,
        Action<T6ProductMode, int>? requestFrontendMode = null, ILuiCodPlayersFiles? playersFiles = null, Action<T6Client>? trackConstruction = null)
    {
        assets_ = assets;
        database_ = assets.Database;
        report_ = report;
        language_ = T6Languages.Index(language);
        DisplayWidth = displayWidth;
        DisplayHeight = displayHeight;
        Sink = new LuiCanvasRenderSink(assets, report);
        if (database_.IsFrontEndLoaded)
            throw new InvalidOperationException("the front end boots before its zones are loaded (LoadMpFrontEnd runs here)");

        host_ = new LuiCodHost(assets_, Sink, language_, (uint)DisplayWidth, (uint)DisplayHeight, profile, playersFiles);
        errorSink_ = (message, text) =>
        {
            ++luiErrorCount_;
            ReportOnce("luierr:" + message + text, $"T6 LUI error: {message}: {text}");
        };
        try
        {
            trackConstruction?.Invoke(this);
            host_.RequestFrontendMode = requestFrontendMode;
            host_.Print = text => report_("T6 LUI: " + text.TrimEnd('\n'));
            host_.Clock = clock;
            host_.LevelHost = levelHost;
            host_.LoadedFraction = () => LoadedFraction;
            host_.Engine.ServerCommands = host_;
            host_.RemoteClientFactory = static h => T6ContentPlugin.RemoteClientDriverFactory?.Invoke(h);   // the `connect` command driver (game module, task C1; resolved on first use)
            host_.Engine.CbufExecuteBuffer = (localClientNum, controller, text) =>
                ReportOnce("cbuf:" + Describe(text), $"T6 client: Cbuf_ExecuteBuffer '{Describe(text)}'");
            host_.ExecBinding = (localClientNum, binding, key, value) =>
                ReportOnce($"bind:{binding}", $"T6 client: key {key} runs command binding {binding} (the bound commands are the cgame's)");
            host_.Engine.HostActions = new FerriteHostActions(report_);
            host_.Engine.OnHardwareSettingsApplied = () => ApplyHardwareSettingsToEngine(includeVideoMode: false);
            host_.Engine.OnVideoSettingsApplied = () => ApplyHardwareSettingsToEngine(includeVideoMode: true);
            host_.Engine.OnAudioSettingsApplied = ApplyAudioSettingsToEngine;
            Lui.Lui.ErrorSink = errorSink_;
            bool initialFullscreen = UserSettings.IsAvailable && UserSettings.WindowMode != WindowMode.Windowed;
            host_.Hardware = new T6SystemHardwareFacts(database_.InstallRoot, DisplayWidth, DisplayHeight, windowFullscreen: initialFullscreen);
            // The Steam client the Live code reads, from the engine's online identity (OnlineServices.Identity) and on-disk DLC detection (T6PlatformSteamUser.cs).
            var probedDlc = T6InstalledDlc.Probe(database_.InstallRoot);
            T6DlcSwitch.InstalledForUi = probedDlc;   // NOT RETAIL: the packs the DLC CONTENT screen lists (LuiCod/LuiCodDlcMenu.cs)
            var steamUser = new T6PlatformSteamUser(new T6CurrentIdentity(), probedDlc.Without(T6DlcSwitch.ResolveForRun()));   // the DLC switch (T6DlcSwitch): a disabled pack is neither owned nor installed
            host_.Engine.SteamUser = steamUser;
            host_.Engine.steamUserLoggedOn = steamUser.LoggedOn;
            // The online facade the Live / party code reads (IT6Online): the engine's services when it has them; a harness that installed its own (a fake hub) keeps it.
            if (T6Online.Current == null && T6Online.CreateForEngine() is { } engineOnline)
            {
                T6Online.Install(engineOnline);
                online_ = engineOnline;
                T6RetailWire.ConfigureFromEngine();   // the one retail gate: on only when Connections is routed to the retail platform (default off)
                T6RetailProfile.EnforceOnce(report_); // the Retail profile refuses to run without its platform (stays offline, no automatic fallback)
                T6RetailProfile.ReportDeprecatedProfile(report_);
            }
            // DB_LoadLoadFastfilesForNewContent loads only the packs this client owns (Content_IsIndexedContentPackEnabled).
            var packEngine = host_.Engine;
            contentPackEnabled_ = index => LuiCodContent.Content_IsIndexedContentPackEnabled(packEngine, index);
            database_.ContentPackEnabled = contentPackEnabled_;

            host_.StartupCommandLine = Environment.CommandLine;   // NOT RETAIL: the process's `+set` startup variables
            // NOT RETAIL (port decision): MainMenu always shows SYSTEM LINK (`developer 1` at boot; `+set developer 0` on the
            // command line, applied after it, restores retail). Remove this line to return to the retail menu by default.
            host_.SystemLinkAlways = true;
            // The boot is seconds of synchronous retail init on the engine's thread: the window keeps answering between its stages.
            host_.ComInit();
            SyncLoadedSettingsToEngine();
            T6WindowPump.Service();
            // NOT RETAIL (boot order): the first front end gets the zones the front end has after a match
            // (CompleteLocalMatchShutdown's Com_LoadCommonFastFile, with the owned packs' <pack>_load zones the level load
            // mounted, which stay resident): Com_LoadCommonFastFile, then DB_LoadLoadFastfilesForNewContent for every pack
            // Content_Init (in ComInit) found owned. The DLC maps' loadscreen_<map> and map-select images are in those
            // zones and their ipaks (ipak_read), so without this the first menu shows them as the default image.
            database_.LoadCommonFastFile();
            database_.LoadLoadFastfilesForNewContent();
            T6WindowPump.Service();
            host_.PrepareFrontEnd();
            T6WindowPump.Service();
            database_.LoadFrontEnd();
            T6WindowPump.Service();
            host_.Init(frontEnd: true);
            T6WindowPump.Service();
            if (!host_.IsRunning)
                throw new InvalidOperationException("LUI_CoD_Init(true) built no LUI state");
            // Com_Frame's front-end menu (t6mp 0088cdd5 / t6zm 0088b525): retail's first disconnected frame opens it, no
            // party yet, so UI_GetFrontendMenu (008a70b0 / t6zm 008a5580) answers -1 and UI_SetActiveMenu(1) opens MainMenu.
            // Run here so a boot failure fails the construction (the per-frame call below then finds the menu set).
            host_.ComFrameTail();
            // NOT RETAIL host CLI bridge, like startup dvars: Ferrite owns +map but
            // its console has no T6 DDL command. Apply only source settings commands
            // after MainMenu's defaults and before the first forwarded map command.
            if (host_.StartupCommandLine is { } startup)
            {
                foreach (string line in startup.Split(['+', '\n']))
                {
                    string text = line.TrimStart(' ', '\t');
                    int end = text.IndexOfAny([' ', '\t']);
                    string name = end < 0 ? text : text[..end];
                    if (name.Equals("gametype_setting", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("gts", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("set_gametype", StringComparison.OrdinalIgnoreCase))
                        AddConsoleCommand(text);
                }
            }
        }
        catch (Exception bootFailure)
        {
            try { Dispose(); }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Frontend construction and cleanup both failed; no new host may bind", bootFailure, cleanupFailure);
            }
            throw;
        }
    }

    // The process actions retail performs itself, on the Ferrite process: GetModuleFileNameA answers the running
    // executable (the Ferrite launcher, not t6mp.exe; Sys_GetExeNameForGame_desc derives its name from it as retail
    // does); the engine shutdown and ExitProcess are the Ferrite engine's quit; ShellExecuteA "open" is the shell's
    // open of the URL.
    sealed class FerriteHostActions(Action<string> report) : ILuiCodHostActions
    {
        bool quitRequested_;

        public byte[] GetModuleFileName() => Encoding.Latin1.GetBytes(Environment.ProcessPath ?? "");

        public void Shutdown() => Quit("Com_Quit_f engine shutdown");

        public void ShellExecuteOpen(byte[] url)
        {
            string text = Encoding.Latin1.GetString(url);
            report($"T6 client: ShellExecute open '{text}'");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(text) { UseShellExecute = true })?.Dispose();
        }

        public void ExitProcess(int code) => Quit($"ExitProcess({code})");

        void Quit(string what)
        {
            if (quitRequested_)
                return;
            quitRequested_ = true;
            report($"T6 client: {what}: quitting the Ferrite engine");
            Engine.Quit();
        }
    }

    static string Describe(byte[]? text) => text is null ? "(null)" : Encoding.Latin1.GetString(text).TrimEnd('\n', '\0');

    /// <summary>The first occurrence of a message is reported; a repeat is reported again at its 2nd, 4th, 8th ... occurrence with the count, so a trap that
    /// aborts every frame (a menu stuck on an untranscribed expression) is never a silent no-op after its first line.</summary>
    void ReportOnce(string key, string message)
    {
        if (reported_.Add(key))
        {
            report_(message);
            return;
        }
        repeatCounts_.TryGetValue(key, out int previous);   // 0 when only the first report happened
        int count = Math.Max(previous, 1) + 1;                // this call's occurrence number
        repeatCounts_[key] = count;
        if ((count & (count - 1)) == 0)
            report_($"{message} (repeated, occurrence {count})");
    }
    readonly Dictionary<string, int> repeatCounts_ = new(StringComparer.Ordinal);

    void SyncLoadedSettingsToEngine()
    {
        using (host_.Enter())
        {
            if (host_.Engine.PlayersFiles.Read(host_.ModeProfile.HardwareProfileFile) is not null)
                ApplyHardwareSettingsToEngine(includeVideoMode: true);
            if (host_.Engine.PlayersFiles.Read("user_common.cgp") is not null)
                ApplyAudioSettingsToEngine();
        }
    }

    void ApplyHardwareSettingsToEngine(bool includeVideoMode)
    {
        var dvars = host_.Dvars;
        if (UserSettings.IsAvailable)
        {
            if (includeVideoMode)
            {
                int fullscreen = dvars.Dvar_FindVar("r_fullscreen"u8) is { } fs ? Dvars.Dvar_GetInt(fs) : 0;
                WindowMode mode = fullscreen switch
                {
                    1 => WindowMode.Fullscreen,
                    2 => WindowMode.Borderless,
                    _ => WindowMode.Windowed,
                };
                UserSettings.SetWindowMode(mode);
                if (dvars.Dvar_FindVar("r_mode"u8) is { } modeDvar &&
                    LuiCodHost.TryParseResolution(Encoding.Latin1.GetString(Dvars.Dvar_DisplayableValue(modeDvar)), out int w, out int h))
                {
                    if (mode == WindowMode.Fullscreen)
                        UserSettings.SetFullscreenResolution(w, h);
                    else if (mode == WindowMode.Windowed)
                        UserSettings.SetWindowSize(w, h);
                }
                if (dvars.Dvar_FindVar("r_monitor"u8) is { } monitorDvar)
                    UserSettings.SetDisplayIndex(Math.Clamp(Dvars.Dvar_GetInt(monitorDvar), 0, UserSettings.MaxDisplayIndex));
            }
            if (dvars.Dvar_FindVar("r_vsync"u8) is { } vsyncDvar)
                UserSettings.SetVSync(Dvars.Dvar_GetBool(vsyncDvar));
            if (dvars.Dvar_FindVar("com_maxfps"u8) is { } maxFpsDvar)
            {
                int fps = Dvars.Dvar_GetInt(maxFpsDvar);
                UserSettings.SetFrameRateLimit(fps <= 0 ? 0 : Math.Clamp(fps, UserSettings.MinFrameRateLimit, UserSettings.MaxFrameRateLimit));
            }
            UserSettings.Save();
        }
        if (GraphicsSettings.IsAvailable)
        {
            if (dvars.Dvar_FindVar("r_aaSamples"u8) is { } aaDvar)
                GraphicsSettings.AntiAliasingMethod = Dvars.Dvar_GetInt(aaDvar) > 1 ? AntiAliasingMethod.Temporal : AntiAliasingMethod.None;
            if (dvars.Dvar_FindVar("r_texFilterAnisoMin"u8) is { } anisoDvar)
                GraphicsSettings.MaxAnisotropy = Math.Clamp(Dvars.Dvar_GetInt(anisoDvar), 1, 16);
            if (dvars.Dvar_FindVar("r_picmip"u8) is { } picmipDvar)
                GraphicsSettings.TextureMipBias = Math.Clamp(Dvars.Dvar_GetInt(picmipDvar), 0, 3);
            if (dvars.Dvar_FindVar("sm_sunQuality"u8) is { } sunQualityDvar)
            {
                int sunQuality = Math.Clamp(Dvars.Dvar_GetInt(sunQualityDvar), 0, 2);
                GraphicsSettings.SunShadowResolution = 1024 << sunQuality;
                GraphicsSettings.SunShadowQualityLevel = sunQuality;
            }
            if (dvars.Dvar_FindVar("sm_maxLights"u8) is { } maxLightsDvar)
                GraphicsSettings.LocalShadowMaxLights = Math.Clamp(Dvars.Dvar_GetInt(maxLightsDvar), 0, 4);
            if (dvars.Dvar_FindVar("r_ssao"u8) is { } ssaoDvar)
                GraphicsSettings.ScreenSpaceAo = Dvars.Dvar_GetBool(ssaoDvar) ? GraphicsToggle.On : GraphicsToggle.Off;
            GraphicsSettings.Apply();
            GraphicsSettings.Save();
        }
    }

    void ApplyAudioSettingsToEngine()
    {
        if (!UserSettings.IsAvailable)
            return;
        float master = host_.Engine.GamerProfile.GamerProfile_GetFloat(0x13, 0); // snd_menu_master
        if (float.IsFinite(master))
        {
            UserSettings.SetMasterVolume(Math.Clamp(master, 0f, 1f));
            UserSettings.Save();
        }
    }

    // A trap or error thrown out of the LUI stack by an untranscribed function: reported, the client continues.
    bool Guard(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception error) when (error is HksTrapException or HksThrow or HksMemoryException or InvalidOperationException
                                          or Lui.LuiComErrorException)
        {
            // Preserve the ownership failure's call path. A client frame can invoke
            // retained gameplay adapters; the actor callback gate must stay strict.
            string detail = error is InvalidOperationException ? error.ToString() : $"{error.GetType().Name}: {error.Message}";
            ReportOnce(what + ":" + error.Message, $"T6 client: {what} raised {detail}");
            return false;
        }
    }

    /// <summary>The key catchers MapKey's keypad rule reads (clientUIActives[0].keyCatchers).</summary>
    public uint KeyCatchers => host_.Engine.keyCatchers;

    /// <summary>The source LUI controller lock or UI catcher owns gameplay input.</summary>
    public bool GameplayInputOwned
    {
        get
        {
            using var scope = Enter();
            return host_.GameplayInputOwned;
        }
    }

    /// <summary>clientUIActives[0].connectionState: 0 on the front end, 4..9 while a level loads, 10 in game.</summary>
    public int ConnectionState => host_.ConnectionState;

    internal void ShutdownLocalMatch()
    {
        using var scope = Enter();
        host_.ShutdownLocalMatch();
    }

    /// <summary>
    /// Com_ShutdownInternal's statements after SV_Shutdown and Com_Shutdown's own (t6mp 0088d140 / 00623240, t6zm 0088b880 /
    /// 005b1440; LuiCodHost.CompleteLocalMatchShutdown), once the host retired its server and world: the level's zones go, the
    /// front end's come back and CL_StartHunkUsers starts the front end's LUI. The client keeps its memory (the party, the
    /// session and game modes, the game settings), so the next frame's Com_Frame front-end menu is the lobby the match was
    /// started from. The sink's material states go first: their zone memory is released.
    /// </summary>
    internal void CompleteLocalMatchShutdown()
    {
        if (disposed_) throw new ObjectDisposedException(nameof(T6Client));
        Sink.ForgetMaterials();
        host_.CompleteLocalMatchShutdown();
        LoadedFraction = 0;
        firstSnapshotPending_ = false;
    }

    /// <summary>The `map` command's server start request, once (LuiCodHost.TakeServerSpawnRequest).</summary>
    internal bool TakeServerSpawnRequest(out string map) => host_.TakeServerSpawnRequest(out map);

    /// <summary>The map of the level load in progress (UI_SetMap), empty when none.</summary>
    public string LoadingMap => host_.LoadingMapName;

    /// <summary>DB_GetLoadedFraction (t6mp 007057b0): the host's level-load progress in [0, 1].</summary>
    public float LoadedFraction { get; set; }

    /// <summary>The host's client engine state (cgame model, configstrings): what the transport's receiver binds to.</summary>
    internal LuiCodEngine ClientEngine => host_.Engine;

    /// <summary>The LUI host (the listen server's boot reads its dvars, engine state and gametype settings).</summary>
    internal LuiCodHost Host => host_;

    /// <summary>The client's UI view of the database (string tables for the server's environment).</summary>
    internal T6UiAssets Assets => assets_;

    /// <summary>Enters the host's thread scope (LuiCodEngine.Current): the listen server's game code runs inside it.</summary>
    internal LuiCodHost.Scope Enter() => host_.Enter();

    /// <summary>Where the client's reliable commands (the `cmd` console command, menu responses) go: the listen server.</summary>
    internal ILuiCodClientCommands? ClientCommands
    {
        get => host_.Engine.ClientCommands;
        set => host_.Engine.ClientCommands = value;
    }

    /// <summary>The client's dvar system (the retail dvars the server's setclient* commands set).</summary>
    internal Dvars ClientDvars => host_.Dvars;

    /// <summary>The host's game as the cgame's snapshot source in game (LuiCodCgame.cs); null: no snapshot arrives.</summary>
    public ILuiCodCgameSource? CgameSource
    {
        get => host_.CgameSource;
        set => host_.CgameSource = value;
    }

    /// <summary>One client frame at <paramref name="realTimeMs"/>: Com_Frame's task pump, command execution and Live /
    /// party frames (LuiCodHost.ComFrame), then the screen field's LUI into a fresh sink frame.</summary>
    public void Frame(int realTimeMs)
    {
        if (disposed_ || quiesced_) return;
        using var profile = Profiler.Scope(global::T6.Content.ContentProfileScopes.ViewportT6ClientFrame);
        using (Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiCaptureBegin))
            Sink.BeginFrame(DisplayWidth, DisplayHeight);
        T6Online.Pump();   // the online completions and events run inside the frame, on this thread
        host_.RemoteClientFrame(realTimeMs);   // CL_ReadPackets of a connection that has no cgame session yet (handshake, level load)
        int errorsBeforeFrame = luiErrorCount_;
        bool successful;
        using (Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiClientComFrame))
            successful = Guard("Com_Frame", () => host_.ComFrame(realTimeMs));
        using (Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiClientFirstSnapshot))
            TryFirstSnapshot();
        using (Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiClientScreenField))
            successful &= Guard("SCR_DrawScreenField", () => host_.DrawScreenField(realTimeMs));
        // Com_Frame's front-end menu (t6mp 0088cdd5 / t6zm 0088b525): disconnected, the once-per-LUI-state menu of the session
        // (after a match: the lobby, LuiCodHost.FrontEndReturn.cs).
        successful &= Guard("Com_Frame front-end menu", host_.ComFrameTail);
        // The render thread's frame (RB_CallExecuteRenderCommands): the UI3D windows, then the main view.
        using (Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiCaptureExecute))
            successful &= Guard("RB_CallExecuteRenderCommands", Sink.ExecuteFrame);
        // Readiness authenticates this fresh bundle's first MainMenu frame. Later
        // authored navigation replaces MainMenu with map/options/lobby menus.
        if (!HasSuccessfulFrontendFrame && successful && errorsBeforeFrame == luiErrorCount_ &&
            ConnectionState == 0 && Sink.Draws.Count > 0)
        {
            using var scope = Enter();
            HasSuccessfulFrontendFrame = host_.ValidateFrontendIdentity();
        }
        foreach (var (_, text) in host_.CommandBuffer)
            ReportOnce("cmd:" + Describe(text), $"T6 client: Cbuf_AddText '{Describe(text)}'");
        host_.CommandBuffer.Clear();
        if (ResidencyTraceEnabled) TraceResidencyIfChanged();
    }

    /// <summary>DIAGNOSTIC (not retail): current engine streaming residency books from <see cref="HeavyStreaming.Residency"/>.</summary>
    internal static StreamingResidencyStats ReadResidency() => HeavyStreaming.Residency;

    /// <summary>DIAGNOSTIC (not retail): one-line summary of <paramref name="stats"/>, or null when residency is unavailable.</summary>
    internal static string? FormatResidencySummary(in StreamingResidencyStats stats)
    {
        if (!stats.Available) return null;
        const double MiB = 1024.0 * 1024.0;
        string lost = stats.Lost ? ", DEVICE_LOST" : "";
        return FormattableString.Invariant(
            $"T6 residency: footprint={stats.TotalFootprintBytes / MiB:F1}/{stats.TotalBudgetBytes / MiB:F1} MiB (peak={stats.PeakFootprintBytes / MiB:F1}, headroom={stats.MeasuredHeadroomBytes / MiB:F1}, unaccounted={stats.UnaccountedBytes / MiB:F1}), tex={stats.TextureResidentBytes / MiB:F1}/{stats.TextureWantedBytes / MiB:F1} MiB ({stats.TextureQualityPermille / 10.0:F1}%, pub={stats.TexturePublishes}, fallback={stats.TextureFallbackBinds}), geo={stats.GeometryResidentBytes / MiB:F1}/{stats.GeometryWantedBytes / MiB:F1} MiB ({stats.GeometryQualityPermille / 10.0:F1}%), pressure={stats.PressureEvents}, evicts={stats.EvictRequests}{lost}");
    }

    void TraceResidencyIfChanged()
    {
        StreamingResidencyStats stats = HeavyStreaming.Residency;
        if (!stats.Available) return;
        bool changed = !residencySeen_ ||
            stats.PressureEvents != lastPressureEvents_ ||
            stats.EvictRequests != lastEvictRequests_ ||
            stats.TextureFallbackBinds != lastTextureFallbackBinds_ ||
            stats.Lost != lastDeviceLost_;
        if (!changed) return;
        residencySeen_ = true;
        lastPressureEvents_ = stats.PressureEvents;
        lastEvictRequests_ = stats.EvictRequests;
        lastTextureFallbackBinds_ = stats.TextureFallbackBinds;
        lastDeviceLost_ = stats.Lost;
        if (FormatResidencySummary(in stats) is { } line)
            report_(line);
    }

    /// <summary>NOT RETAIL: one frame of a scripted player (T6_UI_SCRIPT), before the frame's Com_Frame; its key and mouse
    /// events enter through the same host entry points as the viewport's.</summary>
    internal void RunScriptedSession(LuiCodScriptedSession session, int realTimeMs) =>
        Guard("UI script", () => session.Tick(host_, realTimeMs));

    /// <summary>Cbuf_AddText(0, text): a console line for the next frame's command execution (the host's console).</summary>
    public void AddConsoleCommand(string line)
    {
        using (host_.Enter())
            host_.Engine.Cmd.Cbuf_AddText(0, Encoding.Latin1.GetBytes(line + "\n"));
    }

    /// <summary>The host's world is live (its load completed). CL_FirstSnapshot (the loading screen closes) follows on
    /// the first client frame the host's game has a snapshot (retail parses the first snapshot before it; until then
    /// the client stays CA_PRIMED).</summary>
    public void FirstSnapshot()
    {
        LoadedFraction = 1.0f;
        firstSnapshotPending_ = true;
        TryFirstSnapshot();
    }

    bool firstSnapshotPending_;

    void TryFirstSnapshot()
    {
        if (!firstSnapshotPending_ || (host_.CgameSource != null && !host_.CgameSource.HasSnapshot))
            return;
        if (Guard("CL_FirstSnapshot", host_.FirstSnapshot))
            firstSnapshotPending_ = false;
    }

    /// <summary>The key event; true when LUI consumed it (CL_KeyEvent's result).</summary>
    public bool Key(int keynum, bool down)
    {
        if (disposed_ || quiesced_) return false;
        bool consumed = false;
        Guard($"key {keynum:x2}", () => consumed = host_.KeyEvent(keynum, down));
        return consumed;
    }

    public void Char(int character) => Guard("char", () => host_.CharEvent(character));
    public void MouseMove(int x, int y, int dx, int dy) => Guard("mouse move", () => host_.MouseMove(x, y, dx, dy));
    public void MouseButton(int button, bool down) => Guard($"mouse button {button}", () => host_.MouseButton(button, down));
    public void Wheel(int delta) => Guard("wheel", () => host_.Wheel(delta));

    /// <summary>CL_CmdButtons + the key-table state CL_CreateCmd reads (LuiCodHost.Kbuttons.cs): the next usercmd's two
    /// button words, kb 9, the toggle-ADS flag and the weapon-selection requests the bindings raised (the press latches and
    /// the requests clear, so call it once per command).</summary>
    internal ClientCommandInput TakeCommandInput() => host_.TakeCommandInput(0);

    internal ILuiCodClientViewAngles? ClientViewAngles
    {
        get => host_.ClientViewAngles;
        set => host_.ClientViewAngles = value;
    }

    internal void ProcessSpectatorCommand(ref uint buttons0) => host_.ProcessSpectatorCommand(0, ref buttons0);
    internal int LocationSelectionInputState => host_.LocationSelectionInputState;
    internal int TakeLocationSelectionInput() => host_.TakeLocationSelectionInput();

    /// <summary>A new client session: key state and the input-owned clients_t fields reset (LuiCodHost.ResetClientInput).</summary>
    internal void ResetClientInput() => host_.ResetClientInput();


    internal void Quiesce()
    {
        if (disposed_ || quiesced_) return;
        host_.Quiesce();
        quiesced_ = true;
    }

    internal void ResumeInput() => quiesced_ = false;
    internal void ShowFrontendMessage(string message) => host_.ShowFrontendMessage(message);

    /// <summary>Closes LUI and releases only seams still owned by this client.</summary>
    public void Dispose()
    {
        if (disposed_) return;
        T6Online.Uninstall(online_);
        host_.ClientViewAngles = null;
        host_.Dispose();
        if (ReferenceEquals(Lui.Lui.ErrorSink, errorSink_)) Lui.Lui.ErrorSink = null;
        if (contentPackEnabled_ != null && ReferenceEquals(database_.ContentPackEnabled, contentPackEnabled_))
            database_.ContentPackEnabled = null;
        Sink.ForgetMaterials();
        disposed_ = true;
    }
}
