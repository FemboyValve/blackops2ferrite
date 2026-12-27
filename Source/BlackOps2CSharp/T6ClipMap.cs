using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

/// <summary>
/// The world model's retail clipMap_t as the "t6.clipmap" provider query data carries it (T6Content
/// T6ClipMapBlob, Docs/T6ClipMapQueryData.md): the BSP, leafs, leaf-brush trees, brushes with their sides and
/// vertices, materials, collision aabb trees, partitions and the terrain vertex/index arrays, all in retail order.
/// </summary>
internal sealed class T6ClipMap
{
    internal const string Key = "t6.clipmap";
    internal const uint FormatVersion = 1;
    const uint Magic = 0x4D433654; // 'T6CM'

    internal readonly record struct Plane(Vector3 Normal, float Dist, byte Type, byte SignBits);
    internal readonly record struct Node(int Plane, short Child0, short Child1);
    internal readonly record struct Leaf(ushort FirstCollAabbIndex, ushort CollAabbCount, int BrushContents,
        int TerrainContents, Vector3 Mins, Vector3 Maxs, int LeafBrushNode, short Cluster);
    /// <summary>cLeafBrushNode_s; FirstLeafBrush indexes <see cref="LeafBrushes"/> when LeafBrushCount &gt; 0.</summary>
    internal readonly record struct LeafBrushNode(byte Axis, short LeafBrushCount, int Contents,
        int FirstLeafBrush, float Dist, float Range, ushort ChildOffset0, ushort ChildOffset1);
    internal readonly record struct Material(int SurfaceFlags, int ContentFlags);
    internal readonly record struct BrushSide(int Plane, int CFlags, int SFlags);
    internal sealed record Brush(Vector3 Mins, int Contents, Vector3 Maxs, int NumSides, int FirstSide,
        int[] AxialCFlags, int[] AxialSFlags, int NumVerts, int FirstVert, int MaterialSurfaceFlags);
    internal readonly record struct AabbTree(Vector3 Origin, ushort MaterialIndex, ushort ChildCount,
        Vector3 HalfSize, int U);
    internal readonly record struct Partition(byte TriCount, int FirstTri, int NumUInds, int FirstUInd);

    public Plane[] Planes = [];
    public Node[] Nodes = [];
    public Leaf[] Leafs = [];
    public LeafBrushNode[] LeafBrushNodes = [];
    public ushort[] LeafBrushes = [];
    public Material[] Materials = [];
    public Brush[] Brushes = [];
    public BrushSide[] Sides = [];
    public Vector3[] BrushVerts = [];
    public AabbTree[] AabbTrees = [];
    public Partition[] Partitions = [];
    public Vector3[] Verts = [];
    public ushort[] TriIndices = [];
    public ushort[] UInds = [];

    public static T6ClipMap Parse(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        if (reader.U32() != Magic)
            throw new InvalidDataException("t6.clipmap: bad magic");
        var map = new T6ClipMap();
        map.Planes = reader.Array(static (ref Reader r) =>
        {
            Vector3 normal = r.Vec3();
            float dist = r.F32();
            byte type = r.U8();
            byte signBits = r.U8();
            r.Skip(2);
            return new Plane(normal, dist, type, signBits);
        });
        map.Nodes = reader.Array(static (ref Reader r) =>
        {
            int plane = (int)r.U32();
            short child0 = r.I16();
            short child1 = r.I16();
            return new Node(plane, child0, child1);
        });
        map.Leafs = reader.Array(static (ref Reader r) =>
        {
            ushort firstAabb = r.U16();
            ushort aabbCount = r.U16();
            int brushContents = r.I32();
            int terrainContents = r.I32();
            Vector3 mins = r.Vec3();
            Vector3 maxs = r.Vec3();
            int leafBrushNode = r.I32();
            short cluster = r.I16();
            r.Skip(2);
            return new Leaf(firstAabb, aabbCount, brushContents, terrainContents, mins, maxs, leafBrushNode, cluster);
        });
        map.LeafBrushNodes = reader.Array(static (ref Reader r) =>
        {
            byte axis = r.U8();
            r.Skip(1);
            short count = r.I16();
            int contents = r.I32();
            if (count > 0)
            {
                int first = (int)r.U32();
                r.Skip(8);
                return new LeafBrushNode(axis, count, contents, first, 0f, 0f, 0, 0);
            }
            float dist = r.F32();
            float range = r.F32();
            ushort child0 = r.U16();
            ushort child1 = r.U16();
            return new LeafBrushNode(axis, count, contents, -1, dist, range, child0, child1);
        });
        map.LeafBrushes = reader.Array(static (ref Reader r) => r.U16());
        map.Materials = reader.Array(static (ref Reader r) =>
        {
            int surfaceFlags = r.I32();
            int contentFlags = r.I32();
            return new Material(surfaceFlags, contentFlags);
        });
        map.Brushes = reader.Array(static (ref Reader r) =>
        {
            Vector3 mins = r.Vec3();
            int contents = r.I32();
            Vector3 maxs = r.Vec3();
            int numSides = (int)r.U32();
            int firstSide = (int)r.U32();
            int[] axialCFlags = r.Ints(6);
            int[] axialSFlags = r.Ints(6);
            int numVerts = (int)r.U32();
            int firstVert = (int)r.U32();
            int materialSurfaceFlags = r.I32();
            return new Brush(mins, contents, maxs, numSides, firstSide, axialCFlags, axialSFlags, numVerts,
                firstVert, materialSurfaceFlags);
        });
        map.Sides = reader.Array(static (ref Reader r) =>
        {
            int plane = (int)r.U32();
            int cflags = r.I32();
            int sflags = r.I32();
            return new BrushSide(plane, cflags, sflags);
        });
        map.BrushVerts = reader.Array(static (ref Reader r) => r.Vec3());
        map.AabbTrees = reader.Array(static (ref Reader r) =>
        {
            Vector3 origin = r.Vec3();
            ushort materialIndex = r.U16();
            ushort childCount = r.U16();
            Vector3 halfSize = r.Vec3();
            int u = r.I32();
            return new AabbTree(origin, materialIndex, childCount, halfSize, u);
        });
        map.Partitions = reader.Array(static (ref Reader r) =>
        {
            byte triCount = r.U8();
            r.Skip(3);
            int firstTri = r.I32();
            int nuinds = r.I32();
            int fuind = r.I32();
            return new Partition(triCount, firstTri, nuinds, fuind);
        });
        map.Verts = reader.Array(static (ref Reader r) => r.Vec3());
        map.TriIndices = reader.Array(static (ref Reader r) => r.U16(), 3);
        map.UInds = reader.Array(static (ref Reader r) => r.U16());
        if (!reader.AtEnd)
            throw new InvalidDataException("t6.clipmap: trailing bytes");
        map.Validate();
        return map;
    }

    void Validate()
    {
        foreach (Node node in Nodes)
        {
            if ((uint)node.Plane >= Planes.Length)
                throw new InvalidDataException("t6.clipmap: node plane out of range");
            foreach (short child in (ReadOnlySpan<short>)[node.Child0, node.Child1])
                if (child >= 0 ? child >= Nodes.Length : -1 - child >= Leafs.Length)
                    throw new InvalidDataException("t6.clipmap: node child out of range");
        }
        foreach (Plane plane in Planes)
            if (plane.SignBits >= 8)
                throw new InvalidDataException("t6.clipmap: plane signbits out of range");
        foreach (Brush brush in Brushes)
            if ((uint)brush.FirstSide + (uint)brush.NumSides > (uint)Sides.Length ||
                (uint)brush.FirstVert + (uint)brush.NumVerts > (uint)BrushVerts.Length)
                throw new InvalidDataException("t6.clipmap: brush range out of range");
        foreach (BrushSide side in Sides)
            if ((uint)side.Plane >= Planes.Length)
                throw new InvalidDataException("t6.clipmap: side plane out of range");
        foreach (Leaf leaf in Leafs)
            if ((uint)leaf.FirstCollAabbIndex + leaf.CollAabbCount > (uint)AabbTrees.Length)
                throw new InvalidDataException("t6.clipmap: leaf aabb range out of range");
        foreach (AabbTree tree in AabbTrees)
            if (tree.ChildCount == 0 ? (uint)tree.U >= (uint)Partitions.Length
                    : (uint)tree.U + tree.ChildCount > (uint)AabbTrees.Length)
                throw new InvalidDataException("t6.clipmap: aabb tree reference out of range");
        foreach (AabbTree tree in AabbTrees)
            if (tree.MaterialIndex >= Materials.Length)
                throw new InvalidDataException("t6.clipmap: aabb tree material out of range");
        // The leaf brush trees the world's leafs reach (colgeom_visitor_t::intersect_box_brushnode's walk, without
        // the contents mask, so a superset of what any query visits). The last node belongs to CM's temp box model:
        // it lists brush numBrushes, the box brush CM_InitBoxHull appends at run time, and no world leaf reaches it.
        var reached = new bool[LeafBrushNodes.Length];
        var stack = new Stack<int>();
        foreach (Leaf leaf in Leafs)
            if (leaf.LeafBrushNode != 0)
                stack.Push(leaf.LeafBrushNode);
        while (stack.Count > 0)
        {
            int index = stack.Pop();
            if ((uint)index >= (uint)LeafBrushNodes.Length)
                throw new InvalidDataException("t6.clipmap: leaf brush node out of range");
            if (reached[index])
                continue;
            reached[index] = true;
            LeafBrushNode node = LeafBrushNodes[index];
            if (node.LeafBrushCount > 0)
            {
                if ((uint)node.FirstLeafBrush + (uint)node.LeafBrushCount > (uint)LeafBrushes.Length)
                    throw new InvalidDataException("t6.clipmap: leaf brush list out of range");
                for (int b = 0; b < node.LeafBrushCount; ++b)
                    if (LeafBrushes[node.FirstLeafBrush + b] >= Brushes.Length)
                        throw new InvalidDataException("t6.clipmap: leaf brush out of range");
                continue;
            }
            if (node.LeafBrushCount < 0)
                stack.Push(index + 1);
            stack.Push(index + node.ChildOffset0);
            stack.Push(index + node.ChildOffset1);
        }
        foreach (Partition partition in Partitions)
            if ((uint)partition.FirstTri + partition.TriCount > (uint)(TriIndices.Length / 3) ||
                (uint)partition.FirstUInd + (uint)partition.NumUInds > (uint)UInds.Length)
                throw new InvalidDataException("t6.clipmap: partition range out of range");
        foreach (ushort index in TriIndices)
            if (index >= Verts.Length)
                throw new InvalidDataException("t6.clipmap: triangle index out of range");
        foreach (ushort index in UInds)
            if (index >= Verts.Length)
                throw new InvalidDataException("t6.clipmap: unique index out of range");
    }

    ref struct Reader
    {
        readonly ReadOnlySpan<byte> data;
        int offset;
        public Reader(ReadOnlySpan<byte> data) { this.data = data; offset = 0; }
        public readonly bool AtEnd => offset == data.Length;
        ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || offset + n > data.Length)
                throw new InvalidDataException("t6.clipmap: truncated");
            var s = data.Slice(offset, n);
            offset += n;
            return s;
        }
        public void Skip(int n) => Take(n);
        public byte U8() => Take(1)[0];
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        public Vector3 Vec3() => new(F32(), F32(), F32());
        public int[] Ints(int n)
        {
            var values = new int[n];
            for (int i = 0; i < n; ++i)
                values[i] = I32();
            return values;
        }
        public delegate T Element<T>(ref Reader reader);
        public T[] Array<T>(Element<T> read, int multiple = 1)
        {
            uint count = U32();
            if (count > 50_000_000 / (uint)multiple)
                throw new InvalidDataException("t6.clipmap: excessive count");
            var values = new T[count * (uint)multiple];
            for (int i = 0; i < values.Length; ++i)
                values[i] = read(ref this);
            return values;
        }
    }
}
