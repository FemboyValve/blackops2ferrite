using System.Numerics;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Content;

// The retail client UI (LUI: the front end, the loading screen, the in-game HUD) on the Ferrite game viewport. The
// plugin registers a viewport client in Start when the project opts in; the client boots on its first paint (the
// engine client exists then) into the plugin's one XAssetDatabase, the retail way: a fresh database gets the startup
// zones (LoadMpStartupZones), then T6Client loads the front-end zones (LoadMpFrontEnd) and CL_InitUI's LUI state.
//
// Level loads. The retail `map` / `devmap` command (from the menus' Engine.Exec, or forwarded from an engine travel,
// below) runs the client's level-load transition on the main thread: the front end unloads (Com_UnloadFrontEnd) and
// the in-game LUI shows the retail loading screen; at Com_LoadLevelFastFiles the client hands the level to the engine
// (ILuiCodLevelHost.LoadLevel: Engine.OpenLevel, unless the engine is already travelling there). The world capture
// on the engine's loading thread defers until that hand-over (it answers Deferred and the engine asks again, see
// "Threads and locks"), then loads only the level's zones (XAssetDatabase.LoadLevelFastFiles) while the client keeps
// painting. The engine's
// travel events (MapTravelEvents) drive the rest: PreLoadMap of a travel the client did not start forwards the
// retail `map <level>` to it (the Ferrite console's `map` is the retail console's), LoadMapProgress is
// DB_GetLoadedFraction, PostLoadMapWithWorld is CL_FirstSnapshot (the loading screen closes, the HUD stays up over
// the world and gameplay gets the input the LUI does not take).
//
// Threads and locks. The client (its LUI host) is guarded by clientGate_ and runs on the main thread (viewport and
// delegate callbacks), which holds it for a whole client frame (the `map` transition's stats wait holds it for
// seconds). The level hand-over state the provider calls read (the client phase, the prepared level, a database
// released to the client's retirement) is guarded by handOverGate_, which is only ever held to read or write those
// fields, so a provider call never waits for a client frame. The provider calls hold gate_. Lock order: gate_, then
// clientGate_, then handOverGate_; after its boot the client never takes gate_, and a provider call never takes
// clientGate_ off the main thread. The database and the image source synchronise their own shared state
// (XAssetDatabase's db_hashCritSect, the image source's pack table).
// A provider call never waits for the main thread: the engine and the managed host serialize the calls into this
// plugin, so a capture blocked on the main thread would deadlock the first time the main thread calls the provider
// (or the engine shuts the load down). A capture off the main thread that needs the main thread first answers
// Deferred (kRuntimeExternalContentDeferredV1) before it changes anything, and the engine's loading thread asks
// again after a yield with every lock released (UE's async loader returning PendingImports for a package that is not
// ready): the world capture until the client's hand-over (ClientHandOverPending), and any capture that has to load
// a level the client did not prepare until the main thread's next callback has disposed the client (RetireFrontEnd
// requests the retirement, DisposeClient completes it). A database released off the main thread while the client
// still reads it (a failed load) is disposed by that same retirement, after the client.
//
// Opt-in: the host's selected project snapshot has an empty DefaultMap
// and either no Gameplay.GameInstanceClass or a live client-asset registration
// explicitly opting into this viewport. Any other configuration keeps the
// provider-only behaviour.
public sealed partial class T6ContentPlugin
{
    enum ClientPhase
    {
        /// <summary>No client (the project does not opt in, or the plugin stopped).</summary>
        Off,
        /// <summary>The viewport client is registered; the client boots on its first paint.</summary>
        Registered,
        /// <summary>The client runs.</summary>
        Running,
        /// <summary>Retirement requested: the main thread disposes the client at its next callback.</summary>
        Retiring,
        /// <summary>The client is gone; nothing of it reads the database.</summary>
        Retired,
    }

    readonly object clientGate_ = new();
    readonly object handOverGate_ = new();
    ClientPhase clientPhase_;           // under handOverGate_ (Phase)
    FrontEndClient? frontEndClient_;
    T6Client? client_;
    T6UiAssets? clientAssets_;
    int mainThreadId_;
    double reportedClockStep_;                  // NOT RETAIL: the profile frame clock step last reported
    bool delegatesSubscribed_;
    // A database ReleaseDatabase let go of off the main thread while the client still read it (under handOverGate_):
    // disposed by DisposeClient, after the client.
    XAssetDatabase? releasedDatabase_;
    T6ImageSource? releasedImages_;

    // The level hand-over (main thread, under clientGate_): the level the client prepared at Com_LoadLevelFastFiles
    // (written under handOverGate_ as well: the provider calls read it), the level the engine is travelling to
    // (PreLoadMap), and the level forwarded to the client as a retail `map` command.
    string? preparedLevel_;
    // The request Com_LoadLevelFastFiles admitted for preparedLevel_ (written with it under handOverGate_): a Zombies
    // level's zones are composed from its overlay group and start location (t6zm 0052c040), not from the map alone.
    LuiCodLevelRequest? preparedRequest_;
    string? engineTravelLevel_;
    string? forwardedLevel_;

    // NOT RETAIL: the scripted player of an unattended run (T6_UI_SCRIPT, LuiCodScriptedSession). It belongs to the process, not
    // to a client: the client is rebuilt when a match ends and the script goes on in the new front end.
    LuiCodScriptedSession? uiScript_;
    static bool uiScriptLoaded_;

    /// <summary>NOT RETAIL: the process's scripted player (T6_UI_SCRIPT), for the game's gameplay input and pose hooks.</summary>
    internal static LuiCodScriptedSession? CurrentUiScript => current_?.uiScript_;

    static LuiCodScriptedSession? LoadUiScript()
    {
        uiScriptLoaded_ = true;
        return LuiCodScriptedSession.FromEnvironment(ReportFrontEnd);
    }

    /// <summary>Why the client is or is not active (diagnostics).</summary>
    internal string FrontEndDiagnostic { get; private set; } = "";

    void ResumeDeferredFrontEnd()
    {
        lock (gate_)
        {
            if (IsStaticInspection || !started_ || frontEndStartContext_ is not { } context)
                return;
            if (!OnMainThread)
                throw new InvalidOperationException("Client front-end admission must run on the provider's startup thread.");
            // A late registration must never reset an active or retired session.
            if (Phase != ClientPhase.Off || frontEndClient_ != null)
                return;
            StartFrontEnd(context);
            ReportFrontEnd($"T6Content: {InstallDiagnostic}; {FrontEndDiagnostic}");
        }
    }

    // Start's hook: registers the viewport client when the project opts in.
    void StartFrontEnd(GamePluginContext context)
    {
        mainThreadId_ = Environment.CurrentManagedThreadId;
        lock (clientGate_)
        {
            lock (handOverGate_)
            {
                clientPhase_ = ClientPhase.Off;
                preparedLevel_ = null;
                preparedRequest_ = null;
            }
            frontEndClient_ = null;
            sessionExit_.Reset();
            activeServerOwner_ = null;
            activeServerClient_ = null;
            activeServerGeneration_ = sessionWorldGeneration_ = 0;
            engineTravelLevel_ = forwardedLevel_ = null;
        }
        if (InstallRoot is null)
        {
            FrontEndDiagnostic = "no install is mounted";
            return;
        }
        ExternalContentRoot? root = context.Roots?.FirstOrDefault(r => r?.PathId == GamePathId);
        string? optOut = root is null ? "no GAME root" : FrontEndOptOut(context, HasClientAssetFrontEndRegistration);
        if (optOut is not null)
        {
            FrontEndDiagnostic = "front end off: " + optOut;
            return;
        }
        FrontEndDiagnostic = "front end registered";
        // The product comes from the launch (--product=multiplayer|zombies); with none the chooser screen runs first and the choice
        // starts the game again with the argument, so this process never holds more than one product (one Steam app id).
        chooser_ = null;
        chooserChoice_ = T6ProductChooser.Choice.None;
        // The Retail online profile (the default) refuses to run when the retail platform does not come up (the installed game does not
        // validate, the platform is missing): say so; the run stays offline and never switches to the deprecated Ferrite profile by itself.
        T6RetailProfile.EnforceOnce(ReportFrontEnd);
        T6RetailProfile.ReportDeprecatedProfile(ReportFrontEnd);   // DEPRECATED Ferrite-to-Ferrite profile: one warning line
        if (T6ProductChoice.FromArguments(context.CommandLine) is { } launchProduct)
            frontendProfile_ = T6ModeProfile.For(launchProduct);
        else if (T6ProductChoice.ChooserWanted(context.CommandLine))
        {
            chooser_ = new T6ProductChooser(Environment.GetEnvironmentVariable("T6_PRODUCT_CHOOSER_LEGACY") == "1");   // the deprecated Ferrite row is hidden unless asked for
            FrontEndDiagnostic = "front end registered (product chooser)";
        }
        lock (clientGate_)
        {
            frontEndClient_ = new FrontEndClient(this);
            Phase = ClientPhase.Registered;
        }
        if (!delegatesSubscribed_)
        {
            MapTravelEvents.PreLoadMap += OnPreLoadMap;
            MapTravelEvents.LoadMapProgress += OnLoadMapProgress;
            MapTravelEvents.PostLoadMap += OnPostLoadMapWithWorld;
            MapTravelEvents.LoadMapFailed += OnLoadMapFailed;
            delegatesSubscribed_ = true;
        }
        Engine.Viewport.SetClient(frontEndClient_);
    }

    // Null when the project opts in, else the reason it does not.
    internal static string? FrontEndOptOut(GamePluginContext context, bool hasClientAssetRegistration)
    {
        // The active gameplay instance explicitly owns the client front end.
        // A sibling inspection descriptor must not disable that registration.
        if (HasClientAssetFrontEndRegistration)
            return null;
        try
        {
            var project = context.SelectedProject;
            if (project is null)
                return "the host supplied no selected project";
            if (string.IsNullOrWhiteSpace(project.DescriptorPath) ||
                string.IsNullOrWhiteSpace(project.ProjectRoot) ||
                !Path.IsPathFullyQualified(project.DescriptorPath) ||
                !Path.IsPathFullyQualified(project.ProjectRoot))
                return "the selected project identity is invalid";
            string descriptorRoot = Path.GetDirectoryName(Path.GetFullPath(project.DescriptorPath))!;
            string declaredRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.ProjectRoot));
            if (!string.Equals(descriptorRoot, declaredRoot,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return "the selected project root does not match its descriptor";
            if (!string.IsNullOrEmpty(project.DefaultMap))
                return $"DefaultMap is '{project.DefaultMap}'";
            if (!string.IsNullOrEmpty(project.GameInstanceClass) && !hasClientAssetRegistration)
                return $"Gameplay.GameInstanceClass is '{project.GameInstanceClass}'";
            return null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"the selected project identity is invalid: {Describe(error)}";
        }
    }

    // A level name as the provider keys maps ("mp_x"; the legacy "maps/mp_x" spelling and case folded).
    static string LevelKey(string level)
    {
        string name = CanonicalIdentity(level);
        return name.StartsWith("maps/", StringComparison.Ordinal) ? name["maps/".Length..] : name;
    }

    bool OnMainThread => Environment.CurrentManagedThreadId == mainThreadId_;

    // Returns true while the viewport must wait instead of framing the retired LUI.
    bool ProcessSessionExit(LuiCanvasPainter painter)
    {
        // The common frame has no exit pending. Asking before taking gate_ keeps the viewport from queueing behind a provider call: the
        // world capture holds gate_ for seconds (the zone load), and a paint that waited for it froze the window for the whole load.
        // An exit requested after this read is processed by the next paint (Request runs on this thread, so it cannot race the read).
        if (sessionExit_.Owner is null) return false;
        lock (gate_)
        lock (clientGate_)
        {
            if (sessionExit_.Owner is null) return false;
            if (!ReferenceEquals(sessionExit_.Owner, activeServerOwner_) || !ReferenceEquals(activeServerClient_, client_))
                throw new InvalidOperationException("The exiting server no longer owns the live client.");
            if (!sessionExit_.DisconnectSubmitted)
            {
                if (activeServerGeneration_ != 0 && activeServerGeneration_ != Engine.WorldGeneration)
                {
                    sessionExit_.Reset();
                    ReportFrontEnd("T6 client: discarded exit request from a displaced world");
                    return false;
                }
                client_!.ShutdownLocalMatch();
                // Never invoke engine services in actor callbacks; this is an admitted viewport frame.
                sessionExit_.SubmitDisconnect(Engine.WorldGeneration);
                ReportFrontEnd("T6 client: match shutdown requested: " + sessionExit_.Reason);
                Engine.Disconnect();
                return true;
            }
            if (!sessionExit_.CanRestart(Engine.HasWorld, Engine.WorldGeneration)) return true;
            // WorldObject OnStop has released gameplay/model owners, and the native viewport admission has drained world/render
            // retirement: SV_Shutdown is done. The rest of Com_ShutdownInternal and Com_Shutdown (t6mp 0088d140 / 00623240,
            // t6zm 0088b880 / 005b1440) run on the SAME client, as retail's one process does: the level's zones go from the
            // one database, the front end's come back and the front end's LUI starts. The client's memory (the party,
            // the session and game modes, the game settings) survives, so the next frame's Com_Frame front-end menu
            // (UI_GetFrontendMenu 008a70b0 / t6zm 008a5580) is the lobby the match started from (system link:
            // uiMenuCommand 0x14, "PrivateLocalGameLobby", in both products), not a rebooted MainMenu.
            // UI textures retire before the zones they were made from.
            painter.Dispose();
            ReleaseLevelContent();
            engineTravelLevel_ = forwardedLevel_ = null;
            lock (handOverGate_)
            {
                preparedLevel_ = null;
                preparedRequest_ = null;
            }
            sessionExit_.Reset();
            activeServerOwner_ = null;
            activeServerClient_ = null;
            activeServerGeneration_ = sessionWorldGeneration_ = 0;
            if (!ReferenceEquals(clientAssets_?.Database, database_))
                throw new InvalidOperationException("The match's client does not read the plugin's database.");
            client_!.CompleteLocalMatchShutdown();
            PublishSourceOwnerChange();
            FrontEndDiagnostic = "match ended; back on the front end";
            ReportFrontEnd("T6 client: world and server retired; the client returned to the front end");
            return false;
        }
    }

    ClientPhase Phase
    {
        get { lock (handOverGate_) return clientPhase_; }
        set { lock (handOverGate_) clientPhase_ = value; PublishSourceOwnerChange(); }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Retirement (the level load's Com_Client_UnloadFrontEnd when the client did not run the transition, a failure,
    // Stop). Called under gate_. True once no client reads the database: on the main thread the client is disposed
    // here; on another thread a running client is only asked to retire (the main thread disposes it at its next
    // callback) and the caller defers what needs the database (never waits: see "Threads and locks").
    // ---------------------------------------------------------------------------------------------------------------
    bool RetireFrontEnd()
    {
        if (!OnMainThread)
            return RequestRetirement();
        lock (clientGate_)
        {
            if (!RequestRetirement())
                DisposeClient();
            return true;
        }
    }

    // True when no client is left to retire; otherwise the client is marked Retiring (disposed on the main thread).
    bool RequestRetirement()
    {
        lock (handOverGate_)
        {
            switch (clientPhase_)
            {
                case ClientPhase.Off:
                case ClientPhase.Retired:
                    return true;
                case ClientPhase.Registered:
                    clientPhase_ = ClientPhase.Retired;
                    return true;
            }
            clientPhase_ = ClientPhase.Retiring;
            return false;
        }
    }

    // Under clientGate_: the LUI state lets go of the database (the viewport client unregisters itself at its next
    // paint: engine textures are only usable there), then a database released while the client still read it goes.
    void DisposeClient()
    {
        client_?.Dispose();
        if (client_ is not null)
            ApplicationModeOwner?.RetireFrontendGeneration(frontendGeneration_);
        client_ = null;
        clientAssets_ = null;
        forwardedLevel_ = null;
        XAssetDatabase? database;
        T6ImageSource? images;
        lock (handOverGate_)
        {
            preparedLevel_ = null;
            preparedRequest_ = null;
            clientPhase_ = ClientPhase.Retired;
            database = releasedDatabase_;
            images = releasedImages_;
        }
        DisposeClientDatabase(database);
        lock (handOverGate_) releasedDatabase_ = null;
        images?.Dispose();
        lock (handOverGate_) releasedImages_ = null;
        PublishSourceOwnerChange();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Whether a world capture of `map` off the main thread must defer for the client's hand-over (LoadZone, under
    // gate_): the client is registered (it boots on its first paint) or running and has not prepared this level yet
    // (its `map` transition ends at Com_LoadLevelFastFiles, LevelHost.LoadLevel). On the main thread a synchronous
    // load has no client frame to wait for: the client retires in LoadZone instead.
    // ---------------------------------------------------------------------------------------------------------------
    bool ClientHandOverPending(string map)
    {
        if (OnMainThread)
            return false;
        lock (handOverGate_)
            return (clientPhase_ == ClientPhase.Registered || clientPhase_ == ClientPhase.Running) && preparedLevel_ != map;
    }

    // Whether the client ran the level-load transition for this map (LoadZone, under gate_).
    bool ClientPreparedLevel(string map, out LuiCodLevelRequest? request)
    {
        lock (handOverGate_)
        {
            bool prepared = clientPhase_ == ClientPhase.Running && preparedLevel_ == map;
            request = prepared ? preparedRequest_ : null;
            return prepared;
        }
    }

    static void ReportFrontEnd(string message)
    {
        try
        {
            if (Engine.IsAvailable)
            {
                Engine.Log(message);
                return;
            }
        }
        catch (InvalidOperationException)
        {
            // Not inside an engine callback: fall through to stderr.
        }
        Console.Error.WriteLine(message);
    }

    // Boots the client (main thread, first paint). False: nothing to paint (retired or failed; reported).
    bool EnsureClient(int width, int height)
    {
        switch (Phase)
        {
            case ClientPhase.Running:
                return true;
            case ClientPhase.Registered:
                break;
            default:
                return false;
        }
        lock (gate_)
        {
            lock (clientGate_)
            {
                ClientPhase phase = Phase;
                if (phase != ClientPhase.Registered)
                    return phase == ClientPhase.Running;
                if (!started_ || InstallRoot is null)
                    return false;
                if (database_ is not null)
                {
                    // A capture loaded a level before the first frame: the level owns the database (no front end).
                    Phase = ClientPhase.Retired;
                    ReportFrontEnd("T6 client: a level was loaded before the first frame; the front end is not started");
                    return false;
                }
                try
                {
                    BootFrontendBundle(width, height);
                    ReportFrontEnd($"T6 client: booted at {width}x{height}");
                    if (T6ProfileFrameClock.Process is not null)
                        ReportFrontEnd("profile fixture: fixed clock enabled, one engine frame step per viewport paint");
                    if (Environment.GetEnvironmentVariable("T6_PROFILE_COMBAT") == "1" &&
                        Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1")
                    {
                        // The combat benchmark's match must outlast the capture: no time or score limit, set before the map.
                        client_.AddConsoleCommand("gametype_setting timeLimit 0");
                        client_.AddConsoleCommand("gametype_setting scoreLimit 0");
                        ReportFrontEnd("profile fixture: queued combat gametype_setting timeLimit 0, scoreLimit 0");
                    }
                    if (engineTravelLevel_ is { } level)
                        ForwardEngineTravel(level);
                    else if (Environment.GetEnvironmentVariable("T6_PROFILE_AUTOJOIN") == "1")
                    {
                        // Profiling must start travel after client admission. An engine
                        // startup +map can capture the provider before the first paint,
                        // retiring this client and leaving a movement-only world.
                        client_.AddConsoleCommand("map mp_raid");
                        ReportFrontEnd("profile fixture: queued map mp_raid through the initialized client");
                    }
                    return true;
                }
                catch (Exception error)
                {
                    ReportFrontEnd($"T6 client: boot failed: {Describe(error)}\n{error.StackTrace}");
                    client_?.Dispose();
                    client_ = null;
                    Phase = ClientPhase.Retired;
                    ReleaseDatabase();
                    return false;
                }
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The engine's travel events (main thread).
    // ---------------------------------------------------------------------------------------------------------------

    // Under clientGate_, client running: an engine travel the client did not start reaches the client as the retail
    // console's `map <level>` (run by the next frame's command execution).
    void ForwardEngineTravel(string level)
    {
        string key = LevelKey(level);
        if (preparedLevel_ == key || forwardedLevel_ == key)
            return;
        forwardedLevel_ = key;
        client_!.AddConsoleCommand("map " + key);
    }

    void OnPreLoadMap(string level)
    {
        lock (clientGate_)
        {
            if (client_?.CgameSource is GameStateCgameSource source)
                source.ResetLocalPlayer();
            // The retail `map` command names the install's levels only. A travel to a level this provider does not
            // serve (a project's own native level, e.g. the editor's Play-In-Editor world) is not a retail level
            // load: the client keeps its front end, as retail does while no level is loaded. The level tables are
            // written only by Start and Stop (MountInstall / UnmountInstall), never during a travel delegate.
            if (MapName(level) is null)
            {
                ReportFrontEnd($"T6 client: '{level}' is not a level of the install; the front end stays up");
                return;
            }
            engineTravelLevel_ = level;
            if (Phase == ClientPhase.Running)
                ForwardEngineTravel(level);
        }
    }

    void OnLoadMapProgress(string level, float progress, string status)
    {
        lock (clientGate_)
        {
            if (client_ is { } client && preparedLevel_ == LevelKey(level))
                client.LoadedFraction = progress;
        }
    }

    void OnPostLoadMapWithWorld(string level)
    {
        lock (clientGate_)
        {
            sessionWorldGeneration_ = Engine.WorldGeneration;
            // Some actor hosts begin play before the post-load delegate. Bind its
            // first published generation here, without replacing a prior world's token.
            if (activeServerOwner_ is not null && activeServerGeneration_ == 0)
                activeServerGeneration_ = sessionWorldGeneration_;
            engineTravelLevel_ = null;
            if (client_ is { } client && preparedLevel_ == LevelKey(level))
            {
                if (client.CgameSource is GameStateCgameSource && database_ is { } db)
                {
                    float aspect = T6StandaloneMinimap.ResolveAspect(client.ClientDvars);
                    bool supported = T6StandaloneMinimap.TryCreate(db, LevelKey(level), aspect, out string north,
                        out string minimap, out string reason);
                    // Clear both on unsupported travel too, so a previous world's compass cannot leak through.
                    using (client.Enter())
                    {
                        client.ClientEngine.gameState.Modified(0x422, System.Text.Encoding.Latin1.GetBytes(north));
                        client.ClientEngine.gameState.Modified(0x423, System.Text.Encoding.Latin1.GetBytes(minimap));
                    }
                    ReportFrontEnd(supported ? $"T6 client: standalone minimap sourced from '{LevelKey(level)}' scripts and corners"
                        : $"T6 client: standalone minimap unavailable: {reason}");
                }
                if (client.ConnectionState is >= 4 and <= 9)
                    client.FirstSnapshot();
            }
        }
    }

    void OnLoadMapFailed(string level, string reason)
    {
        lock (clientGate_)
        {
            engineTravelLevel_ = null;
            if (client_ is null || preparedLevel_ != LevelKey(level))
                return;
            // Retail drops a failed level load to the front end with the error (Com_Error ERR_DROP: the client
            // disconnects, the front end comes back, com_errorMessage shows in the error popup). The return runs at
            // the next admitted viewport paint (ProcessLoadFailure), where the UI textures retire before the database,
            // as the match-end return does.
            loadFailure_ = $"{level}: {reason}";
            ReportFrontEnd($"T6 client: the level load of '{level}' failed ({reason}); returning to the front end");
        }
    }

    /// <summary>A failed level load's error, pending the return to the front end (OnLoadMapFailed), then the popup it shows
    /// once the rebooted front end has drawn a valid frame.</summary>
    string? loadFailure_, loadFailurePopup_;

    // The front-end return of a failed level load, on the main thread in an admitted paint: the client and its level
    // database retire (UI textures first), the caches go, and the client registers again so this paint boots the front end.
    bool ProcessLoadFailure(LuiCanvasPainter painter)
    {
        // No failure pending is the common frame: do not queue behind a provider call that holds gate_ (see ProcessSessionExit).
        if (Volatile.Read(ref loadFailure_) is null) return false;
        lock (gate_)
        lock (clientGate_)
        {
            if (loadFailure_ is not { } failure)
                return false;
            loadFailure_ = null;
            painter.Dispose();
            DisposeClient();
            ReleaseCaches();
            engineTravelLevel_ = forwardedLevel_ = null;
            Phase = ClientPhase.Registered;
            loadFailurePopup_ = failure;
            FrontEndDiagnostic = "level load failed; front end restarting";
            ReportFrontEnd("T6 client: level load failed; client retired, returning to front end");
            return true;
        }
    }

    // The error popup of a failed load once the rebooted front end runs (Com_SetErrorMessage + UI_OpenErrorPopup).
    void ShowLoadFailurePopup(T6Client client)
    {
        if (loadFailurePopup_ is not { } message || !client.HasSuccessfulFrontendFrame)
            return;
        loadFailurePopup_ = null;
        client.ShowFrontendMessage(message);
    }

    /// <summary>The client's level travel (ILuiCodLevelHost): Com_LoadLevelFastFiles hands the level to the engine.</summary>
    sealed class LevelHost(T6ContentPlugin plugin) : ILuiCodLevelHost
    {
        // Main thread, inside the client's frame (clientGate_ held).
        // The MP hand-over (t6mp 005b4790): the map alone composes the level.
        public void LoadLevel(string mapName)
        {
            if (plugin.frontendProfile_.IsZombies)
                throw new InvalidOperationException("A Zombies level travels only with its admitted level request (t6zm 0052c040).");
            Travel(mapName, null);
        }

        // The admitted request (t6zm 0052c040 for Zombies): its product must be the running frontend's.
        public void LoadLevel(LuiCodLevelRequest request)
        {
            if (request.Product != plugin.frontendProfile_.Mode)
                throw new InvalidOperationException($"A {request.Product} level request reached the {plugin.frontendProfile_.Mode} frontend.");
            if (request.Product == T6ProductMode.Zombies && string.IsNullOrEmpty(request.ZombiesGameModeGroup))
                throw new InvalidOperationException("A Zombies level request carries no ui_zm_gamemodegroup overlay group.");
            Travel(request.Map, request.Product == T6ProductMode.Zombies ? request : null);
        }

        void Travel(string mapName, LuiCodLevelRequest? request)
        {
            if (plugin.modeTransition_ is not null || T6ContentPlugin.ApplicationModeOwner?.Snapshot.TargetMode is not null)
                throw new InvalidOperationException("Level travel is unavailable during this frontend mode transition.");
            if (plugin.client_?.CgameSource is GameStateCgameSource source)
                source.ResetLocalPlayer();
            string key = LevelKey(mapName);
            lock (plugin.handOverGate_)
            {
                plugin.preparedLevel_ = key;
                plugin.preparedRequest_ = request;
            }
            plugin.PublishSourceOwnerChange();
            // The world capture that deferred for this hand-over can run now: wake the engine's loader here,
            // not at the end of this client frame (the rest of the frame is the client's own level load).
            Engine.SignalContentProgress();
            plugin.forwardedLevel_ = null;
            if (plugin.engineTravelLevel_ is { } travelling && LevelKey(travelling) == key)
                return;
            Engine.OpenLevel(key);
        }
    }

    // Keys still sampled by WalkingCharacter through Ferrite's IMC_Character input actions
    // (IA_Move, IA_Jump, IA_Crouch, IA_Prone, IA_Sprint). Every other key is owned solely by
    // BO2's CL_KeyEvent / keyBindings and must be consumed so Ferrite's legacy KeyBindingSystem
    // never runs fallback commands such as 'slot1', 'slot3', or 'cancelselect'.
    internal static bool IsCharacterActionKey(int hidUsage) => hidUsage is
        Keys.W or Keys.A or Keys.S or Keys.D or
        Keys.Space or Keys.C or
        Keys.LeftControl or Keys.RightControl or Keys.Z or
        Keys.LeftShift or Keys.RightShift;

    internal static bool ShouldConsumeEngineKey(int hidUsage, bool luiConsumed) =>
        luiConsumed || !IsCharacterActionKey(hidUsage);

    /// <summary>The viewport client: paints the client's LUI and feeds it the viewport's input.</summary>
    sealed class FrontEndClient(T6ContentPlugin plugin) : IViewportClient
    {
        readonly LuiCanvasPainter painter_ = new(ReportFrontEnd);
        readonly ActiveInputDevice activeInputDevice_ = new(ActiveInputDevice.Gamepad);
        PointerButtons buttons_;
        Vector2? pointer_;
        float wheelNotches_;
        readonly HashSet<int> heldKeys_ = [];
        readonly HashSet<int> suppressedKeys_ = [];
        PointerButtons suppressedButtons_;
        bool hasInputSourceObservation_;
        bool wasGamepadConnected_;
        bool wasShowingCursor_ = true;

        internal void ResetModeInput()
        {
            suppressedKeys_.UnionWith(heldKeys_);
            suppressedButtons_ |= buttons_;
            buttons_ = PointerButtons.None;
            pointer_ = null;
            wheelNotches_ = 0f;
        }

        bool InGame
        {
            get
            {
                lock (plugin.clientGate_)
                    return plugin.client_ is { ConnectionState: 10 };
            }
        }

        // The front end and the loading screen own the input (the retail cursor material is not drawn: the OS cursor
        // shows); in game the input the LUI does not take goes to gameplay, with the mouse captured for looking.
        public InputMode InputMode => InGame && !GameplayInputBlocked ? InputMode.GameAndUi : InputMode.UiOnly;
        public bool ShowCursor => !InGame || GameplayInputBlocked;
        public bool ConfineCursor => !ShowCursor || (UserSettings.IsAvailable && UserSettings.WindowMode == WindowMode.Fullscreen);

        public void OnPaint(Canvas canvas)
        {
            using var profile = Profiler.Scope(global::T6.Content.ContentProfileScopes.ViewportT6Paint);
            if (!Engine.Viewport.IsReady)
                return;
            if (T6ProfileFrameClock.Process is { } frameClock)
            {
                frameClock.AdvanceFrame();
                // The step is learned from the first engine frame update: say it then, and again only on a real change (> 1e-4
                // relative), never per paint. The bench summarizer reads the line (nothing parses the step value yet).
                double step = frameClock.StepSeconds, reported = plugin.reportedClockStep_;
                if (frameClock.StepLearned && (reported == 0 || Math.Abs(step - reported) > reported * 1e-4))
                {
                    plugin.reportedClockStep_ = step;
                    ReportFrontEnd($"profile fixture: fixed clock step {(step * 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} ms");
                }
            }
            plugin.mainThreadId_ = Environment.CurrentManagedThreadId;
            T6WindowPump.SetEngineThread(plugin.mainThreadId_);
            if (plugin.chooser_ is { } chooser)
            {
                plugin.PaintProductChooser(canvas, chooser);
                return;
            }
            // Engine::render admits this callback only after pending world transition
            // postwork has drained. Flags alone, outside that admission, are insufficient.
            if (plugin.ProcessSessionExit(painter_))
                return;
            plugin.ProcessLoadFailure(painter_);
            if (plugin.PumpFrontendMode(painter_, (int)canvas.Size.X, (int)canvas.Size.Y) ||
                (plugin.modeFailure_ is not null && !plugin.modeFailureSourceUsable_))
            {
                T6TransitionView.Paint(canvas, plugin.modeFailure_ is not null,
                    T6ContentPlugin.ApplicationModeOwner?.Snapshot.CanRetry == true);
                return;
            }
            lock (plugin.clientGate_)
            {
                if (plugin.Phase == ClientPhase.Retiring)
                    plugin.DisposeClient();
            }
            using (Profiler.Scope(global::T6.Content.ContentProfileScopes.ViewportT6EnsureClient))
            {
                if (!plugin.EnsureClient((int)canvas.Size.X, (int)canvas.Size.Y))
                {
                    Unregister();
                    return;
                }
            }
            lock (plugin.clientGate_)
            {
                if (plugin.client_ is not { } client)
                    return;
                try
                {
                int sourceMilliseconds = SysMilliseconds();
                using (Profiler.Scope(global::T6.Content.ContentProfileScopes.ViewportT6AssetPump))
                    if (plugin.database_ is { } database)
                        plugin.PumpClientAssetOwner(database, sourceMilliseconds);
                plugin.uiScript_ ??= uiScriptLoaded_ ? null : LoadUiScript();
                if (!plugin.ModeInputBlocked && plugin.uiScript_ is { Done: false } script)
                    client.RunScriptedSession(script, sourceMilliseconds);
                client.ResizeDisplay((int)canvas.Size.X, (int)canvas.Size.Y);
                PollGamepad(client);
                client.Frame(sourceMilliseconds);
                bool inGame = client.ConnectionState == 10;
                SyncWorldRendering(inGame);
                SyncCursor(inGame);
                // A forwarded engine travel the client did not take (the retail command refused the map): the client
                // retires so the engine's load goes on without it.
                if (plugin.forwardedLevel_ is { } forwarded && plugin.preparedLevel_ != forwarded)
                {
                    ReportFrontEnd($"T6 client: the retail `map {forwarded}` did not start a level load; the client retires");
                    plugin.DisposeClient();
                    return;
                }
                    painter_.Paint(canvas, plugin.clientAssets_!, client.Sink);
                    plugin.PublishFrontendFrame();
                    plugin.ShowLoadFailurePopup(client);
                    if (plugin.modeTransition_ is not null && !client.HasSuccessfulFrontendFrame)
                        throw new InvalidOperationException("The target frontend did not produce a valid menu frame.");
                }
                catch (Exception error) when (plugin.modeTransition_ is not null)
                {
                    // Canvas commands may already reference target textures. Retire
                    // at the next admitted callback, after this paint has drained.
                    plugin.deferredModeFailure_ = error;
                    T6TransitionView.Paint(canvas, plugin.modeFailure_ is not null,
                        T6ContentPlugin.ApplicationModeOwner?.Snapshot.CanRetry == true);
                    return;
                }
                if (plugin.modeFailure_ is not null)
                    T6TransitionView.Paint(canvas, true, false, sourceUsable: true);
            }
        }

        // SCR_DrawScreenField (t6mp 007ee870) draws the 3D scene only in CA_ACTIVE (10): every other state clears the
        // screen to black and draws only the LUI (the front end, the connect and loading screens). The engine world
        // that exists behind those screens (a level loading under the loading screen) is hidden by that black clear,
        // so it is not drawn either (the engine's world rendering switch). The switch belongs to the world: every
        // level starts drawn, so this re-applies it each client frame; no world, or one being published, takes no
        // change (false) and the next frame asks again.
        bool worldSwitchUnsupported_;
        void SyncWorldRendering(bool drawWorld)
        {
            if (worldSwitchUnsupported_) return;
            try
            {
                if (Engine.Viewport.IsWorldRenderingEnabled != drawWorld)
                    _ = Engine.Viewport.SetWorldRenderingEnabled(drawWorld);
            }
            catch (NotSupportedException)
            {
                worldSwitchUnsupported_ = true;   // an engine host without the switch: the black clear still hides the world
            }
        }

        void PollGamepad(T6Client client)
        {
            if (!Engine.IsAvailable)
                return;
            bool connected = Engine.Gamepads.TryGetState(0, out GamepadState pad) && pad.IsConnected;
            client.ClientEngine.gpadConnected0 = connected;
            if (connected)
            {
                wasGamepadConnected_ = true;
                client.Host.Stick(pad.LeftStick.X, pad.LeftStick.Y, pad.RightStick.X, pad.RightStick.Y);
                if (activeInputDevice_.ObserveGamepad(pad))
                    hasInputSourceObservation_ = true;
            }
            else if (wasGamepadConnected_)
            {
                wasGamepadConnected_ = false;
                client.Host.Stick(0f, 0f, 0f, 0f);
                hasInputSourceObservation_ = true;
                if (activeInputDevice_.Current == ActiveInputDevice.Gamepad)
                    activeInputDevice_.Set(ActiveInputDevice.KeyboardMouse);
            }
            if (hasInputSourceObservation_ && client.Host.IsRunning)
            {
                int targetSource = activeInputDevice_.Current == ActiveInputDevice.Gamepad ? 0 : 1;
                if (client.ClientEngine.clientGameStates[0].lastInput != targetSource || client.Host.HasPendingInputSourceChange)
                    client.Host.UpdateControllerInputSource(targetSource);
            }
        }

        void SyncCursor(bool inGame)
        {
            bool showingCursor = !inGame || GameplayInputBlocked;
            if (!wasShowingCursor_ && showingCursor && inGame && Engine.IsAvailable)
            {
                var size = Engine.Viewport.Size;
                if (size.X > 0f && size.Y > 0f)
                {
                    var center = size * 0.5f;
                    Mouse.SetPosition(center);
                    pointer_ = center;
                }
            }
            wasShowingCursor_ = showingCursor;
        }

        void Unregister()
        {
            // The client stops painting: the world it hid is the engine's to show again.
            SyncWorldRendering(true);
            painter_.Dispose();
            if (ReferenceEquals(Engine.Viewport.Client, this))
                Engine.Viewport.SetClient(null);
        }

        // Runs an input action against the live client under the client lock; its result is whether the LUI took it.
        bool Input(Func<T6Client, bool> action)
        {
            lock (plugin.clientGate_)
                return !plugin.ModeInputBlocked && plugin.client_ is { } client && action(client);
        }

        // Canvas pixels -> the LUI display pixels (the size LUI booted with).
        static (int X, int Y) ToDisplay(T6Client client, Vector2 position)
        {
            var size = Engine.Viewport.Size;
            float sx = size.X > 0 ? client.DisplayWidth / size.X : 1f, sy = size.Y > 0 ? client.DisplayHeight / size.Y : 1f;
            return ((int)(position.X * sx), (int)(position.Y * sy));
        }

        // Com_EventLoop's SE_KEY: MapKey'd key downs (autorepeat included, as WM_KEYDOWN repeats) and ups. Returns
        // true when LUI consumed the key or when the key belongs solely to BO2's CL_KeyEvent (preventing fallthrough
        // to Ferrite's legacy KeyBindingSystem while leaving IMC_Character movement/stance keys visible to Enhanced Input).
        public bool OnKey(in KeyEvent key)
        {
            var e = key;
            if (plugin.chooser_ is { } chooser)
            {
                var picked = chooser.OnKey(e);
                if (picked != T6ProductChooser.Choice.None) plugin.chooserChoice_ = picked;
                return true;
            }
            if (e.IsPressed) heldKeys_.Add(e.Key); else heldKeys_.Remove(e.Key);
            if (suppressedKeys_.Contains(e.Key))
            {
                if (!e.IsPressed) suppressedKeys_.Remove(e.Key);
                return true;
            }
            if (plugin.modeFailure_ is not null && e.IsPressed && !e.IsRepeat)
            {
                if (plugin.modeFailureSourceUsable_ && e.Key == Keys.Escape)
                { plugin.modeFailure_ = null; plugin.client_?.ResumeInput(); ResetModeInput(); }
                else if (!plugin.modeFailureSourceUsable_ && e.Key == Keys.Q) Engine.Quit();
                else if (!plugin.modeFailureSourceUsable_ && e.Key == Keys.R && T6ContentPlugin.ApplicationModeOwner?.RequestRetry() == true)
                { plugin.modeFailure_ = null; ResetModeInput(); }
                return true;
            }
            if (plugin.ModeInputBlocked)
            {
                if (e.IsPressed) suppressedKeys_.Add(e.Key);
                return true;
            }
            if (e.IsPressed && !e.IsRepeat)
            {
                activeInputDevice_.ObserveKey(e);
                hasInputSourceObservation_ = true;
            }
            return Input(client =>
            {
                int keynum = T6KeyMap.MapKey(e.Key, client.KeyCatchers);
                bool luiConsumed = keynum != 0 && client.Key(keynum, e.IsPressed);
                return ShouldConsumeEngineKey(e.Key, luiConsumed);
            });
        }

        // CL_MouseEvent (position + delta), then IN_MouseEvent's per-button key events (MOUSE1 200, MOUSE2 201).
        public bool OnPointer(in PointerEvent pointer)
        {
            var p = pointer;
            if (plugin.chooser_ is { } chooser)
            {
                var picked = chooser.OnPointer(p, Engine.Viewport.Size);
                if (picked != T6ProductChooser.Choice.None) plugin.chooserChoice_ = picked;
                return true;
            }
            suppressedButtons_ &= p.Buttons;
            if (plugin.ModeInputBlocked)
            { suppressedButtons_ |= p.Buttons; return true; }
            p = p with { Buttons = p.Buttons & ~suppressedButtons_ };
            activeInputDevice_.ObservePointer(p);
            hasInputSourceObservation_ = true;
            return Input(client =>
            {
                var (x, y) = ToDisplay(client, p.Position);
                var (px, py) = pointer_ is { } last ? ToDisplay(client, last) : (x, y);
                pointer_ = p.Position;
                client.MouseMove(x, y, x - px, y - py);
                var changed = buttons_ ^ p.Buttons;
                buttons_ = p.Buttons;
                if ((changed & PointerButtons.Primary) != 0)
                    client.MouseButton(0, (p.Buttons & PointerButtons.Primary) != 0);
                if ((changed & PointerButtons.Secondary) != 0)
                    client.MouseButton(1, (p.Buttons & PointerButtons.Secondary) != 0);
                return changed != PointerButtons.None || (client.KeyCatchers & 0x10) != 0;
            });
        }

        // WM_MOUSEWHEEL: one MWHEELUP / MWHEELDOWN press-release per notch.
        public bool OnWheel(in WheelEvent wheel)
        {
            float delta = wheel.Delta;
            // Fractions (touchpad, high-resolution wheel) add up to whole notches; a reversal starts over.
            if (delta * wheelNotches_ < 0f) wheelNotches_ = 0f;
            wheelNotches_ += delta;
            int notches = (int)wheelNotches_;
            wheelNotches_ -= notches;
            if (plugin.chooser_ is { } chooser)
            {
                if (notches != 0) chooser.Move(-notches);
                return true;
            }
            return Input(client =>
            {
                for (int i = 0; i < Math.Abs(notches); ++i)
                    client.Wheel(Math.Sign(notches));
                return delta != 0f || (client.KeyCatchers & 0x10) != 0;
            });
        }

        public void OnFocusChanged(bool focused)
        {
            if (focused) return;
            if (Engine.IsAvailable)
                Mouse.Confined = false;
            lock (plugin.clientGate_)
            {
                plugin.client_?.ResetClientInput();
                ResetModeInput();
                heldKeys_.Clear();
            }
        }
    }
}
