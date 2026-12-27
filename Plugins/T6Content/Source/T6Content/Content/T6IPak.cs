using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using Ferrite.Managed;

namespace T6.Content;

/// <summary>
/// Where an image's decoded bytes go. The command walk is the same for every output: <see cref="SpanOutput"/> is the
/// whole IWI in one buffer; a direct load (T6DirectTexture) scatters raw commands straight into engine destinations and
/// decodes LZO commands through a cache-resident window (LZO1X reads its own output, write-combined memory must never be
/// read).
/// </summary>
internal interface IIPakOutput
{
    /// <summary>The image (IWI) size: every command's output must stay inside it.</summary>
    uint Size { get; }
    void Raw(uint output, ReadOnlySpan<byte> source);
    /// <summary>Decompresses one LZO command whose output starts at <paramref name="output"/>; returns its size.</summary>
    uint Lzo(uint output, ReadOnlySpan<byte> source);
}

/// <summary>The whole image in one buffer (the IWI the neutral path decodes).</summary>
internal ref struct SpanOutput(Span<byte> destination) : IIPakOutput
{
    readonly Span<byte> destination_ = destination;
    public readonly uint Size => (uint)destination_.Length;
    public readonly void Raw(uint output, ReadOnlySpan<byte> source) => source.CopyTo(destination_[(int)output..]);
    public readonly uint Lzo(uint output, ReadOnlySpan<byte> source) => (uint)T6Lzo1x.Decompress(source, destination_[(int)output..]);
}

/// <summary>One registered retail image pack (<c>IPakLoadedPackfile</c>, 0x6c bytes in retail).</summary>
/// <remarks>
/// Evidence: E:\GitHub\BlackOps2\Game\Client\Executable\modules\ipak_pc\ipak_client.cpp (IPak_AddPackfile t6mp
/// 0x006ddfc0, IPak_ReadImageData t6mp 0x00785320) and Engine\Modules\ipak_game.obj_8523e5a4\source.cpp
/// (IPak_BuildAdjacencyInfo server 0x008265b0); structs IPakHeader/IPakSection/IPakIndexEntry/IPakLoadedPackfile in
/// Engine\Include\ghidra_types.h.
/// </remarks>
internal sealed class T6IPak : IDisposable
{
    const uint Magic = 0x4950414b;          // 'KAPI' little-endian (IPak_AddPackfile)
    const int HeaderBlockSize = 0x800;      // retail reads the whole 0x800-byte block (sections @0x10)
    const int ReadWindow = 0x40000;         // s_ipakReadBuf (t6mp 0x03a6f790), 256 KiB
    const int ChunkHeaderSize = 0x80;       // IPakDataChunkHeader: countAndOffset + commands[31]

    readonly FileStream file_;
    readonly SafeFileHandle readHandle_;
    readonly Dictionary<ulong, (uint Offset, uint Size)> index_;
    // Independent requests retain one bounded window each, never a shared file cursor.
    readonly object lifetime_ = new();
    int activeReads_;
    int retainedPins_;
    bool disposed_;
    long readCapacityRevision_;
    TaskCompletionSource? readCapacityChanged_;
    internal bool ReadHandleClosed { get { lock (lifetime_) return readHandle_.IsClosed; } }
    internal const int MaximumConcurrentReads = 8;
    internal int PeakRetainedReadBytes { get; private set; }

    internal sealed class ReadLease(T6IPak owner) : IDisposable
    {
        T6IPak? owner_ = owner;
        internal bool BelongsTo(T6IPak expected) => ReferenceEquals(Volatile.Read(ref owner_), expected);
        internal void Read(uint offset, Span<byte> destination, uint compressedSize,
            Span<byte> window, CancellationToken cancellation)
        {
            var output = new SpanOutput(destination);
            Read(offset, ref output, compressedSize, window, cancellation);
        }
        internal void Read<TOutput>(uint offset, ref TOutput output, uint compressedSize,
            Span<byte> window, CancellationToken cancellation) where TOutput : IIPakOutput, allows ref struct
        {
            T6IPak current = Volatile.Read(ref owner_) ?? throw new ObjectDisposedException(nameof(ReadLease));
            current.ReadImageDataCore(offset, ref output, compressedSize, window, cancellation);
        }
        public void Dispose()
        {
            var released = Interlocked.Exchange(ref owner_, null);
            if (released is null) return;
            TaskCompletionSource? changed;
            lock (released.lifetime_)
            {
                --released.activeReads_;
                ++released.readCapacityRevision_;
                changed = released.readCapacityChanged_;
                released.readCapacityChanged_ = null;
                released.CloseIfDrainedLocked();
            }
            // Complete outside the owner lock; consumers can retry admission after this transition.
            changed?.TrySetResult();
        }
    }

    // A queued source selection pins its exact pack independently of the eight
    // active read windows. Removing the pack's registry slot cannot redirect it.
    internal sealed class SourcePin(T6IPak owner) : IDisposable
    {
        T6IPak? owner_ = owner;
        internal ExternalContentSourceFileAdmission RegisterNative(IExternalContentSourceIo io)
        {
            T6IPak current = Volatile.Read(ref owner_) ?? throw new ObjectDisposedException(nameof(SourcePin));
            bool pinned = false;
            try
            {
                current.readHandle_.DangerousAddRef(ref pinned);
                return io.RegisterSelectedFile(current.readHandle_.DangerousGetHandle());
            }
            finally { if (pinned) current.readHandle_.DangerousRelease(); }
        }
        internal void ValidateRetainedRead(ReadLease lease, uint offset, uint bytes)
        {
            T6IPak current = Volatile.Read(ref owner_) ?? throw new ObjectDisposedException(nameof(SourcePin));
            if (!lease.BelongsTo(current)) throw new InvalidOperationException("Read belongs to a different selected pack");
            if (offset < current.DataOffset || (ulong)offset + bytes > (ulong)current.DataOffset + current.DataSize)
                throw new InvalidDataException("Selected image span exceeds its authenticated pack section");
        }
        internal void Read(ReadLease lease, uint offset, Span<byte> destination,
            uint compressedSize, Span<byte> window, CancellationToken cancellation)
        {
            var output = new SpanOutput(destination);
            Read(lease, offset, ref output, compressedSize, window, cancellation);
        }
        internal void Read<TOutput>(ReadLease lease, uint offset, ref TOutput output,
            uint compressedSize, Span<byte> window, CancellationToken cancellation) where TOutput : IIPakOutput, allows ref struct
        {
            T6IPak current = Volatile.Read(ref owner_) ?? throw new ObjectDisposedException(nameof(SourcePin));
            if (!lease.BelongsTo(current)) throw new InvalidOperationException("Read lease does not belong to selected pack");
            lease.Read(offset, ref output, compressedSize, window, cancellation);
        }
        internal bool TryAcquireRead(out ReadLease? lease, out long revision, out Task? readiness)
        {
            T6IPak current = Volatile.Read(ref owner_) ?? throw new ObjectDisposedException(nameof(SourcePin));
            lock (current.lifetime_)
            {
                if (!ReferenceEquals(Volatile.Read(ref owner_), current))
                    throw new ObjectDisposedException(nameof(SourcePin));
                revision = current.readCapacityRevision_;
                if (current.activeReads_ == MaximumConcurrentReads)
                {
                    current.readCapacityChanged_ ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    readiness = current.readCapacityChanged_.Task;
                    lease = null;
                    return false;
                }
                lease = new ReadLease(current);
                ++current.activeReads_;
                current.PeakRetainedReadBytes = Math.Max(current.PeakRetainedReadBytes, current.activeReads_ * ReadWindow);
                readiness = null;
                return true;
            }
        }
        public void Dispose()
        {
            T6IPak? current = Interlocked.Exchange(ref owner_, null);
            if (current is null) return;
            lock (current.lifetime_)
            { --current.retainedPins_; current.CloseIfDrainedLocked(); }
        }
    }

    internal SourcePin RetainSelection()
    {
        lock (lifetime_)
        {
            ObjectDisposedException.ThrowIf(disposed_, this);
            ++retainedPins_;
            try { return new SourcePin(this); }
            catch { --retainedPins_; throw; }
        }
    }

    void CloseIfDrainedLocked()
    {
        if (disposed_ && activeReads_ == 0 && retainedPins_ == 0) file_.Dispose();
    }

    internal ReadLease AcquireRead()
    {
        lock (lifetime_)
        {
            ObjectDisposedException.ThrowIf(disposed_, this);
            if (activeReads_ == MaximumConcurrentReads)
            {
                readCapacityChanged_ ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                throw new T6IPakReadPressureException(readCapacityRevision_, readCapacityChanged_.Task);
            }
            var lease = new ReadLease(this);
            ++activeReads_;
            PeakRetainedReadBytes = Math.Max(PeakRetainedReadBytes, activeReads_ * ReadWindow);
            return lease;
        }
    }

    public string Name { get; }
    public string Path { get; }
    public int Priority { get; }
    public uint DataOffset { get; }
    public uint DataSize { get; }
    public int IndexCount => index_.Count;

    T6IPak(string name, string path, FileStream file, int priority, uint dataOffset, uint dataSize,
        Dictionary<ulong, (uint, uint)> index)
    {
        Name = name;
        Path = path;
        file_ = file;
        readHandle_ = file.SafeFileHandle;
        Priority = priority;
        DataOffset = dataOffset;
        DataSize = dataSize;
        index_ = index;
    }

    /// <summary>
    /// Retail IPak_AddPackfile for a file that exists: returns null when retail returns -1 (the open fails, i.e. the
    /// file does not exist), -2 (short header read), -4 (version high half != 0x0005) or -7 (INDEX has no entries);
    /// throws where retail Com_Error(ERR_FATAL)s (-3 bad magic, -5 no DATA, -6 no INDEX).
    /// </summary>
    public static T6IPak? Open(string name, string path)
    {
        if (!File.Exists(path))
            return null;
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
        try
        {
            var header = new byte[HeaderBlockSize];
            if (ReadAt(file, 0, header) != HeaderBlockSize)
            {
                file.Dispose();
                return null; // -2
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
                throw new InvalidDataException($"ipak file does not contain a valid header: {path}");
            if ((BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) & 0xffff0000) != 0x50000)
            {
                file.Dispose();
                return null; // -4
            }

            // Retail scans every section (the 0x800 block holds at most 127) and keeps the LAST type-1 (INDEX) and
            // the LAST type-2 (DATA).
            int sectionCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            if (sectionCount < 0 || 0x10 + (long)sectionCount * 16 > HeaderBlockSize)
                throw new InvalidDataException($"ipak section count {sectionCount} exceeds the header block: {path}");
            int indexAt = -1;
            int dataAt = -1;
            for (int i = 0; i < sectionCount; ++i)
            {
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x10 + i * 16));
                if (type == 1)
                    indexAt = 0x10 + i * 16;
                else if (type == 2)
                    dataAt = 0x10 + i * 16;
            }
            if (dataAt < 0)
                throw new InvalidDataException($"ipak does not contain a DATA section: {path}");
            if (indexAt < 0)
                throw new InvalidDataException($"ipak does not contain an INDEX section: {path}");
            uint indexOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(indexAt + 4));
            uint indexItems = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(indexAt + 12));
            if (indexItems == 0)
            {
                file.Dispose();
                return null; // -7
            }
            uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(dataAt + 4));
            uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(dataAt + 8));

            // s_ipakPriorities is the one-entry table {"textures", 1}, compared (I_stricmp) against the name as given.
            int priority = string.Equals(name, "textures", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            return new T6IPak(name, path, file, priority, dataOffset, dataSize, ReadIndex(file, path, indexOffset, indexItems));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // INDEX section: itemCount x IPakIndexEntry {u64 key; u32 offset; u32 size}. IPak_BuildAdjacencyInfo merge-joins
    // the key-sorted image list against the entries in file order, so the entries must be sorted by key (unsigned,
    // hi dword = image hash, lo dword = part hash) for retail to find them; that is verified here. With duplicate keys
    // the join stops at the first entry whose key is not below the image key, i.e. the first duplicate wins.
    static Dictionary<ulong, (uint, uint)> ReadIndex(FileStream file, string path, uint offset, uint count)
    {
        long bytes = (long)count * 16;
        if (bytes > int.MaxValue)
            throw new InvalidDataException($"ipak INDEX section too large: {path}");
        var raw = new byte[bytes];
        if (ReadAt(file, offset, raw) != raw.Length)
            throw new InvalidDataException($"ipak INDEX section truncated: {path}");
        var index = new Dictionary<ulong, (uint, uint)>((int)count);
        ulong previous = 0;
        for (int i = 0; i < count; ++i)
        {
            var e = raw.AsSpan(i * 16, 16);
            ulong key = BinaryPrimitives.ReadUInt64LittleEndian(e);
            if (i > 0 && key < previous)
                throw new InvalidDataException($"ipak INDEX is not sorted by key at entry {i}: {path}");
            previous = key;
            index.TryAdd(key, (BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), BinaryPrimitives.ReadUInt32LittleEndian(e[12..])));
        }
        return index;
    }

    /// <summary>Looks up the INDEX entry of an image part (key hi = GfxImage.hash, lo = streamedParts[0].hash).</summary>
    public bool TryFind(uint imageHash, uint partHash, out uint fileOffset, out uint compressedSize)
    {
        if (index_.TryGetValue(((ulong)imageHash << 32) | partHash, out var entry))
        {
            // IPak_BuildAdjacencyInfo: part.offset = pak.data.offset + entry.offset;
            // part.size (28 bits) = entry.size & 0x0fffffff.
            fileOffset = DataOffset + entry.Offset;
            compressedSize = entry.Size & 0x0fffffff;
            return true;
        }
        fileOffset = 0;
        compressedSize = 0;
        return false;
    }


    /// <summary>
    /// <see cref="ReadImageData"/> with retail's result: false when the pack data could not be read or decoded
    /// (a short read, an I/O error, or commands outside their buffers). Image_LoadFromIPak then returns false and
    /// Image_LoadFromFileInternal falls back to the loose images\&lt;name&gt;.iwi (ipak_client.cpp:572-575, 639).
    /// Cancellation and the temporary-byte capacity limit still throw: they are the caller's limits, not pack data.
    /// </summary>
    public bool TryReadImageData(uint offset, byte[] dst, uint compressedSize,
        ulong maximumTemporaryBytes = ReadWindow, CancellationToken cancellationToken = default)
    {
        try
        {
            ReadImageData(offset, dst, compressedSize, maximumTemporaryBytes, cancellationToken);
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return false;
        }
    }
    
    /// <summary>
    /// Retail IPak_ReadImageData (t6mp 0x00785320): reads <paramref name="compressedSize"/> bytes of chunks from the
    /// file-absolute <paramref name="offset"/> in 256 KiB windows aligned to 32 KiB and executes their commands into
    /// <paramref name="dst"/>. Retail returns false on a short read (the image then falls back to the loose file);
    /// here a short read, or any command that would read or write outside its buffers, is corrupt data and throws.
    /// </summary>
    public void ReadImageData(uint offset, byte[] dst, uint compressedSize,
        ulong maximumTemporaryBytes = ReadWindow, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dst);
        cancellationToken.ThrowIfCancellationRequested();
        if (maximumTemporaryBytes < ReadWindow) throw new T6SourceReadCapacityException(ReadWindow);
        if ((ulong)offset + compressedSize > (ulong)DataOffset + DataSize || offset < DataOffset)
            throw new InvalidDataException($"ipak image span exceeds DATA section: {Path}");
        using var lease = AcquireRead();
        using var retained = T6ContentLoadingProfile.Retain(ReadWindow);
        var window = new byte[ReadWindow];
        var output = new SpanOutput(dst);
        ReadImageDataCore(offset, ref output, compressedSize, window, cancellationToken);
    }

    void ReadImageDataCore<TOutput>(uint offset, ref TOutput dst, uint compressedSize,
        Span<byte> window, CancellationToken cancellationToken) where TOutput : IIPakOutput, allows ref struct
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (window.Length < ReadWindow) throw new T6SourceReadCapacityException(ReadWindow);
        if ((ulong)offset + compressedSize > (ulong)DataOffset + DataSize || offset < DataOffset)
            throw new InvalidDataException($"ipak image span exceeds DATA section: {Path}");
        long windowBase = offset & 0xffff8000;
        long roundedEnd = ((long)offset + 0x7fff + compressedSize) & ~0x7fffL;
        int totalSpan = checked((int)(roundedEnd - windowBase));
        uint windowCount = ((uint)totalSpan + 0x3ffff) >> 0x12;
        int firstInWindow = (int)(offset - windowBase);
        int remaining = firstInWindow + (int)compressedSize;
        for (int windowIdx = 0; windowIdx < (int)windowCount; ++windowIdx)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int spanLeft = totalSpan + windowIdx * -0x40000;
            int toRead = spanLeft < 0x40000 ? spanLeft : 0x40000;
            int limit;
            int startInBuf;
            if (windowIdx == 0)
            {
                limit = 0x40000 - firstInWindow;
                startInBuf = firstInWindow;
                if ((int)compressedSize <= limit)
                    limit = (int)compressedSize;
            }
            else
            {
                remaining -= 0x40000;
                windowBase += 0x40000;
                limit = remaining < 0x40000 ? remaining : 0x40000;
                startInBuf = 0;
            }

            int readSize = (toRead + 0x7fff) & unchecked((int)0xffff8000);
            if (ReadAt(file_, windowBase, window[..readSize], cancellationToken) != readSize)
                throw new InvalidDataException($"ipak read of {readSize} bytes at {windowBase:X} is short: {Path}");

            DecodeRetainedWindow(ref dst, window, limit, startInBuf, readSize, windowBase, Path, cancellationToken);
        }
    }

    internal static void DecodeRetainedWindow(Span<byte> dst, ReadOnlySpan<byte> window, int limit,
        int startInBuf, int readSize, long windowBase, string path, CancellationToken cancellationToken)
    {
        var output = new SpanOutput(dst);
        DecodeRetainedWindow(ref output, window, limit, startInBuf, readSize, windowBase, path, cancellationToken);
    }

    internal static void DecodeRetainedWindow<TOutput>(ref TOutput dst, ReadOnlySpan<byte> window, int limit,
        int startInBuf, int readSize, long windowBase, string path, CancellationToken cancellationToken)
        where TOutput : IIPakOutput, allows ref struct
    {
        uint dstSize = dst.Size;
        uint cursor = 0;
        while ((int)cursor < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int chunkAt = (int)cursor + startInBuf;
            if (chunkAt + ChunkHeaderSize > readSize)
                throw new InvalidDataException($"ipak chunk header at {windowBase + chunkAt:X} crosses the read window: {path}");
            var chunk = window.Slice(chunkAt, ChunkHeaderSize);
            uint countAndOffset = BinaryPrimitives.ReadUInt32LittleEndian(chunk);
            uint cmdCount = countAndOffset >> 24;
            if (cmdCount > 31)
                throw new InvalidDataException($"ipak chunk at {windowBase + chunkAt:X} has {cmdCount} commands (max 31): {path}");
            uint walk = cursor + ChunkHeaderSize;
            uint output = countAndOffset & 0xffffff;
            // IPak_GetChunkCommandSource (t6mp 0x007852a0): payload start + sum of the sizes of the earlier commands.
            int source = chunkAt + ChunkHeaderSize;
            for (uint cmd = 0; cmd < cmdCount; ++cmd)
            {
                uint word = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(4 + (int)cmd * 4)..]);
                uint cmdSize = word & 0xffffff;
                uint cmdType = word >> 24;
                if (cmdType == 0 || cmdType == 1)
                {
                    if (source + (long)cmdSize > readSize)
                        throw new InvalidDataException($"ipak chunk command at {windowBase + source:X} crosses the read window: {path}");
                    var src = window.Slice(source, (int)cmdSize);
                    if (output > dstSize)
                        throw new InvalidDataException($"ipak chunk output offset {output} exceeds the image size {dstSize}: {path}");
                    if (cmdType == 0)
                    {
                        if (cmdSize > dstSize - output)
                            throw new InvalidDataException($"ipak raw command overruns the image size {dstSize}: {path}");
                        dst.Raw(output, src);
                        output += cmdSize;
                    }
                    else
                    {
                        using (T6ContentLoadingProfile.Measure("ipak-lzo", (long)cmdSize))
                            output += dst.Lzo(output, src);
                    }
                }
                // No else: retail skips any other command type, advancing the walk only (packs pad with 0xcf).
                source += (int)cmdSize;
                walk += cmdSize;
            }
            cursor = (walk + 0x7f) & 0xffffff80;
        }
    }

    static int ReadAt(FileStream file, long offset, Span<byte> buffer, CancellationToken cancellationToken = default)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n;
            using (T6ContentLoadingProfile.Measure("ipak-positional-read", buffer.Length - total))
                n = RandomAccess.Read(file.SafeFileHandle, buffer[total..], checked(offset + total));
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    public void Dispose()
    {
        lock (lifetime_)
        {
            if (disposed_) return;
            disposed_ = true;
            CloseIfDrainedLocked();
        }
    }
}

// This notification stays source-owned. A parallel provider bridge must propagate its
// completion explicitly before using this source admission owner across provider jobs.
internal sealed class T6IPakReadPressureException(long capacityRevision, Task capacityChanged)
    : Exception("IPAK read contexts are temporarily occupied")
{
    public long CapacityRevision { get; } = capacityRevision;
    public Task CapacityChanged { get; } = capacityChanged;
}

internal sealed class T6SourceReadCapacityException(ulong requiredBytes) : Exception("Source read temporary-byte capacity exceeded")
{ public ulong RequiredBytes { get; } = requiredBytes; }
