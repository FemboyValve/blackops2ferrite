using System.Runtime.Loader;
using T6.Content;

internal static class ModeControllerCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("usage: mode-controller <BlackOps2CSharp.dll>");
            return 2;
        }
        // Exercise the actual application policy without adding a production
        // content-to-game dependency or mutating the active application's owner.
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
        var type = assembly.GetType("T6.Game.T6FrontendModeController", throwOnError: true)!;
        IT6ApplicationModeOwner New() => (IT6ApplicationModeOwner)Activator.CreateInstance(type)!;
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            ++checks;
        }
        void Reject(Action action, string message)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, message);
        }
        var safe = new T6FrontendAdmission(true, false, false, false, false, false);
        IT6ApplicationModeOwner Ready()
        {
            var c = New();
            c.PublishInitialFrontend(T6ProductMode.Multiplayer, 1);
            return c;
        }
        T6FrontendTransition Begin(IT6ApplicationModeOwner c)
        {
            Check(c.RequestFrontendMode(T6ProductMode.Zombies, 0, 1).Accepted, "switch request accepted");
            Check(c.TryBeginTransition(safe, out var t) && t is not null, "safe deferred boundary starts transition");
            return t!;
        }
        void RetireAndBoot(IT6ApplicationModeOwner c, long id)
        {
            c.AdvanceTransition(id, T6FrontendTransitionState.Quiescing);
            c.AdvanceTransition(id, T6FrontendTransitionState.Retiring);
            Reject(() => c.AdvanceTransition(id, T6FrontendTransitionState.Booting),
                "target cannot boot before successful source retirement fence");
            c.MarkSourceRetired(id);
            c.AdvanceTransition(id, T6FrontendTransitionState.Booting);
        }

        var unready = New();
        Check(!unready.RequestFrontendMode(T6ProductMode.Zombies, 0, 0).Accepted,
            "initializing frontend cannot request switching");
        var c = Ready();
        Check(c.RequestFrontendMode(T6ProductMode.Multiplayer, 0, 1).Disposition ==
            T6FrontendRequestDisposition.AlreadyReady, "ready current mode is a no-op");
        var request = c.RequestFrontendMode(T6ProductMode.Zombies, 0, 1);
        Check(request.Accepted && c.Snapshot.State == T6FrontendTransitionState.FrontendReady &&
            c.Snapshot.StableMode == T6ProductMode.Multiplayer, "request callback only queues intent");
        Check(c.RequestFrontendMode(T6ProductMode.Zombies, 0, 1).Disposition ==
            T6FrontendRequestDisposition.Coalesced, "duplicate target coalesces");
        Check(c.RequestFrontendMode(T6ProductMode.Multiplayer, 0, 1).Disposition ==
            T6FrontendRequestDisposition.RejectedConflict, "different target cannot supersede queued switch");
        Check(c.RequestFrontendMode(T6ProductMode.Zombies, 0, 0).Disposition ==
            T6FrontendRequestDisposition.RejectedStale, "stale host cannot coalesce valid request");
        Check(c.TryBeginTransition(safe, out var ticket), "queued switch admitted later");
        Check(!c.TryBeginTransition(safe, out _), "transition begins once");
        Reject(() => c.MarkSourceRetired(ticket!.Id), "retirement completion cannot skip quiescing");
        Reject(() => c.CompleteTransition(ticket!.Id, T6ProductMode.Zombies, 2),
            "identity cannot publish before target boot and frame");
        RetireAndBoot(c, ticket!.Id);
        Check(c.Snapshot.StableMode == T6ProductMode.Multiplayer &&
            c.Snapshot.TargetMode == T6ProductMode.Zombies, "target boot does not change stable identity");
        Check(c.RequestFrontendMode(T6ProductMode.Zombies, 0, 1).Disposition ==
            T6FrontendRequestDisposition.RejectedStale, "retired generation cannot submit commands");
        Reject(() => c.CompleteTransition(ticket.Id, T6ProductMode.Zombies, 1), "generation must advance");
        c.CompleteTransition(ticket.Id, T6ProductMode.Zombies, 2);
        Check(c.Snapshot.StableMode == T6ProductMode.Zombies && c.Snapshot.FrontendGeneration == 2 &&
            c.Snapshot.TargetMode is null, "successful frame publishes target and fresh generation");
        Reject(() => c.FailTransition(ticket.Id, "late", true), "late callback cannot fail completed switch");
        c.PublishInitialFrontend(T6ProductMode.Zombies, 3);
        Check(c.RequestFrontendMode(T6ProductMode.Multiplayer, 0, 2).Disposition ==
            T6FrontendRequestDisposition.RejectedStale, "same-mode reboot invalidates prior frontend generation");
        c.RequestFrontendMode(T6ProductMode.Multiplayer, 0, 3);
        c.RetireFrontendGeneration(2);
        Check(c.Snapshot.TargetMode is not null, "stale retirement cannot cancel current frontend intent");
        c.RetireFrontendGeneration(3);
        Check(c.Snapshot.State == T6FrontendTransitionState.Booting && c.Snapshot.TargetMode is null &&
            !c.RequestFrontendMode(T6ProductMode.Multiplayer, 0, 3).Accepted,
            "match-return retirement cancels queued intent and immediately invalidates source commands");
        c.PublishInitialFrontend(T6ProductMode.Zombies, 4);
        Check(c.Snapshot.FrontendGeneration == 4 && c.Snapshot.State == T6FrontendTransitionState.FrontendReady,
            "normal match return publishes a fresh ready generation");

        foreach (var unsafeContext in new[]
        {
            safe with { Ready = false }, safe with { HasWorld = true },
            safe with { HasActiveSession = true }, safe with { HasPendingTravel = true },
            safe with { HasProviderMutation = true }, safe with { IsRetiring = true }
        })
        {
            var blocked = Ready();
            blocked.RequestFrontendMode(T6ProductMode.Zombies, 0, 1);
            Check(!blocked.TryBeginTransition(unsafeContext, out _) &&
                blocked.Snapshot.State == T6FrontendTransitionState.FrontendReady &&
                blocked.Snapshot.TargetMode is null && !string.IsNullOrWhiteSpace(blocked.Snapshot.Error),
                "unsafe admission preserves usable source with rejection message");
        }
        var preflight = Ready();
        var preflightTicket = Begin(preflight);
        preflight.FailTransition(preflightTicket.Id, "missing mandatory fastfile", true);
        Check(preflight.Snapshot.State == T6FrontendTransitionState.FrontendReady &&
            !preflight.Snapshot.SourceRetired, "preflight failure leaves source intact");

        var fence = Ready();
        var fenceTicket = Begin(fence);
        fence.AdvanceTransition(fenceTicket.Id, T6FrontendTransitionState.Quiescing);
        fence.AdvanceTransition(fenceTicket.Id, T6FrontendTransitionState.Retiring);
        fence.FailTransition(fenceTicket.Id, "sound/database fence failed", false);
        Check(fence.Snapshot.State == T6FrontendTransitionState.Failed && !fence.RequestRetry(),
            "failed cleanup blocks new binding and retry");

        var recovery = Ready();
        var recoveryTicket = Begin(recovery);
        recovery.RetireFrontendGeneration(1);
        Check(recovery.Snapshot.TransitionId == recoveryTicket.Id &&
            recovery.Snapshot.State == T6FrontendTransitionState.Validating,
            "generation retirement preserves already admitted mode ticket");
        RetireAndBoot(recovery, recoveryTicket.Id);
        Check(recovery.BeginRecovery(recoveryTicket.Id, "partial target constructor failed"),
            "cleaned target failure permits source reconstruction");
        Check(!recovery.BeginRecovery(recoveryTicket.Id, "second failure"), "recovery is bounded to one attempt");
        Reject(() => recovery.CompleteTransition(recoveryTicket.Id, T6ProductMode.Zombies, 2),
            "recovery must publish source mode");
        recovery.CompleteTransition(recoveryTicket.Id, T6ProductMode.Multiplayer, 2);
        Check(recovery.Snapshot.State == T6FrontendTransitionState.FrontendReady &&
            recovery.Snapshot.StableMode == T6ProductMode.Multiplayer,
            "source reconstruction returns ready under new generation");

        var terminal = Ready();
        var terminalTicket = Begin(terminal);
        RetireAndBoot(terminal, terminalTicket.Id);
        terminal.BeginRecovery(terminalTicket.Id, "target failed");
        terminal.FailTransition(terminalTicket.Id, "source recovery failed", true);
        Check(terminal.Snapshot.CanRetry && terminal.Snapshot.State == T6FrontendTransitionState.Failed,
            "clean terminal failure exposes explicit retry");
        Check(terminal.RequestRetry() && !terminal.RequestRetry(), "retry is explicit and queues once");
        Check(!terminal.RequestFrontendMode(T6ProductMode.Zombies, 0, 1).Accepted,
            "terminal retry cannot resurrect commands from retired source");
        Check(terminal.TryBeginTransition(safe, out var retry) && retry!.IsRetry &&
            retry.TargetMode == T6ProductMode.Multiplayer, "explicit retry reconstructs stable source mode");
        terminal.AdvanceTransition(retry!.Id, T6FrontendTransitionState.Quiescing);
        terminal.AdvanceTransition(retry.Id, T6FrontendTransitionState.Retiring);
        terminal.MarkSourceRetired(retry.Id);
        terminal.AdvanceTransition(retry.Id, T6FrontendTransitionState.Booting);
        terminal.CompleteTransition(retry.Id, T6ProductMode.Multiplayer, 2);
        terminal.Shutdown();
        Check(!terminal.RequestFrontendMode(T6ProductMode.Zombies, 0, 2).Accepted &&
            !terminal.RequestRetry(), "shutdown permanently rejects frontend work");
        var firstOwner = Ready();
        var secondOwner = Ready();
        var firstRegistration = T6ContentPlugin.RegisterApplicationModeOwner(firstOwner);
        try
        {
            Reject(() => T6ContentPlugin.RegisterApplicationModeOwner(secondOwner),
                "persistent owner registration refuses competing controllers");
            firstRegistration.Dispose();
            using var secondRegistration = T6ContentPlugin.RegisterApplicationModeOwner(secondOwner);
            firstRegistration.Dispose();
            Check(ReferenceEquals(T6ContentPlugin.ApplicationModeOwner, secondOwner),
                "stale registration disposal cannot unregister replacement application owner");
        }
        finally { firstRegistration.Dispose(); }
        Check(T6ContentPlugin.ApplicationModeOwner is null, "registration cleanup leaves no global application owner");
        Console.WriteLine($"mode-controller: {checks} policy checks passed");
        return 0;
    }
}
