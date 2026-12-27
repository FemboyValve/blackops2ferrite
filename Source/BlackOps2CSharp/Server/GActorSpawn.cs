using System.Numerics;
using System.Security.Cryptography;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    readonly Dictionary<string, byte> actorTypeIndices = new(StringComparer.OrdinalIgnoreCase);

    void RegisterActorSpawnMethods()
    {
        Method(0x00851320, (game, self) => game.GScr_SpawnActor(self));
        // Shared key00842e90; actual ZM008411f0 validates a dormant AI
        // spawner and stores Scr_GetTeam(0) at the entity union's +22c.
        Method(0x00842e90, (game, self) =>
        {
            uint entity = game.EntityOfEntref(self);
            if (game.mem.U16(entity + GE.s_eType) != 17)
                GscVm.Scr_Error(game.inst, "setspawnerteam can only be applied to AI spawners", false);
            game.mem.I32(entity + 0x22c) = game.Scr_GetTeam(0);
        });
    }

    // Shared builtin key00851320 selects paired ZM0084fe50. The optional first
    // arg disables info copying; method always skips visibility and updates threat.
    void GScr_SpawnActor(scr_entref_t self)
    {
        uint spawner = EntityOfEntref(self);
        if (mem.U16(spawner + GE.s_eType) != 17)
        {
            GscVm.Scr_Error(inst, "spawnActor must be called on an actor spawner", false);
            return;
        }
        uint count = GscVm.Scr_GetNumParam(inst);
        int noEnemyInfo = count >= 1 ? GscVm.Scr_GetInt(inst, 0) : 0;
        uint targetname = count >= 2 ? GscVm.Scr_GetConstString(inst, 1) : 0;
        uint actor = SpawnGameObject(spawner, targetname, true, noEnemyInfo == 0, true);
        if (actor == 0) return;
        mem.I32(spawner + 0x230) = level_time;
        GscVm.Scr_AddEntity(inst, mem.I32(actor + GE.s_number));
    }

    // Paired ZM00475840 and006a2f90: duplicate only the actual entity field
    // table, then every script child except the VM's reserved end marker.
    void G_DuplicateEntityFields(uint destination, uint source)
    {
        foreach (var field in GameFields.EntityFields)
        {
            uint offset = (uint)EntOfs(field);
            switch (EntType(field))
            {
                case fieldtype_t.F_INT:
                case fieldtype_t.F_FLOAT:
                    mem.U32(destination + offset) = mem.U32(source + offset);
                    break;
                case fieldtype_t.F_STRING:
                    sl.Scr_SetString(ref mem.U16(destination + offset), mem.U16(source + offset));
                    break;
                case fieldtype_t.F_VECTOR:
                    for (uint component = 0; component < 12; component += 4)
                        mem.U32(destination + offset + component) = mem.U32(source + offset + component);
                    break;
                case fieldtype_t.F_XMODEL_INDEX:
                    mem.U16(destination + offset) = mem.U16(source + offset);
                    break;
            }
        }
    }

    void G_DuplicateScriptFields(uint destination, uint source)
    {
        uint parent = GscVariable.FindEntityId(inst, mem.I32(source + GE.s_number), 0, 0);
        if (parent != 0 && inst.gScrVarGlob.objectVariableChildren[parent].firstChild != 0)
            GscVariable.CopyEntity(inst, parent, GscVariable.Scr_GetEntityId(inst, mem.I32(destination + GE.s_number), 0, 0));
    }

    // Paired ZM006861d0 takes FIVE args. It allocates a regular game entity;
    // the recovered dedicated-server's static entity allocation is not this ABI.
    uint SpawnGameObject(uint spawner, uint targetname, bool skipVisibilityCheck, bool getEnemyInfo, bool updateSightAndThreat)
    {
        if (DvarBool("ai_disableSpawn")) return 0;
        if (!skipVisibilityCheck)
            throw Trap(0x0041fdd0, "SpawnActor: authored source visibility admission requires the actor spawn visibility owner");
        uint ent = G_Spawn();                                                                   // 00686284 00485990
        G_DuplicateEntityFields(ent, spawner);                                                  // 0068628d 00475840
        G_DuplicateScriptFields(ent, spawner);                                                  // 00686294 006a2f90
        sl.Scr_SetString(ref mem.U16(ent + GE.targetname), targetname);                         // 006862a5 005b68f0
        mem.U32(ent + GE.spawnflags) &= 0xfffffffe;
        if (SP_ZombiesActor(ent, false) == 0) return 0;                                         // 006862b4 00612380
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if ((mem.U32(spawner + GE.spawnflags) & 8) != 0)                                        // 006862c4 perfect enemy info
            for (uint other = Sentient_FirstSentient(-1); other != 0; other = Sentient_NextSentient(other, -1))
                Actor_GetPerfectInfo(actor, other);                                             // 006862e8 005a0b40
        Actor_FinishSpawning(actor);                                                            // 00686304 005fbe50
        if (getEnemyInfo)
        {
            // 00686319..00686367: every other actor of the new actor's team shares what it knows (72 sentient slots).
            int mask = 1 << (mem.I32(mem.U32(ent + GL.gentity_t.sentient) + 4) & 31);
            foreach (uint other in Actor_EventActors(mask))
            {
                if (other == actor) continue;
                for (int slot = 0; slot < 0x48; ++slot)
                    Actor_ReceiveSentientInfo(actor, other, slot);                              // 0068634b 006b3550
            }
        }
        if (updateSightAndThreat)
        {
            Actor_UpdateSight(actor);                                                           // 00686376 00462b90
            Actor_Threat(actor);                                                                // 0068637d 005e52f0
        }
        Actor_InitAnimScript(actor);                                                            // 00686389 006eda20
        Scr_AddEntity(ent);                                                                     // 00686391 0055b500
        GscVm.Scr_NotifyNum(inst, mem.I32(spawner + GE.s_number), 0, scr_const["spawned"], 1);  // 006863a1 0069f070
        if (mem.I32(spawner + 0x228) > 0) --mem.I32(spawner + 0x228);                          // 006863a6 spawner count
        // 004319a0: the actor's avoidance agent: radius r.maxs.x, max speed 256, time horizon 2, stubborn.
        mem.U8(ent + GL.gentity_t.avoidHandle) = AvoidAllocate(mem.I32(ent + GE.s_number), AIPhys_ReadVector(ent + GE.r_currentOrigin),
            mem.F32(ent + GE.r_maxs), 256f, true);
        return ent;
    }

    [HudSuite("zombies-actor-spawn")]
    static void ActorSpawnerCopyRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        uint source = T6GameMemory.SpectatorScratchAddress + 0x2000;
        uint destination = T6GameMemory.SpectatorScratchAddress + 0x2400;
        for (int i = 0; i < T6GameMemory.GENTITY_SIZE; ++i)
        {
            game.mem.U8(source + (uint)i) = unchecked((byte)(i * 31 + 7));
            game.mem.U8(destination + (uint)i) = unchecked((byte)(i * 11 + 19));
        }
        foreach (var field in GameFields.EntityFields)
            if (EntType(field) == fieldtype_t.F_STRING)
            {
                game.mem.U16(source + (uint)EntOfs(field)) = 0;
                game.mem.U16(destination + (uint)EntOfs(field)) = 0;
            }
        game.G_DuplicateEntityFields(destination, source);
        // Independently captured from the unchanged paired ZM00475840 body,
        // including all bytes outside the field table, by spawn_receipt.py.
        rig.Check(Convert.ToHexString(SHA256.HashData(game.mem.Bytes(destination, T6GameMemory.GENTITY_SIZE))) ==
            "F88882714857D3E2D4D39ACA51F4C1552DE9CC3C45A86F36EAF6EBAA5B7E39AF",
            "complete spawner field-copy record matches unchanged paired ZM execution");
    }

    // Paired ZM00575ef0: advance start Z by one, trace the 30-high hull down
    // to original Z-128, and retain the advanced start if the trace is allsolid.
    int Actor_DropToFloor(uint ent)
    {
        var origin = new Vector3(mem.F32(ent + GE.r_currentOrigin),
            mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
        var end = new Vector3(origin.X, origin.Y, origin.Z - 128f);
        origin.Z += 1f;
        mem.F32(ent + GE.r_currentOrigin + 8) = origin.Z;
        var trace = GTraceWorld.HandlerTrace(origin, new(-15f, -15f, 0f), new(15f, 15f, 30f),
            end, 0x3ff, 0x2820011);
        if (trace.AllSolid) return 1;
        for (int i = 0; i < 3; ++i)
        {
            float start = origin[i];
            mem.F32(ent + GE.r_currentOrigin + (uint)(i * 4)) = (end[i] - start) * trace.Fraction + start;
        }
        return 0;
    }

    // Paired ZM005c3f70 excludes flagged entity contents for the entire floor
    // phase, then restores them. This changes currentOrigin only, as in retail.
    void G_DropActorSpawnersToFloor()
    {
        uint[] contents = new uint[level_num_entities];
        for (int i = 0; i < contents.Length; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0) continue;
            contents[i] = mem.U32(ent + GE.r_contents);
            if ((mem.U32(ent + GE.flags) & 0x800) != 0) mem.U32(ent + GE.r_contents) = 0;
        }
        try
        {
            for (int i = 0; i < contents.Length; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) != 0 && mem.U16(ent + GE.s_eType) == 17 && Actor_DropToFloor(ent) != 0)
                    mem.U8(ent + GE.r_svFlags) &= 0xfe;
            }
        }
        finally
        {
            for (int i = 0; i < contents.Length; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) != 0) mem.U32(ent + GE.r_contents) = contents[i];
            }
        }
    }

    // Paired ZM 0051d460: a type is indexed at its first authored occurrence,
    // and its precache(index) callback runs before any source spawner callback.
    // Precache is consumed once; repeated authored classes retain the same index.
    void Actor_FinishSpawningAll(bool savegame)
    {
        if ((env_.SessionModeState() & 0x10) == 0)
        {
            PortOmitted(0x008fb5d0, "Actor_FinishSpawningAll", "MP actor ownership is not ported");
            return;
        }
        actorTypeIndices.Clear();
        byte typeIndex = 0;
        G_ResetEntityParsePoint();
        try
        {
            while (G_ParseSpawnVars())
            {
                G_SpawnString("classname", "", out string? classname);
                if (classname == null || !classname.StartsWith("actor_", StringComparison.Ordinal)) continue;
                string type = classname[6..];
                if (actorTypeIndices.ContainsKey(type)) continue;
                if (!actorTypeScripts.TryGetValue(type, out var scripts))
                    throw Trap(0x0051d460, $"Actor_FinishSpawningAll: authored AI type '{type}' was not preloaded");
                if (scripts.Precache == 0) continue;
                typeIndex = unchecked((byte)(typeIndex + 1));
                actorTypeIndices.Add(type, typeIndex);
                GscVm.Scr_AddInt(inst, typeIndex);
                Scripts.ExecThreadAndFree(this, scripts.Precache, 1);
            }
        }
        finally { G_ResetEntityParsePoint(); }
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.U16(ent + GE.s_eType) != 17) continue;
            string classname = S(sl.SL_ConvertToString(mem.U16(ent + GE.classname)));
            if (!actorTypeScripts.TryGetValue(classname[6..], out var scripts))
                throw Trap(0x0051d460, $"Actor_FinishSpawningAll: spawner AI type '{classname}' is missing");
            ExecEntThreadAndFree(i, scripts.Spawner);
        }
        if (!savegame)
            foreach (uint actor in Actor_EventActors(-1))
                throw Trap(0x006eda20, "Actor_FinishSpawningAll: active actors require finish-spawning and species animation state ownership");
    }
}
