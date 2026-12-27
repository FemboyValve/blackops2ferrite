using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>
/// The "t6.clipmap" provider query data (Docs/T6ClipMapQueryData.md): the world model's retail clipMap_t
/// structures that T6 player movement queries walk (CM_BoxLeafnums_r, the colgeom visitors, the GJK geoms), in
/// retail order and with retail values, for the game to read back through World.GetProviderQueryData.
/// </summary>
internal static class T6ClipMapBlob
{
    internal const string Key = "t6.clipmap";
    internal const uint FormatVersion = 1;
    internal const uint Magic = 0x4D433654; // 'T6CM'

    public static byte[] Build(LoadedZone zone, uint clipMap, int caulkSurfaceFlags)
    {
        uint info = clipMap + L.clipMap_t.info;
        var w = new Writer();
        w.U32(Magic);

        int planeCount = zone.I32(info + L.ClipInfo.planeCount);
        uint planes = zone.U32(info + L.ClipInfo.planes);
        w.U32((uint)planeCount);
        for (int i = 0; i < planeCount; ++i)
        {
            uint plane = planes + (uint)i * L.cplane_s.Size;
            w.Raw(zone.Bytes(plane, L.cplane_s.Size));
        }
        uint PlaneIndex(uint pointer)
        {
            if (pointer < planes || (pointer - planes) % L.cplane_s.Size != 0 ||
                (pointer - planes) / L.cplane_s.Size >= (uint)planeCount)
                throw new InvalidDataException($"clipMap plane pointer {pointer:x8} is outside the plane array");
            return (pointer - planes) / L.cplane_s.Size;
        }

        int nodeCount = zone.I32(clipMap + L.clipMap_t.numNodes);
        uint nodes = zone.U32(clipMap + L.clipMap_t.nodes);
        w.U32((uint)nodeCount);
        for (int i = 0; i < nodeCount; ++i)
        {
            uint node = nodes + (uint)i * L.cNode_t.Size;
            w.U32(PlaneIndex(zone.U32(node + L.cNode_t.plane)));
            w.I16(zone.I16(node + L.cNode_t.children));
            w.I16(zone.I16(node + L.cNode_t.children + 2));
        }

        int leafCount = zone.I32(clipMap + L.clipMap_t.numLeafs);
        uint leafs = zone.U32(clipMap + L.clipMap_t.leafs);
        w.U32((uint)leafCount);
        for (int i = 0; i < leafCount; ++i)
            w.Raw(zone.Bytes(leafs + (uint)i * L.cLeaf_s.Size, L.cLeaf_s.Size));

        // Leaf brush nodes; a leaf node's brush list moves into the flattened leafBrushes array.
        int brushNodeCount = zone.I32(info + L.ClipInfo.leafbrushNodesCount);
        uint brushNodes = zone.U32(info + L.ClipInfo.leafbrushNodes);
        var leafBrushes = new List<ushort>();
        w.U32((uint)brushNodeCount);
        for (int i = 0; i < brushNodeCount; ++i)
        {
            uint node = brushNodes + (uint)i * L.cLeafBrushNode_s.Size;
            short count = zone.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            w.U8(zone.U8(node + L.cLeafBrushNode_s.axis));
            w.U8(0);
            w.I16(count);
            w.I32(zone.I32(node + L.cLeafBrushNode_s.contents));
            uint data = node + L.cLeafBrushNode_s.data;
            if (count > 0)
            {
                w.U32((uint)leafBrushes.Count);
                w.U32(0);
                w.U32(0);
                uint list = zone.U32(data + L.cLeafBrushNodeLeaf_t.brushes);
                for (int b = 0; b < count; ++b)
                    leafBrushes.Add(zone.U16(list + (uint)b * 2));
            }
            else
                w.Raw(zone.Bytes(data, L.cLeafBrushNodeChildren_t.Size));
        }
        w.U32((uint)leafBrushes.Count);
        foreach (ushort brush in leafBrushes)
            w.U16(brush);

        int materialCount = zone.I32(info + L.ClipInfo.numMaterials);
        uint materials = zone.U32(info + L.ClipInfo.materials);
        w.U32((uint)materialCount);
        for (int i = 0; i < materialCount; ++i)
        {
            uint material = materials + (uint)i * L.ClipMaterial.Size;
            w.I32(zone.I32(material + L.ClipMaterial.surfaceFlags));
            w.I32(zone.I32(material + L.ClipMaterial.contentFlags));
        }

        // Brushes with their sides (plane indices) and vertex lists, plus the flags the player trace reports.
        int brushCount = zone.U16(info + L.ClipInfo.numBrushes);
        uint brushes = zone.U32(info + L.ClipInfo.brushes);
        var sides = new Writer();
        var verts = new Writer();
        uint sideTotal = 0, vertTotal = 0;
        w.U32((uint)brushCount);
        for (int i = 0; i < brushCount; ++i)
        {
            uint brush = brushes + (uint)i * L.cbrush_t.Size;
            uint numSides = zone.U32(brush + L.cbrush_t.numsides);
            uint numVerts = zone.U32(brush + L.cbrush_t.numverts);
            w.Raw(zone.Bytes(brush + L.cbrush_t.mins, 12));
            w.I32(zone.I32(brush + L.cbrush_t.contents));
            w.Raw(zone.Bytes(brush + L.cbrush_t.maxs, 12));
            w.U32(numSides);
            w.U32(sideTotal);
            w.Raw(zone.Bytes(brush + L.cbrush_t.axial_cflags, 24));
            w.Raw(zone.Bytes(brush + L.cbrush_t.axial_sflags, 24));
            w.U32(numVerts);
            w.U32(vertTotal);
            w.I32(T6WorldCollision.MaterialFromBrush(zone, brush, caulkSurfaceFlags));
            uint sideArray = zone.U32(brush + L.cbrush_t.sides);
            for (uint s = 0; s < numSides; ++s)
            {
                uint side = sideArray + s * L.cbrushside_t.Size;
                sides.U32(PlaneIndex(zone.U32(side + L.cbrushside_t.plane)));
                sides.I32(zone.I32(side + L.cbrushside_t.cflags));
                sides.I32(zone.I32(side + L.cbrushside_t.sflags));
            }
            if (numVerts != 0)
                verts.Raw(zone.Bytes(zone.U32(brush + L.cbrush_t.verts), checked((int)numVerts * 12)));
            sideTotal += numSides;
            vertTotal += numVerts;
        }
        w.U32(sideTotal);
        w.Raw(sides.ToArray());
        w.U32(vertTotal);
        w.Raw(verts.ToArray());

        int treeCount = zone.I32(clipMap + L.clipMap_t.aabbTreeCount);
        uint trees = zone.U32(clipMap + L.clipMap_t.aabbTrees);
        w.U32((uint)treeCount);
        for (int i = 0; i < treeCount; ++i)
            w.Raw(zone.Bytes(trees + (uint)i * L.CollisionAabbTree.Size, L.CollisionAabbTree.Size));

        int partitionCount = zone.I32(clipMap + L.clipMap_t.partitionCount);
        uint partitions = zone.U32(clipMap + L.clipMap_t.partitions);
        w.U32((uint)partitionCount);
        for (int i = 0; i < partitionCount; ++i)
            w.Raw(zone.Bytes(partitions + (uint)i * L.CollisionPartition.Size, L.CollisionPartition.Size));

        int vertCount = zone.I32(clipMap + L.clipMap_t.vertCount);
        w.U32((uint)vertCount);
        if (vertCount != 0)
            w.Raw(zone.Bytes(zone.U32(clipMap + L.clipMap_t.verts), checked(vertCount * 12)));
        int triCount = zone.I32(clipMap + L.clipMap_t.triCount);
        w.U32((uint)triCount);
        if (triCount != 0)
            w.Raw(zone.Bytes(zone.U32(clipMap + L.clipMap_t.triIndices), checked(triCount * 6)));
        int uindCount = zone.I32(info + L.ClipInfo.nuinds);
        w.U32((uint)uindCount);
        if (uindCount != 0)
            w.Raw(zone.Bytes(zone.U32(info + L.ClipInfo.uinds), checked(uindCount * 2)));
        return w.ToArray();
    }

    sealed class Writer
    {
        readonly MemoryStream stream = new();
        public void U8(byte v) => stream.WriteByte(v);
        public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); stream.Write(b); }
        public void I16(short v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, v); stream.Write(b); }
        public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); stream.Write(b); }
        public void I32(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); stream.Write(b); }
        public void Raw(ReadOnlySpan<byte> bytes) => stream.Write(bytes);
        public byte[] ToArray() => stream.ToArray();
    }
}
