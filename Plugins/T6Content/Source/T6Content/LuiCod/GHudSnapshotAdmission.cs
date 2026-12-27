namespace T6.Content.LuiCod;

// Transport receipt and UI painting may occur outside gameplay's native owner
// callback. This source-side lease keeps every snapshot consumer (prediction,
// lifecycle, entity events and HUD commands) in the explicit gameplay phase.
internal sealed partial class LuiCodCgameHudState
{
    internal sealed class SnapshotAdmissionOwner : IDisposable
    {
        readonly LuiCodCgameHudState feed;
        readonly Func<bool> inOwnerPhase;
        readonly int thread = Environment.CurrentManagedThreadId;
        readonly bool publishHud;
        readonly LuiCodSnapshot admittedView = new();
        bool ready;
        Action? initialCompleted;
        internal bool IsAdmitting { get; private set; }
        internal SnapshotAdmissionOwner(LuiCodCgameHudState feed, Func<bool> inOwnerPhase,
            bool waitForFirstSnapshot)
        {
            this.feed = feed; this.inOwnerPhase = inOwnerPhase;
            ready = !waitForFirstSnapshot; publishHud = waitForFirstSnapshot;
        }
        internal void RequestInitialCommands(Action? completed)
        {
            if (!ReferenceEquals(feed.snapshotAdmissionOwner, this))
                throw new InvalidOperationException("Snapshot admission owner has retired.");
            if (ready) throw new InvalidOperationException("Initial snapshot commands were requested twice.");
            initialCompleted = completed; ready = true;
        }
        internal bool Admit()
        {
            if (!ReferenceEquals(feed.snapshotAdmissionOwner, this))
                throw new InvalidOperationException("Snapshot admission owner has retired.");
            if (Environment.CurrentManagedThreadId != thread || !inOwnerPhase() || IsAdmitting)
                throw new InvalidOperationException("Snapshot admission requires its gameplay owner phase.");
            if (!ready) return false;
            var cg = feed.engine_.cgArray ?? throw new InvalidOperationException("Snapshot admission has no cgame.");
            var cgs = feed.engine_.cgsArray ?? throw new InvalidOperationException("Snapshot admission has no cgs.");
            IsAdmitting = true;
            try
            {
                bool admitted = feed.GetSnapshotCore(admittedView, cg, cgs, executeCommands: true, publishHud);
                if (admitted && cg.nextSnap is { } snapshot)
                {
                    cg.predictedPlayerState.CopyFrom(snapshot.ps);
                    feed.GetView(cg);
                }
                if (initialCompleted is { } completed)
                {
                    initialCompleted = null;
                    completed();
                }
                return admitted;
            }
            finally { IsAdmitting = false; }
        }
        public void Dispose()
        {
            if (IsAdmitting) throw new InvalidOperationException("Cannot retire an active snapshot admission.");
            if (ReferenceEquals(feed.snapshotAdmissionOwner, this))
            {
                feed.snapshotAdmissionOwner = null;
                feed.InvalidateParsedClientSnapshot();
            }
            initialCompleted = null;
        }
    }
    SnapshotAdmissionOwner? snapshotAdmissionOwner;
    internal SnapshotAdmissionOwner BindSnapshotAdmissionOwner(Func<bool> inOwnerPhase, bool waitForFirstSnapshot)
    {
        ArgumentNullException.ThrowIfNull(inOwnerPhase);
        if (snapshotAdmissionOwner != null) throw new InvalidOperationException("Snapshot feed already has an admission owner.");
        return snapshotAdmissionOwner = new(this, inOwnerPhase, waitForFirstSnapshot);
    }
}
