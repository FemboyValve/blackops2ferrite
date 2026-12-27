using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// pathnode.cpp: parented pathnodes for moving script movers and vehicles (enable_moving_paths).
// Retail addresses:
//   - t6mp 006e4e10 / server 007b4d20: get_pathnode_parent
//   - server 007b4ca0: setup_pathnode_parent
//   - server 007b42d0: parented_pathnode_list_add
//   - server 007b4530: parented_pathnode_list_delete
//   - t6mp 0051c120 / server 007b4340: parented_pathnode_list_update
//   - server 007b4590: parented_pathnode_lists_reset_position
//   - t6mp 00577590 / server 007b46b0: parented_pathnode_lists_construct
//   - server 007b5130: node_droptofloor
//   - t6mp 004a3b50 / server 007b58c0: G_DropPathnodesToFloor
//   - t6mp 0040d340 / 006a06e0: pathnode parent map & parented list map teardown
// ============================================================================

/// <summary>pathnode_parent_t (0x18 bytes): parent-local origin, owning entity number (0x3fe = world), node pointer, and intrusive list link.</summary>
internal sealed class PathnodeParent
{
    public float OriginLocX;
    public float OriginLocY;
    public float OriginLocZ;
    public int EntNum;
    public uint Node;
    public PathnodeParent? Next;
}

internal sealed partial class T6ServerGame
{
    const int PathnodeWorldEntNum = 0x3fe;

    /// <summary>node_parent_world (server 00ea2df4): the default world parent returned by get_pathnode_parent.</summary>
    static readonly PathnodeParent s_worldPathnodeParent = new() { EntNum = PathnodeWorldEntNum };

    /// <summary>g_pathnode_parent_map: pathnode_t address -> PathnodeParent.</summary>
    readonly Dictionary<uint, PathnodeParent> pathnodeParentMap_ = new();

    /// <summary>g_parented_pathnode_list_map: parent entnum -> head of singly-linked PathnodeParent list.</summary>
    readonly Dictionary<int, PathnodeParent> parentedPathnodeListMap_ = new();

    static void WriteNodeFloat(XMemory zone, uint address, float value) =>
        BitConverter.TryWriteBytes(zone.Span(address, 4), value);

    // ===== t6mp 0040d340 / 006a06e0 (g_main_mp.cpp:3024..3052): clear parented pathnode maps =====
    internal void Path_ClearParentedNodes()
    {
        parentedPathnodeListMap_.Clear();
        pathnodeParentMap_.Clear();
    }

    // ===== server 007b4ca0: setup_pathnode_parent(node, entnum, origin_loc) =====
    internal void Path_SetupNodeParent(uint node, int entNum, float locX, float locY, float locZ)
    {
        pathnodeParentMap_[node] = new PathnodeParent
        {
            OriginLocX = locX,
            OriginLocY = locY,
            OriginLocZ = locZ,
            EntNum = entNum,
            Node = node,
            Next = null,
        };
    }

    // ===== t6mp 006e4e10 (server 007b4d20): get_pathnode_parent(node) =====
    // Returns node_parent_world (entnum 0x3fe) unless the node has spawnflags 0x100 and is present in g_pathnode_parent_map.
    internal PathnodeParent GetPathnodeParent(uint node)
    {
        if ((Database.Memory.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x100u) != 0 &&
            pathnodeParentMap_.TryGetValue(node, out PathnodeParent? parent))
            return parent;
        return s_worldPathnodeParent;
    }

    // ===== server 007b42d0: parented_pathnode_list_add(node_parent) =====
    internal void ParentedPathnodeListAdd(PathnodeParent nodeParent)
    {
        int entNum = nodeParent.EntNum;
        parentedPathnodeListMap_.TryGetValue(entNum, out PathnodeParent? head);
        nodeParent.Next = head;
        parentedPathnodeListMap_[entNum] = nodeParent;
    }

    // ===== server 007b4530: parented_pathnode_list_delete(ent) =====
    internal void ParentedPathnodeListDelete(uint ent)
    {
        if (DvarInt("enable_moving_paths") != 1)
            return;
        parentedPathnodeListMap_.Remove(T6GameMemory.EntNum(ent));
    }

    // ===== t6mp 0051c120 (server 007b4340): parented_pathnode_list_update(gent, mat, delta_angles) =====
    // Transforms every pathnode parented to `gent` into world space using `axis` (AnglesToAxis rows) and `origin`,
    // rotates its yaw by deltaAngles[1], and updates node->constant.vOrigin, fAngle, and forward in zone memory.
    internal void ParentedPathnodeListUpdate(uint gent, ReadOnlySpan<float> axis, ReadOnlySpan<float> origin, ReadOnlySpan<float> deltaAngles)
    {
        if (DvarInt("enable_moving_paths") != 1)
            return;
        int entNum = T6GameMemory.EntNum(gent);
        if (!parentedPathnodeListMap_.TryGetValue(entNum, out PathnodeParent? nodeParent))
            return;
        XMemory zone = Database.Memory;
        float inv360 = BitConverter.UInt32BitsToSingle(0x3b360b61);
        for (PathnodeParent? cur = nodeParent; cur != null; cur = cur.Next)
        {
            uint node = cur.Node;
            float lx = cur.OriginLocX, ly = cur.OriginLocY, lz = cur.OriginLocZ;
            uint vOrigin = node + (uint)L.pathnode_constant_t.vOrigin;
            WriteNodeFloat(zone, vOrigin, origin[0] + axis[0] * lx + axis[3] * ly + axis[6] * lz);
            WriteNodeFloat(zone, vOrigin + 4, origin[1] + axis[1] * lx + axis[4] * ly + axis[7] * lz);
            WriteNodeFloat(zone, vOrigin + 8, origin[2] + axis[2] * lx + axis[5] * ly + axis[8] * lz);

            float turns = (zone.F32(node + (uint)L.pathnode_constant_t.fAngle) + deltaAngles[1]) * inv360;
            float angle = (turns - MathF.Floor(turns + 0.5f)) * 360.0f;
            WriteNodeFloat(zone, node + (uint)L.pathnode_constant_t.fAngle, angle);
            GscBuiltinsCommon.X87SinCos(angle * GscBuiltinsCommon.DEG2RAD, out float sin, out float cos);
            uint fwd = node + (uint)L.pathnode_constant_t.forward;
            WriteNodeFloat(zone, fwd, cos);
            WriteNodeFloat(zone, fwd + 4, sin);
        }
    }

    /// <summary>Convenience overload computing axis and origin from <paramref name="gent"/>'s current transform.</summary>
    internal void ParentedPathnodeListUpdate(uint gent, ReadOnlySpan<float> deltaAngles)
    {
        if (DvarInt("enable_moving_paths") != 1)
            return;
        Span<float> angles = [mem.F32(gent + GE.r_currentAngles), mem.F32(gent + GE.r_currentAngles + 4), mem.F32(gent + GE.r_currentAngles + 8)];
        Span<float> origin = [mem.F32(gent + GE.r_currentOrigin), mem.F32(gent + GE.r_currentOrigin + 4), mem.F32(gent + GE.r_currentOrigin + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        ParentedPathnodeListUpdate(gent, axis, origin, deltaAngles);
    }

    // ===== server 007b4590: parented_pathnode_lists_reset_position =====
    internal void ParentedPathnodeListsResetPosition()
    {
        Span<float> zeroDelta = [0.0f, 0.0f, 0.0f];
        Span<float> angles = stackalloc float[3];
        Span<float> origin = stackalloc float[3];
        Span<float> axis = stackalloc float[9];
        foreach (KeyValuePair<int, PathnodeParent> entry in parentedPathnodeListMap_)
        {
            int entNum = entry.Value.EntNum;
            if ((uint)entNum >= T6GameMemory.MAX_GENTITIES)
                continue;
            uint gent = T6GameMemory.Ent(entNum);
            angles[0] = mem.F32(gent + GE.r_currentAngles);
            angles[1] = mem.F32(gent + GE.r_currentAngles + 4);
            angles[2] = mem.F32(gent + GE.r_currentAngles + 8);
            origin[0] = mem.F32(gent + GE.r_currentOrigin);
            origin[1] = mem.F32(gent + GE.r_currentOrigin + 4);
            origin[2] = mem.F32(gent + GE.r_currentOrigin + 8);
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
            ParentedPathnodeListUpdate(gent, axis, origin, zeroDelta);
        }
    }

    // ===== t6mp 00577590 (server 007b46b0): parented_pathnode_lists_construct =====
    internal void ParentedPathnodeListsConstruct()
    {
        if (DvarInt("enable_moving_paths") != 1)
            return;
        parentedPathnodeListMap_.Clear();
        uint nodes = PathNodes;
        int count = PathStaticNodeCount;
        for (int i = 0; i < count; ++i)
        {
            PathnodeParent parent = GetPathnodeParent(PathNodeAt(nodes, i));
            if (parent.EntNum != PathnodeWorldEntNum)
                ParentedPathnodeListAdd(parent);
        }
        ParentedPathnodeListsResetPosition();
    }

    /// <summary>Computes the world-space origin of <paramref name="node"/>, transforming through its parent entity if parented.</summary>
    internal void Path_GetNodeWorldOrigin(uint node, Span<float> outOrigin)
    {
        XMemory zone = Database.Memory;
        if (DvarInt("enable_moving_paths") == 1 &&
            (zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x100u) != 0)
        {
            PathnodeParent parent = GetPathnodeParent(node);
            if (parent.EntNum != PathnodeWorldEntNum && (uint)parent.EntNum < T6GameMemory.MAX_GENTITIES)
            {
                uint gent = T6GameMemory.Ent(parent.EntNum);
                if (mem.U8(gent + GE.r_inuse) != 0)
                {
                    Span<float> angles = [mem.F32(gent + GE.r_currentAngles), mem.F32(gent + GE.r_currentAngles + 4), mem.F32(gent + GE.r_currentAngles + 8)];
                    Span<float> axis = stackalloc float[9];
                    GscBuiltinsCommon.AnglesToAxis(angles, axis);
                    float lx = parent.OriginLocX, ly = parent.OriginLocY, lz = parent.OriginLocZ;
                    outOrigin[0] = mem.F32(gent + GE.r_currentOrigin) + axis[0] * lx + axis[3] * ly + axis[6] * lz;
                    outOrigin[1] = mem.F32(gent + GE.r_currentOrigin + 4) + axis[1] * lx + axis[4] * ly + axis[7] * lz;
                    outOrigin[2] = mem.F32(gent + GE.r_currentOrigin + 8) + axis[2] * lx + axis[5] * ly + axis[8] * lz;
                    return;
                }
            }
        }
        uint o = node + (uint)L.pathnode_constant_t.vOrigin;
        outOrigin[0] = zone.F32(o);
        outOrigin[1] = zone.F32(o + 4);
        outOrigin[2] = zone.F32(o + 8);
    }

    // ===== server 007b5130: node_droptofloor(node, updateExistingParent) =====
    internal void Path_NodeDropToFloor(uint node, bool updateExistingParent)
    {
        XMemory zone = Database.Memory;
        bool movingPaths = DvarInt("enable_moving_paths") == 1;
        uint spawnflags = zone.U32(node + (uint)L.pathnode_constant_t.spawnflags);
        uint vOrigin = node + (uint)L.pathnode_constant_t.vOrigin;

        if (movingPaths && (spawnflags & 0x100u) != 0)
        {
            PathnodeParent existing = GetPathnodeParent(node);
            if (existing.EntNum != PathnodeWorldEntNum && (uint)existing.EntNum < T6GameMemory.MAX_GENTITIES)
            {
                uint gent = T6GameMemory.Ent(existing.EntNum);
                Span<float> angles = [mem.F32(gent + GE.r_currentAngles), mem.F32(gent + GE.r_currentAngles + 4), mem.F32(gent + GE.r_currentAngles + 8)];
                Span<float> axis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis(angles, axis);
                float lx = existing.OriginLocX, ly = existing.OriginLocY, lz = existing.OriginLocZ;
                WriteNodeFloat(zone, vOrigin, mem.F32(gent + GE.r_currentOrigin) + axis[0] * lx + axis[3] * ly + axis[6] * lz);
                WriteNodeFloat(zone, vOrigin + 4, mem.F32(gent + GE.r_currentOrigin + 4) + axis[1] * lx + axis[4] * ly + axis[7] * lz);
                WriteNodeFloat(zone, vOrigin + 8, mem.F32(gent + GE.r_currentOrigin + 8) + axis[2] * lx + axis[5] * ly + axis[8] * lz);
            }
        }

        float origX = zone.F32(vOrigin), origY = zone.F32(vOrigin + 4), origZ = zone.F32(vOrigin + 8);
        var start = new Vector3(origX, origY, origZ + 1.0f);
        var end = new Vector3(origX, origY, origZ - 256.0f);
        T6Trace trace = GTraceWorld.HandlerTrace(start, new Vector3(-15.0f, -15.0f, 0.0f), new Vector3(15.0f, 15.0f, 30.0f), end, EntityNone, 0x820011u);
        int type = zone.I32(node + (uint)L.pathnode_constant_t.type);
        string typeName = (uint)type < (uint)NodeTypeNames.Length ? NodeTypeNames[type] : "BAD NODE";

        if (trace.StartSolid || trace.AllSolid)
        {
            Com_Printf(1, $"ERROR: Pathnode ({typeName}) at ({origX:g} {origY:g} {origZ:g}) is in solid\n");
            zone.W32(node + (uint)L.pathnode_constant_t.type, 0);
            return;
        }
        if (trace.Fraction == 1.0f)
        {
            Com_Printf(1, $"ERROR: Pathnode ({typeName}) at ({origX:g} {origY:g} {origZ:g}) is floating\n");
            zone.W32(node + (uint)L.pathnode_constant_t.type, 0);
            return;
        }

        int hitType = trace.HitType;
        int hitId = trace.HitId;
        var hitPos = new Vector3(origX, origY, (end.Z - start.Z) * trace.Fraction + start.Z);
        T6Trace stuck = GTraceWorld.HandlerTrace(hitPos, new Vector3(-15.0f, -15.0f, 0.0f), new Vector3(15.0f, 15.0f, 48.0f), hitPos, EntityNone, 0x820011u);
        if (stuck.StartSolid || stuck.AllSolid)
        {
            Com_Printf(1, $"ERROR: Pathnode ({typeName}) at ({origX:g} {origY:g} {origZ:g}) is in solid\n");
            zone.W32(node + (uint)L.pathnode_constant_t.type, 0);
            return;
        }

        spawnflags = zone.U32(node + (uint)L.pathnode_constant_t.spawnflags);
        if (!movingPaths || (spawnflags & 0x100u) == 0)
        {
            WriteNodeFloat(zone, vOrigin, hitPos.X);
            WriteNodeFloat(zone, vOrigin + 4, hitPos.Y);
            WriteNodeFloat(zone, vOrigin + 8, hitPos.Z);
            return;
        }

        ushort targetHandle = zone.U16(node + (uint)L.pathnode_constant_t.target);
        if (type == 0x11)                                                                       // NODE_NEGOTIATION_BEGIN
        {
            uint nodes = PathNodes;
            int nodeCount = PathStaticNodeCount;
            for (int i = 0; i < nodeCount; ++i)
            {
                uint candidate = PathNodeAt(nodes, i);
                if (zone.I32(candidate + (uint)L.pathnode_constant_t.type) == 0x12 &&            // NODE_NEGOTIATION_END
                    (zone.U32(candidate + (uint)L.pathnode_constant_t.spawnflags) & 0x100u) != 0 &&
                    zone.U16(candidate + (uint)L.pathnode_constant_t.targetname) == targetHandle)
                {
                    targetHandle = zone.U16(candidate + (uint)L.pathnode_constant_t.target);
                    break;
                }
            }
        }

        string? targetText = targetHandle == 0 ? null : Database.ScriptString(targetHandle);
        if (targetText != null)
        {
            int entNum = -1;
            if (hitType == T6TraceHitType.Entity && (uint)hitId < PathnodeWorldEntNum)
            {
                string? hitTargetname = ScriptStringText(mem.U16(T6GameMemory.Ent(hitId) + GE.targetname));
                if (string.Equals(hitTargetname, targetText, StringComparison.Ordinal))
                {
                    WriteNodeFloat(zone, vOrigin, hitPos.X);
                    WriteNodeFloat(zone, vOrigin + 4, hitPos.Y);
                    WriteNodeFloat(zone, vOrigin + 8, hitPos.Z);
                    entNum = hitId;
                }
            }
            else
            {
                zone.W32(node + (uint)L.pathnode_constant_t.spawnflags, spawnflags | 0x10000u);
                int limit = Math.Min(level_num_entities, T6GameMemory.MAX_GENTITIES);
                for (int i = 0; i < limit; ++i)
                {
                    string? entTargetname = ScriptStringText(mem.U16(T6GameMemory.Ent(i) + GE.targetname));
                    if (string.Equals(entTargetname, targetText, StringComparison.Ordinal))
                    {
                        entNum = i;
                        break;
                    }
                }
            }

            if (entNum >= 0 && entNum < T6GameMemory.MAX_GENTITIES)
            {
                uint gent = T6GameMemory.Ent(entNum);
                if (mem.U8(gent + GE.r_inuse) != 0)
                {
                    short eType = mem.I16(gent + GE.s_eType);
                    if (eType == 6 || eType == 0xe)                                             // ET_SCRIPTMOVER / ET_VEHICLE
                    {
                        Span<float> angles = [mem.F32(gent + GE.r_currentAngles), mem.F32(gent + GE.r_currentAngles + 4), mem.F32(gent + GE.r_currentAngles + 8)];
                        Span<float> axis = stackalloc float[9];
                        GscBuiltinsCommon.AnglesToAxis(angles, axis);

                        float px = updateExistingParent ? hitPos.X : zone.F32(vOrigin);
                        float py = updateExistingParent ? hitPos.Y : zone.F32(vOrigin + 4);
                        float pz = updateExistingParent ? hitPos.Z : zone.F32(vOrigin + 8);
                        float dx = px - mem.F32(gent + GE.r_currentOrigin);
                        float dy = py - mem.F32(gent + GE.r_currentOrigin + 4);
                        float dz = pz - mem.F32(gent + GE.r_currentOrigin + 8);

                        float locX = axis[0] * dx + axis[1] * dy + axis[2] * dz;
                        float locY = axis[3] * dx + axis[4] * dy + axis[5] * dz;
                        float locZ = axis[6] * dx + axis[7] * dy + axis[8] * dz;

                        if (!updateExistingParent)
                        {
                            Path_SetupNodeParent(node, entNum, locX, locY, locZ);
                        }
                        else
                        {
                            PathnodeParent parent = GetPathnodeParent(node);
                            parent.OriginLocX = locX;
                            parent.OriginLocY = locY;
                            parent.OriginLocZ = locZ;
                        }
                        return;
                    }
                }
            }
        }

        Com_Printf(1, $"ERROR: Failed to setup parented pathnode ({origX:g} {origY:g} {origZ:g})\n");
        zone.W32(node + (uint)L.pathnode_constant_t.type, 0);
    }

    // ===== t6mp 004a3b50 (server 007b58c0): G_DropPathnodesToFloor =====
    // Pass 1 drops unparented nodes with DYNAMICPATH entities (flags 0x800) temporarily cleared from contents;
    // Pass 2 restores entity contents and drops parented nodes (spawnflags 0x100) so they can hit their mover.
    internal void G_DropPathnodesToFloor()
    {
        int entCount = Math.Min(level_num_entities, T6GameMemory.MAX_GENTITIES);
        uint[] savedContents = new uint[entCount];
        for (int i = 0; i < entCount; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            savedContents[i] = mem.U32(ent + GE.r_contents);
            if ((mem.U32(ent + GE.flags) & 0x800u) != 0)
                mem.U32(ent + GE.r_contents) = 0;
        }

        XMemory zone = Database.Memory;
        uint path = GameWorldMpPath();
        uint nodes = zone.U32(path + (uint)L.PathData.nodes);
        uint basenodes = zone.U32(path + (uint)L.PathData.basenodes);
        int nodeCount = zone.I32(path + (uint)L.PathData.nodeCount);

        try
        {
            for (int i = 0; i < nodeCount; ++i)
            {
                uint node = PathNodeAt(nodes, i);
                if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x100u) != 0)
                    continue;
                Path_NodeDropToFloor(node, updateExistingParent: false);
                CopyNodeToBaseNode(zone, node, basenodes, i);
            }
        }
        finally
        {
            for (int i = 0; i < entCount; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) != 0)
                    mem.U32(ent + GE.r_contents) = savedContents[i];
            }
        }

        for (int i = 0; i < nodeCount; ++i)
        {
            uint node = PathNodeAt(nodes, i);
            if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x100u) == 0)
                continue;
            Path_NodeDropToFloor(node, updateExistingParent: false);
            CopyNodeToBaseNode(zone, node, basenodes, i);
        }
    }

    static void CopyNodeToBaseNode(XMemory zone, uint node, uint basenodes, int index)
    {
        if (basenodes == 0)
            return;
        uint dst = basenodes + (uint)(index * L.pathbasenode_t.Size);
        uint srcOrigin = node + (uint)L.pathnode_constant_t.vOrigin;
        zone.W32(dst + (uint)L.pathbasenode_t.vOrigin, zone.U32(srcOrigin));
        zone.W32(dst + (uint)L.pathbasenode_t.vOrigin + 4, zone.U32(srcOrigin + 4));
        zone.W32(dst + (uint)L.pathbasenode_t.vOrigin + 8, zone.U32(srcOrigin + 8));
        uint typeMask = 1u << (zone.I32(node + (uint)L.pathnode_constant_t.type) & 0x1f);
        if ((zone.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 1u) != 0)
            typeMask |= 0x200000u;
        zone.W32(dst + (uint)L.pathbasenode_t.type, typeMask);
    }
}
