using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Ferrite.Managed;
using T6.Content.Loader;
using static T6.Content.T6DpvsPortalVisibility;

namespace T6.Content;
internal delegate void T6BoundedDpvsSubmission(int sourceCellIndex, ReadOnlySpan<Vector4> planes);

// One bounded source walk. All source-count data and portal pools are physically allocated
// through the supplied resource; fixed numerical winding scratch stays on the stack.
internal sealed class T6BoundedDpvsPortalWalk : IDisposable
{
    struct Portal
    {
        internal uint Address, Vertices;
        internal int Count, Cell, Parent, Pool, PointCount, Depth, Queued, Ancestor;
        internal Vector4 Plane;
        internal Vector3 Axis0, Axis1, Mins, Maxs;
    }
    struct QueuedPortal { internal int Index; internal float Distance; }
    readonly XMemory memory;
    readonly uint gfx, cells;
    readonly int cellCount;
    readonly Vector3 origin;
    readonly T6DpvsPortalInputs input;
    readonly CancellationToken cancellation;
    readonly T6BoundedDpvsSubmission? observeSubmission;
    T6DpvsBuffer<Portal>? portals;
    T6DpvsBuffer<QueuedPortal>? queue;
    T6DpvsBuffer<Vector2>? points;
    T6DpvsBuffer<byte>? pools, models, surfaces, submitted;
    T6DpvsBuffer<uint>? active;
    T6DpvsBuffer<int>? submissionOrder;
    T6DpvsBuffer<Vector4>? occluders;
    readonly T6DpvsBuffer<float> matrix;
    readonly T6DpvsBuffer<Vector4> originalOccluders;
    T6DpvsBuffer<float>? inverse;
    T6DpvsBuffer<int>? invisible;
    int portalCount, queueCount, walks, submissionCount;
    internal Span<byte> ModelMask => models!.Values;
    internal Span<byte> SurfaceMask => surfaces!.Values;
    internal Span<byte> CellMask => submitted!.Values;
    internal ReadOnlySpan<int> SubmittedCells => submissionOrder!.Values[..submissionCount];

    internal T6BoundedDpvsPortalWalk(IExternalContentSourceResource resource, XMemory memory,
        uint gfx, int modelCount, int surfaceCount, Vector3 origin, T6DpvsBuffer<float> matrix,
        T6DpvsBuffer<Vector4> cameraOccluders, T6DpvsPortalInputs input, CancellationToken cancellation,
        T6BoundedDpvsSubmission? observeSubmission = null)
    {
        this.memory = memory; this.gfx = gfx; this.origin = origin; this.matrix = matrix;
        this.originalOccluders = cameraOccluders; this.input = input; this.cancellation = cancellation;
        this.observeSubmission = observeSubmission;
        cellCount = memory.I32(gfx + L.GfxWorld.dpvsPlanes + L.GfxWorldDpvsPlanes.cellCount);
        cells = memory.U32(gfx + L.GfxWorld.cells);
        if (cellCount < 0 || (cellCount != 0 && cells == 0)) throw new InvalidDataException("Invalid source DPVS cells");
        int portalCapacity = 0, treeCapacity = 0;
        for (int i = 0; i < cellCount; ++i)
        {
            uint cell = checked(cells + (uint)i * L.GfxCell.Size);
            int pc = memory.I32(cell + L.GfxCell.portalCount), tc = memory.I32(cell + L.GfxCell.aabbTreeCount);
            if (pc < 0 || tc < 0) throw new InvalidDataException("Invalid source DPVS storage count");
            portalCapacity = checked(portalCapacity + pc); treeCapacity = checked(treeCapacity + tc);
        }
        try
        {
            portals = new(resource, portalCapacity, ExternalContentSourceAllocationClass.Temporary);
            queue = new(resource, 256, ExternalContentSourceAllocationClass.Temporary);
            points = new(resource, 256 * 64, ExternalContentSourceAllocationClass.Temporary);
            pools = new(resource, 256, ExternalContentSourceAllocationClass.Temporary);
            models = new(resource, modelCount, ExternalContentSourceAllocationClass.Temporary);
            surfaces = new(resource, surfaceCount, ExternalContentSourceAllocationClass.Temporary);
            submitted = new(resource, cellCount, ExternalContentSourceAllocationClass.Temporary);
            submissionOrder = new(resource, cellCount, ExternalContentSourceAllocationClass.Temporary);
            active = new(resource, treeCapacity, ExternalContentSourceAllocationClass.Temporary);
            occluders = new(resource, cameraOccluders.Values.Length, ExternalContentSourceAllocationClass.Temporary);
            inverse = new(resource, 16, ExternalContentSourceAllocationClass.Temporary);
            if (input.InverseViewProjectionMatrix.Length != 16 || input.ForceInvisibleCellIndices.Length > cellCount)
                throw new ArgumentException("Invalid bounded portal inputs");
            input.InverseViewProjectionMatrix.AsSpan().CopyTo(inverse.Values);
            invisible = new(resource, input.ForceInvisibleCellIndices.Length, ExternalContentSourceAllocationClass.Temporary);
            input.ForceInvisibleCellIndices.AsSpan().CopyTo(invisible.Values);
            foreach (int index in invisible.Values)
                if ((uint)index >= (uint)cellCount) throw new InvalidDataException("Invalid forced-invisible cell");
        }
        catch { Dispose(); throw; }
    }
    internal void Run(int cameraCell, ReadOnlySpan<Vector4> initialPlanes)
    {
        if ((uint)(cameraCell + 1) > (uint)cellCount || initialPlanes.Length > 16 || matrix.Values.Length != 16)
            throw new ArgumentException("Invalid bounded source camera");
        if (!Sse.IsSupported) throw new PlatformNotSupportedException("Original portal arithmetic requires SSE");
        if (cameraCell < 0)
        {
            for (int i = 0; i < cellCount; ++i)
            {
                Submit(i, initialPlanes);
                // Preserve original outside-camera diagnostic submission ordering, including
                // cells excluded by the explicit force-invisible input.
                if (submitted!.Values[i] == 0) { submitted.Values[i] = 1; submissionOrder!.Values[submissionCount++] = i; }
            }
            return;
        }
        Span<Vector4> planes = stackalloc Vector4[16]; initialPlanes.CopyTo(planes);
        int count = initialPlanes.Length;
        Visit(cameraCell, -1, input.NearPlane, planes, ref count, 14, 0, true);
        Span<Vector2> copy = stackalloc Vector2[64], hull = stackalloc Vector2[64];
        Span<Vector3> winding = stackalloc Vector3[64];
        Span<Vector4> child = stackalloc Vector4[16];
        while (queueCount != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            int index = Next(); ref Portal portal = ref portals!.Values[index];
            points!.Values.Slice(portal.Pool * 64, portal.PointCount).CopyTo(copy);
            int hullCount = T6BoundedDpvsHull.Build(copy[..portal.PointCount], hull);
            pools!.Values[portal.Pool] = 0; portal.Pool = -1; portal.PointCount = 0;
            if (hullCount == 0) continue;
            if (++walks == input.PortalWalkLimit) break;
            Vector3 normal = new(portal.Plane.X, portal.Plane.Y, portal.Plane.Z), offset = Scale(normal, Neg(portal.Plane.W));
            for (int i = 0; i < hullCount; ++i) winding[i] = Sum(Sum(Scale(portal.Axis0, hull[i].X), offset), Scale(portal.Axis1, hull[i].Y));
            int childCount = ClipPlanes(winding[..hullCount], child, out bool clip);
            if (portal.Depth < input.PortalMinRecurseDepth) clip = true;
            Visit(portal.Cell, index, portal.Plane, child, ref childCount, 16, portal.Depth + 1, clip);
        }
    }
    ReadOnlySpan<Vector3> Vertices(Portal portal) => MemoryMarshal.Cast<byte, Vector3>(memory.Span(portal.Vertices, checked(portal.Count * 12)));
    int Get(uint address)
    {
        for (int i = 0; i < portalCount; ++i) if (portals!.Values[i].Address == address) return i;
        if (portalCount == portals!.Values.Length) throw new ExternalContentSourceCapacityException();
        int index = portalCount++;
        ref Portal portal = ref portals.Values[index];
        uint cell = memory.U32(address + L.GfxPortal.cell);
        long offset = (long)cell - cells;
        if (offset < 0 || offset % L.GfxCell.Size != 0 || offset / L.GfxCell.Size >= cellCount) throw new InvalidDataException("Invalid portal cell");
        portal.Address = address; portal.Cell = (int)(offset / L.GfxCell.Size);
        portal.Vertices = memory.U32(address + L.GfxPortal.vertices); portal.Count = memory.U8(address + L.GfxPortal.vertexCount);
        if (portal.Count > 128 || (portal.Count != 0 && portal.Vertices == 0)) throw new InvalidDataException("Invalid portal winding");
        portal.Plane = Plane(address + L.GfxPortal.plane); portal.Axis0 = Vec(address + L.GfxPortal.hullAxis);
        portal.Axis1 = Vec(address + L.GfxPortal.hullAxis + 12); portal.Mins = Vec(address + L.GfxPortal.bounds); portal.Maxs = Vec(address + L.GfxPortal.bounds + 12);
        portal.Parent = portal.Pool = -1;
        return index;
    }
    void Submit(int cell, ReadOnlySpan<Vector4> planes)
    {
        cancellation.ThrowIfCancellationRequested();
        if (invisible!.Values.Contains(cell)) return;
        observeSubmission?.Invoke(cell, planes);
        originalOccluders.Values.CopyTo(occluders!.Values);
        T6DpvsStaticVisibility.MarkCellBounded(memory, gfx + L.GfxWorld.dpvs,
            checked(cells + (uint)cell * L.GfxCell.Size), planes, models!.Values, surfaces!.Values, occluders.Values, active!.Values);
        if (submitted!.Values[cell] == 0)
        { submitted.Values[cell] = 1; submissionOrder!.Values[submissionCount++] = cell; }
    }
    int Visit(int cell, int parent, Vector4 parentPlane, Span<Vector4> planes, ref int count, int capacity, int depth, bool clip)
    {
        cancellation.ThrowIfCancellationRequested();
        int result = count; Submit(cell, planes[..count]);
        SetAncestors(parent, 1);
        try
        {
            if (!clip)
            {
                Span<int> further = stackalloc int[256]; int furtherCount = 0;
                Further(cell, parentPlane, planes[..count], further, ref furtherCount);
                for (int i = 0; i < furtherCount; ++i) Submit(further[i], planes[..count]);
            }
            else
            {
                uint source = checked(cells + (uint)cell * L.GfxCell.Size), address = memory.U32(source + L.GfxCell.portals);
                int pc = memory.I32(source + L.GfxCell.portalCount);
                Span<Vector3> chopped = stackalloc Vector3[129];
                for (int i = 0; i < pc; ++i)
                {
                    int index = Get(checked(address + (uint)i * L.GfxPortal.Size)); ref Portal portal = ref portals!.Values[index];
                    float distance = Distance(portal.Plane, origin);
                    if (portal.Ancestor != 0 || !(distance <= .125f) || Behind(Vertices(portal), planes[..count]) || T6DpvsOccluders.Test(portal.Mins, portal.Maxs, originalOccluders.Values)) continue;
                    if (distance <= -.125f)
                    {
                        int n = Chop(portal, parentPlane, planes[..count], chopped);
                        if (n == 0) continue;
                        for (int j = 0; j < n; ++j) AddPoint(index, chopped[j]);
                        if (portal.Queued == 0) { portal.Depth = unchecked((byte)depth); portal.Parent = parent; Enqueue(index); }
                        else { portal.Depth = Math.Min(depth, portal.Depth); if (portal.Parent != parent) portal.Parent = -1; }
                    }
                    else if (Contains(Vertices(portal), portal.Plane, origin))
                    {
                        portal.Parent = -1;
                        if (count < capacity)
                        {
                            planes[count++] = parentPlane; int parentCount = count;
                            result = Math.Max(result, Visit(portal.Cell, index, portal.Plane, planes, ref count, capacity, portal.Depth + 1, true));
                            if (count > parentCount) count = parentCount;
                        }
                    }
                }
            }
        }
        finally { SetAncestors(parent, 0); }
        return result;
    }
    void SetAncestors(int parent, int value)
    {
        int length = 0;
        for (int i = parent; i >= 0; i = portals!.Values[i].Parent)
        {
            if (++length > portalCount) throw new InvalidDataException("Cyclic portal parent chain");
            portals!.Values[i].Ancestor = value;
        }
    }
    void Further(int cell, Vector4 parentPlane, ReadOnlySpan<Vector4> planes, Span<int> further, ref int count)
    {
        cancellation.ThrowIfCancellationRequested();
        uint source = checked(cells + (uint)cell * L.GfxCell.Size), address = memory.U32(source + L.GfxCell.portals);
        int pc = memory.I32(source + L.GfxCell.portalCount);
        Span<Vector3> chopped = stackalloc Vector3[129];
        for (int i = 0; i < pc; ++i)
        {
            int index = Get(checked(address + (uint)i * L.GfxPortal.Size)); var portal = portals!.Values[index];
            if (further[..count].Contains(portal.Cell) || portal.Ancestor != 0 || !(Distance(portal.Plane, origin) <= .125f) || Behind(Vertices(portal), planes)) continue;
            if (Chop(portal, parentPlane, planes, chopped) == 0) continue;
            if (count == 256) throw new InvalidDataException("Original further-cell buffer exceeded");
            further[count++] = portal.Cell; Further(portal.Cell, parentPlane, planes, further, ref count);
        }
    }
    int Chop(Portal portal, Vector4 parent, ReadOnlySpan<Vector4> planes, Span<Vector3> output)
    {
        Span<Vector3> a = stackalloc Vector3[129], b = stackalloc Vector3[129];
        int count = ChopWinding(Vertices(portal), parent, a);
        if (input.FarPlane is { } far) { count = ChopWinding(a[..count], far, b); b[..count].CopyTo(a); }
        foreach (var plane in planes) { count = ChopWinding(a[..count], plane, b); b[..count].CopyTo(a); if (count == 0) break; }
        a[..count].CopyTo(output); return count;
    }
    internal static int ChopWinding(ReadOnlySpan<Vector3> vertices, Vector4 plane, Span<Vector3> output)
    {
        if (vertices.Length > 129 || output.Length < 129) throw new ArgumentException("Bounded portal winding storage exceeded");
        Span<float> distances = stackalloc float[129]; Span<int> sides = stackalloc int[129]; bool front = false, back = false;
        for (int i = 0; i < vertices.Length; ++i)
        {
            distances[i] = Sub(Distance(plane, vertices[i]), .001f);
            sides[i] = distances[i] < -.001f ? 1 : distances[i] > .001f ? 0 : 2;
            front |= sides[i] == 0; back |= sides[i] == 1;
        }
        if (!front) return 0;
        if (!back) { vertices.CopyTo(output); return vertices.Length; }
        int count = 0;
        for (int i = 0; i < vertices.Length && count <= 127; ++i)
        {
            int next = (i + 1) % vertices.Length;
            if (sides[i] != 1) output[count++] = vertices[i];
            if (sides[i] != 2 && sides[next] != 2 && sides[next] != sides[i])
                output[count++] = Sum(vertices[i], Scale(Difference(vertices[next], vertices[i]), Div(distances[i], Sub(distances[i], distances[next]))));
        }
        return count;
    }
    void AddPoint(int index, Vector3 vertex)
    {
        ref Portal portal = ref portals!.Values[index];
        if (portal.Pool < 0)
        {
            int slot = pools!.Values.IndexOf((byte)0);
            if (slot < 0) throw new InvalidDataException("More than 256 queued portal hulls");
            pools.Values[slot] = 1; portal.Pool = slot;
        }
        var target = points!.Values.Slice(portal.Pool * 64, 64);
        if (portal.PointCount == 64)
        {
            Span<Vector2> copy = stackalloc Vector2[64], hull = stackalloc Vector2[64]; target.CopyTo(copy);
            int count = T6BoundedDpvsHull.Build(copy, hull);
            if (count >= 64) throw new InvalidDataException("More than 64 points on a clipped portal convex hull");
            hull[..count].CopyTo(target); portal.PointCount = count;
        }
        target[portal.PointCount++] = new(Dot(portal.Axis0, vertex), Dot(portal.Axis1, vertex));
    }
    void Enqueue(int index)
    {
        if (queueCount == 256) throw new InvalidDataException("More than 256 queued portals");
        ref Portal portal = ref portals!.Values[index]; portal.Queued = 1;
        float distance = Support(Vertices(portal), input.NearPlane, true);
        var q = queue!.Values; int at = queueCount++;
        while (at > 0) { int parent = (at - 1) >> 1; if (!(distance < q[parent].Distance)) break; q[at] = q[parent]; at = parent; }
        q[at] = new() { Index = index, Distance = distance };
    }
    int Next()
    {
        var q = queue!.Values; int result = q[0].Index; portals!.Values[result].Queued = 0;
        var tail = q[--queueCount]; if (queueCount == 0) return result;
        int index = 0;
        while (index * 2 + 1 < queueCount)
        {
            int child = index * 2 + 1; if (child + 1 < queueCount && q[child + 1].Distance < q[child].Distance) ++child;
            if (tail.Distance <= q[child].Distance) break; q[index] = q[child]; index = child;
        }
        q[index] = tail; return result;
    }
    int ClipPlanes(ReadOnlySpan<Vector3> winding, Span<Vector4> planes, out bool clip)
    {
        Span<Vector3> normals = stackalloc Vector3[64], corners = stackalloc Vector3[4], bevels = stackalloc Vector3[4];
        SideNormals(winding, normals);
        (Vector2 mins, Vector2 maxs) = Project(winding, out clip);
        corners[0] = Unproject(mins.X, maxs.Y); corners[1] = Unproject(mins.X, mins.Y);
        corners[2] = Unproject(maxs.X, mins.Y); corners[3] = Unproject(maxs.X, maxs.Y);
        SideNormals(corners, bevels); int count = 0;
        for (int i = 0; i < 4; ++i)
        {
            bool matches = false;
            for (int j = 0; j < winding.Length; ++j) if (Dot(normals[j], bevels[i]) > input.PortalBevels) { matches = true; break; }
            if (winding.Length > 10 || !matches) planes[count++] = new(bevels[i], Sub(.001f, Dot(bevels[i], corners[i])));
        }
        if (winding.Length <= 10)
            for (int i = 0; i < winding.Length; ++i)
                if (Dot(normals[i], normals[i]) != 0) planes[count++] = new(normals[i], Sub(.001f, Dot(normals[i], winding[i])));
        float nearest = Support(winding, input.NearPlane, false); var near = input.NearPlane;
        if (nearest > 0) near.W = Sub(near.W, nearest);
        planes[count++] = near; if (input.FarPlane is { } far) planes[count++] = far;
        return count;
    }
    (Vector2, Vector2) Project(ReadOnlySpan<Vector3> winding, out bool clip)
    {
        Vector2 mins = new(1), maxs = new(-1); Span<Vector2> projected = stackalloc Vector2[64];
        for (int i = 0; i < winding.Length; ++i)
        {
            var v = winding[i]; float w = MatrixRow(matrix.Values, v, 3);
            if (w < .125f) { clip = true; return (new(-1), new(1)); }
            float inverseW = Div(1, w); projected[i] = new(Mul(MatrixRow(matrix.Values, v, 0), inverseW), Mul(MatrixRow(matrix.Values, v, 1), inverseW));
            mins = Vector2.Min(mins, projected[i]); maxs = Vector2.Max(maxs, projected[i]);
        }
        clip = false;
        if (input.PortalMinClipArea <= Mul(Mul(Sub(maxs.Y, mins.Y), Sub(maxs.X, mins.X)), .25f))
        {
            float area = 0; int index = 1;
            if (winding.Length > 3)
                do
                {
                    area = Add(AreaTerm(projected[..winding.Length], index + 3), Add(Add(Add(AreaTerm(projected[..winding.Length], index), area), AreaTerm(projected[..winding.Length], index + 1)), AreaTerm(projected[..winding.Length], index + 2)));
                    index += 4;
                } while (index <= winding.Length - 3);
            for (; index <= winding.Length; ++index) area = Add(area, AreaTerm(projected[..winding.Length], index));
            clip = input.PortalMinClipArea <= Mul(area, .125f);
        }
        return (mins, maxs);
    }
    static float AreaTerm(ReadOnlySpan<Vector2> points, int i) => Mul(Sub(points[(i + 1) % points.Length].Y, points[(i - 1) % points.Length].Y), points[i % points.Length].X);
    static float MatrixRow(ReadOnlySpan<float> m, Vector3 v, int c) => Add(Add(Add(Mul(m[4 + c], v.Y), Mul(m[c], v.X)), Mul(m[8 + c], v.Z)), m[12 + c]);
    Vector3 Unproject(float x, float y)
    {
        var m = inverse!.Values; float inverseW = Div(1, InverseRow(m, x, y, 3));
        return new(Mul(InverseRow(m, x, y, 0), inverseW), Mul(InverseRow(m, x, y, 1), inverseW), Mul(InverseRow(m, x, y, 2), inverseW));
    }
    static float InverseRow(ReadOnlySpan<float> m, float x, float y, int c) => Add(Add(Add(Mul(m[4 + c], y), Mul(m[c], x)), m[8 + c]), m[12 + c]);
    internal static bool AdmitUnprojection(ReadOnlySpan<float> m)
    {
        // The original infinite perspective camera's homogeneous inverse W is
        // independent of clip X/Y. Do not admit another projective family with
        // a pole between otherwise finite corner samples.
        if (m[3] != 0 || m[7] != 0 || m[15] != 0) return false;
        float w = InverseRow(m, 0, 0, 3), inverseW = Div(1, w);
        if (w == 0 || !float.IsFinite(w) || !float.IsFinite(inverseW)) return false;
        // Reuse the exact unfused original scalar SSE leaf. Its constant-W
        // coordinate rows are monotone in X/Y, so extrema cover [-1,1]^2.
        for (int y = -1; y <= 1; y += 2)
            for (int x = -1; x <= 1; x += 2)
                for (int c = 0; c < 3; ++c)
                    if (!float.IsFinite(Mul(InverseRow(m, x, y, c), inverseW))) return false;
        return true;
    }
    void SideNormals(ReadOnlySpan<Vector3> winding, Span<Vector3> output)
    {
        for (int i = 0; i < winding.Length; ++i)
        {
            var a = Difference(winding[i], origin); var b = Difference(winding[(i + 1) % winding.Length], origin);
            Vector3 normal = new(Sub(Mul(b.Y, a.Z), Mul(a.Y, b.Z)), Sub(Mul(a.X, b.Z), Mul(b.X, a.Z)), Sub(Mul(b.X, a.Y), Mul(a.X, b.Y)));
            float length = Sse.SqrtScalar(Vector128.CreateScalar(Dot(normal, normal))).ToScalar();
            if (length <= 0) length = 1; output[i] = Scale(normal, Div(1, length));
        }
    }
    static bool Behind(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<Vector4> planes)
    {
        foreach (var plane in planes) { bool all = true; foreach (var vertex in vertices) if (!(Distance(plane, vertex) <= 0)) { all = false; break; } if (all) return true; }
        return false;
    }
    static bool Contains(ReadOnlySpan<Vector3> vertices, Vector4 plane, Vector3 point)
    {
        float xx = Mul(plane.X, plane.X), yy = Mul(plane.Y, plane.Y), zz = Mul(plane.Z, plane.Z); int a, b;
        if (xx <= zz && yy <= zz) { a = plane.Z > 0 ? 0 : 1; b = plane.Z > 0 ? 1 : 0; }
        else if (xx <= yy && zz <= yy) { a = plane.Y > 0 ? 2 : 0; b = plane.Y > 0 ? 0 : 2; }
        else { a = plane.X > 0 ? 1 : 2; b = plane.X > 0 ? 2 : 1; }
        for (int i = 0; i < vertices.Length; ++i)
        {
            var previous = vertices[(i + vertices.Length - 1) % vertices.Length]; var current = vertices[i];
            float distance = Add(Mul(Sub(Component(point, b), Component(previous, b)), Sub(Component(previous, a), Component(current, a))),
                Mul(Sub(Component(point, a), Component(previous, a)), Sub(Component(current, b), Component(previous, b))));
            if (distance < 0) return false;
        }
        return true;
    }
    static float Component(Vector3 value, int index) => index == 0 ? value.X : index == 1 ? value.Y : value.Z;
    static float Support(ReadOnlySpan<Vector3> winding, Vector4 plane, bool maximum)
    {
        if (winding.Length == 0) throw new InvalidDataException("Original winding support requires an owned vertex");
        float first = Distance(plane, winding[0]), last = Distance(plane, winding[^1]); bool backwards = maximum ? !(first > last) : !(last > first);
        float result = backwards ? last : first; int start = backwards ? winding.Length - 2 : 1, end = backwards ? 0 : winding.Length - 1, step = backwards ? -1 : 1;
        for (int i = start; i != end && i >= 0 && i < winding.Length; i += step)
        { var v = winding[i]; float next = Add(Add(Add(Mul(v.X, plane.X), Mul(v.Y, plane.Y)), Mul(v.Z, plane.Z)), plane.W); if (maximum ? result > next : next > result) break; result = next; }
        return result;
    }
    Vector3 Vec(uint a) => new(memory.F32(a), memory.F32(a + 4), memory.F32(a + 8));
    Vector4 Plane(uint a) => new(memory.F32(a), memory.F32(a + 4), memory.F32(a + 8), memory.F32(a + 12));
    public void Dispose()
    {
        invisible?.Dispose(); inverse?.Dispose(); occluders?.Dispose(); active?.Dispose(); submissionOrder?.Dispose(); submitted?.Dispose(); surfaces?.Dispose(); models?.Dispose(); pools?.Dispose(); points?.Dispose(); queue?.Dispose(); portals?.Dispose();
    }
}
