using System.Buffers.Binary;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// Direct texture loads (docs/direct_asset_load_api.md 12.1): a GfxImage's authored subresources are written straight
/// into the engine's runtime texture destinations, in the authored format (BC stays BC, every created mip level is
/// kept), with no BC decode, no TJ01 document and no intermediate image buffer.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Fastfile pixels (the zone's recorded load def data, an immutable array): each subresource is copied once into
/// its destination. The fastfile walk is face-major, mip-0-first, which is the engine's region order.</item>
/// <item>IPAK parts and loose IWI files: the IWI is smallest level first, the faces of a level consecutive, after a
/// 0x40-byte header. <see cref="IwiScatterOutput"/> maps every byte of that stream onto (region, offset) as it is
/// produced: raw commands and loose reads go straight to the destinations, LZO commands decode through a cache-resident
/// <see cref="DecompressionWindow"/> (LZO1X reads its own output; staging may be write-combined) and are then flushed.
/// The header is checked against the plan before any pixel byte is placed; levels the texture does not create are
/// dropped.</item>
/// <item>What the runtime layout cannot take is refused at planning (the neutral path serves it): sRGB, A8 and
/// R16G16B16A16_FLOAT IWI images, volumes, cube level mismatches, and formats this device does not sample.</item>
/// </list>
/// </remarks>
internal static class T6DirectTexture
{
    /// <summary>The runtime format of a DXGI format retail creates, or null when it has no direct form.</summary>
    internal static RuntimeTextureFormat? RuntimeFormat(int dxgi) => dxgi switch
    {
        T6ImagePixels.R8G8B8A8Unorm => RuntimeTextureFormat.Rgba8,
        T6ImagePixels.Bc1Unorm => RuntimeTextureFormat.Bc1,
        T6ImagePixels.Bc2Unorm => RuntimeTextureFormat.Bc2,
        T6ImagePixels.Bc3Unorm => RuntimeTextureFormat.Bc3,
        T6ImagePixels.Bc5Unorm => RuntimeTextureFormat.Bc5,
        _ => null,
    };

    /// <summary>The source a plan selected; it holds no database view (pixels are an immutable array or a pinned file).</summary>
    internal sealed class Selection : IDisposable
    {
        internal required string Name { get; init; }
        internal required bool Cube { get; init; }
        internal required int Width { get; init; }
        internal required int Height { get; init; }
        internal required int Dxgi { get; init; }
        internal required int Levels { get; init; }
        // Fastfile pixels.
        internal T6AuthoredImage? Fastfile { get; init; }
        // An IPAK part.
        internal T6IPak.SourcePin? Pack { get; set; }
        internal uint Offset { get; init; }
        internal uint CompressedBytes { get; init; }
        internal int IwiBytes { get; init; }
        // A loose images/<name>.iwi.
        internal FileStream? Loose { get; set; }

        public void Dispose()
        {
            Pack?.Dispose();
            Pack = null;
            Loose?.Dispose();
            Loose = null;
        }
    }

    /// <summary>The runtime descriptor of a selection, or null when the runtime layout cannot take it.</summary>
    internal static TextureRuntimeDesc? Describe(Selection selection, DirectLoadCapabilities capabilities)
    {
        if (RuntimeFormat(selection.Dxgi) is not { } format || !capabilities.Admits(format)) return null;
        if (selection.Width <= 0 || selection.Height <= 0 || selection.Levels <= 0) return null;
        return selection.Cube
            ? TextureRuntimeDesc.Cube(format, (uint)selection.Width, (uint)selection.Levels)
            : TextureRuntimeDesc.Texture2D(format, (uint)selection.Width, (uint)selection.Height, (uint)selection.Levels);
    }

    /// <summary>Fastfile pixels: one copy per subresource, straight into its destination.</summary>
    internal static void WriteFastfile(T6AuthoredImage image, in TextureRuntimeDesc desc, DirectAssetWriter writer)
    {
        for (int face = 0; face < image.Faces; ++face)
            for (int level = 0; level < image.Levels; ++level)
            {
                if (writer.IsCancelled) throw new OperationCanceledException();
                ReadOnlySpan<byte> source = image.Subresource(level, face).Span;
                DirectRegion destination = writer.Subresource((uint)level, (uint)face);
                if (destination.IsDiscarded) continue;
                TextureRows.Write(destination, source, 0);
                writer.MarkWritten(RuntimeTextureLayout.RegionIndex(desc, (uint)level, (uint)face), 0, source.Length);
            }
    }

    /// <summary>
    /// Maps the IWI byte stream onto the runtime regions. Offsets are IWI file offsets; commands may arrive in any
    /// order (each carries its output offset) and split rows anywhere.
    /// </summary>
    internal ref struct IwiScatterOutput : IIPakOutput
    {
        readonly DirectAssetWriter writer_;
        readonly TextureRuntimeDesc desc_;
        readonly Selection selection_;
        readonly uint size_;
        readonly byte[] header_;
        int headerBytes_;
        (long Offset, long Length, int Region)[]? segments_;

        internal IwiScatterOutput(DirectAssetWriter writer, in TextureRuntimeDesc desc, Selection selection, int iwiBytes)
        {
            writer_ = writer;
            desc_ = desc;
            selection_ = selection;
            size_ = (uint)iwiBytes;
            header_ = new byte[T6Iwi.HeaderSize];
            headerBytes_ = 0;
            segments_ = null;
        }

        public readonly uint Size => size_;

        public void Raw(uint output, ReadOnlySpan<byte> source) => Place(output, source);

        public uint Lzo(uint output, ReadOnlySpan<byte> source)
        {
            // Decoded in a cache-resident window (the window may hold the command's whole output), then placed.
            int room = (int)Math.Min(size_ - output, (uint)DecompressionWindow.MaximumBytes);
            Span<byte> window = DecompressionWindow.Acquire(room);
            int produced = T6Lzo1x.Decompress(source, window);
            Place(output, window[..produced]);
            return (uint)produced;
        }

        void Place(long offset, ReadOnlySpan<byte> bytes)
        {
            if (writer_.IsCancelled) throw new OperationCanceledException();
            // The header precedes every pixel byte in the file; the first command(s) write it.
            if (offset < T6Iwi.HeaderSize)
            {
                int take = (int)Math.Min(bytes.Length, T6Iwi.HeaderSize - offset);
                bytes[..take].CopyTo(header_.AsSpan((int)offset));
                headerBytes_ = Math.Max(headerBytes_, (int)offset + take);
                bytes = bytes[take..];
                offset += take;
                if (headerBytes_ == T6Iwi.HeaderSize && segments_ == null) segments_ = Segments();
            }
            if (bytes.IsEmpty) return;
            var segments = segments_ ?? throw new InvalidDataException(
                $"image '{selection_.Name}': IWI pixels arrive before its header");
            foreach (var (start, length, region) in segments)
            {
                long end = start + length;
                if (offset + bytes.Length <= start || offset >= end) continue;
                long from = Math.Max(offset, start), to = Math.Min(offset + bytes.Length, end);
                ReadOnlySpan<byte> part = bytes.Slice((int)(from - offset), (int)(to - from));
                DirectRegion destination = writer_.Region(region);
                if (destination.IsDiscarded) continue;
                TextureRows.Write(destination, part, from - start);
                writer_.MarkWritten(region, from - start, part.Length);
            }
        }

        // The header is checked against the plan, then every created (level, face) range of the file names a region.
        readonly (long, long, int)[] Segments()
        {
            var iwi = T6Iwi.ParseHeader(header_, (int)size_);
            if (iwi.IsVolume || iwi.IsCube != selection_.Cube || iwi.Width != selection_.Width ||
                iwi.Height != selection_.Height || iwi.Dxgi != selection_.Dxgi)
                throw new InvalidDataException($"image '{selection_.Name}': IWI header {iwi.Width}x{iwi.Height} format " +
                    $"0x{iwi.Format:x2} does not match the planned {selection_.Width}x{selection_.Height} DXGI {selection_.Dxgi}");
            int levels = (iwi.Flags & T6Iwi.FlagNoMips) != 0 ? 1 : T6AuthoredImage.FullChain(iwi.Width, iwi.Height);
            if (levels != (int)desc_.MipCount || levels > iwi.LevelCount)
                throw new InvalidDataException($"image '{selection_.Name}': the IWI creates {levels} levels, the plan {desc_.MipCount}");
            int faces = selection_.Cube ? 6 : 1;
            var segments = new (long, long, int)[levels * faces];
            int index = 0;
            for (int level = 0; level < levels; ++level)
                for (int face = 0; face < faces; ++face)
                {
                    var (offset, length) = iwi.MipFaceRange(level, face);
                    int region = RuntimeTextureLayout.RegionIndex(desc_, (uint)level, (uint)face);
                    if ((ulong)length != RuntimeTextureLayout.Subresource(desc_, region).Bytes)
                        throw new InvalidDataException($"image '{selection_.Name}': IWI level {level} is {length} bytes");
                    segments[index++] = (offset, length, region);
                }
            return segments;
        }

        /// <summary>Every byte of the file was produced (the IWI walk ends exactly at the file size).</summary>
        internal readonly void Finish()
        {
            if (segments_ == null) throw new InvalidDataException($"image '{selection_.Name}': the IWI header was never produced");
        }
    }

    /// <summary>An IPAK part: the pack's windows and commands, executed into the scatter output.</summary>
    internal static void WritePack(Selection selection, in TextureRuntimeDesc desc, DirectAssetWriter writer,
        CancellationToken cancellation)
    {
        var pack = selection.Pack ?? throw new InvalidOperationException("Selection has no pack");
        T6IPak.ReadLease? lease;
        // Every pack read context is busy: wait until one is released (a bounded set of 8 contexts, each held only
        // while a read runs) and ask again. The wait is notified by the release, never polled.
        while (!pack.TryAcquireRead(out lease, out _, out var ready))
            ready!.Wait(cancellation);
        using (lease)
        {
            pack.ValidateRetainedRead(lease!, selection.Offset, selection.CompressedBytes);
            byte[] window = System.Buffers.ArrayPool<byte>.Shared.Rent(0x40000);
            try
            {
                var output = new IwiScatterOutput(writer, desc, selection, selection.IwiBytes);
                pack.Read(lease!, selection.Offset, ref output, selection.CompressedBytes, window.AsSpan(0, 0x40000), cancellation);
                output.Finish();
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(window); }
        }
    }

    /// <summary>A loose IWI: read in windows straight into the scatter output.</summary>
    internal static void WriteLoose(Selection selection, in TextureRuntimeDesc desc, DirectAssetWriter writer,
        CancellationToken cancellation)
    {
        FileStream file = selection.Loose ?? throw new InvalidOperationException("Selection has no loose file");
        if (file.Length != selection.IwiBytes) throw new InvalidDataException($"loose IWI '{selection.Name}' changed size");
        var output = new IwiScatterOutput(writer, desc, selection, selection.IwiBytes);
        byte[] window = System.Buffers.ArrayPool<byte>.Shared.Rent(0x40000);
        try
        {
            for (long offset = 0; offset < selection.IwiBytes;)
            {
                cancellation.ThrowIfCancellationRequested();
                int count = (int)Math.Min(0x40000, selection.IwiBytes - offset);
                int read = RandomAccess.Read(file.SafeFileHandle, window.AsSpan(0, count), offset);
                if (read <= 0) throw new InvalidDataException($"loose IWI '{selection.Name}' is short");
                output.Raw((uint)offset, window.AsSpan(0, read));
                offset += read;
            }
            output.Finish();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(window); }
    }
}

public sealed partial class T6ImageSource
{
    /// <summary>
    /// Selects the authored source of a live image for a direct load (under the provider's gate): fastfile pixels, the
    /// pack that places its part, or the loose IWI. Null when retail has no pixels for it (the default texture). The
    /// planned levels and format come from the image and its load def; an IWI's header is checked when it is read.
    /// </summary>
    internal T6DirectTexture.Selection? SelectDirect(XAssetDatabase database, string imageName, bool cube)
    {
        string bare = imageName.StartsWith(',') ? imageName[1..] : imageName;
        var asset = database.Find(XAssetType.Image, bare)
            ?? throw new InvalidDataException($"image '{bare}' is not registered");
        var memory = database.Memory;
        uint image = asset.Header;
        byte mapType = memory.U8(image + L.GfxImage.mapType);
        if (mapType == 4 || (mapType == 5) != cube) return null; // volumes and kind mismatches keep the neutral path
        var load = database.TextureLoad(image)
            ?? throw new InvalidDataException($"image '{bare}' has no load def recorded by Load_Texture");
        int width = memory.U16(image + L.GfxImage.width), height = memory.U16(image + L.GfxImage.height);
        if (load.Data.Length != 0)
        {
            T6AuthoredImage authored;
            try
            {
                authored = T6AuthoredImage.FromFastfile(bare, mapType, width, height, load.Format, load.Flags,
                    load.LevelCount, load.Data);
            }
            catch (NotSupportedException) { return null; }
            return new T6DirectTexture.Selection
            {
                Name = bare, Cube = cube, Width = width, Height = height, Dxgi = authored.Dxgi,
                Levels = authored.Levels, Fastfile = authored,
            };
        }
        if (T6AuthoredImage.IsSrgb(load.Format)) return null;
        int levels = (load.Flags & T6Iwi.FlagNoMips) != 0 ? 1 : T6AuthoredImage.FullChain(width, height);
        if (memory.U8(image + L.GfxImage.streaming) != 0 && memory.U8(image + L.GfxImage.streamedPartCount) != 0)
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
                    return new T6DirectTexture.Selection
                    {
                        Name = bare, Cube = cube, Width = width, Height = height, Dxgi = load.Format, Levels = levels,
                        Pack = placed.RetainSelection(), Offset = offset, CompressedBytes = size,
                        IwiBytes = checked((int)outputBytes),
                    };
            }
        }
        string path = Path.Combine(installRoot_, "images", bare + ".iwi");
        if (!File.Exists(path)) return null; // Image_AssignDefaultTexture: the neutral path serves the default
        var loose = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
        return new T6DirectTexture.Selection
        {
            Name = bare, Cube = cube, Width = width, Height = height, Dxgi = load.Format, Levels = levels,
            Loose = loose, IwiBytes = checked((int)loose.Length),
        };
    }
}
