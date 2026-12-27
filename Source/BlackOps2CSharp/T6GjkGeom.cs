using System.Numerics;

namespace T6.Game;

/// <summary>
/// gjk_base_t / phys_gjk_geom: one convex shape of the retail GJK. Support indices are phys_vec3
/// slots; the integer-indexed shapes store an int in the x lane's bits and leave y and z untouched,
/// exactly as retail writes only the first dword.
/// </summary>
internal abstract class T6GjkGeom
{
    /// <summary>gjk_base_t::get_type (vtable slot 10).</summary>
    public abstract int Type { get; }
    /// <summary>gjk_base_t::m_gjk_geom_id: the key of the per-player GJK warm-start cache.</summary>
    public uint GeomId;
    public uint Flags;
    /// <summary>gjk_base_t::m_contents: the brush contents, or the partition material's contentFlags.</summary>
    public int Contents;
    /// <summary>get_brush (vtable slot 13) != null: brushes and brush aabbs. gjk_collide puts the player cylinder in
    /// capsule mode against geoms without one (terrain partitions).</summary>
    public bool HasBrush;
    /// <summary>fill_results' trace_t cflags / sflags: the brush contents and get_material_from_brush, or the
    /// partition tree material's contentFlags / surfaceFlags.</summary>
    public int ResultContents, ResultSurfaceFlags;

    /// <summary>vtable slot 0: support(v, vert, ind) in the shape's local space.</summary>
    public abstract void Support(Vector3 v, out Vector3 vertex, ref Vector3 index);
    /// <summary>vtable slot 1: get_simplex, the cached support indices back to local vertices.</summary>
    public abstract void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices);
    /// <summary>vtable slot 3: get_center.</summary>
    public virtual Vector3 Center => Vector3.Zero;
    /// <summary>vtable slot 5: get_geom_radius (phys_gjk_geom returns 0 through fldz).</summary>
    public virtual float GeomRadius => 0f;
    /// <summary>vtable slot 11: is_foot (gjk_base_t returns false).</summary>
    public virtual bool IsFoot(Vector3 hitPoint) => false;
    /// <summary>vtable slot 12: is_walkable (gjk_base_t returns false).</summary>
    public virtual bool IsWalkable(Vector3 hitPoint, Vector3 up) => false;
    /// <summary>vtable slot 6: calc_aabb, the world box of the shape under xform (create_geom_info without a box).</summary>
    public virtual void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max) =>
        throw new NotSupportedException($"gjk geom type {Type}: calc_aabb is not reached by a ported owner");

    /// <summary>The point p of a shape's local frame under m, as every retail gjk shape sums it:
    /// W + ((X * p.x + Y * p.y) + Z * p.z), lane by lane.</summary>
    protected static Vector3 Apply(in T6PhysMat44 m, Vector3 p) => new(
        m.W.X + ((m.X.X * p.X + m.Y.X * p.Y) + m.Z.X * p.Z),
        m.W.Y + ((m.X.Y * p.X + m.Y.Y * p.Y) + m.Z.Y * p.Z),
        m.W.Z + ((m.X.Z * p.X + m.Y.Z * p.Y) + m.Z.Z * p.Z));

    protected static Vector3 IntIndex(int value, Vector3 previous) =>
        new(BitConverter.Int32BitsToSingle(value), previous.Y, previous.Z);
    protected static int IndexOf(Vector3 index) => BitConverter.SingleToInt32Bits(index.X);
}

/// <summary>gjk_polygon_cylinder_t (type 7): the player hull, a 12-gon prism with bevelled ends.</summary>
internal sealed class T6GjkPolygonCylinder : T6GjkGeom
{
    // gjk_polygon_cylinder_t::s_poly_verts (0x02927d40 / 0x02927d50) as the retail poly_verts
    // constructor (0x0073bb70, __libm_sse2_cosf / sinf of i * pi / 6) fills them, evaluated by the
    // isolated-function harness over the server image.
    static readonly float[] Co = Bits(0x3f800000, 0x3f5db3d7, 0x3effffff, 0xb33bbd2e);
    static readonly float[] Si = Bits(0x00000000, 0x3f000000, 0x3f5db3d8, 0x3f800000);
    static readonly int[] A = [0, 6, -6, 12];
    static readonly int[] B = [1, -1, 1, -1];
    static readonly float[] CosSign = [1f, -1f, -1f, 1f];
    static readonly float[] SinSign = [1f, 1f, -1f, -1f];
    // setup_gjk_polygon_cylinder's magic static 1 / (float)cos(pi / 12) (0x029ee270).
    static readonly float RadiusScale = BitConverter.UInt32BitsToSingle(0x3f8483ee);
    // is_foot's magic static (float)sin(0.5235987901687622) * m_geom_radius (0x029eb83c) for the
    // 0.5 geom radius every polygon cylinder carries.
    static readonly float FootBevel = BitConverter.UInt32BitsToSingle(0x3e800000);
    const float BoundsInset = 0.375f;       // 0x00b8630c
    const float HeadOffsetLimit = 10f;      // head_offset 0x00ea2c34
    const float FootOffsetLimit = 2f;       // foot_offset 0x00ea2c38

    public Vector3 CenterPoint;             // +0x50
    public float PolygonRadius;             // +0x60
    public float CapsuleRadius;             // +0x64
    public float HalfHeight;                // +0x68
    public float GeomRadiusValue;           // +0x6c
    public float HeadOffset;                // +0x70
    public float FootOffset;                // +0x74
    /// <summary>+0x78: gjk_collide sets 1 (capsule mode) when the other geom has no brush.</summary>
    public int Mode;

    public override int Type => 7;
    public override Vector3 Center => CenterPoint;
    public override float GeomRadius => Mode != 0 ? GeomRadiusValue + CapsuleRadius : GeomRadiusValue;

    static float[] Bits(params uint[] bits) => bits.Select(BitConverter.UInt32BitsToSingle).ToArray();

    // ===== 0073cb70: setup_gjk_polygon_cylinder =====
    public void Setup(Vector3 mins, Vector3 maxs)
    {
        float minZ = mins.Z + BoundsInset;
        if (!(maxs.Z >= minZ)) minZ = maxs.Z;
        float minX = mins.X + BoundsInset;
        if (!(maxs.X >= minX)) minX = maxs.X;
        float maxZ = maxs.Z - BoundsInset;
        maxZ = maxZ < mins.Z || float.IsNaN(maxZ) || float.IsNaN(mins.Z) ? mins.Z : maxZ;
        float maxX = maxs.X - BoundsInset;
        maxX = maxX < mins.X || float.IsNaN(maxX) || float.IsNaN(mins.X) ? mins.X : maxX;
        float width = maxX - minX;
        float height = maxZ - minZ;
        if (width > height) width = height;
        float radius = width * 0.5f;
        if (1f > radius) radius = 1f;
        float halfHeight = height * 0.5f;
        if (1f > halfHeight) halfHeight = 1f;
        HalfHeight = halfHeight;
        CapsuleRadius = radius;
        PolygonRadius = RadiusScale * radius;
        GeomRadiusValue = 0.5f;
        CenterPoint = new(0f, 0f, (maxZ + minZ) * 0.5f);
        HeadOffset = HalfHeight > HeadOffsetLimit ? HeadOffsetLimit : HalfHeight;
        FootOffset = HalfHeight > FootOffsetLimit ? FootOffsetLimit : HalfHeight;
        Mode = 0;
    }

    // ===== 0073bbe0: gjk_polygon_cylinder_t::support =====
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        if (Mode == 0)
        {
            float theta = (float)T6Sse2Atan2.Atan2(v.Y, v.X);
            if (0f > theta)
                theta += BitConverter.UInt32BitsToSingle(0x40c90fdb);
            float sectorFloat = theta * 12f * 0.15915493667125702f + 0.5f;
            int sector = CvtTss2Si(sectorFloat) % 12;
            int candidateId, baseId;
            float candidateZ, baseZ;
            if (v.Z >= 0f)
            {
                candidateId = sector;
                candidateZ = CenterPoint.Z + (HalfHeight - HeadOffset);
                baseZ = HalfHeight + CenterPoint.Z;
                baseId = 24;
            }
            else
            {
                candidateId = sector + 12;
                candidateZ = CenterPoint.Z + (FootOffset - HalfHeight);
                baseZ = -HalfHeight + CenterPoint.Z;
                baseId = 25;
            }
            int quadrant = sector / 3;
            int vertexIndex = B[quadrant] * sector + A[quadrant];
            float cx = CenterPoint.X + Co[vertexIndex] * CosSign[quadrant] * PolygonRadius;
            float cy = CenterPoint.Y + Si[vertexIndex] * SinSign[quadrant] * PolygonRadius;
            float score = v.X * (cx - CenterPoint.X) + (cy - CenterPoint.Y) * v.Y + v.Z * (candidateZ - baseZ);
            if (score >= 0f)
            {
                index = IntIndex(candidateId, index);
                vertex = new(cx, cy, candidateZ);
                return;
            }
            index = IntIndex(baseId, index);
            vertex = new(CenterPoint.X, CenterPoint.Y, baseZ);
            return;
        }
        float offset = HalfHeight - CapsuleRadius;
        float top = CenterPoint.Z + offset, bottom = CenterPoint.Z - offset;
        float capScore = v.Y * (CenterPoint.Y - CenterPoint.Y) + v.X * (CenterPoint.X - CenterPoint.X) +
            v.Z * (top - bottom);
        if (capScore >= 0f)
        {
            index = IntIndex(0, index);
            vertex = new(CenterPoint.X, CenterPoint.Y, top);
            return;
        }
        index = IntIndex(1, index);
        vertex = new(CenterPoint.X, CenterPoint.Y, bottom);
    }

    // cvttss2si: truncation, with the x86 integer-indefinite value for NaN and overflow.
    static int CvtTss2Si(float value) =>
        float.IsNaN(value) || value >= 2147483648f || value < -2147483648f ? int.MinValue : (int)value;

    // ===== 0073be50: gjk_polygon_cylinder_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            indices[i] = cached[i];
            int id = IndexOf(cached[i]);
            if (Mode != 0)
            {
                float offset = HalfHeight - CapsuleRadius;
                vertices[i] = new(CenterPoint.X, CenterPoint.Y,
                    id == 0 ? offset + CenterPoint.Z : CenterPoint.Z - offset);
                continue;
            }
            float z;
            if (id < 12)
                z = HalfHeight - HeadOffset;
            else if (id < 24)
            {
                z = FootOffset - HalfHeight;
                id -= 12;
            }
            else
            {
                z = id != 24 ? -HalfHeight : HalfHeight;
                vertices[i] = new(CenterPoint.X, CenterPoint.Y, z + CenterPoint.Z);
                continue;
            }
            int quadrant = id / 3;
            int vertexIndex = B[quadrant] * id + A[quadrant];
            vertices[i] = new(CenterPoint.X + Co[vertexIndex] * CosSign[quadrant] * PolygonRadius,
                Si[vertexIndex] * SinSign[quadrant] * PolygonRadius + CenterPoint.Y,
                z + CenterPoint.Z);
        }
    }

    // ===== 008530e0: gjk_polygon_cylinder_t::is_foot =====
    public override bool IsFoot(Vector3 hitPoint)
    {
        float threshold = Mode == 0
            ? CenterPoint.Z - HalfHeight + FootOffset - FootBevel
            : CenterPoint.Z - HalfHeight + CapsuleRadius - 1f;
        return threshold >= hitPoint.Z;
    }

    // ===== 0073c140: gjk_polygon_cylinder_t::calc_aabb (identity rotation, as the player xform always is) =====
    public override void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max)
    {
        float zx = xform.Z.X, zy = xform.Z.Y, zz = xform.Z.Z;
        float zy2 = zy * zy, zz2 = zz * zz, zx2 = zx * zx;
        float ex = MathF.Sqrt(zz2 + zy2) * PolygonRadius;
        float ez = MathF.Sqrt(zy2 + zx2) * PolygonRadius;
        float ey = MathF.Sqrt(zz2 + zx2) * PolygonRadius;
        float h = HalfHeight, nh = -h;
        float px = zx * h, py = zy * h, pz = zz * h;
        float nx = zx * nh, ny = zy * nh, nz = zz * nh;
        float lz = pz <= nz ? pz : nz;
        float ly = ny < py ? ny : py;
        float lx = nx < px ? nx : px;
        min = new(lx + -ex, -ey + ly, -ez + lz);
        float hz = nz <= pz ? pz : nz;
        float hy = py < ny ? ny : py;
        float hx = px < nx ? nx : px;
        max = new(ex + hx, ey + hy, ez + hz);
        float cx = xform.W.X + xform.X.X * CenterPoint.X + CenterPoint.Y * xform.Y.X + xform.Z.X * CenterPoint.Z;
        float cy = xform.W.Y + xform.X.Y * CenterPoint.X + xform.Y.Y * CenterPoint.Y + xform.Z.Y * CenterPoint.Z;
        float cz = xform.W.Z + xform.X.Z * CenterPoint.X + xform.Y.Z * CenterPoint.Y + xform.Z.Z * CenterPoint.Z;
        float r = GeomRadiusValue;
        min = new(min.X + cx - r, cy + min.Y - r, min.Z + cz - r);
        max = new(max.X + cx + r, cy + max.Y + r, max.Z + cz + r);
    }
}

/// <summary>gjk_brush_t (type 2): a cbrush_t with side planes, supported by its vertex list.</summary>
internal sealed class T6GjkBrush : T6GjkGeom
{
    public required Vector3[] Vertices;              // cbrush_t.verts, stored order
    public required Vector3 Mins, Maxs;              // cbrush_t.mins / maxs
    public required T6Walkability.Plane[] Sides;     // cbrush_t.sides, stored order
    public override int Type => 2;

    // ===== 00738fe0: gjk_brush_t::support =====
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        int best = 0;
        float bestDot = Vertices[0].Y * v.Y + Vertices[0].X * v.X + Vertices[0].Z * v.Z;
        for (int i = 1; i < Vertices.Length; ++i)
        {
            Vector3 p = Vertices[i];
            float d = p.Y * v.Y + p.X * v.X + p.Z * v.Z;
            if (d > bestDot)
            {
                best = i;
                bestDot = d;
            }
        }
        vertex = Vertices[best];
        index = IntIndex(best, index);
    }

    // ===== 00739170: gjk_brush_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            indices[i] = cached[i];
            vertices[i] = Vertices[IndexOf(cached[i])];
        }
    }

    // gjk_brush_t::get_center is gjk_partition_t::get_center (0x00739aa0, folded): zero.

    // ===== 00853180: gjk_brush_t::is_walkable -> is_walkable(cbrush_t*) (0x00743720) =====
    public override bool IsWalkable(Vector3 hitPoint, Vector3 up) =>
        T6Walkability.Brush(Mins, Maxs, Sides, hitPoint, up);

    // ===== t6zm 004ddce0: gjk_brush_t::calc_aabb =====
    // verts[0] seeds both corners (read before the count, as support does); verts[1 .. numverts) widen them
    // (min: !(p >= min), max: !(max >= p) take p, so an unordered lane takes the vertex).
    public override void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max)
    {
        min = max = Apply(xform, Vertices[0]);
        for (int i = 1; i < Vertices.Length; ++i)
        {
            Vector3 p = Apply(xform, Vertices[i]);
            min = new(p.X >= min.X ? min.X : p.X, p.Y >= min.Y ? min.Y : p.Y, p.Z >= min.Z ? min.Z : p.Z);
            max = new(max.X >= p.X ? max.X : p.X, max.Y >= p.Y ? max.Y : p.Y, max.Z >= p.Z ? max.Z : p.Z);
        }
    }
}

/// <summary>gjk_aabb_t (type 1): a brush without side planes (gjk_brush_t::create numsides == 0).</summary>
internal sealed class T6GjkAabb : T6GjkGeom
{
    public Vector3 CenterLocal, Dims;
    public override int Type => 1;
    public override Vector3 Center => CenterLocal;

    // gjk_brush_t::create (0x0073c6c0): center and half extents from the brush bounds.
    public static T6GjkAabb FromBrush(Vector3 mins, Vector3 maxs) => new()
    {
        CenterLocal = new((maxs.X + mins.X) * 0.5f, (mins.Y + maxs.Y) * 0.5f, (maxs.Z + mins.Z) * 0.5f),
        Dims = new((maxs.X - mins.X) * 0.5f, (maxs.Y - mins.Y) * 0.5f, (maxs.Z - mins.Z) * 0.5f),
    };

    // ===== 00738010: gjk_aabb_t::support =====
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        float sz = v.Z < 0f ? -1f : 1f;
        float sy = v.Y < 0f ? -1f : 1f;
        float sx = v.X >= 0f ? 1f : -1f;
        index = new(sx, sy, sz);
        vertex = new(CenterLocal.X + Dims.X * sx, CenterLocal.Y + Dims.Y * sy, CenterLocal.Z + Dims.Z * sz);
    }

    // ===== 007380b0: gjk_aabb_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            Vector3 c = cached[i];
            indices[i] = c;
            vertices[i] = new(CenterLocal.X + Dims.X * c.X, Dims.Y * c.Y + CenterLocal.Y, c.Z * Dims.Z + CenterLocal.Z);
        }
    }

    // ===== 007435b0: gjk_aabb_t::is_walkable (the six axial planes of center -+ dims) =====
    public override bool IsWalkable(Vector3 hitPoint, Vector3 up) =>
        T6Walkability.Brush(new(CenterLocal.X - Dims.X, CenterLocal.Y - Dims.Y, CenterLocal.Z - Dims.Z),
            new(Dims.X + CenterLocal.X, Dims.Y + CenterLocal.Y, Dims.Z + CenterLocal.Z),
            ReadOnlySpan<T6Walkability.Plane>.Empty, hitPoint, up);

    // ===== t6zm 0065ec00: create_aabb_gjk_geom(mn, mx, stype, allocator) =====
    // Both corners are halved before they are combined: center mn * 0.5 + mx * 0.5, half mx * 0.5 - mn * 0.5
    // (gjk_aabb_t::create 006e7fa0 stores them; m_brush stays null).
    public static T6GjkAabb Create(Vector3 mn, Vector3 mx)
    {
        float nx = mn.X * 0.5f, ny = mn.Y * 0.5f, nz = mn.Z * 0.5f;
        float xx = mx.X * 0.5f, xy = mx.Y * 0.5f, xz = mx.Z * 0.5f;
        return new T6GjkAabb { CenterLocal = new(nx + xx, ny + xy, nz + xz), Dims = new(xx - nx, xy - ny, xz - nz) };
    }

    // ===== t6zm 005e84b0 -> 00690a10: gjk_aabb_t::calc_aabb =====
    // The center under xform, widened by the half extents through |rotation| (each extent sums |r| * dims as
    // ((y + x) + z) of the transposed rotation rows; ez as ((x + y) + z)).
    public override void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max)
    {
        Vector3 d = Dims;
        float ex = (d.Y * MathF.Abs(xform.Y.X) + d.X * MathF.Abs(xform.X.X)) + d.Z * MathF.Abs(xform.Z.X);
        float ey = (d.Y * MathF.Abs(xform.Y.Y) + d.X * MathF.Abs(xform.X.Y)) + d.Z * MathF.Abs(xform.Z.Y);
        float ez = (d.X * MathF.Abs(xform.X.Z) + d.Y * MathF.Abs(xform.Y.Z)) + d.Z * MathF.Abs(xform.Z.Z);
        Vector3 w = Apply(xform, CenterLocal);
        min = new(w.X - ex, w.Y - ey, w.Z - ez);
        max = new(w.X + ex, w.Y + ey, w.Z + ez);
    }
}

/// <summary>gjk_obb_t (type 6, t6zm vtable 00c2d554): an oriented box, half extents Dims about the local Xform.</summary>
internal sealed class T6GjkObb : T6GjkGeom
{
    public Vector3 Dims;                     // +0x50
    /// <summary>+0x60: the box's rotation rows and offset (gjk_obb_t::create 004eb5e0 copies x, y, z, w; .w lanes unused).</summary>
    public T6PhysMat44 Xform;
    public override int Type => 6;           // 005e76b0
    public override Vector3 Center => Xform.W;   // 005b99a0

    // ===== t6zm 004b0050: gjk_obb_t::support =====
    // The direction in box space; each lane's sign is -1 only when 0 > it (an unordered lane takes +1).
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        float lx = (v.Y * Xform.X.Y + v.X * Xform.X.X) + v.Z * Xform.X.Z;
        float ly = (Xform.Y.Y * v.Y + Xform.Y.X * v.X) + Xform.Y.Z * v.Z;
        float lz = (Xform.Z.Y * v.Y + Xform.Z.X * v.X) + Xform.Z.Z * v.Z;
        index = new(0f > lx ? -1f : 1f, 0f > ly ? -1f : 1f, 0f > lz ? -1f : 1f);
        vertex = Corner(Xform, index);
    }

    Vector3 Corner(in T6PhysMat44 m, Vector3 sign) => Apply(m, new(Dims.X * sign.X, Dims.Y * sign.Y, Dims.Z * sign.Z));

    // ===== t6zm 004e7b10: gjk_obb_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            indices[i] = cached[i];
            vertices[i] = Corner(Xform, cached[i]);
        }
    }

    // gjk_obb_t is_walkable 00457790 and get_brush 0097a3c0 are the false / null defaults; geom radius 004acea0 is 0.

    // Corner signs table 00d5d8d0 (x, y, z): +++, ++-, +-+, +--, -++, -+-, --+, ---.
    static readonly Vector3[] CornerSigns =
    [
        new(1, 1, 1), new(1, 1, -1), new(1, -1, 1), new(1, -1, -1),
        new(-1, 1, 1), new(-1, 1, -1), new(-1, -1, 1), new(-1, -1, -1),
    ];

    // ===== t6zm 00407f70: gjk_obb_t::calc_aabb =====
    // The box frame composed under xform (005be570), then its eight corners: the first seeds both corners, the rest
    // widen them (min: !(p >= min), max: !(max >= p) take p).
    public override void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max)
    {
        T6PhysMat44 m = Compose(xform, Xform);
        min = max = Corner(m, CornerSigns[0]);
        for (int i = 1; i < CornerSigns.Length; ++i)
        {
            Vector3 p = Corner(m, CornerSigns[i]);
            min = new(p.X >= min.X ? min.X : p.X, p.Y >= min.Y ? min.Y : p.Y, p.Z >= min.Z ? min.Z : p.Z);
            max = new(max.X >= p.X ? max.X : p.X, max.Y >= p.Y ? max.Y : p.Y, max.Z >= p.Z ? max.Z : p.Z);
        }
    }

    // ===== t6zm 005be570: phys_multiply_mat(out, a, b) =====
    // Every row of b (x, y, z) rotated by a, and b's w as a point under a.
    internal static T6PhysMat44 Compose(in T6PhysMat44 a, in T6PhysMat44 b)
    {
        static Vector3 Row(in T6PhysMat44 a, Vector3 r) => new(
            (a.X.X * r.X + a.Y.X * r.Y) + r.Z * a.Z.X,
            (r.X * a.X.Y + r.Y * a.Y.Y) + r.Z * a.Z.Y,
            (r.X * a.X.Z + r.Y * a.Y.Z) + r.Z * a.Z.Z);
        Vector3 w = Row(a, b.W);
        return new T6PhysMat44 { X = Row(a, b.X), Y = Row(a, b.Y), Z = Row(a, b.Z), W = new(a.W.X + w.X, a.W.Y + w.Y, a.W.Z + w.Z) };
    }
}

/// <summary>gjk_cylinder_t (type 5, t6zm vtable 00bf8b90): a cylinder along local lane Axis of the frame Xform.</summary>
internal sealed class T6GjkCylinder : T6GjkGeom
{
    public int Axis;                         // +0x50
    public float HalfHeight;                 // +0x54
    public float Radius;                     // +0x58
    public float GeomRadiusValue;            // +0x5c: 0 from gjk_cylinder_t::create (005a1c20)
    public T6PhysMat44 Xform;                // +0x60
    public override int Type => 5;           // 006fe3c0
    public override float GeomRadius => GeomRadiusValue;   // 005dc190
    public override Vector3 Center => Apply(Xform, Vector3.Zero);   // 0058dc80: the origin through the full sum

    static float Lane(Vector3 v, int lane) => lane switch { 0 => v.X, 1 => v.Y, _ => v.Z };
    static Vector3 WithLane(Vector3 v, int lane, float value) =>
        lane switch { 0 => new(value, v.Y, v.Z), 1 => new(v.X, value, v.Z), _ => new(v.X, v.Y, value) };

    // The extents are Radius on every lane and HalfHeight on the axis lane, scaled lane by lane by the index.
    Vector3 Point(Vector3 index)
    {
        Vector3 d = WithLane(new(Radius), Axis, HalfHeight);
        return Apply(Xform, new(d.X * index.X, d.Y * index.Y, d.Z * index.Z));
    }

    // ===== t6zm 006d51c0: gjk_cylinder_t::support =====
    // The direction in cylinder space; its axis lane is set aside and the rest normalized (a length not over 0.001,
    // or unordered, takes the zero vector 02bb8260); the axis lane becomes +1 unless the direction's was below 0 or
    // unordered.
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        Vector3 s = new((v.Y * Xform.X.Y + v.X * Xform.X.X) + v.Z * Xform.X.Z,
            (Xform.Y.Y * v.Y + Xform.Y.X * v.X) + Xform.Y.Z * v.Z,
            (Xform.Z.Y * v.Y + Xform.Z.X * v.X) + Xform.Z.Z * v.Z);
        float along = Lane(s, Axis);
        s = WithLane(s, Axis, 0f);
        float length = MathF.Sqrt((s.Y * s.Y + s.X * s.X) + s.Z * s.Z);
        if (length > BitConverter.UInt32BitsToSingle(0x3a83126f))
        {
            float inverse = 1f / length;
            s = new(s.X * inverse, s.Y * inverse, inverse * s.Z);
        }
        else
            s = Vector3.Zero;
        s = WithLane(s, Axis, along >= 0f ? 1f : -1f);
        index = s;
        vertex = Point(s);
    }

    // ===== t6zm 005f5410: gjk_cylinder_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            indices[i] = cached[i];
            vertices[i] = Point(cached[i]);
        }
    }

    // gjk_cylinder_t is_walkable 00457790 and get_brush 0097a3c0 are the false / null defaults.

    // ===== t6zm 00643210: gjk_cylinder_t::calc_aabb =====
    // The two axis end points (0 + HalfHeight and 0 - HalfHeight on the axis lane) through the frame and xform, each
    // widened by Radius + GeomRadius; the second merges into the first's box (min: !(p >= min), max: !(max >= p) take p).
    public override void CalcAabb(in T6PhysMat44 xform, out Vector3 min, out Vector3 max)
    {
        float r = Radius + GeomRadiusValue;
        Vector3 a = Apply(xform, Apply(Xform, WithLane(Vector3.Zero, Axis, HalfHeight + 0f)));
        min = new(a.X - r, a.Y - r, a.Z - r);
        max = new(a.X + r, a.Y + r, a.Z + r);
        Vector3 b = Apply(xform, Apply(Xform, WithLane(Vector3.Zero, Axis, 0f - HalfHeight)));
        Vector3 bMin = new(b.X - r, b.Y - r, b.Z - r), bMax = new(b.X + r, b.Y + r, b.Z + r);
        min = new(bMin.X >= min.X ? min.X : bMin.X, bMin.Y >= min.Y ? min.Y : bMin.Y, bMin.Z >= min.Z ? min.Z : bMin.Z);
        max = new(max.X >= bMax.X ? max.X : bMax.X, max.Y >= bMax.Y ? max.Y : bMax.Y, max.Z >= bMax.Z ? max.Z : bMax.Z);
    }
}

/// <summary>gjk_partition_t (type 3): the convex hull of one terrain collision partition.</summary>
internal sealed class T6GjkPartition : T6GjkGeom
{
    /// <summary>cm.verts[cm.info.uinds[fuind .. fuind + nuinds)] in stored order.</summary>
    public required Vector3[] Vertices;
    /// <summary>The partition's triangles, [firstTri, firstTri + triCount), for is_walkable.</summary>
    public required T6Walkability.Triangle[] Triangles;
    public override int Type => 3;

    // ===== 007396c0: gjk_partition_t::support =====
    public override void Support(Vector3 v, out Vector3 vertex, ref Vector3 index)
    {
        int best = 0;
        float bestDot = Vertices[0].Y * v.Y + Vertices[0].X * v.X + Vertices[0].Z * v.Z;
        for (int i = 1; i < Vertices.Length; ++i)
        {
            Vector3 p = Vertices[i];
            float d = p.Y * v.Y + p.X * v.X + p.Z * v.Z;
            if (d > bestDot)
            {
                best = i;
                bestDot = d;
            }
        }
        vertex = Vertices[best];
        index = IntIndex(best, index);
    }

    // ===== 007398a0: gjk_partition_t::get_simplex =====
    public override void GetSimplex(ReadOnlySpan<Vector3> cached, int count, Span<Vector3> vertices, Span<Vector3> indices)
    {
        for (int i = 0; i < count; ++i)
        {
            indices[i] = cached[i];
            vertices[i] = Vertices[IndexOf(cached[i])];
        }
    }

    // ===== 008531a0: gjk_partition_t::is_walkable -> is_walkable(CollisionPartition*) (0x00743930) =====
    public override bool IsWalkable(Vector3 hitPoint, Vector3 up) =>
        T6Walkability.Partition(Triangles, hitPoint, up);
}
