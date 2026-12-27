using System.Numerics;

namespace T6.Game;

// One local client's FX marks, not the renderer's generic decal collection.
// Storage sizes and list/group ownership follow FX_InitMarksSystem00552540.
internal sealed class T6FxMarkPool
{
    internal const ushort None = ushort.MaxValue;
    internal const int MarkCapacity = 256, TriGroupCapacity = 1024, PointGroupCapacity = 1536, EntityCapacity = 1792;
    internal readonly record struct Context(byte LightMap, byte PrimaryLight, byte ReflectionProbe,
        byte ModelTypeAndSurface, ushort ModelIndex)
    {
        internal int Type => ModelTypeAndSurface & 0xc0;
        internal bool Viewmodel => (ModelTypeAndSurface & 0xe0) == 0xe0;
        internal int AttachedModel => ModelTypeAndSurface & 0x1f;
    }
    internal readonly record struct Triangle(ushort A, ushort B, ushort C, Context Context);
    internal readonly record struct Point(Vector3 Position, Vector2 Lightmap, Vector3 Normal);
    internal readonly record struct Fade(int AgeLimit, int StartAge);
    internal readonly record struct ModelIdentity(uint Model, string? ParentBone);
    internal sealed class Mark
    {
        internal ushort Previous = None, Next = None;
        internal int FrameDrawn = -1, FrameAllocated, Age, FrameVisited = -1;
        internal Context Context;
        internal uint Material, Color;
        internal float Radius;
        internal Vector3 Origin, TextureAxis;
        internal Fade Fade;
        internal ushort Triangles = None, Points = None;
        internal int TriangleCount, PointCount;
    }
    sealed class TriGroup { internal ushort Next; internal Triangle A, B; internal byte Count; }
    sealed class PointGroup { internal ushort Next; internal Point A, B; }
    readonly Mark[] marks = Enumerable.Range(0, MarkCapacity).Select(_ => new Mark()).ToArray();
    readonly TriGroup[] triangles = Enumerable.Range(0, TriGroupCapacity).Select(_ => new TriGroup()).ToArray();
    readonly PointGroup[] points = Enumerable.Range(0, PointGroupCapacity).Select(_ => new PointGroup()).ToArray();
    readonly ushort[] entityHeads = new ushort[EntityCapacity];
    readonly T6FxMarkGrid grid = new();
    internal int TimeSinceGridUpdate { get; private set; }
    internal int GridUsedEntries => grid.UsedEntries;
    ushort firstFree, firstTri, firstPoint, worldHead, viewmodelHead;
    internal int AllocatedCount { get; private set; }
    internal int FreedCount { get; private set; }
    internal int ViewmodelAdmissions { get; private set; }
    internal int FrameCount { get; private set; } = 1;
    internal int ActiveCount => AllocatedCount - FreedCount;
    internal T6FxMarkPool() => Reset();
    internal void Reset()
    {
        Array.Fill(entityHeads, None);
        firstFree = firstTri = firstPoint = 0; worldHead = viewmodelHead = None;
        for (int i = 0; i < marks.Length; ++i)
        { marks[i].Previous = None; marks[i].Next = i + 1 == marks.Length ? None : (ushort)(i + 1); marks[i].FrameDrawn = -1; }
        for (int i = 0; i < triangles.Length; ++i) triangles[i].Next = i + 1 == triangles.Length ? None : (ushort)(i + 1);
        for (int i = 0; i < points.Length; ++i) points[i].Next = i + 1 == points.Length ? None : (ushort)(i + 1);
        AllocatedCount = FreedCount = ViewmodelAdmissions = 0;
        grid.Reset(); TimeSinceGridUpdate = 0;
    }
    internal IEnumerable<(ushort Handle, Mark Value)> Active()
    {
        for (ushort i = 0; i < marks.Length; ++i) if (marks[i].FrameDrawn != -1) yield return (i, marks[i]);
    }
    internal bool AdmitViewmodel()
    {
        // Admission is counted when AddViewmodel adds a collided DObj, even if
        // clipping produces no triangle. Free/Clear do not decrement this counter.
        if (ViewmodelAdmissions >= 7) return false;
        ++ViewmodelAdmissions; return true;
    }
    ushort StaticHead(ushort model)
    {
        foreach (var entry in Active())
            if (entry.Value.Previous == None && entry.Value.Context.Type == 0x40 && entry.Value.Context.ModelIndex == model) return entry.Handle;
        return None;
    }
    ushort Head(Context context) => context.Viewmodel ? viewmodelHead : context.Type switch
    { 0 => worldHead, 0x40 => StaticHead(context.ModelIndex), _ => entityHeads[context.ModelIndex] };
    void SetHead(Context context, ushort handle)
    {
        if (context.Viewmodel) viewmodelHead = handle;
        else if (context.Type == 0) worldHead = handle;
        else if (context.Type != 0x40) entityHeads[context.ModelIndex] = handle;
        // Static models discover their list head from the first active mark.
    }
    internal ushort Allocate(uint material, ReadOnlySpan<Triangle> sourceTriangles, ReadOnlySpan<Point> sourcePoints,
        Vector3 origin, float radius, Vector3 textureAxis, uint color, Fade fade)
    {
        if (sourceTriangles.Length is < 1 or > 255 || sourcePoints.Length is < 1 or > 765)
            throw new InvalidDataException("FX mark exceeds the original fragment scratch capacity.");
        foreach (var triangle in sourceTriangles)
        {
            if (triangle.A >= sourcePoints.Length || triangle.B >= sourcePoints.Length || triangle.C >= sourcePoints.Length)
                throw new InvalidDataException("FX mark triangle references an absent clipped point.");
            if (triangle.Context.Type is 0x80 or 0xc0 && triangle.Context.ModelIndex >= EntityCapacity && !triangle.Context.Viewmodel)
                throw new InvalidDataException("FX mark entity is outside the local client marks table.");
        }
        var sorted = sourceTriangles.ToArray();
        Array.Sort(sorted, (a, b) =>
        { int context = Compare(a.Context, b.Context); return context == 0 ? a.A.CompareTo(b.A) : -context; });
        ushort triHead = None, pointHead = None;
        // Allocate groups in source order and prepend each group, exactly as the
        // original linked pools. Geometry copy traverses those same chains.
        for (int i = 0; i < sorted.Length;)
        {
            if (firstTri == None) FreeLru();
            ushort handle = firstTri; var group = triangles[handle]; firstTri = group.Next;
            group.Next = triHead; triHead = handle; group.A = sorted[i++]; group.Count = 1;
            if (i < sorted.Length && sorted[i].Context == group.A.Context) { group.B = sorted[i++]; group.Count = 2; }
        }
        for (int i = 0; i < sourcePoints.Length; i += 2)
        {
            if (firstPoint == None) FreeLru();
            ushort handle = firstPoint; var group = points[handle]; firstPoint = group.Next;
            group.Next = pointHead; pointHead = handle;
        }
        if (firstFree == None) FreeLru();
        ushort index = firstFree; var mark = marks[index]; firstFree = mark.Next;
        mark.Context = sorted[0].Context; mark.Material = material; mark.Origin = origin; mark.Radius = radius;
        mark.TextureAxis = textureAxis; mark.Color = color; mark.Age = 0; mark.Fade = fade; mark.FrameVisited = -1;
        mark.Triangles = triHead; mark.Points = pointHead; mark.TriangleCount = sorted.Length; mark.PointCount = sourcePoints.Length;
        int cursor = 0;
        for (ushort h = triHead; h != None; h = triangles[h].Next)
        {
            var group = triangles[h]; group.A = sorted[cursor++]; group.Count = 1;
            if (cursor < sorted.Length && sorted[cursor].Context == group.A.Context)
            { group.B = sorted[cursor++]; group.Count = 2; }
        }
        cursor = 0;
        for (ushort h = pointHead; h != None; h = points[h].Next)
        { var group = points[h]; group.A = sourcePoints[cursor++]; if (cursor < sourcePoints.Length) group.B = sourcePoints[cursor++]; }
        Link(index);
        mark.FrameDrawn = FrameCount - 1; mark.FrameAllocated = FrameCount;
        ++AllocatedCount; return index;
    }
    internal static int Compare(Context a, Context b)
    {
        int c = b.Type - a.Type;
        if (c == 0) c = b.PrimaryLight - a.PrimaryLight;
        if (c == 0) c = b.ReflectionProbe - a.ReflectionProbe;
        if (c == 0) c = b.LightMap - a.LightMap;
        if (c == 0) c = b.ModelIndex - a.ModelIndex;
        if (c == 0) c = (b.ModelTypeAndSurface & 0x3f) - (a.ModelTypeAndSurface & 0x3f);
        return c;
    }
    void Link(ushort handle)
    {
        var mark = marks[handle]; ushort original = Head(mark.Context), next = original, previous = None;
        while (next != None)
        {
            var other = marks[next];
            if (other.Material == mark.Material && other.Context == mark.Context) break;
            Vector3 d = other.Origin - mark.Origin; float r = other.Radius + mark.Radius;
            if (d.Y * d.Y + d.X * d.X + d.Z * d.Z < r * r) { next = original; previous = None; break; }
            previous = next; next = other.Next;
        }
        mark.Next = next; mark.Previous = previous;
        if (next != None) marks[next].Previous = handle;
        if (previous == None) SetHead(mark.Context, handle); else marks[previous].Next = handle;
    }
    internal void Free(ushort handle)
    {
        var mark = marks[handle];
        if (mark.FrameDrawn == -1) throw new InvalidOperationException("FX mark was freed twice.");
        for (ushort h = mark.Triangles; h != None;)
        { var group = triangles[h]; ushort next = group.Next; group.Next = firstTri; firstTri = h; h = next; }
        for (ushort h = mark.Points; h != None;)
        { var group = points[h]; ushort next = group.Next; group.Next = firstPoint; firstPoint = h; h = next; }
        if (mark.Next != None) marks[mark.Next].Previous = mark.Previous;
        if (mark.Previous == None) SetHead(mark.Context, mark.Next); else marks[mark.Previous].Next = mark.Next;
        mark.FrameDrawn = -1; mark.Next = firstFree; firstFree = handle; ++FreedCount;
    }
    void FreeLru()
    {
        ushort selected = None;
        foreach (var entry in Active())
        {
            var mark = entry.Value;
            if (mark.Fade.AgeLimit > 0 && mark.Fade.AgeLimit < mark.Age) { selected = entry.Handle; break; }
            if (selected == None || mark.FrameDrawn < marks[selected].FrameDrawn ||
                mark.FrameDrawn == marks[selected].FrameDrawn && mark.FrameAllocated < marks[selected].FrameAllocated) selected = entry.Handle;
        }
        if (selected == None) throw new InvalidOperationException("FX mark groups exhausted without an allocated mark to evict.");
        Free(selected);
    }
    internal void ClearViewmodel() => ClearList(viewmodelHead);
    internal void DetachViewmodel() { ClearViewmodel(); ViewmodelAdmissions = 0; }
    void ClearList(ushort head)
    { for (ushort h = head; h != None;) { ushort next = marks[h].Next; Free(h); h = next; } }
    internal void DetachEntity(int entity) => ClearList(entityHeads[entity]);
    internal void DetachEntityType(int entity, int type)
    {
        for (ushort h = entityHeads[entity]; h != None;)
        { ushort next = marks[h].Next; if (marks[h].Context.Type == type) Free(h); h = next; }
    }
    internal void HideParts(int entity, ReadOnlySpan<uint> previous, ReadOnlySpan<uint> current)
    {
        if (previous.Length != 5 || current.Length != 5) throw new ArgumentException("DObj hide parts has five words.");
        Span<uint> newlyHidden = stackalloc uint[5]; uint combined = 0;
        for (int i = 0; i < 5; ++i) combined |= newlyHidden[i] = current[i] & ~previous[i];
        if (combined == 0) return;
        for (ushort h = entityHeads[entity]; h != None;)
        {
            ushort next = marks[h].Next; Context c = marks[h].Context;
            if (c.Type == 0xc0 && (c.AttachedModel != 0 ||
                c.LightMap < 160 && (newlyHidden[c.LightMap >> 5] & (0x80000000u >> (c.LightMap & 31))) != 0)) Free(h);
            h = next;
        }
    }
    internal void DetachModel(int entity, int model)
    {
        for (ushort h = entityHeads[entity]; h != None;)
        {
            ushort next = marks[h].Next; Context c = marks[h].Context;
            if (c.Type == 0xc0)
            {
                if (c.AttachedModel == model) Free(h);
                else if (c.AttachedModel > model) marks[h].Context = c with { ModelTypeAndSurface = (byte)(c.ModelTypeAndSurface - 1) };
            }
            h = next;
        }
    }
    internal void UpdateModels(int entity, ReadOnlySpan<ModelIdentity> previous, ReadOnlySpan<ModelIdentity> current)
    {
        int next = 0, removed = 0;
        for (int old = 0; old < previous.Length; ++old)
        {
            if (next < current.Length && previous[old] == current[next]) ++next;
            else { DetachModel(entity, old - removed); ++removed; }
        }
    }
    internal void BeginFrame() => ++FrameCount;
    internal bool TooManyMarksInVicinity(Vector3 origin) => grid.TooManyMarks(origin);
    internal bool UpdateGrid(int elapsed)
    {
        if (elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        TimeSinceGridUpdate = unchecked(TimeSinceGridUpdate + elapsed);
        // Original FX_MarksGridUpdate00555d40 subtracts only once per call.
        if (TimeSinceGridUpdate <= 500) return false;
        TimeSinceGridUpdate -= 500;
        Span<ushort> survivors = stackalloc ushort[MarkCapacity];
        Span<ushort> expired = stackalloc ushort[MarkCapacity];
        int survivorCount = 0, expiredCount = 0;
        CollectGrid(worldHead, survivors, expired, ref survivorCount, ref expiredCount);
        for (int i = 0; i < expiredCount; ++i) Free(expired[i]);
        expiredCount = 0;
        // Static heads are discovered in slot order. Collect every list before
        // freeing, so newly exposed heads cannot be visited a second time.
        for (ushort i = 0; i < marks.Length; ++i)
            if (marks[i].FrameDrawn != -1 && marks[i].Previous == None && marks[i].Context.Type == 0x40)
                CollectGrid(i, survivors, expired, ref survivorCount, ref expiredCount);
        for (int i = 0; i < expiredCount; ++i) Free(expired[i]);
        grid.Reset();
        for (int i = 0; i < survivorCount; ++i) grid.Add(marks[survivors[i]].Origin);
        return true;
    }
    void CollectGrid(ushort head, Span<ushort> survivors, Span<ushort> expired, ref int survivorCount, ref int expiredCount)
    {
        for (ushort h = head; h != None; h = marks[h].Next)
        {
            var mark = marks[h];
            if (mark.Fade.AgeLimit < 1 || mark.Age <= mark.Fade.AgeLimit) survivors[survivorCount++] = h;
            else expired[expiredCount++] = h;
        }
    }
    internal bool Visit(ushort handle, int elapsed)
    {
        if (elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        var mark = marks[handle];
        if (mark.FrameDrawn == -1) throw new InvalidOperationException("Cannot visit a freed FX mark.");
        // World lists and visible receiver lists own aging. Invisible static /
        // dynamic receivers do not age through a second, global mark clock.
        if (mark.FrameVisited != FrameCount)
        { mark.Age = unchecked(mark.Age + elapsed); mark.FrameVisited = FrameCount; }
        return mark.Fade.AgeLimit < 1 || mark.Age <= mark.Fade.AgeLimit;
    }
    internal byte Alpha(Mark mark) => mark.Fade.AgeLimit > 0 && mark.Fade.StartAge < mark.Age
        ? (byte)(int)((1 - Math.Clamp((float)(mark.Age - mark.Fade.StartAge) / (mark.Fade.AgeLimit - mark.Fade.StartAge), 0, 1)) * (mark.Color >> 24))
        : (byte)(mark.Color >> 24);
    internal void Drawn(ushort handle) => marks[handle].FrameDrawn = FrameCount;
    internal (Triangle[] Triangles, Point[] Points) Geometry(Mark mark)
    {
        var ts = new Triangle[mark.TriangleCount]; var ps = new Point[mark.PointCount]; int i = 0;
        for (ushort h = mark.Triangles; h != None; h = triangles[h].Next)
        { var g = triangles[h]; ts[i++] = g.A; if (g.Count == 2) ts[i++] = g.B; }
        i = 0;
        for (ushort h = mark.Points; h != None; h = points[h].Next)
        { var g = points[h]; ps[i++] = g.A; if (i < ps.Length) ps[i++] = g.B; }
        return (ts, ps);
    }
}
