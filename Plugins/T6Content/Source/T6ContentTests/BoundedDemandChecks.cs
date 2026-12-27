using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content;

internal static class BoundedDemandChecks
{
    internal static object Verify(T6WorldPlacementCatalog catalog, Vector3 origin, Vector3[] axes,
        float fovX, float fovY, float nearClip, Vector4[] sides, Vector4[] occluders, T6DpvsPortalInputs inputs)
    {
        int checks = 0;
        void Check(bool condition, string message) { ++checks; if (!condition) throw new InvalidDataException(message); }
        // Observe through the real retained catalogue/source gate, not seeded cache
        // controls or invented epochs. Latin-1 high bytes have distinct identities
        // even when both names currently have no registry entry.
        const string lowerHigh = "__source_identity_é", upperHigh = "__source_identity_É";
        var lowerObservation = catalog.Read(catalog.Generation, () => catalog.Observe(lowerHigh));
        var upperObservation = catalog.Read(catalog.Generation, () => catalog.Observe(upperHigh));
        Check(lowerObservation.ObservedRevision != upperObservation.ObservedRevision,
            "Original distinct Latin-1 identities shared an observation control");
        for (int repeat = 0; repeat < 3; ++repeat)
        {
            Check(catalog.Read(catalog.Generation, () => catalog.Observe("__SOURCE_IDENTITY_é")) == lowerObservation &&
                catalog.Read(catalog.Generation, () => catalog.Observe("__SOURCE_IDENTITY_É")) == upperObservation,
                "Repeated real ASCII aliases changed an unchanged Latin-1 observation");
        }
        Check(!T6.Content.Loader.XAssetDatabase.AssetNameComparer.Equals(lowerHigh, upperHigh) &&
            T6.Content.Loader.XAssetDatabase.AssetNameComparer.Equals(lowerHigh, "__SOURCE_IDENTITY_é") &&
            T6.Content.Loader.XAssetDatabase.AssetNameComparer.GetHashCode(lowerHigh) ==
                T6.Content.Loader.XAssetDatabase.AssetNameComparer.GetHashCode("__SOURCE_IDENTITY_é"),
            "Original hash/name identity disagrees");
        var baseline = T6WorldDrawDemand.Query(catalog, catalog.Generation, origin, axes, fovX, fovY, nearClip, sides, occluders, inputs);
        var fullObservations = Enumerable.Range(0, catalog.Placements.Count)
            .Select(i => catalog.ResolveDependency(catalog.Generation, i)).ToArray();
        void Refuse(Vector3 badOrigin, Vector3[] badAxes, float badFovX, float badFovY, float badNear,
            Vector4[] badSides, Vector4[] badOccluders, T6DpvsPortalInputs badInput)
        {
            using var physical = new PhysicalResource();
            bool rejected = false;
            try { using var ignored = T6WorldDrawDemand.Query(catalog, catalog.Generation, physical,
                badOrigin, badAxes, badFovX, badFovY, badNear, badSides, badOccluders, badInput); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected && physical.AllocationCalls == 0 && physical.LiveBytes == 0 && physical.Pins == 0,
                "Invalid caller input entered supplied storage or was accepted");
            Check(Enumerable.Range(0, catalog.Placements.Count)
                .Select(i => catalog.ResolveDependency(catalog.Generation, i)).SequenceEqual(fullObservations),
                "Invalid caller input mutated original source observations");
        }
        void BadInput(T6DpvsPortalInputs bad) => Refuse(origin, axes, fovX, fovY, nearClip, sides, occluders, bad);
        foreach (float invalid in new[] { 0f, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Refuse(origin, axes, invalid, fovY, nearClip, sides, occluders, inputs);
            Refuse(origin, axes, fovX, invalid, nearClip, sides, occluders, inputs);
            Refuse(origin, axes, fovX, fovY, invalid, sides, occluders, inputs);
        }
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Refuse(new(invalid, origin.Y, origin.Z), axes, fovX, fovY, nearClip, sides, occluders, inputs);
            var badAxes = (Vector3[])axes.Clone(); badAxes[1].Y = invalid;
            Refuse(origin, badAxes, fovX, fovY, nearClip, sides, occluders, inputs);
            var inverse = (float[])inputs.InverseViewProjectionMatrix.Clone(); inverse[3] = invalid;
            BadInput(inputs with { InverseViewProjectionMatrix = inverse });
            BadInput(inputs with { NearPlane = new(invalid, 0, 0, 0) });
            BadInput(inputs with { FarPlane = new(1, 0, 0, invalid) });
            BadInput(inputs with { PortalMinClipArea = invalid });
            BadInput(inputs with { PortalBevels = invalid });
            Refuse(origin, axes, fovX, fovY, nearClip, [new(invalid, 1, 0, 0)], occluders, inputs);
            Refuse(origin, axes, fovX, fovY, nearClip, sides,
                [new(1, 0, 0, invalid), Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ, Vector4.UnitX], inputs);
        }
        Refuse(origin, [axes[0], axes[0], axes[2]], fovX, fovY, nearClip, sides, occluders, inputs);
        Refuse(origin, [], fovX, fovY, nearClip, sides, occluders, inputs);
        Refuse(origin, [axes[0], Vector3.Zero, axes[2]], fovX, fovY, nearClip, sides, occluders, inputs);
        Refuse(origin, axes, fovX, fovY, nearClip, [], occluders, inputs);
        Refuse(origin, axes, fovX, fovY, nearClip, [Vector4.Zero], occluders, inputs);
        Refuse(origin, axes, fovX, fovY, nearClip, sides, [Vector4.UnitX], inputs);
        Refuse(origin, axes, fovX, fovY, nearClip, sides, new Vector4[5], inputs);
        BadInput(inputs with { InverseViewProjectionMatrix = new float[16] });
        BadInput(inputs with { InverseViewProjectionMatrix = [] });
        BadInput(inputs with { InverseViewProjectionMatrix = null! });
        // Finite nonzero-determinant matrices that do not own this camera's
        // actual inverse. The first is the exact review counterexample.
        float[] zeroW = [1,0,0,0, 0,1,0,0, 0,0,1,1, 0,0,0,-1];
        BadInput(inputs with { InverseViewProjectionMatrix = zeroW });
        // Finite at the four corners but W=0 along the interior x=0 line.
        float[] interiorPole = [1,0,0,1, 0,1,0,0, 0,0,1,0, 0,0,0,1];
        interiorPole[15] = 0; interiorPole[12] = 1;
        BadInput(inputs with { InverseViewProjectionMatrix = interiorPole });
        float[] numeratorOverflow = [0,float.MaxValue,0,0, 0,0,1,0, 0,0,0,.25f, 1,float.MaxValue,0,0];
        BadInput(inputs with { InverseViewProjectionMatrix = numeratorOverflow });
        float[] reciprocalOverflow = [0,-1,0,0, 0,0,1,0, 0,0,0,float.Epsilon, 1,0,0,0];
        BadInput(inputs with { InverseViewProjectionMatrix = reciprocalOverflow });
        Check(T6BoundedDpvsPortalWalk.AdmitUnprojection(inputs.InverseViewProjectionMatrix),
            "Actual authored camera inverse failed exact original unprojection preflight");
        Check(!T6BoundedDpvsPortalWalk.AdmitUnprojection(zeroW) &&
            !T6BoundedDpvsPortalWalk.AdmitUnprojection(interiorPole),
            "Exact original unprojection preflight admitted a projective pole");
        Check(!T6BoundedDpvsPortalWalk.AdmitUnprojection(numeratorOverflow) &&
            !T6BoundedDpvsPortalWalk.AdmitUnprojection(reciprocalOverflow),
            "Exact original unprojection preflight admitted finite-input arithmetic overflow");
        BadInput(inputs with { ForceInvisibleCellIndices = null! });
        BadInput(inputs with { NearPlane = Vector4.Zero });
        BadInput(inputs with { FarPlane = Vector4.Zero });
        BadInput(inputs with { PortalMinClipArea = -1 });
        BadInput(inputs with { PortalBevels = -2 });
        BadInput(inputs with { PortalBevels = 2 });
        BadInput(inputs with { PortalWalkLimit = -1 });
        BadInput(inputs with { PortalWalkLimit = 101 });
        BadInput(inputs with { PortalMinRecurseDepth = -1 });
        BadInput(inputs with { PortalMinRecurseDepth = 101 });
        BadInput(inputs with { ForceInvisibleCellIndices = [-1] });
        // Finite caller fields whose exact original arithmetic overflows/underflows.
        Refuse(origin, axes, float.Epsilon, fovY, nearClip, sides, occluders, inputs);
        // Supply the actual original inverse owner for this extreme finite camera,
        // rather than merely pairing a different FOV with the baseline inverse.
        var extremeProduct = T6DpvsCamera.ViewProjection(origin, axes, float.MaxValue, fovY, nearClip);
        var extremeInput = inputs with { InverseViewProjectionMatrix = T6DpvsPortalMatrix.Inverse(extremeProduct) };
        Refuse(origin, axes, float.MaxValue, fovY, nearClip, sides, occluders, extremeInput);
        Refuse(origin, axes, fovX, fovY, nearClip, [new(float.MaxValue, float.MaxValue, 0, 0)], occluders, inputs);
        using var resource = new PhysicalResource();
        int allocations;
        using (var result = T6WorldDrawDemand.Query(catalog, catalog.Generation, resource, origin, axes,
            fovX, fovY, nearClip, sides, occluders, inputs))
        {
            Check(result.Generation == catalog.Generation, "Charged demand changed original source generation");
            Check(result.CameraCellIndex == baseline.Visibility.CellIndex, "Charged camera cell differs");
            Check(result.PortalTraversalUsed == baseline.Visibility.PortalTraversalUsed, "Charged portal branch differs");
            Check(result.SubmittedCellIndices.SequenceEqual(baseline.Visibility.SubmittedCellIndices), "Charged submitted cell order differs");
            Check(result.SurfaceIndices.SequenceEqual(baseline.SurfaceIndices.ToArray()), "Charged surface identities differ");
            Check(result.Placements.Length == baseline.Placements.Count, "Charged placement count differs");
            for (int i = 0; i < result.Placements.Length; ++i)
            {
                var actual = result.Placements[i]; var expected = baseline.Placements[i];
                Check(actual.SourceIndex == expected.SourceIndex && result.Model(actual.SourceIndex) == expected.Model,
                    "Charged placement/model correspondence differs");
                var dependency = actual.Dependency; var wanted = expected.Dependency;
                int state = wanted.State == "unresolved" ? 0 : wanted.State == "resolvedSource" ? 1 : 2;
                Check(dependency.ObservedRevision == wanted.ObservedRevision && dependency.State == state &&
                    dependency.ZoneIndex == wanted.ZoneIndex && dependency.IsDefault == (wanted.IsDefault ? 1 : 0) &&
                    dependency.HasLod0Surfaces == (wanted.HasLod0Surfaces ? 1 : 0), "Charged source observation differs");
            }
            for (int i = 0; i < 16; ++i)
                Check(BitConverter.SingleToInt32Bits(result.ViewProjectionMatrix[i]) == BitConverter.SingleToInt32Bits(baseline.Visibility.ViewProjectionMatrix[i]),
                    "Charged view-projection bits differ");
            Check(resource.LiveTemporary == 0 && resource.LiveDecoded > 0, "Query scratch did not retire before result publication");
            allocations = resource.AllocationCalls;
            // Ordinary and charged inspection share the exact observation timeline.
            var again = T6WorldDrawDemand.Query(catalog, catalog.Generation, origin, axes, fovX, fovY, nearClip, sides, occluders, inputs);
            Check(again.Placements.Select(p => p.Dependency.ObservedRevision).SequenceEqual(baseline.Placements.Select(p => p.Dependency.ObservedRevision)),
                "Interleaved inspection invented a source revision");
        }
        Check(resource.LiveBytes == 0 && resource.Pins == 0, "Result physical allocations did not retire");
        for (int refuse = 1; refuse <= allocations; ++refuse)
        {
            using var failing = new PhysicalResource { RefuseAllocation = refuse };
            bool rejected = false;
            try
            {
                using var ignored = T6WorldDrawDemand.Query(catalog, catalog.Generation, failing, origin, axes,
                    fovX, fovY, nearClip, sides, occluders, inputs);
            }
            catch (ExternalContentSourceCapacityException) { rejected = true; }
            Check(rejected && failing.LiveBytes == 0 && failing.Pins == 0, "Allocation refusal leaked physical query storage");
        }
        using (var staleResource = new PhysicalResource())
        {
            bool rejected = false;
            try { using var ignored = T6WorldDrawDemand.Query(catalog, checked(catalog.Generation + 1), staleResource,
                origin, axes, fovX, fovY, nearClip, sides, occluders, inputs); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && staleResource.LiveBytes == 0, "Stale generation query was accepted or leaked");
        }
        using (var cancel = new CancellationTokenSource())
        using (var canceledResource = new PhysicalResource { Cancel = cancel, CancelAtAllocation = 8 })
        {
            bool rejected = false;
            try { using var ignored = T6WorldDrawDemand.Query(catalog, catalog.Generation, canceledResource,
                origin, axes, fovX, fovY, nearClip, sides, occluders, inputs, cancel.Token); }
            catch (OperationCanceledException) { rejected = true; }
            Check(rejected && canceledResource.LiveBytes == 0 && canceledResource.Pins == 0, "Canceled query leaked physical storage");
        }
        return new { checks, allocatedWithNativeMemory = true, originalTemporaryCeiling = PhysicalResource.TemporaryCeiling,
            peakTemporary = resource.PeakTemporary, peakDecoded = resource.PeakDecoded, allocationCalls = allocations,
            liveBytesAfterDisposal = resource.LiveBytes, originalCatalogGeneration = catalog.Generation,
            sourceDifferentialAccepted = true, runtimeCaptureLedgerAccepted = false, nativeProviderBridgeAccepted = false,
            liveGameplayAccepted = false };
    }

    // Real physical supplied-memory fixture. This is NOT RuntimeCaptureLedger or provider ABI admission.
    internal sealed unsafe class PhysicalResource : IExternalContentSourceResource, IDisposable
    {
        internal const long TemporaryCeiling = 512L << 20;
        readonly int ownerThread = Environment.CurrentManagedThreadId;
        internal int AllocationCalls, RefuseAllocation, Pins, CancelAtAllocation;
        internal long LiveTemporary, LiveDecoded, PeakTemporary, PeakDecoded;
        internal CancellationTokenSource? Cancel;
        internal long LiveBytes => LiveTemporary + LiveDecoded;
        void AssertOwner() { if (ownerThread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Fixture resource owner strand changed"); }
        public IMemoryOwner<byte> Allocate(int bytes, ExternalContentSourceAllocationClass allocationClass)
        {
            AssertOwner(); ++AllocationCalls;
            if (AllocationCalls == CancelAtAllocation) Cancel!.Cancel();
            if (bytes <= 0 || AllocationCalls == RefuseAllocation || allocationClass == ExternalContentSourceAllocationClass.Encoded ||
                (allocationClass == ExternalContentSourceAllocationClass.Temporary ? LiveTemporary : LiveDecoded) > TemporaryCeiling - bytes)
                throw new ExternalContentSourceCapacityException();
            byte* pointer = (byte*)NativeMemory.Alloc((nuint)bytes);
            if (pointer == null) throw new ExternalContentSourceCapacityException();
            Buffer buffer;
            try { buffer = new(this, pointer, bytes, allocationClass); }
            catch { NativeMemory.Free(pointer); throw; }
            if (allocationClass == ExternalContentSourceAllocationClass.Temporary) { LiveTemporary += bytes; PeakTemporary = Math.Max(PeakTemporary, LiveTemporary); }
            else { LiveDecoded += bytes; PeakDecoded = Math.Max(PeakDecoded, LiveDecoded); }
            return buffer;
        }
        public void Dispose() { AssertOwner(); if (LiveBytes != 0 || Pins != 0) throw new InvalidOperationException("Fixture physical storage still owned"); }
        sealed class Buffer(PhysicalResource owner, byte* pointer, int bytes, ExternalContentSourceAllocationClass allocationClass) : MemoryManager<byte>
        {
            byte* address = pointer;
            int pins;
            public override Span<byte> GetSpan() { owner.AssertOwner(); if (address == null) throw new ObjectDisposedException(nameof(Buffer)); return new(address, bytes); }
            public override MemoryHandle Pin(int elementIndex = 0)
            {
                owner.AssertOwner(); if (address == null || (uint)elementIndex > (uint)bytes) throw new ArgumentOutOfRangeException(nameof(elementIndex));
                ++pins; ++owner.Pins; return new(address + elementIndex, default, this);
            }
            public override void Unpin() { owner.AssertOwner(); if (pins == 0) throw new InvalidOperationException(); --pins; --owner.Pins; }
            protected override void Dispose(bool disposing)
            {
                owner.AssertOwner(); if (address == null) return;
                if (pins != 0) throw new InvalidOperationException("Fixture physical buffer still borrowed");
                NativeMemory.Free(address); address = null;
                if (allocationClass == ExternalContentSourceAllocationClass.Temporary) owner.LiveTemporary -= bytes; else owner.LiveDecoded -= bytes;
            }
        }
    }
}
