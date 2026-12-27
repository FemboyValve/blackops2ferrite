using System.Buffers;
using Ferrite.Managed;

namespace T6.Content;

public sealed partial class T6ContentPlugin
{
    // Each attempt advances a retained source cursor. Kernel I/O owns the charged native
    // window; no asset worker waits for its completion or retains a transport sink.
    sealed class NativeTextureRead(T6ImageSource.RetainedImage source, ExternalContentSourceContext context,
        Action publish, Action<Task> pressure, IExternalContentSourceIoRetirementWake retirementWake) : IDisposable
    {
        IExternalContentSourceFile? file;
        IExternalContentSourceRead? read;
        IDisposable? subscription;
        IMemoryOwner<byte>? input, window;
        T6IPak.ReadLease? packLease;
        long windowBase;
        int totalSpan, windowIndex, windowSize, windowWritten, expectedRead, inputWritten;
        bool geometryReady, complete, closing;
        public ReadOnlyMemory<byte> Input => complete && input != null ? input.Memory[..source.InputBytes] :
            throw new InvalidOperationException("Texture source input is still pending");

        static void RequireAdmission(ExternalContentSourceIoAdmission status)
        {
            if (status == ExternalContentSourceIoAdmission.InvalidArgument)
                throw new InvalidDataException("Selected source exceeds intrinsic native I/O limits");
            if (status == ExternalContentSourceIoAdmission.Closed) throw new OperationCanceledException();
            throw new IOException("Native selected source I/O admission failed");
        }
        bool NotificationCapacity(ExternalContentSourceNotificationCapacityException pressure)
        {
            if (!retirementWake.Arm(pressure.RetirementRevision)) publish();
            return false;
        }
        bool Capacity(ulong revision)
        {
            if (subscription == null)
            {
                try { subscription = context.Io!.SubscribeCapacity(revision, _ => publish()); }
                catch (ExternalContentSourceNotificationCapacityException pressure) { return NotificationCapacity(pressure); }
                if (subscription == null) publish();
            }
            return false;
        }
        void DrainSubscription()
        {
            if (subscription is IExternalContentSourceIoSubscription owned)
                owned.CloseAndDrain(); // A false result leaves the authentic closed owner in the I/O scope.
            else subscription?.Dispose();
            subscription = null;
        }
        public bool Advance(CancellationToken cancellation)
        {
            if (closing) throw new OperationCanceledException();
            cancellation.ThrowIfCancellationRequested();
            if (complete) return true;
            // Read.Dispose owns its completed notification cleanup; ordinary progress does
            // not wait for an unrelated Asset worker's closing notifier to become terminal.
            if (read == null) DrainSubscription();
            if (file == null)
            {
                ExternalContentSourceFileAdmission admitted = source.RegisterNative(context.Io!);
                if (admitted.Status == ExternalContentSourceIoAdmission.Capacity) return Capacity(admitted.ReadinessRevision);
                if (admitted.Status != ExternalContentSourceIoAdmission.Admitted) RequireAdmission(admitted.Status);
                file = admitted.File ?? throw new InvalidDataException("Selected file owner is absent");
                if (source.Loose != null && file.Identity.Size != (ulong)source.InputBytes)
                    throw new InvalidDataException("Selected loose source size changed");
            }
            if (source.Pack != null && packLease == null)
            {
                if (!source.Pack.TryAcquireRead(out packLease, out _, out Task? ready))
                { pressure(ready!); return false; }
                source.Pack.ValidateRetainedRead(packLease!, source.Offset, source.CompressedBytes);
            }
            if (context.Io!.MaxRetainedBufferBytes < 0x40000)
                throw new InvalidDataException("Selected texture requires a 256 KiB retained source window");
            input ??= context.Resource.Allocate(source.InputBytes, ExternalContentSourceAllocationClass.Temporary);
            window ??= context.Resource.Allocate(0x40000, ExternalContentSourceAllocationClass.Temporary);
            if (!geometryReady)
            {
                windowBase = source.Pack == null ? 0 : source.Offset & 0xffff8000;
                totalSpan = source.Pack == null ? source.InputBytes : checked((int)((((long)source.Offset +
                    0x7fff + source.CompressedBytes) & ~0x7fffL) - windowBase));
                geometryReady = true;
            }
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (read != null)
                {
                    ExternalContentSourceReadResult result = read.Observe();
                    if (result.Status == ExternalContentSourceReadStatus.Pending)
                    {
                        if (subscription == null)
                        {
                            try { subscription = read.Subscribe(result.ReadinessRevision, _ => publish()); }
                            catch (ExternalContentSourceNotificationCapacityException pressure) { return NotificationCapacity(pressure); }
                            if (subscription == null) publish();
                        }
                        return false;
                    }
                    read.Dispose(); read = null; subscription = null;
                    if (result.Status == ExternalContentSourceReadStatus.Cancelled) throw new OperationCanceledException();
                    if (result.Status != ExternalContentSourceReadStatus.Completed || result.Bytes != expectedRead)
                        throw new InvalidDataException("Selected native texture source read is short or failed");
                    windowWritten += expectedRead;
                }
                if (windowSize == 0)
                {
                    int left = totalSpan - windowIndex * 0x40000;
                    windowSize = Math.Min(left, 0x40000);
                    if (source.Pack != null) windowSize = (windowSize + 0x7fff) & ~0x7fff;
                }
                if (windowWritten != windowSize)
                {
                    expectedRead = checked((int)Math.Min((ulong)(windowSize - windowWritten), context.Io!.MaxTransferBytes));
                    if (expectedRead == 0) throw new InvalidDataException("Native transfer limit is zero");
                    ExternalContentSourceReadAdmission admitted = file.Read((ulong)(windowBase + windowWritten),
                        window.Memory.Slice(windowWritten, expectedRead));
                    if (admitted.Status == ExternalContentSourceIoAdmission.Capacity) return Capacity(admitted.ReadinessRevision);
                    if (admitted.Status != ExternalContentSourceIoAdmission.Admitted) RequireAdmission(admitted.Status);
                    read = admitted.Read ?? throw new InvalidDataException("Native read owner is absent");
                    continue;
                }
                if (source.Pack != null)
                {
                    int start = windowIndex == 0 ? (int)(source.Offset - windowBase) : 0;
                    int remaining = checked((int)source.CompressedBytes + (int)(source.Offset & 0x7fff) - windowIndex * 0x40000);
                    int limit = windowIndex == 0 ? Math.Min((int)source.CompressedBytes, 0x40000 - start) : Math.Min(remaining, 0x40000);
                    T6IPak.DecodeRetainedWindow(input.Memory.Span[..source.InputBytes], window.Memory.Span,
                        limit, start, windowSize, windowBase, source.Name, cancellation);
                }
                else
                {
                    window.Memory.Span[..windowSize].CopyTo(input.Memory.Span.Slice(inputWritten, windowSize));
                    inputWritten += windowSize;
                }
                ++windowIndex; windowBase += 0x40000; windowSize = windowWritten = 0;
                if (windowIndex * 0x40000 >= totalSpan)
                {
                    // Scarce physical window and pack read lane retire before BC decode/document work.
                    window.Dispose(); window = null; packLease?.Dispose(); packLease = null;
                    complete = true; return true;
                }
            }
        }
        public void Cancel() { closing = true; read?.Cancel(); }
        public void Dispose()
        {
            Cancel(); DrainSubscription();
            read?.Dispose(); read = null;
            file?.Dispose(); file = null;
            window?.Dispose(); window = null;
            input?.Dispose(); input = null;
            packLease?.Dispose(); packLease = null;
        }
    }
}
