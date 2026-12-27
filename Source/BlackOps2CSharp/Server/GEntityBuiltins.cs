using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The entity builtins of the server game (G2): isplayer / isai / issentient / isalive, getplayers, getent /
// getentarray, spawn (G_CallSpawnEntity) and arraysort, under their t6mp handler addresses. Each is transcribed from
// the t6mp disassembly (the dedicated server's reference names Scr_GetEnt / Scr_GetEntArray / G_CallSpawnEntity).
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterEntities()
    {
        // 0083d6f0 isplayer / 0083d740 isai / 0083d790 issentient: parameter 0 is a VAR_POINTER whose object is an entity
        // (Scr_GetType == 1, Scr_GetPointerType == VAR_ENTITY) and the entity's client (+0x154) / actor (+0x158) /
        // sentient (+0x15c) pointer is set.
        Fn(0x0083d6f0, g => g.AddEntityPointerTest(GL.gentity_t.client));
        Fn(0x0083d740, g => g.AddEntityPointerTest(GL.gentity_t.actor));
        Fn(0x0083d790, g => g.AddEntityPointerTest(GL.gentity_t.sentient));
        // 0083d5e0 isalive: an actor's bIsAlive (actor + 0x1bc8), else the entity's health > 0.
        Fn(0x0083d5e0, g =>
        {
            bool alive = false;
            if (g.TryParamEntity(out uint ent))
            {
                uint actor = g.mem.U32(ent + GL.gentity_t.actor);                                // t6zm 0083bda9
                alive = actor != 0 ? g.mem.I32(actor + 0x1bc8) != 0 : g.mem.I32(ent + GE.health) > 0;
            }
            GscVm.Scr_AddInt(g.inst, alive ? 1 : 0);
        });
        Fn(0x00847cf0, g => g.GScr_GetPlayers());
        Fn(0x005e76d0, g => g.Scr_GetEnt());
        Fn(0x0046fa40, g => g.Scr_GetEntArray());
        Fn(0x00848190, g => g.GScr_Spawn());
        Fn(0x00841990, g => g.GScr_ArraySort());
    }

    const int VarEntity = 0x14, VarArray = 0x15, VarPointer = 1;

    /// <summary>The isplayer shape: parameter 0 an entity object -> its entity (Scr_GetEntity(0)).</summary>
    bool TryParamEntity(out uint ent)
    {
        ent = 0;
        if (GscVm.Scr_GetType(inst, 0) != VarPointer || GscVm.Scr_GetPointerType(inst, 0) != VarEntity)
            return false;
        ent = T6GameMemory.Ent(GscVm.Scr_GetEntityRef(inst, 0).entnum);
        return true;
    }

    void AddEntityPointerTest(int pointerOffset)
    {
        bool set = TryParamEntity(out uint ent) && mem.U32(ent + (uint)pointerOffset) != 0;
        GscVm.Scr_AddInt(inst, set ? 1 : 0);
    }

    // ===== t6mp 00847cf0: GScr_GetPlayers([team]) =====
    // An array of the entities whose client is set and connected (sess.connected == CON_CONNECTED 2), over
    // level.maxclients (0x25e456c, via 00441060); a team parameter other than "all" (Scr_GetTeam 00617b30) keeps those
    // of that clientState.team (client + 0x54f4).
    void GScr_GetPlayers()
    {
        bool filter = false;
        int team = 1;
        if (inst.gScrVmPub.outparamcount != 0)
        {
            filter = true;
            if ((ushort)GscVm.Scr_GetConstString(inst, 0) == scr_const["all"])
                filter = false;
            else
                team = Scr_GetTeam(0);
        }
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            uint client = mem.U32(ent + GE.client);
            if (client == 0 || mem.I32(client + GC.sess_connected) != 2)
                continue;
            if (filter && team != mem.I32(client + GC.sess_cs + GL.clientState_s.team))
                continue;
            Scr_AddEntity(ent);
            GscVm.Scr_AddArray(inst);
        }
    }

    /// <summary>The F_STRING entity field named by parameter 1 (the canonical string, found in class 0's field map; the
    /// map value is the index into the entity field table), or null (Scr_GetEnt 005f4150 / Scr_GetEntArray 005f4360).</summary>
    T6FieldEntry? EntityStringField(uint keyParam)
    {
        uint key = GscVm.Scr_GetConstString(inst, keyParam);
        string name = key == 0 ? "" : S(sl.SL_ConvertToString((ushort)key));
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, name, true);
        int index = GscVariable.Scr_GetOffset(inst, 0, canonical);
        if (index < 0)
            return null;
        T6FieldEntry field = GameFields.EntityFields[index];
        return EntType(field) == fieldtype_t.F_STRING ? field : null;
    }

    // ===== t6mp 005e76d0: Scr_GetEnt(value, key) (server 005f4150) =====
    // The one in-use entity whose F_STRING field `key` equals the constant string `value`; a second match is the script
    // error "getent used with more than one entity"; no match pushes nothing.
    void Scr_GetEnt()
    {
        uint value = GscVm.Scr_GetConstString(inst, 0);
        if (EntityStringField(1) is not { } field)
            return;
        uint found = 0;
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            ushort s = mem.U16(ent + (uint)EntOfs(field));
            if (s == 0 || s != (ushort)value)
                continue;
            if (found != 0)
            {
                GscVm.Scr_Error(inst, "getent used with more than one entity", false);
                return;
            }
            found = ent;
        }
        if (found != 0)
            Scr_AddEntity(found);
    }

    // ===== t6mp 0046fa40: Scr_GetEntArray([value, key]) (server 005f4360) =====
    // No parameters: every in-use entity; else those whose F_STRING field `key` equals `value` (an array, empty when the
    // key is not an F_STRING entity field... retail pushes nothing then).
    void Scr_GetEntArray()
    {
        if (inst.gScrVmPub.outparamcount == 0)
        {
            GscVm.Scr_MakeArray(inst);
            for (int i = 0; i < level_num_entities; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) == 0)
                    continue;
                Scr_AddEntity(ent);
                GscVm.Scr_AddArray(inst);
            }
            return;
        }
        uint value = GscVm.Scr_GetConstString(inst, 0);
        if (EntityStringField(1) is not { } field)
            return;
        GscVm.Scr_MakeArray(inst);
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            ushort s = mem.U16(ent + (uint)EntOfs(field));
            if (s == 0 || s != (ushort)value)
                continue;
            Scr_AddEntity(ent);
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 00848190: GScr_Spawn(classname, origin [, spawnflags]) =====
    // A new entity (G_Spawn 00593230) with that classname (SL_SetString at +0x176), origin (r.currentOrigin) and
    // spawnflags (+0x184), run through G_CallSpawnEntity (00442c30): spawned -> pushed; else the script error
    // "unable to spawn "%s" entity".
    void GScr_Spawn()
    {
        ushort classname = (ushort)GscVm.Scr_GetConstString(inst, 0);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        int spawnflags = inst.gScrVmPub.outparamcount > 2 ? GscVm.Scr_GetInt(inst, 2) : 0;
        uint ent = G_Spawn();
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), classname);
        mem.F32(ent + GE.r_currentOrigin) = origin[0];
        mem.F32(ent + GE.r_currentOrigin + 4) = origin[1];
        mem.F32(ent + GE.r_currentOrigin + 8) = origin[2];
        mem.I32(ent + GE.spawnflags) = spawnflags;
        if (G_CallSpawnEntity(ent))
        {
            Scr_AddEntity(ent);
            return;
        }
        GscVm.Scr_Error(inst, $"unable to spawn \"{S(sl.SL_ConvertToString(classname))}\" entity", false);
    }

    // ===== t6mp 00442c30: G_CallSpawnEntity(ent) (server 005f36a0) =====
    // No classname: "G_CallSpawnEntity: NULL classname\n". A weapon item (G_GetItemForClassname 0085be70): spawns an item
    // (G5). "mp_*_spawn*": a spawn point, angles (0, script parameter 3, 0). Else the bspOrDynamic table: a class without
    // an entry prints "%s cannot be spawned dynamically\n"; its function runs with no spawn vars, then entities of
    // eType 6, 0xb..0x10, 0x12 or 0x14 get event 0xee.
    bool G_CallSpawnEntity(uint ent)
    {
        ushort cn = mem.U16(ent + GE.classname);
        if (cn == 0)
        {
            Com_Printf(0x1a, "G_CallSpawnEntity: NULL classname\n");
            return false;
        }
        string classname = S(sl.SL_ConvertToString(cn));
        if (classname.StartsWith("weapon_", StringComparison.Ordinal))
            throw Trap(0x0085be70, $"G_GetItemForClassname/G_SpawnItem ({classname}): weapon items are G5");
        if (classname.StartsWith("mp_", StringComparison.Ordinal) && classname.Contains("_spawn", StringComparison.Ordinal))
        {
            float yaw = 0.0f;
            if (inst.gScrVmPub.outparamcount > 3)
                yaw = GscVm.Scr_GetInt(inst, 3);
            mem.F32(ent + GE.r_currentAngles) = 0.0f;
            mem.F32(ent + GE.r_currentAngles + 4) = yaw;
            mem.F32(ent + GE.r_currentAngles + 8) = 0.0f;
            return true;
        }
        uint spawn = G_FindSpawnFunc(classname, s_bspOrDynamicSpawns);
        if (spawn == 0)
        {
            Com_Printf(0x1a, $"{classname} cannot be spawned dynamically\n");
            return false;
        }
        SpawnFunction(spawn, classname)(ent);
        switch (mem.I16(ent + GE.s_eType))
        {
            case 6: case 0xb: case 0xc: case 0xd: case 0xe: case 0xf: case 0x10: case 0x12: case 0x14:
            {
                uint s = ent + GL.gentity_t.s;
                int slot = mem.U8(s + GL.entityState_s.eventSequence) & 3;
                mem.U8(s + GL.entityState_s.events + (uint)slot) = 0xee;
                mem.I32(s + GL.entityState_s.eventParms + (uint)slot * 4) = 0;
                mem.U8(s + GL.entityState_s.eventSequence) = (byte)(mem.U8(s + GL.entityState_s.eventSequence) + 1);
                break;
            }
        }
        return true;
    }

    // ===== t6mp 00841990: arraysort(array, origin [, ascending [, maxcount [, maxradius]]]) =====
    // The array's entity children within maxradius (default FLT_MAX; squared in x87) of the origin, each with its squared
    // distance ((dy*dy + dx*dx) + dz*dz in float), at most 0x400, sorted by the CRT qsort (00a730f0) with a comparator
    // that never returns 0 (ascending 00841950: -1 when the second is farther; descending 00841970: -1 when the first
    // is), and the first maxcount (parameter 3, when smaller than the count) pushed as entities.
    void GScr_ArraySort()
    {
        if (GscVm.Scr_GetPointerType(inst, 0) != VarArray)
            GscVm.Scr_ParamError(inst, 0, $"Parameter ({GscVm.Scr_GetTypeName(inst, 0)}) must be an array");
        uint array = GscVm.Scr_GetObject(inst, 0);
        Span<float> o = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, o);
        bool ascending = true;
        if (inst.gScrVmPub.outparamcount > 2)
            ascending = GscVm.Scr_GetInt(inst, 2) != 0;
        float maxRadiusSq = float.MaxValue;
        if (inst.gScrVmPub.outparamcount > 4)
        {
            double r = GscVm.Scr_GetFloat(inst, 4);
            maxRadiusSq = (float)(r * r);
        }
        GscVm.Scr_MakeArray(inst);
        byte[] entries = new byte[0x400 * 8];
        int count = 0;
        for (uint child = GscVm.Scr_GetFirstChild(inst, array); child != 0; child = GscVm.Scr_GetNextSibling(inst, child))
        {
            if (count >= 0x400)
            {
                GscVm.Scr_Error(inst, $"ArraySort: array contains more than {0x400} entities", false);
                return;
            }
            if (!GscVm.Scr_TryGetChildEntity(inst, child, out ushort entnum))
            {
                GscVm.Scr_Error(inst, "ArraySort: array can only contain entities", false);
                return;
            }
            uint ent = T6GameMemory.Ent(entnum);
            float dy = o[1] - mem.F32(ent + GE.r_currentOrigin + 4);
            float dx = o[0] - mem.F32(ent + GE.r_currentOrigin);
            float dz = o[2] - mem.F32(ent + GE.r_currentOrigin + 8);
            float dist = dy * dy + dx * dx + dz * dz;
            if (maxRadiusSq >= dist)
            {
                BitConverter.TryWriteBytes(entries.AsSpan(count * 8), (int)entnum);
                BitConverter.TryWriteBytes(entries.AsSpan(count * 8 + 4), dist);
                ++count;
            }
        }
        float Dist(int off) => BitConverter.ToSingle(entries, off + 4);
        T6.Content.LuiCod.BgParse.qsort(entries, 0, count, 8, ascending
            ? (first, second) => Dist(second) > Dist(first) ? -1 : 1
            : (first, second) => Dist(first) > Dist(second) ? -1 : 1);
        int take = count;
        if (inst.gScrVmPub.outparamcount > 3)
        {
            int max = GscVm.Scr_GetInt(inst, 3);
            take = max > count ? count : max;
        }
        for (int i = 0; i < take; ++i)
        {
            Scr_AddEntity(T6GameMemory.Ent(BitConverter.ToInt32(entries, i * 8)));
            GscVm.Scr_AddArray(inst);
        }
    }
}
