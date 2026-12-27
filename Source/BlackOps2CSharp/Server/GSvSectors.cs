using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The world sector tree (cm_world, Docs/T6ServerGame.md): the binary space partition of the server's entities and of the
// level's static models that SV_AreaEntities (G_DoTouchTriggers, SpotWouldTelefrag, SV_ClipMoveToEntities ...) and the
// entity traces walk. Transcribed from t6mp (addresses in each banner; the dedicated server's cm_world.cpp / sv_world.cpp
// name the functions). The tree is the retail structure in the retail layout, at its t6mp address inside the game's
// address space:
//
//   cm_world     02532b30 (0x601c): mins (xyz), maxs (xyz), ushort freeHead at +0x18, sectors[1024] (0x18 each) at +0x1c:
//                contentsStaticModels +0, contentsEntities +4, ushort entities +8, ushort staticModels +0xa, float dist +0xc,
//                ushort axis +0x10, ushort parent / nextFree +0x12, ushort child[2] +0x14
//   sv.svEntities 028e7d98 (1024 x 0x20): ushort worldSector, ushort nextEntityInWorldSector, int linkcontents,
//                linkmin (xyz), linkmax (xyz)
//
// Entity numbers are the 0-based indices of g_entities; the lists store index + 1 (0 ends a list). The level's static
// models (clipMap_t.staticModelList, 0x54 bytes each in the zone) are linked by their absmin / absmax; the next-model
// links retail keeps in each model's writable part live in StaticModelNext here (the zone is shared with the client and
// stays read-only).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint CmWorldAddress = 0x02532b30, CmWorldSize = 0x601c;
    const uint SvEntitiesAddress = 0x028e7d98;
    const int CmWorldSectorCount = 1024;

    // cm_world offsets
    const int CW_mins = 0, CW_maxs = 0xc, CW_freeHead = 0x18, CW_sectors = 0x1c, CW_sectorStride = 0x18;
    const int WS_contentsStaticModels = 0, WS_contentsEntities = 4, WS_entities = 8, WS_staticModels = 0xa, WS_dist = 0xc,
        WS_axis = 0x10, WS_parent = 0x12, WS_child0 = 0x14, WS_child1 = 0x16;
    // svEntity_s offsets
    const int SE_worldSector = 0, SE_next = 2, SE_linkcontents = 4, SE_linkmin = 8, SE_linkmax = 0x14, SE_size = 0x20;

    bool worldSectorsMapped_;
    /// <summary>cStaticModel_s.writable.nextModelInWorldSector of each level static model (1-based list links).</summary>
    ushort[] staticModelNext_ = [];

    uint WSector(int node) => CmWorldAddress + CW_sectors + (uint)(node * CW_sectorStride);
    static uint SvEnt(int entNum) => SvEntitiesAddress + (uint)(entNum * SE_size);
    ref ushort CmFreeHead => ref mem.U16(CmWorldAddress + CW_freeHead);

    internal void EnsureWorldSectorsMapped()
    {
        if (worldSectorsMapped_)
            return;
        mem.MapGlobal(CmWorldAddress, (int)CmWorldSize, "cm_world");
        mem.MapGlobal(SvEntitiesAddress, 1024 * SE_size, "sv.svEntities");
        worldSectorsMapped_ = true;
    }

    // ---- the level's clipMap_t (the static world the sectors partition) ----

    /// <summary>TEST SEAM: a clipMap_t image the oracle suites place in zone memory in place of the level's.</summary>
    internal uint? TestClipMapHeader { get; set; }

    internal uint LevelClipMapHeader()
    {
        if (TestClipMapHeader is { } testHeader)
            return testHeader;
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x005726e0, "cm: no level zone is loaded");
        // The asset walk is per loaded zone, not per call.
        if (!ReferenceEquals(zone, clipMapZone_))
        {
            XAssetEntry[] clipMaps = [.. zone.OfType(XAssetType.ClipMapPvs), .. zone.OfType(XAssetType.ClipMap)];
            clipMapHeader_ = clipMaps[0].Header;
            clipMapZone_ = zone;
        }
        return clipMapHeader_;
    }
    LoadedZone? clipMapZone_;
    uint clipMapHeader_;

    // ===== t6mp 00886fc0 / 008874d0 (via 00597a90): CM_ClearWorld, then CM_LinkAllStaticModels =====
    // SV_SpawnServer (004a17fe) and G_InitGame call the pair. CM_ClearWorld (server 0065f730): cm_world zeroed, mins / maxs
    // the bounds of cmodel 0 (CM_ModelBounds 00677210), freeHead 2 with sectors 2..1022 chained through nextFree (1023
    // ends the list), the root sector (1) split on the longer of x / y (axis 1 when y is at least as long) at the middle.
    void CM_ClearWorld()
    {
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        uint cmodels = m.U32(clipMap + L.clipMap_t.cmodels);
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            mins[i] = m.F32(cmodels + L.cmodel_t.mins + (uint)(i * 4));
            maxs[i] = m.F32(cmodels + L.cmodel_t.maxs + (uint)(i * 4));
        }
        CM_ClearWorldSectors(mins, maxs);
        CM_LinkAllStaticModels();
    }

    /// <summary>The part of CM_ClearWorld that does not read the level: the sector tree for a world of these bounds.</summary>
    internal void CM_ClearWorldSectors(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        EnsureWorldSectorsMapped();
        mem.Clear(CmWorldAddress, (int)CmWorldSize);
        for (int i = 0; i < 3; ++i)
        {
            mem.F32(CmWorldAddress + CW_mins + (uint)(i * 4)) = mins[i];
            mem.F32(CmWorldAddress + CW_maxs + (uint)(i * 4)) = maxs[i];
        }
        CmFreeHead = 2;
        for (int k = 2; k < 1023; ++k)
            mem.U16(WSector(k) + WS_parent) = (ushort)(k + 1);
        mem.U16(WSector(1023) + WS_parent) = 0;
        float extentX = mem.F32(CmWorldAddress + CW_maxs) - mem.F32(CmWorldAddress + CW_mins);
        float extentY = mem.F32(CmWorldAddress + CW_maxs + 4) - mem.F32(CmWorldAddress + CW_mins + 4);
        ushort axis = (ushort)(extentY >= extentX ? 1 : 0);
        mem.U16(WSector(1) + WS_axis) = axis;
        mem.F32(WSector(1) + WS_dist) = (mem.F32(CmWorldAddress + CW_maxs + (uint)(axis * 4)) + mem.F32(CmWorldAddress + CW_mins + (uint)(axis * 4))) * 0.5f;
        mem.Clear(SvEntitiesAddress, 1024 * SE_size);                      // sv.svEntities (SV_SpawnServer zeroes sv)
    }

    // ===== t6mp 008874d0: CM_LinkAllStaticModels (server 0065ffc0) =====
    // Each static model with contents is walked down the tree by its absmin / absmax (x and y), its contents OR-ed into every
    // sector on the way, then added to the node it ends in and sorted into the children.
    void CM_LinkAllStaticModels()
    {
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        int count = (int)m.U32(clipMap + L.clipMap_t.numStaticModels);
        uint list = m.U32(clipMap + L.clipMap_t.staticModelList);
        staticModelNext_ = new ushort[count];
        for (int i = 0; i < count; ++i)
        {
            uint model = list + (uint)(i * L.cStaticModel_s.Size);
            uint contents = m.U32(model + L.cStaticModel_s.contents);
            if (contents == 0)
                continue;
            Span<float> lo = [mem.F32(CmWorldAddress + CW_mins), mem.F32(CmWorldAddress + CW_mins + 4)];
            Span<float> hi = [mem.F32(CmWorldAddress + CW_maxs), mem.F32(CmWorldAddress + CW_maxs + 4)];
            int node = 1;
            int last;
            for (; ; )
            {
                last = node;
                mem.U32(WSector(node) + WS_contentsStaticModels) |= contents;
                int axis = mem.U16(WSector(node) + WS_axis);
                float dist = mem.F32(WSector(node) + WS_dist);
                if (m.F32(model + (uint)(L.cStaticModel_s.absmin + axis * 4)) > dist)
                {
                    int child = mem.U16(WSector(node) + WS_child0);
                    lo[axis] = dist;
                    if (child == 0)
                        break;
                    node = child;
                    continue;
                }
                if (!(dist < m.F32(model + (uint)(L.cStaticModel_s.absmax + axis * 4))))
                    break;
                int child1 = mem.U16(WSector(node) + WS_child1);
                hi[axis] = dist;
                if (child1 == 0)
                    break;
                node = child1;
            }
            CM_AddStaticModelToNode(i, (ushort)last);
            CM_SortNode((ushort)last, lo, hi);
        }
    }

    // ===== t6mp ?: CM_AddStaticModelToNode (server 0065fa40) =====
    // The model (0-based index) joins the node's static model list, which stays ascending by model number.
    void CM_AddStaticModelToNode(int model, ushort node)
    {
        uint headAddr = WSector(node) + WS_staticModels;
        int cur = mem.U16(headAddr);
        int prev = -1;     // -1: the head, else the 0-based model whose Next is the link
        while (cur - 1 <= model && cur != 0)
        {
            prev = cur - 1;
            cur = staticModelNext_[prev];
        }
        staticModelNext_[model] = (ushort)cur;
        if (prev < 0)
            mem.U16(headAddr) = (ushort)(model + 1);
        else
            staticModelNext_[prev] = (ushort)(model + 1);
    }

    // ===== t6mp ?: CM_AllocWorldSector(mins, maxs) (server 0065f680) =====
    // A free sector split on the longer horizontal axis when its extent exceeds 512 (AI_THREAT_ALWAYS_GOOD_ENEMY_DIST) at the middle; 0 when none is free or the area is too small.
    ushort CM_AllocWorldSector(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        ushort free = CmFreeHead;
        if (free == 0)
            return 0;
        float ex = maxs[0] - mins[0], ey = maxs[1] - mins[1];
        bool y = ex <= ey;
        float extent = y ? ey : ex;
        if (!(AlwaysGoodEnemyDist < extent))
            return 0;
        CmFreeHead = mem.U16(WSector(free) + WS_parent);
        mem.U16(WSector(free) + WS_axis) = (ushort)(y ? 1 : 0);
        int a = y ? 1 : 0;
        mem.F32(WSector(free) + WS_dist) = (mins[a] + maxs[a]) * 0.5f;
        return free;
    }

    /// <summary>The smallest sector extent worth splitting (t6mp 00bcee64: the constant CM_AllocWorldSector compares against).</summary>
    const float AlwaysGoodEnemyDist = 512.0f;

    // ===== t6mp ?: CM_AddEntityToNode(ent, node) (server 0065f9e0) =====
    // The entity joins the node's entity list, which stays ascending by entity number.
    void CM_AddEntityToNode(int entNum, ushort node)
    {
        uint link = WSector(node) + WS_entities;           // the ushort that holds the next link
        int cur = mem.U16(link);
        while (cur != 0 && cur - 1 <= entNum)
        {
            link = SvEnt(cur - 1) + SE_next;
            cur = mem.U16(link);
        }
        mem.U16(SvEnt(entNum) + SE_worldSector) = node;
        mem.U16(SvEnt(entNum) + SE_next) = (ushort)cur;
        mem.U16(link) = (ushort)(entNum + 1);
    }

    // ===== t6mp 0056b9b0: CM_LinkEntity(ent, absmin, absmax, clipHandle) (server 0065fdf0) =====
    // `leafContents` is the clip handle's leaf contents (terrain | brush; for the temp box model the entity's own contents);
    // none unlinks. The entity descends from the root by its box on each sector's split plane, every sector on the path
    // taking leafContents | the entity's contents; it stays at the first node whose plane the box straddles (or the last
    // node). An entity already in that node with contents that add nothing keeps its place and only refreshes its link
    // bounds; else it is re-added and the node's lists sorted into the children.
    internal void CM_LinkEntity(int entNum, ReadOnlySpan<float> absmin, ReadOnlySpan<float> absmax, uint leafContents)
    {
        if (!worldSectorsMapped_)
        {
            PortOmitted(0x0056b9b0, "CM_LinkEntity before CM_ClearWorld", "the world sector tree is built by SV_SpawnServer: a host that bypasses it links nothing");
            return;
        }
        uint entContents = mem.U32(T6GameMemory.Ent(entNum) + GE.r_contents);
        if (leafContents == 0)
        {
            CM_UnlinkEntity(entNum);
            return;
        }
        uint se = SvEnt(entNum);
        for (; ; )
        {
            Span<float> lo = [mem.F32(CmWorldAddress + CW_mins), mem.F32(CmWorldAddress + CW_mins + 4)];
            Span<float> hi = [mem.F32(CmWorldAddress + CW_maxs), mem.F32(CmWorldAddress + CW_maxs + 4)];
            int node = 1;
            int last;
            bool settled = false;
            for (; ; )
            {
                last = node;
                mem.U32(WSector(node) + WS_contentsEntities) |= leafContents | entContents;
                int axis = mem.U16(WSector(node) + WS_axis);
                float dist = mem.F32(WSector(node) + WS_dist);
                if (dist < absmin[axis])
                {
                    int child = mem.U16(WSector(node) + WS_child0);
                    lo[axis] = dist;
                    if (child == 0)
                        break;
                    node = child;
                    continue;
                }
                if (dist < absmax[axis] || dist == absmax[axis])
                {
                    if (last == mem.U16(se + SE_worldSector) && (mem.U32(se + SE_linkcontents) & ~leafContents) == 0)
                        settled = true;
                    break;
                }
                int child1 = mem.U16(WSector(node) + WS_child1);
                hi[axis] = dist;
                if (child1 == 0)
                    break;
                node = child1;
            }
            if (settled)
            {
                mem.U32(se + SE_linkcontents) = leafContents;
                for (int i = 0; i < 3; ++i)
                {
                    mem.F32(se + SE_linkmin + (uint)(i * 4)) = absmin[i];
                    mem.F32(se + SE_linkmax + (uint)(i * 4)) = absmax[i];
                }
                return;
            }
            if (mem.U16(se + SE_worldSector) == 0)
            {
                CM_AddEntityToNode(entNum, (ushort)last);
            }
            else if (last == mem.U16(se + SE_worldSector) && (mem.U32(se + SE_linkcontents) & ~leafContents) == 0)
            {
                // already in this node (retail 0065ff76)
            }
            else
            {
                CM_UnlinkEntity(entNum);
                continue;
            }
            mem.U32(se + SE_linkcontents) = leafContents;
            for (int i = 0; i < 3; ++i)
            {
                mem.F32(se + SE_linkmin + (uint)(i * 4)) = absmin[i];
                mem.F32(se + SE_linkmax + (uint)(i * 4)) = absmax[i];
            }
            CM_SortNode((ushort)last, lo, hi);
            return;
        }
    }

    // ===== t6mp 006a5000: CM_UnlinkEntity(ent) (server 0065f840) =====
    // Out of its node's list; emptied leaf nodes (no entities, static models or children) return to the free list; the
    // entity contents of every ancestor are recomputed from its two children and its own list.
    internal void CM_UnlinkEntity(int entNum)
    {
        if (!worldSectorsMapped_)
            return;
        uint se = SvEnt(entNum);
        int node = mem.U16(se + SE_worldSector);
        if (node == 0)
            return;
        mem.U16(se + SE_worldSector) = 0;
        uint headAddr = WSector(node) + WS_entities;
        int head = mem.U16(headAddr);
        if (head - 1 == entNum)
        {
            mem.U16(headAddr) = mem.U16(se + SE_next);
        }
        else
        {
            int prev = head;
            while (mem.U16(SvEnt(prev - 1) + SE_next) - 1 != entNum)
                prev = mem.U16(SvEnt(prev - 1) + SE_next);
            mem.U16(SvEnt(prev - 1) + SE_next) = mem.U16(se + SE_next);
        }
        while (mem.U16(WSector(node) + WS_entities) == 0 && mem.U16(WSector(node) + WS_staticModels) == 0
               && mem.U16(WSector(node) + WS_child0) == 0 && mem.U16(WSector(node) + WS_child1) == 0)
        {
            int parent = mem.U16(WSector(node) + WS_parent);
            mem.U32(WSector(node) + WS_contentsEntities) = 0;
            if (parent == 0)
                break;
            mem.U16(WSector(node) + WS_parent) = CmFreeHead;
            CmFreeHead = (ushort)node;
            if (mem.U16(WSector(parent) + WS_child0) == CmFreeHead)
                mem.U16(WSector(parent) + WS_child0) = 0;
            else
                mem.U16(WSector(parent) + WS_child1) = 0;
            node = parent;
        }
        for (; ; )
        {
            uint contents = mem.U32(WSector(mem.U16(WSector(node) + WS_child1)) + WS_contentsEntities)
                            | mem.U32(WSector(mem.U16(WSector(node) + WS_child0)) + WS_contentsEntities);
            int e = mem.U16(WSector(node) + WS_entities);
            if (e != 0)
            {
                contents |= mem.U32(T6GameMemory.Ent(e - 1) + GE.r_contents) | mem.U32(SvEnt(e - 1) + SE_linkcontents);
                int next = mem.U16(SvEnt(e - 1) + SE_next);
                while (next != 0)
                {
                    contents |= mem.U32(T6GameMemory.Ent(next - 1) + GE.r_contents) | mem.U32(SvEnt(next - 1) + SE_linkcontents);
                    next = mem.U16(SvEnt(next - 1) + SE_next);
                }
            }
            mem.U32(WSector(node) + WS_contentsEntities) = contents;
            int up = mem.U16(WSector(node) + WS_parent);
            if (up == 0)
                break;
            node = up;
        }
    }

    // ===== t6mp 0088xxxx (server 0065faa0): CM_SortNode(node, mins, maxs) =====
    // Pushes the node's entities (then static models) down into its children: an entity whose link box lies entirely on
    // one side of the node's plane moves to that child (allocated when missing and big enough), the straddlers stay.
    void CM_SortNode(ushort node, ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        int axis = mem.U16(WSector(node) + WS_axis);
        float dist = mem.F32(WSector(node) + WS_dist);
        int cur = mem.U16(WSector(node) + WS_entities);
        int prev = 0;                                      // 1-based entity whose Next is the link, 0 = the node's head
        while (cur != 0)
        {
            int e = cur - 1;
            uint se = SvEnt(e);
            int target;
            if (mem.F32(se + SE_linkmin + (uint)(axis * 4)) <= dist)
            {
                float linkmax = mem.F32(se + SE_linkmax + (uint)(axis * 4));
                if (linkmax <= dist && dist != linkmax)
                {
                    // entirely on the low side: child 1
                    target = SortChild(node, 1, mins, maxs);
                }
                else
                    target = 0;
            }
            else
            {
                target = SortChild(node, 0, mins, maxs);
            }
            int next = mem.U16(se + SE_next);
            if (target == 0)
            {
                prev = cur;
            }
            else
            {
                CM_AddEntityToNode(e, (ushort)target);
                mem.U32(WSector(target) + WS_contentsEntities) |= mem.U32(T6GameMemory.Ent(e) + GE.r_contents) | mem.U32(se + SE_linkcontents);
                // NOTE: CM_AddEntityToNode rewrote se.next; unlink e from this node's list with the saved successor.
                if (prev == 0)
                    mem.U16(WSector(node) + WS_entities) = (ushort)next;
                else
                    mem.U16(SvEnt(prev - 1) + SE_next) = (ushort)next;
            }
            cur = next;
        }

        int mcur = mem.U16(WSector(node) + WS_staticModels);
        int mprev = 0;
        if (mcur == 0)
            return;
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        uint mlist = m.U32(clipMap + L.clipMap_t.staticModelList);
        while (mcur != 0)
        {
            int idx = mcur - 1;
            uint model = mlist + (uint)(idx * L.cStaticModel_s.Size);
            int target;
            if (m.F32(model + (uint)(L.cStaticModel_s.absmin + axis * 4)) <= dist)
            {
                float modelmax = m.F32(model + (uint)(L.cStaticModel_s.absmax + axis * 4));
                target = modelmax <= dist && dist != modelmax ? SortChild(node, 1, mins, maxs) : 0;
            }
            else
                target = SortChild(node, 0, mins, maxs);
            int next = staticModelNext_[idx];
            if (target == 0)
            {
                mprev = mcur;
            }
            else
            {
                CM_AddStaticModelToNode(idx, (ushort)target);
                mem.U32(WSector(target) + WS_contentsStaticModels) |= m.U32(model + L.cStaticModel_s.contents);
                if (mprev == 0)
                    mem.U16(WSector(node) + WS_staticModels) = (ushort)next;
                else
                    staticModelNext_[mprev - 1] = (ushort)next;
            }
            mcur = next;
        }
    }

    /// <summary>The child (0 or 1) of <paramref name="node"/>, allocated and bound to its half of the node's area when it is
    /// missing and big enough; 0 when it cannot exist.</summary>
    int SortChild(ushort node, int which, ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        uint childAddr = WSector(node) + (uint)(which == 0 ? WS_child0 : WS_child1);
        int child = mem.U16(childAddr);
        if (child != 0)
            return child;
        ushort fresh = CM_AllocWorldSector(mins, maxs);
        if (fresh == 0)
            return 0;
        mem.U16(childAddr) = fresh;
        mem.U16(WSector(fresh) + WS_parent) = node;
        return fresh;
    }

    // ===== t6mp 008875d0: CM_AreaEntities_r(node, parms) (server 006600d0) =====
    // The entities of the node (then of the children the box reaches) whose contents match the mask and whose absmin /
    // absmax overlap the box, in list order, up to maxcount (the overflow is "CM_AreaEntities: MAXCOUNT").
    void CM_AreaEntities_r(int node, ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, int contentMask, List<int> list, int maxcount)
    {
        if ((contentMask & mem.I32(WSector(node) + WS_contentsEntities)) == 0)
            return;
        for (; ; )
        {
            int e = mem.U16(WSector(node) + WS_entities);
            while (e != 0)
            {
                uint ent = T6GameMemory.Ent(e - 1);
                uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
                if ((contentMask & mem.I32(ent + GE.r_contents)) != 0
                    && mem.F32(absmin) <= maxs[0] && mins[0] <= mem.F32(absmax)
                    && mem.F32(absmin + 4) <= maxs[1] && mins[1] <= mem.F32(absmax + 4)
                    && mem.F32(absmin + 8) <= maxs[2] && mins[2] <= mem.F32(absmax + 8))
                {
                    if (list.Count == maxcount)
                    {
                        Com_Printf(10, "CM_AreaEntities: MAXCOUNT\n");
                        return;
                    }
                    list.Add(e - 1);
                }
                e = mem.U16(SvEnt(e - 1) + SE_next);
            }
            int axis = mem.U16(WSector(node) + WS_axis);
            float dist = mem.F32(WSector(node) + WS_dist);
            int next;
            if (maxs[axis] <= dist)
            {
                if (dist <= mins[axis])
                    return;
                next = mem.U16(WSector(node) + WS_child1);
            }
            else
            {
                next = mem.U16(WSector(node) + WS_child0);
                if (mins[axis] <= dist && dist != mins[axis])
                {
                    int low = mem.U16(WSector(node) + WS_child1);
                    CM_AreaEntities_r(next, mins, maxs, contentMask, list, maxcount);
                    next = low;
                }
            }
            node = next;
            if ((contentMask & mem.I32(WSector(node) + WS_contentsEntities)) == 0)
                return;
        }
    }

    // ===== t6mp 005ea190: SV_AreaEntities(mins, maxs, list, maxcount, contentmask) =====
    // The numbers of the linked entities in the box (CM_AreaEntities_r from the root).
    internal List<int> SV_AreaEntities(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, int contentMask, int maxcount = 0x400)
    {
        if (!worldSectorsMapped_)
            throw Trap(0x008875d0, "SV_AreaEntities before CM_ClearWorld: the world sector tree is not built");
        var list = new List<int>();
        CM_AreaEntities_r(1, mins, maxs, contentMask, list, maxcount);
        return list;
    }

    /// <summary>SV_AreaEntities into the caller's list (cleared first): the per-frame callers keep one list.</summary>
    internal void SV_AreaEntities(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs, int contentMask, List<int> list, int maxcount = 0x400)
    {
        if (!worldSectorsMapped_)
            throw Trap(0x008875d0, "SV_AreaEntities before CM_ClearWorld: the world sector tree is not built");
        list.Clear();
        CM_AreaEntities_r(1, mins, maxs, contentMask, list, maxcount);
    }

    // ===== t6mp 0060c480: SV_ClipHandleForEntity(ent) (server 0069e330) =====
    // A brush model entity: its model index. Else the entity's server DObj (Com_GetServerDObj 00459e30) selects its FIRST model
    // (DObjGetModel 004e0190) when that model has physics collision maps (XModel.numCollmaps 0048eb30): the handle is 0x4000 and the
    // model's collmaps[0] (006d7970) is stashed for the traces (0060c4c8 -> 00605220 stores it in the thread info's cell). A DObj
    // whose first model has none falls through, like an entity without a DObj, to the temp box model of the entity's mins / maxs /
    // contents (CM_TempBoxModel, handle 0x3fff: GCmBoxTest.cs). The DObj hitboxes of locational traces (svFlags 2 / 4) are a different
    // route (0046ff70 -> 004432d0 / 00499ce0, SV_TraceCapsuleEntities) and never come through here.
    uint SV_ClipHandleForEntity(uint ent)
    {
        if (mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) != 0)
            return (uint)mem.I16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.index));       // 0060c48e movsx: sign-extended
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));                    // 0060c49b 00459e30
        if (dobj is { Models.Length: > 0 } && dobj.Models[0] != 0)                             // 0060c4aa 004e0190 (model 0)
        {
            XMemory z = Database.Memory;
            uint model = dobj.Models[0];
            if (z.U8(model + (uint)L.XModel.numCollmaps) != 0)                                 // 0060c4b9 0048eb30
            {
                tempPhysCollmap_ = z.U32(z.U32(model + (uint)L.XModel.collmaps));              // 0060c4c8 006d7970 (model, 0) -> 00605220
                return PhysCollmapModelHandle;                                                 // 00605233 mov eax, 0x4000
            }
        }
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
        {
            mins[(int)i] = mem.F32(ent + GE.r_mins + i * 4);
            maxs[(int)i] = mem.F32(ent + GE.r_maxs + i * 4);
        }
        return CM_TempBoxModel(mins, maxs, mem.U32(ent + GE.r_contents));                      // 0060c4f0 00502710
    }

    /// <summary>The leaf contents of a clip handle: CM_ClipHandleToModel (00443690) maps a handle at or past the clip map's model count
    /// (the temp box 0x3fff and the physics collision map 0x4000) to the thread's box model, whose contents is the entity's own;
    /// a cmodel's is its terrain | brush contents.</summary>
    uint ClipHandleContents(uint handle, uint ent)
    {
        XMemory m = Database.Memory;
        uint clipMap = LevelClipMapHeader();
        uint numSubModels = m.U32(clipMap + L.clipMap_t.numSubModels);
        if (handle >= numSubModels)
            return mem.U32(ent + GE.r_contents);
        uint cm = m.U32(clipMap + L.clipMap_t.cmodels) + handle * (uint)L.cmodel_t.Size;
        return m.U32(cm + L.cmodel_t.leaf + L.cLeaf_s.terrainContents) | m.U32(cm + L.cmodel_t.leaf + L.cLeaf_s.brushContents);
    }

    // ===== t6mp 006a52xx: SV_UnlinkEntity(ent) (server 0069e3c0) =====
    void SV_UnlinkEntity(uint ent)
    {
        int number = mem.I32(ent + GE.s_number);
        if (number is < 0 or >= 0x400)
            throw Com_Error(1, $"SV_SvEntityForGentity: bad gEnt {number}");
        mem.U8(ent + GE.r_linked) = 0;
        if (worldSectorsMapped_)
            CM_UnlinkEntity(number);
    }
}
