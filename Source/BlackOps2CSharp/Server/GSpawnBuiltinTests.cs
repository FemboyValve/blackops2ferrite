using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The spawn builtins through the VM's parameter stack (parameter 0 on top, outparamcount set), the way scripts call them:
// `BlackOps2CSharpTests hud <install> mp_raid spawnbuiltins`. The state they leave is what the oracle cases
// (GSpawnTests.cs, against t6mp in unicorn) prove; this suite proves the parameter handling, the registration under the
// t6mp handler addresses and the script errors.
// ============================================================================

internal static class GSpawnBuiltinTests
{
    static T6HudRig.Result Call(T6HudRig rig, uint address, Action<GscInstance> pushBottomUp, int count)
    {
        GscInstance inst = rig.Inst;
        scrVmPub_t vm = inst.gScrVmPub;
        int bottom = vm.top;
        pushBottomUp(inst);
        vm.outparamcount = (uint)count;
        vm.inparamcount = 0;
        string result;
        string? error = null;
        try
        {
            GscNatives.Function(address)(inst);
            result = vm.inparamcount >= 1 ? rig.Format(inst.vmValues[vm.top]) : "none";
        }
        catch (GscScriptErrorException)
        {
            result = "";
            error = inst.gScrVarPub.error_message ?? "";
        }
        if (vm.outparamcount != 0)
            GscVm.Scr_ClearOutParams(inst);
        while (vm.top > bottom)
        {
            GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
            --vm.top;
        }
        vm.inparamcount = 0;
        inst.gScrVarPub.error_message = null;
        inst.gScrVarPub.error_index = 0;
        vm.terminal_error = false;
        return new T6HudRig.Result(result, error, 0);
    }

    static void PushInt(GscInstance inst, int v) => GscVm.Scr_AddInt(inst, v);
    static void PushFloat(GscInstance inst, float v) => GscVm.Scr_AddFloat(inst, v);
    static void PushString(GscInstance inst, string v) => GscVm.Scr_AddString(inst, System.Text.Encoding.Latin1.GetBytes(v));
    static void PushVector(GscInstance inst, float x, float y, float z) => GscVm.Scr_AddVector(inst, [x, y, z]);
    static void PushEntity(GscInstance inst, int entnum) =>
        GscVm.Scr_AddObject(inst, GscVariable.Scr_GetEntityId(inst, entnum, 0, 0));

    static uint SpawnPoint(int index, int field) => SS.Base + (uint)(SS.SpawnPoints + index * SS.SpawnPointStride + field);
    static uint Influencer(int index, int field) => SS.Base + (uint)(SS.Influencers + index * SS.InfluencerStride + field);

    [HudSuite("spawnbuiltins")]
    static void SpawnBuiltins(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.SpawnTestDvars = new Dictionary<string, double>
        {
            ["com_maxclients"] = 4, ["spawnsystem_allow_culling"] = 0, ["spawnsystem_friend_influencer_stacking"] = 0,
            ["spawnsystem_enemy_influencer_stacking"] = 1, ["spawnsystem_enemy_spawned_influencer_stacking"] = 0,
            ["spawnsystem_allow_non_team_spawns"] = 0, ["spawnsystem_badspawn_force_record"] = 0, ["spawnsystem_danger_time"] = 1000,
            ["spawnsystem_score_cull_time_max"] = 1000, ["spawnsystem_score_cull_time_min"] = 200, ["spawnsystem_score_cull_percent"] = 50,
            ["spawnsystem_score_cull_min_points"] = 12, ["spawnsystem_demo_max_written"] = 0, ["spawnsystem_old_vis_mask"] = 0,
            ["spawnsystem_sight_check_max_distance"] = 2600, ["spawnsystem_sight_height_offset"] = 65,
        };
        rig.Inst.gScrVmPub.debugCode = true;   // a builtin called outside a running thread: its script errors throw back to the test
        g.SpawnSystem_Init(false);
        g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 2000f]);   // the rig does not run SV_SpawnServer: build the entity sector tree the telefrag scan walks
        g.mem.Clear(T6GameMemory.Ent(20), 4 * T6GameMemory.GENTITY_SIZE);
        rig.ConnectPlayer(0, 1);
        // three spawn point entities 20..22 at x = 300, -100, 100
        float[] xs = [300.0f, -100.0f, 100.0f];
        for (int i = 0; i < 3; ++i)
        {
            uint e = T6GameMemory.Ent(20 + i);
            g.mem.I32(e + GE.s_number) = 20 + i;
            g.mem.F32(e + GE.r_currentOrigin) = xs[i];
            g.mem.F32(e + GE.r_currentOrigin + 4) = 10.0f * i;
            g.mem.F32(e + GE.r_currentAngles + 4) = 90.0f;
        }
        if (g.level_num_entities < 23)
            g.level_num_entities = 23;

        // setspawnpointrandomvariation (t6mp 006aaa40): reads the float, pushes nothing
        rig.CheckResult(rig.CallFn(0x006aaa40, 5.0f), "none", "setspawnpointrandomvariation");
        // addspawnpoints("allies", [ent20, ent21, ent22]): parameter 1 is the array (pushed first)
        var r = Call(rig, 0x00504aa0, inst =>
        {
            GscVm.Scr_MakeArray(inst);
            for (int i = 0; i < 3; ++i)
            {
                PushEntity(inst, 20 + i);
                GscVm.Scr_AddArray(inst);
            }
            PushString(inst, "allies");
        }, 2);
        rig.CheckResult(r, "none", "addspawnpoints");
        rig.CheckEqual(g.mem.I32(SS.Base + (uint)SS.spawnPointCount), 3, "spawn point count");
        // sorted along X: -100 (ent 21), 100 (ent 22), 300 (ent 20); the ids follow the order
        rig.CheckEqual(g.mem.I32(SpawnPoint(0, SS.SP_entNum)), 21, "sorted point 0 is ent 21");
        rig.CheckEqual(g.mem.I32(SpawnPoint(1, SS.SP_entNum)), 22, "sorted point 1 is ent 22");
        rig.CheckEqual(g.mem.I32(SpawnPoint(2, SS.SP_id)), 2, "sorted point 2 id");
        rig.CheckEqual(g.mem.I32(SpawnPoint(0, SS.SP_teamMask)), 1 << 1, "allies bit");
        // a non-entity element is the script error
        r = Call(rig, 0x00504aa0, inst =>
        {
            GscVm.Scr_MakeArray(inst);
            PushInt(inst, 5);
            GscVm.Scr_AddArray(inst);
            PushString(inst, "axis");
        }, 2);
        rig.CheckEqual(r.Error, "contents of spawnpoints array must be entities", "addspawnpoints non-entity");
        // setspawnpointsbaseweight(allies mask, origin, 180, 50): every point faces within 180 degrees -> baseWeight 50
        rig.CheckResult(Call(rig, 0x004143d0, inst =>
        {
            PushFloat(inst, 50.0f); PushFloat(inst, 180.0f); PushVector(inst, 0, 0, 0); PushInt(inst, 1 << 1);
        }, 4), "none", "setspawnpointsbaseweight");
        rig.CheckEqual(g.mem.F32(SpawnPoint(0, SS.SP_baseWeight + 4)), 50.0f, "baseWeight[allies]");
        rig.CheckEqual(g.mem.F32(SpawnPoint(0, SS.SP_baseWeight)), 0.0f, "baseWeight[0] untouched");
        rig.CheckResult(rig.CallFn(0x005a3b40, 1 << 1), "none", "clearspawnpointsbaseweight");
        rig.CheckEqual(g.mem.F32(SpawnPoint(0, SS.SP_baseWeight + 4)), 0.0f, "baseWeight cleared");
        // addsphereinfluencer(type 6 GAME_MODE, origin, radius, score, teamMask, "desc") -> 0, then 1
        r = Call(rig, 0x00446880, inst =>
        {
            PushString(inst, "ctf_flag"); PushInt(inst, 1 << 1); PushFloat(inst, 250.0f); PushFloat(inst, 100.0f); PushVector(inst, -100, 0, 0); PushInt(inst, 6);
        }, 6);
        rig.CheckResult(r, "int:0", "addsphereinfluencer #0");
        r = Call(rig, 0x00446880, inst =>
        {
            PushString(inst, "x"); PushInt(inst, 0); PushFloat(inst, -25.0f); PushFloat(inst, 50.0f); PushVector(inst, 300, 0, 0); PushInt(inst, 0);
        }, 6);
        rig.CheckResult(r, "int:1", "addsphereinfluencer #1");
        rig.CheckEqual(g.mem.I32(SS.Base + (uint)SS.sortedInfluencerCount), 2, "sorted influencer count");
        // type out of range, PLAYER without an entity
        r = Call(rig, 0x00446880, inst =>
        {
            PushString(inst, "x"); PushInt(inst, 0); PushFloat(inst, 1.0f); PushFloat(inst, 50.0f); PushVector(inst, 0, 0, 0); PushInt(inst, 9);
        }, 6);
        rig.CheckEqual(r.Error, "USAGE: addsphereinfluencer type must be a value from 0 to 6\n", "addsphereinfluencer bad type");
        r = Call(rig, 0x00446880, inst =>
        {
            PushString(inst, "x"); PushInt(inst, 0); PushFloat(inst, 1.0f); PushFloat(inst, 50.0f); PushVector(inst, 0, 0, 0); PushInt(inst, 1);
        }, 6);
        rig.CheckEqual(r.Error, "USAGE: addsphereinfluencer type PLAYER can only be called on players\n", "addsphereinfluencer PLAYER needs an entity");
        // enable / teammask / remove, and the errors on a free slot
        rig.CheckResult(rig.CallFn(0x0063d4b0, 1, 0), "none", "enableinfluencer 1 false");
        rig.CheckEqual(g.mem.U8(Influencer(1, SS.IN_active)), (byte)0, "influencer 1 disabled");
        rig.CheckResult(rig.CallFn(0x005c68f0, 1, 0x1e), "none", "setinfluencerteammask");
        rig.CheckEqual(g.mem.I32(Influencer(1, SS.IN_teamMask)), 0x1e, "influencer 1 teammask");
        rig.CheckResult(rig.CallFn(0x006231f0, 1), "none", "removeinfluencer 1");
        rig.CheckEqual(g.mem.I32(SS.Base + (uint)SS.sortedInfluencerCount), 1, "one influencer left");
        rig.CheckEqual(rig.CallFn(0x006231f0, 1).Error, "Trying to remove influencer that does not exist\n", "removeinfluencer free slot");
        rig.CheckEqual(rig.CallFn(0x0063d4b0, 7, 1).Error, "Trying to enable influencer that does not exist\n", "enableinfluencer free slot");
        rig.CheckEqual(rig.CallFn(0x005c68f0, 7, 1).Error, "Trying to set influencer team mask on an influencer that does not exist\n", "setinfluencerteammask free slot");
        // getsortedspawnpoints("allies", "allies", 0, player 0): an array holding the entity of the best point
        g.level_time = 100000;
        r = Call(rig, 0x0057fe40, inst =>
        {
            PushEntity(inst, 0); PushInt(inst, 0); PushString(inst, "allies"); PushString(inst, "allies");
        }, 4);
        rig.Check(r.Error == null && r.Value.StartsWith("object"), "getsortedspawnpoints returns an array: " + r);
        // the best point is ent 22 or 21 or 20; the influencers decide: GAME_MODE influence +100 around x = -100 favours ent 21
        g.mem.I32(SpawnPoint(0, SS.SP_dangerous)) = 0;
        int best = g.SpawnSystem_UpdateSpawnPointsForPlayer(T6GameMemory.Ent(0), 1, 1, 0, true);
        int bestEnt = g.mem.I32(SpawnPoint(g.mem.I32(SS.Base + (uint)(1 * SS.SortedStride + best * 4)), SS.SP_entNum));
        rig.CheckEqual(bestEnt, 21, "the GAME_MODE influencer at x=-100 makes ent 21 the best point");
        // a non-player entity is the parameter error
        r = Call(rig, 0x0057fe40, inst =>
        {
            PushEntity(inst, 21); PushInt(inst, 0); PushString(inst, "allies"); PushString(inst, "allies");
        }, 4);
        rig.CheckEqual(r.Error, "getsortedspawnpoints: Entity must be a player", "getsortedspawnpoints on a non-player entity");
        g.SpawnTestDvars = null;
    }
}
