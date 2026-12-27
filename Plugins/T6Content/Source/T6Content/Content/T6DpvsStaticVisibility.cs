using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>The original ZM static-cell/AABB visibility owner, including supplied five-plane occluder volumes.
/// These masks consume supplied cell/clip-plane inputs; they do not choose camera cells,
/// walk portals, substitute missing models or establish a rendered camera view.</summary>
internal static partial class T6DpvsStaticVisibility
{
    // Original ZM007227b0 outside-BSP branch, or the explicitly selected r_singleCell
    // inspection branch. The normal inside-camera portal walk is a separate owner.
    internal static int[] SourceCameraSubmittedCells(int cameraIndex, int cellCount)
    {
        if (cellCount < 0 || cameraIndex >= cellCount) throw new InvalidDataException("Invalid source-camera DPVS cell selection");
        return cameraIndex < 0 ? Enumerable.Range(0, cellCount).ToArray() : [cameraIndex];
    }

    // ZM0071bf00 R_CellForPoint: node ushort < cellCount+1 is a terminal
    // (0 means outside / -1); otherwise its value selects a cplane_t.
    internal static int CellForPoint(XMemory memory, uint gfxWorld, Vector3 point)
    {
        uint dpvsPlanes = gfxWorld + L.GfxWorld.dpvsPlanes;
        int firstPlane = checked(memory.I32(dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount) + 1);
        uint planes = memory.U32(dpvsPlanes + L.GfxWorldDpvsPlanes.planes);
        uint node = memory.U32(dpvsPlanes + L.GfxWorldDpvsPlanes.nodes);
        var visited = new HashSet<uint>();
        while (true)
        {
            if (!visited.Add(node)) throw new InvalidDataException("Cyclic static DPVS point-cell nodes");
            int value = memory.U16(node);
            int planeIndex = value - firstPlane;
            if (planeIndex < 0) return value - 1;
            uint plane = checked(planes + (uint)planeIndex * L.cplane_s.Size);
            // COMISS compares zero with distance; JB also takes unordered (CF=1).
            // On-plane points take the back child, unordered points the front.
            float distance = memory.F32(plane + 4) * point.Y;
            distance += memory.F32(plane) * point.X;
            distance += memory.F32(plane + 8) * point.Z;
            distance -= memory.F32(plane + 12);
            int offset = distance > 0 || float.IsNaN(distance) ? 2 : memory.U16(node + 2);
            node = checked((uint)((long)node + offset * 2L));
        }
    }

    // ZM 0075ec10, paired server 008ce370. Original DpvsClipPlanes holds 16 planes.
    internal static void MarkTree(XMemory memory, uint dpvs, uint tree, ReadOnlySpan<Vector4> planes,
        Span<byte> modelVisibility, Span<byte> surfaceVisibility, int occluderCount = 0)
    {
        if (occluderCount != 0)
            throw new NotSupportedException("Static DPVS camera occlusion requires supplied original five-plane camera volumes");
        if (planes.Length > 16) throw new ArgumentOutOfRangeException(nameof(planes));
        Visit(memory, dpvs, tree, planes, modelVisibility, surfaceVisibility, Span<Vector4>.Empty, 0, new HashSet<uint>());
    }

    // ZM0075f080: the cell owner uses its first root, not every aabbTreeCount entry.
    // Camera occluder production is a separate owner. Supplied camera volumes are copied
    // just as the original cell owner copies global planes into its local mutable buffer.
    internal static int MarkCell(XMemory memory, uint dpvs, uint cell, ReadOnlySpan<Vector4> planes,
        Span<byte> models, Span<byte> surfaces, ReadOnlySpan<Vector4> cameraOccluders)
    {
        uint tree = memory.U32(cell + L.GfxCell.aabbTree);
        if (tree == 0) return 0;
        Vector4[] localOccluders = cameraOccluders.ToArray();
        MarkTree(memory, dpvs, tree, planes, models, surfaces, localOccluders);
        return 1;
    }

    // Produce clip planes through actual ZM0071aca0 before the existing cell owner.
    // Callers must supply their owned matrix/clip-space planes and actual camera volumes.
    internal static int MarkCellFromFrustum(XMemory memory, uint dpvs, uint cell,
        ReadOnlySpan<float> viewProjectionMatrix, ReadOnlySpan<Vector4> sidePlanes,
        Span<byte> models, Span<byte> surfaces, ReadOnlySpan<Vector4> cameraOccluders)
    {
        if (sidePlanes.Length > 16) throw new ArgumentOutOfRangeException(nameof(sidePlanes));
        Vector4[] planes = T6DpvsFrustum.Planes(viewProjectionMatrix, sidePlanes);
        return MarkCell(memory, dpvs, cell, planes, models, surfaces, cameraOccluders);
    }

    internal static void MarkTree(XMemory memory, uint dpvs, uint tree, ReadOnlySpan<Vector4> planes,
        Span<byte> models, Span<byte> surfaces, Span<Vector4> occluders)
    {
        if (planes.Length > 16) throw new ArgumentOutOfRangeException(nameof(planes));
        if (occluders.Length % 5 != 0) throw new ArgumentException("Each original occluder has five planes", nameof(occluders));
        Visit(memory, dpvs, tree, planes, models, surfaces, occluders, occluders.Length / 5, new HashSet<uint>());
    }

    static void Visit(XMemory memory, uint dpvs, uint tree, ReadOnlySpan<Vector4> planes,
        Span<byte> models, Span<byte> surfaces, Span<Vector4> occluders, int occluderCount, HashSet<uint> active)
    {
        if (!active.Add(tree)) throw new InvalidDataException("Cyclic static DPVS AABB tree");
        try
        {
            Vector3 mins = Vec3(memory, tree), maxs = Vec3(memory, tree + 12);
            if (!T6DpvsOccluders.Filter(mins, maxs, occluders, ref occluderCount)) return;
            Span<Vector4> clipped = stackalloc Vector4[16];
            int clippedCount = 0;
            foreach (Vector4 plane in planes)
            {
                // Exact SSE order: ((x * nx + d) + y * ny) + z * nz.
                // COMISS/JB selects the negative side for unordered coefficients too.
                if (Distance(mins, maxs, plane, far: true) <= 0) return;
                if (!(Distance(mins, maxs, plane, far: false) >= 0)) clipped[clippedCount++] = plane;
            }

            int modelCount = memory.U16(tree + L.GfxAabbTree.smodelIndexCount);
            int surfaceCount = memory.U16(tree + L.GfxAabbTree.surfaceCount);
            uint indexes = memory.U32(tree + L.GfxAabbTree.smodelIndexes);
            uint sorted = memory.U32(dpvs + L.GfxWorldDpvsStatic.sortedSurfIndex);
            uint firstSurface = memory.U16(tree + L.GfxAabbTree.startSurfIndex);
            if (clippedCount == 0 && occluderCount == 0)
            {
                for (int i = 0; i < modelCount; ++i) models[memory.U16(indexes + (uint)i * 2)] = 1;
                for (int i = 0; i < surfaceCount; ++i) surfaces[memory.U16(sorted + (firstSurface + (uint)i) * 2)] = 1;
                return;
            }

            int children = memory.U16(tree + L.GfxAabbTree.childCount);
            ReadOnlySpan<Vector4> remaining = clipped[..clippedCount];
            if (children != 0)
            {
                // childrenOffset is a signed byte offset from this node, not an array index.
                uint child = checked((uint)((long)tree + memory.I32(tree + L.GfxAabbTree.childrenOffset)));
                for (int i = 0; i < children; ++i)
                    Visit(memory, dpvs, checked(child + (uint)i * L.GfxAabbTree.Size), remaining, models, surfaces, occluders, occluderCount, active);
                return;
            }

            uint instances = memory.U32(dpvs + L.GfxWorldDpvsStatic.smodelInsts);
            uint sourceSurfaces = memory.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
            for (int i = 0; i < modelCount; ++i)
            {
                int index = memory.U16(indexes + (uint)i * 2);
                if (models[index] != 0) continue;
                uint bounds = checked(instances + (uint)index * L.GfxStaticModelInst.Size);
                if (!Cull(memory, bounds, remaining) && !T6DpvsOccluders.Test(Vec3(memory, bounds), Vec3(memory, bounds + 12), occluders[..(occluderCount * 5)])) models[index] = 1;
            }
            for (int i = 0; i < surfaceCount; ++i)
            {
                int index = memory.U16(sorted + (firstSurface + (uint)i) * 2);
                if (surfaces[index] != 0) continue;
                uint bounds = checked(sourceSurfaces + (uint)index * L.GfxSurface.Size + L.GfxSurface.bounds);
                if (!Cull(memory, bounds, remaining) && !T6DpvsOccluders.Test(Vec3(memory, bounds), Vec3(memory, bounds + 12), occluders[..(occluderCount * 5)])) surfaces[index] = 1;
            }
        }
        finally { active.Remove(tree); }
    }

    static bool Cull(XMemory memory, uint bounds, ReadOnlySpan<Vector4> planes)
    {
        Vector3 mins = Vec3(memory, bounds), maxs = Vec3(memory, bounds + 12);
        foreach (Vector4 plane in planes)
            if (Distance(mins, maxs, plane, far: true) <= 0) return true;
        return false;
    }

    static float Distance(Vector3 mins, Vector3 maxs, Vector4 plane, bool far)
    {
        static bool Negative(float value) => value < 0 || float.IsNaN(value);
        float x = Negative(plane.X) == far ? mins.X : maxs.X;
        float y = Negative(plane.Y) == far ? mins.Y : maxs.Y;
        float z = Negative(plane.Z) == far ? mins.Z : maxs.Z;
        float result = x * plane.X;
        result += plane.W;
        result += y * plane.Y;
        result += z * plane.Z;
        return result;
    }

    internal static Vector3 Vec3(XMemory memory, uint address) =>
        new(memory.F32(address), memory.F32(address + 4), memory.F32(address + 8));
}
