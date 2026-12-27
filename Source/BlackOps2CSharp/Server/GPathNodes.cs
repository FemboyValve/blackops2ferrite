using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Pathnodes (script class 2): the level's gameWorldMp.path.nodes (zone memory, pathnode_t 0x90 bytes each), the nodes the
// map's node_* entities spawn into them (G_SpawnPathnodeDynamic), the node builtins (getnode, getnodearray,
// getnodearraysorted, getallnodes) and the node field getters (Scr_GetObjectField classnum 2).
//
// The nodes' links, the path search (Path_NearestNodeNotCrossPlanes: getnearestnode, the 4-parameter
// getnodearraysorted) and the AI that walks them are not ported: they trap loudly with the retail address.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int PATH_MAX_NODES = 0x2000;

    /// <summary>g_path.actualNodeCount (t6mp 02e34f84): the nodes in use (G_SpawnPathnodeDynamic counts them up).</summary>
    int pathActualNodeCount_;
    /// <summary>The nodes in use (the pathnode suite pins their reset by Path_Shutdown).</summary>
    internal int PathNodesInUse { get => pathActualNodeCount_; set => pathActualNodeCount_ = value; }
    /// <summary>The nodes the 0x2000 cap turned away (t6mp 02e357ec).</summary>
    int pathOverCount_;

    /// <summary>nodeStringTable (t6mp 00d70878): the script name of each nodeType.</summary>
    static readonly string[] NodeTypeNames =
    [
        "BAD NODE", "Path", "Cover Stand", "Cover Crouch", "Cover Crouch Window", "Cover Prone", "Cover Right", "Cover Left",
        "Cover Pillar", "Ambush", "Exposed", "Conceal Stand", "Conceal Crouch", "Conceal Prone", "Reacquire", "Balcony",
        "Scripted", "Begin", "End", "Turret", "Guard",
    ];

    void RegisterPathNodes()
    {
        Fn(0x00583d80, g => g.Scr_GetNode());
        Fn(0x00698d50, g => g.Scr_GetNodeArray());
        Fn(0x00499b10, g => g.Scr_GetNodeArraySorted());
        Fn(0x0054f850, g => g.Scr_GetAllNodes());
        Fn(0x006f2b40, g => g.Scr_GetNearestNode());
        Fn(0x00525d90, g => g.Scr_GetAnyNodeArray());
        Fn(0x005e9d40, g => g.Scr_DropNodeToFloor());
    }

    // ===== t6mp 00597720: Path_Shutdown() =====
    // The bad-place table is released and cleared (00569420), every node in use releases its script object (class 2: Scr_FreeEntityNum
    // 004a0c00) and the count of nodes in use returns to 0, so the next G_InitGame (a map restart) spawns its nodes from the first.
    internal void Path_Shutdown()
    {
        Path_ShutdownBadPlaces();                                                               // 00597721 00569420 (GBadPlace.cs)
        Path_ClearParentedNodes();                                                              // 0040d340 / 006a06e0 (GPathParented.cs)
        for (int i = 0; i < pathActualNodeCount_; ++i)
            GscVariable.Scr_FreeEntityNum(inst, i, 2);                                          // 0059775d
        PortOmitted(0x02e35304, "path counter reset", "the counter belongs to AI path state that is not ported");
        pathActualNodeCount_ = 0;                                                               // 0059778f
    }

    // ---- gameWorldMp.path ----

    /// <summary>TEST SEAM: a GameWorldMp image the oracle suites place in zone memory in place of the level's.</summary>
    internal uint? TestGameWorldMpHeader { get; set; }

    uint GameWorldMpPath()
    {
        if (TestGameWorldMpHeader is { } testHeader)
            return testHeader + (uint)L.GameWorldMp.path;
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x00d70874, "gameWorldMp: no level zone is loaded");
        // The asset walk is per loaded zone, not per call (the path code asks several times per node visited).
        if (!ReferenceEquals(zone, gameWorldMpZone_))
        {
            XAssetEntry[] worlds = [.. zone.OfType(XAssetType.GameWorldMp)];
            if (worlds.Length == 0)
                throw Trap(0x00d70874, "gameWorldMp: the level zone has no GameWorldMp asset");
            gameWorldMpHeader_ = worlds[0].Header;
            gameWorldMpZone_ = zone;
        }
        return gameWorldMpHeader_ + (uint)L.GameWorldMp.path;
    }
    LoadedZone? gameWorldMpZone_;
    uint gameWorldMpHeader_;

    uint PathNodes => Database.Memory.U32(GameWorldMpPath() + (uint)L.PathData.nodes);
    int PathStaticNodeCount => Database.Memory.I32(GameWorldMpPath() + (uint)L.PathData.nodeCount);
    static uint PathNodeAt(uint nodes, int index) => nodes + (uint)(index * L.pathnode_t.Size);

    /// <summary>Scr_GetEntityId(inst, index, 2, 0) of a node pushed with Scr_AddObject.</summary>
    void Scr_AddNode(int index) => GscVm.Scr_AddObject(inst, GscVariable.Scr_GetEntityId(inst, index, 2, 0));

    // ---- the key parameter of the node builtins ----

    /// <summary>The offset (into pathnode_t) of the F_STRING node field named by parameter <paramref name="keyParam"/>
    /// (class 2's field map holds the index into the node field table), -1 when the key is no node field. A field that is
    /// not a string is the parameter error "key is not internally a string".</summary>
    int PathnodeStringFieldOffset(uint keyParam, out string key)
    {
        uint keyString = GscVm.Scr_GetConstString(inst, keyParam);
        key = keyString == 0 ? "" : S(sl.SL_ConvertToString((ushort)keyString));
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, key, true);
        int index = GscVariable.Scr_GetOffset(inst, 2, canonical);
        if (index < 0)
            return -1;
        T6FieldEntry field = GameFields.PathnodeFields[index];
        if ((fieldtype_t)field.Words[3] != fieldtype_t.F_STRING)
            GscVm.Scr_ParamError(inst, 1, "key is not internally a string");
        return (int)field.Words[1];
    }

    // The nodes' script strings (targetname, target, script_noteworthy ...) are handles of the ZONE loader's script-string table
    // (XAssetDatabase.ScriptStringHandle: Load_pathnode_constant_t), a different table from the VM's SL: retail has one, so a
    // node string and a script string are the same handle exactly when their text is. Here they are compared by text and
    // pushed by text.
    string? NodeString(uint node, int ofs)
    {
        ushort handle = Database.Memory.U16(node + (uint)ofs);
        return handle == 0 ? null : Database.ScriptString(handle);
    }

    /// <summary>The text of a constant-string parameter (the VM's SL handle), null for none.</summary>
    string? ScriptStringText(uint vmHandle) => vmHandle == 0 ? null : S(sl.SL_ConvertToString((ushort)vmHandle));

    // ===== t6mp 00583d80: Scr_GetNode(value, key) (server 007b6070) =====
    // The one node whose F_STRING field `key` equals the constant string `value`; two are the script error "getnode used with
    // more than one node"; an unknown key or no match pushes nothing.
    void Scr_GetNode()
    {
        string? value = ScriptStringText(GscVm.Scr_GetConstString(inst, 0));
        int ofs = PathnodeStringFieldOffset(1, out _);
        if (ofs < 0)
            return;
        XMemory m = Database.Memory;
        uint nodes = PathNodes;
        int found = -1;
        for (int i = 0; i < pathActualNodeCount_; ++i)
        {
            string? s = NodeString(PathNodeAt(nodes, i), ofs);
            if (s == null || s != value)
                continue;
            if (found >= 0)
                GscVm.Scr_Error(inst, "getnode used with more than one node", false);
            found = i;
        }
        if (found >= 0)
            Scr_AddNode(found);
    }

    // ===== t6mp 00698d50: Scr_GetNodeArray(value, key) (server 007b61d0) =====
    // An array of every node whose F_STRING field `key` equals the constant string `value`; a key that is no node field is
    // the parameter error "key '%s' does not internally belong to nodes".
    void Scr_GetNodeArray()
    {
        string? value = ScriptStringText(GscVm.Scr_GetConstString(inst, 0));
        int ofs = PathnodeStringFieldOffset(1, out string key);
        if (ofs < 0)
        {
            GscVm.Scr_ParamError(inst, 1, $"key '{key}' does not internally belong to nodes");
            return;
        }
        GscVm.Scr_MakeArray(inst);
        XMemory m = Database.Memory;
        uint nodes = PathNodes;
        for (int i = 0; i < pathActualNodeCount_; ++i)
        {
            string? s = NodeString(PathNodeAt(nodes, i), ofs);
            if (s == null || s != value)
                continue;
            Scr_AddNode(i);
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 00499b10: Scr_GetNodeArraySorted(value, key [, origin, radius]) (server 007b6350) =====
    void Scr_GetNodeArraySorted()
    {
        if (inst.gScrVmPub.outparamcount == 2)
        {
            Scr_GetNodeArray();
            return;
        }
        if (inst.gScrVmPub.outparamcount != 4)
        {
            GscVm.Scr_Error(inst, "GetNodeArraySorted function requires 2 or 4 parameters.\n", false);
            return;
        }
        uint value = GscVm.Scr_GetConstString(inst, 0);                                         // 00499b6b
        string key = ParamString(1);                                                            // 00499b78
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 2, origin);                                                   // 00499b88
        float maxDist = (float)GscVm.Scr_GetFloat(inst, 3);                                     // 00499b91
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, key, true);
        int index = GscVariable.Scr_GetOffset(inst, 2, canonical);                              // 00499b9f
        if (index < 0)
            GscVm.Scr_ParamError(inst, 1, $"key '{key}' does not internally belong to nodes");
        T6FieldEntry field = GameFields.PathnodeFields[index];
        if ((fieldtype_t)field.Words[3] != fieldtype_t.F_STRING)
            GscVm.Scr_ParamError(inst, 1, "key is not internally a string");
        int ofs = (int)field.Words[1];
        // 00499c2f: every node within maxDist (no height limit), nearest first; the search's own result is not used.
        var nodes = new PathSortEntry[0x400];
        Path_NearestNodeNotCrossPlanes(origin, nodes, 0xffffffffu, maxDist, null, out int count, 0x400, heightCheck: false, 0x3ff, 0f, 0f, 0);
        MsvcSort.Sort(nodes.AsSpan(), 0, count, count, new PathSortLess(this));                 // 00499c63 00674f20
        string? wanted = ScriptStringText(value);
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < count; ++i)
        {
            string? s = NodeString(nodes[i].Node, ofs);
            if (s == null || s != wanted)
                continue;
            Scr_AddNode((int)((nodes[i].Node - PathNodes) / (uint)L.pathnode_t.Size));
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 00525d90 (server 007b67b0): getanynodearray(origin, radius) =====
    // Every node of any type (typeFlags -1) within radius of origin, at most 0x400, with the search's height check
    // (NEAREST_NODE_DO_HEIGHT_CHECK, 0x3ff), in the order Path_NearestNodeNotCrossPlanes leaves them (no re-sort).
    void Scr_GetAnyNodeArray()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 007b67ba
        float radius = (float)GscVm.Scr_GetFloat(inst, 1);                                      // 007b67c6
        var nodes = new PathSortEntry[0x400];
        Path_NearestNodeNotCrossPlanes(origin, nodes, 0xffffffffu, radius, null, out int count, 0x400, heightCheck: true, 0x3ff, 0f, 0f, 0);
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < count; ++i)
        {
            Scr_AddNode((int)((nodes[i].Node - PathNodes) / (uint)L.pathnode_t.Size));
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 006f2b40 (server 007b7100): getnearestnode(origin) =====
    // The node within 192 units (heights from 120 below to 64 above) that Path_NearestNodeNotCrossPlanes picks, else undefined.
    void Scr_GetNearestNode()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 006f2b4c
        uint node = Path_NearestNodeNotCrossPlanes(origin, nearestNodes_, 0xfffffffeu, 192.0f, null, out _, 0x40, heightCheck: true, 0x3ff, 0f, 0f, 0);   // 006f2b91 004eaef0
        if (node == 0)
            GscVm.Scr_AddUndefined(inst);                                                       // 006f2bd4
        else
            Scr_AddNode((int)((node - PathNodes) / (uint)L.pathnode_t.Size));
    }

    // ===== t6mp 0054f850: Scr_GetAllNodes() (server): an array of every node =====
    void Scr_GetAllNodes()
    {
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < pathActualNodeCount_; ++i)
        {
            Scr_AddNode(i);
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 005e9d40 (server 007b78b0): Scr_DropNodeToFloor(node) =====
    void Scr_DropNodeToFloor() => Path_NodeDropToFloor(Scr_GetPathnode(0), updateExistingParent: true);

    // ---- the node object's native fields (GameFields.PathnodeFields: name, then the words constId, ofs, size, type, whichbits, getter) ----

    // ===== t6mp 0053d270 (classnum 2): the node field getter (server 005f3ea0) =====
    // No getter: GScr_GetGenericField of the field's type over the node; the `type` field's getter 00658a00 pushes the
    // node type's name (Scr_AddString).
    void Scr_GetPathnodeField(int index, int offset)
    {
        if (index < 0 || index >= pathActualNodeCount_)
            throw Trap(0x0053d270, $"Scr_GetObjectField: node {index} is out of the {pathActualNodeCount_} spawned nodes");
        T6FieldEntry f = GameFields.PathnodeFields[offset];
        uint node = PathNodeAt(PathNodes, index);
        uint getter = f.Words[5];
        if (getter == 0)
        {
            PathnodeGenericField(node, (fieldtype_t)f.Words[3], (int)f.Words[1], f.Words[4]);
            return;
        }
        if (getter != 0x00658a00)
            throw Trap(getter, $"node field '{f.Name}' getter is not ported");
        // 00658a00: Scr_AddString(inst, nodeStringTable[node->constant.type])
        int type = Database.Memory.I32(node + (uint)L.pathnode_constant_t.type);
        if ((uint)type >= (uint)NodeTypeNames.Length)
            throw Trap(0x00658a00, $"node type {type} has no name in nodeStringTable");
        GscVm.Scr_AddString(inst, Z(NodeTypeNames[type]));
    }

    // GScr_GetGenericField over zone memory, for the types the node fields use.
    void PathnodeGenericField(uint node, fieldtype_t type, int ofs, uint whichbits)
    {
        XMemory m = Database.Memory;
        uint a = node + (uint)ofs;
        switch (type)
        {
            case fieldtype_t.F_INT:
                GscVm.Scr_AddInt(inst, m.I32(a));
                return;
            case fieldtype_t.F_FLOAT:
                GscVm.Scr_AddFloat(inst, m.F32(a));
                return;
            case fieldtype_t.F_STRING:
            {
                if (NodeString(node, ofs) is { } text)
                    GscVm.Scr_AddString(inst, Z(text));
                return;
            }
            case fieldtype_t.F_VECTOR:
                GscVm.Scr_AddVector(inst, [m.F32(a), m.F32(a + 4), m.F32(a + 8)]);
                return;
            case fieldtype_t.F_VECTORHACK:
                GscVm.Scr_AddVector(inst, [0.0f, m.F32(a), 0.0f]);                              // 00770041: the float goes into y
                return;
            case fieldtype_t.F_BITFLAG:
                GscVm.Scr_AddInt(inst, (m.U32(a) & whichbits) != 0 ? 1 : 0);
                return;
            default:
                throw Trap(0x005f3d90, $"GScr_GetGenericField: {type} on a node");
        }
    }

    // ===== t6mp 0065dda0: G_SpawnPathnodeDynamic(spawnVar, spawnedNode) (server 007b5c10) =====
    // A node_* map entity: the next node of the level's path data (or the given one) takes its script fields from the spawn
    // vars and its forward vector from its angle. The count of nodes in use goes up with each spawn (and at the level's
    // last static node, which closes the static range).
    void G_SpawnPathnodeDynamic(uint spawnedNode)
    {
        if (!DvarBool("g_spawnai"))                                                             // 0065ddb3
            return;
        if (pathActualNodeCount_ >= PATH_MAX_NODES)
        {
            ++pathOverCount_;                                                                   // 0065ddc8
            return;
        }
        XMemory m = Database.Memory;
        uint path = GameWorldMpPath();
        uint nodes = m.U32(path + (uint)L.PathData.nodes);
        int nodeCount = m.I32(path + (uint)L.PathData.nodeCount);
        uint node = spawnedNode;
        if (node == 0)
        {
            node = PathNodeAt(nodes, pathActualNodeCount_);
            ++pathActualNodeCount_;
        }
        else if ((node - nodes) / (uint)L.pathnode_t.Size == nodeCount - 1)
        {
            ++pathActualNodeCount_;
        }
        if (pathActualNodeCount_ > nodeCount)
        {
            // 0065de19..0065de3f: a node past the static range starts with zeroed dynamic (0x30 bytes) and transient parts.
            m.Span(node + (uint)L.pathnode_t.dynamic, 0x30).Clear();
            m.Span(node + (uint)L.pathnode_t.transient, L.pathnode_t.Size - L.pathnode_t.transient).Clear();
        }
        if (DvarInt("g_connectpaths") == 0)                                                     // 0065de4f
            G_ParsePathnodeScriptFields(node);
        // 0065de6a 00561820: forward = (cos, sin) of the angle in radians (x87 fsincos), z unused.
        GscBuiltinsCommon.X87SinCos(m.F32(node + (uint)L.pathnode_constant_t.fAngle) * GscBuiltinsCommon.DEG2RAD, out float sin, out float cos);
        BitConverter.TryWriteBytes(m.Span(node + (uint)L.pathnode_constant_t.forward, 4), cos);
        BitConverter.TryWriteBytes(m.Span(node + (uint)L.pathnode_constant_t.forward + 4, 4), sin);
        int type = m.I32(node + (uint)L.pathnode_constant_t.type);
        if (type == 0x11)                                                                       // NODE_NEGOTIATION_BEGIN
        {
            if ((m.U32(node + (uint)L.pathnode_constant_t.spawnflags) & 0x3c00000) != 0)
                return;
            if (m.U16(node + (uint)L.pathnode_constant_t.animscript) == 0)
            {
                PortOmitted(0x0065df3e, "Com_PrintError: Pathnode has no animscript specified", "console diagnostics");
                m.W32(node + (uint)L.pathnode_constant_t.type, 0);                              // NODE_BADNODE
                return;
            }
            if (DvarInt("g_connectpaths") < 2)
            {
                // 0065dedf..0065df3e: animscriptfunc = Hunk_FindDataForFile(1, the animscript name) (598a40: the file-name hash
                // table at 029f9ce8). Nothing in the port registers hunk data files (the AI's animscripts are not run), so the
                // lookup finds none: the error is printed and the node is a BAD node.
                m.W32(node + (uint)L.pathnode_constant_t.animscriptfunc, 0);
                PortOmitted(0x00598a40, "Hunk_FindDataForFile(animscript)", "no hunk data files are registered: a negotiation node's animscript is never found");
                Com_Printf(1, $"^1ERROR: Pathnode ({NodeTypeNames[0x11]}) at ({m.F32(node + (uint)L.pathnode_constant_t.vOrigin):g} {m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 4):g} {m.F32(node + (uint)L.pathnode_constant_t.vOrigin + 8):g}) cannot find animscript\n");
                m.W32(node + (uint)L.pathnode_constant_t.type, 0);                              // NODE_BADNODE
            }
        }
        else if (type == 0x13)                                                                  // NODE_TURRET
        {
            BitConverter.TryWriteBytes(m.Span(node + (uint)L.pathnode_t.dynamic + 0x28, 2), (short)-1);   // dynamic.turretEntNumber (0065dead)
        }
    }

    // ===== t6mp 0090f1c0 (server 007b41e0): G_ParsePathnodeScriptFields(node, spawnVar) =====
    // Each spawn var that is not one of the node's built-in fields (the zone has those) becomes a script variable of the node.
    void G_ParsePathnodeScriptFields(uint node)
    {
        int n = NumSpawnVars;
        for (int i = 0; i < n; ++i)
        {
            string key = SpawnVarKey(i);
            bool builtin = false;
            foreach (T6FieldEntry f in GameFields.PathnodeFields)
            {
                if (string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    builtin = true;
                    break;
                }
            }
            if (!builtin)
                G_SetPathnodeScriptVariable(key, SpawnVarValue(i), node);
        }
    }

    // ===== t6mp 007b4060: G_SetPathnodeScriptVariable(key, value, node) =====
    // The keys file's field (Scr_FindField): the value pushed as the field's type, then set on the node's object.
    void G_SetPathnodeScriptVariable(string key, string value, uint node)
    {
        uint field = GscVariable.Scr_FindField(inst, Z(key), out int type);
        if (field == 0)
            return;
        switch (type)
        {
            case 2:
                GscVm.Scr_AddString(inst, Z(value));
                break;
            case 4:
                // "( %g, %g, %g )" for a value starting with '(', else "%g %g %g"
                GscVm.Scr_AddVector(inst, ScanVector(value.StartsWith('(') ? value.Replace("(", " ").Replace(",", " ").Replace(")", " ") : value));
                break;
            case 6:
                GscVm.Scr_AddFloat(inst, (float)Atof(value));
                break;
            case 7:
                GscVm.Scr_AddInt(inst, Atoi(value));
                break;
            default:
                return;
        }
        // 007b4180 GScr_SetDynamicPathnodeField
        int index = (int)((node - PathNodes) / (uint)L.pathnode_t.Size);
        uint nodeId = GscVariable.Scr_GetEntityId(inst, index, 2, 0);
        uint fieldIndex = GscVariable.Scr_GetVariableFieldIndex(inst, nodeId, field);
        inst.gScrVmPub.inparamcount = 0;
        VariableValue top = inst.vmValues[inst.gScrVmPub.top];
        if (fieldIndex != 0)
        {
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[fieldIndex];
            GscVariable.RemoveRefToValue(inst, child.type, child.u);
            child.type = (byte)top.type;
            child.u = top.u;
        }
        else
            GscVariable.SetVariableEntityFieldValue(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName, top);
        --inst.gScrVmPub.top;
    }
}
