using System.Numerics;

namespace T6.Content.LuiCod;

// Owned by the allocated cgame world, rather than a gameplay actor that may
// appear after CG_Init. Initialization origins survive mutable refdef storage.
internal sealed class LuiCodModifierVolumesLifecycle
{
    internal enum Kind { Initialize, MapRestart }
    internal readonly record struct Boundary(long Epoch, Kind Reason, Vector3 Origin);
    readonly Queue<Boundary> pending = new();
    Action<Boundary>? consumer;
    Boundary? last;
    long epoch;
    internal Boundary? Latest => last;

    internal void Capture(LuiCodCgame cg, Kind reason)
    {
        Vector3 origin = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z))
            throw new InvalidDataException("Modifier-volume initialization requires the actual finite refdef origin.");
        if (pending.Count >= 1024)
            throw new InvalidOperationException("Unconsumed modifier-volume lifecycle exceeds its retained boundary budget.");
        var boundary = new Boundary(checked(++epoch), reason, origin);
        // R_InitModifierVolumes' refdef.worldFogMode = 1, at the boundary (before client script can change the bank).
        cg.refdefWorldFogMode = 1;
        last = boundary; pending.Enqueue(boundary); Flush();
    }

    internal IDisposable Bind(Action<Boundary> ownedConsumer)
    {
        ArgumentNullException.ThrowIfNull(ownedConsumer);
        if (consumer is not null) throw new InvalidOperationException("Modifier-volume lifecycle already has an owner.");
        consumer = ownedConsumer;
        // Replacing a retired view owner initializes the new owner from the
        // latest authenticated boundary, never from a late camera/PS origin.
        if (pending.Count == 0 && last is { } latest) pending.Enqueue(latest);
        try { Flush(); }
        catch { consumer = null; throw; }
        return new Binding(this, ownedConsumer);
    }

    void Flush()
    {
        while (consumer is { } owned && pending.TryPeek(out var boundary))
        {
            owned(boundary);
            pending.Dequeue(); // Failure retains the boundary for an explicit retry.
        }
    }
    sealed class Binding(LuiCodModifierVolumesLifecycle owner, Action<Boundary> ownedConsumer) : IDisposable
    {
        bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (ReferenceEquals(owner.consumer, ownedConsumer)) owner.consumer = null;
        }
    }
}

internal sealed partial class LuiCodCgame
{
    internal readonly LuiCodModifierVolumesLifecycle ModifierVolumesLifecycle = new();
}
