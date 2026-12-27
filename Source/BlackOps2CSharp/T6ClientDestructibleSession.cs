using System.Buffers.Binary;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Received cgame history, not the server's destructible pool. This owner is
// mounted before ConnectLocalClient so the initial packet seeds real history.
// It deliberately does not certify the rest of CG_TransitionKillcam: source
// animation/clientfield/entity reset and the marks owner remain separate calls.
internal sealed class T6ClientDestructibleSession : IDisposable
{
    readonly T6ClientConnection source;
    readonly LuiCodEngine engine;
    readonly T6ClientDestructibles destructibles;
    ServerSnapshot? admitted;
    bool disposed;

    internal T6ClientDestructibleSession(T6ClientConnection source, LuiCodEngine engine,
        XMemory zone, Func<string, uint> findDefinition,
        IT6ClientDestructiblePresentation presentation, T6FxRuntime sharedEffects)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        destructibles = new(zone,
            index => System.Text.Encoding.Latin1.GetString(engine.gameState.Get(index)),
            findDefinition ?? throw new ArgumentNullException(nameof(findDefinition)),
            presentation ?? throw new ArgumentNullException(nameof(presentation)),
            sharedEffects ?? throw new ArgumentNullException(nameof(sharedEffects)));
        source.ActualSnapshotAdmitted += Admit;
        if (source.LastSnapshot is { } initial && engine.cgArray is not null)
            Admit(initial);
    }

    internal T6ClientDestructibles Instances => destructibles;

    internal float BoundsHeight(int entity) => disposed ? 0.0f : destructibles.BoundsHeight(entity);

    void Admit(ServerSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var cg = engine.cgArray ?? throw new InvalidOperationException("Received destructibles require initialized cgame.");
        // CompleteClientAdmission invokes this after the client script entity
        // world owns the packet and before the killcam reset/CSC callback.
        destructibles.Snapshot(snapshot, cg.time, cg.inKillCam != 0);
        admitted = snapshot;
    }

    internal void Restart(ServerSnapshot snapshot, int time)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ReferenceEquals(admitted, snapshot))
            throw new InvalidOperationException("Destructible rewind requires the currently admitted received snapshot.");
        if (snapshot.PlayerState.Length != GL.playerState_s.Size)
            throw new InvalidDataException("Destructible rewind requires the complete received playerState image.");
        int delay = BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.deltaTime));
        // Actual CG_RestartDestructibles00590e60 skips negative delay; it
        // subtracts the admitted PS delta, unlike the smoke restart clock.
        if (delay < 0) return;
        destructibles.Rewind(unchecked(time - delay));
    }

    internal void ClearLevel()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        destructibles.Clear(); admitted = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        source.ActualSnapshotAdmitted -= Admit;
        try { destructibles.Dispose(); }
        finally { admitted = null; disposed = true; }
    }
}
