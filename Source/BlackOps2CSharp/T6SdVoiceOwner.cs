using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace T6.Game;

// Source-owned SD pool. The 68 logical SND voices are a separate caller layer.
// All mutation is serialized by the owner gate; no pointer-bearing managed
// buffer escapes a fixed scope. External leases keep authenticated bank/source
// storage alive until stream, decoder and asynchronous retirement are complete.
internal sealed partial class T6SdVoiceOwner
{
    internal const int VoiceCount = 100, ParamCount = 200, VoiceSize = 384, ParamSize = 256;
    internal interface ISourceLease : IDisposable
    {
        void Update(Span<byte> source, uint decoderIdentity);
        bool SourceError(ReadOnlySpan<byte> source);
        bool DecoderError(uint decoderIdentity);
        bool Pump(uint decoderIdentity, Span<byte> source, Span<byte> output, Span<short> ring);
        void FreeDecoder(uint decoderIdentity);
        // True only once the stream's physical I/O retirement fence completed.
        bool RetireSource(ReadOnlySpan<byte> source);
    }
    internal interface IPreloadOwner { void Frame(); }
    internal readonly record struct ParamLease(T6SdVoiceOwner Owner, int Identity, ulong Generation);
    internal readonly record struct VoiceLease(T6SdVoiceOwner Owner, int Identity, ulong Generation);
    readonly object gate = new();
    readonly byte[] voices = new byte[VoiceCount * VoiceSize], parameters = new byte[ParamCount * ParamSize];
    readonly short[] rings = new short[VoiceCount * 8192];
    readonly int[] pending = new int[VoiceCount], current = new int[VoiceCount], yearns = new int[VoiceCount];
    readonly ISourceLease?[] sources = new ISourceLease?[VoiceCount];
    readonly byte[] cleanup = new byte[VoiceCount], paramOwners = new byte[ParamCount];
    readonly ulong[] voiceGenerations = new ulong[VoiceCount], paramGenerations = new ulong[ParamCount];
    readonly IPreloadOwner preload;
    int head, paramInUse, voiceInUse;
    bool closing;
    internal T6SdVoiceOwner(IPreloadOwner preload)
    { this.preload = preload ?? throw new ArgumentNullException(nameof(preload)); Init(); }
    static uint U(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(at, 4));
    static void W(Span<byte> b, int at, uint n) => BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(at, 4), n);
    Span<byte> V(int index) => voices.AsSpan(index * VoiceSize, VoiceSize);
    Span<byte> P(int index) => parameters.AsSpan(index * ParamSize, ParamSize);
    void Init()
    {
        Array.Clear(parameters); Array.Clear(voices); Array.Clear(rings);
        for (int i = 0; i < VoiceCount; ++i) W(V(i), 80, (uint)i + 1);
        for (int i = 0; i < ParamCount - 1; ++i) W(P(i), 4, (uint)i + 2);
        head = 1;
    }
    internal bool TryAllocateParam(out ParamLease lease)
    {
        lock (gate)
        {
            if (closing || head == 0) { lease = default; return false; }
            int id = AllocateParam(); lease = new(this, id, ++paramGenerations[id - 1]); return true;
        }
    }
    int AllocateParam()
    {
        // Original 005e3460 requires a non-null free-list head. Exhaustion is
        // rejected by the owned API before entering that original operation.
        if (head == 0) throw new InvalidOperationException("SD parameter pool exhausted.");
        int id = head; head = (int)U(P(id - 1), 4); W(P(id - 1), 0, 1);
        paramOwners[id - 1] = 1; ++paramInUse; return id;
    }
    void Validate(ParamLease lease)
    {
        if (!ReferenceEquals(lease.Owner, this) || lease.Identity is < 1 or > ParamCount ||
            paramGenerations[lease.Identity - 1] != lease.Generation || paramOwners[lease.Identity - 1] != 1)
            throw new InvalidOperationException("Stale or transferred SD parameter lease.");
    }
    int Validate(VoiceLease lease)
    {
        if (!ReferenceEquals(lease.Owner, this) || lease.Identity is < 1 or > VoiceCount ||
            voiceGenerations[lease.Identity - 1] != lease.Generation || U(V(lease.Identity - 1), 0) == 0)
            throw new InvalidOperationException("Stale or retired SD voice lease.");
        return lease.Identity - 1;
    }
    internal void WriteParam(ParamLease lease, ReadOnlySpan<byte> image)
    {
        lock (gate)
        {
            Validate(lease);
            if (image.Length != ParamSize) throw new ArgumentException("SD parameters require a complete 256-byte image.");
            // State/free-list linkage are owned bookkeeping, never authored DSP.
            image.Slice(8).CopyTo(P(lease.Identity - 1).Slice(8));
        }
    }
    internal void ReleaseParam(ParamLease lease)
    { lock (gate) { Validate(lease); FreeParam(lease.Identity); } }
    void FreeParam(int id)
    {
        if (id is < 1 or > ParamCount || paramOwners[id - 1] == 0)
            throw new InvalidOperationException("Original SD parameter-free requires one live non-null owner.");
        W(P(id - 1), 0, 0); W(P(id - 1), 4, (uint)head); head = id;
        paramOwners[id - 1] = 0; --paramInUse;
    }
    internal bool TryAllocateVoice(out VoiceLease lease)
    {
        lock (gate)
        {
            if (!closing) for (int i = 0; i < VoiceCount; ++i) if (U(V(i), 0) == 0)
            { AllocateVoice(i); lease = new(this, i + 1, ++voiceGenerations[i]); return true; }
            lease = default; return false;
        }
    }
    void AllocateVoice(int i)
    {
        Span<byte> v = V(i); W(v, 0, 1); W(v, 4, 0); W(v, 8, 0);
        v.Slice(16, 12).Clear(); v.Slice(84, 12).Clear(); W(v, 96, 1);
        v.Slice(100, 168).Clear(); yearns[i] = 0; cleanup[i] = 0; ++voiceInUse;
    }
    // Publishes the completed source/decoder acquisition supplied by the real
    // source allocator. This does not implement/fabricate RAM/stream acquisition.
    internal void PublishActive(VoiceLease voice, ReadOnlySpan<byte> sourceImage,
        uint decoderIdentity, uint channels, ISourceLease source, ParamLease firstParam)
    {
        lock (gate)
        {
            int i = Validate(voice); Validate(firstParam);
            if (closing || U(V(i), 0) != 1 || sources[i] != null || source == null || sourceImage.Length != 48 || channels is not (1 or 2))
                throw new InvalidOperationException("Invalid completed source acquisition.");
            sourceImage.CopyTo(V(i).Slice(28, 48)); W(V(i), 76, decoderIdentity); W(V(i), 268, channels);
            sources[i] = source;
            current[i] = firstParam.Identity; paramOwners[firstParam.Identity - 1] = 3;
            W(V(i), 0, 2);
        }
    }
    internal void SetParam(VoiceLease voice, ParamLease param)
    {
        lock (gate)
        {
            int i = Validate(voice); Validate(param);
            if (closing || U(V(i), 0) != 2 || current[i] == 0 || yearns[i] != 0)
                throw new InvalidOperationException("Parameter publication requires a started, live SD voice.");
            SetParam(i, param.Identity);
        }
    }
    // Failed stream/decoder acquisition still owns its physical resources.
    // Transfer those leases before requesting cleanup; never discard a bank
    // mapping merely because construction failed before the voice became active.
    internal void PublishFailedAcquisition(VoiceLease voice, ReadOnlySpan<byte> sourceImage,
        uint decoderIdentity, ISourceLease source)
    {
        lock (gate)
        {
            int i = Validate(voice);
            if (U(V(i), 0) != 1 || sources[i] != null || source == null || sourceImage.Length != 48)
                throw new InvalidOperationException("Invalid failed source acquisition ownership.");
            sourceImage.CopyTo(V(i).Slice(28, 48)); W(V(i), 76, decoderIdentity);
            sources[i] = source; yearns[i] = 1;
        }
    }
    void SetParam(int i, int id)
    {
        int previous = Interlocked.Exchange(ref pending[i], id); paramOwners[id - 1] = 2;
        if (previous != 0) FreeParam(previous);
    }
    void UpdateParam(int i)
    {
        if (Volatile.Read(ref pending[i]) == 0) return;
        // Check before taking publication: invalid null-current does not consume
        // or mutate a pending lease. The actual original free is not null-safe.
        if (current[i] == 0) throw new InvalidOperationException("SD pending handoff requires an existing current parameter.");
        int p = Interlocked.Exchange(ref pending[i], 0);
        if (p != 0) { FreeParam(current[i]); current[i] = p; paramOwners[p - 1] = 3; }
    }
    internal bool Started(VoiceLease voice)
    { lock (gate) { int i = Validate(voice); return U(V(i), 0) == 2 && current[i] != 0; } }
    internal void RequestFree(VoiceLease voice)
    { lock (gate) yearns[Validate(voice)] = 1; }
    internal void FrameActive()
    {
        lock (gate)
        {
            preload.Frame();
            for (int i = 0; i < VoiceCount; ++i)
            {
                Span<byte> v = V(i); if (U(v, 0) != 2) continue;
                ISourceLease source = sources[i] ?? throw new InvalidOperationException("Active SD voice has no authenticated source lease.");
                uint decoder = U(v, 76); source.Update(v.Slice(28, 48), decoder);
                if (source.SourceError(v.Slice(28, 48)) || (decoder != 0 && source.DecoderError(decoder)))
                { W(v, 4, 1); continue; }
                if (U(v, 60) != 0) W(v, 8, 1);
                UpdateParam(i);
                if (U(v, 60) == 0) continue;
                bool done = source.Pump(decoder, v.Slice(28, 48), v.Slice(80, 20), rings.AsSpan(i * 8192, 8192));
                if (done) { source.FreeDecoder(decoder); W(v, 76, 0); }
                else if (U(v, 76) != 0) continue;
                if (U(v, 88) == 0) W(v, 4, 1);
            }
        }
    }
    internal void FrameFreed()
    {
        lock (gate)
        {
            for (int i = 0; i < VoiceCount; ++i)
            {
                Span<byte> v = V(i);
                if (yearns[i] != 0) W(v, 0, 3); else if (U(v, 0) != 3) continue;
                if (cleanup[i] == 0)
                {
                    UpdateParam(i);
                    if (current[i] != 0) FreeParam(current[i]); current[i] = 0; cleanup[i] = 1;
                }
                ISourceLease? source = sources[i];
                if (cleanup[i] == 1)
                {
                    if (U(v, 76) != 0)
                    {
                        if (source == null) throw new InvalidOperationException("Decoder retirement has no physical owner.");
                        source.FreeDecoder(U(v, 76)); W(v, 76, 0);
                    }
                    cleanup[i] = 2;
                }
                if (cleanup[i] == 2)
                {
                    if (source == null && U(v, 52) != 0)
                        throw new InvalidOperationException("Stream retirement has no authenticated physical owner.");
                    if (source != null && !source.RetireSource(v.Slice(28, 48))) continue;
                    // Original SD_SourceShutdown00465450 exact byte writes.
                    v.Slice(28, 24).Clear(); W(v, 52, 0); W(v, 60, 0); W(v, 68, 1); W(v, 72, 1);
                    cleanup[i] = 3;
                }
                // An immutable bank lease is released only after actual decoder
                // destruction and asynchronous source retirement, including retries.
                source?.Dispose(); sources[i] = null;
                yearns[i] = 0; W(v, 0, 0); --voiceInUse; cleanup[i] = 0;
            }
        }
    }
    internal unsafe void Mix(Span<float> buses, T6SdVoiceMix.Scratch scratch)
    {
        lock (gate)
        {
            fixed (byte* vb = voices, pb = parameters)
                for (int i = 0; i < VoiceCount; ++i)
                    T6SdVoiceMix.Mix((T6SdVoiceMix.Voice*)(vb + i * VoiceSize),
                        current[i] == 0 ? null : (T6SdVoiceMix.Param*)(pb + (current[i] - 1) * ParamSize),
                        buses, rings.AsSpan(i * 8192, 8192), scratch);
        }
    }
    // Explicit shutdown admission stop. Repeated FrameFreed calls are required
    // until the actual sources report retirement; no bank unmap on a timer.
    internal bool BeginRetirement()
    {
        lock (gate)
        {
            closing = true;
            for (int i = 0; i < VoiceCount; ++i) if (U(V(i), 0) != 0) yearns[i] = 1;
            return voiceInUse == 0 && paramInUse == 0;
        }
    }
    internal bool Retired { get { lock (gate) return closing && voiceInUse == 0 && paramInUse == 0; } }
}
