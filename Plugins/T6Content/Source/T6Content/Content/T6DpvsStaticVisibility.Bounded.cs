using System.Numerics;
using T6.Content.Loader;
namespace T6.Content;
internal static partial class T6DpvsStaticVisibility
{
    internal static int MarkCellBounded(XMemory memory, uint dpvs, uint cell,
        ReadOnlySpan<Vector4> planes, Span<byte> models, Span<byte> surfaces,
        Span<Vector4> copiedOccluders, Span<uint> active)
    {
        if (planes.Length > 16 || copiedOccluders.Length % 5 != 0) throw new ArgumentException("Malformed bounded DPVS planes");
        uint tree = memory.U32(cell + L.GfxCell.aabbTree);
        if (tree == 0) return 0;
        VisitBounded(memory, dpvs, tree, planes, models, surfaces, copiedOccluders, copiedOccluders.Length / 5, active, 0);
        return 1;
    }
    internal static int CellForPointBounded(XMemory memory, uint gfxWorld, Vector3 point)
    {
        uint dpvs = gfxWorld + L.GfxWorld.dpvsPlanes;
        int first = checked(memory.I32(dpvs + L.GfxWorldDpvsPlanes.cellCount) + 1);
        uint planes = memory.U32(dpvs + L.GfxWorldDpvsPlanes.planes), node = memory.U32(dpvs + L.GfxWorldDpvsPlanes.nodes);
        // Brent's cycle detection retains the original visited-node result without a heap set.
        uint checkpoint = node; ulong power = 1, distanceSinceCheckpoint = 0;
        while (true)
        {
            int value = memory.U16(node), index = value - first;
            if (index < 0) return value - 1;
            uint plane = checked(planes + (uint)index * L.cplane_s.Size);
            float distance = memory.F32(plane + 4) * point.Y;
            distance += memory.F32(plane) * point.X; distance += memory.F32(plane + 8) * point.Z; distance -= memory.F32(plane + 12);
            int offset = distance > 0 || float.IsNaN(distance) ? 2 : memory.U16(node + 2);
            node = checked((uint)((long)node + offset * 2L));
            ++distanceSinceCheckpoint;
            if (node == checkpoint) throw new InvalidDataException("Cyclic static DPVS point-cell nodes");
            if (distanceSinceCheckpoint == power) { checkpoint = node; distanceSinceCheckpoint = 0; power = checked(power * 2); }
        }
    }
    static void VisitBounded(XMemory memory, uint dpvs, uint tree, ReadOnlySpan<Vector4> planes,
        Span<byte> models, Span<byte> surfaces, Span<Vector4> occluders, int occluderCount, Span<uint> active, int depth)
    {
        if (active[..depth].Contains(tree)) throw new InvalidDataException("Cyclic static DPVS AABB tree");
        if (depth == active.Length) throw new Ferrite.Managed.ExternalContentSourceCapacityException();
        active[depth] = tree;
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
                    VisitBounded(memory, dpvs, checked(child + (uint)i * L.GfxAabbTree.Size), remaining, models, surfaces, occluders, occluderCount, active, depth + 1);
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
        finally { active[depth] = 0; }
    }

}
