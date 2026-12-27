using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Pathnode layout and lifetime pins: `BlackOps2CSharpTests hud <install> mp_raid pathnodes`.
//   * the node struct (pathnode_t) is 0x90 bytes (Path_Shutdown 00597778 steps by 0x90; the node arrays are indexed with that
//     stride), its dynamic part starts at 0x44 and its transient part at 0x74; the node type is the first dword
//     (Scr_GetObjectField's type getter 00658a00 reads [node + 0]);
//   * the node field table of class 2 (t6mp 00d51a70): name, offset, size, type -- the offsets the node object getters and the
//     spawn-var setter use;
//   * Path_Shutdown (a map restart's G_ShutdownGame) returns the count of nodes in use to 0, so the next G_InitGame spawns its
//     nodes from the first one (the regression: a restart kept counting, spawned nodes past the static range and the node
//     getters read float bit patterns as node types).
// ============================================================================

internal static class GPathNodeTests
{
    [HudSuite("pathnodes")]
    static void PathNodes(T6HudRig rig)
    {
        rig.CheckEqual(L.pathnode_t.Size, 0x90, "pathnode_t size");
        rig.CheckEqual(L.pathnode_t.constant, 0, "pathnode_t.constant");
        rig.CheckEqual(L.pathnode_t.dynamic, 0x44, "pathnode_t.dynamic");
        rig.CheckEqual(L.pathnode_t.transient, 0x74, "pathnode_t.transient");
        rig.CheckEqual(L.pathnode_constant_t.type, 0, "pathnode_constant_t.type is the first dword");

        // name -> (offset, size, field type, bit mask, getter) of GameFields.PathnodeFields (t6mp 00d51a70)
        (string name, uint offset, uint size, uint type, uint bits, uint getter)[] expected =
        [
            ("targetname", 0x8, 2, 5, 0, 0), ("target", 0xe, 2, 5, 0, 0), ("animscript", 0x10, 2, 5, 0, 0),
            ("script_linkname", 0xa, 2, 5, 0, 0), ("script_noteworthy", 0xc, 2, 5, 0, 0), ("origin", 0x18, 0xc, 6, 0, 0),
            ("angles", 0x24, 4, 0xf, 0, 0), ("radius", 0x30, 4, 3, 0, 0), ("minusedistsq", 0x34, 4, 3, 0, 0),
            ("spawnflags", 0x4, 4, 0, 0, 0), ("type", 0x0, 4, 0, 0, 0x658a00), ("suspended", 0x4, 4, 0x13, 0x10000, 0),
        ];
        rig.CheckEqual(GameFields.PathnodeFields.Length, expected.Length, "node field count");
        for (int i = 0; i < expected.Length && i < GameFields.PathnodeFields.Length; ++i)
        {
            T6FieldEntry f = GameFields.PathnodeFields[i];
            var e = expected[i];
            rig.CheckEqual(f.Name, e.name, $"node field {i} name");
            rig.CheckEqual(f.Words[1], e.offset, $"node field {e.name} offset");
            rig.CheckEqual(f.Words[2], e.size, $"node field {e.name} size");
            rig.CheckEqual(f.Words[3], e.type, $"node field {e.name} type");
            rig.CheckEqual(f.Words[4], e.bits, $"node field {e.name} bit mask");
            rig.CheckEqual(f.Words[5], e.getter, $"node field {e.name} getter");
        }

        // Path_Shutdown returns the count of nodes in use to 0
        T6ServerGame g = rig.Game;
        g.PathNodesInUse = 5;
        g.Path_Shutdown();
        rig.CheckEqual(g.PathNodesInUse, 0, "Path_Shutdown resets the nodes in use");
    }
}
