using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The spawn system's script builtins, under their t6mp handler addresses (GscBuiltins.g.cs `functions` table) and
// transcribed from the t6mp bodies (the dedicated server's GScr_* in g_scr_main_mp_part01/02.cpp name them).
// getplayerspawnid (00909e90) and setdebugsideswitch are t6mp's shared empty stub and stay lane E's.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterSpawnSystemBuiltins()
    {
        // 006aaa40 setspawnpointrandomvariation(float): t6mp reads the parameter and calls the empty stub 00909e90 with it.
        Fn(0x006aaa40, g => GscVm.Scr_GetFloat(g.inst, 0));
        // 00440b20 clearspawnpoints() -> 005c13e0
        Fn(0x00440b20, g => g.GScr_ClearSpawnPoints());
        Fn(0x00504aa0, g => g.GScr_AddSpawnPoints());
        Fn(0x0057fe40, g => g.GScr_GetSortedSpawnPoints());
        // 005a3b40 clearspawnpointsbaseweight(teammask) -> 005777b0
        Fn(0x005a3b40, g => g.SpawnSystem_ClearPointsBaseWeight(GscVm.Scr_GetInt(g.inst, 0)));
        Fn(0x004143d0, g => g.GScr_SetSpawnPointsBaseWeight());
        Fn(0x00449d10, g => g.GScr_IsSpawnPointVisible());
        Fn(0x00446880, g => g.GScr_AddSphereInfluencer());
        Fn(0x00423540, g => g.GScr_AddCylinderInfluencer());
        Fn(0x006231f0, g => g.GScr_RemoveInfluencer());
        Fn(0x0063d4b0, g => g.GScr_EnableInfluencer());
        Fn(0x005c68f0, g => g.GScr_SetInfluencerTeamMask());
    }

    // ===== t6mp 00443170: Scr_GetEntity(index) =====
    // The entity of an entity-typed parameter (Scr_GetEntityRef); a non-zero class (a hudelem, a vehicle node ...) is the
    // parameter error "not an entity" (0).
    uint SpawnScrGetEntity(uint index)
    {
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, index);
        if (entref.classnum != 0)
        {
            GscVm.Scr_ParamError(inst, index, "not an entity");
            return 0;
        }
        return T6GameMemory.Ent(entref.entnum);
    }

    // ===== t6mp 00504aa0: GScr_AddSpawnPoints(team, entityArray) (server 005e8030) =====
    // Every element of the array (read by index, so a hole is created as undefined and fails the type test) must be an
    // entity: SpawnSystem_AddPoint (more than 199 points is the script error), then SortPoints.
    void GScr_AddSpawnPoints()
    {
        int team = Scr_GetTeam(0);
        uint array = GscVm.Scr_GetObject(inst, 1);
        int count = inst.gScrVarGlob.objectVariableValue[array].u_f_next;
        for (int i = 0; i < count; ++i)
        {
            uint child = GscVariable.GetArrayVariableIndex(inst, array, (uint)i);
            if (!GscVm.Scr_TryGetChildEntity(inst, child, out ushort entnum))
            {
                GscVm.Scr_ParamError(inst, 1, "contents of spawnpoints array must be entities");
                return;
            }
            if (!SpawnSystem_AddPoint(team, T6GameMemory.Ent(entnum)))
                GscVm.Scr_Error(inst, "Adding to many spawn points to spawnpoint system.  Max: 200\n", false);
        }
        SpawnSystem_SortPoints();
    }

    // ===== t6mp 0057fe40: GScr_GetSortedSpawnPoints(point_team, influencer_team, vis_teams_mask [, player [, noArchive]]) (server 005e8250) =====
    // The array holding the entity of the best spawn point for the player.
    void GScr_GetSortedSpawnPoints()
    {
        int pointTeam = Scr_GetTeam(0);
        int influencerTeam = Scr_GetTeam(1);
        bool noArchive = false;
        int visMask = GscVm.Scr_GetInt(inst, 2);
        uint ent = 0;
        if (inst.gScrVmPub.outparamcount >= 4)
        {
            ent = SpawnScrGetEntity(3);
            if (mem.U32(ent + GE.client) == 0)
                GscVm.Scr_ParamError(inst, 3, "getsortedspawnpoints: Entity must be a player");
            if (inst.gScrVmPub.outparamcount == 5)
                noArchive = GscVm.Scr_GetInt(inst, 4) == 1;
        }
        int index = SpawnSystem_UpdateSpawnPointsForPlayer(ent, pointTeam, influencerTeam, visMask, noArchive);
        GscVm.Scr_MakeArray(inst);
        int spawnPoint = mem.I32(SortedArrayAddr(pointTeam) + (uint)(index * 4));       // 00487860
        int entNum = mem.I32(SpawnPointAddr(spawnPoint) + SS.SP_entNum);
        Scr_AddEntity(T6GameMemory.Ent(entNum));
        GscVm.Scr_AddArray(inst);
    }

    // ===== t6mp 004143d0: GScr_SetSpawnPointsBaseWeight(teammask, origin, angle, score) (server 005e7fd0) =====
    void GScr_SetSpawnPointsBaseWeight()
    {
        int teammask = GscVm.Scr_GetInt(inst, 0);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        float angle = (float)GscVm.Scr_GetFloat(inst, 2);
        float score = (float)GscVm.Scr_GetFloat(inst, 3);
        SpawnSystem_SetPointsBaseWeight(teammask, origin, angle, score);
    }

    // ===== t6mp 00449d10: GScr_IsSpawnPointVisible(origin, angles, team, ignoreEntity) (server 005e83d0) =====
    void GScr_IsSpawnPointVisible()
    {
        Span<float> origin = stackalloc float[3];
        Span<float> angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        GscVm.Scr_GetVector(inst, 1, angles);
        int team = Scr_GetTeam(2);
        uint ignore = SpawnScrGetEntity(3);
        if (ignore == 0)
            GscVm.Scr_Error(inst, "USAGE: isspawnpointvisible() ignore player is not a valid entity\n", false);
        int mask = 1 << (team & 0x1f);
        // 00048ab50: the line of sight test; when it fails, the same call in render mode (the debug render, PortOmitted)
        bool visible = SpawnSystem_IsSpawnPointVisible(origin, angles, mask, ignore, false, default, default);
        if (!visible)
            SpawnSystem_IsSpawnPointVisible(origin, angles, mask, ignore, true, default, default);
        GscVm.Scr_AddInt(inst, visible ? 1 : 0);
    }

    // ===== t6mp 008562e0: InfluencerTypeValidation(type, ent, functionName) (server 005e8490) =====
    // PLAYER / WEAPON / SQUAD need a player (client), DOG an actor, VEHICLE a vehicle: else the script error
    // "USAGE: <name> type <TYPE> can only be called on <players|dogs|vehicles>".
    void InfluencerTypeValidation(int type, uint ent, string name)
    {
        switch (type)
        {
            case SS.INFLUENCER_TYPE_PLAYER:
                if (ent == 0 || mem.U32(ent + GE.client) == 0)
                    GscVm.Scr_Error(inst, $"USAGE: {name} type PLAYER can only be called on players\n", false);
                break;
            case SS.INFLUENCER_TYPE_WEAPON:
                if (ent == 0 || mem.U32(ent + GE.client) == 0)
                    GscVm.Scr_Error(inst, $"USAGE: {name} type WEAPON can only be called on players\n", false);
                break;
            case SS.INFLUENCER_TYPE_SQUAD:
                if (ent == 0 || mem.U32(ent + GE.client) == 0)
                    GscVm.Scr_Error(inst, $"USAGE: {name} type SQUAD can only be called on players\n", false);
                break;
            case SS.INFLUENCER_TYPE_DOG:
                if (ent == 0 || mem.U32(ent + GL.gentity_t.actor) == 0)
                    GscVm.Scr_Error(inst, $"USAGE: {name} type DOG can only be called on dogs\n", false);
                break;
            case SS.INFLUENCER_TYPE_VEHICLE:
                if (ent == 0 || mem.U32(ent + GL.gentity_t.vehicle) == 0)
                    GscVm.Scr_Error(inst, $"USAGE: {name} type VEHICLE can only be called on vehicles\n", false);
                break;
        }
    }

    /// <summary>The influencer builtins' description parameter: the constant string's bytes (null for the empty id).</summary>
    byte[]? SpawnParamDescription(uint index)
    {
        uint id = GscVm.Scr_GetConstString(inst, index);
        return id == 0 ? null : sl.SL_ConvertToString(id).ToArray();
    }

    /// <summary>The timeout parameter: seconds as a float; above 0.001 it is (int)(seconds * 1000), else 0.</summary>
    int SpawnParamTimeout(uint index)
    {
        float seconds = (float)GscVm.Scr_GetFloat(inst, index);
        return seconds > 0.001f ? (int)(seconds * 1000.0f) : 0;
    }

    /// <summary>The optional entity parameter of the influencer builtins: false (the builtin returns silently) when it is
    /// not a valid entity or not of an influencer-capable eType (1, 0x10, 0xe, 6, 4, 0xc).</summary>
    bool SpawnParamInfluencerEntity(uint index, out uint ent)
    {
        ent = SpawnScrGetEntity(index);
        if (ent == 0)
            return false;
        short eType = mem.I16(ent + GE.s_eType);
        return eType is 1 or 0x10 or 0xe or 6 or 4 or 0xc;
    }

    // ===== t6mp 00446880: GScr_AddSphereInfluencer(type, origin, radius, score, teamMask, description [, curve [, timeout [, entity]]]) (server 005e8670) =====
    void GScr_AddSphereInfluencer()
    {
        int type = GscVm.Scr_GetInt(inst, 0);
        if (type < 0 || type >= 8)
            GscVm.Scr_Error(inst, "USAGE: addsphereinfluencer type must be a value from 0 to 6\n", false);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        float radius = (float)GscVm.Scr_GetFloat(inst, 2);
        float score = (float)GscVm.Scr_GetFloat(inst, 3);
        int teamMask = GscVm.Scr_GetInt(inst, 4);
        byte[]? description = SpawnParamDescription(5);
        int curve = 0;
        if (inst.gScrVmPub.outparamcount >= 7)
        {
            curve = GscVm.Scr_GetInt(inst, 6);
            if (curve < 0 || curve > 4)
                GscVm.Scr_Error(inst, "USAGE: addsphereinfluencer curve must be a value from 0 to 4\n", false);
        }
        int timeout = 0;
        if (inst.gScrVmPub.outparamcount >= 8)
            timeout = SpawnParamTimeout(7);
        uint ent = 0;
        if (inst.gScrVmPub.outparamcount >= 9 && !SpawnParamInfluencerEntity(8, out ent))
            return;
        InfluencerTypeValidation(type, ent, "addsphereinfluencer");
        int entNum = ent == 0 ? 0x3ff : mem.I32(ent + GE.s_number);
        int index = SpawnSystem_AddSphereInfluencer(type, origin, radius, score, curve, teamMask, entNum, timeout, description);
        if (index == -1)
        {
            GscVm.Scr_Error(inst, "USAGE: addsphereinfluencer could not create influencer \n", false);
            return;
        }
        GscVm.Scr_AddInt(inst, index);
    }

    // ===== t6mp 00423540: GScr_AddCylinderInfluencer(type, origin, forward, up, radius, length, score, teamMask, description [, curve [, timeout [, entity]]]) (server 005e8870) =====
    void GScr_AddCylinderInfluencer()
    {
        int type = GscVm.Scr_GetInt(inst, 0);
        if (type < 0 || type > 6)
            GscVm.Scr_Error(inst, "USAGE: addcylinderinfluencer type must be a value from 0 to 6\n", false);
        Span<float> origin = stackalloc float[3], forward = stackalloc float[3], up = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        GscVm.Scr_GetVector(inst, 2, forward);
        GscVm.Scr_GetVector(inst, 3, up);
        float radius = (float)GscVm.Scr_GetFloat(inst, 4);
        float length = (float)GscVm.Scr_GetFloat(inst, 5);
        float score = (float)GscVm.Scr_GetFloat(inst, 6);
        int teamMask = GscVm.Scr_GetInt(inst, 7);
        byte[]? description = SpawnParamDescription(8);
        int curve = 0;
        if (inst.gScrVmPub.outparamcount >= 10)
        {
            curve = GscVm.Scr_GetInt(inst, 9);
            if (curve < 0 || curve > 4)
                GscVm.Scr_Error(inst, "USAGE: addcylinderinfluencer curve must be a value from 0 to 4\n", false);
        }
        int timeout = 0;
        if (inst.gScrVmPub.outparamcount >= 11)
            timeout = SpawnParamTimeout(10);
        uint ent = 0;
        if (inst.gScrVmPub.outparamcount >= 12 && !SpawnParamInfluencerEntity(11, out ent))
            return;
        InfluencerTypeValidation(type, ent, "addcylinderinfluencer");
        int entNum = ent == 0 ? 0x3ff : mem.I32(ent + GE.s_number);
        int index = SpawnSystem_AddCylinderInfluencer(type, origin, forward, up, radius, length, score, curve, teamMask, entNum, timeout, description);
        if (index == -1)
        {
            GscVm.Scr_Error(inst, "USAGE: addcylinderinfluencer could not create influencer \n", false);
            return;
        }
        GscVm.Scr_AddInt(inst, index);
    }

    // ===== t6mp 006231f0 -> 006af200: GScr_RemoveInfluencer(index) (server 005e8aa0) =====
    // The slot is released (used = 0) and leaves the sorted list; an unused slot is the script error.
    void GScr_RemoveInfluencer()
    {
        int index = GscVm.Scr_GetInt(inst, 0);
        uint infl = InfluencerAddr(index);
        if (mem.U8(infl + SS.IN_used) != 0)
        {
            mem.U8(infl + SS.IN_used) = 0;
            SpawnSystem_RemoveSortedInfluencer(infl);
            return;
        }
        GscVm.Scr_Error(inst, "Trying to remove influencer that does not exist\n", false);
    }

    // ===== t6mp 0063d4b0 -> 00587060: GScr_EnableInfluencer(index, enabled) (server 005e8af0) =====
    void GScr_EnableInfluencer()
    {
        int index = GscVm.Scr_GetInt(inst, 0);
        bool enabled = GscVm.Scr_GetInt(inst, 1) != 0;
        uint infl = InfluencerAddr(index);
        if (mem.U8(infl + SS.IN_used) != 0)
        {
            mem.U8(infl + SS.IN_active) = (byte)(enabled ? 1 : 0);
            return;
        }
        GscVm.Scr_Error(inst, "Trying to enable influencer that does not exist\n", false);
    }

    // ===== t6mp 005c68f0 -> 0060da50: GScr_SetInfluencerTeamMask(index, mask) (server 005e8b50) =====
    void GScr_SetInfluencerTeamMask()
    {
        int index = GscVm.Scr_GetInt(inst, 0);
        int mask = GscVm.Scr_GetInt(inst, 1);
        uint infl = InfluencerAddr(index);
        if (mem.U8(infl + SS.IN_used) != 0)
        {
            mem.I32(infl + SS.IN_teamMask) = mask;
            return;
        }
        GscVm.Scr_Error(inst, "Trying to set influencer team mask on an influencer that does not exist\n", false);
    }
}
