using System.Buffers.Binary;

namespace T6.Game;

// SD master parameters belong to the source mixer, never to a Ferrite device.
// A worker completes an image and transfers it once; pending/active images are
// immutable. The gate serializes the original atomic handoff and a complete DSP
// consumption scope, so an old active image cannot be recycled during a read.
internal sealed partial class T6SdMasterParamOwner : IDisposable
{
    internal const int Count = 4, Size = 512, StateOffset = 112;
    internal readonly record struct Lease(T6SdMasterParamOwner Owner, int Identity, ulong Generation);
    internal delegate void Consume(ReadOnlySpan<byte> image);
    readonly object gate = new();
    readonly byte[] pool = new byte[Count * Size];
    readonly byte[] owners = new byte[Count]; // 1 worker, 2 pending, 3 active
    readonly ulong[] generations = new ulong[Count];
    int pending, active, reading;
    uint inUse, allocated;
    bool closing;
    static uint U(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(at, 4));
    static void W(Span<byte> b, int at, uint n) => BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(at, 4), n);
    Span<byte> P(int identity) => pool.AsSpan((identity - 1) * Size, Size);
    void MutationAllowed()
    {
        if (closing) throw new ObjectDisposedException(nameof(T6SdMasterParamOwner));
        if (reading != 0) throw new InvalidOperationException("Master image consumption cannot reenter owner mutation.");
    }
    internal bool TryAllocate(out Lease lease)
    {
        lock (gate)
        {
            if (closing) { lease = default; return false; }
            MutationAllowed();
            int id = Allocate();
            if (id == 0) { lease = default; return false; }
            lease = new(this, id, generations[id - 1]); return true;
        }
    }
    int Allocate()
    {
        // 0058e2d0 scans four state words at +0x70 with a 0x200 stride.
        for (int id = 1; id <= Count; ++id)
            if (U(P(id), StateOffset) == 0)
            {
                if (generations[id - 1] == ulong.MaxValue)
                    throw new InvalidOperationException("Master parameter generation exhausted.");
                W(P(id), StateOffset, 1); ++generations[id - 1]; owners[id - 1] = 1;
                unchecked { ++inUse; ++allocated; } return id;
            }
        return 0;
    }
    void Validate(Lease lease)
    {
        if (!ReferenceEquals(lease.Owner, this) || lease.Identity is < 1 or > Count ||
            generations[lease.Identity - 1] != lease.Generation || owners[lease.Identity - 1] != 1)
            throw new InvalidOperationException("Stale, foreign or transferred master parameter lease.");
    }
    internal void Write(Lease lease, ReadOnlySpan<byte> image)
    {
        lock (gate)
        {
            MutationAllowed(); Validate(lease);
            if (image.Length != Size) throw new ArgumentException("Master parameters require a complete 512-byte image.");
            image.Slice(0, StateOffset).CopyTo(P(lease.Identity));
            image.Slice(StateOffset + 4).CopyTo(P(lease.Identity).Slice(StateOffset + 4));
        }
    }
    internal void Release(Lease lease)
    { lock (gate) { MutationAllowed(); Validate(lease); Free(lease.Identity); } }
    void Free(int identity)
    {
        // Original release is inline in both handoff functions: only the state
        // word changes; stale DSP bytes remain until their next worker write.
        W(P(identity), StateOffset, 0); owners[identity - 1] = 0;
        unchecked { --inUse; }
    }
    internal void SetParam(Lease? lease)
    {
        if (!lease.HasValue) return; // 00663cd0 null is a true no-op.
        lock (gate) { MutationAllowed(); Validate(lease.Value); SetParam(lease.Value.Identity); }
    }
    void SetParam(int identity)
    {
        int previous = pending; pending = identity; owners[identity - 1] = 2;
        if (previous != 0) Free(previous);
    }
    internal void UpdateParam()
    {
        lock (gate) { MutationAllowed(); Update(); }
    }
    void Update()
    {
        // 0054e870 retains the active image if there is no new publication.
        int next = pending; if (next == 0) return;
        pending = 0; if (active != 0) Free(active);
        active = next; owners[next - 1] = 3;
    }
    internal bool ReadActive(Consume consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        lock (gate)
        {
            if (closing || active == 0) return false;
            if (reading != 0) throw new InvalidOperationException("Master image consumption cannot nest.");
            ++reading;
            try { consume(P(active)); }
            finally { --reading; }
            return true;
        }
    }
    // The caller must stop/join the mixer before retiring its source owner.
    // A concurrent consumer finishes under the gate before images are released.
    public void Dispose()
    {
        lock (gate)
        {
            if (closing) return;
            if (reading != 0) throw new InvalidOperationException("Cannot retire from inside master image consumption.");
            closing = true;
            for (int id = 1; id <= Count; ++id) if (owners[id - 1] != 0) Free(id);
            pending = active = 0;
        }
    }
}
