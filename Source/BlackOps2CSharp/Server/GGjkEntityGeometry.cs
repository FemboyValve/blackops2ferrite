using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The server gent geometry of the GJK query (t6zm): gjk_query_gents 0046daf0 filters each candidate through its server
// DObj (006dea00, 00543ed0, 0056bd40), gjk_query_output::add(gentity_t*) 006c7700 builds the entity info and the
// local query box, and create_gjk_geom 005284b0 makes the gent's shapes: the regular player / actor hull, a script
// brush model's brushes (0063b4e0 -> 004e6950 query walk) or the first model's collmap (008e8460 -> 00601780).
// create_gjk_geom and its arms are written once over the allocator (IT6GjkGeomAllocator, GPhysGeom.cs): the query's
// (GjkQueryAllocator: managed shapes for the query solver) or a physics body's create_gjk_geom_collision_visitor
// (GjkCollisionVisitor: persistent shapes in the physics buffer, G_CreatePhysicsObject). The brush model arm walks the
// query box for a query and the whole leaf brush tree (006d9dc0) otherwise.
internal sealed partial class T6ServerGame
{
    // ===== t6zm 006dea00: whether the gent query filters an entity through its server DObj =====
    // eType 14 / 15 and a big dog (+58 == 1) always do; a brush entity (s.solid 0xffffff), a player (1) or an
    // actor (16) does not; every other entity does.
    bool Gjk_ClipsThroughDObj(uint entity)
    {
        ushort type = mem.U16(entity + GE.s_eType);
        if (type is 0xe or 0xf || mem.I32(entity + 0x58) == 1) return true;
        if (mem.I32(entity + GE.s_solid) == 0xffffff || type is 0x10 or 1) return false;
        return true;
    }

    // ===== t6zm 006f09c0: the entity is a big dog actor (actor.species == AI_SPECIES_BIGDOG) =====
    bool Gjk_IsBigDog(uint entity)
    {
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        return actor != 0 && mem.I32(actor + 0xc) == 1;
    }

    // ===== t6zm 00543ed0: the DObj's first model has a collmap (00470d80 model 0 -> 005ac120 numCollmaps != 0) =====
    bool Gjk_DObjHasCollmap(T6ServerDObj dobj) =>
        dobj.Models.Length > 0 && Database.Memory.U8(dobj.Models[0] + (uint)L.XModel.numCollmaps) != 0;

    // ===== t6zm 0056bd40: DObjHasContents(dobj, contents): any model's XModelGetContents (00546790) meets the mask =====
    static bool Gjk_DObjHasContents(T6ServerDObj dobj, int contents)
    {
        for (int i = 0; i < dobj.Models.Length; ++i)
            if ((dobj.Shapes[i].Contents & (uint)contents) != 0) return true;
        return false;
    }

    // ===== t6zm 0046daf0 (the area-entity loop): the DObj filter before gjk_query_output::add =====
    bool Gjk_GentPassesDObjFilter(uint entity, int contents)
    {
        if (!Gjk_ClipsThroughDObj(entity)) return true;
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(entity + GE.s_number));                 // 0046dc4e 0053fab0
        if (dobj is null) return true;
        return Gjk_DObjHasCollmap(dobj) && Gjk_DObjHasContents(dobj, contents);
    }

    // ===== t6zm 006c7700: the entity info gjk_query_output::add(gentity_t*) creates =====
    // A regular player / actor hull (eType 1 or 16, not a big dog) takes the identity axes (02bb84b0); every other gent
    // AnglesToAxis(r.currentAngles) (00429360). Both take r.currentOrigin as the offset.
    internal T6GjkEntityInfo Gjk_CaptureEntityInfo(uint entity)
    {
        Vector3 origin = AIPhys_ReadVector(entity + GE.r_currentOrigin);
        T6PhysMat44 mat;
        ushort type = mem.U16(entity + GE.s_eType);
        if (type is 0x10 or 1 && !Gjk_IsBigDog(entity))
            mat = T6PhysMat44.Translation(origin);
        else
        {
            Span<float> axis = stackalloc float[9];
            Vector3 angles = AIPhys_ReadVector(entity + GE.r_currentAngles);
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);               // 006c7804 00429360
            mat = new T6PhysMat44
            {
                X = new(axis[0], axis[1], axis[2]), Y = new(axis[3], axis[4], axis[5]),
                Z = new(axis[6], axis[7], axis[8]), W = origin,
            };
        }
        return new()
        {
            Entity = entity,
            Number = mem.U16(entity + GE.s_number),
            UseCount = mem.I32(entity + GE.useCount),
            BirthTime = mem.I32(entity + GE.birthTime),
            Mat = mat,
        };
    }

    // ===== t6zm 006c7700: gjk_query_output::add(input, gentity_t*) =====
    internal void Gjk_AddGent(T6GjkQueryInput input, uint entity, T6GjkQueryOutput output)
    {
        if (!output.BeginGent(Gjk_CaptureEntityInfo(entity))) return;
        Gjk_CreateGeom(entity, new GjkQueryAllocator(this, output), input.Contents, false);     // 006c78cb 005284b0
    }

    /// <summary>
    /// The gent and cent queries' allocator (gjk_query_output, vtable +4 is_query true): its prolog / epilog are the query
    /// output's (the bpei cache), and every shape creator takes its query arm (flag 1, the managed shape the query solver
    /// reads). The persistent allocator of the physics bodies is <see cref="GjkCollisionVisitor"/> (GPhysGeom.cs).
    /// </summary>
    sealed class GjkQueryAllocator(T6ServerGame game, T6GjkQueryOutput output) : IT6GjkGeomAllocator<T6GjkGeom>
    {
        public bool IsQuery => true;
        public void GetLocalQueryAabb(ref Vector3 min, ref Vector3 max) => output.GetLocalQueryAabb(out min, out max);
        public bool CreateProlog(Vector3 min, Vector3 max, uint source, bool zoneSource) =>
            output.QueryCreateProlog(min, max, source, zoneSource);
        public void CreateEpilog(T6GjkGeom geom, uint source) => output.QueryCreateEpilog(geom, source);
        public T6GjkGeom CreateBrush(uint brush, int stype) => game.Gjk_CreateBrushGeom(brush);
        public T6GjkGeom CreateAabb(Vector3 center, Vector3 dims, int stype) =>
            new T6GjkAabb { CenterLocal = center, Dims = dims, Flags = 1 };
        public T6GjkGeom CreateObb(in T6PhysMat44 xform, Vector3 dims, int stype) =>
            new T6GjkObb { Dims = dims, Xform = xform, Flags = 1 };
        public T6GjkGeom CreateCylinder(int axis, float halfHeight, float radius, in T6PhysMat44 xform, int stype) =>
            new T6GjkCylinder { Axis = axis, HalfHeight = halfHeight, Radius = radius, GeomRadiusValue = 0f, Xform = xform, Flags = 1 };
        public T6GjkGeom CreatePolygonCylinder(Vector3 mins, Vector3 maxs, int stype)
        {
            var cylinder = new T6GjkPolygonCylinder { Flags = 1 };
            cylinder.Setup(mins, maxs);
            return cylinder;
        }
        public void OrFlags(T6GjkGeom geom, uint flags) => geom.Flags |= flags;
        public void SetContents(T6GjkGeom geom, int contents) => geom.Contents = contents;
        public void SetXform(T6GjkGeom geom, uint xform) =>
            throw new NotSupportedException("create_xmodel_gjk_geom: a query geom with its own transform (flag 8) is not reached");
    }

    // Branches of create_gjk_geom the gent query reaches whose owners are not ported, refused before any query state
    // changes: a brush model past the clip map's submodels (the thread's box model, 0055b1b6 -> 00450150) and a
    // server DObj without models (008e847c reads model 0's numCollmaps through null).
    internal void Gjk_PreflightGeom(uint entity)
    {
        ushort type = mem.U16(entity + GE.s_eType);
        if (type is 0x10 or 1 && !Gjk_IsBigDog(entity)) return;
        ushort classname = mem.U16(entity + GE.classname);
        if (classname == scr_const["script_brushmodel"] || classname == scr_const["glass"])
        {
            Gjk_PreflightBrushModel(mem.U16(entity + GL.gentity_t.s + GL.entityState_s.index));
            return;
        }
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(entity + GE.s_number));
        Gjk_PreflightDObjGeom(dobj?.Models);
    }

    /// <summary>The brush model arm's unported owner, for either thread's query: a brush model past the clip map's
    /// submodels (the thread's box model, 0055b1b6 -> 00450150).</summary>
    internal void Gjk_PreflightBrushModel(ushort model)
    {
        if (model >= Database.Memory.U32(LevelClipMapHeader() + L.clipMap_t.numSubModels))
            throw Trap(0x0055b1b6, "create_brush_model_gjk_geom: a brush model past the submodels (the thread's box model) is not ported");
    }

    /// <summary>The DObj arm's (008e8460) unported read, for either thread's DObj (null: none): a DObj without models reads
    /// model 0's numCollmaps through null (008e847c).</summary>
    internal static void Gjk_PreflightDObjGeom(uint[]? models)
    {
        if (models is { Length: 0 })
            throw Trap(0x008e847c, "create_gjk_geom: a DObj without models reads numCollmaps through a null model");
    }

    // ===== t6zm 005284b0 [t6mp 00401600]: create_gjk_geom(gent, allocator, 1 / 0, brush_mask, b_fallback_to_bounding_box) =====
    // One routine for every allocator: the gent query's (gjk_query_output) and the physics body's
    // (create_gjk_geom_collision_visitor, G_CreatePhysicsObject 0083877d). The third argument is not read. A regular player
    // / actor (eType 1 or 16, not a big dog) is a polygon cylinder over r.mins / r.maxs; a script_brushmodel or a glass its
    // brush model's brushes; any other gent its server DObj's first model's collmap (or bounding box).
    void Gjk_CreateGeom<TGeom>(uint gent, IT6GjkGeomAllocator<TGeom> allocator, int brushMask, bool fallback)
    {
        int contents = mem.I32(gent + GE.r_contents);                                           // 00401610
        ushort type = mem.U16(gent + GE.s_eType);
        if (type is 0x10 or 1 && !Gjk_IsBigDog(gent))                                          // 005284db 006f09c0
        {
            // The hull's query box: r.mins / r.maxs expanded by PT_AC_EPS and the guarded 1 / cos(pi / 12) (005cd7f0).
            Vector3 mins = AIPhys_ReadVector(gent + GE.r_mins), maxs = AIPhys_ReadVector(gent + GE.r_maxs);
            Vector3 queryMin = mins, queryMax = maxs;
            T6GjkQueryOutput.ExpandRegularHullBounds(ref queryMin, ref queryMax);
            if (!allocator.CreateProlog(queryMin, queryMax, gent, zoneSource: false)) return;  // [vtable +0x14]
            // 004515b0 [t6mp 00402170]: gjk_polygon_cylinder_t (stype 0x1d) over r.mins / r.maxs; flag 0x10 and the contents.
            TGeom cylinder = allocator.CreatePolygonCylinder(mins, maxs, 0x1d);
            allocator.OrFlags(cylinder, 0x10);
            allocator.SetContents(cylinder, contents);
            allocator.CreateEpilog(cylinder, gent);                                             // [vtable +0x18]
            return;
        }
        ushort classname = mem.U16(gent + GE.classname);
        if (classname == scr_const["script_brushmodel"] || classname == scr_const["glass"])
        {
            Gjk_CreateBrushModelGeom(mem.U16(gent + GL.gentity_t.s + GL.entityState_s.index), brushMask, allocator);   // 005285e9 0063b4e0
            return;
        }
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(gent + GE.s_number));                   // 005285b5 0053fab0
        Gjk_CreateDObjGeom(dobj?.Models, allocator, brushMask, fallback, contents);             // 005285c9 008e8460
    }

    // ===== t6zm 0063b4e0 [t6mp 00550d90]: create_brush_model_gjk_geom(brushModel, contents_mask, allocator) =====
    // A query allocator (vtable +4) takes query_brush_model_gjk_geom (004e6950 [004a2500]): the brushes under its local
    // query box. Any other walks the model's whole leaf brush tree (006d9dc0 [005f4fd0]).
    internal void Gjk_CreateBrushModelGeom(ushort brushModel, int mask, T6GjkQueryOutput output) =>
        Gjk_CreateBrushModelGeom(brushModel, mask, new GjkQueryAllocator(this, output));

    void Gjk_CreateBrushModelGeom<TGeom>(ushort brushModel, int mask, IT6GjkGeomAllocator<TGeom> allocator)
    {
        if (allocator.IsQuery)
        {
            Gjk_QueryBrushModelGeom(brushModel, mask, allocator);
            return;
        }
        XMemory m = Database.Memory;
        uint header = LevelClipMapHeader();
        if (brushModel >= m.U32(header + L.clipMap_t.numSubModels))                            // 00550dbd 00443690
            throw Trap(0x00550dbd, "create_brush_model_gjk_geom: a brush model past the submodels (the thread's box model, CM_ClipHandleToModel 00443690 -> 00635ef0) is not ported");
        uint leaf = m.U32(header + L.clipMap_t.cmodels) + brushModel * (uint)L.cmodel_t.Size + (uint)L.cmodel_t.leaf;
        uint nodes = m.U32(header + L.clipMap_t.info + L.ClipInfo.leafbrushNodes);              // 00550dc5 (cm +0x24)
        int count = 0;
        Gjk_WalkBrushModelTree(nodes + (uint)m.I32(leaf + L.cLeaf_s.leafBrushNode) * L.cLeafBrushNode_s.Size, ref count, allocator, mask);   // 00550de5
    }

    // ===== t6zm 006d9dc0 [t6mp 005f4fd0]: the whole-tree brush walk (node, &count, allocator, contents_mask) =====
    // No box and no node contents test: a leaf (count > 0) visits each brush whose contents meet the mask and adds its count;
    // a negative count first walks the next node; then, unless both child offsets are 0, the first child is walked and the
    // walk continues down the second.
    void Gjk_WalkBrushModelTree<TGeom>(uint node, ref int count, IT6GjkGeomAllocator<TGeom> allocator, int mask)
    {
        XMemory m = Database.Memory;
        while (true)
        {
            short leafCount = m.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (leafCount > 0)
            {
                uint brushes = m.U32(LevelClipMapHeader() + L.clipMap_t.info + L.ClipInfo.brushes);   // 005f5061 (cm +0x44)
                uint list = m.U32(node + L.cLeafBrushNode_s.data + L.cLeafBrushNodeLeaf_t.brushes);
                for (int i = 0; i < leafCount; ++i)
                {
                    uint brush = brushes + m.U16(list + (uint)i * 2) * (uint)L.cbrush_t.Size;
                    if ((m.I32(brush + L.cbrush_t.contents) & mask) != 0)
                        Gjk_VisitBrushModelBrush(brush, allocator);                             // 005f506c..005f509b
                }
                count += leafCount;                                                             // 005f50af
                return;
            }
            if (leafCount < 0)
                Gjk_WalkBrushModelTree(node + (uint)L.cLeafBrushNode_s.Size, ref count, allocator, mask);   // 005f4ffa
            ushort first = m.U16(node + L.cLeafBrushNode_s.data + 8), second = m.U16(node + L.cLeafBrushNode_s.data + 10);
            if (first == 0 && second == 0) return;                                              // 005f5002..005f500f
            Gjk_WalkBrushModelTree(node + first * (uint)L.cLeafBrushNode_s.Size, ref count, allocator, mask);   // 005f5027
            node += second * (uint)L.cLeafBrushNode_s.Size;                                     // 005f502c..005f5036
        }
    }

    // ===== t6zm 004e6950 [t6mp 004a2500]: query_brush_model_gjk_geom(brushModel, contents_mask, allocator) =====
    // Its query visitor (vtable 00c7b3d4 [00c85184]) has no thread info, so the brush walk keeps no check marks. The level's
    // clip map is the client's as much as the server's (one cm in the process).
    void Gjk_QueryBrushModelGeom<TGeom>(ushort brushModel, int mask, IT6GjkGeomAllocator<TGeom> allocator)
    {
        Vector3 mn = default, mx = default;
        allocator.GetLocalQueryAabb(ref mn, ref mx);                                            // 004e699a [vtable +8]
        XMemory m = Database.Memory;
        uint header = LevelClipMapHeader();
        if (brushModel >= m.U32(header + L.clipMap_t.numSubModels))                            // 0055b1a0
            throw Trap(0x0055b1b6, "create_brush_model_gjk_geom: a brush model past the submodels (the thread's box model) is not ported");
        uint leaf = m.U32(header + L.clipMap_t.cmodels) + brushModel * (uint)L.cmodel_t.Size + (uint)L.cmodel_t.leaf;
        // ===== 00653180: colgeom_visitor_t::intersect_box_brushnode of the model's leaf =====
        int node = m.I32(leaf + L.cLeaf_s.leafBrushNode);
        if (node == 0) return;
        Vector3 leafMin = Vec(m, leaf + L.cLeaf_s.mins), leafMax = Vec(m, leaf + L.cLeaf_s.maxs);
        if (!(mx.X >= leafMin.X && mx.Y >= leafMin.Y && mx.Z >= leafMin.Z &&
            leafMax.X >= mn.X && leafMax.Y >= mn.Y && leafMax.Z >= mn.Z)) return;
        uint info = header + L.clipMap_t.info;
        uint nodes = m.U32(info + L.ClipInfo.leafbrushNodes);
        Gjk_IntersectBrushModelNode(nodes + (uint)node * L.cLeafBrushNode_s.Size, mn, mx, mask, allocator);
    }

    static Vector3 Vec(XMemory m, uint address) => new(m.F32(address), m.F32(address + 4), m.F32(address + 8));

    // ===== t6zm 005ee630: colgeom_visitor_t::intersect_box_brushnode(node) =====
    // A node whose contents miss the mask ends the walk; a leaf (count > 0) visits its brushes; a negative count
    // first walks the next node; the split visits the near child when the box straddles (mn <= dist, unordered
    // included; mx >= dist) and continues down the far one.
    void Gjk_IntersectBrushModelNode<TGeom>(uint node, Vector3 mn, Vector3 mx, int mask, IT6GjkGeomAllocator<TGeom> allocator)
    {
        XMemory m = Database.Memory;
        uint brushes = m.U32(LevelClipMapHeader() + L.clipMap_t.info + L.ClipInfo.brushes);
        if ((mask & m.I32(node + L.cLeafBrushNode_s.contents)) == 0) return;
        while (true)
        {
            short count = m.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (count != 0)
            {
                if (count > 0)
                {
                    uint list = m.U32(node + L.cLeafBrushNode_s.data + L.cLeafBrushNodeLeaf_t.brushes);
                    for (int i = 0; i < count; ++i)
                    {
                        uint brush = brushes + m.U16(list + (uint)i * 2) * (uint)L.cbrush_t.Size;
                        Vector3 bMin = Vec(m, brush + L.cbrush_t.mins), bMax = Vec(m, brush + L.cbrush_t.maxs);
                        if ((mask & m.I32(brush + L.cbrush_t.contents)) != 0 &&
                            mx.X >= bMin.X && mx.Y >= bMin.Y && mx.Z >= bMin.Z &&
                            bMax.X >= mn.X && bMax.Y >= mn.Y && bMax.Z >= mn.Z)
                            Gjk_VisitBrushModelBrush(brush, allocator);                         // 005ee73d [vtable +0xc]
                    }
                    return;
                }
                Gjk_IntersectBrushModelNode(node + (uint)L.cLeafBrushNode_s.Size, mn, mx, mask, allocator);
            }
            int axis = m.U8(node + L.cLeafBrushNode_s.axis);
            float dist = m.F32(node + L.cLeafBrushNode_s.data);
            float lo = axis == 0 ? mn.X : axis == 1 ? mn.Y : mn.Z, hi = axis == 0 ? mx.X : axis == 1 ? mx.Y : mx.Z;
            uint near = m.U16(node + L.cLeafBrushNode_s.data + 8), far = m.U16(node + L.cLeafBrushNode_s.data + 10);
            uint next;
            if (!(lo > dist))
            {
                if (hi >= dist)
                    Gjk_IntersectBrushModelNode(node + near * (uint)L.cLeafBrushNode_s.Size, mn, mx, mask, allocator);
                next = far;
            }
            else
                next = near;
            node += next * (uint)L.cLeafBrushNode_s.Size;
            if ((mask & m.I32(node + L.cLeafBrushNode_s.contents)) == 0) return;
        }
    }

    // ===== t6zm 0062da10 [t6mp 00575b30]: query_brush_model_gjk_geom_visitor::visit(brush), and the whole-tree walk's
    // visit (005f506c..005f509b), the same steps: prolog over the brush bounds keyed by the brush, gjk_brush_t::create with
    // the brush's surface type ((axial_sflags[0] >> 20) & 0x3f, sar), epilog.
    void Gjk_VisitBrushModelBrush<TGeom>(uint brush, IT6GjkGeomAllocator<TGeom> allocator)
    {
        XMemory m = Database.Memory;
        if (!allocator.CreateProlog(Vec(m, brush + L.cbrush_t.mins), Vec(m, brush + L.cbrush_t.maxs), brush, zoneSource: true)) return;
        int stype = (m.I32(brush + L.cbrush_t.axial_sflags) >> 20) & 0x3f;
        allocator.CreateEpilog(allocator.CreateBrush(brush, stype), brush);                    // 0062da41 00697bc0
    }

    int gjkCaulkSurfaceFlags_;
    uint gjkCaulkHeader_;

    // ===== t6zm 00697bc0: gjk_brush_t::create(brush, stype, allocator) for a cbrush_t or a collmap BrushWrapper =====
    // The query arm (the persistent arm is GjkCollisionVisitor.CreateBrush). No sides: gjk_aabb_t of the bounds' center and
    // half extents ((maxs + mins) * 0.5, (maxs - mins) * 0.5) with m_brush; else gjk_brush_t over the brush's vertices (a
    // brush with sides and no vertices of its own supports with the one vertex its pointer addresses). Both take flag 0x10
    // and the brush contents; trace results report the brush contents and get_material_from_brush (007445b0) through
    // get_brush. The surface type (stype, +0x40) is not read by any ported query consumer.
    T6GjkGeom Gjk_CreateBrushGeom(uint brush)
    {
        XMemory m = Database.Memory;
        Vector3 mins = Vec(m, brush + L.cbrush_t.mins), maxs = Vec(m, brush + L.cbrush_t.maxs);
        int contents = m.I32(brush + L.cbrush_t.contents);
        uint numSides = m.U32(brush + L.cbrush_t.numsides);
        T6GjkGeom geom;
        if (numSides == 0)
            geom = T6GjkAabb.FromBrush(mins, maxs);
        else
        {
            uint numVerts = m.U32(brush + L.cbrush_t.numverts), verts = m.U32(brush + L.cbrush_t.verts);
            if (verts == 0)
                throw Trap(0x00738fe0, "gjk_brush_t: a brush with sides has no vertex pointer");
            var vertices = new Vector3[numVerts == 0 ? 1 : numVerts];
            for (uint i = 0; i < vertices.Length; ++i)
                vertices[i] = Vec(m, verts + i * 12);
            var sides = new T6Walkability.Plane[numSides];
            uint sideArray = m.U32(brush + L.cbrush_t.sides);
            for (uint i = 0; i < numSides; ++i)
            {
                uint plane = m.U32(sideArray + i * L.cbrushside_t.Size + L.cbrushside_t.plane);
                sides[i] = new(Vec(m, plane + L.cplane_s.normal), m.F32(plane + L.cplane_s.dist));
            }
            geom = new T6GjkBrush { Vertices = vertices, Mins = mins, Maxs = maxs, Sides = sides };
        }
        uint header = LevelClipMapHeader();
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x007445b0, "get_material_from_brush: no level clip map");
        if (gjkCaulkHeader_ != header)
        {
            gjkCaulkSurfaceFlags_ = T6WorldCollision.CaulkSurfaceFlags(zone, header + L.clipMap_t.info);
            gjkCaulkHeader_ = header;
        }
        geom.Flags = 1 | 0x10;
        geom.Contents = contents;
        geom.HasBrush = true;
        geom.ResultContents = contents;
        geom.ResultSurfaceFlags = T6WorldCollision.MaterialFromBrush(zone, brush, gjkCaulkSurfaceFlags_);
        return geom;
    }

    // ===== t6zm 008e8460 [t6mp 008e9d50]: the DObj arm of create_gjk_geom (dobj in EAX, allocator in EDI) =====
    // Both create_gjk_geom overloads end here: the gent one (005284b0) with Com_GetServerDObj's DObj, the centity one
    // (005bcf60) with Com_GetClientDObj's (00612dd0). `models` is that DObj's model list (DObj +0x78, count +9), null
    // without a DObj. Model 0 (00470d80); with collmaps, the first collmap's geom list must exist (0063c800); without,
    // only the bounding-box fallback builds. Hidden parts are not consulted: bone -1 takes collmaps[0] as a whole.
    internal void Gjk_CreateDObjGeom(uint[]? models, T6GjkQueryOutput output, int brushMask, bool fallback, int contents) =>
        Gjk_CreateDObjGeom(models, new GjkQueryAllocator(this, output), brushMask, fallback, contents);

    internal void Gjk_CreateDObjGeom<TGeom>(uint[]? models, IT6GjkGeomAllocator<TGeom> allocator, int brushMask, bool fallback, int contents)
    {
        if (models is null) return;
        Gjk_PreflightDObjGeom(models);
        uint model = models[0];
        XMemory z = Database.Memory;
        if (z.U8(model + (uint)L.XModel.numCollmaps) != 0)
        {
            if (z.U32(z.U32(model + (uint)L.XModel.collmaps)) == 0) return;
            Gjk_CreateXModelGeom(model, allocator, -1, brushMask, fallback, contents, 0);       // 008e84a1 00601780
        }
        else if (fallback)
            Gjk_CreateXModelGeom(model, allocator, -1, brushMask, true, contents, 0);           // 008e84be 00601780
    }

    // ===== t6zm 00601780 [t6mp 005a7c40]: create_xmodel_gjk_geom(model, allocator, bone_index, brush_mask, fallback, contents, xform) =====
    // The surface type every shape takes: (collSurfs[0].surfFlags >> 20) & 0x3f, 0xd without collSurfs (0xd00000). Each
    // geom of the collmap's list: a brush whose contents meet the mask (keyed and boxed by the brush, its own contents),
    // a type-1 box (an OBB when any orientation row's squared length exceeds 0.01, else an AABB) or a cylinder (half
    // height halfLengths.x, radius halfLengths.y, axis 0), keyed by its PhysGeomInfo. The OBB box min / max are zeroed
    // once per call and carried from geom to geom, as retail's stack slots are. With no geom seen (no list, or every
    // brush masked out), the fallback is a box over XModelGetBounds (0047c6a0 [00463aa0]; any axis with mins == maxs:
    // +-5 (00d5d95c [00d67a9c]) on every axis), keyed by the model. A non-zero xform sets flag 8 and +0x34.
    void Gjk_CreateXModelGeom<TGeom>(uint model, IT6GjkGeomAllocator<TGeom> allocator, int boneIndex, int brushMask, bool fallback,
        int contents, uint xform)
    {
        XMemory z = Database.Memory;
        uint collSurfs = z.U32(model + (uint)L.XModel.collSurfs);
        int stype = ((collSurfs != 0 ? z.I32(collSurfs + (uint)L.XModelCollSurf_s.surfFlags) : 0xd00000) >> 20) & 0x3f;   // 00601791..006017c7
        if (boneIndex >= 0)
            throw Trap(0x006017d7, "create_xmodel_gjk_geom: a bone collmap (004aa650) is not reached by the gent query");
        uint geomList = z.U8(model + (uint)L.XModel.numCollmaps) != 0 ? z.U32(z.U32(model + (uint)L.XModel.collmaps)) : 0;
        Vector3 mn = Vector3.Zero, mx = Vector3.Zero;
        bool seen = false;
        float limit = BitConverter.UInt32BitsToSingle(0x3c23d70a);                              // 00bea4a4: 0.01
        if (geomList != 0)
        {
            uint count = z.U32(geomList + (uint)L.PhysGeomList.count), geoms = z.U32(geomList + (uint)L.PhysGeomList.geoms);
            for (uint i = 0; i < count; ++i)
            {
                uint geom = geoms + i * (uint)L.PhysGeomInfo.Size;
                uint brush = z.U32(geom + (uint)L.PhysGeomInfo.brush);
                if (brush != 0)
                {
                    if ((z.I32(brush + L.BrushWrapper.contents) & brushMask) == 0) continue;
                    seen = true;
                    if (!allocator.CreateProlog(Vec(z, brush + L.BrushWrapper.mins), Vec(z, brush + L.BrushWrapper.maxs), geom, zoneSource: true))
                        continue;
                    TGeom brushGeom = allocator.CreateBrush(brush, stype);                      // 0060184e 00697bc0
                    if (xform != 0)
                    {
                        allocator.OrFlags(brushGeom, 8);
                        allocator.SetXform(brushGeom, xform);
                    }
                    allocator.CreateEpilog(brushGeom, geom);
                    continue;
                }
                seen = true;
                uint o = geom + (uint)L.PhysGeomInfo.orientation;
                Vector3 o0 = Vec(z, o), o1 = Vec(z, o + 12), o2 = Vec(z, o + 24);
                Vector3 offset = Vec(z, geom + (uint)L.PhysGeomInfo.offset);
                Vector3 half = Vec(z, geom + (uint)L.PhysGeomInfo.halfLengths);
                TGeom shape;
                if (z.I32(geom + (uint)L.PhysGeomInfo.type) == 1)
                {
                    if ((o0.X * o0.X + o0.Y * o0.Y) + o0.Z * o0.Z > limit || (o1.X * o1.X + o1.Y * o1.Y) + o1.Z * o1.Z > limit ||
                        (o2.X * o2.X + o2.Y * o2.Y) + o2.Z * o2.Z > limit)
                    {
                        for (int corner = 0; corner < 8; ++corner)
                        {
                            float hx = (corner & 1) != 0 ? half.X : -half.X;
                            float hy = (corner & 2) != 0 ? half.Y : -half.Y;
                            float hz = (corner & 4) != 0 ? half.Z : -half.Z;
                            float cx = (o1.X * hy + hx * o0.X) + o2.X * hz;
                            float cy = (o1.Y * hy + hx * o0.Y) + o2.Y * hz;
                            float cz = (hx * o0.Z + hy * o1.Z) + o2.Z * hz;
                            mn = new(cx > mn.X ? mn.X : cx, cy > mn.Y ? mn.Y : cy, cz > mn.Z ? mn.Z : cz);
                            mx = new(mx.X > cx ? mx.X : cx, mx.Y > cy ? mx.Y : cy, mx.Z > cz ? mx.Z : cz);
                        }
                        mn = new(mn.X + offset.X, mn.Y + offset.Y, mn.Z + offset.Z);
                        mx = new(mx.X + offset.X, mx.Y + offset.Y, mx.Z + offset.Z);
                        if (!allocator.CreateProlog(mn, mx, geom, zoneSource: true)) continue;
                        shape = allocator.CreateObb(new T6PhysMat44 { X = o0, Y = o1, Z = o2, W = offset }, half, stype);   // 00601be7 004eb5e0
                    }
                    else
                    {
                        mn = new(offset.X - half.X, offset.Y - half.Y, offset.Z - half.Z);
                        mx = new(half.X + offset.X, half.Y + offset.Y, half.Z + offset.Z);
                        if (!allocator.CreateProlog(mn, mx, geom, zoneSource: true)) continue;
                        shape = Gjk_CreateAabbGeom(mn, mx, stype, allocator);                    // 0060198b 0065ec00
                    }
                }
                else
                {
                    float r = half.X + half.Y;
                    Vector3 cylMin = new(offset.X - r, offset.Y - r, offset.Z - r);
                    Vector3 cylMax = new(r + offset.X, r + offset.Y, r + offset.Z);
                    if (!allocator.CreateProlog(cylMin, cylMax, geom, zoneSource: true)) continue;
                    shape = allocator.CreateCylinder(0, half.X, half.Y,                         // 00601d4f 005a1c20
                        new T6PhysMat44 { X = o0, Y = o1, Z = o2, W = offset }, stype);
                }
                Gjk_FinishShape(shape, allocator, contents, xform, geom);
            }
            if (seen) return;
        }
        if (!fallback) return;
        // ===== the bounding-box fallback (00601dac [005a826c]) =====
        Span<float> bounds = stackalloc float[6];
        XModelGetBounds(z, model, bounds);                                                      // 0047c6a0 [00463aa0]
        mn = new(bounds[0], bounds[1], bounds[2]);
        mx = new(bounds[3], bounds[4], bounds[5]);
        if (mn.X == mx.X || mn.Y == mx.Y || mn.Z == mx.Z)                                       // ucomiss / lahf: ordered equal
        {
            float size = BitConverter.UInt32BitsToSingle(0x40a00000);                           // 00d5d95c [00d67a9c]: 5.0
            mn = new(-size, -size, -size);
            mx = new(size, size, size);
        }
        if (!allocator.CreateProlog(mn, mx, model, zoneSource: true)) return;
        float nx = mn.X * 0.5f, ny = mn.Y * 0.5f, nz = mn.Z * 0.5f, xx = mx.X * 0.5f, xy = mx.Y * 0.5f, xz = mx.Z * 0.5f;
        TGeom box = allocator.CreateAabb(new(nx + xx, ny + xy, nz + xz), new(xx - nx, xy - ny, xz - nz), stype);   // 006e7fa0 [0041a630]
        Gjk_FinishShape(box, allocator, contents, xform, model);
    }

    // create_xmodel_gjk_geom's common tail of a shape: flag 8 and +0x34 for an xform, the contents (+0x44), flag 0x10, epilog.
    static void Gjk_FinishShape<TGeom>(TGeom shape, IT6GjkGeomAllocator<TGeom> allocator, int contents, uint xform, uint source)
    {
        if (xform != 0)
        {
            allocator.OrFlags(shape, 8);
            allocator.SetXform(shape, xform);
        }
        allocator.SetContents(shape, contents);
        allocator.OrFlags(shape, 0x10);
        allocator.CreateEpilog(shape, source);
    }

    // ===== t6zm 0065ec00 [t6mp 005c47c0]: create_aabb_gjk_geom(mn, mx, stype, allocator) =====
    // Both corners are halved before they are combined: center mn * 0.5 + mx * 0.5, half mx * 0.5 - mn * 0.5, then
    // gjk_aabb_t::create (006e7fa0 [0041a630]).
    static TGeom Gjk_CreateAabbGeom<TGeom>(Vector3 mn, Vector3 mx, int stype, IT6GjkGeomAllocator<TGeom> allocator)
    {
        float nx = mn.X * 0.5f, ny = mn.Y * 0.5f, nz = mn.Z * 0.5f;
        float xx = mx.X * 0.5f, xy = mx.Y * 0.5f, xz = mx.Z * 0.5f;
        return allocator.CreateAabb(new(nx + xx, ny + xy, nz + xz), new(xx - nx, xy - ny, xz - nz), stype);
    }

    // ===== t6zm 0047c6a0 [t6mp 00463aa0]: XModelGetBounds(model, mins, maxs): x87 copies of XModel mins (+0xac) / maxs (+0xb8) =====
    static void XModelGetBounds(XMemory z, uint model, Span<float> minsMaxs)
    {
        for (uint i = 0; i < 3; ++i)
        {
            minsMaxs[(int)i] = X87CopyFloat(z.F32(model + (uint)L.XModel.mins + i * 4));
            minsMaxs[(int)i + 3] = X87CopyFloat(z.F32(model + (uint)L.XModel.maxs + i * 4));
        }
    }

    // ===== DIAGNOSTIC (NOT RETAIL; the flow harness' collmap probe) =====
    // How the player's hull stands against the DObj collmaps the player's gjkcc gent query (setup_gjkcc_input 00846b90,
    // content mask T6GjkContext.ProximityMask) builds for every in-use entity at the origin of the entity named
    // `targetname` (a perk machine's model and its zm_collision_perks1 clip share the struct's origin): the same admission
    // (contents, 006dea00 / 00543ed0 / 0056bd40 DObj filter) and the same per-geom local boxes create_xmodel_gjk_geom
    // (00601780) gives its prologs, against the player's r.mins / r.maxs taken as a box of the hull's radius in the
    // entity's frame. The gap is the largest separating distance over the three local axes (negative: overlap depth).
    // Null when no admitted entity at that origin has a collmap geom.
    // DIAGNOSTIC (NOT RETAIL; the flow harness' gjkents probe): the entities SV_AreaEntities gives the player's gent query
    // (content mask T6GjkContext.ProximityMask) within `pad` units of the player's absolute box, with the DObj filter's verdict.
    internal string DiagnosticGjkAreaEntities(int playerSlot, float pad)
    {
        uint player = T6GameMemory.Ent(playerSlot);
        Vector3 p = AIPhys_ReadVector(player + GE.r_currentOrigin);
        Vector3 lo = p + AIPhys_ReadVector(player + GE.r_mins) - new Vector3(pad), hi = p + AIPhys_ReadVector(player + GE.r_maxs) + new Vector3(pad);
        var list = new List<int>();
        SV_AreaEntities([lo.X, lo.Y, lo.Z], [hi.X, hi.Y, hi.Z], T6GjkContext.ProximityMask, list, 1024);
        string Name(uint ent, int field) => mem.U16(ent + (uint)field) is var id && id != 0 ? System.Text.Encoding.Latin1.GetString(sl.SL_ConvertToString(id)) : "";
        return string.Join("; ", list.Where(n => T6GameMemory.Ent(n) != player).Select(n =>
        {
            uint ent = T6GameMemory.Ent(n);
            var models = Com_GetServerDObj(n)?.Models;
            string model = models is { Length: > 0 } ? Database.Memory.CString(Database.Memory.U32(models[0] + (uint)L.XModel.name)) : "-";
            return System.FormattableString.Invariant(
                $"{n} {Name(ent, GE.classname)} '{Name(ent, GE.targetname)}' model {model} contents 0x{mem.I32(ent + GE.r_contents):x} dobjfilter {Gjk_GentPassesDObjFilter(ent, T6GjkContext.ProximityMask)}");
        }));
    }

    // DIAGNOSTIC (NOT RETAIL; the flow harness' gjkgeoms probe): entity `number`'s model-0 collmap geoms whose local box comes
    // within `pad` units of the player's origin (in the entity's frame): kind, local box, sides / vertices, contents.
    internal string DiagnosticCollmapGeoms(int playerSlot, int number, float pad)
    {
        uint ent = T6GameMemory.Ent(number);
        if (Com_GetServerDObj(number) is not { Models.Length: > 0 } dobj) return "no dobj";
        XMemory z = Database.Memory;
        uint model = dobj.Models[0];
        if (z.U8(model + (uint)L.XModel.numCollmaps) == 0) return "no collmap";
        uint geomList = z.U32(z.U32(model + (uint)L.XModel.collmaps));
        Span<float> axis = stackalloc float[9];
        Vector3 angles = AIPhys_ReadVector(ent + GE.r_currentAngles);
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        Vector3 d = AIPhys_ReadVector(T6GameMemory.Ent(playerSlot) + GE.r_currentOrigin) - AIPhys_ReadVector(ent + GE.r_currentOrigin);
        Vector3 local = new(Vector3.Dot(d, new(axis[0], axis[1], axis[2])), Vector3.Dot(d, new(axis[3], axis[4], axis[5])),
            Vector3.Dot(d, new(axis[6], axis[7], axis[8])));
        uint count = z.U32(geomList + (uint)L.PhysGeomList.count), geoms = z.U32(geomList + (uint)L.PhysGeomList.geoms);
        var lines = new List<string> { System.FormattableString.Invariant($"{count} geoms, player local {local.X:F1} {local.Y:F1} {local.Z:F1}") };
        for (uint g = 0; g < count; ++g)
        {
            uint geom = geoms + g * (uint)L.PhysGeomInfo.Size;
            uint brush = z.U32(geom + (uint)L.PhysGeomInfo.brush);
            if (brush == 0)
            {
                lines.Add(System.FormattableString.Invariant($"geom {g} type {z.I32(geom + (uint)L.PhysGeomInfo.type)} offset {Vec(z, geom + (uint)L.PhysGeomInfo.offset)} half {Vec(z, geom + (uint)L.PhysGeomInfo.halfLengths)}"));
                continue;
            }
            Vector3 mn = Vec(z, brush + L.BrushWrapper.mins), mx = Vec(z, brush + L.BrushWrapper.maxs);
            if (local.X < mn.X - pad || local.X > mx.X + pad || local.Y < mn.Y - pad || local.Y > mx.Y + pad || local.Z < mn.Z - pad || local.Z > mx.Z + pad)
                continue;
            lines.Add(System.FormattableString.Invariant(
                $"geom {g} brush mins {mn.X:F1} {mn.Y:F1} {mn.Z:F1} maxs {mx.X:F1} {mx.Y:F1} {mx.Z:F1} sides {z.U32(brush + L.cbrush_t.numsides)} verts {z.U32(brush + L.cbrush_t.numverts)} contents 0x{z.I32(brush + L.BrushWrapper.contents):x}"));
        }
        return string.Join(" | ", lines);
    }

    internal float? DiagnosticCollmapGap(string targetname, int playerSlot)
    {
        uint player = T6GameMemory.Ent(playerSlot);
        uint named = 0;
        for (int i = 0; i < level_num_entities && named == 0; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0 && mem.U16(ent + GE.targetname) is var id && id != 0 &&
                System.Text.Encoding.Latin1.GetString(sl.SL_ConvertToString(id)) == targetname)
                named = ent;
        }
        if (named == 0) return null;
        Vector3 at = AIPhys_ReadVector(named + GE.r_currentOrigin);
        Vector3 p = AIPhys_ReadVector(player + GE.r_currentOrigin);
        Vector3 pMins = AIPhys_ReadVector(player + GE.r_mins), pMaxs = AIPhys_ReadVector(player + GE.r_maxs);
        float radius = MathF.Max(MathF.Max(pMaxs.X, pMaxs.Y), MathF.Max(-pMins.X, -pMins.Y));
        const int mask = T6GjkContext.ProximityMask;
        XMemory z = Database.Memory;
        float? best = null;
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (ent == player || mem.U8(ent + GE.r_inuse) == 0 || mem.U8(ent + GE.r_linked) == 0) continue;
            if (Vector3.Distance(AIPhys_ReadVector(ent + GE.r_currentOrigin), at) > 1f) continue;
            if ((mem.I32(ent + GE.r_contents) & mask) == 0 || !Gjk_ClipsThroughDObj(ent) || !Gjk_GentPassesDObjFilter(ent, mask)) continue;
            if (Com_GetServerDObj(i) is not { Models.Length: > 0 } dobj) continue;
            uint model = dobj.Models[0];
            if (z.U8(model + (uint)L.XModel.numCollmaps) == 0) continue;
            uint geomList = z.U32(z.U32(model + (uint)L.XModel.collmaps));
            if (geomList == 0) continue;
            Span<float> axis = stackalloc float[9];
            Vector3 angles = AIPhys_ReadVector(ent + GE.r_currentAngles);
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
            Vector3 d = p - AIPhys_ReadVector(ent + GE.r_currentOrigin);
            Vector3 local = new(Vector3.Dot(d, new(axis[0], axis[1], axis[2])), Vector3.Dot(d, new(axis[3], axis[4], axis[5])),
                Vector3.Dot(d, new(axis[6], axis[7], axis[8])));
            Vector3 hullMin = new(local.X - radius, local.Y - radius, local.Z + pMins.Z);
            Vector3 hullMax = new(local.X + radius, local.Y + radius, local.Z + pMaxs.Z);
            uint count = z.U32(geomList + (uint)L.PhysGeomList.count), geoms = z.U32(geomList + (uint)L.PhysGeomList.geoms);
            for (uint g = 0; g < count; ++g)
            {
                uint geom = geoms + g * (uint)L.PhysGeomInfo.Size;
                uint brush = z.U32(geom + (uint)L.PhysGeomInfo.brush);
                Vector3 mn, mx;
                if (brush != 0)
                {
                    if ((z.I32(brush + L.BrushWrapper.contents) & mask) == 0) continue;
                    mn = Vec(z, brush + L.BrushWrapper.mins); mx = Vec(z, brush + L.BrushWrapper.maxs);
                }
                else
                {
                    uint o = geom + (uint)L.PhysGeomInfo.orientation;
                    Vector3 o0 = Vec(z, o), o1 = Vec(z, o + 12), o2 = Vec(z, o + 24);
                    Vector3 offset = Vec(z, geom + (uint)L.PhysGeomInfo.offset), half = Vec(z, geom + (uint)L.PhysGeomInfo.halfLengths);
                    if (z.I32(geom + (uint)L.PhysGeomInfo.type) != 1)
                    {
                        float r = half.X + half.Y;
                        mn = offset - new Vector3(r); mx = offset + new Vector3(r);
                    }
                    else if (o0.LengthSquared() > 0.01f || o1.LengthSquared() > 0.01f || o2.LengthSquared() > 0.01f)
                    {
                        mn = new(float.MaxValue); mx = new(float.MinValue);
                        for (int corner = 0; corner < 8; ++corner)
                        {
                            Vector3 c = o0 * ((corner & 1) != 0 ? half.X : -half.X) + o1 * ((corner & 2) != 0 ? half.Y : -half.Y) +
                                o2 * ((corner & 4) != 0 ? half.Z : -half.Z);
                            mn = Vector3.Min(mn, c); mx = Vector3.Max(mx, c);
                        }
                        mn += offset; mx += offset;
                    }
                    else { mn = offset - half; mx = offset + half; }
                }
                Vector3 lo = mn - hullMax, hi = hullMin - mx;
                float gap = MathF.Max(MathF.Max(MathF.Max(lo.X, hi.X), MathF.Max(lo.Y, hi.Y)), MathF.Max(lo.Z, hi.Z));
                best = best is { } known ? MathF.Min(known, gap) : gap;
            }
        }
        return best;
    }
}
