using System.Buffers.Binary;
using System.Buffers;
using Ferrite.Managed;
using T6.Content;

internal static class SourceReadCommand
{
    public static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "ferrite-t6-source-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        int checks = 0;
        void Check(bool value, string name) { if (!value) throw new Exception(name); ++checks; }
        bool Throws<T>(Action action) where T : Exception
        { try { action(); return false; } catch (T) { return true; } }
        try
        {
            byte[] packBytes = new byte[65536];
            void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(packBytes.AsSpan(at), value);
            U32(0, 0x4950414b); U32(4, 0x50000); U32(12, 2);
            U32(16, 1); U32(20, 2048); U32(24, 16); U32(28, 1);
            U32(32, 2); U32(36, 32768); U32(40, 32768);
            BinaryPrimitives.WriteUInt64LittleEndian(packBytes.AsSpan(2048), 1);
            U32(2056, 0); U32(2060, 256);
            for (int i = 0; i < 8; ++i)
            {
                int at = 32768 + i * 256;
                U32(at, 0x01000000); U32(at + 4, 4);
                packBytes[at + 128] = (byte)i;
                packBytes[at + 129] = 37; packBytes[at + 130] = 71; packBytes[at + 131] = 255;
            }
            string path = Path.Combine(root, "fixture.ipak"); File.WriteAllBytes(path, packBytes);
            using var pack = T6IPak.Open("fixture", path) ?? throw new Exception("fixture failed to open");
            var work = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int repeat = 0; repeat < 100; ++repeat)
                {
                    byte[] output = new byte[4];
                    pack.ReadImageData((uint)(32768 + i * 256), output, 256);
                    if (!output.SequenceEqual(new byte[] { (byte)i, 37, 71, 255 }))
                        throw new Exception("concurrent positional request bytes changed");
                }
            })).ToArray();
            Task.WaitAll(work); Check(true, "independent concurrent windows");
            Check(pack.PeakRetainedReadBytes > 0 && pack.PeakRetainedReadBytes <= T6IPak.MaximumConcurrentReads * 0x40000,
                "retained windows obey source job/byte bound");
            Check(Throws<T6SourceReadCapacityException>(() => pack.ReadImageData(32768, new byte[4], 256, 0x3ffff)),
                "budget rejects before window allocation");
            Check(Throws<InvalidDataException>(() => pack.ReadImageData(65530, new byte[4], 256)), "DATA end offset bound");
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Check(Throws<OperationCanceledException>(() => pack.ReadImageData(32768, new byte[4], 256, 0x40000, cancellation.Token)),
                "cancelled request does not allocate or produce");
            var retry = new byte[4]; pack.ReadImageData(32768, retry, 256);
            Check(retry.SequenceEqual(new byte[] { 0, 37, 71, 255 }), "cancel does not poison next context");
            pack.Dispose();
            Check(Throws<ObjectDisposedException>(() => pack.ReadImageData(32768, new byte[4], 256)), "retired pack rejects new consumer");
            string truncated = Path.Combine(root, "truncated.ipak"); File.WriteAllBytes(truncated, packBytes[..33000]);
            using var shortPack = T6IPak.Open("short", truncated)!;
            Check(Throws<InvalidDataException>(() => shortPack.ReadImageData(32768, new byte[4], 256)), "short physical read is corrupt authoritative data");
            U32(32768, 0x20000000); string malformed = Path.Combine(root, "malformed.ipak"); File.WriteAllBytes(malformed, packBytes);
            using var badPack = T6IPak.Open("bad", malformed)!;
            Check(Throws<InvalidDataException>(() => badPack.ReadImageData(32768, new byte[4], 256)), "malformed command count bounded");
            // Hold real source admission leases deterministically; no sleeps, synthetic
            // I/O callbacks, extra pool, or assumption that the scheduler overlaps requests.
            using var retiring = T6IPak.Open("retiring", path)!;
            var leases = Enumerable.Range(0, T6IPak.MaximumConcurrentReads).Select(_ => retiring.AcquireRead()).ToArray();
            T6IPakReadPressureException pressure;
            try { using var rejected = retiring.AcquireRead(); throw new Exception("ninth source lease was admitted"); }
            catch (T6IPakReadPressureException occupied) { pressure = occupied; }
            Check(!pressure.CapacityChanged.IsCompleted, "occupied source capacity is a pending transition");
            leases[0].Dispose();
            Check(pressure.CapacityChanged.IsCompletedSuccessfully, "lease retirement wakes source pressure consumer");
            using var replacement = retiring.AcquireRead();
            Check(true, "pressure retirement permits one retry without intrinsic failure");
            // Double retirement must not create an extra available slot.
            leases[0].Dispose();
            Check(Throws<T6IPakReadPressureException>(() => retiring.AcquireRead()), "lease retirement is idempotent");
            retiring.Dispose();
            Check(!retiring.ReadHandleClosed, "pack retirement retains handle for outstanding read leases");
            Check(Throws<ObjectDisposedException>(() => retiring.AcquireRead()), "retired admission owner rejects new lease");
            foreach (var lease in leases) lease.Dispose();
            Check(!retiring.ReadHandleClosed, "last replacement lease retains retired handle");
            replacement.Dispose();
            Check(retiring.ReadHandleClosed, "final outstanding lease closes retired physical handle");

            using var pinnedPack = T6IPak.Open("pinned", path)!;
            using var pin = pinnedPack.RetainSelection();
            var pinnedReads = new T6IPak.ReadLease[T6IPak.MaximumConcurrentReads];
            for (int i = 0; i < pinnedReads.Length; ++i)
            {
                Check(pin.TryAcquireRead(out var admitted, out _, out _), "retained selection admits active read");
                pinnedReads[i] = admitted!;
            }
            Check(!pin.TryAcquireRead(out var ninth, out long pressureRevision, out var capacityReady) && ninth == null,
                "ninth pinned attempt returns readiness without an active window");
            Check(!capacityReady!.IsCompleted, "pinned source capacity stays pending without a polling worker");
            pinnedPack.Dispose();
            Check(!pinnedPack.ReadHandleClosed, "registry retirement cannot close pinned source");
            Check(Throws<ObjectDisposedException>(() => pinnedPack.RetainSelection()), "retired source rejects a fresh pin");
            pinnedReads[0].Dispose();
            Check(capacityReady.IsCompletedSuccessfully, "real reader retirement completes retained-source readiness");
            Check(pin.TryAcquireRead(out var resumed, out long nextRevision, out _) && nextRevision > pressureRevision,
                "exact old selection resumes after unmount with advanced capacity revision");
            using (resumed)
            {
                var original = new byte[4];
                pin.Read(resumed!, 32768, original, 256, new byte[0x40000], default);
                Check(original.SequenceEqual(new byte[] { 0, 37, 71, 255 }), "retained unmounted selection reads its original physical owner");
                using var otherPack = T6IPak.Open("other-owner", path)!;
                using var wrongLease = otherPack.AcquireRead();
                Check(Throws<InvalidOperationException>(() => pin.Read(wrongLease, 32768, new byte[4], 256, new byte[0x40000], default)),
                    "selected pin rejects an admitted reader from another pack owner");
            }
            foreach (var reader in pinnedReads) reader.Dispose();
            Check(!pinnedPack.ReadHandleClosed, "queued pin retains file after active windows drain");
            pin.Dispose(); pin.Dispose();
            Check(pinnedPack.ReadHandleClosed, "last source pin closes file exactly once after all reads drain");

            string loose = Path.Combine(root, "fixture.iwi");
            byte[] looseBytes = Enumerable.Range(0, 713).Select(n => (byte)n).ToArray();
            File.WriteAllBytes(loose, looseBytes);
            Check(Throws<T6SourceReadCapacityException>(() => T6ImageSource.ReadLooseIwi(loose, 712)),
                "loose source rejects insufficient budget before allocation");
            Check(T6ImageSource.ReadLooseIwi(loose, 713).SequenceEqual(looseBytes), "loose source exact budget preserves bytes");
            Check(Throws<OperationCanceledException>(() => T6ImageSource.ReadLooseIwi(loose, 713, cancellation.Token)),
                "cancelled loose source request does not allocate");
            Check(T6ImageSource.ReadLooseIwi(loose, 713).SequenceEqual(looseBytes), "loose cancellation leaves next request usable");

            byte[] alphaOnly = [17, 91];
            byte[] alphaDestination = Enumerable.Repeat((byte)255, 8).ToArray();
            T6ImagePixels.ToRgba8(T6ImagePixels.A8Unorm, alphaOnly, 2, 1, alphaDestination.AsSpan());
            Check(alphaDestination.SequenceEqual(new byte[] { 0, 0, 0, 17, 0, 0, 0, 91 }),
                "caller-owned decoded storage preserves A8 zero RGB channels");
            Check(Throws<OperationCanceledException>(() => T6ImagePixels.ToRgba8(
                T6ImagePixels.Bc1Unorm, new byte[8], 4, 4, new byte[64].AsSpan(), cancellation.Token)),
                "cancelled caller-owned BC conversion rejects before work");
            foreach (int format in new[] { T6ImagePixels.Bc1Unorm, T6ImagePixels.Bc2Unorm,
                T6ImagePixels.Bc3Unorm, T6ImagePixels.Bc5Unorm })
            {
                int inputBytes = checked((int)T6ImagePixels.CardMemoryForMip(format, 5, 7));
                byte[] source = Enumerable.Range(0, inputBytes).Select(i => (byte)(i * 19)).ToArray();
                byte[] callerDestination = new byte[5 * 7 * 4];
                T6ImagePixels.ToRgba8(format, source, 5, 7, callerDestination.AsSpan());
                Check(callerDestination.SequenceEqual(T6ImagePixels.ToRgba8(format, source, 5, 7)),
                    "caller-owned BC edge-block conversion preserves established bytes");
            }

            // This fixture owns its actual managed payload buffers. Production
            // bridge acceptance separately proves the native allocator/module lease.
            var documentResource = new DocumentFixtureResource();
            byte[] rgba = [0, 37, 71, 255];
            ReadOnlyMemory<byte> staleDocument;
            using (var document = T6RetainedTextureDocument.Encode(1, 1, false, [[rgba]], documentResource))
            {
                Check(document.Bytes.Span.SequenceEqual(T6ContentPlugin.WriteTextureDocument(new T6DecodedImage(1, 1, rgba))),
                    "owned 2D TJ01 document is byte-exact with established writer");
                Check(documentResource.LiveBytes == document.Bytes.Length, "document allocation charges exact encoded wire size");
                staleDocument = document.Bytes;
            }
            Check(documentResource.LiveBytes == 0, "document release retires its actual fixture payload owner");
            Check(Throws<ObjectDisposedException>(() => { _ = staleDocument.Span.Length; }),
                "retired document view cannot access released storage");
            byte[][] fullFaces = Enumerable.Range(0, 6).Select(face => Enumerable.Repeat((byte)(face * 29), 16).ToArray()).ToArray();
            byte[][] smallFaces = Enumerable.Range(0, 6).Select(face => new byte[] { (byte)face, 1, 2, 255 }).ToArray();
            var cubeMips = new[] { fullFaces.Select(face => (ReadOnlyMemory<byte>)face).ToArray(),
                smallFaces.Select(face => (ReadOnlyMemory<byte>)face).ToArray() };
            using (var document = T6RetainedTextureDocument.Encode(2, 2, true, cubeMips, documentResource))
                Check(document.Bytes.Span.SequenceEqual(T6ContentPlugin.WriteCubeTextureDocument(new T6DecodedCube(2, fullFaces, [fullFaces, smallFaces]))),
                    "owned cube TJ01 preserves established face/mip order and wire bytes");
            Check(documentResource.LiveBytes == 0, "cube document release retires its encoded owner");
            documentResource.Refuse = true;
            Check(Throws<ExternalContentSourceCapacityException>(() =>
                T6RetainedTextureDocument.Encode(1, 1, false, [[rgba]], documentResource)),
                "actual encoded allocation refusal prevents document publication");
            Check(documentResource.LiveBytes == 0, "encoded refusal leaves no fixture payload owner");

            var profile = new T6ContentLoadingProfile();
            using (profile.Bind()) { using (T6ContentLoadingProfile.Measure("owned-read", 17)) { } }
            Check(profile.Report().Contains("calls:1,bytes:17"), "profile aggregates owned source phase");
            profile.Clear(); Check(!profile.Report().Contains("owned-read"), "profile reset retains no old scope metrics");
            Console.WriteLine($"source-read: {checks} checks passed; 800 concurrent positional requests byte-exact");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { Directory.Delete(root, true); }
    }

    sealed class DocumentFixtureResource : IExternalContentSourceResource
    {
        internal int LiveBytes;
        internal bool Refuse;
        public IMemoryOwner<byte> Allocate(int bytes, ExternalContentSourceAllocationClass allocationClass)
        {
            if (Refuse) throw new ExternalContentSourceCapacityException();
            if (allocationClass != ExternalContentSourceAllocationClass.Encoded) throw new Exception("document requested wrong allocation class");
            var buffer = new Buffer(this, bytes);
            LiveBytes += bytes;
            return buffer;
        }
        sealed class Buffer(DocumentFixtureResource owner, int length) : MemoryManager<byte>
        {
            byte[]? data = new byte[length];
            public override Span<byte> GetSpan() => data ?? throw new ObjectDisposedException(nameof(Buffer));
            public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException("Fixture does not export pointers");
            public override void Unpin() => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref data, null) != null) owner.LiveBytes -= length;
            }
        }
    }
}
