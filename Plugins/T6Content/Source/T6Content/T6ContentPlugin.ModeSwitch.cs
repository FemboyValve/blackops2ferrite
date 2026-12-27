using Ferrite.Managed;
using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    T6ModeProfile frontendProfile_ = T6ModeProfile.Multiplayer;
    readonly ILuiCodPlayersFiles frontendPreferences_ = CreatePlayersFiles();

    static ILuiCodPlayersFiles CreatePlayersFiles() =>
        UserData.IsAvailable ? new LuiCodDiskPlayersFiles(UserData.Combine("T6/players")) : new LuiCodMemoryPlayersFiles();
    long frontendGeneration_;
    long nextFrontendGeneration_;
    bool frontendPublished_;
    T6FrontendTransition? modeTransition_;
    string? modeFailure_;
    bool modeFailureSourceUsable_;
    bool recoveringMode_;
    string? targetLanguage_;
    string? sourceLanguage_;
    readonly HashSet<string> consumedModeFaults_ = [];
    Exception? deferredModeFailure_;
    bool engineBindingsCleared_;

    // The startup mode chooser (NOT RETAIL): set while the launch names no product; null once a product is chosen or named.
    T6ProductChooser? chooser_;
    T6ProductChooser.Choice chooserChoice_;
    int chooserFrames_;

    // Paints the chooser and applies a choice made since the last frame (input callbacks only record it). A product choice requests
    // a relaunch with --product=...; where the engine refuses it (Play In Editor) the product boots in this process instead.
    void PaintProductChooser(Canvas canvas, T6ProductChooser chooser)
    {
        ++chooserFrames_;
        if (chooserChoice_ == T6ProductChooser.Choice.None && chooserFrames_ > 2 &&
            Environment.GetEnvironmentVariable("T6_PRODUCT_CHOOSER_AUTOPICK") is { Length: > 0 } autopick)
        {
            // NOT RETAIL, automation: pick a row without input (multiplayer, zombies, quit, or ferrite-multiplayer / ferrite-zombies for the
            // DEPRECATED Ferrite profile, which skips the notice screen) so a flow can run the chooser headless.
            chooserChoice_ = autopick.Trim().ToLowerInvariant() switch
            {
                "quit" => T6ProductChooser.Choice.Quit,
                "ferrite-multiplayer" or "ferrite-mp" => T6ProductChooser.Choice.FerriteMultiplayer,
                "ferrite-zombies" or "ferrite-zm" => T6ProductChooser.Choice.FerriteZombies,
                var name when T6ProductChoice.Parse(name) == T6ProductMode.Zombies => T6ProductChooser.Choice.Zombies,
                var name when T6ProductChoice.Parse(name) == T6ProductMode.Multiplayer => T6ProductChooser.Choice.Multiplayer,
                _ => T6ProductChooser.Choice.None,
            };
        }
        var choice = chooserChoice_;
        chooserChoice_ = T6ProductChooser.Choice.None;
        if (choice == T6ProductChooser.Choice.Quit)
        {
            Engine.Quit();
            chooser.Relaunching = true;
        }
        else if (choice != T6ProductChooser.Choice.None && !chooser.Relaunching)
        {
            bool ferrite = choice is T6ProductChooser.Choice.FerriteMultiplayer or T6ProductChooser.Choice.FerriteZombies;
            var mode = choice is T6ProductChooser.Choice.Zombies or T6ProductChooser.Choice.FerriteZombies ? T6ProductMode.Zombies : T6ProductMode.Multiplayer;
            ReportFrontEnd($"T6 product chooser: {mode}" + (ferrite ? " (DEPRECATED Ferrite players profile)" : ""));
            if (T6ProductRelaunch.TryRequest(mode, ferrite, ReportFrontEnd)) chooser.Relaunching = true;
            else if (ferrite)
            {
                // A profile only exists in a new process: never fall back to an in-process start that would look like that mode.
                ReportFrontEnd("T6 product chooser: the Ferrite players profile (DEPRECATED) needs a relaunch, which is unavailable here; staying on the default profile");
                chooser.Back();
            }
            else
            {
                lock (gate_)
                lock (clientGate_)
                {
                    frontendProfile_ = T6ModeProfile.For(mode);
                    if (InstallRoot is { } root && LocalizationLanguage(root, frontendProfile_, out _) is { } language) Language = language;
                    chooser_ = null;
                }
                return;
            }
        }
        chooser.Paint(canvas);
    }

    bool ModeInputBlocked => modeTransition_ is not null || ApplicationModeOwner?.Snapshot.TargetMode is not null || modeFailure_ is not null || (!frontendPublished_ && client_?.ConnectionState == 0);

    void RequestFrontendMode(T6ProductMode mode, int controller, long sourceGeneration)
    {
        var owner = ApplicationModeOwner;
        if (owner is null) { modeFailure_ = "No application mode owner is registered."; modeFailureSourceUsable_ = true; return; }
        var result = owner.RequestFrontendMode(mode, controller, sourceGeneration);
        ReportFrontEnd($"T6 mode request: target={mode} sourceGeneration={sourceGeneration} disposition={result.Disposition} transition={result.TransitionId}");
        if (!result.Accepted) { modeFailure_ = result.Message; modeFailureSourceUsable_ = client_ is not null; }
    }

    void ModeFault(string stage)
    {
        // Bounded diagnostic fault injection never silently repeats during recovery.
        string[] faults = (Environment.GetEnvironmentVariable("T6_MODE_FAULT") ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (faults.Contains(stage, StringComparer.Ordinal) && consumedModeFaults_.Add(stage))
            throw new InvalidOperationException("Injected frontend failure: " + stage);
    }

    void LogModeStage(string stage)
    {
        if (modeTransition_ is { } ticket)
            ReportFrontEnd($"T6 mode transition: id={ticket.Id} source={ticket.SourceMode}/{ticket.SourceGeneration} target={ticket.TargetMode} stage={stage} elapsedMs={(DateTimeOffset.UtcNow - ticket.RequestedAt).TotalMilliseconds:F0} liveClient={(client_ is null ? 0 : 1)} liveDatabase={(database_ is null ? 0 : 1)} liveImages={(images_ is null ? 0 : 1)} bankOwners={clientAssetOwners.Count}");
    }

    // Called only by the engine-admitted viewport boundary, before command iteration and painting.
    bool PumpFrontendMode(LuiCanvasPainter painter, int width, int height)
    {
        // Idle (no transition running or pending, no deferred failure): TryBeginTransition would answer false, so the frame has nothing
        // to do and must not queue behind a provider call that holds gate_ (see ProcessSessionExit). Both fields are written on this thread.
        if (modeTransition_ is null && deferredModeFailure_ is null &&
            (ApplicationModeOwner is not { } idleOwner || idleOwner.Snapshot.TargetMode is null))
            return false;
        lock (gate_)
        lock (clientGate_)
        {
            var owner = ApplicationModeOwner;
            if (owner is null) return false;
            if (deferredModeFailure_ is { } deferred)
            {
                deferredModeFailure_ = null;
                HandleModeFailure(painter, deferred);
                return true;
            }
            if (modeTransition_ is null)
            {
                bool retry = client_ is null && owner.Snapshot.TargetMode.HasValue;
                var admission = new T6FrontendAdmission(
                    Ready: retry || (frontendPublished_ && Phase == ClientPhase.Running),
                    HasWorld: Engine.HasWorld,
                    HasActiveSession: activeServerOwner_ is not null || sessionExit_.Owner is not null || client_?.HasUnsafeFrontendSession == true,
                    HasPendingTravel: preparedLevel_ is not null || engineTravelLevel_ is not null || forwardedLevel_ is not null,
                    HasProviderMutation: releasedDatabase_ is not null || releasedImages_ is not null,
                    IsRetiring: Phase == ClientPhase.Retiring);
                bool hadPending = owner.Snapshot.TargetMode.HasValue;
                if (!owner.TryBeginTransition(admission, out modeTransition_))
                {
                    if (hadPending && owner.Snapshot.Error is { } rejected)
                    { modeFailure_ = rejected; modeFailureSourceUsable_ = client_ is not null; ReportFrontEnd("T6 mode admission: " + rejected); }
                    return false;
                }
                recoveringMode_ = false;
                sourceLanguage_ = Language;
                modeFailure_ = null;
                LogModeStage("validating");
                return true; // Paint the independent loading view before potentially expensive work.
            }

            var ticket = modeTransition_;
            try
            {
                switch (owner.Snapshot.State)
                {
                    case T6FrontendTransitionState.Validating:
                        var profile = T6ModeProfile.For(ticket.TargetMode);
                        targetLanguage_ = LocalizationLanguage(InstallRoot!, profile, out _) ??
                            throw new InvalidOperationException("The target localization is invalid.");
                        profile.ValidateInstallation(InstallRoot!, targetLanguage_);
                        ModeFault("preflight");
                        owner.AdvanceTransition(ticket.Id, T6FrontendTransitionState.Quiescing);
                        LogModeStage("quiescing");
                        return true;
                    case T6FrontendTransitionState.Quiescing:
                        client_?.Quiesce();
                        uiScript_?.ResetForFrontendSwitch();
                        frontEndClient_?.ResetModeInput();
                        owner.AdvanceTransition(ticket.Id, T6FrontendTransitionState.Retiring);
                        LogModeStage("retiring");
                        return true;
                    case T6FrontendTransitionState.Retiring:
                        ModeFault("retirement");
                        RetireModeBundle(painter);
                        owner.MarkSourceRetired(ticket.Id);
                        owner.AdvanceTransition(ticket.Id, T6FrontendTransitionState.Booting);
                        frontendProfile_ = T6ModeProfile.For(ticket.TargetMode);
                        Language = targetLanguage_!;
                        Phase = ClientPhase.Registered;
                        LogModeStage("booting");
                        return true;
                    case T6FrontendTransitionState.Booting:
                    case T6FrontendTransitionState.Recovering:
                        if (client_ is null)
                        {
                            ModeFault(recoveringMode_ ? "recovery" : "boot");
                            BootFrontendBundle(width, height);
                        }
                        return false; // First successful menu paint commits readiness below.
                    default:
                        throw new InvalidOperationException("Unexpected mode transition stage.");
                }
            }
            catch (Exception error)
            {
                HandleModeFailure(painter, error);
                return true;
            }
        }
    }

    void BootFrontendBundle(int width, int height)
    {
        // Each owner is tracked before the next operation may fail or bind global seams.
        frontendPublished_ = false;
        frontendGeneration_ = checked(++nextFrontendGeneration_);
        images_ = new T6ImageSource(InstallRoot!, Language, frontendProfile_);
        database_ = new XAssetDatabase(InstallRoot!, Language, frontendProfile_) { PackRegistry = images_ };
        var assetOwner = AttachClientAssetOwner(database_);
        if (modeTransition_ is not null) ModeFault("partial-database");
        database_.LoadStartupZones();
        clientAssets_ = new T6UiAssets(database_, images_);
        clientAssets_.InitFontIconHandles();
        long generation = frontendGeneration_;
        client_ = new T6Client(clientAssets_, Language, width, height, ReportFrontEnd,
            new LevelHost(this), SysMilliseconds, frontendProfile_,
            (mode, controller) => RequestFrontendMode(mode, controller, generation), frontendPreferences_,
            candidate =>
            {
                client_ = candidate;
                if (assetOwner is not null)
                {
                    candidate.ClientEngine.UIPlaySound = assetOwner.PlayUiSound;
                    candidate.ClientEngine.SndSetFrontendMusic = assetOwner.SetFrontendMusic;
                }
                if (modeTransition_ is not null) ModeFault("partial-client");
            });
        client_.CgameSource = new GameStateCgameSource
        { AwaitServerSnapshot = Environment.GetEnvironmentVariable("T6_LISTEN_SERVER") != "0" };
        // Clear Ferrite's legacy console keybinds (default + any persisted config.cfg such as slot1..4) once the
        // BO2 client owns key dispatch; IMC_Character Enhanced Input and the console toggle key are unaffected.
        if (!engineBindingsCleared_ && Engine.IsAvailable)
        {
            engineBindingsCleared_ = true;
            Engine.ExecuteCommand("unbindall");
        }
        Phase = ClientPhase.Running;
    }

    void RetireModeBundle(LuiCanvasPainter painter)
    {
        // A failure leaves remaining owners reachable and forbids binding a target.
        DisposeClient();
        if (Lui.Lui.Assets is not null || Lui.Lui.Engine is not null || Lui.Lui.RenderHost is not null)
            throw new InvalidOperationException("A frontend host still owns live seams; database retirement is blocked.");
        painter.Dispose();
        ReleaseCaches();
        frontendPublished_ = false;
        sourceOperationGeneration_ = checked(sourceOperationGeneration_ + 1);
        PublishSourceOwnerChange();
    }

    void HandleModeFailure(LuiCanvasPainter painter, Exception error)
    {
        var owner = ApplicationModeOwner!;
        var ticket = modeTransition_!;
        string failure = Describe(error);
        LogModeStage("failure: " + failure);
        if (owner.Snapshot.State == T6FrontendTransitionState.Validating && !ticket.IsRetry)
        {
            owner.FailTransition(ticket.Id, failure, cleanupSucceeded: true);
            modeTransition_ = null;
            modeFailure_ = failure;
            modeFailureSourceUsable_ = true;
            return;
        }
        bool cleaned = false;
        try { RetireModeBundle(painter); cleaned = true; }
        catch (Exception cleanup) { failure += "; cleanup: " + Describe(cleanup); }
        if (cleaned && owner.Snapshot.State == T6FrontendTransitionState.Quiescing)
            owner.AdvanceTransition(ticket.Id, T6FrontendTransitionState.Retiring);
        if (cleaned && owner.Snapshot.State == T6FrontendTransitionState.Retiring)
            owner.MarkSourceRetired(ticket.Id);
        // No source reconstruction is admitted until all source/target fences have passed.
        if (cleaned && !recoveringMode_ && !ticket.IsRetry && owner.BeginRecovery(ticket.Id, failure))
        {
            recoveringMode_ = true;
            frontendProfile_ = T6ModeProfile.For(ticket.SourceMode);
            Language = sourceLanguage_!;
            Phase = ClientPhase.Registered;
            LogModeStage("recovering");
            return;
        }
        owner.FailTransition(ticket.Id, failure, cleaned);
        modeFailure_ = failure;
        modeFailureSourceUsable_ = false;
        modeTransition_ = null;
    }

    void PublishFrontendFrame()
    {
        if (frontendPublished_ || client_?.HasSuccessfulFrontendFrame != true) return;
        var owner = ApplicationModeOwner;
        if (modeTransition_ is { } ticket)
        {
            owner?.CompleteTransition(ticket.Id, frontendProfile_.Mode, frontendGeneration_);
            LogModeStage(recoveringMode_ ? "recovered-ready" : "ready");
            modeTransition_ = null;
        }
        else owner?.PublishInitialFrontend(frontendProfile_.Mode, frontendGeneration_);
        frontendPublished_ = true;
        modeFailure_ = null;
    }
}
