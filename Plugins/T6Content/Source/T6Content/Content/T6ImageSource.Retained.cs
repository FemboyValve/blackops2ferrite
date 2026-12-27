using System.Buffers;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

public sealed partial class T6ImageSource
{
    // Invoked under the provider's selection gate. No database/zone/header view
    // escapes: execution retains original pixels or an exact opened file owner.
    internal RetainedImage PrepareRetained(XAssetDatabase database, string imageName,
        ExternalContentSourceContext context, ulong maximumInputBytes, CancellationToken cancellation)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException($"image '{bare}' is not registered");
        var memory = database.Memory;
        uint image = asset.Header;
        var recorded = database.TextureLoad(image)
            ?? throw new InvalidDataException($"image '{bare}' has no recorded load def");
        var selection = new RetainedImage(bare, memory.U8(image + L.GfxImage.mapType),
            memory.U16(image + L.GfxImage.width), memory.U16(image + L.GfxImage.height),
            recorded.Format, recorded.Flags);
        try
        {
            if (recorded.Data.Length != 0)
            {
                CheckSourceInput((ulong)recorded.Data.Length, maximumInputBytes);
                selection.Embedded = context.Resource.Allocate(recorded.Data.Length,
                    ExternalContentSourceAllocationClass.Temporary);
                for (int cursor = 0; cursor < recorded.Data.Length;)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int bytes = Math.Min(1 << 20, recorded.Data.Length - cursor);
                    recorded.Data.AsSpan(cursor, bytes).CopyTo(selection.Embedded.Memory.Span.Slice(cursor, bytes));
                    cursor += bytes;
                }
                selection.InputBytes = recorded.Data.Length;
                return selection;
            }
            if (memory.U8(image + L.GfxImage.streaming) != 0 &&
                memory.U8(image + L.GfxImage.streamedPartCount) != 0)
            {
                uint part = image + L.GfxImage.streamedParts;
                uint imageHash = memory.U32(image + L.GfxImage.hash);
                uint partHash = memory.U32(part + L.GfxStreamedPartInfo.hash);
                uint outputBytes = memory.U32(part + L.GfxStreamedPartInfo.levelCountAndSize) >> 4;
                lock (packLock_)
                {
                    T6IPak? placed = null;
                    uint offset = 0, size = 0;
                    foreach (var pak in slots_)
                    {
                        if (pak == null || placed != null && placed.Priority >= pak.Priority) continue;
                        if (!pak.TryFind(imageHash, partHash, out uint candidateOffset, out uint candidateSize)) continue;
                        placed = pak; offset = candidateOffset; size = candidateSize;
                    }
                    if (placed != null && size != 0 && offset != 0)
                    {
                        CheckSourceInput(outputBytes, maximumInputBytes);
                        selection.Pack = placed.RetainSelection();
                        selection.Offset = offset; selection.CompressedBytes = size;
                        selection.InputBytes = checked((int)outputBytes);
                        return selection;
                    }
                }
            }
            string path = Path.Combine(installRoot_, "images", bare + ".iwi");
            try
            {
                selection.Loose = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 1, FileOptions.RandomAccess);
                CheckSourceInput((ulong)selection.Loose.Length, maximumInputBytes);
                selection.InputBytes = checked((int)selection.Loose.Length);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return selection;
        }
        catch { selection.Dispose(); throw; }
    }

    static void CheckSourceInput(ulong bytes, ulong maximumInputBytes)
    {
        if (bytes > maximumInputBytes || bytes > int.MaxValue)
            throw new T6SourceInputCapacityException(bytes);
    }

    internal sealed class RetainedImage(string name, byte mapType, int width, int height,
        int format, byte flags) : IDisposable
    {
        internal readonly string Name = name;
        internal readonly byte MapType = mapType, Flags = flags;
        internal readonly int Width = width, Height = height, Format = format;
        internal IMemoryOwner<byte>? Embedded;
        internal T6IPak.SourcePin? Pack;
        internal FileStream? Loose;
        internal uint Offset, CompressedBytes;
        internal int InputBytes;
        internal bool Missing => Embedded == null && Pack == null && Loose == null;

        internal ExternalContentSourceFileAdmission RegisterNative(IExternalContentSourceIo io)
        {
            if (Pack != null) return Pack.RegisterNative(io);
            FileStream file = Loose ?? throw new InvalidOperationException("Image has no selected file");
            bool added = false;
            try
            {
                file.SafeFileHandle.DangerousAddRef(ref added);
                return io.RegisterSelectedFile(file.SafeFileHandle.DangerousGetHandle());
            }
            finally { if (added) file.SafeFileHandle.DangerousRelease(); }
        }

        internal void Read(Span<byte> destination, Span<byte> window, T6IPak.ReadLease? readLease,
            CancellationToken cancellation)
        {
            if (destination.Length != InputBytes) throw new InvalidDataException("Selected image input size changed");
            if (Pack != null)
            {
                Pack.Read(readLease ?? throw new InvalidOperationException("Pack read was not admitted"),
                    Offset, destination, CompressedBytes, window, cancellation);
                return;
            }
            FileStream file = Loose ?? throw new InvalidOperationException("Image has no retained file");
            int read = 0;
            while (read != destination.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                int count = RandomAccess.Read(file.SafeFileHandle, destination[read..], read);
                if (count == 0) throw new InvalidDataException($"Selected loose image '{Name}' is short");
                read += count;
            }
            if (file.Length != InputBytes) throw new InvalidDataException($"Selected loose image '{Name}' changed size");
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref Embedded, null)?.Dispose();
            Interlocked.Exchange(ref Pack, null)?.Dispose();
            Interlocked.Exchange(ref Loose, null)?.Dispose();
        }
    }
}

internal sealed class T6SourceInputCapacityException(ulong requiredBytes)
    : Exception("Selected source input exceeds caller capacity")
{ internal ulong RequiredBytes { get; } = requiredBytes; }
