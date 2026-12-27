using System.Buffers;
using Ferrite.Managed;

namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    ulong sourceOperationGeneration_ = 1;
    TaskCompletionSource sourceOwnerChanged_ = new(TaskCreationOptions.RunContinuationsAsynchronously);

    Task ObserveSourceOwnerChange()
    { lock (handOverGate_) return sourceOwnerChanged_.Task; }

    // This completion only schedules notification continuations. The source
    // owner never invokes a consumer callback under provider/client locks.
    void PublishSourceOwnerChange()
    {
        TaskCompletionSource previous;
        lock (handOverGate_)
        {
            previous = sourceOwnerChanged_;
            sourceOwnerChanged_ = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        previous.TrySetResult();
    }

    public ExternalContentSourceOperation? PrepareSource(ExternalContentRequest request,
        ExternalContentCaptureKind kind, ExternalContentLimits limits, ExternalContentSourceContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(context);
        lock (gate_)
        {
            // World/model/material preparation still traverses mutable source graphs;
            // those families retain their established serialized lane.
            Target target = Classify(request);
            if (kind != ExternalContentCaptureKind.Content || target.Kind != TargetKind.Texture) return null;
            if (limits.MaxRecords == 0) throw new ExternalContentSourceCapacityException();
            IndexedAsset asset = textureIndex_[target.Key];
            return new TextureSourceOperation(this, request, limits, context, PreferredMap(asset),
                asset.Name, sourceOperationGeneration_, cubeTextures_.Contains(target.Key));
        }
    }

    sealed class TextureSourceOperation : ExternalContentSourceOperation
    {
        readonly ExternalContentRequest request;
        readonly ExternalContentLimits limits;
        readonly ExternalContentSourceContext context;
        readonly T6ContentPlugin provider;
        readonly string map, imageName;
        readonly ulong generation;
        T6ImageSource.RetainedImage? selection;
        readonly bool cube;
        readonly CancellationTokenSource cancellation;
        readonly object pressureGate = new();
        readonly List<Task> notifications;
        Task? pressureSource;
        Task? pressureCompletion;
        int executing, disposed, closing;
        NativeTextureRead? nativeRead;
        readonly IExternalContentSourceIoRetirementWake? retirementWake;

        internal TextureSourceOperation(T6ContentPlugin provider, ExternalContentRequest request,
            ExternalContentLimits limits, ExternalContentSourceContext context, string map,
            string imageName, ulong generation, bool cube) : base(context)
        {
            this.request = request; this.limits = limits; this.context = context;
            this.provider = provider; this.map = map; this.imageName = imageName;
            this.generation = generation; this.cube = cube;
            notifications = new(checked((int)context.MaximumSubscriptions));
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
            retirementWake = context.Io?.ReserveNotificationRetirement(_ => PublishReadiness());
        }

        public override ExternalContentSourceResult Execute(CancellationToken attemptCancellation)
        {
            if (Volatile.Read(ref closing) != 0 || Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(TextureSourceOperation));
            if (Interlocked.CompareExchange(ref executing, 1, 0) != 0)
                throw new InvalidOperationException("One source operation cannot execute simultaneous attempts");
            try
            {
                using var combined = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, attemptCancellation);
                return ExecuteCore(combined.Token);
            }
            catch (OperationCanceledException) { return Empty(12); }
            catch (CapacityException capacity)
            { return new(new(capacity.Status, OwnershipAuthoritative, capacity.Storage, capacity.RequiredInputBytes, capacity.RequiredOutputBytes), []); }
            catch (ExternalContentSourceCapacityException)
            { return Empty(cancellation.IsCancellationRequested || attemptCancellation.IsCancellationRequested ? 12U : StatusResourceCapacityExceeded); }
            catch (T6SourceReadCapacityException capacity)
            { return new(new(StatusResourceCapacityExceeded, OwnershipAuthoritative, StorageGenerated, capacity.RequiredBytes, 0), []); }
            catch (T6SourceInputCapacityException capacity)
            { return new(new(StatusInputCapacityExceeded, OwnershipAuthoritative, StorageGenerated, capacity.RequiredBytes, 0), []); }
            catch (Exception error)
            { ReportFailure(request, error); return Empty(StatusFailed); }
            finally { Volatile.Write(ref executing, 0); }
        }

        ExternalContentSourceResult ExecuteCore(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (selection == null)
            {
                ulong ownerRevision = ReadinessRevision;
                Task ownerChange = provider.ObserveSourceOwnerChange();
                try
                {
                    lock (provider.gate_)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!provider.started_ || provider.sourceOperationGeneration_ != generation)
                            return Empty(12);
                        provider.LoadZone(map);
                        if (provider.database_!.IsDefault(Loader.XAssetType.Image, imageName))
                            provider.defaultImageSubstitutions_.Add(imageName);
                        selection = provider.images_!.PrepareRetained(provider.database_, imageName, context, limits.MaxInputBytes, token);
                    }
                }
                catch (DeferredCaptureException)
                {
                    ArmPressure(ownerChange);
                    return new(new(StatusDeferred, OwnershipAuthoritative, StorageUnknown), [], readinessRevision: ownerRevision);
                }
            }
            if (selection.Missing) return new(NotFound, []);
            if ((ulong)selection.InputBytes > limits.MaxInputBytes)
                throw new CapacityException(StatusInputCapacityExceeded, StorageGenerated, (ulong)selection.InputBytes, 0);
            if (selection.Embedded == null && context.Io != null)
            {
                nativeRead ??= new NativeTextureRead(selection, context, PublishReadiness, ArmPressure, retirementWake!);
                ulong readRevision = ReadinessRevision;
                if (!nativeRead.Advance(token))
                    return new(new(StatusDeferred, OwnershipAuthoritative, StorageUnknown), [], readinessRevision: readRevision);
                return DecodeAndEncode(nativeRead.Input, token);
            }
            T6IPak.ReadLease? readLease = null;
            // Observe before checking capacity: a release before subscription
            // changes this revision and cannot be lost by the bridge.
            ulong observed = ReadinessRevision;
            if (selection.Pack != null && !selection.Pack.TryAcquireRead(out readLease, out _, out Task? ready))
            {
                ArmPressure(ready!);
                return new(new(StatusDeferred, OwnershipAuthoritative, StorageUnknown), [], readinessRevision: observed);
            }
            using (readLease)
            {
                IMemoryOwner<byte>? inputOwner = null;
                IMemoryOwner<byte>? window = null;
                try
                {
                    ReadOnlyMemory<byte> input;
                    if (selection.Embedded != null) input = selection.Embedded.Memory[..selection.InputBytes];
                    else
                    {
                        inputOwner = context.Resource.Allocate(selection.InputBytes, ExternalContentSourceAllocationClass.Temporary);
                        if (selection.Pack != null)
                            window = context.Resource.Allocate(0x40000, ExternalContentSourceAllocationClass.Temporary);
                        selection.Read(inputOwner.Memory.Span[..selection.InputBytes],
                            window == null ? Span<byte>.Empty : window.Memory.Span[..0x40000], readLease, token);
                        // Physical I/O is complete. Return its scarce window
                        // slot before conversion/document work continues.
                        window?.Dispose(); window = null;
                        readLease?.Dispose();
                        input = inputOwner.Memory[..selection.InputBytes];
                    }
                    token.ThrowIfCancellationRequested();
                    return DecodeAndEncode(input, token);
                }
                finally { window?.Dispose(); inputOwner?.Dispose(); }
            }
        }

        ExternalContentSourceResult DecodeAndEncode(ReadOnlyMemory<byte> input, CancellationToken token)
        {
            T6ImageSource.RetainedImage selection = this.selection ?? throw new InvalidOperationException();
            bool embedded = selection.Embedded != null;
            T6Iwi? iwi = embedded ? null : T6Iwi.Parse(input.Span);
            int width = iwi?.Width ?? selection.Width, height = iwi?.Height ?? selection.Height;
            int format = iwi?.Dxgi ?? selection.Format;
            if (embedded && !cube && selection.MapType != 3 && selection.MapType is not (4 or 5))
                throw new InvalidDataException("Selected fastfile image has an unsupported map type");
            if (cube ? selection.MapType != 5 || width != height || iwi != null && !iwi.IsCube
                : selection.MapType is 4 or 5 || iwi != null && (iwi.IsCube || iwi.IsVolume))
            {
                if (!cube) return new(NotFound, []);
                throw new InvalidDataException("Selected cube source has incompatible dimensions");
            }
            if (width <= 0 || height <= 0 || (ulong)width * (ulong)height > 268_435_456UL)
                throw new InvalidDataException("Selected image dimensions are invalid");
            if (iwi?.Format == 0x13 && ((width & 3) != 0 || (height & 3) != 0))
                throw new InvalidDataException("HDR IWI dimensions have no evidenced row layout");
            int levels = 1;
            if (cube)
            {
                if (iwi != null) levels = iwi.LevelCount;
                else if ((selection.Flags & 2) == 0) for (int dimension = 1; dimension < width; dimension *= 2) ++levels;
            }
            if (levels > 17) throw new InvalidDataException("Selected image mip table is too large");
            int faces = cube ? 6 : 1;
            int decodedBytes = 0;
            for (int level = 0; level < levels; ++level)
                decodedBytes = checked(decodedBytes + checked(Math.Max(1, width >> level) * Math.Max(1, height >> level) * 4 * faces));
            if ((ulong)decodedBytes > limits.MaxDecodedBytes)
                throw new CapacityException(StatusOutputCapacityExceeded, StorageGenerated, 0, (ulong)decodedBytes);
            CheckOutput((ulong)decodedBytes, limits, StorageGenerated, 0);
            using IMemoryOwner<byte> decoded = context.Resource.Allocate(decodedBytes, ExternalContentSourceAllocationClass.Decoded);
            var mips = new ReadOnlyMemory<byte>[levels][];
            int writeOffset = 0;
            for (int level = 0; level < levels; ++level)
            {
                mips[level] = new ReadOnlyMemory<byte>[faces];
                int bytes = checked(Math.Max(1, width >> level) * Math.Max(1, height >> level) * 4);
                for (int face = 0; face < faces; ++face)
                { mips[level][face] = decoded.Memory.Slice(writeOffset, bytes); writeOffset += bytes; }
            }
            int embeddedOffset = 0;
            for (int face = 0; face < faces; ++face)
                for (int level = 0; level < levels; ++level)
                {
                    token.ThrowIfCancellationRequested();
                    int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
                    ReadOnlySpan<byte> source;
                    if (iwi != null) source = cube ? iwi.MipFace(input.Span, level, face) : iwi.Mip0(input.Span);
                    else
                    {
                        int bytes = checked((int)T6ImagePixels.CardMemoryForMip(format, w, h));
                        if (embeddedOffset > input.Length - bytes) throw new InvalidDataException("Selected embedded mip chain is truncated");
                        source = input.Span.Slice(embeddedOffset, bytes); embeddedOffset += bytes;
                    }
                    // The memory owner supplies writable storage; readonly mip
                    // views are published only after the decoder completes.
                    int destinationOffset = 0;
                    for (int previous = 0; previous < level; ++previous)
                        destinationOffset += mips[previous].Sum(value => value.Length);
                    destinationOffset += face * mips[level][face].Length;
                    T6ImagePixels.ToRgba8(format, source, w, h,
                        decoded.Memory.Span.Slice(destinationOffset, mips[level][face].Length), token);
                }
            token.ThrowIfCancellationRequested();
            T6RetainedTextureDocument.Document document = T6RetainedTextureDocument.Encode(width, height, cube, mips, context.Resource, token);
            try
            {
                token.ThrowIfCancellationRequested();
                if ((ulong)document.Bytes.Length > MaximumTransportPayloadBytes)
                    throw new InvalidDataException("Selected texture exceeds the transport payload bound");
                T6RecordDigestLog.Write(request.Identity, FourCC.TJ01, request.RepresentationSubtype, document.Bytes.Span, "retained");
                return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)document.Bytes.Length),
                    [new(RoleNativeProduct, StorageGenerated, request.Identity, request.Representation,
                        request.PathId, request.AssetId, FourCC.TJ01, request.RepresentationSubtype, document.Bytes)], document);
            }
            catch { document.Dispose(); throw; }
        }

        void ArmPressure(Task readiness)
        {
            lock (pressureGate)
            {
                notifications.RemoveAll(task => task.IsCompleted);
                if (ReferenceEquals(pressureSource, readiness) && pressureCompletion is { IsCompleted: false }) return;
                // A resumed attempt may observe a different pressure transition
                // before the previous notification callback returns. Retain both
                // admitted callbacks; never discard the new wake or forget to
                // drain the old callback during module retirement.
                if (notifications.Count >= context.MaximumSubscriptions)
                    throw new ExternalContentSourceCapacityException();
                pressureSource = readiness;
                // Only a bounded notification continuation runs here; source work
                // is dispatched by Ferrite's existing process scheduler.
                pressureCompletion = readiness.WaitAsync(cancellation.Token).ContinueWith(_ => PublishReadiness(),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                notifications.Add(pressureCompletion);
            }
        }

        ExternalContentSourceResult Empty(uint status) => new(new(status, OwnershipAuthoritative, StorageGenerated), []);
        public override void Cancel() { Volatile.Write(ref closing, 1); cancellation.Cancel(); nativeRead?.Cancel(); base.Cancel(); }
        public override void Dispose()
        {
            if (Volatile.Read(ref executing) != 0) throw new InvalidOperationException("Source release must drain execution first");
            if (Volatile.Read(ref disposed) != 0) return;
            Cancel();
            nativeRead?.Dispose(); nativeRead = null;
            retirementWake?.Dispose();
            Task[] pending;
            lock (pressureGate) pending = notifications.ToArray();
            Task.WhenAll(pending).GetAwaiter().GetResult();
            selection?.Dispose(); selection = null; cancellation.Dispose();
            Volatile.Write(ref disposed, 1);
        }
    }
}
