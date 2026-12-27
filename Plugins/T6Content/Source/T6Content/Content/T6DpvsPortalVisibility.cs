using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using T6.Content.Loader;

namespace T6.Content;

/// <summary>Inputs owned by the scene DPVS producer. Supplying these enables the
/// normal loaded-world portal path; it does not authenticate a captured player view.</summary>
public sealed record T6DpvsPortalInputs(float[] InverseViewProjectionMatrix, Vector4 NearPlane,
    Vector4? FarPlane, float PortalMinClipArea, float PortalBevels, int PortalWalkLimit,
    int PortalMinRecurseDepth)
{
    public int[] ForceInvisibleCellIndices { get; init; } = [];

    /// <summary>Scene-camera composition using the original matrix inverse owner.
    /// Near-plane offset and portal dvar values must come from their source owner.</summary>
    public static T6DpvsPortalInputs FromCamera(Vector3 origin, Vector3 forward, float[] viewProjection,
        float nearPlaneOffset = .1f, float? farPlaneDistance = null, float portalMinClipArea = .02f, float portalBevels = .7f,
        int portalWalkLimit = 0, int portalMinRecurseDepth = 2)
    {
        Vector4 near = new(forward, T6DpvsPortalVisibility.Sub(nearPlaneOffset, T6DpvsPortalVisibility.Dot(forward, origin)));
        Vector3 backward = new(T6DpvsPortalVisibility.Neg(forward.X), T6DpvsPortalVisibility.Neg(forward.Y), T6DpvsPortalVisibility.Neg(forward.Z));
        Vector4? far = farPlaneDistance is { } distance
            ? new Vector4(backward, T6DpvsPortalVisibility.Sub(distance, T6DpvsPortalVisibility.Dot(backward, origin))) : null;
        return new(T6DpvsPortalMatrix.Inverse(viewProjection), near, far, portalMinClipArea, portalBevels, portalWalkLimit, portalMinRecurseDepth);
    }
}

/// <summary>Queued/clipped R_VisitPortals family (ZM007207b0/007204d0).
/// Reads loaded GfxCell/GfxPortal objects. Writable portal state belongs exclusively
/// to this walk, rather than leaking frame-local hull pointers into zone memory.</summary>
internal sealed class T6DpvsPortalVisibility
{
    readonly XMemory memory;
    readonly uint cells;
    readonly int cellCount;
    readonly Vector3 origin;
    readonly float[] matrix, inverse;
    readonly T6DpvsPortalInputs input;
    readonly Vector4[] occluders;
    readonly Action<int, Vector4[]> submit;
    readonly Dictionary<uint, Portal> portals = [];
    readonly List<(Portal Portal, float Distance)> queue = [];
    readonly List<int> submitted = [];
    readonly HashSet<int> invisible;
    int hullPools, walks;

    sealed class Portal(uint address, int cell, Vector4 plane, Vector3[] vertices, Vector3 axis0,
        Vector3 axis1, Vector3 mins, Vector3 maxs)
    {
        internal readonly uint Address = address;
        internal readonly int Cell = cell;
        internal readonly Vector4 Plane = plane;
        internal readonly Vector3[] Vertices = vertices;
        internal readonly Vector3 Axis0 = axis0, Axis1 = axis1, Mins = mins, Maxs = maxs;
        internal bool Queued, Ancestor;
        internal byte Depth;
        internal Portal? Parent;
        internal List<Vector2>? Points;
    }

    T6DpvsPortalVisibility(XMemory memory, uint cells, int cellCount, Vector3 origin,
        float[] matrix, T6DpvsPortalInputs input, Vector4[] occluders, Action<int, Vector4[]> submit)
    {
        this.memory = memory; this.cells = cells; this.cellCount = cellCount; this.origin = origin;
        this.matrix = matrix; this.input = input; inverse = input.InverseViewProjectionMatrix;
        this.occluders = occluders; this.submit = submit;
        if (matrix.Length != 16 || inverse.Length != 16) throw new ArgumentException("Portal matrices require sixteen values");
        invisible = new(input.ForceInvisibleCellIndices);
        if (invisible.Any(i => i < 0 || i >= cellCount)) throw new InvalidDataException("Invalid forced-invisible cell");
    }

    internal static int[] Walk(XMemory memory, uint cells, int cellCount, int start, Vector3 origin,
        float[] matrix, Vector4[] planes, T6DpvsPortalInputs input, Vector4[] occluders,
        Action<int, Vector4[]> submit)
    {
        if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original portal arithmetic requires SSE");
        var walk = new T6DpvsPortalVisibility(memory, cells, cellCount, origin, matrix, input, occluders, submit);
        walk.Visit(start, null, input.NearPlane, planes.ToList(), 14, 0, true);
        while (walk.queue.Count != 0)
        {
            Portal portal = walk.Next();
            Vector2[] hull = T6DpvsPortalHull.Build(portal.Points!.ToArray());
            portal.Points = null; --walk.hullPools;
            if (hull.Length == 0) continue;
            if (++walk.walks == input.PortalWalkLimit) break;
            Vector3 normal = new(portal.Plane.X, portal.Plane.Y, portal.Plane.Z);
            Vector3 offset = Scale(normal, Neg(portal.Plane.W));
            Vector3[] winding = hull.Select(p => Sum(Sum(Scale(portal.Axis0, p.X), offset), Scale(portal.Axis1, p.Y))).ToArray();
            var childPlanes = walk.ClipPlanes(winding, out bool clip);
            if (portal.Depth < input.PortalMinRecurseDepth) clip = true;
            walk.Visit(portal.Cell, portal, portal.Plane, childPlanes, 16, portal.Depth + 1, clip);
        }
        // Queue and hull pool storage retire with this owner, including walk-limit exit.
        return walk.submitted.Distinct().ToArray();
    }

    int CellIndex(uint cell)
    {
        long offset = (long)cell - cells;
        if (offset < 0 || offset % L.GfxCell.Size != 0 || offset / L.GfxCell.Size >= cellCount)
            throw new InvalidDataException("Portal destination is not a loaded GfxCell");
        return (int)(offset / L.GfxCell.Size);
    }

    IEnumerable<Portal> ForCell(int index)
    {
        uint cell = checked(cells + (uint)index * L.GfxCell.Size);
        int count = memory.I32(cell + L.GfxCell.portalCount);
        uint pointer = memory.U32(cell + L.GfxCell.portals);
        if (count < 0 || (count != 0 && pointer == 0)) throw new InvalidDataException("Invalid loaded portal array");
        for (int i = 0; i < count; ++i)
        {
            uint address = checked(pointer + (uint)i * L.GfxPortal.Size);
            if (!portals.TryGetValue(address, out Portal? portal))
            {
                uint vertices = memory.U32(address + L.GfxPortal.vertices);
                int vertexCount = memory.U8(address + L.GfxPortal.vertexCount);
                if (vertexCount > 128 || (vertexCount != 0 && vertices == 0)) throw new InvalidDataException("Invalid portal winding");
                Vector3[] winding = Enumerable.Range(0, vertexCount).Select(j => Vec(checked(vertices + (uint)j * 12))).ToArray();
                portal = new(address, CellIndex(memory.U32(address + L.GfxPortal.cell)), Plane(address + L.GfxPortal.plane),
                    winding, Vec(address + L.GfxPortal.hullAxis), Vec(address + L.GfxPortal.hullAxis + 12),
                    Vec(address + L.GfxPortal.bounds), Vec(address + L.GfxPortal.bounds + 12));
                portals.Add(address, portal);
            }
            yield return portal;
        }
    }

    void Submit(int cell, List<Vector4> planes)
    {
        if (invisible.Contains(cell)) return;
        submit(cell, planes.ToArray()); submitted.Add(cell);
    }

    int Visit(int cell, Portal? parent, Vector4 parentPlane, List<Vector4> planes, int capacity, int depth, bool clip)
    {
        int result = planes.Count;
        Submit(cell, planes);
        for (Portal? p = parent; p is not null; p = p.Parent) p.Ancestor = true;
        if (!clip)
        {
            var further = new List<int>();
            Further(cell, parentPlane, planes, further);
            foreach (int i in further) Submit(i, planes);
        }
        else foreach (Portal p in ForCell(cell))
        {
            float distance = Distance(p.Plane, origin);
            if (p.Ancestor || !(distance <= .125f) || Behind(p, planes) || T6DpvsOccluders.Test(p.Mins, p.Maxs, occluders)) continue;
            if (distance <= -.125f)
            {
                Vector3[] chopped = Chop(p, parentPlane, planes);
                if (chopped.Length == 0) continue;
                foreach (Vector3 v in chopped) AddPoint(p, v);
                if (!p.Queued) { p.Depth = unchecked((byte)depth); p.Parent = parent; Enqueue(p); }
                else { p.Depth = (byte)Math.Min(depth, p.Depth); if (p.Parent != parent) p.Parent = null; }
            }
            else if (Contains(p, origin))
            {
                p.Parent = null;
                if (planes.Count < capacity)
                {
                    planes.Add(parentPlane);
                    int parentCount = planes.Count;
                    result = Math.Max(result, Visit(p.Cell, p, p.Plane, planes, capacity, p.Depth + 1, true));
                    if (planes.Count > parentCount) planes.RemoveRange(parentCount, planes.Count - parentCount);
                }
            }
        }
        for (Portal? p = parent; p is not null; p = p.Parent) p.Ancestor = false;
        return result;
    }

    void Further(int cell, Vector4 parentPlane, List<Vector4> planes, List<int> further)
    {
        foreach (Portal p in ForCell(cell))
            if (!further.Contains(p.Cell) && !p.Ancestor && Distance(p.Plane, origin) <= .125f &&
                !Behind(p, planes) && Chop(p, parentPlane, planes).Length != 0)
            {
                if (further.Count == 256) throw new InvalidDataException("Original further-cell buffer exceeded");
                further.Add(p.Cell); Further(p.Cell, parentPlane, planes, further);
            }
    }

    internal static bool Behind(Vector3[] vertices, IEnumerable<Vector4> planes) =>
        planes.Any(p => vertices.All(v => Distance(p, v) <= 0));
    static bool Behind(Portal p, IEnumerable<Vector4> planes) => Behind(p.Vertices, planes);

    Vector3[] Chop(Portal portal, Vector4 parent, List<Vector4> planes)
    {
        Vector3[] vertices = ChopWinding(portal.Vertices, parent);
        if (input.FarPlane is { } far) vertices = ChopWinding(vertices, far);
        foreach (Vector4 plane in planes) { vertices = ChopWinding(vertices, plane); if (vertices.Length == 0) break; }
        return vertices;
    }

    // ZM R_ChopPortalWinding: classify (distance - 0.001), then compare
    // against +/-0.001. On-plane vertices alone do not retain a winding.
    internal static Vector3[] ChopWinding(Vector3[] vertices, Vector4 plane)
    {
        float[] distances = vertices.Select(v => Sub(Distance(plane, v), .001f)).ToArray();
        int[] sides = distances.Select(d => d < -.001f ? 1 : d > .001f ? 0 : 2).ToArray();
        if (!sides.Contains(0)) return [];
        if (!sides.Contains(1)) return vertices;
        var output = new List<Vector3>();
        for (int i = 0; i < vertices.Length && output.Count <= 127; ++i)
        {
            int next = (i + 1) % vertices.Length;
            if (sides[i] != 1) output.Add(vertices[i]);
            if (sides[i] != 2 && sides[next] != 2 && sides[next] != sides[i])
                output.Add(Sum(vertices[i], Scale(Difference(vertices[next], vertices[i]), Div(distances[i], Sub(distances[i], distances[next])))));
        }
        return output.ToArray();
    }

    void AddPoint(Portal p, Vector3 vertex)
    {
        if (p.Points is null)
        {
            if (hullPools == 256) throw new InvalidDataException("More than 256 queued portal hulls");
            ++hullPools; p.Points = [];
        }
        else if (p.Points.Count == 64)
        {
            Vector2[] hull = T6DpvsPortalHull.Build(p.Points.ToArray());
            if (hull.Length >= 64) throw new InvalidDataException("More than 64 points on a clipped portal convex hull");
            p.Points = hull.ToList();
        }
        p.Points.Add(new(Dot(p.Axis0, vertex), Dot(p.Axis1, vertex)));
    }

    void Enqueue(Portal p)
    {
        if (queue.Count == 256) throw new InvalidDataException("More than 256 queued portals");
        p.Queued = true;
        float distance = Furthest(p.Vertices, input.NearPlane);
        int index = queue.Count; queue.Add((p, distance));
        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            if (!(distance < queue[parent].Distance)) break;
            queue[index] = queue[parent]; index = parent;
        }
        queue[index] = (p, distance);
    }

    Portal Next()
    {
        Portal result = queue[0].Portal; result.Queued = false;
        var tail = queue[^1]; queue.RemoveAt(queue.Count - 1);
        if (queue.Count == 0) return result;
        int index = 0;
        while (index * 2 + 1 < queue.Count)
        {
            int child = index * 2 + 1;
            if (child + 1 < queue.Count && queue[child + 1].Distance < queue[child].Distance) ++child;
            if (tail.Distance <= queue[child].Distance) break;
            queue[index] = queue[child]; index = child;
        }
        queue[index] = tail; return result;
    }

    List<Vector4> ClipPlanes(Vector3[] winding, out bool clip)
    {
        Vector3[] normals = SideNormals(winding, origin);
        (Vector2 mins, Vector2 maxs) = Project(winding, out clip);
        Vector3[] corners = [Unproject(mins.X, maxs.Y), Unproject(mins.X, mins.Y), Unproject(maxs.X, mins.Y), Unproject(maxs.X, maxs.Y)];
        Vector3[] bevels = SideNormals(corners, origin);
        var planes = new List<Vector4>();
        for (int i = 0; i < 4; ++i)
            if (winding.Length > 10 || !normals.Any(n => Dot(n, bevels[i]) > input.PortalBevels))
                planes.Add(new(bevels[i], Sub(.001f, Dot(bevels[i], corners[i]))));
        if (winding.Length <= 10)
            for (int i = 0; i < winding.Length; ++i)
                if (Dot(normals[i], normals[i]) != 0) planes.Add(new(normals[i], Sub(.001f, Dot(normals[i], winding[i]))));
        float nearest = Nearest(winding, input.NearPlane);
        Vector4 near = input.NearPlane;
        if (nearest > 0) near.W = Sub(near.W, nearest);
        planes.Add(near);
        if (input.FarPlane is { } far) planes.Add(far);
        return planes;
    }

    (Vector2, Vector2) Project(Vector3[] winding, out bool clip)
    {
        Vector2 mins = new(1), maxs = new(-1);
        Vector2[] points = new Vector2[winding.Length];
        for (int i = 0; i < winding.Length; ++i)
        {
            Vector3 v = winding[i]; float w = Row(matrix, v, 3);
            if (w < .125f) { clip = true; return (new(-1), new(1)); }
            float inverseW = Div(1, w);
            points[i] = new(Mul(Row(matrix, v, 0), inverseW), Mul(Row(matrix, v, 1), inverseW));
            mins = Vector2.Min(mins, points[i]); maxs = Vector2.Max(maxs, points[i]);
        }
        clip = false;
        if (input.PortalMinClipArea <= Mul(Mul(Sub(maxs.Y, mins.Y), Sub(maxs.X, mins.X)), .25f))
        {
            float area = 0;
            float Term(int i) => Mul(Sub(points[(i + 1) % points.Length].Y, points[(i - 1) % points.Length].Y), points[i % points.Length].X);
            int index = 1;
            if (points.Length > 3)
                do
                {
                    area = Add(Term(index + 3), Add(Add(Add(Term(index), area), Term(index + 1)), Term(index + 2)));
                    index += 4;
                } while (index <= points.Length - 3);
            for (; index <= points.Length; ++index) area = Add(area, Term(index));
            clip = input.PortalMinClipArea <= Mul(area, .125f);
        }
        return (mins, maxs);
    }

    Vector3 Unproject(float x, float y)
    {
        float Row(int column) => Add(Add(Add(Mul(inverse[4 + column], y), Mul(inverse[column], x)), inverse[8 + column]), inverse[12 + column]);
        float inverseW = Div(1, Row(3));
        return new(Mul(Row(0), inverseW), Mul(Row(1), inverseW), Mul(Row(2), inverseW));
    }

    internal static Vector3[] SideNormals(Vector3[] winding, Vector3 origin)
    {
        var result = new Vector3[winding.Length];
        for (int i = 0; i < winding.Length; ++i)
        {
            Vector3 a = Difference(winding[i], origin), b = Difference(winding[(i + 1) % winding.Length], origin);
            Vector3 normal = new(Sub(Mul(b.Y, a.Z), Mul(a.Y, b.Z)), Sub(Mul(a.X, b.Z), Mul(b.X, a.Z)), Sub(Mul(b.X, a.Y), Mul(a.X, b.Y)));
            float length = Sse.SqrtScalar(Vector128.CreateScalar(Dot(normal, normal))).ToScalar();
            if (length <= 0) length = 1;
            result[i] = Scale(normal, Div(1, length));
        }
        return result;
    }

    static bool Contains(Portal portal, Vector3 point) => Contains(portal.Vertices, portal.Plane, point);

    internal static bool Contains(Vector3[] vertices, Vector4 plane, Vector3 point)
    {
        float xx = Mul(plane.X, plane.X), yy = Mul(plane.Y, plane.Y), zz = Mul(plane.Z, plane.Z);
        int a, b;
        if (xx <= zz && yy <= zz) { a = plane.Z > 0 ? 0 : 1; b = plane.Z > 0 ? 1 : 0; }
        else if (xx <= yy && zz <= yy) { a = plane.Y > 0 ? 2 : 0; b = plane.Y > 0 ? 0 : 2; }
        else { a = plane.X > 0 ? 1 : 2; b = plane.X > 0 ? 2 : 1; }
        float Component(Vector3 v, int index) => index == 0 ? v.X : index == 1 ? v.Y : v.Z;
        for (int i = 0; i < vertices.Length; ++i)
        {
            Vector3 previous = vertices[(i + vertices.Length - 1) % vertices.Length], current = vertices[i];
            float distance = Add(Mul(Sub(Component(point, b), Component(previous, b)), Sub(Component(previous, a), Component(current, a))),
                Mul(Sub(Component(point, a), Component(previous, a)), Sub(Component(current, b), Component(previous, b))));
            if (distance < 0) return false;
        }
        return true;
    }

    Vector3 Vec(uint a) => new(memory.F32(a), memory.F32(a + 4), memory.F32(a + 8));
    Vector4 Plane(uint a) => new(memory.F32(a), memory.F32(a + 4), memory.F32(a + 8), memory.F32(a + 12));
    internal static float Nearest(Vector3[] winding, Vector4 plane) => Support(winding, plane, false);
    internal static float Furthest(Vector3[] winding, Vector4 plane) => Support(winding, plane, true);
    // ZM0071a950/0071a600 follow convex support in one direction and stop at
    // the first reversal. The original returns XMM0, not the reconstructed
    // min/max of Ghidra temporaries (which were reused for plane coefficients).
    static float Support(Vector3[] winding, Vector4 plane, bool maximum)
    {
        if (winding.Length == 0) throw new InvalidDataException("Original winding support requires an owned vertex");
        float first = Distance(plane, winding[0]), last = Distance(plane, winding[^1]);
        bool backwards = maximum ? !(first > last) : !(last > first);
        float result = backwards ? last : first;
        int start = backwards ? winding.Length - 2 : 1, end = backwards ? 0 : winding.Length - 1, step = backwards ? -1 : 1;
        for (int i = start; i != end && i >= 0 && i < winding.Length; i += step)
        {
            Vector3 v = winding[i];
            float next = Add(Add(Add(Mul(v.X, plane.X), Mul(v.Y, plane.Y)), Mul(v.Z, plane.Z)), plane.W);
            if (maximum ? result > next : next > result) break;
            result = next;
        }
        return result;
    }
    internal static float Distance(Vector4 p, Vector3 v) => Add(Add(Add(Mul(v.Y, p.Y), Mul(v.X, p.X)), Mul(v.Z, p.Z)), p.W);
    static float Row(float[] m, Vector3 v, int c) => Add(Add(Add(Mul(m[4 + c], v.Y), Mul(m[c], v.X)), Mul(m[8 + c], v.Z)), m[12 + c]);
    internal static float Dot(Vector3 a, Vector3 b) => Add(Add(Mul(a.Y, b.Y), Mul(a.X, b.X)), Mul(a.Z, b.Z));
    internal static Vector3 Scale(Vector3 v, float s) => new(Mul(v.X, s), Mul(v.Y, s), Mul(v.Z, s));
    internal static Vector3 Sum(Vector3 a, Vector3 b) => new(Add(a.X, b.X), Add(a.Y, b.Y), Add(a.Z, b.Z));
    internal static Vector3 Difference(Vector3 a, Vector3 b) => new(Sub(a.X, b.X), Sub(a.Y, b.Y), Sub(a.Z, b.Z));
    internal static float Neg(float value) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(value) ^ int.MinValue);
    internal static float Mul(float a, float b) => Sse.MultiplyScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
    internal static float Add(float a, float b) => Sse.AddScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
    internal static float Sub(float a, float b) => Sse.SubtractScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
    internal static float Div(float a, float b) => Sse.DivideScalar(Vector128.CreateScalar(a), Vector128.CreateScalar(b)).ToScalar();
}
