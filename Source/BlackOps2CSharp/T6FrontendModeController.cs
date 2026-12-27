using T6.Content;

namespace T6.Game;

// This owns intent and publication, never engine calls or disposable UI resources.
public sealed class T6FrontendModeController : IT6ApplicationModeOwner
{
    readonly object gate = new();
    T6ProductMode stableMode = T6ProductMode.Multiplayer;
    T6FrontendTransitionState state = T6FrontendTransitionState.Booting;
    T6FrontendTransition? pending;
    long generation;
    long nextTransition;
    bool sourceRetired;
    bool generationRetired;
    bool recoveryAttempted;
    bool cleanupSucceeded;
    string? error;

    public T6FrontendModeSnapshot Snapshot
    {
        get
        {
            lock (gate) return new(stableMode, pending?.TargetMode, generation, state,
                pending?.Id ?? 0, error, sourceRetired, recoveryAttempted,
                state == T6FrontendTransitionState.Failed && cleanupSucceeded);
        }
    }

    public T6FrontendRequestResult RequestFrontendMode(T6ProductMode targetMode,
        int requestingController, long sourceFrontendGeneration)
    {
        ValidateMode(targetMode);
        lock (gate)
        {
            // Generation checks precede coalescing: a retired host cannot request
            // work even if the replacement happens to have the same product mode.
            if (generation == 0 || generationRetired || sourceFrontendGeneration != generation)
                return new(T6FrontendRequestDisposition.RejectedStale, pending?.Id ?? 0,
                    "This menu is no longer active.");
            if (pending is not null)
                return pending.TargetMode == targetMode
                    ? new(T6FrontendRequestDisposition.Coalesced, pending.Id)
                    : new(T6FrontendRequestDisposition.RejectedConflict, pending.Id,
                        "A mode switch is already in progress.");
            if (state != T6FrontendTransitionState.FrontendReady)
                return new(T6FrontendRequestDisposition.RejectedUnavailable, 0,
                    "The frontend is not ready to switch modes.");
            if (targetMode == stableMode)
                return new(T6FrontendRequestDisposition.AlreadyReady, 0);
            if (requestingController < 0)
                return new(T6FrontendRequestDisposition.RejectedUnavailable, 0,
                    "A local controller is required.");
            pending = new(++nextTransition, stableMode, targetMode, requestingController,
                generation, DateTimeOffset.UtcNow);
            error = null;
            recoveryAttempted = cleanupSucceeded = false;
            return new(T6FrontendRequestDisposition.Accepted, pending.Id);
        }
    }

    public bool TryBeginTransition(T6FrontendAdmission admission, out T6FrontendTransition? transition)
    {
        lock (gate)
        {
            transition = null;
            if (pending is null || state != T6FrontendTransitionState.FrontendReady) return false;
            if (!admission.IsSafe)
            {
                error = admission.Reason ?? "Return to an idle frontend before switching modes.";
                if (pending.IsRetry) state = T6FrontendTransitionState.Failed;
                pending = null;
                return false;
            }
            state = T6FrontendTransitionState.Validating;
            transition = pending;
            return true;
        }
    }

    public void AdvanceTransition(long transitionId, T6FrontendTransitionState stage)
    {
        lock (gate)
        {
            RequireTransition(transitionId);
            bool valid = (state, stage) switch
            {
                (T6FrontendTransitionState.Validating, T6FrontendTransitionState.Quiescing) => true,
                (T6FrontendTransitionState.Quiescing, T6FrontendTransitionState.Retiring) => true,
                (T6FrontendTransitionState.Retiring, T6FrontendTransitionState.Booting) => sourceRetired,
                _ => false
            };
            if (!valid) throw new InvalidOperationException($"Invalid frontend transition {state} -> {stage}.");
            state = stage;
        }
    }

    public void MarkSourceRetired(long transitionId)
    {
        lock (gate)
        {
            RequireTransition(transitionId);
            if (state != T6FrontendTransitionState.Retiring)
                throw new InvalidOperationException("Source retirement requires the retiring stage.");
            sourceRetired = true;
            generationRetired = true;
        }
    }

    // The resource owner calls this only after partial-target cleanup fences pass.
    // Exactly one source reconstruction is allowed for each admitted transition.
    public bool BeginRecovery(long transitionId, string failure)
    {
        lock (gate)
        {
            RequireTransition(transitionId);
            error = failure;
            if (!sourceRetired || recoveryAttempted || state is
                T6FrontendTransitionState.Failed or T6FrontendTransitionState.Stopped) return false;
            recoveryAttempted = true;
            state = T6FrontendTransitionState.Recovering;
            return true;
        }
    }

    public void CompleteTransition(long transitionId, T6ProductMode mode, long newGeneration)
    {
        ValidateMode(mode);
        lock (gate)
        {
            RequireTransition(transitionId);
            var expected = state == T6FrontendTransitionState.Recovering
                ? pending!.SourceMode : pending!.TargetMode;
            if (state is not (T6FrontendTransitionState.Booting or T6FrontendTransitionState.Recovering) ||
                mode != expected || newGeneration <= generation)
                throw new InvalidOperationException("Readiness requires the expected fresh frontend and a valid frame.");
            stableMode = mode;
            generation = newGeneration;
            state = T6FrontendTransitionState.FrontendReady;
            pending = null;
            sourceRetired = false;
            generationRetired = false;
            cleanupSucceeded = false;
        }
    }

    public void FailTransition(long transitionId, string failure, bool cleanupSucceeded)
    {
        lock (gate)
        {
            RequireTransition(transitionId);
            error = failure;
            this.cleanupSucceeded = cleanupSucceeded;
            // Only untouched preflight failures can retain the source frontend.
            bool sourceUsable = !sourceRetired && !generationRetired && cleanupSucceeded &&
                state == T6FrontendTransitionState.Validating && !pending!.IsRetry;
            state = sourceUsable ? T6FrontendTransitionState.FrontendReady : T6FrontendTransitionState.Failed;
            pending = null;
        }
    }

    public void PublishInitialFrontend(T6ProductMode mode, long newGeneration)
    {
        ValidateMode(mode);
        lock (gate)
        {
            if (pending is not null || state is not
                (T6FrontendTransitionState.Booting or T6FrontendTransitionState.FrontendReady) ||
                newGeneration <= generation)
                throw new InvalidOperationException("A fresh frontend cannot be published during another transition.");
            stableMode = mode;
            generation = newGeneration;
            sourceRetired = false;
            generationRetired = false;
            error = null;
            state = T6FrontendTransitionState.FrontendReady;
        }
    }

    public void RetireFrontendGeneration(long retiredGeneration)
    {
        lock (gate)
        {
            if (generation == 0 || retiredGeneration != generation ||
                state == T6FrontendTransitionState.Stopped) return;
            generationRetired = true;
            // An admitted mode ticket continues to own resource fencing/recovery.
            // A queued request has no authority after its source VM has closed.
            if (state == T6FrontendTransitionState.FrontendReady)
            {
                if (pending is not null) error = "The requesting frontend has retired.";
                pending = null;
                state = T6FrontendTransitionState.Booting;
            }
        }
    }

    public bool RequestRetry()
    {
        lock (gate)
        {
            if (state != T6FrontendTransitionState.Failed || !cleanupSucceeded || pending is not null) return false;
            pending = new(++nextTransition, stableMode, stableMode, 0, generation,
                DateTimeOffset.UtcNow, IsRetry: true);
            // Retry boots the stable mode, with no source resurrection. The resource
            // owner must perform admission/cleanup again before this reaches boot.
            sourceRetired = true;
            generationRetired = true;
            recoveryAttempted = false;
            state = T6FrontendTransitionState.FrontendReady;
            return true;
        }
    }

    public void Shutdown()
    {
        lock (gate)
        {
            state = T6FrontendTransitionState.Stopped;
            pending = null;
            sourceRetired = true;
            generationRetired = true;
            cleanupSucceeded = false;
        }
    }

    void RequireTransition(long id)
    {
        if (pending is null || pending.Id != id)
            throw new InvalidOperationException("The frontend transition ticket is stale.");
    }

    static void ValidateMode(T6ProductMode mode)
    {
        if (mode is not (T6ProductMode.Multiplayer or T6ProductMode.Zombies))
            throw new ArgumentOutOfRangeException(nameof(mode));
    }
}
