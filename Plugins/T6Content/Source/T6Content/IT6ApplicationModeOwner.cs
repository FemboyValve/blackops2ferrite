namespace T6.Content;

public enum T6FrontendTransitionState
{
    Booting, FrontendReady, Validating, Quiescing, Retiring, Recovering, Failed, Stopped
}

public enum T6FrontendRequestDisposition
{
    Accepted, AlreadyReady, Coalesced, RejectedStale, RejectedConflict, RejectedUnavailable
}

public readonly record struct T6FrontendRequestResult(
    T6FrontendRequestDisposition Disposition, long TransitionId, string? Message = null)
{
    public bool Accepted => Disposition is T6FrontendRequestDisposition.Accepted or
        T6FrontendRequestDisposition.AlreadyReady or T6FrontendRequestDisposition.Coalesced;
}

public readonly record struct T6FrontendAdmission(bool Ready, bool HasWorld,
    bool HasActiveSession, bool HasPendingTravel, bool HasProviderMutation, bool IsRetiring,
    string? Reason = null)
{
    public bool IsSafe => Ready && !HasWorld && !HasActiveSession && !HasPendingTravel &&
        !HasProviderMutation && !IsRetiring;
}

public sealed record T6FrontendTransition(long Id, T6ProductMode SourceMode,
    T6ProductMode TargetMode, int RequestingController, long SourceGeneration,
    DateTimeOffset RequestedAt, bool IsRetry = false);

public readonly record struct T6FrontendModeSnapshot(T6ProductMode StableMode,
    T6ProductMode? TargetMode, long FrontendGeneration, T6FrontendTransitionState State,
    long TransitionId, string? Error, bool SourceRetired, bool RecoveryAttempted,
    bool CanRetry);

// Game-owned policy outlives the replaceable content/VM bundle. Calls from Lua
// record intent only; the content owner starts work at its admitted viewport fence.
public interface IT6ApplicationModeOwner
{
    T6FrontendModeSnapshot Snapshot { get; }
    T6FrontendRequestResult RequestFrontendMode(T6ProductMode targetMode,
        int requestingController, long sourceFrontendGeneration);
    bool TryBeginTransition(T6FrontendAdmission admission, out T6FrontendTransition? transition);
    void AdvanceTransition(long transitionId, T6FrontendTransitionState stage);
    void MarkSourceRetired(long transitionId);
    bool BeginRecovery(long transitionId, string error);
    void CompleteTransition(long transitionId, T6ProductMode mode, long generation);
    void FailTransition(long transitionId, string error, bool cleanupSucceeded);
    void PublishInitialFrontend(T6ProductMode mode, long generation);
    void RetireFrontendGeneration(long generation);
    bool RequestRetry();
    void Shutdown();
}
