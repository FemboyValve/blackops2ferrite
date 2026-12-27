using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The cgame entity collision world (cgEntCollWorld / cgEntCollNodes, per local client): the binary space partition of the
// linked centities that CG_AreaEntities walks (gjk_query_cents, the client trigger touch, the client traces). Transcribed
// from the recovered edition (Game/Client/src/CGame/cg_colltree.cpp and cg_world.cpp):
//
//   CG_ClearEntityCollWorld  0041e7f0   CG_AllocEntityCollSector  0041e950   CG_AddEntityToCollSector  0041e8d0
//   CG_SortEntityCollSector  0041ea00   CG_LinkEntityColl         0041ec90   CG_UnlinkEntityColl       0041eb40
//   CG_AreaEntities_r        004c8590 (recovered; t6zm 004b3460)
//
// Layout (retail): CgEntCollWorld 0x401c bytes = mins / maxs (xyz), ushort freeHead at +0x18, sectors[1024] (0x10 each) at
// +0x1c: float dist +0, ushort axis +4, ushort parent / nextFree +6, ushort child[2] +8, ushort entListHead +0xc.
// cgEntCollNodes = 1792 nodes (0xc400 bytes, 0x1c each): ushort sector, ushort nextEntInSector, linkMins, linkMaxs.
// Entity numbers are 0-based; the lists store number + 1 (0 ends a list). Unlike the server's cm_world the cgame tree
// carries no per-sector contents and no static models: the contents test is CG_EntityInArea's, per candidate.
//
// child[0] holds the entities whose link minimum lies above the sector's plane, child[1] those whose maximum lies below
// it; an entity that straddles the plane stays in the sector. Sectors are split only on x / y (axis 0 / 1).
//
// This type is the structure only. The rules for when a centity is linked (CG_AddPacketEntity's tail, CG_LinkEntity,
// CG_UnlinkEntity) and the CG_EntityInArea test live with the centities (T6ClientEntCollLink.cs).
// ============================================================================

/// <summary>CG_EntityInArea's seat in CG_AreaEntities_r: whether the linked entity <paramref name="entity"/> is in the
/// query box under the query's content mask (the cgame decides from the centity, which this tree does not hold).</summary>
internal interface IT6ClientEntityAreaTest
{
    bool InArea(int entity);
}

internal sealed class T6ClientEntCollWorld
{
    internal const int SectorCount = 1024;
    internal const int NodeCount = 1792;
    /// <summary>The smallest sector extent worth splitting: AI_THREAT_ALWAYS_GOOD_ENEMY_DIST, the constant retail's
    /// CG_AllocEntityCollSector compares against (the server's CM_AllocWorldSector, server 0065f680, reads the same 512.0).</summary>
    const float MinSplitExtent = 512.0f;

    struct Sector
    {
        internal float Dist;
        internal ushort Axis, Parent, Child0, Child1, Head;
    }

    struct Node
    {
        internal ushort Sector, Next;
        internal Vector3 LinkMins, LinkMaxs;
    }

    readonly Sector[] sectors = new Sector[SectorCount];
    readonly Node[] nodes = new Node[NodeCount];
    Vector3 mins, maxs;
    ushort freeHead;

    /// <summary>The world was cleared for a level (CG_SetInitialSnapshot): until then nothing can be linked.</summary>
    internal bool Initialized { get; private set; }

    static float At(Vector3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };
    static float At(ReadOnlySpan<float> v, int axis) => v[axis];

    // ===== 0041e7f0: CG_ClearEntityCollWorld(localClientNum) =====
    // Both tables zeroed, the world bounds those of cmodel 0, freeHead 2 with sectors 2..1022 chained through nextFree (1023
    // ends the chain), the root (1) split on the longer of x / y (axis 1 when y is at least as long) through the middle.
    internal void Clear(Vector3 worldMins, Vector3 worldMaxs)
    {
        Array.Clear(sectors);
        Array.Clear(nodes);
        mins = worldMins;
        maxs = worldMaxs;
        freeHead = 2;
        for (int k = 2; k < SectorCount - 1; ++k) sectors[k].Parent = (ushort)(k + 1);
        ushort axis = (ushort)(maxs.X - mins.X <= maxs.Y - mins.Y ? 1 : 0);
        sectors[1].Axis = axis;
        sectors[1].Dist = (At(maxs, axis) + At(mins, axis)) * 0.5f;
        Initialized = true;
    }

    /// <summary>Back to the state before the first CG_ClearEntityCollWorld (CG_Init's zeroed globals).</summary>
    internal void Reset()
    {
        Array.Clear(sectors);
        Array.Clear(nodes);
        mins = maxs = default;
        freeHead = 0;
        Initialized = false;
    }

    /// <summary>cgEntCollNodes[entity].sector != 0.</summary>
    internal bool IsLinked(int entity) => nodes[Slot(entity)].Sector != 0;

    internal int LinkedCount
    {
        get
        {
            int count = 0;
            foreach (ref readonly Node node in nodes.AsSpan()) if (node.Sector != 0) ++count;
            return count;
        }
    }

    /// <summary>The sector the entity is linked into (0: none), for the oracle tests.</summary>
    internal int SectorOf(int entity) => nodes[Slot(entity)].Sector;

    /// <summary>The link bounds the entity was last linked with (cgEntCollNodes[entity].linkMins / linkMaxs).</summary>
    internal (Vector3 Mins, Vector3 Maxs) LinkBounds(int entity) => (nodes[Slot(entity)].LinkMins, nodes[Slot(entity)].LinkMaxs);

    static int Slot(int entity) => (uint)entity < NodeCount ? entity :
        throw new GscTrapException(0x0041ec90, $"cgEntCollNodes: entity {entity} is outside the {NodeCount} collision nodes");

    // ===== 0041e950: CG_AllocEntityCollSector(localClientNum, mins, maxs) =====
    // A free sector split on the longer of x / y when that extent exceeds 512, through the middle of the area; 0 when none is
    // free or the area is too small.
    ushort AllocSector(float minX, float minY, float maxX, float maxY)
    {
        ushort free = freeHead;
        if (free == 0) return 0;
        float extentX = maxX - minX, extentY = maxY - minY;
        bool y = extentX <= extentY;
        if (!(MinSplitExtent < (y ? extentY : extentX))) return 0;
        freeHead = sectors[free].Parent;
        sectors[free].Axis = (ushort)(y ? 1 : 0);
        sectors[free].Dist = y ? (minY + maxY) * 0.5f : (minX + maxX) * 0.5f;
        return free;
    }

    // ===== 0041e8d0: CG_AddEntityToCollSector(localClientNum, entIndex, sectorIndex) =====
    // The entity joins the sector's list, which stays ascending by entity number.
    void AddToSector(int entity, ushort sector)
    {
        // The link being walked: the sector's head, then each visited node's nextEntInSector.
        ref ushort link = ref sectors[sector].Head;
        while (link != 0 && (uint)(link - 1) <= (uint)entity)
            link = ref nodes[link - 1].Next;
        nodes[entity].Sector = sector;
        nodes[entity].Next = link;
        link = (ushort)(entity + 1);
    }

    // ===== 0041ea00: CG_SortEntityCollSector(localClientNum, sectorIndex, mins, maxs) =====
    // Pushes the sector's entities down into its children: an entity whose link minimum lies above the plane moves to child 0,
    // one whose link maximum lies below it to child 1 (each allocated when missing and big enough, over the same area the
    // caller descended to), the straddlers stay.
    void SortSector(ushort sector, float minX, float minY, float maxX, float maxY)
    {
        int axis = sectors[sector].Axis;
        float dist = sectors[sector].Dist;
        int cur = sectors[sector].Head;
        int previous = -1;                                          // the entity (0-based) whose Next is the link; -1: the head
        while (cur != 0)
        {
            int entity = cur - 1;
            ushort target = 0;
            bool high = !(At(nodes[entity].LinkMins, axis) <= dist);       // comiss / jbe: an unordered lane is "above"
            if (high)
            {
                target = sectors[sector].Child0;
                if (target == 0)
                {
                    target = AllocSector(minX, minY, maxX, maxY);
                    if (target != 0)
                    {
                        sectors[sector].Child0 = target;
                        sectors[target].Parent = sector;
                    }
                }
            }
            else if (At(nodes[entity].LinkMaxs, axis) < dist)
            {
                target = sectors[sector].Child1;
                if (target == 0)
                {
                    target = AllocSector(minX, minY, maxX, maxY);
                    if (target != 0)
                    {
                        sectors[sector].Child1 = target;
                        sectors[target].Parent = sector;
                    }
                }
            }
            ushort next = nodes[entity].Next;
            if (target == 0)
            {
                previous = entity;                                  // stays: LAB_0041eb18
            }
            else
            {
                AddToSector(entity, target);                        // rewrites nodes[entity].Next, saved above
                if (previous < 0) sectors[sector].Head = next;
                else nodes[previous].Next = next;
            }
            cur = next;
        }
    }

    // ===== 0041ec90: CG_LinkEntityColl(localClientNum, entIndex, absmin, absmax) =====
    // The entity descends from the root by its box on each sector's plane to the first sector it straddles (or whose child on
    // its side is missing). Already in that sector it only refreshes its link bounds (and re-sorts only when the descent
    // ended on a missing child); else it leaves its old sector and joins the new one, whose list is sorted into the children.
    internal void Link(int entity, ReadOnlySpan<float> absMins, ReadOnlySpan<float> absMaxs)
    {
        if (!Initialized)
            throw new GscTrapException(0x0041ec90, "CG_LinkEntityColl before CG_ClearEntityCollWorld");
        int self = Slot(entity);
        for (; ; )
        {
            float loX = mins.X, loY = mins.Y, hiX = maxs.X, hiY = maxs.Y;
            int index = 1;
            ushort sector;
            bool straddles = false;
            for (; ; )
            {
                sector = (ushort)index;
                int axis = sectors[sector].Axis;
                float dist = sectors[sector].Dist;
                if (!(At(absMins, axis) <= dist))                   // above the plane: child 0
                {
                    if (axis == 0) loX = dist; else loY = dist;
                    index = sectors[sector].Child0;
                    if (index == 0) break;
                    continue;
                }
                if (dist <= At(absMaxs, axis))                      // straddles: this sector
                {
                    straddles = true;
                    break;
                }
                if (axis == 0) hiX = dist; else hiY = dist;         // below the plane: child 1
                index = sectors[sector].Child1;
                if (index == 0) break;
            }
            if (straddles && sector == nodes[self].Sector)
            {
                SetLinkBounds(self, absMins, absMaxs);
                return;
            }
            if (nodes[self].Sector == 0)
            {
                AddToSector(self, sector);
                SetLinkBounds(self, absMins, absMaxs);
                SortSector(sector, loX, loY, hiX, hiY);
                return;
            }
            if (sector == nodes[self].Sector)
            {
                SetLinkBounds(self, absMins, absMaxs);
                SortSector(sector, loX, loY, hiX, hiY);
                return;
            }
            Unlink(self);
        }
    }

    void SetLinkBounds(int entity, ReadOnlySpan<float> absMins, ReadOnlySpan<float> absMaxs)
    {
        nodes[entity].LinkMins = new(absMins[0], absMins[1], absMins[2]);
        nodes[entity].LinkMaxs = new(absMaxs[0], absMaxs[1], absMaxs[2]);
    }

    // ===== 0041eb40: CG_UnlinkEntityColl(localClientNum, entIndex) =====
    // Out of its sector's list; a sector left with no entities and no children returns to the free list (the walk continues
    // up while the parent empties too).
    internal void Unlink(int entity)
    {
        if (!Initialized) return;
        int self = Slot(entity);
        ushort sector = nodes[self].Sector;
        if (sector == 0) return;
        nodes[self].Sector = 0;
        if (sectors[sector].Head - 1 == entity)
        {
            sectors[sector].Head = nodes[self].Next;
        }
        else
        {
            int previous = sectors[sector].Head - 1;
            for (int walker = nodes[previous].Next - 1; walker != entity; walker = nodes[walker].Next - 1)
                previous = walker;
            nodes[previous].Next = nodes[self].Next;
        }
        ushort head = sectors[sector].Head;
        ushort node = sector;
        // while (head == 0 && child0 == 0 && child1 == 0 && parent != 0): return the sector to the free list and clear the
        // parent's link to it; then continue with the parent.
        while (head == 0 && sectors[node].Child0 == 0 && sectors[node].Child1 == 0)
        {
            ushort parent = sectors[node].Parent;
            if (parent == 0) break;
            sectors[node].Parent = freeHead;
            freeHead = node;
            if (sectors[parent].Child0 == node) sectors[parent].Child0 = 0;
            else sectors[parent].Child1 = 0;
            head = sectors[parent].Head;
            node = parent;
        }
    }

    // ===== recovered 004c8590: CG_AreaEntities_r(node, CEntityAreaParms) =====
    // The sector's linked entities in list order, then the children the box reaches: child 0 (above the plane) before child
    // 1 when the box straddles it. An entity is listed when CG_EntityInArea (the test) accepts it; the list stops at
    // maxCount. Returns false when the list filled.
    internal bool AreaEntities<T>(Vector3 boxMins, Vector3 boxMaxs, ref T test, List<int> list, int maxCount)
        where T : struct, IT6ClientEntityAreaTest
    {
        if (!Initialized) return true;
        return Area(1, boxMins, boxMaxs, ref test, list, maxCount);
    }

    bool Area<T>(ushort node, Vector3 boxMins, Vector3 boxMaxs, ref T test, List<int> list, int maxCount)
        where T : struct, IT6ClientEntityAreaTest
    {
        while (node != 0)
        {
            for (ushort link = sectors[node].Head; link != 0; link = nodes[link - 1].Next)
            {
                int entity = link - 1;
                if (!test.InArea(entity)) continue;
                if (list.Count == maxCount) return false;
                list.Add(entity);
            }
            int axis = sectors[node].Axis;
            float dist = sectors[node].Dist;
            if (At(boxMaxs, axis) <= dist)
            {
                if (dist <= At(boxMins, axis)) return true;
                node = sectors[node].Child1;
            }
            else if (dist <= At(boxMins, axis))
            {
                node = sectors[node].Child0;
            }
            else
            {
                ushort low = sectors[node].Child1;
                if (!Area(sectors[node].Child0, boxMins, boxMaxs, ref test, list, maxCount)) return false;
                node = low;
            }
        }
        return true;
    }
}
