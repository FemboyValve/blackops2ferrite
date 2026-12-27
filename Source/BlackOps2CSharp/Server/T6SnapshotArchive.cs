using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Threading.Channels;

namespace T6.Game;

/// <summary>Private immutable retention, not the retail MSG/Huffman wire codec. Each frame is independently
/// decodable; eviction never leaves a retained frame dependent on an evicted base.</summary>
internal sealed class T6SnapshotArchive : IDisposable
{
    internal const int FrameLimit = 1200, ByteLimit = 0x800000, FrameByteLimit = 0x800000;
    internal sealed record Client(int Slot, long Generation, byte[] State, byte[]? PlayerState);
    internal sealed record Frame(int Time, byte[] MatchState, Client[] Clients,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, byte[]>> Extensions);
    sealed record Entry(long Index, int RawLength, byte[] Compressed);
    readonly record struct PendingFrame(int ServerTime, int RawLength, byte[] RentedRaw);

    readonly Entry?[] entries = new Entry[FrameLimit];
    readonly int budget;
    readonly object ringGate = new();
    readonly object flushGate = new();
    readonly object workerInitGate = new();
    Channel<PendingFrame>? pendingChannel;
    Task? workerTask;
    long pendingCount;
    Exception? workerException;
    bool disposed;

    long next, first;
    int retained;
    byte[] compressionScratch = [];
    Entry? decodedEntry;
    Frame? decodedFrame;

    internal long Next { get { FlushPending(); lock (ringGate) return next; } }
    internal int RetainedBytes { get { FlushPending(); lock (ringGate) return retained; } }

    internal T6SnapshotArchive(int byteBudget = ByteLimit)
    {
        if (byteBudget < 1 || byteBudget > ByteLimit) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        budget = byteBudget;
    }

    internal void FlushPending()
    {
        if (Volatile.Read(ref pendingCount) == 0 && Volatile.Read(ref workerException) is null)
            return;
        lock (flushGate)
        {
            while (Volatile.Read(ref pendingCount) > 0 && workerException is null)
                Monitor.Wait(flushGate);
            if (workerException is not null)
                throw new InvalidOperationException("Snapshot archive compression worker failed.", workerException);
        }
    }

    internal void Reset()
    {
        FlushPending();
        lock (ringGate)
        {
            Array.Clear(entries);
            next = first = 0;
            retained = 0;
            compressionScratch = [];
            decodedEntry = null;
            decodedFrame = null;
        }
    }

    public void Dispose()
    {
        Task? taskToWait;
        lock (workerInitGate)
        {
            if (disposed) return;
            disposed = true;
            pendingChannel?.Writer.TryComplete();
            taskToWait = workerTask;
        }
        if (taskToWait is not null)
        {
            try { taskToWait.GetAwaiter().GetResult(); }
            catch { }
        }
        lock (ringGate)
        {
            Array.Clear(entries);
            next = first = 0;
            retained = 0;
            compressionScratch = [];
            decodedEntry = null;
            decodedFrame = null;
        }
    }

    Channel<PendingFrame>? EnsureWorkerStarted()
    {
        if (Volatile.Read(ref disposed)) return null;
        var existing = Volatile.Read(ref pendingChannel);
        if (existing is not null) return existing;
        lock (workerInitGate)
        {
            if (disposed) return null;
            if (pendingChannel is not null) return pendingChannel;
            var channel = Channel.CreateUnbounded<PendingFrame>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
            });
            pendingChannel = channel;
            workerTask = Task.Run(() => CompressWorkerAsync(channel));
            return channel;
        }
    }

    async Task CompressWorkerAsync(Channel<PendingFrame> channel)
    {
        byte[] workerCompressionScratch = [];
        try
        {
            while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out PendingFrame item))
                {
                    try
                    {
                        if (!Volatile.Read(ref disposed))
                        {
                            EnsureCapacity(ref workerCompressionScratch, Math.Min(budget, item.RawLength + 1024), budget);
                            if (BrotliEncoder.TryCompress(item.RentedRaw.AsSpan(0, item.RawLength),
                                    workerCompressionScratch.AsSpan(), out int size, quality: 1, window: 22) &&
                                size <= budget)
                            {
                                byte[] compressed = workerCompressionScratch.AsSpan(0, size).ToArray();
                                lock (ringGate)
                                {
                                    if (!disposed)
                                    {
                                        if (next == long.MaxValue)
                                            throw new InvalidOperationException("Snapshot archive frame counter exhausted");
                                        while (first < next && (next - first >= FrameLimit || retained > budget - size))
                                            Evict(first++);
                                        entries[(int)(next % FrameLimit)] = new Entry(next, item.RawLength, compressed);
                                        retained += size;
                                        ++next;
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(item.RentedRaw);
                        if (Interlocked.Decrement(ref pendingCount) == 0)
                        {
                            lock (flushGate)
                                Monitor.PulseAll(flushGate);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (flushGate)
            {
                workerException = ex;
                Monitor.PulseAll(flushGate);
            }
        }
    }

    // Fixed capacity streams reject overflow before publication/eviction. Failed admission leaves the ring untouched.
    internal bool Add(Frame frame)
    {
        if (Volatile.Read(ref disposed)) return false;
        int expected = EncodedLength(frame);
        if (expected < 0) return false;
        byte[] rented = ArrayPool<byte>.Shared.Rent(expected);
        int length;
        try
        {
            using var stream = new MemoryStream(rented, 0, expected, true, true);
            stream.SetLength(0);
            using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
            w.Write(frame.Time); Blob(w, frame.MatchState); w.Write(frame.Clients.Length);
            foreach (Client c in frame.Clients)
            {
                w.Write(c.Slot); w.Write(c.Generation); Blob(w, c.State);
                w.Write(c.PlayerState is not null); if (c.PlayerState is { } ps) Blob(w, ps);
            }
            w.Write(frame.Extensions.Count);
            foreach (var recipient in frame.Extensions)
            {
                w.Write(recipient.Key); w.Write(recipient.Value.Count);
                foreach (var extension in recipient.Value) { w.Write(extension.Key); Blob(w, extension.Value); }
            }
            w.Flush(); length = checked((int)stream.Length);
        }
        catch (NotSupportedException)
        {
            ArrayPool<byte>.Shared.Return(rented);
            return false;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rented);
            throw;
        }

        if (budget < ByteLimit || expected + 1024 > budget)
        {
            try
            {
                FlushPending();
                EnsureCapacity(ref compressionScratch, Math.Min(budget, expected + 1024), budget);
                if (!BrotliEncoder.TryCompress(rented.AsSpan(0, length), compressionScratch.AsSpan(), out int size, quality: 1, window: 22))
                    return false;
                if (size > budget) return false;
                byte[] compressed = compressionScratch.AsSpan(0, size).ToArray();
                lock (ringGate)
                {
                    if (disposed) return false;
                    if (next == long.MaxValue) throw new InvalidOperationException("Snapshot archive frame counter exhausted");
                    while (first < next && (next - first >= FrameLimit || retained > budget - size)) Evict(first++);
                    entries[(int)(next % FrameLimit)] = new Entry(next, length, compressed);
                    retained += size; ++next;
                }
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        var channel = EnsureWorkerStarted();
        if (channel is null)
        {
            ArrayPool<byte>.Shared.Return(rented);
            return false;
        }
        Interlocked.Increment(ref pendingCount);
        if (!channel.Writer.TryWrite(new PendingFrame(frame.Time, length, rented)))
        {
            ArrayPool<byte>.Shared.Return(rented);
            if (Interlocked.Decrement(ref pendingCount) == 0)
            {
                lock (flushGate)
                    Monitor.PulseAll(flushGate);
            }
            return false;
        }
        return true;
    }
    static void EnsureCapacity(ref byte[] bytes, int needed, int limit)
    {
        if (bytes.Length >= needed) return;
        int capacity = Math.Min(256, limit);
        while (capacity < needed && capacity < limit) capacity = Math.Min(limit, capacity * 2);
        bytes = new byte[capacity];
    }
    static int EncodedLength(Frame frame)
    {
        if (frame.MatchState.Length != GL.MatchState.Size || frame.Clients.Length > T6GameMemory.MAX_CLIENTS || frame.Extensions.Count > T6GameMemory.MAX_CLIENTS) return -1;
        long bytes = 16 + frame.MatchState.Length;
        Span<bool> clients = stackalloc bool[T6GameMemory.MAX_CLIENTS];
        foreach (Client c in frame.Clients)
        {
            if ((uint)c.Slot >= T6GameMemory.MAX_CLIENTS || Seen(ref clients[c.Slot]) || c.Generation < 0 || c.State.Length != GL.clientState_s.Size || (c.PlayerState is not null && c.PlayerState.Length != GL.playerState_s.Size)) return -1;
            bytes += 17L + c.State.Length + (c.PlayerState is { } ps ? 4L + ps.Length : 0);
        }
        foreach (var recipient in frame.Extensions)
        {
            if ((uint)recipient.Key >= T6GameMemory.MAX_CLIENTS || !clients[recipient.Key] || recipient.Value.Count > 1024) return -1;
            bytes += 8;
            foreach (var extension in recipient.Value)
            {
                if (string.IsNullOrEmpty(extension.Key) || extension.Key.Length > 1024) return -1;
                int text = System.Text.Encoding.UTF8.GetByteCount(extension.Key), prefix = 1;
                for (uint n = (uint)text; n >= 128; n >>= 7) ++prefix;
                bytes += prefix + text + 4L + extension.Value.Length;
                if (bytes > FrameByteLimit) return -1;
            }
        }
        return bytes <= FrameByteLimit ? (int)bytes : -1;
    }
    static bool Seen(ref bool slot) { bool seen = slot; slot = true; return seen; }
    void Evict(long index)
    {
        int slot = (int)(index % FrameLimit);
        if (entries[slot] is { } e && e.Index == index) { retained -= e.Compressed.Length; entries[slot] = null;
            if (ReferenceEquals(decodedEntry, e)) { decodedEntry = null; decodedFrame = null; } }
    }
    static void Blob(BinaryWriter w, byte[] bytes) { w.Write(bytes.Length); w.Write(bytes); }
    static byte[] Blob(BinaryReader r, int maximum)
    {
        int size = r.ReadInt32();
        if (size < 0 || size > maximum || size > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("Invalid archive blob");
        byte[] result = r.ReadBytes(size);
        if (result.Length != size) throw new InvalidDataException("Truncated archive blob");
        return result;
    }
    Frame Decode(Entry e)
    {
        if (ReferenceEquals(decodedEntry, e) && decodedFrame is { } cached) return cached;
        byte[] raw = new byte[e.RawLength];
        if (!BrotliDecoder.TryDecompress(e.Compressed, raw, out int length) || length != raw.Length) throw new InvalidDataException("Invalid retained archive frame");
        using var r = new BinaryReader(new MemoryStream(raw, false));
        int time = r.ReadInt32(); byte[] match = Blob(r, GL.MatchState.Size);
        int count = Count(r, T6GameMemory.MAX_CLIENTS);
        var clients = new Client[count];
        for (int i = 0; i < count; ++i)
        {
            int slot = r.ReadInt32(); long generation = r.ReadInt64(); byte[] cs = Blob(r, GL.clientState_s.Size);
            byte[]? ps = r.ReadBoolean() ? Blob(r, GL.playerState_s.Size) : null;
            if ((uint)slot >= T6GameMemory.MAX_CLIENTS || cs.Length != GL.clientState_s.Size || (ps is not null && ps.Length != GL.playerState_s.Size)) throw new InvalidDataException("Invalid archived client");
            clients[i] = new(slot, generation, cs, ps);
        }
        var extensions = new Dictionary<int, IReadOnlyDictionary<string, byte[]>>();
        int recipients = Count(r, T6GameMemory.MAX_CLIENTS);
        for (int i = 0; i < recipients; ++i)
        {
            int slot = r.ReadInt32(), extensionCount = Count(r, 1024);
            var blobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            for (int j = 0; j < extensionCount; ++j) blobs.Add(r.ReadString(), Blob(r, FrameByteLimit));
            extensions.Add(slot, blobs);
        }
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("Archive trailing data");
        decodedFrame = new(time, match, clients, extensions); decodedEntry = e;
        return decodedFrame;
    }
    static Frame Clone(Frame frame) => new(frame.Time, frame.MatchState.ToArray(),
        frame.Clients.Select(c => new Client(c.Slot, c.Generation, c.State.ToArray(), c.PlayerState?.ToArray())).ToArray(),
        frame.Extensions.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<string, byte[]>)p.Value.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal)));
    static int Count(BinaryReader r, int maximum)
    {
        int n = r.ReadInt32(); if (n < 0 || n > maximum) throw new InvalidDataException("Archive record count"); return n;
    }
    // SV_GetCachedSnapshot 00600e30: frame-index selection, startup/60s clamp, forward-search, live fallback.
    Entry? SelectEntry(ref int delay)
    {
        FlushPending();
        if (delay <= 0) return null;
        lock (ringGate)
        {
            long index = next - ((long)delay * 20 / 1000), minimum = next - FrameLimit;
            if (index < minimum) { index = minimum; delay = 60000; }
            if (index < 0) { index = 0; delay = checked((int)(next * 50)); }
            while (index < next)
            {
                Entry? e = entries[(int)(index % FrameLimit)];
                if (e is not null && e.Index == index) return e;
                ++index; delay = checked((int)((next - index) * 50));
            }
            delay = 0; return null;
        }
    }
    internal Frame? Select(ref int delay)
    {
        Entry? e = SelectEntry(ref delay); return e is null ? null : Clone(Decode(e));
    }
    internal Client? SelectClient(ref int delay, int slot, long generation, out int frameTime)
    {
        frameTime = 0;
        Entry? e = SelectEntry(ref delay); if (e is null) return null;
        Frame frame = Decode(e); frameTime = frame.Time;
        Client? client = frame.Clients.FirstOrDefault(c => c.Slot == slot && c.Generation == generation);
        return client is null ? null : new(client.Slot, client.Generation, client.State.ToArray(), client.PlayerState?.ToArray());
    }
    internal Frame? SelectWorld(ref int delay, int recipient, long generation)
    {
        Entry? e = SelectEntry(ref delay); if (e is null) return null;
        Frame frame = Decode(e);
        if (!frame.Clients.Any(c => c.Slot == recipient && c.Generation == generation)) { delay = 0; return null; }
        var extensions = new Dictionary<int, IReadOnlyDictionary<string, byte[]>>();
        if (frame.Extensions.TryGetValue(recipient, out var world))
            extensions.Add(recipient, world.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal));
        return new(frame.Time, frame.MatchState.ToArray(),
            frame.Clients.Select(c => new Client(c.Slot, c.Generation, c.State.ToArray(), null)).ToArray(), extensions);
    }
    internal int EarliestDelay { get { FlushPending(); lock (ringGate) return checked((int)((next - first) * 50)); } }

    internal static void RetimePlayerState(Span<byte> ps, int offset)
    {
        foreach (int field in new[] { GL.playerState_s.commandTime, GL.playerState_s.pm_time, GL.playerState_s.foliageSoundTime,
            GL.playerState_s.jumpTime, GL.playerState_s.viewHeightLerpTime, GL.playerState_s.shellshockTime }) Shift(ps, field, offset);
        for (int i = 0; i < 31; ++i)
        {
            int h = 0x1b00 + i * 0x7c;
            if (ps[h + 0x70] == 0) break;
            foreach (int field in new[] { 0x34, 0x20, 0x24, 0x30, 0x14 }) Shift(ps, h + field, offset);
        }
        Shift(ps, GL.playerState_s.deltaTime, offset, false);
    }
    static void Shift(Span<byte> ps, int field, int offset, bool preserveZero = true)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(ps.Slice(field, 4));
        if (!preserveZero || value != 0) BinaryPrimitives.WriteInt32LittleEndian(ps.Slice(field, 4), unchecked(value + offset));
    }
}

internal sealed partial class T6ServerGame
{
    readonly T6SnapshotArchive snapshotArchive = new();
    readonly long[] archiveClientGenerations = new long[T6GameMemory.MAX_CLIENTS];
    internal void ResetSnapshotArchive() { snapshotArchive.Reset(); }
    void ArchiveClientConnected(int slot)
    {
        if (archiveClientGenerations[slot] == long.MaxValue) throw new InvalidOperationException("Archive client generation exhausted");
        ++archiveClientGenerations[slot];
    }
    // The images of one archive frame: T6SnapshotArchive.Add encodes the frame before it returns and keeps none of its
    // arrays, so the copies out of game memory are taken into these and not allocated per frame.
    readonly byte[]?[] archiveStateScratch_ = new byte[]?[T6GameMemory.MAX_CLIENTS], archivePlayerStateScratch_ = new byte[]?[T6GameMemory.MAX_CLIENTS];
    readonly byte[] archiveMatchStateScratch_ = new byte[GL.MatchState.Size];
    static byte[] ArchiveImage(byte[]?[] scratch, int slot, ReadOnlySpan<byte> image)
    {
        byte[] bytes = scratch[slot] ??= new byte[image.Length];
        image.CopyTo(bytes);
        return bytes;
    }

    void SV_ArchiveSnapshot()
    {
        var clients = new List<T6SnapshotArchive.Client>();
        var extensions = new Dictionary<int, IReadOnlyDictionary<string, byte[]>>();
        long capturedBytes = GL.MatchState.Size;
        for (int slot = 0; slot < level_maxclients; ++slot)
        {
            if (svs_clients[slot].state <= 2) continue;
            uint client = T6GameMemory.Client(slot);
            bool exists = GetFollowPlayerState(slot, SpectatorScratchPs, true);
            clients.Add(new(slot, archiveClientGenerations[slot],
                ArchiveImage(archiveStateScratch_, slot, mem.Bytes(client + (uint)GC.sess_cs, GL.clientState_s.Size)),
                exists ? ArchiveImage(archivePlayerStateScratch_, slot, mem.Bytes(SpectatorScratchPs, GL.playerState_s.Size)) : null));
            capturedBytes += GL.clientState_s.Size + (exists ? GL.playerState_s.Size : 0) + 64;
            var blobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            // The per-recipient blobs exist for SV_BuildClientSnapshot of that recipient; a test client is never
            // sent a snapshot (SV_SendClientMessages 0069c8e0), so it has none.
            // A recipient whose live snapshot was built in this SV_SendClientMessages has them already (sentExtensions_).
            var sent = sentExtensions_[slot];
            if (!svs_clients[slot].bIsTestClient)
            foreach (var (id, build) in snapshotExtensions)
            {
                byte[]? blob = id switch
                {
                    PlayerPresentationExtension => BuildArchivedPlayerPresentation(slot),
                    MovementEntityStateExtension => BuildMovementEntityStates(slot, includeSelf: true),
                    MissileStateExtension => BuildMissileStates(slot, includeSelf: true),
                    _ => sent is not null ? sent.GetValueOrDefault(id) : build(slot),
                };
                if (blob is not null)
                {
                    capturedBytes += blob.Length + System.Text.Encoding.UTF8.GetByteCount(id) + 16;
                    if (capturedBytes > T6SnapshotArchive.FrameByteLimit) return;
                    blobs.Add(id, blob);
                }
            }
            extensions.Add(slot, blobs);
        }
        mem.Bytes(T6GameMemory.Level(GL.level_locals_t.matchState), GL.MatchState.Size).CopyTo(archiveMatchStateScratch_);
        snapshotArchive.Add(new(svs_time, archiveMatchStateScratch_, clients.ToArray(), extensions));
    }
}
