using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;
using VN = T6.Game.GL.vehicle_node_t;

namespace T6.Game;

// ============================================================================
// hud suite "vehicle-nodes" (BlackOps2CSharpTests hud <install> <map> vehicle-nodes): the vehicle path nodes
// (GVehicleNodes.cs) against the t6mp bodies:
//   - the node field table of class 3 (t6mp 00d51b38) and vehicle_node_t's layout;
//   - SP_info_vehicle_node (004be3c0) / VP_ParseFields (00867520) on synthetic spawn vars: the reset, the parsed
//     fields, the "has" flags, speed in inches per second, the rotate flag, the no-name error;
//   - G_SetupSplinePaths (004c6c20): next / prev, dir, length, angles, the values spread along a chain (VP_CalcNode*
//     008678e0 ...), the rotate node's angles (00867d60), the chain end, t;
//   - G_ConnectVehiclePaths (004dd9c0): the defaults of a path node and its links;
//   - the builtins getvehiclenode (005e21a0), getvehiclenodearray (004648a0), getallvehiclenodes (00615080),
//     setvehiclenodeenabled (0058e970), reconnectvehiclenodes (0062a6b0) and the node object's fields (006c9830);
//   - the level's own info_vehicle_node entities through the same path (the count is printed), and
//     G_FreeVehiclePaths (005dc600).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TEST SEAM: the hud rig allocates the class maps but runs no GScr_LoadScripts: class 3's field map
    /// (GScr_AddFieldsForVehicleNode 00540640) is added once, and the keys file (Scr_AddFields_FastFile("radiant",
    /// "txt") 0048bf18, which VP_ParseFields looks the non-node keys up in) is loaded when no suite has loaded it.</summary>
    internal void TestAddVehicleNodeFields()
    {
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, "targetname", true);
        if (GscVariable.Scr_GetOffset(inst, 3, canonical) < 0)
            GScr_AddFields(GameFields.VehicleNodeFields, 3, 0);
        if (inst.gScrVarPub.fieldBuffer == null)
            Scr_AddFields_FastFile("radiant", "txt");
    }

    /// <summary>TEST SEAM: the value a keys-file field of a node holds, formatted by the rig; "none" when the node object
    /// has no such variable.</summary>
    internal bool TestHasFieldBuffer => inst.gScrVarPub.fieldBuffer != null;

    /// <summary>Calls a node builtin with (value, key) and returns the node indices of what it pushed: one index for a
    /// node object, the elements of an array, null when nothing was pushed; the script error text otherwise.</summary>
    internal static int[]? QueryVehicleNodes(T6HudRig rig, uint address, out string? error, params string[] args)
    {
        var inst = rig.Inst;
        var vm = inst.gScrVmPub;
        int bottom = vm.top;
        error = null;
        var values = new VariableValue[args.Length];
        for (int i = 0; i < args.Length; ++i)
            values[i] = new VariableValue(VAR_STRING, inst.sl.SL_GetString([.. Encoding.Latin1.GetBytes(args[i]), 0], 0, 0xe));
        for (int i = values.Length - 1; i >= 0; --i)
            inst.vmValues[++vm.top] = values[i];
        foreach (VariableValue value in values)
            GscVariable.AddRefToValue(inst, value.type, value.u);                               // the caller's hold (see T6HudRig.Invoke)
        vm.outparamcount = (uint)values.Length;
        vm.inparamcount = 0;
        try
        {
            GscNatives.Function(address)(inst);
            if (vm.inparamcount == 0)
                return null;
            VariableValue top = inst.vmValues[vm.top];
            if (top.type != VAR_POINTER)
                throw new InvalidOperationException($"a node builtin pushed type {top.type}");
            scrVarGlob_t glob = inst.gScrVarGlob;
            if ((glob.objectVariableValue[top.u].w & 0x7f) != VAR_ARRAY)
                return [(int)(glob.objectVariableValue[top.u].u_f_next & 0x3fff)];
            int size = (int)glob.objectVariableValue[top.u].u_f_next;
            var result = new int[size];
            for (uint i = 0; i < size; ++i)
            {
                uint child = GscVariable.FindVariable(inst, top.u, (i + 0xff800000u) & 0xffffff);
                ref ChildVariableValue element = ref glob.childVariableValue[child];
                result[i] = element.type == VAR_POINTER ? (int)(glob.objectVariableValue[element.u].u_f_next & 0x3fff) : -1;
            }
            return result;
        }
        catch (GscScriptErrorException)
        {
            error = inst.gScrVarPub.error_message ?? "";
            return null;
        }
        finally
        {
            if (vm.outparamcount != 0)
                GscVm.Scr_ClearOutParams(inst);
            while (vm.top > bottom)
            {
                GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
                --vm.top;
            }
            vm.inparamcount = 0;
            foreach (VariableValue value in values)
                GscVariable.RemoveRefToValue(inst, value.type, value.u);
            inst.gScrVarPub.error_message = null;
            inst.gScrVarPub.error_index = 0;
            vm.terminal_error = false;
        }
    }
}

internal static class GVehicleNodesTests
{
    static int Field(string name)
    {
        for (int i = 0; i < GameFields.VehicleNodeFields.Length; ++i)
        {
            if (GameFields.VehicleNodeFields[i].Name == name)
                return i;
        }
        throw new ArgumentException(name);
    }

    static string Join(int[]? nodes) => nodes == null ? "none" : "[" + string.Join(",", nodes) + "]";

    [HudSuite("vehicle-nodes")]
    static void Nodes(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var mem = g.mem;
        g.TestAddVehicleNodeFields();
        g.TestFreeVehiclePaths();

        // ---- the layout and the field table (t6mp 00d51b38, stride 0x18: name, constId, ofs, size, type, flag) ----
        rig.CheckEqual(VN.Size, 0x50, "vehicle_node_t is 0x50 bytes (004be3fb lea esi, [ecx + ecx*4]; shl esi, 4)");
        rig.CheckEqual(VN.index, 0xa, "vehicle_node_t.index +0xa (004be409)");
        rig.CheckEqual(VN.flags, 0xc, "vehicle_node_t.flags +0xc");
        rig.CheckEqual(VN.field13_0x38, 0x38, "the spline / path-link union +0x38");
        (string name, uint ofs, uint size, uint type)[] expected =
        [
            ("targetname", 0x0, 2, 5), ("target", 0x2, 2, 5), ("target2", 0x4, 2, 5), ("script_linkname", 0x6, 2, 5),
            ("script_noteworthy", 0x8, 2, 5), ("origin", 0x18, 0xc, 6), ("angles", 0x24, 0xc, 6), ("speed", 0x10, 4, 3),
            ("radius", 0x30, 4, 3), ("lookahead", 0x14, 4, 3), ("tension", 0x34, 4, 3), ("spawnflags", 0xc, 4, 0),
        ];
        rig.CheckEqual(GameFields.VehicleNodeFields.Length, expected.Length, "12 node fields");
        for (int i = 0; i < expected.Length && i < GameFields.VehicleNodeFields.Length; ++i)
        {
            T6FieldEntry f = GameFields.VehicleNodeFields[i];
            rig.CheckEqual((f.Name, f.Words[1], f.Words[2], f.Words[3]), expected[i], $"node field {i}");
        }

        // ---- a spline chain a -> b -> c, the start flagged 4 ----
        int a = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5n_a"), ("target", "l5n_b"),
            ("origin", "0 0 0"), ("speed", "10"), ("spawnflags", "4"), ("script_noteworthy", "l5n_note"));
        int b = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5n_b"), ("target", "l5n_c"),
            ("origin", "100 0 0"));
        int c = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5n_c"), ("origin", "100 300 0"),
            ("speed", "30"), ("lookahead", "50"), ("tension", "0.5"), ("script_noteworthy", "l5n_note"));
        rig.CheckEqual((a, b, c), (0, 1, 2), "the nodes take s_nodes in spawn order");
        rig.CheckEqual(g.VehNumNodes, 3, "s_numNodes");
        uint na = g.VP_GetNode(a), nb = g.VP_GetNode(b), nc = g.VP_GetNode(c);
        rig.CheckEqual(na, 0x024b4c50u, "&s_nodes[0] (t6mp 024b4c50)");
        rig.CheckEqual(nb - na, 0x50u, "the node stride");
        rig.CheckEqual(mem.I16(nb + VN.index), (short)1, "node.index");
        rig.CheckEqual(mem.I32(na + VN.flags), 4 | T6ServerGame.VN_FLAG_HAS_SPEED, "a: spawnflags 4 | has-speed");
        rig.CheckEqual(mem.F32(na + VN.speed), 10.0f * 17.6f, "a: 10 mph is 176 inches per second (004be524)");
        rig.CheckEqual(mem.I32(nb + VN.flags), 0, "b: no value given, no flag");
        rig.CheckEqual((mem.F32(nb + VN.speed), mem.F32(nb + VN.lookAhead), mem.F32(nb + VN.radius), mem.F32(nb + VN.tension)),
            (-1.0f, -1.0f, -1.0f, -1.0f), "b: speed, lookahead, radius, tension are -1 until the setup");
        rig.CheckEqual(mem.F32(nb + VN.angles), 3.1415927f, "b: angles are s_invalidAngles (pi) until the setup");
        rig.CheckEqual(mem.I32(nc + VN.flags), T6ServerGame.VN_FLAG_HAS_SPEED | T6ServerGame.VN_FLAG_HAS_LOOKAHEAD | T6ServerGame.VN_FLAG_HAS_TENSION,
            "c: has-speed | has-lookahead | has-tension");
        rig.CheckEqual((mem.I16(na + VN.field13_0x38), mem.I16(na + VN.field13_0x38 + 2)), ((short)-1, (short)-1), "nextIdx / prevIdx -1 before the setup");
        rig.CheckEqual((mem.F32(nc + VN.origin), mem.F32(nc + VN.origin + 4), mem.F32(nc + VN.origin + 8)), (100.0f, 300.0f, 0.0f), "c: origin");

        g.TestSetupVehiclePaths(restart: false);
        rig.CheckEqual((mem.I16(na + 0x38), mem.I16(na + 0x3a)), ((short)1, (short)-1), "a: next b, no prev");
        rig.CheckEqual((mem.I16(nb + 0x38), mem.I16(nb + 0x3a)), ((short)2, (short)0), "b: next c, prev a");
        rig.CheckEqual((mem.I16(nc + 0x38), mem.I16(nc + 0x3a)), ((short)-1, (short)1), "c: no next, prev b");
        rig.CheckEqual((mem.F32(na + 0x3c), mem.F32(nb + 0x3c), mem.F32(nc + 0x3c)), (100.0f, 300.0f, 300.0f), "length: to the next node, the last one from its previous");
        rig.CheckEqual((mem.F32(na + 0x40), mem.F32(na + 0x44), mem.F32(na + 0x48)), (1.0f, 0.0f, 0.0f), "a: dir +x");
        rig.CheckEqual((mem.F32(nb + 0x40), mem.F32(nb + 0x44), mem.F32(nb + 0x48)), (0.0f, 1.0f, 0.0f), "b: dir +y");
        rig.CheckEqual((mem.F32(nc + 0x40), mem.F32(nc + 0x44), mem.F32(nc + 0x48)), (0.0f, 1.0f, 0.0f), "c: dir from b");
        rig.CheckEqual((mem.F32(na + VN.angles), mem.F32(na + VN.angles + 4), mem.F32(na + VN.angles + 8)), (0.0f, 0.0f, 0.0f), "a: angles of its dir");
        rig.CheckEqual((mem.F32(nb + VN.angles), mem.F32(nb + VN.angles + 4), mem.F32(nb + VN.angles + 8)), (0.0f, 90.0f, 0.0f), "b: yaw 90");
        // speed: a 176 and c 528 given; b is 100 behind a's value and 300 before c's: 176 + (528 - 176) * 100 / 400.
        rig.CheckEqual(mem.F32(nb + VN.speed), 100.0f / 400.0f * (528.0f - 176.0f) + 176.0f, "b: speed interpolated by distance (008679d5)");
        rig.CheckEqual((mem.F32(na + VN.speed), mem.F32(nc + VN.speed)), (176.0f, 528.0f), "a, c: their own speed");
        rig.CheckEqual((mem.F32(na + VN.lookAhead), mem.F32(nb + VN.lookAhead), mem.F32(nc + VN.lookAhead)), (50.0f, 50.0f, 50.0f), "lookahead: the only value, ahead");
        rig.CheckEqual((mem.F32(na + VN.radius), mem.F32(nb + VN.radius), mem.F32(nc + VN.radius)), (0.0f, 0.0f, 0.0f), "radius: none given is 0");
        rig.CheckEqual((mem.F32(na + VN.tension), mem.F32(nb + VN.tension), mem.F32(nc + VN.tension)), (0.5f, 0.5f, 0.5f), "tension: the only value");
        rig.CheckEqual((mem.F32(na + 0x4c), mem.F32(nb + 0x4c), mem.F32(nc + 0x4c)), (0.0f, 1.0f / 400.0f * 100.0f, 1.0f), "t: the fraction of the chain's length (004c7122)");

        // ---- the builtins ----
        int[]? r = T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out string? error, "l5n_b", "targetname");
        rig.CheckEqual(Join(r), "[1]", $"getvehiclenode(\"l5n_b\", \"targetname\") {error}");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out error, "l5n_c", "target");
        rig.CheckEqual(Join(r), "[1]", "getvehiclenode by target");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out error, "l5n_none", "targetname");
        rig.CheckEqual((Join(r), error), ("none", null), "no node of that name: nothing pushed");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out error, "l5n_b", "l5n_nokey");
        rig.CheckEqual((Join(r), error), ("none", null), "a key that is no node field: nothing pushed, no error");
        T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out error, "l5n_b", "origin");
        rig.CheckEqual(error, "key is not internally a string", "a key that is no string field");
        T6ServerGame.QueryVehicleNodes(rig, 0x005e21a0, out error, "l5n_note", "script_noteworthy");
        rig.CheckEqual(error, "GetVehicleNode used with more than one node", "two matches");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x004648a0, out error, "l5n_note", "script_noteworthy");
        rig.CheckEqual(Join(r), "[0,2]", $"getvehiclenodearray {error}");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x004648a0, out error, "l5n_none", "script_noteworthy");
        rig.CheckEqual(Join(r), "[]", "getvehiclenodearray without a match: an empty array");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x004648a0, out error, "l5n_b", "l5n_nokey");
        rig.CheckEqual((Join(r), error), ("none", null), "getvehiclenodearray with a key that is no node field: nothing");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x00615080, out error);
        rig.CheckEqual(Join(r), "[0,1,2]", "getallvehiclenodes");

        // the node object's fields (class 3)
        var objB = new T6HudRig.EntityArg(b, 3);
        var objC = new T6HudRig.EntityArg(c, 3);
        rig.CheckResult(rig.GetField(objB, Field("targetname")), "string:l5n_b", "node.targetname");
        rig.CheckResult(rig.GetField(objB, Field("target")), "string:l5n_c", "node.target");
        rig.CheckResult(rig.GetField(objB, Field("target2")), "none", "an unset string pushes nothing");
        rig.CheckResult(rig.GetField(objC, Field("origin")), "vector:(100, 300, 0)", "node.origin");
        rig.Check(rig.GetField(objB, Field("angles")).Value.StartsWith("vector:(", StringComparison.Ordinal), "node.angles is a vector");
        rig.CheckResult(rig.GetField(objC, Field("speed")), "float:528", "node.speed (inches per second)");
        rig.CheckResult(rig.GetField(objC, Field("lookahead")), "float:50", "node.lookahead");
        rig.CheckResult(rig.GetField(objC, Field("tension")), "float:0.5", "node.tension");
        rig.CheckResult(rig.GetField(new T6HudRig.EntityArg(a, 3), Field("spawnflags")), $"int:{4 | T6ServerGame.VN_FLAG_HAS_SPEED}", "node.spawnflags is the flags word");
        rig.CheckResult(rig.SetField(objB, Field("speed"), 5.0f), "error:vehicle node is read-only", "a node field cannot be set");

        // setvehiclenodeenabled: a spline node is refused; an entity is no node.
        rig.CheckResult(rig.CallFn(0x0058e970, objB, 0), "error:SetVehicleNodeEnabled must be called on a vehicle path node with the path node flag enabled", "a spline node");
        rig.CheckResult(rig.CallFn(0x0058e970, new T6HudRig.EntityArg(0x3fe), 0), "error:Not a vehicle node", "an entity object");

        // ---- a rotate chain: angles given at the ends, the middle interpolated the short way ----
        g.TestFreeVehiclePaths();
        rig.CheckEqual(g.VehNumNodes, 0, "G_FreeVehiclePaths: no nodes");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x00615080, out error);
        rig.CheckEqual(Join(r), "[]", "getallvehiclenodes after the free");
        int r0 = g.TestSpawnVehicleNode(true, ("classname", "info_vehicle_node_rotate"), ("targetname", "l5r_a"), ("target", "l5r_b"),
            ("origin", "0 0 0"), ("angles", "0 350 0"), ("speed", "20"), ("lookahead", "10"));
        int r1 = g.TestSpawnVehicleNode(true, ("classname", "info_vehicle_node_rotate"), ("targetname", "l5r_b"), ("target", "l5r_c"),
            ("origin", "0 0 100"));
        int r2 = g.TestSpawnVehicleNode(true, ("classname", "info_vehicle_node_rotate"), ("targetname", "l5r_c"), ("origin", "0 0 200"),
            ("angles", "0 30 0"));
        uint m0 = g.VP_GetNode(r0), m1 = g.VP_GetNode(r1), m2 = g.VP_GetNode(r2);
        rig.Check((mem.I32(m1 + VN.flags) & T6ServerGame.VN_FLAG_ROTATE) != 0, "an info_vehicle_node_rotate carries flag 0x10000");
        g.TestSetupVehiclePaths(restart: false);
        rig.Check(MathF.Abs(mem.F32(m0 + VN.angles + 4) + 10.0f) < 1e-3f && MathF.Abs(mem.F32(m2 + VN.angles + 4) - 30.0f) < 1e-3f,
            $"a rotate node keeps its angles, wrapped into [-180, 180): yaw {mem.F32(m0 + VN.angles + 4)}, {mem.F32(m2 + VN.angles + 4)}");
        // b: 350 + shortest(30 - 350 = +40) * 100 / 200 = 370, wrapped: 10.
        float mid = mem.F32(m1 + VN.angles + 4);
        rig.Check(MathF.Abs(mid - 10.0f) < 1e-3f, $"the middle rotate node turns the short way: yaw {mid}");
        rig.CheckEqual((mem.F32(m1 + VN.angles), mem.F32(m1 + VN.angles + 8)), (0.0f, 0.0f), "its pitch and roll");
        rig.CheckEqual((mem.F32(m0 + 0x40), mem.F32(m0 + 0x44), mem.F32(m0 + 0x48)), (0.0f, 0.0f, 1.0f), "dir +z");
        // speed 352 at a only -> all 352; lookahead 10 at a only.
        rig.CheckEqual((mem.F32(m1 + VN.speed), mem.F32(m2 + VN.speed)), (352.0f, 352.0f), "the only speed, behind");
        rig.CheckEqual(mem.F32(m2 + VN.lookAhead), 10.0f, "the only lookahead, behind");
        rig.CheckEqual((mem.F32(m0 + 0x4c), mem.F32(m1 + 0x4c), mem.F32(m2 + 0x4c)), (0.0f, 0.0f, 1.0f), "t: no spawnflag 4, only the chain's end is 1");

        // a chain whose node has no speed anywhere ends at once: speed and lookahead 1, no next.
        int lone = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5s_a"), ("target", "l5s_b"), ("origin", "500 0 0"));
        int loneB = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5s_b"), ("origin", "600 0 0"));
        g.TestSetupVehiclePaths(restart: false);
        uint l0 = g.VP_GetNode(lone);
        rig.CheckEqual((mem.I16(l0 + 0x38), mem.F32(l0 + VN.speed), mem.F32(l0 + VN.lookAhead), mem.F32(l0 + 0x4c)), ((short)-1, 1.0f, 1.0f, 1.0f),
            "a node without speed or lookahead ends its chain (004c707a)");
        rig.CheckEqual(mem.I16(g.VP_GetNode(loneB) + 0x3a), (short)lone, "its next node still names it as previous");

        // the no-name error of a spline node; a path node needs no name
        string? thrown = null;
        try { g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("origin", "1 2 3")); }
        catch (T6ComError e) { thrown = e.Message; }
        rig.CheckEqual(thrown, "Vehicle spline path node( 1.000000, 2.000000, 3.000000 ) found with no name\n", "a spline node without a targetname is ERR_DROP");

        // ---- path nodes (spawnflag 2): the defaults and the links ----
        g.TestFreeVehiclePaths();
        int p0 = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5p_a"), ("target", "l5p_b"), ("target2", "l5p_c"),
            ("origin", "0 0 0"), ("spawnflags", "2"));
        int p1 = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5p_b"), ("origin", "30 40 0"), ("spawnflags", "2"),
            ("radius", "50"), ("speed", "5"));
        int p2 = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "l5p_c"), ("target", "l5p_a"), ("origin", "0 0 10"),
            ("spawnflags", "2"));
        int p3 = g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("origin", "0 0 99"), ("spawnflags", "2"));
        g.TestSetupVehiclePaths(restart: false);
        uint q0 = g.VP_GetNode(p0), q1 = g.VP_GetNode(p1), q2 = g.VP_GetNode(p2), q3 = g.VP_GetNode(p3);
        rig.CheckEqual((mem.F32(q0 + VN.speed), mem.F32(q0 + VN.radius), mem.F32(q0 + VN.lookAhead)), (1760.0f, 200.0f, 200.0f * 2.0f * 0.8f),
            "a path node's defaults: 1760, radius 200, lookahead radius * 2 * 0.8");
        rig.CheckEqual((mem.F32(q1 + VN.speed), mem.F32(q1 + VN.radius), mem.F32(q1 + VN.lookAhead)), (88.0f, 50.0f, 50.0f * 2.0f * 0.8f), "the map's speed and radius are kept");
        // a: -> b (a targets b), -> c (a's target2), -> c again (c targets a). b: -> a. c: -> a (c targets a), -> a (a's target2 is c).
        rig.CheckEqual((mem.I16(q0 + 0x38), mem.I16(q0 + 0x3a)), ((short)3, (short)1), "a: 3 links from link 1");
        rig.CheckEqual((mem.I16(q1 + 0x38), mem.I16(q1 + 0x3a)), ((short)1, (short)4), "b: 1 link, link 4");
        rig.CheckEqual((mem.I16(q2 + 0x38), mem.I16(q2 + 0x3a)), ((short)2, (short)5), "c: 2 links from link 5");
        rig.CheckEqual(mem.I16(q3 + 0x38), (short)0, "an unnamed, untargeted path node has no link");
        rig.CheckEqual(g.VehNumNodeLinks, 6, "s_numVehicleNodeLinks is the last link number");
        uint link1 = T6ServerGame.VehNodeLinksAddress + 0x14, link4 = T6ServerGame.VehNodeLinksAddress + 4 * 0x14;
        rig.CheckEqual((mem.I16(link1), mem.F32(link1 + 4)), ((short)p1, 50.0f), "link 1: a -> b, 50 units");
        rig.CheckEqual((mem.F32(link1 + 8), mem.F32(link1 + 12), mem.F32(link1 + 16)), (1.0f / 50.0f * 30.0f, 1.0f / 50.0f * 40.0f, 0.0f), "its unit direction");
        rig.CheckEqual((mem.I16(link4), mem.F32(link4 + 8), mem.F32(link4 + 12)), ((short)p0, 1.0f / 50.0f * -30.0f, 1.0f / 50.0f * -40.0f), "link 4: b -> a");
        rig.CheckEqual((mem.I16(link1 + 0x14), mem.I16(link1 + 0x28)), ((short)p2, (short)p2), "links 2 and 3: a -> c twice");

        var objP = new T6HudRig.EntityArg(p1, 3);
        rig.CheckResult(rig.CallFn(0x0058e970, objP, 0), "none", "setvehiclenodeenabled(node, 0)");
        rig.Check((mem.I32(q1 + VN.flags) & T6ServerGame.VN_FLAG_DISABLED) != 0, "sets flag 0x100000");
        rig.CheckResult(rig.CallFn(0x0058e970, objP, 1), "none", "setvehiclenodeenabled(node, 1)");
        rig.Check((mem.I32(q1 + VN.flags) & T6ServerGame.VN_FLAG_DISABLED) == 0, "clears it");
        rig.CheckResult(rig.CallFn(0x0058e970, new T6HudRig.EntityArg(1500, 3), 1), "error:Invalid vehicle node passed into SetVehicleNodeEnabled", "a node index past s_numNodes");

        // reconnectvehiclenodes: G_SetupSplinePaths(true) leaves the links and the path nodes alone.
        rig.CheckResult(rig.CallFn(0x0062a6b0), "none", "reconnectvehiclenodes");
        rig.CheckEqual((g.VehNumNodeLinks, mem.I16(q0 + 0x38)), (6, (short)3), "the path links are untouched by a reconnect");

        // ---- the level's own nodes ----
        g.TestFreeVehiclePaths();
        if (!g.TestHasFieldBuffer)
            Console.WriteLine("vehicle-nodes: the rig has no keys file loaded (Scr_FindField): the level's nodes are parsed when no node carries a key outside vn_fields");
        int levelNodes;
        try
        {
            levelNodes = g.TestSpawnVehicleNodes();
        }
        catch (GscTrapException e) when (e.Message.Contains("no field buffer"))
        {
            Console.WriteLine($"vehicle-nodes: the level's nodes carry script keys; skipped in the rig ({e.Message})");
            g.TestFreeVehiclePaths();
            return;
        }
        int spline = 0, path = 0, rotate = 0, starts = 0, chainEnds = 0;
        bool consistent = true, unit = true;
        for (int i = 0; i < levelNodes; ++i)
        {
            uint n = g.VP_GetNode(i);
            int flags = mem.I32(n + VN.flags);
            if ((flags & 2) != 0)
            {
                ++path;
                continue;
            }
            ++spline;
            if ((flags & T6ServerGame.VN_FLAG_ROTATE) != 0)
                ++rotate;
            if ((flags & 4) != 0)
                ++starts;
            short next = mem.I16(n + 0x38);
            if (next < 0)
                ++chainEnds;
            else if (next >= levelNodes || mem.U16(g.VP_GetNode(next) + VN.name) != mem.U16(n + VN.target))
                consistent = false;
            float dx = mem.F32(n + 0x40), dy = mem.F32(n + 0x44), dz = mem.F32(n + 0x48);
            if (MathF.Abs(dx * dx + dy * dy + dz * dz - 1.0f) > 1e-4f)
                unit = false;
            if (!(mem.F32(n + VN.speed) > 0.0f) || !(mem.F32(n + VN.lookAhead) > 0.0f))
                consistent = false;
        }
        Console.WriteLine($"vehicle-nodes: the level has {levelNodes} vehicle nodes: {spline} spline ({rotate} rotate, {starts} chain starts, {chainEnds} chain ends), {path} path nodes, {g.VehNumNodeLinks} links");
        rig.Check(levelNodes >= 0 && levelNodes <= T6ServerGame.VehMaxNodes, "the level's nodes fit s_nodes");
        rig.Check(consistent, "every spline node's next is the node its target names, and its speed and lookahead are positive after the setup");
        rig.Check(unit, "every spline node's dir is a unit vector");
        r = T6ServerGame.QueryVehicleNodes(rig, 0x00615080, out error);
        rig.CheckEqual(r?.Length ?? -1, levelNodes, "getallvehiclenodes returns the level's nodes");
        g.TestFreeVehiclePaths();
        rig.CheckEqual((g.VehNumNodes, g.VehNumNodeLinks), (0, 0), "G_FreeVehiclePaths");
    }
}
