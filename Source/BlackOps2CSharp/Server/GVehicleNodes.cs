using System.Globalization;
using System.Numerics;
using T6.Content.Gsc;
using VN = T6.Game.GL.vehicle_node_t;

namespace T6.Game;

// ============================================================================
// Vehicle path nodes (Docs/T6VehiclePort.md, group 4): the node table s_nodes, the info_vehicle_node map entities, the
// spline setup and the path-node links of G_InitGame, the node object (script class 3) with its fields, and the node
// builtins. Transcribed from the t6mp bodies; the dedicated server's Vehicle\g_vehicle_path.cpp names them.
//
// A vehicle node is no entity: SP_info_vehicle_node fills the next vehicle_node_t (0x50 bytes) of s_nodes[2000]. A node
// is a SPLINE node (the nodes of attachpath / startpath, chained by target -> targetname) unless its spawnflags carry
// 2, which makes it a PATH node of the vehicle path graph (linked both ways through target / target2 into
// s_node_links). The union at +0x38 holds { nextIdx, prevIdx, length, dir, t } for a spline node and
// { numLinks, firstLink } for a path node.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>s_numNodes (t6mp 0249e180, a short), s_node_links[2000] (0249e188, 0x14 bytes each: nextIdx, length, dir),
    /// s_numVehicleNodeLinks (024b0c00, a short) and s_nodes[2000] (024b4c50, vehicle_node_t 0x50 bytes each).</summary>
    internal const uint VehNumNodesAddress = 0x0249e180, VehNodeLinksAddress = 0x0249e188, VehNumNodeLinksAddress = 0x024b0c00,
        VehNodesAddress = 0x024b4c50;
    internal const int VehMaxNodes = 2000, VehMaxNodeLinks = 2000, VehNodeLinkSize = 0x14;
    const uint VNL_nextIdx = 0, VNL_length = 4, VNL_dir = 8;

    // vehicle_node_t.flags (+0xc): the map's spawnflags (2 a path node, 4 the start of a spline whose `t` is spread over
    // its length) and the bits SP_info_vehicle_node / the script add.
    internal const int VN_FLAG_PATH_NODE = 2, VN_FLAG_SPLINE_START = 4, VN_FLAG_ROTATE = 0x10000, VN_FLAG_HAS_SPEED = 0x20000,
        VN_FLAG_HAS_LOOKAHEAD = 0x40000, VN_FLAG_HAS_RADIUS = 0x80000, VN_FLAG_DISABLED = 0x100000, VN_FLAG_HAS_TENSION = 0x200000;

    // The path-node member of vehicle_node_t's union (+0x38): numLinks, firstLink (shorts).
    const int VN_numLinks = VN.field13_0x38, VN_firstLink = VN.field13_0x38 + 2;

    bool vehNodesMapped_;

    void MapVehicleNodes()
    {
        if (vehNodesMapped_)
            return;
        // s_numNodes and the link array are one range (the 6 bytes between them are not read).
        mem.MapGlobal(VehNumNodesAddress, (int)(VehNodeLinksAddress - VehNumNodesAddress) + VehMaxNodeLinks * VehNodeLinkSize, "s_numNodes / s_node_links (vehicle node links)");
        mem.MapGlobal(VehNumNodeLinksAddress, 4, "s_numVehicleNodeLinks");
        mem.MapGlobal(VehNodesAddress, VehMaxNodes * VN.Size, "s_nodes (vehicle_node_t[2000])");
        vehNodesMapped_ = true;
    }

    /// <summary>s_numNodes: the number of vehicle nodes spawned (0 before any).</summary>
    internal int VehNumNodes => vehNodesMapped_ ? mem.I16(VehNumNodesAddress) : 0;

    /// <summary>s_numVehicleNodeLinks: the index of the last link of the path-node graph (link 0 is never used).</summary>
    internal int VehNumNodeLinks => vehNodesMapped_ ? mem.I16(VehNumNodeLinksAddress) : 0;

    /// <summary>&amp;s_nodes[index] (t6mp 00579e50: 024b4c50 + index * 0x50).</summary>
    internal uint VP_GetNode(int index)
    {
        MapVehicleNodes();
        return VehNodesAddress + (uint)(index * VN.Size);
    }

    static uint VehNodeLinkAt(int index) => VehNodeLinksAddress + (uint)(index * VehNodeLinkSize);

    void RegisterVehicleNodeBuiltins()
    {
        Fn(0x005e21a0, g => g.GScr_GetVehicleNode());                                           // getvehiclenode
        Fn(0x004648a0, g => g.GScr_GetVehicleNodeArray());                                      // getvehiclenodearray
        Fn(0x00615080, g => g.GScr_GetAllVehicleNodes());                                       // getallvehiclenodes
        Fn(0x0058e970, g => g.GScr_SetVehicleNodeEnabled());                                    // setvehiclenodeenabled
        Fn(0x0062a6b0, g => g.G_SetupSplinePaths(true));                                        // reconnectvehiclenodes: 0062a6b0 push 1; call 004c6c20
    }

    // ===== t6mp 004be3c0: SP_info_vehicle_node(spawnVar, rotate, noName) (server 0061db90) =====
    // The next node of s_nodes (2000: Com_Error(ERR_DROP, "Hit max vehicle path node count [%d]")) is reset as
    // VP_InitNode (00867790) does, takes its fields from the spawn vars (VP_ParseFields; the keys that are no node field
    // become script variables of the node unless g_connectpaths is set), the rotate flag of an info_vehicle_node_rotate,
    // and the "has" flags of the values the map gave (speed, in miles per hour, becomes inches per second: * 17.6).
    // A spline node without a targetname is an error.
    internal void SP_info_vehicle_node(bool rotate, bool noName)
    {
        MapVehicleNodes();
        short count = mem.I16(VehNumNodesAddress);
        if (count >= VehMaxNodes)                                                               // 004be3cc
            throw Com_Error(1, $"\u0015Hit max vehicle path node count [{VehMaxNodes}]\n");
        uint node = VehNodesAddress + (uint)(count * VN.Size);
        VP_InitNode(node, count);                                                               // 004be409..004be48d (the body of 00867790, inlined)
        mem.I16(VehNumNodesAddress) = (short)(count + 1);                                       // 004be472
        bool scriptFields = DvarInt("g_connectpaths") == 0;                                     // 004be478..004be4a3 (00441060)
        VP_ParseFields(node, scriptFields);                                                     // 004be4b3 00867520
        if (rotate)
            mem.I32(node + VN.flags) |= VN_FLAG_ROTATE;                                         // 004be4c2
        if (mem.U16(node + VN.name) == 0 && !noName && (mem.I32(node + VN.flags) & VN_FLAG_PATH_NODE) == 0)
            throw Com_Error(1, string.Create(CultureInfo.InvariantCulture,
                $"\u0015Vehicle spline path node( {mem.F32(node + VN.origin):F6}, {mem.F32(node + VN.origin + 4):F6}, {mem.F32(node + VN.origin + 8):F6} ) found with no name\n"));
        float speed = mem.F32(node + VN.speed);
        if (speed >= 0.0f)                                                                      // 004be51f comiss; jb
        {
            mem.I32(node + VN.flags) |= VN_FLAG_HAS_SPEED;
            mem.F32(node + VN.speed) = speed * 17.6f;                                           // 004be524 (00bccbe4)
        }
        if (mem.F32(node + VN.lookAhead) >= 0.0f)
            mem.I32(node + VN.flags) |= VN_FLAG_HAS_LOOKAHEAD;
        if (mem.F32(node + VN.radius) >= 0.0f)
            mem.I32(node + VN.flags) |= VN_FLAG_HAS_RADIUS;
        if (mem.F32(node + VN.tension) >= 0.0f)
            mem.I32(node + VN.flags) |= VN_FLAG_HAS_TENSION;
    }

    // ===== t6mp 00867790: VP_InitNode(node @eax, index) (server 00618e90) =====
    // speed, lookAhead, radius, tension -1; the five strings and the flags 0 (the strings are NOT released: the callers
    // own that); origin and dir 0; angles s_invalidAngles; length and t 0; nextIdx and prevIdx -1.
    void VP_InitNode(uint node, short index)
    {
        mem.F32(node + VN.speed) = -1.0f;
        mem.F32(node + VN.lookAhead) = -1.0f;
        mem.F32(node + VN.radius) = -1.0f;
        mem.F32(node + VN.tension) = -1.0f;
        mem.I16(node + VN.index) = index;
        mem.U16(node + VN.name) = 0;
        mem.U16(node + VN.target) = 0;
        mem.U16(node + VN.target2) = 0;
        mem.U16(node + VN.script_linkname) = 0;
        mem.U16(node + VN.script_noteworthy) = 0;
        mem.I32(node + VN.flags) = 0;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(node + VN.origin + i * 4) = 0.0f;
            mem.F32(node + VN_dir + i * 4) = 0.0f;
            mem.F32(node + VN.angles + i * 4) = VehicleNodeInvalidAngle;
        }
        mem.F32(node + VN_length) = 0.0f;
        mem.I16(node + VN_nextIdx) = -1;
        mem.I16(node + VN_prevIdx) = -1;
        mem.F32(node + VN_t) = 0.0f;
    }

    // ===== t6mp 00867520: VP_ParseFields(node, spawnVar, scriptFields) (server 006189e0) =====
    // Each spawn var: the node field of that name (vn_fields 00d51b38, I_stricmp) is parsed by its type (jump table
    // 00867760: F_INT / F_SHORT / F_BYTE atoi, F_FLOAT atof, F_STRING Scr_SetStringLiveUpdateSafe, F_VECTOR sscanf
    // "%f %f %f" over zeroes); any other key, with scriptFields, is a keys-file field (Scr_FindField 004a23b0) whose
    // value is pushed by its type (2 string, 6 float, 7 int; a vector field is NOT taken here) and set on the node's
    // script object (class 3, 005942a0).
    void VP_ParseFields(uint node, bool scriptFields)
    {
        int n = NumSpawnVars;
        Span<float> v = stackalloc float[3];
        for (int i = 0; i < n; ++i)
        {
            string key = SpawnVarKey(i), value = SpawnVarValue(i);
            T6FieldEntry? found = null;
            foreach (T6FieldEntry f in GameFields.VehicleNodeFields)
            {
                if (string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    found = f;
                    break;
                }
            }
            if (found is { } field)
            {
                uint a = node + field.Words[1];                                                 // vn_field_t.ofs (+8)
                switch ((fieldtype_t)field.Words[3])                                            // vn_field_t.type (+0x10)
                {
                    case fieldtype_t.F_INT:
                        mem.I32(a) = Atoi(value);                                               // 00867661
                        break;
                    case fieldtype_t.F_SHORT:
                        mem.I16(a) = (short)Atoi(value);                                        // 00867675
                        break;
                    case fieldtype_t.F_BYTE:
                        mem.U8(a) = (byte)Atoi(value);                                          // 0086768a
                        break;
                    case fieldtype_t.F_FLOAT:
                        mem.F32(a) = (float)Atof(value);                                        // 0086769e
                        break;
                    case fieldtype_t.F_STRING:
                        sl.Scr_SetStringLiveUpdateSafe(ref mem.U16(a), Z(value));               // 008675ed 005697d0
                        break;
                    case fieldtype_t.F_VECTOR:
                        v.Clear();                                                              // 00867601
                        HeliScanVector(value, v);
                        mem.F32(a) = v[0];
                        mem.F32(a + 4) = v[1];
                        mem.F32(a + 8) = v[2];
                        break;
                    case fieldtype_t.F_VECTORHACK:
                        throw Trap(0x008676b2, $"VP_ParseFields: node field '{field.Name}' is F_VECTORHACK (0062c920); no entry of vn_fields has that type");
                    default:
                        break;                                                                  // 00867734
                }
                continue;
            }
            if (!scriptFields)
                continue;
            uint scriptField = GscVariable.Scr_FindField(inst, Z(key), out int type);            // 0086758e
            if (scriptField == 0)
                continue;
            switch (type)
            {
                case 2:
                    GscVm.Scr_AddString(inst, Z(value));                                        // 00867711 0048f350
                    break;
                case 6:
                    GscVm.Scr_AddFloat(inst, (float)Atof(value));                               // 008676ff 006025a0
                    break;
                case 7:
                    GscVm.Scr_AddInt(inst, Atoi(value));                                        // 008675bd 00523b50
                    break;
                default:
                    continue;
            }
            // 0086771c..0086772c: Scr_SetDynamicEntityField(inst, node->index, 3, field) (005942a0).
            uint nodeId = GscVariable.Scr_GetEntityId(inst, mem.I16(node + VN.index), 3, 0);
            uint fieldIndex = GscVariable.Scr_GetVariableFieldIndex(inst, nodeId, scriptField);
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

    // ===== t6mp 005e4c80: VP_GetNodeIndex(name, origin) (server 00618ff0) =====
    // The first node of that targetname (and, with an origin, at exactly that origin); -1 for no name or no node.
    short VP_GetNodeIndex(ushort name, ReadOnlySpan<float> origin)
    {
        if (name == 0)
            return -1;
        int count = VehNumNodes;
        for (short i = 0; i < count; ++i)
        {
            uint node = VP_GetNode(i);
            if (mem.U16(node + VN.name) != name)
                continue;
            if (origin.IsEmpty
                || (mem.F32(node + VN.origin) == origin[0] && mem.F32(node + VN.origin + 4) == origin[1] && mem.F32(node + VN.origin + 8) == origin[2]))
                return i;
        }
        return -1;
    }

    // ===== t6mp 0051f500 (the call of G_InitGame; server G_SetupSplinePaths / G_ConnectVehiclePaths 0058c1bf) =====
    // G_SetupSplinePaths(restart), then, on a first load, G_ConnectVehiclePaths.
    void G_SetupVehiclePaths(bool restart)
    {
        G_SetupSplinePaths(restart);                                                            // 0051f506 004c6c20
        if (!restart)
            G_ConnectVehiclePaths();                                                            // 0051f513 004dd9c0
    }

    // ===== t6mp 004c6c20: G_SetupSplinePaths(reconnect) (server 0061c4e0) =====
    // Unless reconnecting: every spline node's nextIdx is the node its target names, its prevIdx the first other node
    // that targets it; a node that names itself has none. Then, per spline node: the values the map did not give are
    // -1 again; dir is the unit vector to the next node (else from the previous one, else +x) and length its length; a
    // node that is not a rotate node takes the angles of its dir. Then the values are spread along each chain
    // (VP_CalcNode*: the map's own value, else the interpolation between the nearest given values behind and ahead), a
    // negative speed is Com_Error(ERR_DROP), a rotate node's angles are interpolated the same way, the angles are
    // wrapped into [-180, 180), and a node without speed or lookahead ends its chain (those become 1, t = 1). Last, each
    // chain that starts at a node with spawnflag 4 gets t = the fraction of the chain's length at each node.
    internal void G_SetupSplinePaths(bool reconnect)
    {
        int count = VehNumNodes;
        if (!reconnect)
        {
            for (short i = 0; i < count; ++i)                                                   // 004c6c40
            {
                uint node = VP_GetNode(i);
                if ((mem.U8(node + VN.flags) & VN_FLAG_PATH_NODE) != 0)
                    continue;
                ushort target = mem.U16(node + VN.target);
                if (target != 0)
                    mem.I16(node + VN_nextIdx) = VP_GetNodeIndex(target, default);              // 004c6c52 005e4c80
                ushort name = mem.U16(node + VN.name);
                for (short j = 0; j < count; ++j)                                               // 004c6c64
                {
                    if (name != 0 && i != j && name == mem.U16(VP_GetNode(j) + VN.target))
                    {
                        mem.I16(node + VN_prevIdx) = j;
                        break;
                    }
                }
                if (mem.I16(node + VN_nextIdx) == i)
                    mem.I16(node + VN_nextIdx) = -1;
                if (mem.I16(node + VN_prevIdx) == i)
                    mem.I16(node + VN_prevIdx) = -1;
            }
        }
        for (short i = 0; i < count; ++i)                                                       // 004c6cd0
        {
            uint node = VP_GetNode(i);
            int flags = mem.I32(node + VN.flags);
            if ((flags & VN_FLAG_PATH_NODE) != 0)
                continue;
            if ((flags & VN_FLAG_HAS_SPEED) == 0)
                mem.F32(node + VN.speed) = -1.0f;
            if ((flags & VN_FLAG_HAS_LOOKAHEAD) == 0)
                mem.F32(node + VN.lookAhead) = -1.0f;
            if ((flags & VN_FLAG_HAS_RADIUS) == 0)
                mem.F32(node + VN.radius) = -1.0f;
            float dx, dy, dz;
            short next = mem.I16(node + VN_nextIdx);
            if (next >= 0)
            {
                uint other = VP_GetNode(next);                                                  // 004c6d1d
                dx = mem.F32(other + VN.origin) - mem.F32(node + VN.origin);
                dy = mem.F32(other + VN.origin + 4) - mem.F32(node + VN.origin + 4);
                dz = mem.F32(other + VN.origin + 8) - mem.F32(node + VN.origin + 8);
            }
            else
            {
                short prev = mem.I16(node + VN_prevIdx);
                if (prev >= 0)
                {
                    uint other = VP_GetNode(prev);                                              // 004c6d5d
                    dx = mem.F32(node + VN.origin) - mem.F32(other + VN.origin);
                    dy = mem.F32(node + VN.origin + 4) - mem.F32(other + VN.origin + 4);
                    dz = mem.F32(node + VN.origin + 8) - mem.F32(other + VN.origin + 8);
                }
                else
                {
                    // 004c6d94: (1, 0, 0). The dedicated server prints "Vehicle spline node without next or prev nodes"
                    // here; t6mp has no print.
                    dx = 1.0f;
                    dy = 0.0f;
                    dz = 0.0f;
                }
            }
            float length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);                             // 004c6da5..004c6dc7
            float divisor = -length >= 0.0f ? 1.0f : length;                                    // 004c6dce..004c6de3
            float scale = 1.0f / divisor;
            dx *= scale;
            dy *= scale;
            dz *= scale;
            mem.F32(node + VN_dir) = dx;
            mem.F32(node + VN_dir + 4) = dy;
            mem.F32(node + VN_dir + 8) = dz;
            mem.F32(node + VN_length) = length;                                                 // 004c6e15
            if ((mem.I32(node + VN.flags) & VN_FLAG_ROTATE) == 0)
            {
                Vector3 angles = T6GrenadeMath.VecToAngles(new Vector3(dx, dy, dz));            // 004c6e24 005cd2a0
                mem.F32(node + VN.angles) = angles.X;
                mem.F32(node + VN.angles + 4) = angles.Y;
                mem.F32(node + VN.angles + 8) = angles.Z;
            }
        }
        Span<float> rotated = stackalloc float[3];
        for (short i = 0; i < count; ++i)                                                       // 004c6e62
        {
            uint node = VP_GetNode(i);
            if ((mem.U8(node + VN.flags) & VN_FLAG_PATH_NODE) != 0)
                continue;
            mem.F32(node + VN.speed) = VP_CalcNodeValue(i, VN_FLAG_HAS_SPEED, VN.speed, zeroIsSet: true);            // 004c6e7c 008678e0
            mem.F32(node + VN.lookAhead) = VP_CalcNodeValue(i, VN_FLAG_HAS_LOOKAHEAD, VN.lookAhead, zeroIsSet: false); // 004c6e87 00867b20
            mem.F32(node + VN.radius) = VP_CalcNodeValue(i, VN_FLAG_HAS_RADIUS, VN.radius, zeroIsSet: false);        // 004c6e92 00867c40
            mem.F32(node + VN.tension) = VP_CalcNodeValue(i, VN_FLAG_HAS_TENSION, VN.tension, zeroIsSet: true);      // 004c6e9d 00867a00
            if (0.0f > mem.F32(node + VN.speed))                                                // 004c6ead comiss; jbe
                throw Com_Error(1, string.Create(CultureInfo.InvariantCulture,
                    $"\u0015Vehicle path node at( {mem.F32(node + VN.origin):F6}, {mem.F32(node + VN.origin + 4):F6}, {mem.F32(node + VN.origin + 8):F6} ) has negative speed\n"));
            if ((mem.I32(node + VN.flags) & VN_FLAG_ROTATE) != 0)
            {
                VP_CalcNodeAngles(i, rotated);                                                  // 004c6f0f 00867d60
                mem.F32(node + VN.angles) = rotated[0];
                mem.F32(node + VN.angles + 4) = rotated[1];
                mem.F32(node + VN.angles + 8) = rotated[2];
            }
            for (uint k = 0; k < 3; ++k)                                                        // 004c6f27..004c7065
                mem.F32(node + VN.angles + k * 4) = VehNodeWrapTurns(mem.F32(node + VN.angles + k * 4) * (1.0f / 360.0f)) * 360.0f;
            float speed = mem.F32(node + VN.speed);
            if (0.0f >= speed || 0.0f >= mem.F32(node + VN.lookAhead))                          // 004c706f..004c7078
                mem.I16(node + VN_nextIdx) = -1;
            if (mem.I16(node + VN_nextIdx) < 0)
            {
                if (0.0f >= speed)
                    mem.F32(node + VN.speed) = 1.0f;
                if (0.0f >= mem.F32(node + VN.lookAhead))
                    mem.F32(node + VN.lookAhead) = 1.0f;
                mem.F32(node + VN_t) = 1.0f;
            }
        }
        for (short i = 0; i < count; ++i)                                                       // 004c70c1
        {
            uint start = VP_GetNode(i);
            if ((mem.U8(start + VN.flags) & VN_FLAG_SPLINE_START) == 0 || mem.I16(start + VN_prevIdx) >= 0)
                continue;
            float total = 0.0f;
            uint node = start;
            for (short next = mem.I16(start + VN_nextIdx); next >= 0; next = mem.I16(node + VN_nextIdx))   // 004c70f0
            {
                float length = mem.F32(node + VN_length);
                node = VP_GetNode(next);
                total = length + total;
            }
            node = start;
            if (mem.I16(start + VN_nextIdx) >= 0)
            {
                float inverse = 1.0f / total;                                                   // 004c711b
                float travelled = 0.0f;
                uint at = start;
                do
                {
                    mem.F32(node + VN_t) = inverse * travelled;                                 // 004c7122
                    float length = mem.F32(node + VN_length);
                    node = VP_GetNode(mem.I16(at + VN_nextIdx));
                    at = node;
                    travelled = length + travelled;
                }
                while (mem.I16(node + VN_nextIdx) >= 0);
            }
            mem.F32(node + VN_t) = 1.0f;                                                        // 004c7152
        }
    }

    /// <summary>x - floor(x + 0.5) (the inlined floorf of t6mp 004c6f44..004c6f87: round to nearest through 2^23, then one
    /// less when that rounded up): the fraction of a turn wrapped into [-0.5, 0.5).</summary>
    static float VehNodeWrapTurns(float turns) => turns - MathF.Floor(turns + 0.5f);

    // ===== t6mp 008678e0 / 00867b20 / 00867c40 / 00867a00: VP_CalcNodeSpeed / LookAhead / Radius / Tension(index) =====
    // (server 00619030 / 00619270 / 00619390 / 00619150). One body per member: a node whose map gave the value keeps
    // it. Else the chain is walked back (the lengths of the nodes passed are summed, the node itself excluded) to the
    // first node holding a value, and forward from the node itself (summing the lengths left behind) to the first one
    // holding a value; "holding" is >= 0 for speed and tension, > 0 for lookahead and radius. Neither: 0; one: that
    // value; both: the value behind + (the value ahead - it) * distance behind / (distance behind + ahead), 0 when
    // that distance is not positive. A walk stops at the chain's end, when it would return to the node, and after
    // s_numNodes steps.
    float VP_CalcNodeValue(short index, int hasFlag, int member, bool zeroIsSet)
    {
        uint self = VP_GetNode(index);
        if ((mem.I32(self + VN.flags) & hasFlag) != 0)
            return mem.F32(self + (uint)member);
        int count = VehNumNodes;
        float behind = -1.0f, ahead = -1.0f, distBehind = 0.0f, distAhead = 0.0f;
        short at = mem.I16(self + VN_prevIdx);
        if (at >= 0 && 0 < count)
        {
            uint node = VP_GetNode(at);
            for (short steps = 0; ;)
            {
                float value = mem.F32(node + (uint)member);
                distBehind += mem.F32(node + VN_length);
                ++steps;
                if (zeroIsSet ? value >= 0.0f : value > 0.0f)
                {
                    behind = value;
                    break;
                }
                at = mem.I16(node + VN_prevIdx);
                if (at < 0 || at == index)
                    break;
                node = VP_GetNode(at);
                if (steps >= count)
                    break;
            }
        }
        if (0 < count)
        {
            uint node = self;
            for (short steps = 0; ;)
            {
                float value = mem.F32(node + (uint)member);
                ++steps;
                if (zeroIsSet ? value >= 0.0f : value > 0.0f)
                {
                    ahead = value;
                    break;
                }
                at = mem.I16(node + VN_nextIdx);
                if (at < 0 || at == index)
                    break;
                distAhead += mem.F32(node + VN_length);
                node = VP_GetNode(at);
                if (steps >= count)
                    break;
            }
        }
        if (0.0f > behind)                                                                      // 008679b9
            return 0.0f > ahead ? 0.0f : ahead;
        if (0.0f > ahead)                                                                       // 008679ca
            return behind;
        float total = distAhead + distBehind;                                                   // 008679d5
        if (0.0f >= total)
            return 0.0f;
        return distBehind / total * (ahead - behind) + behind;
    }

    bool VehNodeAnglesInvalid(uint node) =>
        mem.F32(node + VN.angles) == VehicleNodeInvalidAngle && mem.F32(node + VN.angles + 4) == VehicleNodeInvalidAngle
        && mem.F32(node + VN.angles + 8) == VehicleNodeInvalidAngle;

    // ===== t6mp 00867d60: VP_CalcNodeAngles(index, out angles) (server 006194b0) =====
    // A node with angles keeps them. Else the chain is walked as in VP_CalcNodeValue for the nearest nodes with angles
    // behind and ahead: neither is (0, 0, 0); one: its angles; both: the angles behind plus the shortest turn to the
    // ones ahead times distance behind / (distance behind + ahead), (0, 0, 0) when that distance is not positive.
    void VP_CalcNodeAngles(short index, Span<float> angles)
    {
        uint self = VP_GetNode(index);
        if (!VehNodeAnglesInvalid(self))                                                        // 00867d8e..00867dc1
        {
            angles[0] = mem.F32(self + VN.angles);
            angles[1] = mem.F32(self + VN.angles + 4);
            angles[2] = mem.F32(self + VN.angles + 8);
            return;
        }
        int count = VehNumNodes;
        Span<float> behind = [VehicleNodeInvalidAngle, VehicleNodeInvalidAngle, VehicleNodeInvalidAngle];
        Span<float> ahead = [VehicleNodeInvalidAngle, VehicleNodeInvalidAngle, VehicleNodeInvalidAngle];
        float distBehind = 0.0f, distAhead = 0.0f;
        short at = mem.I16(self + VN_prevIdx);
        if (at >= 0 && 0 < count)
        {
            uint node = VP_GetNode(at);
            for (short steps = 0; ;)                                                            // 00867e30
            {
                distBehind += mem.F32(node + VN_length);
                ++steps;
                if (!VehNodeAnglesInvalid(node))
                {
                    behind[0] = mem.F32(node + VN.angles);                                      // 00867e8a
                    behind[1] = mem.F32(node + VN.angles + 4);
                    behind[2] = mem.F32(node + VN.angles + 8);
                    break;
                }
                at = mem.I16(node + VN_prevIdx);
                if (at < 0 || at == index)
                    break;
                node = VP_GetNode(at);
                if (steps >= count)
                    break;
            }
        }
        if (0 < count)
        {
            uint node = self;
            for (short steps = 0; ;)                                                            // 00867eb6
            {
                ++steps;
                if (!VehNodeAnglesInvalid(node))
                {
                    ahead[0] = mem.F32(node + VN.angles);                                       // 00867f1c
                    ahead[1] = mem.F32(node + VN.angles + 4);
                    ahead[2] = mem.F32(node + VN.angles + 8);
                    break;
                }
                at = mem.I16(node + VN_nextIdx);
                if (at < 0 || at == index)
                    break;
                distAhead = mem.F32(node + VN_length) + distAhead;
                node = VP_GetNode(at);
                if (steps >= count)
                    break;
            }
        }
        bool behindInvalid = behind[0] == VehicleNodeInvalidAngle && behind[1] == VehicleNodeInvalidAngle && behind[2] == VehicleNodeInvalidAngle;
        bool aheadInvalid = ahead[0] == VehicleNodeInvalidAngle && ahead[1] == VehicleNodeInvalidAngle && ahead[2] == VehicleNodeInvalidAngle;
        if (behindInvalid)
        {
            if (aheadInvalid)
                angles.Clear();                                                                 // 00867f82
            else
                ahead.CopyTo(angles);                                                           // 00867fc1
            return;
        }
        if (aheadInvalid)
        {
            behind.CopyTo(angles);                                                              // 00867ffa
            return;
        }
        float total = distAhead + distBehind;                                                   // 0086801c
        if (0.0f >= total)
        {
            angles.Clear();
            return;
        }
        float fraction = distBehind / total;                                                    // 0086806e
        for (int k = 0; k < 3; ++k)                                                             // 00868044..008681be
            angles[k] = VehNodeWrapTurns((ahead[k] - behind[k]) * (1.0f / 360.0f)) * 360.0f * fraction + behind[k];
    }

    // ===== t6mp 004dd9c0: G_ConnectVehiclePaths() (server 0061c9e0) =====
    // The links of the path-node graph. Each path node (spawnflag 2): the values the map did not give are -1, then a
    // speed that is not positive is 1760 (100 mph), a radius 200, a lookahead radius * 2 * 0.8 (200 when that is not
    // positive either); its links are counted from 0. Against every OTHER path node B a link A -> B is added when A's
    // target or target2 is B's targetname, and one more when B's target or target2 is A's targetname: the node B, the
    // distance, the unit direction. Link numbers start at 1; a node's firstLink is the number of its first link.
    internal void G_ConnectVehiclePaths()
    {
        MapVehicleNodes();
        short links = 0;
        mem.I16(VehNumNodeLinksAddress) = 0;                                                    // 004dd9cd
        int count = VehNumNodes;
        for (short i = 0; i < count; ++i)                                                       // 004dda10
        {
            uint a = VP_GetNode(i);
            int flags = mem.I32(a + VN.flags);
            if ((flags & VN_FLAG_PATH_NODE) == 0)
                continue;
            if ((flags & VN_FLAG_HAS_SPEED) == 0)
                mem.F32(a + VN.speed) = -1.0f;
            if ((flags & VN_FLAG_HAS_LOOKAHEAD) == 0)
                mem.F32(a + VN.lookAhead) = -1.0f;
            if ((flags & VN_FLAG_HAS_RADIUS) == 0)
                mem.F32(a + VN.radius) = -1.0f;
            mem.I16(a + VN_numLinks) = 0;                                                       // 004dda49
            if (0.0f >= mem.F32(a + VN.speed))
                mem.F32(a + VN.speed) = 1760.0f;                                                // 004dda4f (00bce1b8)
            if (0.0f >= mem.F32(a + VN.radius))
                mem.F32(a + VN.radius) = 200.0f;                                                // 004dda62 (00c5218c)
            if (0.0f >= mem.F32(a + VN.lookAhead))
            {
                float lookAhead = mem.F32(a + VN.radius) * 2.0f * 0.8f;                         // 004dda6d..004dda7a
                mem.F32(a + VN.lookAhead) = lookAhead;
                if (0.0f >= lookAhead)
                    mem.F32(a + VN.lookAhead) = 200.0f;
            }
            for (short j = 0; j < count; ++j)                                                   // 004ddaa0
            {
                uint b = VP_GetNode(j);
                if ((mem.U8(b + VN.flags) & VN_FLAG_PATH_NODE) == 0 || b == a)
                    continue;
                ushort bName = mem.U16(b + VN.name);
                if (bName != 0 && (mem.U16(a + VN.target) == bName || mem.U16(a + VN.target2) == bName))
                    VehAddNodeLink(a, b, ref links);                                            // 004ddad5
                ushort aName = mem.U16(a + VN.name);
                if (aName != 0 && (mem.U16(b + VN.target) == aName || mem.U16(b + VN.target2) == aName))
                    VehAddNodeLink(a, b, ref links);                                            // 004ddbc8
            }
        }
        mem.I16(VehNumNodeLinksAddress) = links;                                                // 004ddcc8
    }

    // 004ddad5..004ddba6 (and its twin 004ddbc8..004ddc9a): the next link number; the node's first link when it has
    // none; the link { b's index, |b - a|, the unit vector (b - a) }. Retail does not test the 2000 links of the array.
    void VehAddNodeLink(uint a, uint b, ref short links)
    {
        ++links;
        if (links >= VehMaxNodeLinks)
            throw Trap(0x004ddb24, $"G_ConnectVehiclePaths: link {links} is past s_node_links[{VehMaxNodeLinks}] (retail writes on into s_avoidNodes)");
        short numLinks = mem.I16(a + VN_numLinks);
        if (numLinks == 0)
            mem.I16(a + VN_firstLink) = links;
        mem.I16(a + VN_numLinks) = (short)(numLinks + 1);
        float dx = mem.F32(b + VN.origin) - mem.F32(a + VN.origin);
        float dy = mem.F32(b + VN.origin + 4) - mem.F32(a + VN.origin + 4);
        float dz = mem.F32(b + VN.origin + 8) - mem.F32(a + VN.origin + 8);
        uint link = VehNodeLinkAt(links);
        mem.I16(link + VNL_nextIdx) = mem.I16(b + VN.index);
        float length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        mem.F32(link + VNL_length) = length;
        float divisor = -length >= 0.0f ? 1.0f : length;                                        // 004ddb6e..004ddb79
        float scale = 1.0f / divisor;
        mem.F32(link + VNL_dir) = scale * dx;
        mem.F32(link + VNL_dir + 4) = scale * dy;
        mem.F32(link + VNL_dir + 8) = dz * scale;
    }

    // ===== t6mp 005dc600: G_FreeVehiclePaths() (server 0061c320), the nodes' part =====
    // Every node releases its script object (class 3: Scr_FreeEntityNum 004a0c00) and its five strings (Scr_SetString
    // 0045c740 with 0); no nodes, no links, no avoid nodes. The height patches that follow in the retail body are
    // G_FreeHeliHeightPatches (GVehicleHeightLock.cs).
    void G_FreeVehiclePaths()
    {
        int count = VehNumNodes;
        for (short i = 0; i < count; ++i)
        {
            uint node = VP_GetNode(i);
            GscVariable.Scr_FreeEntityNum(inst, mem.I16(node + VN.index), 3);                   // 005dc628
            sl.Scr_SetString(ref mem.U16(node + VN.name), 0);
            sl.Scr_SetString(ref mem.U16(node + VN.target), 0);
            sl.Scr_SetString(ref mem.U16(node + VN.target2), 0);
            sl.Scr_SetString(ref mem.U16(node + VN.script_linkname), 0);
            sl.Scr_SetString(ref mem.U16(node + VN.script_noteworthy), 0);
        }
        if (vehNodesMapped_)
        {
            mem.I16(VehNumNodesAddress) = 0;                                                    // 005dc674
            mem.I16(VehNumNodeLinksAddress) = 0;                                                // 005dc67b
        }
        if (vehAvoidNodesMapped_)
            mem.I32(VehNumAvoidNodesAddress) = 0;                                               // 005dc681
    }

    // ---- the node object (script class 3) ----

    /// <summary>Scr_AddObject(Scr_GetEntityId(inst, node->index, 3, 0)).</summary>
    void Scr_AddVehicleNode(uint node) =>
        GscVm.Scr_AddObject(inst, GscVariable.Scr_GetEntityId(inst, mem.I16(node + VN.index), 3, 0));

    // ===== t6mp 006c9830 (Scr_GetObjectField 0053d270, classnum 3): GScr_GetVehicleNodeField(index, field) =====
    // GScr_GetGenericField (006af070) of the vn_fields entry over &s_nodes[index]; no field has a getter and nothing
    // tests the index.
    void Scr_GetVehicleNodeField(int index, int offset)
    {
        T6FieldEntry f = GameFields.VehicleNodeFields[offset];
        Scr_GetGenericField(VP_GetNode(index), (fieldtype_t)f.Words[3], (int)f.Words[1], 0);
    }

    /// <summary>The vn_fields entry named by parameter 1 (class 3's field map holds the index into the table): null when
    /// the key is no node field. A field that is not a string is the parameter error "key is not internally a string".</summary>
    T6FieldEntry? VehicleNodeKeyField()
    {
        uint keyString = GscVm.Scr_GetConstString(inst, 1);                                     // 0054e990
        string key = keyString == 0 ? "" : S(sl.SL_ConvertToString((ushort)keyString));
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, key, true);
        int index = GscVariable.Scr_GetOffset(inst, 3, canonical);                              // 0051ada0
        if (index < 0)
            return null;
        T6FieldEntry field = GameFields.VehicleNodeFields[index];
        if ((fieldtype_t)field.Words[3] != fieldtype_t.F_STRING)
            GscVm.Scr_ParamError(inst, 1, "key is not internally a string");                    // 00645aa0
        return field;
    }

    // ===== t6mp 005e21a0: GScr_GetVehicleNode (server 0061e100): getvehiclenode(value, key) =====
    // The one node whose string field `key` is the constant string `value`; a second match is the script error
    // "GetVehicleNode used with more than one node"; a key that is no node field, or no match, pushes nothing.
    void GScr_GetVehicleNode()
    {
        uint value = GscVm.Scr_GetConstString(inst, 0);                                         // 005e21a5 004c8ba0
        if (VehicleNodeKeyField() is not { } field)
            return;
        uint found = 0;
        int count = VehNumNodes;
        for (short i = 0; i < count; ++i)
        {
            uint node = VP_GetNode(i);
            uint s = mem.U16(node + field.Words[1]);
            if (s == 0 || s != value)
                continue;
            if (found != 0)
                GscVm.Scr_Error(inst, "GetVehicleNode used with more than one node", false);    // 005e2231
            found = node;
        }
        if (found != 0)
            Scr_AddVehicleNode(found);                                                          // 005e224a..005e2259
    }

    // ===== t6mp 004648a0: GScr_GetVehicleNodeArray (server 0061e240): getvehiclenodearray(value, key) =====
    // An array of every node whose string field `key` is `value`; a key that is no node field pushes nothing.
    void GScr_GetVehicleNodeArray()
    {
        uint value = GscVm.Scr_GetConstString(inst, 0);
        if (VehicleNodeKeyField() is not { } field)
            return;
        GscVm.Scr_MakeArray(inst);                                                              // 004648f3
        for (int i = 0; i < VehNumNodes; ++i)                                                   // the count is re-read each pass (0046493d)
        {
            uint node = VP_GetNode(i);
            uint s = mem.U16(node + field.Words[1]);
            if (s == 0 || s != value)
                continue;
            Scr_AddVehicleNode(node);
            GscVm.Scr_AddArray(inst);                                                           // 00464935 00502320
        }
    }

    // ===== t6mp 00615080: GScr_GetAllVehicleNodes (server 0061e350): getallvehiclenodes() =====
    void GScr_GetAllVehicleNodes()
    {
        GscVm.Scr_MakeArray(inst);
        for (short i = 0; i < VehNumNodes; ++i)
        {
            Scr_AddVehicleNode(VP_GetNode(i));
            GscVm.Scr_AddArray(inst);
        }
    }

    /// <summary>The node index of a vehicle-node object parameter (Scr_GetEntityRef 005a59a0, classnum 3); another object
    /// is the parameter error "Not a vehicle node" and index -1.</summary>
    short VehicleNodeParam(uint param)
    {
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, param);
        if (entref.classnum == 3)
            return (short)entref.entnum;
        GscVm.Scr_ParamError(inst, param, "Not a vehicle node");
        return -1;
    }

    // ===== t6mp 0058e970: GScr_SetVehicleNodeEnabled (server 0061e650): setvehiclenodeenabled(node, enabled) =====
    // Script errors: "Invalid vehicle node passed into SetVehicleNodeEnabled" for an index outside the nodes, and
    // "SetVehicleNodeEnabled must be called on a vehicle path node with the path node flag enabled" for a spline node.
    // enabled clears flag 0x100000, else sets it.
    void GScr_SetVehicleNodeEnabled()
    {
        short index = VehicleNodeParam(0);
        int enabled = GscVm.Scr_GetInt(inst, 1);                                                // 0058e9ac 004e5920
        if (index < 0 || index >= VehNumNodes)
            GscVm.Scr_Error(inst, "Invalid vehicle node passed into SetVehicleNodeEnabled", false);
        uint node = VP_GetNode(index);
        if ((mem.U8(node + VN.flags) & VN_FLAG_PATH_NODE) == 0)
            GscVm.Scr_Error(inst, "SetVehicleNodeEnabled must be called on a vehicle path node with the path node flag enabled", false);
        if (enabled != 0)
            mem.I32(node + VN.flags) &= ~VN_FLAG_DISABLED;                                      // 0058ea00
        else
            mem.I32(node + VN.flags) |= VN_FLAG_DISABLED;                                       // 0058ea0c
    }

    /// <summary>TEST SEAM (the hud rig runs no G_InitGame): the level's info_vehicle_node(_rotate) map entities through
    /// G_ParseSpawnVars and SP_info_vehicle_node as G_SpawnEntitiesFromString / G_CallSpawn hand them over, then the
    /// spline setup and the path links of G_InitGame. The number of nodes.</summary>
    internal int TestSpawnVehicleNodes()
    {
        G_FreeVehiclePaths();
        G_ResetEntityParsePoint();
        while (G_ParseSpawnVars())
        {
            G_SpawnString("classname", "", out string? classname);
            if (classname == "info_vehicle_node")
                SP_info_vehicle_node(rotate: false, noName: false);
            else if (classname == "info_vehicle_node_rotate")
                SP_info_vehicle_node(rotate: true, noName: false);
        }
        G_ResetEntityParsePoint();
        G_SetupVehiclePaths(restart: false);
        return VehNumNodes;
    }

    /// <summary>TEST SEAM: one synthetic node from key / value pairs (SP_info_vehicle_node on those spawn vars). Its index.</summary>
    internal int TestSpawnVehicleNode(bool rotate, params (string Key, string Value)[] vars)
    {
        TestSetSpawnVars(vars);
        try
        {
            SP_info_vehicle_node(rotate, noName: false);
            return VehNumNodes - 1;
        }
        finally
        {
            TestClearSpawnVars();
        }
    }

    /// <summary>TEST SEAM: G_FreeVehiclePaths, then nothing spawned.</summary>
    internal void TestFreeVehiclePaths() => G_FreeVehiclePaths();

    /// <summary>TEST SEAM: the G_InitGame call (spline setup, then the path links on a first load).</summary>
    internal void TestSetupVehiclePaths(bool restart) => G_SetupVehiclePaths(restart);
}
