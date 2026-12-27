using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Ferrite.Managed;

namespace T6.Content;

// Fixed control wrapper; the entire data array is physically owned by the supplied resource.
internal sealed class T6DpvsBuffer<T> : IDisposable where T : unmanaged
{
    IMemoryOwner<byte>? owner;
    MemoryHandle pin;
    readonly int count;
    internal T6DpvsBuffer(IExternalContentSourceResource resource, int count,
        ExternalContentSourceAllocationClass allocationClass)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        this.count = count;
        if (count == 0) return;
        int bytes = checked(count * Unsafe.SizeOf<T>());
        owner = resource.Allocate(bytes, allocationClass);
        try
        {
            if (owner.Memory.Length < bytes) throw new ExternalContentSourceCapacityException();
            // Borrow only until normal disposal, before the caller closes its real source
            // resource. A failed resource drain is never used as retention admission.
            pin = owner.Memory.Pin();
            Values.Clear();
        }
        catch { pin.Dispose(); owner.Dispose(); owner = null; throw; }
    }
    internal Span<T> Values => count == 0 ? Span<T>.Empty :
        MemoryMarshal.Cast<byte, T>((owner ?? throw new ObjectDisposedException(nameof(T6DpvsBuffer<T>))).Memory.Span)[..count];
    public void Dispose()
    {
        var retired = owner;
        if (retired is null) return;
        pin.Dispose();
        retired.Dispose();
        owner = null;
    }
}
