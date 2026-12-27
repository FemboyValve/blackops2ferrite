using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace T6.Content.Loader;

/// <summary>
/// The decompressed byte stream of a retail PC T6 client fastfile (<c>TAff0100</c>/<c>TAffu100</c>, version 0x93).
/// Ports t6mp's ValidateFileHeader (005e8460), the auth-header initialiser (the .conceal body behind 0047cdb0),
/// DB_GetStreamIV (005579e0), DB_UpdateStreamIVTable (00587e60), DB_CryptAndHashBlock (004fb590),
/// DB_DecompressIOStream (005077f0) and DB_LoadXFileData (00500300). Blocks are consumed strictly in file order:
/// global block <c>n</c> belongs to stream <c>n % 4</c>, exactly as retail's tail cursor walks them. Each of the
/// four streams has disjoint IV table slots (<c>(k * 4 + w) % 800 == w (mod 4)</c>), so a lookahead reader and four
/// per-stream workers decrypt, hash and inflate blocks in parallel ahead of the consumer.
/// </summary>
public sealed class FastFileStream : IDisposable
{
    public const uint Version = 0x93;
    const int NumStreams = 4;
    const int AuthHeaderSize = 0x12c;
    const int IvTableEntries = 800;
    const int IvEntrySize = 0x14;
    const int DecompressedBlockSize = 0x8000;
    const int MaxCompressedBlockSize = 0x80000;
    const int PipelineRingSize = 64;
    const int PipelineRingMask = PipelineRingSize - 1;

    // t6mp auth initialiser: the static 256-bit key it installs through DB_SetFastfileKey (004aee50).
    static ReadOnlySpan<byte> FastfileKey =>
    [
        0x64, 0x1d, 0x8a, 0x2f, 0xe3, 0x1d, 0x3a, 0xa6, 0x36, 0x22, 0xbb, 0xc9, 0xce, 0x85, 0x87, 0x22,
        0x9d, 0x42, 0xb0, 0xf8, 0xed, 0x9b, 0x92, 0x41, 0x30, 0xbf, 0x88, 0xb6, 0x5e, 0xdc, 0x50, 0xbe,
    ];

    readonly record struct CompressedBlock(long Index, byte[]? Data, int Size, bool IsEof, ExceptionDispatchInfo? Error);

    struct ReadySlot
    {
        public long BlockIndex;
        public byte[]? Buffer;
        public int Length;
        public bool IsEof;
        public ExceptionDispatchInfo? Error;
    }

    readonly Stream file_;
    readonly bool encrypted_;
    readonly byte[] ivTable_ = new byte[IvTableEntries * IvEntrySize];
    readonly int[] streamIvCounter_ = new int[NumStreams];
    readonly byte[][] checksums_ = [new byte[20], new byte[20], new byte[20], new byte[20]];
    readonly T6ContentLoadingProfile? profile_;

    readonly ReadySlot[] ring_ = new ReadySlot[PipelineRingSize];
    readonly object ringGate_ = new();
    readonly SemaphoreSlim ringFree_ = new(PipelineRingSize, PipelineRingSize);
    readonly Channel<CompressedBlock>[] streamChannels_ = new Channel<CompressedBlock>[NumStreams];
    readonly CancellationTokenSource cts_ = new();
    readonly Task readerTask_;
    readonly Task[] workerTasks_ = new Task[NumStreams];

    byte[]? currentBuffer_;
    int decompressedAvail_, decompressedOffset_;
    long consumeIndex_;
    bool hasHeldSlot_, exhausted_, disposed_;

    public string ZoneName { get; }
    public long ConsumedBytes { get; private set; }

    FastFileStream(Stream file, string zoneName, bool encrypted)
    {
        file_ = file;
        ZoneName = zoneName;
        encrypted_ = encrypted;
        profile_ = T6ContentLoadingProfile.Current;
        InitAuth();
        for (int i = 0; i < PipelineRingSize; ++i)
            ring_[i].BlockIndex = -1;
        for (int w = 0; w < NumStreams; ++w)
        {
            streamChannels_[w] = Channel.CreateBounded<CompressedBlock>(new BoundedChannelOptions(PipelineRingSize / NumStreams)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
            int streamId = w;
            workerTasks_[w] = Task.Run(() => WorkerLoop(streamId));
        }
        readerTask_ = Task.Run(ReaderLoop);
    }

    /// <summary>Opens a fastfile. <paramref name="zoneName"/> is the bare zone name retail passes as the load name.</summary>
    public static FastFileStream Open(string path, string? zoneName = null)
    {
        zoneName ??= Path.GetFileNameWithoutExtension(path);
        var file = File.OpenRead(path);
        try
        {
            Span<byte> header = stackalloc byte[12];
            file.ReadExactly(header);
            bool encrypted;
            if (header[..8].SequenceEqual("TAff0100"u8))
                encrypted = true;
            else if (header[..8].SequenceEqual("TAffu100"u8))
                encrypted = false;
            else if (header[..8].SequenceEqual("TAsvu100"u8))
                throw new InvalidDataException($"Fastfile for zone '{zoneName}' is a dedicated-server zone (file not supported)");
            else
                throw new InvalidDataException($"Fastfile for zone '{zoneName}' is corrupt or unreadable.");
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            if (version != Version)
                throw new InvalidDataException(version < Version
                    ? $"Fastfile for zone '{zoneName}' is out of date (version {version}, expecting {Version})"
                    : $"Fastfile for zone '{zoneName}' is newer than client executable (version {version}, expecting {Version})");
            // Retail advances the cursor by the auth initialiser's return value on both magics; the header content
            // (PHEEBs71 magic, zone name, unverified signature) only feeds DB_AuthHeadersAllValid's report flags.
            byte[] auth = new byte[AuthHeaderSize];
            file.ReadExactly(auth);
            return new FastFileStream(file, zoneName, encrypted);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // The auth initialiser's IV seeding: every dword of the 16000-byte table is one zone-name byte repeated four
    // times, the cursor wrapping to the start at the terminating NUL (name copied with I_strncpyz(.., 0x20)).
    void InitAuth()
    {
        byte[] name = new byte[0x20];
        int length = Math.Min(ZoneName.Length, 0x1f);
        for (int i = 0; i < length; ++i)
            name[i] = (byte)ZoneName[i];
        int p = 0;
        for (int i = 0; i < ivTable_.Length; i += 4)
        {
            if (name[p] == 0)
                p = 0;
            ivTable_[i] = ivTable_[i + 1] = ivTable_[i + 2] = ivTable_[i + 3] = name[p];
            ++p;
        }
        for (int i = 0; i < NumStreams; ++i)
            streamIvCounter_[i] = 1;
    }

    void ReaderLoop()
    {
        using var profileBinding = profile_?.Bind();
        CancellationToken token = cts_.Token;
        long index = 0;
        byte[] sizeBytes = new byte[4];
        try
        {
            while (!token.IsCancellationRequested)
            {
                ringFree_.Wait(token);
                // AdvanceRead (t6mp 004beba0): the file streams through a 0x80000-byte ring that starts at file offset 0.
                // A size dword that would straddle the end of the ring is not read there; the cursor restarts at the
                // ring's start, i.e. the next 0x80000 file boundary. Block data itself may wrap and stays contiguous.
                long ringOffset = file_.Position % MaxCompressedBlockSize;
                if (ringOffset + 4 > MaxCompressedBlockSize)
                    file_.Position += MaxCompressedBlockSize - ringOffset;
                if (file_.ReadAtLeast(sizeBytes, 4, throwOnEndOfStream: false) < 4)
                {
                    PublishSlot(index, null, 0, isEof: true, error: null);
                    return;
                }
                int size = BinaryPrimitives.ReadInt32LittleEndian(sizeBytes);
                int which = (int)(index % NumStreams);
                if (size == 0)
                {
                    // DB_DecompressIOStream: an empty block produces no data, no decrypt, no hash.
                    streamChannels_[which].Writer.WriteAsync(new CompressedBlock(index, null, 0, false, null), token).AsTask().GetAwaiter().GetResult();
                    ++index;
                    continue;
                }
                if (size < 0 || size > MaxCompressedBlockSize)
                {
                    var err = ExceptionDispatchInfo.Capture(new FastFileException($"fastfile block {index} has invalid size {size}"));
                    PublishSlot(index, null, 0, isEof: false, error: err);
                    return;
                }
                byte[] compressed = ArrayPool<byte>.Shared.Rent(size);
                try
                {
                    using (T6ContentLoadingProfile.Measure("zone-block-read", size))
                        file_.ReadExactly(compressed.AsSpan(0, size));
                    streamChannels_[which].Writer.WriteAsync(new CompressedBlock(index, compressed, size, false, null), token).AsTask().GetAwaiter().GetResult();
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(compressed);
                    throw;
                }
                ++index;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PublishSlot(index, null, 0, isEof: false, error: ExceptionDispatchInfo.Capture(ex));
        }
        finally
        {
            for (int w = 0; w < NumStreams; ++w)
                streamChannels_[w].Writer.TryComplete();
        }
    }

    void WorkerLoop(int which)
    {
        using var profileBinding = profile_?.Bind();
        CancellationToken token = cts_.Token;
        var reader = streamChannels_[which].Reader;
        try
        {
            while (reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out CompressedBlock block))
                {
                    if (block.Size == 0)
                    {
                        PublishSlot(block.Index, null, 0, isEof: false, error: null);
                        continue;
                    }
                    byte[] compressed = block.Data!;
                    byte[]? decompressed = null;
                    try
                    {
                        if (encrypted_)
                        {
                            using (T6ContentLoadingProfile.Measure("zone-block-auth", block.Size))
                            {
                                // DB_GetStreamIV then DB_CryptAndHashBlock: Salsa20/20 with an 8-byte nonce, SHA-1 over the plaintext.
                                int idx = ((streamIvCounter_[which] - 1) * NumStreams + which) % IvTableEntries;
                                Salsa20.Transform(FastfileKey, ivTable_.AsSpan(idx * IvEntrySize, 8), compressed.AsSpan(0, block.Size));
                                SHA1.HashData(compressed.AsSpan(0, block.Size), checksums_[which]);
                                // DB_LoadXFileData: mix this block's SHA-1 into the next IV of its stream.
                                int nextIdx = (streamIvCounter_[which] * NumStreams + which) % IvTableEntries;
                                var entry = ivTable_.AsSpan(nextIdx * IvEntrySize, IvEntrySize);
                                for (int i = 0; i < IvEntrySize; ++i)
                                    entry[i] ^= checksums_[which][i];
                                ++streamIvCounter_[which];
                            }
                        }
                        decompressed = ArrayPool<byte>.Shared.Rent(DecompressedBlockSize);
                        int total = 0;
                        using (T6ContentLoadingProfile.Measure("zone-block-inflate", block.Size))
                        using (var input = new MemoryStream(compressed, 0, block.Size, writable: false))
                        using (var inflate = new DeflateStream(input, CompressionMode.Decompress))
                        {
                            int read;
                            while (total < DecompressedBlockSize && (read = inflate.Read(decompressed, total, DecompressedBlockSize - total)) != 0)
                                total += read;
                        }
                        PublishSlot(block.Index, decompressed, total, isEof: false, error: null);
                        decompressed = null;
                    }
                    catch (Exception ex)
                    {
                        if (decompressed is not null)
                            ArrayPool<byte>.Shared.Return(decompressed);
                        PublishSlot(block.Index, null, 0, isEof: false, error: ExceptionDispatchInfo.Capture(ex));
                        return;
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(compressed);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            while (reader.TryRead(out CompressedBlock leftover))
                if (leftover.Data is not null) ArrayPool<byte>.Shared.Return(leftover.Data);
        }
    }

    void PublishSlot(long blockIndex, byte[]? buffer, int length, bool isEof, ExceptionDispatchInfo? error)
    {
        lock (ringGate_)
        {
            if (disposed_)
            {
                if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer);
                return;
            }
            ref ReadySlot slot = ref ring_[blockIndex & PipelineRingMask];
            slot.BlockIndex = blockIndex;
            slot.Buffer = buffer;
            slot.Length = length;
            slot.IsEof = isEof;
            slot.Error = error;
            Monitor.PulseAll(ringGate_);
        }
    }

    /// <summary>DB_LoadXFileData: copies exactly <paramref name="destination"/>.Length bytes.</summary>
    public void Read(Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            EnsureBlock();
            int chunk = Math.Min(destination.Length, decompressedAvail_);
            currentBuffer_.AsSpan(decompressedOffset_, chunk).CopyTo(destination);
            destination = destination[chunk..];
            decompressedOffset_ += chunk;
            decompressedAvail_ -= chunk;
            ConsumedBytes += chunk;
        }
    }

    /// <summary>CopyFromDecompressBufferNullTerminal: copies bytes up to and including the terminating NUL.</summary>
    public int ReadNullTerminated(List<byte> destination)
    {
        int copied = 0;
        while (true)
        {
            EnsureBlock();
            ReadOnlySpan<byte> avail = currentBuffer_.AsSpan(decompressedOffset_, decompressedAvail_);
            int nul = avail.IndexOf((byte)0);
            if (nul >= 0)
            {
                int take = nul + 1;
                for (int i = 0; i < take; ++i)
                    destination.Add(avail[i]);
                decompressedOffset_ += take;
                decompressedAvail_ -= take;
                ConsumedBytes += take;
                return copied + take;
            }
            for (int i = 0; i < avail.Length; ++i)
                destination.Add(avail[i]);
            decompressedOffset_ += avail.Length;
            decompressedAvail_ = 0;
            ConsumedBytes += avail.Length;
            copied += avail.Length;
        }
    }

    /// <summary>Zero-allocation CopyFromDecompressBufferNullTerminal: copies directly into <paramref name="destination"/> up to and including NUL.</summary>
    public int ReadNullTerminated(Span<byte> destination)
    {
        int copied = 0;
        while (true)
        {
            EnsureBlock();
            ReadOnlySpan<byte> avail = currentBuffer_.AsSpan(decompressedOffset_, decompressedAvail_);
            int nul = avail.IndexOf((byte)0);
            int take = nul >= 0 ? nul + 1 : avail.Length;
            if (copied + take > destination.Length)
                throw new ZoneMemoryException($"null-terminated string overflows destination ({copied + take} > {destination.Length})");
            avail[..take].CopyTo(destination.Slice(copied, take));
            decompressedOffset_ += take;
            decompressedAvail_ -= take;
            ConsumedBytes += take;
            copied += take;
            if (nul >= 0)
                return copied;
        }
    }

    /// <summary>True when every remaining block of every stream is the zero-sized terminator.</summary>
    public bool AtEnd()
    {
        if (decompressedAvail_ != 0)
            return false;
        while (!exhausted_ && decompressedAvail_ == 0)
            if (!NextBlock())
                return true;
        return decompressedAvail_ == 0;
    }

    void EnsureBlock()
    {
        while (decompressedAvail_ == 0)
            if (!NextBlock())
                throw new FastFileException($"fastfile stream for zone '{ZoneName}' exhausted");
    }

    bool NextBlock()
    {
        if (exhausted_)
            return false;
        if (currentBuffer_ is not null)
        {
            ArrayPool<byte>.Shared.Return(currentBuffer_);
            currentBuffer_ = null;
        }
        if (hasHeldSlot_)
        {
            hasHeldSlot_ = false;
            ringFree_.Release();
        }
        ReadySlot ready;
        lock (ringGate_)
        {
            ref ReadySlot slot = ref ring_[consumeIndex_ & PipelineRingMask];
            while (slot.BlockIndex != consumeIndex_)
            {
                if (disposed_)
                    throw new ObjectDisposedException(nameof(FastFileStream));
                Monitor.Wait(ringGate_);
            }
            ready = slot;
            slot.Buffer = null;
            slot.Error = null;
            slot.BlockIndex = -1;
        }
        ++consumeIndex_;
        if (ready.Error is not null)
        {
            exhausted_ = true;
            ringFree_.Release();
            ready.Error.Throw();
        }
        if (ready.IsEof)
        {
            exhausted_ = true;
            ringFree_.Release();
            return false;
        }
        if (ready.Length == 0)
        {
            if (ready.Buffer is not null)
                ArrayPool<byte>.Shared.Return(ready.Buffer);
            decompressedAvail_ = 0;
            decompressedOffset_ = 0;
            ringFree_.Release();
            return true;
        }
        currentBuffer_ = ready.Buffer;
        decompressedAvail_ = ready.Length;
        decompressedOffset_ = 0;
        hasHeldSlot_ = true;
        return true;
    }

    public void Dispose()
    {
        lock (ringGate_)
        {
            if (disposed_) return;
            disposed_ = true;
            Monitor.PulseAll(ringGate_);
        }
        cts_.Cancel();
        for (int w = 0; w < NumStreams; ++w)
            streamChannels_[w].Writer.TryComplete();
        try { readerTask_.Wait(); } catch { }
        for (int w = 0; w < NumStreams; ++w)
            try { workerTasks_[w].Wait(); } catch { }
        lock (ringGate_)
        {
            for (int i = 0; i < PipelineRingSize; ++i)
            {
                if (ring_[i].Buffer is { } buf)
                {
                    ArrayPool<byte>.Shared.Return(buf);
                    ring_[i].Buffer = null;
                }
            }
        }
        if (currentBuffer_ is not null)
        {
            ArrayPool<byte>.Shared.Return(currentBuffer_);
            currentBuffer_ = null;
        }
        ringFree_.Dispose();
        cts_.Dispose();
        file_.Dispose();
    }
}

public sealed class FastFileException(string message) : Exception(message);

/// <summary>The eSTREAM ECRYPT Salsa20/20 reference as t6mp links it (005081a0, 00539d60, 006d6060, 007fe6e0).</summary>
internal static class Salsa20
{
    public static void Transform(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, Span<byte> data)
    {
        Span<uint> input = stackalloc uint[16];
        ReadOnlySpan<byte> sigma = "expand 32-byte k"u8;
        input[0] = BinaryPrimitives.ReadUInt32LittleEndian(sigma);
        input[5] = BinaryPrimitives.ReadUInt32LittleEndian(sigma[4..]);
        input[10] = BinaryPrimitives.ReadUInt32LittleEndian(sigma[8..]);
        input[15] = BinaryPrimitives.ReadUInt32LittleEndian(sigma[12..]);
        for (int i = 0; i < 4; ++i)
        {
            input[1 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key[(i * 4)..]);
            input[11 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key[(16 + i * 4)..]);
        }
        input[6] = BinaryPrimitives.ReadUInt32LittleEndian(iv);
        input[7] = BinaryPrimitives.ReadUInt32LittleEndian(iv[4..]);
        input[8] = 0;
        input[9] = 0;
        Span<byte> block = stackalloc byte[64];
        Span<uint> x = stackalloc uint[16];
        for (int offset = 0; offset < data.Length; offset += 64)
        {
            input.CopyTo(x);
            for (int round = 20; round > 0; round -= 2)
            {
                QuarterRound(x, 0, 4, 8, 12);
                QuarterRound(x, 5, 9, 13, 1);
                QuarterRound(x, 10, 14, 2, 6);
                QuarterRound(x, 15, 3, 7, 11);
                QuarterRound(x, 0, 1, 2, 3);
                QuarterRound(x, 5, 6, 7, 4);
                QuarterRound(x, 10, 11, 8, 9);
                QuarterRound(x, 15, 12, 13, 14);
            }
            for (int i = 0; i < 16; ++i)
                BinaryPrimitives.WriteUInt32LittleEndian(block[(i * 4)..], x[i] + input[i]);
            if (++input[8] == 0)
                ++input[9];
            int count = Math.Min(64, data.Length - offset);
            for (int i = 0; i < count; ++i)
                data[offset + i] ^= block[i];
        }
    }

    static void QuarterRound(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= uint.RotateLeft(x[a] + x[d], 7);
        x[c] ^= uint.RotateLeft(x[b] + x[a], 9);
        x[d] ^= uint.RotateLeft(x[c] + x[b], 13);
        x[a] ^= uint.RotateLeft(x[d] + x[c], 18);
    }
}
