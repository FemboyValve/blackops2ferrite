using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// PHYS-GEOM (Docs/Status/P-12.md plan item 4, group SRV-PHYS): the persistent gjk geoms of a physics body.
//
// G_CreatePhysicsObject (t6mp 00838570 [t6zm 00836ce0]) builds its body's shapes with create_gjk_geom (00401600
// [005284b0], GGjkEntityGeometry.cs) over a stack create_gjk_geom_collision_visitor (vtable 00c339c4 [00c206d0]; list
// {0, 0}; brush mask 0x280ec93, third argument 0, fallback true). The walk is the one the gent query runs; only the
// allocator differs (IT6GjkGeomAllocator, retail's gjk_collision_visitor vtable):
//
//   slot   collision visitor (t6mp [t6zm])        gjk_query_output (GjkQueryAllocator)
//   +0     allocate: 0066ce00 [0052bd60] -> 0     the query's per-Pmove arena (not ported: managed shapes)
//   +4     is_query: 0042e800 -> false            true
//   +8     get_local_query_aabb: 00530f50 (ret 8) the local query box
//   +0xc   00594b60 -> true                       query_create_prolog (the bpei)
//   +0x10  004af9f0 [005d6aa0] (= +0x18)          -
//   +0x14  query_create_prolog_1: 004af110 -> 1   the box test + bpei
//   +0x18  query_create_epilog: 004af9f0          the bpei id + geom info
//
// Every shape creator branches on is_query. The persistent arm (ported whole here, GjkCollisionVisitor) takes the shape
// from the physics memory manager (PMM_ALLOC(size, 0x10), GPhysWorld.cs), counts it in its pool's m_count, zeroes its
// flags (+0x3c), stores its vtable (+0), takes the next g_gjk_unique_id_database id (+0x30; lock cmpxchg) and flag 4. The
// epilog links the shape at the head of the visitor's gjk_geom_list_t (m_next_geom +0x38, m_geom_count) the body keeps.
//
//   shape (get_type)          size  t6mp vtable [t6zm]    m_count t6mp [t6zm]   creator t6mp [t6zm]
//   gjk_aabb_t (1)            0x80  00c197e4 [00c1d134]   02c02f10 [02bd8810]   0041a630 [006e7fa0]
//   gjk_brush_t (2)           0x60  00bd75f4 [00c1f234]   02c02ec4 [02bd87c4]   004e9120 [00697bc0]
//   gjk_partition_t (3)       0x70  00bdfc8c              02c02ec8              (terrain; not created here)
//   gjk_double_sphere_t (4)   0x90  00c0658c              02c02ebc              (not created here)
//   gjk_cylinder_t (5)        0xa0  00be0bf0 [00bf8b90]   02c02e50 [02bd8750]   0064f6b0 [005a1c20]
//   gjk_obb_t (6)             0xa0  00c14228 [00c2d554]   02c02f18 [02bd8818]   00415f00 [004eb5e0]
//   gjk_polygon_cylinder_t (7) 0x80 00c259c4 [00bc662c]   02c02eb8 [02bd87b8]   004ea620 [004d5700] + 006d9280 [00634bd0]
//
// Every routine named here is instruction-identical to its t6zm twin with addresses masked, and the constants behind them
// are equal (build/t6-PHYS-GEOM-20261011/twin_full.log, const_cmp.log). The shapes store t6mp's vtable addresses (the
// type tags the pcf code dispatches on), as T6PhysWorld stores t6mp's callback addresses.
//
// Divergence noted, not changed here: g_gjk_unique_id_database (t6mp 01051528 [t6zm 010273d8], .data 1) is one process
// counter in retail, shared by every gjk shape (persistent and query). The port's query contexts (T6GjkTrace.cs, the GJK
// owners' file) keep their own counters; the persistent shapes take theirs from the process's world (T6PhysWorld).
// ============================================================================

/// <summary>
/// gjk_collision_visitor: the allocator create_gjk_geom and the shape creators are handed (retail's vtable slots in the
/// comments). The shape creators belong to it because each branches on is_query: a query shape (flag 1) is the managed
/// shape the query solver reads, a persistent one (flag 4) lives in the physics buffer.
/// </summary>
internal interface IT6GjkGeomAllocator<TGeom>
{
    /// <summary>vtable +4: is_query.</summary>
    bool IsQuery { get; }
    /// <summary>vtable +8: get_local_query_aabb (a persistent visitor leaves the box as it is).</summary>
    void GetLocalQueryAabb(ref Vector3 min, ref Vector3 max);
    /// <summary>vtable +0x14: query_create_prolog(min, max, source); false skips the shape.</summary>
    bool CreateProlog(Vector3 min, Vector3 max, uint source, bool zoneSource);
    /// <summary>vtable +0x18: query_create_epilog(geom) (the port passes the prolog's source along for the query's check).</summary>
    void CreateEpilog(TGeom geom, uint source);
    /// <summary>gjk_brush_t::create(brush, stype, allocator) (t6mp 004e9120 [t6zm 00697bc0]).</summary>
    TGeom CreateBrush(uint brush, int stype);
    /// <summary>gjk_aabb_t::create(center, dims, stype, allocator) (0041a630 [006e7fa0]).</summary>
    TGeom CreateAabb(Vector3 center, Vector3 dims, int stype);
    /// <summary>gjk_obb_t::create(xform, dims, stype, allocator) (00415f00 [004eb5e0]).</summary>
    TGeom CreateObb(in T6PhysMat44 xform, Vector3 dims, int stype);
    /// <summary>gjk_cylinder_t::create(axis, half_height, radius, xform, stype, allocator) (0064f6b0 [005a1c20]).</summary>
    TGeom CreateCylinder(int axis, float halfHeight, float radius, in T6PhysMat44 xform, int stype);
    /// <summary>create_polygon_cylinder_gjk_geom(mins, maxs, stype, allocator) (00402170 [004515b0]: gjk_polygon_cylinder_t::create
    /// 004ea620 [004d5700], then setup_gjk_polygon_cylinder 006d9280 [00634bd0] again; geom radius 0.5).</summary>
    TGeom CreatePolygonCylinder(Vector3 mins, Vector3 maxs, int stype);
    /// <summary>m_flags (+0x3c) |= flags.</summary>
    void OrFlags(TGeom geom, uint flags);
    /// <summary>m_contents (+0x44).</summary>
    void SetContents(TGeom geom, int contents);
    /// <summary>m_xform (+0x34), with flag 8.</summary>
    void SetXform(TGeom geom, uint xform);
}

/// <summary>gjk_geom_list_t: the shapes of one body, most recent first through gjk_base_t::m_next_geom (+0x38). Retail
/// keeps it on G_CreatePhysicsObject's stack until Phys_ObjCreateAxis copies it into the body's PhysObjUserData.</summary>
internal sealed class T6PhysGeomList
{
    public uint m_first_geom;   // +0
    public int m_geom_count;    // +4
}

internal sealed partial class T6PhysWorld
{
    /// <summary>g_gjk_unique_id_database.m_counter (t6mp 01051528 [t6zm 010273d8], .data initial 1).</summary>
    public uint g_gjk_unique_id_database = 1;
    /// <summary>The shape pools' live counts (++ on a persistent create, -- in destroy_gjk_geom): aabb_pool 02c02f10, brush_pool
    /// 02c02ec4, partition_pool 02c02ec8, double_sphere_pool 02c02ebc, cylinder_pool 02c02e50, obb_pool 02c02f18,
    /// polygon_cylinder_pool 02c02eb8 (t6mp .bss).</summary>
    public int aabb_pool_count, brush_pool_count, partition_pool_count, double_sphere_pool_count, cylinder_pool_count,
        obb_pool_count, polygon_cylinder_pool_count;

    public const uint GjkAabbVftable = 0x00c197e4, GjkBrushVftable = 0x00bd75f4, GjkPartitionVftable = 0x00bdfc8c,
        GjkDoubleSphereVftable = 0x00c0658c, GjkCylinderVftable = 0x00be0bf0, GjkObbVftable = 0x00c14228,
        GjkPolygonCylinderVftable = 0x00c259c4, GjkBaseVftable = 0x00c03124;
    public const uint GjkFlags = 0x3c, GjkGeomId = 0x30, GjkXform = 0x34, GjkNextGeom = 0x38, GjkStype = 0x40, GjkContents = 0x44;

    /// <summary>gjk_base_t::get_type (vtable +0x28) of a shape the port created: 1..7 (gjk_base_t's own: 0).</summary>
    public int GjkGeomType(uint geom) => U32(geom) switch
    {
        GjkAabbVftable => 1, GjkBrushVftable => 2, GjkPartitionVftable => 3, GjkDoubleSphereVftable => 4,
        GjkCylinderVftable => 5, GjkObbVftable => 6, GjkPolygonCylinderVftable => 7, GjkBaseVftable => 0,
        var vtable => throw new T6GameTrap(0x005c694b, $"gjk_base_t::get_type: a shape with vtable {vtable:x8} the port did not create"),
    };

    /// <summary>The size of a shape of each get_type (1..7), as destroy_gjk_geom frees them.</summary>
    public static uint GjkGeomSize(int type) => type switch
    {
        1 => 0x80, 2 => 0x60, 3 => 0x70, 4 => 0x90, 5 => 0xa0, 6 => 0xa0, 7 => 0x80, _ => 0,
    };

    // ===== t6mp 005c6930: destroy_gjk_geom(gjk_geom_list_t*) [t6zm 005c2470] =====
    // Each shape (m_next_geom read first): its pool's m_count--, the gjk_base_t vtable (00c03124) stored, PMM_FREE(geom, size,
    // 0x10); a get_type outside 1..7 frees nothing. Then the list is {0, 0}.
    public void destroy_gjk_geom(T6PhysGeomList list)
    {
        uint geom = list.m_first_geom;
        while (geom != 0)
        {
            uint next = U32(geom + GjkNextGeom);                                                // 005c6946
            int type = GjkGeomType(geom);                                                       // 005c694b [vtable +0x28]
            switch (type)
            {
                case 1: --aabb_pool_count; break;
                case 2: --brush_pool_count; break;
                case 3: --partition_pool_count; break;
                case 4: --double_sphere_pool_count; break;
                case 5: --cylinder_pool_count; break;
                case 6: --obb_pool_count; break;
                case 7: --polygon_cylinder_pool_count; break;
            }
            if (type is >= 1 and <= 7)
            {
                W32(geom, GjkBaseVftable);                                                      // 005c69b5
                PMM_FREE(geom, GjkGeomSize(type), 0x10);                                        // 005c69bb
            }
            geom = next;
        }
        list.m_geom_count = 0;                                                                  // 005c69cf
        list.m_first_geom = 0;
    }

    // The persistent arm every shape creator shares (e.g. 0041a675..0041a6be): PMM_ALLOC(size, 0x10); m_count++, flags 0, the
    // vtable; then the next unique id (lock cmpxchg) into +0x30 and flag 4. A failed PMM_ALLOC writes through null in retail.
    internal uint AllocatePersistentGeom(uint size, uint vtable, ref int poolCount, uint nullWriteAddress)
    {
        uint geom = PMM_ALLOC(size, 0x10);
        if (geom == 0)
            throw new T6GameTrap(nullWriteAddress, $"a persistent gjk shape (vtable {vtable:x8}): PMM_ALLOC({size:x}, 0x10) failed and retail writes through null");
        ++poolCount;
        W32(geom + GjkFlags, 0);
        W32(geom, vtable);
        uint id = g_gjk_unique_id_database;
        g_gjk_unique_id_database = id + 1;
        W32(geom + GjkFlags, U32(geom + GjkFlags) | 4);
        W32(geom + GjkGeomId, id);
        return geom;
    }

    internal void WF32(uint address, float value) => W32(address, BitConverter.SingleToUInt32Bits(value));
}

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00838747..0083877d of G_CreatePhysicsObject [t6zm 00836eb7..00836eed] =====
    // Under critical section 3 (the caller's): a create_gjk_geom_collision_visitor (vtable 00c339c4, list {0, 0}) and
    // create_gjk_geom(ent, &visitor, 0, 0x280ec93, true). The list goes to Phys_ObjCreateAxis (005cfbd0, PHYS-BODY), which
    // keeps it in the body (destroy_gjk_geom frees it when the body cannot be made).
    internal const int PhysicsObjectBrushMask = 0x280ec93;                                      // 00838750

    internal T6PhysGeomList G_CreatePhysicsObjectGeoms(uint ent, T6PhysWorld world)
    {
        var visitor = new GjkCollisionVisitor(world, Database.Memory);
        Gjk_CreateGeom(ent, visitor, PhysicsObjectBrushMask, true);                             // 0083877d 00401600
        return visitor.List;
    }

    /// <summary>
    /// create_gjk_geom_collision_visitor (t6mp vtable 00c339c4 [t6zm 00c206d0]): the persistent allocator. Its prolog always
    /// accepts, its epilog (004af9f0 [005d6aa0]) heads its list with the shape; the shape creators' persistent arms are here,
    /// writing the shapes into the physics buffer of <paramref name="world"/> from the zone memory <paramref name="zone"/>.
    /// </summary>
    internal sealed class GjkCollisionVisitor(T6PhysWorld world, XMemory zone) : IT6GjkGeomAllocator<uint>
    {
        /// <summary>The visitor's +4: the gjk_geom_list_t it fills.</summary>
        public readonly T6PhysGeomList List = new();

        public bool IsQuery => false;                                                           // 0042e800
        public void GetLocalQueryAabb(ref Vector3 min, ref Vector3 max) { }                     // 00530f50: ret 8
        public bool CreateProlog(Vector3 min, Vector3 max, uint source, bool zoneSource) => true;   // 004af110

        // ===== t6mp 004af9f0 [t6zm 005d6aa0]: query_create_epilog(geom) =====
        public void CreateEpilog(uint geom, uint source)
        {
            world.W32(geom + T6PhysWorld.GjkNextGeom, List.m_first_geom);                       // 004af9f9
            ++List.m_geom_count;                                                                // 004af9fc
            List.m_first_geom = geom;                                                           // 004af9ff
        }

        public void OrFlags(uint geom, uint flags) => world.W32(geom + T6PhysWorld.GjkFlags, world.U32(geom + T6PhysWorld.GjkFlags) | flags);
        public void SetContents(uint geom, int contents) => world.W32(geom + T6PhysWorld.GjkContents, (uint)contents);
        public void SetXform(uint geom, uint xform) => world.W32(geom + T6PhysWorld.GjkXform, xform);

        // fld / fstp copies (a signalling NaN comes out quiet).
        void CopyVec(uint destination, Vector3 v)
        {
            world.WF32(destination, X87CopyFloat(v.X));
            world.WF32(destination + 4, X87CopyFloat(v.Y));
            world.WF32(destination + 8, X87CopyFloat(v.Z));
        }

        void CopyMat(uint destination, in T6PhysMat44 m)
        {
            CopyVec(destination, m.X);
            CopyVec(destination + 0x10, m.Y);
            CopyVec(destination + 0x20, m.Z);
            CopyVec(destination + 0x30, m.W);
        }

        // ===== t6mp 0041a630: gjk_aabb_t::create(center, dims, stype, allocator) [t6zm 006e7fa0] =====
        // m_brush (+0x70) 0; m_center_local (+0x50) and m_dims (+0x60) x87 copies; stype (+0x40).
        public uint CreateAabb(Vector3 center, Vector3 dims, int stype)
        {
            uint geom = world.AllocatePersistentGeom(0x80, T6PhysWorld.GjkAabbVftable, ref world.aabb_pool_count, 0x0041a6ba);
            world.W32(geom + 0x70, 0);                                                          // 0041a699
            CopyVec(geom + 0x50, center);                                                       // 0041a6c5..0041a6d9
            CopyVec(geom + 0x60, dims);                                                         // 0041a6dc..0041a6ee
            world.W32(geom + T6PhysWorld.GjkStype, (uint)stype);                                // 0041a6f1
            return geom;
        }

        // ===== t6mp 004e9120: gjk_brush_t::create(brush, stype, allocator) [t6zm 00697bc0] =====
        // No sides (+0x1c): a gjk_aabb_t of (maxs + mins) * 0.5 / (maxs - mins) * 0.5 with flag 0x10, the brush contents and
        // m_brush (+0x70) = brush. Else a gjk_brush_t: +0x50 / +0x54 the brush's numverts / verts words (+0x54 / +0x58), m_brush
        // (+0x58), stype, flag 0x10, the brush contents.
        public uint CreateBrush(uint brush, int stype)
        {
            Vector3 mins = Vec(zone, brush + L.cbrush_t.mins), maxs = Vec(zone, brush + L.cbrush_t.maxs);
            if (zone.U32(brush + L.cbrush_t.numsides) == 0)                                     // 004e9131
            {
                Vector3 center = new((maxs.X + mins.X) * 0.5f, (mins.Y + maxs.Y) * 0.5f, (maxs.Z + mins.Z) * 0.5f);
                Vector3 dims = new((maxs.X - mins.X) * 0.5f, (maxs.Y - mins.Y) * 0.5f, (maxs.Z - mins.Z) * 0.5f);
                uint box = CreateAabb(center, dims, stype);                                     // 004e91c5 0041a630
                OrFlags(box, 0x10);                                                             // 004e91d0
                world.W32(box + T6PhysWorld.GjkContents, zone.U32(brush + L.cbrush_t.contents));
                world.W32(box + 0x70, brush);                                                   // 004e91d7
                return box;
            }
            uint geom = world.AllocatePersistentGeom(0x60, T6PhysWorld.GjkBrushVftable, ref world.brush_pool_count, 0x004e9258);
            world.W32(geom + 0x50, zone.U32(brush + L.cbrush_t.numverts));                      // 004e925f..004e9265
            world.W32(geom + 0x58, brush);                                                      // 004e926b
            world.W32(geom + T6PhysWorld.GjkStype, (uint)stype);                                // 004e926e
            world.W32(geom + 0x54, zone.U32(brush + L.cbrush_t.verts));                         // 004e9271
            OrFlags(geom, 0x10);                                                                // 004e9277
            world.W32(geom + T6PhysWorld.GjkContents, zone.U32(brush + L.cbrush_t.contents));   // 004e927c
            return geom;
        }

        // ===== t6mp 00415f00: gjk_obb_t::create(xform, dims, stype, allocator) [t6zm 004eb5e0] =====
        // m_dims (+0x50), the xform rows (+0x60 / +0x70 / +0x80, the offset +0x90), x87 copies; stype.
        public uint CreateObb(in T6PhysMat44 xform, Vector3 dims, int stype)
        {
            uint geom = world.AllocatePersistentGeom(0xa0, T6PhysWorld.GjkObbVftable, ref world.obb_pool_count, 0x00415f89);
            CopyVec(geom + 0x50, dims);                                                         // 00415f91..00415fa8
            CopyMat(geom + 0x60, xform);                                                        // 00415fab..00416002
            world.W32(geom + T6PhysWorld.GjkStype, (uint)stype);                                // 00416008
            return geom;
        }

        // ===== t6mp 0064f6b0: gjk_cylinder_t::create(axis, half_height, radius, xform, stype, allocator) [t6zm 005a1c20] =====
        // m_axis (+0x50), m_half_height (+0x54) and m_radius (+0x58) movss (bits kept), m_geom_radius (+0x5c) +0, the xform rows
        // (+0x60..+0x98) x87 copies; stype.
        public uint CreateCylinder(int axis, float halfHeight, float radius, in T6PhysMat44 xform, int stype)
        {
            uint geom = world.AllocatePersistentGeom(0xa0, T6PhysWorld.GjkCylinderVftable, ref world.cylinder_pool_count, 0x0064f739);
            world.WF32(geom + 0x54, halfHeight);                                                // 0064f74b
            world.W32(geom + 0x50, (uint)axis);                                                 // 0064f756
            world.WF32(geom + 0x58, radius);                                                    // 0064f75d
            world.W32(geom + 0x5c, 0);                                                          // 0064f765
            CopyMat(geom + 0x60, xform);                                                        // 0064f76a..0064f7c4
            world.W32(geom + T6PhysWorld.GjkStype, (uint)stype);                                // 0064f7ca
            return geom;
        }

        // ===== t6mp 00402170: create_polygon_cylinder_gjk_geom(mins, maxs, stype, allocator) [t6zm 004515b0] =====
        // gjk_polygon_cylinder_t::create (004ea620: the shape, setup_gjk_polygon_cylinder(mins, maxs, 0.5, geom) 006d9280, stype),
        // then setup_gjk_polygon_cylinder again with the same inputs, which rewrites the same words. The setup
        // (T6GjkPolygonCylinder.Setup; 00d67a98 [00d5d958] is 1, so the polygon radius is the cached 1 / cos(pi / 12) times the
        // radius): m_center (+0x50) (0, 0, center z) (+0x5c untouched), the polygon radius +0x60, the capsule radius +0x64, the
        // half height +0x68, the geom radius 0.5 +0x6c, the head / foot offsets +0x70 / +0x74 (at most 10 / 2), the mode +0x78 0.
        public uint CreatePolygonCylinder(Vector3 mins, Vector3 maxs, int stype)
        {
            uint geom = world.AllocatePersistentGeom(0x80, T6PhysWorld.GjkPolygonCylinderVftable, ref world.polygon_cylinder_pool_count, 0x004ea6a9);
            var setup = new T6GjkPolygonCylinder();
            setup.Setup(mins, maxs);                                                            // 004ea6c8 / 004021b0 006d9280
            world.WF32(geom + 0x68, setup.HalfHeight);
            world.WF32(geom + 0x64, setup.CapsuleRadius);
            world.WF32(geom + 0x60, setup.PolygonRadius);
            world.WF32(geom + 0x6c, setup.GeomRadiusValue);
            world.WF32(geom + 0x50, 0f);
            world.WF32(geom + 0x54, 0f);
            world.WF32(geom + 0x58, setup.CenterPoint.Z);
            world.WF32(geom + 0x70, setup.HeadOffset);
            world.WF32(geom + 0x74, setup.FootOffset);
            world.W32(geom + 0x78, 0);
            world.W32(geom + T6PhysWorld.GjkStype, (uint)stype);                                // 004ea6d4
            return geom;
        }
    }
}
