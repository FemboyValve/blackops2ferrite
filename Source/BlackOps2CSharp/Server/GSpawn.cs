using System.Globalization;
using T6.Content.Gsc;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// g_spawn_mp / g_load_utils / g_utils_mp: the map's entities (cm.mapEnts->entityString) parsed into spawn variables
// (level.spawnVar, in level memory as retail keeps it), spawned by classname (G_CallSpawn over t6mp's two spawn
// tables), their fields parsed (the entity field table, else the keys file's script fields), and the entity slots
// (G_Spawn / G_InitGentity / G_FreeEntity). The script structs (G_LoadStructs) come from the same string.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- the entity string parse point (g_entityBeginParsePoint t6mp 021ea634, g_entityEndParsePoint 021ea638,
    //      g_parsingAddonEntities 021ea63c) ----

    byte[]? entityString_;
    LoadedZone? entityStringOwner_;
    byte[]? addonEntityString_;
    bool g_parsingAddonEntities;
    BgCharPtr g_entityBeginParsePoint;
    BgCharPtr g_entityEndParsePoint;

    // cm.mapEnts->entityString (t6mp 005726e0 reads it): the level zone's clipMap_t.mapEnts (clipMap_t +0xa8,
    // MapEnts.entityString +4), as a NUL-terminated copy the parser walks.
    internal byte[] CM_EntityString()
    {
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x005726e0, "cm.mapEnts: no level zone is loaded");
        if (entityString_ != null && ReferenceEquals(entityStringOwner_, zone) && zone.IsLoaded)
            return entityString_;
        entityString_ = ReadMapEntityString(Database, zone);
        entityStringOwner_ = zone;
        return entityString_;
    }

    /// <summary>
    /// The level zone's cm.mapEnts->entityString as a NUL-terminated copy. Shared with the tools that read a level's entities
    /// without booting a server (the headless pmove probe's spawn list).
    /// </summary>
    internal static byte[] ReadMapEntityString(XAssetDatabase database, LoadedZone zone)
    {
        XAssetEntry[] clipMaps = [.. zone.OfType(XAssetType.ClipMapPvs), .. zone.OfType(XAssetType.ClipMap)];
        if (clipMaps.Length != 1)
            throw new InvalidOperationException($"cm.mapEnts: the level zone has {clipMaps.Length} clipMap assets");
        XMemory m = database.Memory;
        uint mapEnts = m.U32(clipMaps[0].Header + L.clipMap_t.mapEnts);
        uint text = m.U32(mapEnts + L.MapEnts.entityString);
        int len = m.I32(mapEnts + L.MapEnts.numEntityChars);
        byte[] bytes = new byte[len + 1];
        m.Span(text, len).CopyTo(bytes);
        int nul = Array.IndexOf(bytes, (byte)0);
        return nul < 0 ? bytes : bytes[..(nul + 1)];
    }

    /// <summary>The entity text the cgame's parse walks (CG_Init's CScr_LoadEntityScripts / CScr_LoadStructs / client
    /// entities): the level's cm.mapEnts, then the addon map entities t6zm CG_Init (006aaa2b..006aab0d) loads with
    /// CM_LoadAddOnMapEnts(so_&lt;ui_zm_gamemodegroup&gt;_&lt;map&gt;) in a Zombies session, the same text the server's
    /// G_ResetEntityParsePoint transitions into at the base text's EOF.</summary>
    internal IReadOnlyList<byte[]> CM_ClientEntityStrings()
    {
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x005726e0, "cm.mapEnts: no level zone is loaded");
        var addon = T6WorldSourceComposition.ResolveInspection(zone, zone.Name);
        return addon == null ? [CM_EntityString()] : [CM_EntityString(), Z(addon.EntityText)];
    }

    // ===== t6mp 006aed10: G_ResetEntityParsePoint =====
    void G_ResetEntityParsePoint()
    {
        // t6zm 006f0850 resets both base parse pointers and the addon transition flag.
        // Use the existing authenticated zero-submodel source resolver; nonzero geometry stays unsupported.
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x005726e0, "cm.mapEnts: no level zone is loaded");
        var addon = T6WorldSourceComposition.ResolveInspection(zone, zone.Name);
        addonEntityString_ = addon == null ? null : Z(addon.EntityText);
        g_parsingAddonEntities = false;
        g_entityBeginParsePoint = new BgCharPtr(CM_EntityString(), 0);
        g_entityEndParsePoint = g_entityBeginParsePoint;
    }

    /// <summary>Classname census through the actual base/addon source parser, without allocating entities.</summary>
    internal Dictionary<string, int> DiagnosticSourceEntityCensus()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        G_ResetEntityParsePoint();
        try
        {
            while (G_ParseSpawnVars())
            {
                G_SpawnString("classname", "", out string? classname);
                string key = classname ?? "";
                counts.TryGetValue(key, out int count);
                counts[key] = count + 1;
            }
            return counts;
        }
        finally { G_ResetEntityParsePoint(); }
    }

    internal sealed record SourceSpawnerEvidence(int SourceOrdinal, int EntityNumber, string Classname,
        int SpawnFlags, string ScriptNoteworthy, float[] Origin, int EntityType, int Handler, uint Actor, uint Sentient);

    /// <summary>Runs the native dormant-spawner arm on each real authored actor source entry, then retires every entity.
    /// This is a separate source-owner diagnostic; it does not execute GSC or allocate active actors.</summary>
    internal List<SourceSpawnerEvidence> DiagnosticSourceSpawnerLifecycle()
    {
        if ((env_.SessionModeState() & 0x10) == 0)
            throw new InvalidOperationException("Source actor spawner diagnostic requires Zombies mode");
        env_.RunDvarCatalogStage(Dvars.BG_RegisterServerDvars);
        GscConsts.GScr_LoadConsts(sl, scr_const);
        GscVm.Scr_InitSystem(inst);
        GscVariable.Scr_AllocGameVariable(inst);
        Scr_AllocClassMaps();
        GScr_AddFieldsForEntity();
        Scr_AddFields_FastFile("radiant", "txt");
        LevelU32(GL.level_locals_t.gentities) = T6GameMemory.EntitiesAddress;
        level_num_entities = 0x6e;
        var evidence = new List<SourceSpawnerEvidence>();
        G_ResetEntityParsePoint();
        try
        {
            int ordinal = 0;
            while (G_ParseSpawnVars())
            {
                ++ordinal;
                G_SpawnString("classname", "", out string? classname);
                if (classname == null || !classname.StartsWith("actor_", StringComparison.Ordinal)) continue;
                G_SpawnString("script_noteworthy", "", out string? noteworthy);
                uint ent = G_CallSpawn();
                if (ent == 0 || mem.U8(ent + GE.r_inuse) == 0)
                    throw new InvalidDataException($"Authored source actor {ordinal} did not retain its spawner owner");
                uint entId = GscVariable.Scr_GetEntityId(inst, mem.I32(ent + GE.s_number), 0, 0);
                // script_noteworthy is a native entity string at +0x17c, exposed through the class field map;
                // it is not a radiant-only dynamic child variable. Exercise the actual script getter.
                uint field = GscObjCompiler.SL_GetCanonicalString(inst, "script_noteworthy", false);
                VariableValue value = GscVariable.Scr_EvalVariableEntityField(inst, entId, field);
                string retained = value.type == 2 ? S(sl.SL_ConvertToString(value.u)) : "";
                GscVariable.RemoveRefToValue(inst, value.type, value.u);
                if (retained != noteworthy || mem.U16(ent + GE.s_eType) != 17 || mem.U8(ent + GE.handler) != 31 ||
                    mem.U32(ent + GL.gentity_t.actor) != 0 || mem.U32(ent + GL.gentity_t.sentient) != 0 ||
                    mem.U32(ent + GE.r_contents) != 0 || mem.U32(ent + GE.nextthink) != 0 ||
                    mem.U8(ent + GE.r_svFlags) != 1 || mem.I32(ent + 0x230) != -1 || mem.U32(ent + 0x22c) != 0)
                    throw new InvalidDataException($"Source actor {ordinal} '{classname}' failed native dormant spawner/script-field invariants: " +
                        $"noteworthy='{retained}' expected='{noteworthy}', field={field}, valueType={value.type}, " +
                        $"eType={mem.U16(ent + GE.s_eType)} expected17, handler={mem.U8(ent + GE.handler)} expected31, " +
                        $"actor={mem.U32(ent + GL.gentity_t.actor):x8} sentient={mem.U32(ent + GL.gentity_t.sentient):x8}, " +
                        $"contents={mem.U32(ent + GE.r_contents):x8} nextthink={mem.U32(ent + GE.nextthink)}, " +
                        $"svFlags={mem.U8(ent + GE.r_svFlags)} expected1, 230={mem.I32(ent + 0x230)} expected-1, 22c={mem.U32(ent + 0x22c)} expected0");
                var origin = ReadVec(ent + GE.r_currentOrigin);
                evidence.Add(new(ordinal, mem.I32(ent + GE.s_number), classname, mem.I32(ent + GE.spawnflags), retained,
                    origin, 17, 31, 0, 0));
            }
            if (evidence.Count == 0) throw new InvalidDataException("Selected source has no authored actor spawners");
            return evidence;
        }
        finally
        {
            for (int i = 0x6e; i < level_num_entities; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GE.r_inuse) != 0) G_FreeEntity(ent);
            }
            for (int i = 0x6e; i < level_num_entities; ++i)
                if (mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0)
                    throw new InvalidDataException("Source actor spawner entity survived retirement");
            G_ResetEntityParsePoint();
        }
    }

    // t6zm 004e0a50 G_EntityParseToken: at any token read's EOF, transition once from base to addon text.
    // Keeping two streams preserves the native NUL/EOF boundary rather than concatenating source bytes.
    bool G_SpawnParseToken(out byte[] token)
    {
        if (G_EntityParseToken(out token)) return true;
        if (addonEntityString_ == null || g_parsingAddonEntities) return false;
        g_parsingAddonEntities = true;
        g_entityBeginParsePoint = new BgCharPtr(addonEntityString_, 0);
        return G_EntityParseToken(out token);
    }

    // ===== t6mp ?: G_EntityParseToken(buffer) (server 0059c780) =====
    // The session's ungetToken rewinds; Com_ParseExt(&g_entityBeginParsePoint, 1); at most 0x3ff characters of the
    // token kept; 1 while the parse point is not NULL (g_entityEndParsePoint follows it).
    bool G_EntityParseToken(out byte[] token)
    {
        BgParseThreadInfo pti = LuiCodEngine.Current.g_parse;
        BgParseInfo p = pti.parseInfo[pti.parseInfoNum];
        if (p.ungetToken)
        {
            g_entityBeginParsePoint = p.backup_text;
            p.ungetToken = false;
            p.lines = p.backup_lines;
        }
        ReadOnlySpan<byte> t = BgParse.Com_ParseExt(ref g_entityBeginParsePoint, true).Token;
        token = t.Length > 0x3ff ? t[..0x3ff].ToArray() : t.ToArray();
        if (g_entityBeginParsePoint.IsNull)
            return false;
        g_entityEndParsePoint = g_entityBeginParsePoint;
        return true;
    }

    // ---- level.spawnVar (SpawnVar at level +0x7a8: spawnVarsValid +0, numSpawnVars +4, spawnVars[64][2] +8,
    //      numSpawnVarChars +0x208, spawnVarChars[2048] +0x20c) ----

    const int SV_valid = 0, SV_num = 4, SV_vars = 8, SV_numChars = 0x208, SV_chars = 0x20c;
    static uint SpawnVarAddress => T6GameMemory.Level(GL.level_locals_t.spawnVar);

    bool spawnVarsValid
    {
        get => mem.U8(SpawnVarAddress + SV_valid) != 0;
        set => mem.U8(SpawnVarAddress + SV_valid) = (byte)(value ? 1 : 0);
    }

    int NumSpawnVars => mem.I32(SpawnVarAddress + SV_num);

    string CStringAt(uint address)
    {
        var sb = new System.Text.StringBuilder();
        for (byte c; (c = mem.U8(address)) != 0; ++address)
            sb.Append((char)c);
        return sb.ToString();
    }

    string SpawnVarKey(int i) => CStringAt(mem.U32(SpawnVarAddress + SV_vars + (uint)i * 8));
    string SpawnVarValue(int i) => CStringAt(mem.U32(SpawnVarAddress + SV_vars + (uint)i * 8 + 4));

    // G_AddSpawnVarToken (inlined): the token copied after the chars (NUL included), its address returned; more than
    // 0x800 chars: Com_Error(ERR_DROP, "G_AddSpawnVarToken: MAX_SPAWN_VARS").
    uint G_AddSpawnVarToken(byte[] token)
    {
        uint sv = SpawnVarAddress;
        int used = mem.I32(sv + SV_numChars);
        if (used + token.Length + 1 > 0x800)
            throw Com_Error(1, "G_AddSpawnVarToken: MAX_SPAWN_VARS");
        uint dest = sv + SV_chars + (uint)used;
        token.CopyTo(mem.Bytes(dest, token.Length));
        mem.U8(dest + (uint)token.Length) = 0;
        mem.I32(sv + SV_numChars) = used + token.Length + 1;
        return dest;
    }

    // ===== t6mp 004afa50: G_ParseSpawnVars(spawnVar) (server 0059c810) =====
    // valid = false, no vars / chars; the first token (none: 0; the addon entities are zombies-only) must be "{"
    // (else "G_ParseSpawnVars: found %s when expecting {"); then key / value pairs until "}" (valid = true, 1): EOF is
    // "EOF without closing brace", a "}" value "closing brace without data", 64 vars "MAX_SPAWN_VARS".
    bool G_ParseSpawnVars()
    {
        uint sv = SpawnVarAddress;
        spawnVarsValid = false;
        mem.I32(sv + SV_num) = 0;
        mem.I32(sv + SV_numChars) = 0;
        if (!G_SpawnParseToken(out byte[] token))
            return false;
        if (token.Length != 1 || token[0] != '{')
            throw Com_Error(1, $"G_ParseSpawnVars: found {S(token)} when expecting {{");
        while (true)
        {
            if (!G_SpawnParseToken(out byte[] key))
                throw Com_Error(1, "G_ParseSpawnVars: EOF without closing brace");
            if (key.Length > 0 && key[0] == '}')
            {
                spawnVarsValid = true;
                return true;
            }
            if (!G_SpawnParseToken(out byte[] value))
                throw Com_Error(1, "G_ParseSpawnVars: EOF without closing brace");
            if (value.Length > 0 && value[0] == '}')
                throw Com_Error(1, "G_ParseSpawnVars: closing brace without data");
            int n = mem.I32(sv + SV_num);
            if (n == 0x40)
                throw Com_Error(1, "G_ParseSpawnVars: MAX_SPAWN_VARS");
            mem.U32(sv + SV_vars + (uint)n * 8) = G_AddSpawnVarToken(key);
            mem.U32(sv + SV_vars + (uint)n * 8 + 4) = G_AddSpawnVarToken(value);
            mem.I32(sv + SV_num) = n + 1;
        }
    }

    // ===== t6mp 004746d0: G_SpawnString(spawnVar, key, defaultString, out) (server 0059ca40) =====
    // The first var whose key equals it ignoring case (I_strnicmp 0x7fffffff): its value, 1; else the default, 0.
    bool G_SpawnString(string key, string? defaultString, out string? value)
    {
        int n = NumSpawnVars;
        for (int i = 0; i < n; ++i)
        {
            if (string.Equals(key, SpawnVarKey(i), StringComparison.OrdinalIgnoreCase))
            {
                value = SpawnVarValue(i);
                return true;
            }
        }
        value = defaultString;
        return false;
    }

    // ===== t6mp 00559fa0: G_SpawnEntitiesFromString (server 005f4910) =====
    void G_SpawnEntitiesFromString()
    {
        if (!G_ParseSpawnVars())
            throw Com_Error(1, "SpawnEntities: no entities");
        SP_worldspawn();                                                                        // 00559fc5 0053ca50
        while (G_ParseSpawnVars())
            G_CallSpawn();                                                                      // 00559fe5 007023d0
        G_ResetEntityParsePoint();                                                              // 00559ffb 006aed10
    }

    // ===== t6mp 0053ca50: SP_worldspawn (server 005f4600) =====
    void SP_worldspawn()
    {
        G_SpawnString("classname", "", out string? classname);
        if (!string.Equals(classname, "worldspawn", StringComparison.OrdinalIgnoreCase))
            throw Com_Error(1, "SP_worldspawn: The first entity isn't 'worldspawn'");
        SV_SetConfigstring(2, "cod");
        G_SpawnString("ambienttrack", "", out string? ambient);
        SV_SetConfigstring(0x3f1, ambient!.Length == 0 ? "" : $"n\\{ambient}");
        G_SpawnString("message", "", out string? message);
        SV_SetConfigstring(4, message);
        SV_SetConfigstring(0xb, S(DvarString("g_motd")));
        G_SpawnString("gravity", "800", out string? gravity);
        Dvars.Dvar_SetFloatFromSource(Dvar("bg_gravity"), (float)Atof(gravity!), DvarSetSource.Internal);
        G_SpawnString("northyaw", "", out string? northyaw);
        uint north = T6GameMemory.Level(GL.level_locals_t.compassNorth);
        if (northyaw!.Length == 0)
        {
            SV_SetConfigstring(0x422, "0");
            // level.compassNorth = (1, 0): the server's DCONST at 00ad3b7c (1.0f).
            mem.F32(north) = 1.0f;
            mem.F32(north + 4) = 0.0f;
        }
        else
        {
            SV_SetConfigstring(0x422, northyaw);                                               // 0053cb7a 00705200
            // 0053cb94..0053cbb8: atof(northyaw) (x87) * 0.017453292f, stored as a float; fsincos of it; the cosine to
            // level.compassNorth[0] (02369688), the sine to [1] (0236968c).
            float yaw = (float)(Atof(northyaw) * (double)0.01745329238474369f);
            GscBuiltinsCommon.X87SinCos(yaw, out float sin, out float cos);
            mem.F32(north) = cos;
            mem.F32(north + 4) = sin;
        }
        G_SpawnString("removeredundantlinks", "", out string? rrl);
        if (rrl!.Length != 0 && rrl[0] == '0' && Dvar("g_removeRedundantLinks") is { } g_rrl)
            Dvars.Dvar_SetBoolFromSource(g_rrl, false, DvarSetSource.Internal);
        G_SpawnString("ignorevisdata", "", out string? ivd);
        if (ivd!.Length != 0 && ivd[0] == '1' && Dvar("g_ignoreVisData") is { } g_ivd)
            Dvars.Dvar_SetBoolFromSource(g_ivd, true, DvarSetSource.Internal);
        G_SpawnString("spawnflags", "0", out string? spawnflags);
        uint world = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);
        mem.I32(world + GE.spawnflags) = Atoi(spawnflags!);
        mem.I32(world + GE.s_number) = T6GameMemory.ENTITYNUM_WORLD;
        sl.Scr_SetString(ref mem.U16(world + GE.classname), scr_const["worldspawn"]);
        mem.U8(world + GE.r_inuse) = 1;
    }

    // ---- the spawn tables (t6mp 00c76f88 s_bspOrDynamicSpawns[10], 00c76f20 s_bspOnlySpawns[13]) ----

    static readonly (string classname, uint callback)[] s_bspOrDynamicSpawns =
    [
        ("info_notnull", 0x530270), ("info_notnull_big", 0x530270), ("info_volume", 0x55b1e0), ("trigger_radius", 0x666c10),
        ("trigger_box", 0x44e880), ("trigger_box_use", 0x51e100), ("trigger_radius_use", 0x6bd3b0),
        ("trigger_damage", 0x5b42d0), ("script_model", 0x58ff20), ("script_origin", 0x491e30),
    ];

    static readonly (string classname, uint callback)[] s_bspOnlySpawns =
    [
        ("trigger_use", 0x51a3e0), ("trigger_use_touch", 0x51a3e0), ("trigger_multiple", 0x54c7d0),
        ("trigger_disk", 0x664aa0), ("trigger_hurt", 0x61e500), ("trigger_once", 0x56ccc0), ("trigger_lookat", 0x426340),
        ("trigger_ik_playerclip_terrain", 0x544ae0), ("light", 0x5690d0), ("misc_turret", 0x6d07b0),
        ("script_brushmodel", 0x6c3090), ("script_struct", G_FreeEntityWrapperAddress), ("script_vehicle", 0x5bf9a0),
    ];

    /// <summary>G_FreeEntityWrapper (t6mp 00693410): script_struct's entry (G_CallSpawn skips the entity).</summary>
    const uint G_FreeEntityWrapperAddress = 0x693410;

    // ===== t6mp 0085beb0: G_FindSpawnFunc(classname, table, count) (edi = table; server 005f2ff0) =====
    static uint G_FindSpawnFunc(string classname, (string classname, uint callback)[] table)
    {
        foreach (var (name, callback) in table)
        {
            if (string.Equals(classname, name, StringComparison.Ordinal))
                return callback;
        }
        return 0;
    }

    /// <summary>The spawn functions the port transcribed, by t6mp address.</summary>
    Action<uint> SpawnFunction(uint address, string classname) => address switch
    {
        0x530270 => SP_info_notnull,
        0x58ff20 => SP_script_model,
        0x491e30 => SP_script_origin,
        0x54c7d0 => SP_trigger_multiple,
        0x56ccc0 => SP_trigger_once,
        0x61e500 => SP_trigger_hurt,
        0x426340 => SP_trigger_lookat,
        0x666c10 => SP_trigger_radius,
        0x6bd3b0 => SP_trigger_radius_use,
        0x51a3e0 => SP_trigger_use,
        0x6c3090 => SP_script_brushmodel,
        0x664aa0 => SP_trigger_disk,
        0x44e880 => SP_trigger_box,
        0x51e100 => SP_trigger_box_use,
        0x544ae0 => SP_trigger_ik_playerclip_terrain,
        0x55b1e0 => SP_info_volume,                                                  // GSpawnMisc.cs
        0x5690d0 => SP_light,
        0x5b42d0 => SP_trigger_damage,                                               // GTriggerDamage.cs
        0x5bf9a0 => SP_script_vehicle,                                               // script_vehicle (GVehicleSpawn.cs)
        0x6d07b0 => SP_turret,                                                       // misc_turret (GTurret.cs)
        _ => throw Trap(address, $"the spawn function of '{classname}' is not ported"),
    };

    // ===== t6mp 007023d0: G_CallSpawn(spawnVar) (server 005f3330) =====
    // radiant_update = !level.spawnVar.spawnVarsValid. No classname: nothing. "dyn_": nothing; "node_": the pathnode
    // (G_SpawnPathnodeDynamic 0065dda0); "actor_" / "zbarrier_": an entity with its spawn; info_vehicle_node(_rotate):
    // SP_info_vehicle_node; a weapon item (G_GetItemForClassname 0085be70) spawns an item; a client-only entity
    // (IsClientOnlyEntity 005d0150), occlusion_override, undertow_volume, rope, heli_height_lock and glass are not
    // server entities; else the bspOrDynamic table, then (a valid spawn var set) the bspOnly table: script_struct
    // (G_FreeEntityWrapper) spawns nothing, anything else a new entity (G_Spawn), its fields, its destructible
    // (G_SetupDestructible 00601180) and its spawn function when the class has one. Returns the entity (NULL when
    // none was spawned; a spawn function may have freed it again).
    uint G_CallSpawn()
    {
        int radiantUpdate = spawnVarsValid ? 0 : 1;
        G_SpawnString("classname", "", out string? classname);
        if (classname == null)
            return 0;
        if (classname.StartsWith("dyn_", StringComparison.Ordinal))
            return 0;
        if (classname.StartsWith("node_", StringComparison.Ordinal))
        {
            G_SpawnPathnodeDynamic(0);                                                          // 0065dda0 (GPathNodes.cs)
            return 0;
        }
        if (classname.StartsWith("actor_", StringComparison.Ordinal))
        {
            if ((env_.SessionModeState() & 0x10) != 0)
            {
                // t6zm 004264e0: retain the real source entity and all script fields before SP_actor.
                uint spawner = G_Spawn();
                G_ParseEntityFields(spawner, radiantUpdate);
                SP_ZombiesActor(spawner, true);
                return spawner;
            }
            PortOmitted(0x0064e030, "SP_actor", "actors are not ported: the spawner entity slot is not allocated (entity numbers after it differ from retail by one)");
            return 0;
        }
        if (classname.StartsWith("zbarrier_", StringComparison.Ordinal))
        {
            // t6zm 004265a0: allocate, parse with new-entity=true, then SP_ZBarrier.
            uint barrier = G_Spawn();
            G_ParseEntityFields(barrier, 1);
            SP_ZBarrier(barrier);
            return barrier;
        }
        if (classname == "info_vehicle_node" || classname == "info_vehicle_node_rotate")
        {
            SP_info_vehicle_node(rotate: classname == "info_vehicle_node_rotate", noName: false);   // 007024fc / 00702542 004be3c0 (GVehicleNodes.cs)
            return 0;
        }
        if (!G_ExitAfterConnectPaths() && classname.StartsWith("weapon_", StringComparison.Ordinal))
            throw Trap(0x006f80f0, $"G_GetItemForClassname ({classname}): weapon items are G5");
        if (IsClientOnlyEntity())
            return 0;
        if (classname is "occlusion_override" or "undertow_volume" or "rope")
            return 0;
        if (classname == "heli_height_lock")
        {
            G_SpawnHeliHeightLock();                                                            // 00504620 (GVehicleHeightLock.cs)
            return 0;
        }
        if (classname == "glass")
            return 0;
        uint spawn = G_FindSpawnFunc(classname, s_bspOrDynamicSpawns);
        if (spawn == 0 && spawnVarsValid)
            spawn = G_FindSpawnFunc(classname, s_bspOnlySpawns);
        if (spawn == G_FreeEntityWrapperAddress)
            return 0;
        uint ent = G_Spawn();
        G_ParseEntityFields(ent, radiantUpdate);
        G_SetupDestructible(ent);
        if (spawn != 0)
            SpawnFunction(spawn, classname)(ent);
        return ent;
    }

    /// <summary>
    /// Diagnostic (the map sweep, `server --census`): what G_CallSpawn does with a classname in this build, in the order of its tests.
    /// "ported" classes spawn; "unported" ones trap at the address given; "omitted" ones are skipped with a PortOmitted record.
    /// </summary>
    internal string SpawnClassStatus(string classname)
    {
        if (classname == "worldspawn") return "ported";
        if (classname.StartsWith("dyn_", StringComparison.Ordinal)) return "not-server";
        if (classname.StartsWith("node_", StringComparison.Ordinal)) return "ported";
        if (classname.StartsWith("actor_", StringComparison.Ordinal)) return (env_.SessionModeState() & 0x10) != 0
            ? "ported"
            : "omitted SP_actor 0064e030 (L6)";
        if (classname.StartsWith("zbarrier_", StringComparison.Ordinal)) return "ported";
        if (classname is "info_vehicle_node" or "info_vehicle_node_rotate") return "ported";
        if (classname.StartsWith("weapon_", StringComparison.Ordinal))
        {
            try { SpawnWeaponItemStatus(); }
            catch (T6GameTrap e) { return $"unported {e.Message}"; }
            return "ported";
        }
        if (classname is "occlusion_override" or "undertow_volume" or "rope" or "glass") return "not-server";
        if (classname == "heli_height_lock") return "ported";                                   // G_SpawnHeliHeightLock 00504620 (GVehicleHeightLock.cs)
        uint spawn = G_FindSpawnFunc(classname, s_bspOrDynamicSpawns);
        if (spawn == 0)
            spawn = G_FindSpawnFunc(classname, s_bspOnlySpawns);
        if (spawn == 0 || spawn == G_FreeEntityWrapperAddress) return "ported";
        try { SpawnFunction(spawn, classname); }
        catch (T6GameTrap e) { return $"unported {e.Message}"; }
        return "ported";
    }

    /// <summary>Throws the trap a weapon item's spawn ends at in this build (see <see cref="SpawnClassStatus"/>).</summary>
    static void SpawnWeaponItemStatus() => throw Trap(0x006f80f0, "G_GetItemForClassname: weapon items are G5");

    // t6zm 00612380 / 00522820: the native source-spawner arm. A dormant authored spawner is eType17;
    // it has no actor_t/sentient and does not count as a spawned zombie. Active allocation remains a strict boundary.
    internal int SP_ZombiesActor(uint ent, bool sourceSpawnVar)
    {
        mem.U16(ent + 0x16c) = 0;
        if (!DvarBool("g_spawnai"))
        {
            G_FreeEntity(ent);
            return 0;
        }
        if ((mem.U32(ent + GE.spawnflags) & 1) == 0 || !sourceSpawnVar)
            return SP_ZombiesActiveActor(ent);                                                  // 006123e6 the active arm (GActorActive.cs)
        mem.U32(ent + GE.flags) |= 0x1000;
        mem.U8(ent + GE.handler) = 31;
        mem.I32(ent + GE.nextthink) = 0;
        mem.U32(ent + 0x198) = 0;
        mem.U32(ent + 0x118) = 0;
        mem.U8(ent + GE.r_svFlags) = 1;
        mem.U16(ent + GE.s_eType) = 17;
        mem.I32(ent + 0x230) = -1;
        mem.U32(ent + 0x22c) = 0;
        return 1;
    }

    // ===== t6mp 005d0150: IsClientOnlyEntity(spawnVar) (server 005f3050) =====
    // spawnflags bit 2 or clientside == 1.0 makes a script_model without a destructibledef (its model index taken)
    // or a script_origin client-only; a script_model with a client-only destructible def is too.
    bool IsClientOnlyEntity()
    {
        G_SpawnString("classname", "", out string? classname);
        G_SpawnString("spawnflags", "", out string? spawnflags);
        bool flag2 = (Atoi(spawnflags!) & 2) != 0;
        if (classname == "script_model")
        {
            G_SpawnString("destructibledef", null, out string? def);
            if (def == null)
            {
                G_SpawnString("clientside", null, out string? clientside);
                if (flag2 || (clientside != null && Atof(clientside) == 1.0))
                {
                    G_SpawnString("model", null, out string? model);
                    if (!string.IsNullOrEmpty(model))
                        G_ModelIndex(model);
                    return true;
                }
            }
            else
            {
                uint header = DestructibleDefPrecache_FastFile(def);
                if (header != 0 && Database.Memory.I32(header + L.DestructibleDef.clientOnly) != 0)
                    return true;
            }
        }
        if (classname == "script_origin")
        {
            G_SpawnString("clientside", null, out string? clientside);
            if (flag2 || (clientside != null && Atof(clientside) == 1.0))
                return true;
        }
        return false;
    }

    // ===== t6mp 00601180: G_SetupDestructible(ent, spawnVar) (server 005f32f0 -> 005f3210) =====
    // A "destructibledef" spawn var: its index among configstrings 0xaa2.. (84 slots; the first empty slot takes the
    // name, a case-insensitive match stops the scan; with neither the index is 0x54), eFlags |= 0x20000 and the
    // entity's s.un1.scale = the index.
    void G_SetupDestructible(uint ent)
    {
        G_SpawnString("destructibledef", null, out string? def);
        if (def == null)
            return;
        int i = 0;
        for (; i < 0x54; ++i)
        {
            string existing = SV_GetConfigstring(0xaa2 + i);
            if (existing.Length == 0)
            {
                SV_SetConfigstring(0xaa2 + i, def);
                break;
            }
            if (string.Equals(existing, def, StringComparison.OrdinalIgnoreCase))
                break;
        }
        mem.I32(ent + GE.s_eFlags) |= 0x20000;
        mem.U8(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) = (byte)i;
    }

    // ===== t6mp 006db330 -> 008e8fa0: DestructibleDefPrecache_FastFile(name) (server 0072d030) =====
    // "" is NULL; else DB_FindXAssetHeader(ASSET_TYPE_DESTRUCTIBLEDEF, name): the def's header or 0.
    uint DestructibleDefPrecache_FastFile(string name) =>
        name.Length == 0 ? 0 : Database.FindXAssetHeader(XAssetType.DestructibleDef, name);

    // ===== t6mp 00691e70: G_ParseEntityFields(spawnVar, ent, radiant_update) (server 005f2c40) =====
    // Every var through G_ParseEntityField, then pos / apos stationary at currentOrigin / currentAngles.
    void G_ParseEntityFields(uint ent, int radiantUpdate)
    {
        int n = NumSpawnVars;
        for (int i = 0; i < n; ++i)
            G_ParseEntityField(SpawnVarKey(i), SpawnVarValue(i), ent, radiantUpdate);
        G_SetOrigin(ent, ReadVec(ent + GE.r_currentOrigin));
        G_SetAngle(ent, ReadVec(ent + GE.r_currentAngles));
    }

    // ===== t6mp ?: G_ParseEntityField(key, value, ent, radiant_update) (server 005f2a20) =====
    // The entity field table (I_strnicmp): F_INT atoi, F_FLOAT atof, F_STRING Scr_SetStringLiveUpdateSafe, F_VECTOR
    // "%f %f %f", F_XMODEL_INDEX a "*n" brush model or the model (legacy "xmodel/" prefix stripped; G_SetModelIfLoaded
    // on a radiant update, else G_SetModel); other types nothing. A key not in the table: the keys file's script field
    // (G_SetEntityScriptVariableInternal pushes the value) set on the entity (Scr_GetVariableFieldIndex; a native field
    // through SetVariableEntityFieldValue).
    void G_ParseEntityField(string key, string value, uint ent, int radiantUpdate)
    {
        foreach (T6FieldEntry f in GameFields.EntityFields)
        {
            if (!string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase))
                continue;
            uint a = ent + (uint)EntOfs(f);
            switch (EntType(f))
            {
                case fieldtype_t.F_INT:
                    mem.I32(a) = Atoi(value);
                    return;
                case fieldtype_t.F_FLOAT:
                    mem.F32(a) = (float)Atof(value);
                    return;
                case fieldtype_t.F_STRING:
                    sl.Scr_SetStringLiveUpdateSafe(ref mem.U16(a), Z(value));
                    return;
                case fieldtype_t.F_VECTOR:
                {
                    float[] v = ScanVector(value);
                    mem.F32(a) = v[0];
                    mem.F32(a + 4) = v[1];
                    mem.F32(a + 8) = v[2];
                    return;
                }
                case fieldtype_t.F_XMODEL_INDEX:
                    if (value.StartsWith('*'))
                    {
                        mem.I16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = (short)Atoi(value[1..]);
                        return;
                    }
                    if (value.StartsWith("xmodel/", StringComparison.OrdinalIgnoreCase))
                        value = value[7..];
                    if (radiantUpdate != 0)
                        G_SetModelIfLoaded(ent, value);
                    else
                        G_SetModel(ent, value);
                    return;
                default:
                    return;
            }
        }
        uint field = G_SetEntityScriptVariableInternal(key, value);
        if (field == 0)
            return;
        uint entId = GscVariable.Scr_GetEntityId(inst, mem.I32(ent + GE.s_number), 0, 0);
        uint index = GscVariable.Scr_GetVariableFieldIndex(inst, entId, field);
        inst.gScrVmPub.inparamcount = 0;
        VariableValue top = inst.vmValues[inst.gScrVmPub.top];
        if (index != 0)
        {
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
            GscVariable.RemoveRefToValue(inst, child.type, child.u);
            child.type = (byte)top.type;
            child.u = top.u;
        }
        else
            GscVariable.SetVariableEntityFieldValue(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName, top);
        --inst.gScrVmPub.top;
    }

    // ===== t6mp ?: G_SetEntityScriptVariableInternal(key, value) (server 005f2940) =====
    // The keys file's field (Scr_FindField): its value pushed as the field's type (2 string, 4 vector "%f %f %f",
    // 6 float, 7 int); 0 when the key is no field.
    uint G_SetEntityScriptVariableInternal(string key, string value)
    {
        uint field = GscVariable.Scr_FindField(inst, Z(key), out int type);
        if (field == 0)
            return 0;
        switch (type)
        {
            case 2:
                GscVm.Scr_AddString(inst, Z(value));
                break;
            case 4:
                GscVm.Scr_AddVector(inst, ScanVector(value));
                break;
            case 6:
                GscVm.Scr_AddFloat(inst, (float)Atof(value));
                break;
            case 7:
                GscVm.Scr_AddInt(inst, Atoi(value));
                break;
        }
        return field;
    }

    // ===== t6mp 00593230: G_Spawn (server 00602a10) =====
    // The oldest freed slot (level.firstFreeEnt) once 500 ms past its free or when entities run out, else the next
    // slot (0x3fe entities: G_PrintEntities, Com_Error(ERR_DROP, "G_Spawn: no free entities")); G_InitGentity.
    public uint G_Spawn()
    {
        uint first = LevelU32(GL.level_locals_t.firstFreeEnt);
        if (first != 0 && (level_time - mem.I32(first + GE.eventTime) > 499 || level_num_entities > 0x3fd))
        {
            uint next = mem.U32(first + GE.nextFree);
            if (next == 0)
                LevelU32(GL.level_locals_t.lastFreeEnt) = 0;
            LevelU32(GL.level_locals_t.firstFreeEnt) = next;
            mem.U32(first + GE.nextFree) = 0;
            G_InitGentity(first);
            return first;
        }
        if (level_num_entities == 0x3fe)
            throw Com_Error(1, "G_Spawn: no free entities");
        uint ent = T6GameMemory.Ent(level_num_entities);
        ++level_num_entities;
        G_InitGentity(ent);
        return ent;
    }

    // ===== t6mp ?: G_InitGentity(ent) (server 00602740) =====
    void G_InitGentity(uint ent)
    {
        mem.U32(ent + GE.nextFree) = 0;
        mem.U8(ent + GE.r_inuse) = 1;
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["noclass"]);
        mem.I32(ent + GE.s_number) = T6GameMemory.EntNum(ent);
        mem.I32(ent + GE.eventTime) = 0;
        mem.U8(ent + (uint)GL.gentity_t.avoidHandle) = 0x61;
        mem.I32(ent + GE.birthTime) = level_time;
        mem.I32(ent + GE.freeAfterEvent) = 0;
        if (DvarBool("tu14_initialize_groundEntityNum"))
            mem.I16(ent + GE.s_groundEntityNum) = 0x3ff;
    }

    // ===== t6mp 0069a630: G_FreeEntity(ent) (server 00602d50) =====
    // The subsystems' links (pathnodes, movers, tags, sectors, DObj, actors, sentients, avoids, turrets, vehicles,
    // physics, destructibles, corpses, fx vis, influencers, entity handles) released; the entity's script strings
    // (Scr_FreeEntityConstStrings) and object (Scr_FreeEntityNum); the slot zeroed with eventTime = level.time, queued on
    // the free list past the first 0x6e slots, useCount = (useCount + 1) % 0x3f.
    public void G_FreeEntity(uint ent)
    {
        // Actor_Free owns its sentient and must preflight before any entity owner retires.
        if (mem.U32(ent + GL.gentity_t.actor) is uint actor && actor != 0)
            Actor_Free(actor);
        ParentedPathnodeListDelete(ent);                                                        // server 00602d50 (g_utils_mp.cpp:1309): parented_pathnode_list_delete
        SvDestroyMoverInfo(ent);                                                                // server 00602d50: generic_avl_map_destroy(&g_sv_mover_info_map, ent)
        RetireZBarrierEntity(ent);
        if (mem.U32(ent + GL.gentity_t.sentient) is uint sentient && sentient != 0)
            Sentient_Free(sentient);                                                            // 0069a6c4 005ff1a0
        Actor_EventListener_RemoveEntity(mem.I32(ent + GE.s_number));
        if (mem.U16(ent + GE.s_eType) == 0x12)
            ActorCorpse_Free(ent);                                                              // t6zm 005b8bda 005d6ac0 (GActorCorpse.cs)
        AvoidFreeEntity(ent);
        TargetRemove(ent);
        FreePlayerCorpse(ent);
        // g_utils_mp: free an ET_GENERAL FX visibility owner before its slot can be reused.
        if (mem.U16(ent + GE.s_eType) == T6EntityType.General)
        {
            uint blockers = T6GameMemory.Level(GL.level_locals_t.fxVisibilityEnts);
            for (uint i = 0; i < 32; ++i)
                if (mem.U32(blockers + i * 8) == ent) mem.U32(blockers + i * 8) = 0;
        }
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            EntUnlink_Internal(ent, false);
        while (mem.U32(ent + GL.gentity_t.tagChildren) is uint child && child != 0)
            EntUnlink_Internal(child, false);
        if (mem.U32(ent + GE.client) != 0)
            Com_Printf(0x19, $"G_FreeEntity: Player {mem.I32(ent + GE.s_number)} is being freed.\n");
        Com_SafeServerDObjFree(mem.I32(ent + GE.s_number));                                     // 0069a69e 0052dcb0
        G_FreeEntityAnimTree(ent);
        if ((mem.I32(ent + GE.flags) & 0x800) != 0)
            Path_ConnectPathsForEntity(ent);                                                    // 0069a6b1 006f6f70 (GPathDisconnect.cs)
        if (mem.U32(ent + (uint)GL.gentity_t.pTurretInfo) != 0)
            G_FreeTurret(ent);                                                                  // 0069a721 00573b10 (GTurret.cs)
        if (mem.U32(ent + (uint)GL.gentity_t.vehicle) != 0)
            G_FreeVehicle(ent);                                                                 // 0069a733 004582d0 (GVehicleSpawn.cs)
        G_FreeEntityPhysics(ent);                                                               // 0069a73b..0069a768 00543820 (GPhysEntity.cs)
        if (mem.U32(ent + (uint)GL.gentity_t.destructible) != 0)
            Destructible_Free(mem.U32(ent + (uint)GL.gentity_t.destructible));                  // 0069a77f 0067f2c0 (GDestructible.cs)
        SpawnSystem_ClearEntityInfluencers(ent);                                                // 0069a7b1 0042e950 (GSpawnInfluencer.cs)
        EntHandle_SetEnt(ent + GE.r_ownerNum, 0);                                               // 0069a7c7 004b6280
        EntHandle_SetEnt(ent + (uint)GL.gentity_t.parent, 0);                                   // 0069a7d4
        EntHandle_SetEnt(ent + (uint)GL.gentity_t.missileTargetEnt, 0);                         // 0069a7e1
        EntHandle_ClearAll(ent);                                                                // 0069a7e7 004e31f0
        // snd_wait owns a script string outside the registered entity F_STRING
        // fields. Release our retained owner before clearing/reusing this slot;
        // retirement cancels the wait, it does not invent a playback completion.
        sl.Scr_SetString(ref mem.U16(ent + (uint)GL.gentity_t.snd_wait), 0);
        Scr_FreeEntityConstStrings(ent);
        GscVariable.Scr_FreeEntityNum(inst, mem.I32(ent + GE.s_number), 0);
        // Retail's repulsor-entity producer omits the attractor free flag.
        // Keep its literal flag stores, but retire actual owned bound records
        // too: a recycled entity number must never inherit our live repulsor.
        if ((mem.U32(ent + GE.flags) & 0x800000) != 0 || Missile_HasAttractorRefs(ent))
            Missile_FreeAttractorRefs(ent);
        int useCount = mem.I32(ent + GE.useCount);
        mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
        mem.I32(ent + GE.eventTime) = level_time;
        if (T6GameMemory.EntNum(ent) > 0x6d)
        {
            uint last = LevelU32(GL.level_locals_t.lastFreeEnt);
            if (last == 0)
                LevelU32(GL.level_locals_t.firstFreeEnt) = ent;
            else
                mem.U32(last + GE.nextFree) = ent;
            LevelU32(GL.level_locals_t.lastFreeEnt) = ent;
            mem.U32(ent + GE.nextFree) = 0;
        }
        mem.I32(ent + GE.useCount) = (useCount + 1) % 0x3f;
    }

    // ===== t6mp ?: Scr_FreeEntityConstStrings(ent) (server 005f3f50) =====
    // Every F_STRING entity field released and cleared; attachModelNames[19] cleared, attachTagNames[19] released and
    // cleared.
    void Scr_FreeEntityConstStrings(uint ent)
    {
        foreach (T6FieldEntry f in GameFields.EntityFields)
        {
            if (EntType(f) != fieldtype_t.F_STRING)
                continue;
            uint a = ent + (uint)EntOfs(f);
            ushort s = mem.U16(a);
            if (s != 0)
                sl.SL_RemoveRefToString(s);
            mem.U16(a) = 0;
        }
        for (int i = 0; i < 19; ++i)
        {
            mem.U16(ent + (uint)GL.gentity_t.attachModelNames + (uint)i * 2) = 0;
            uint tag = ent + (uint)GL.gentity_t.attachTagNames + (uint)i * 2;
            if (mem.U16(tag) != 0)
                sl.SL_RemoveRefToString(mem.U16(tag));
            mem.U16(tag) = 0;
        }
    }

    // ===== t6mp ?: G_SetOrigin / G_SetAngle (server 00603850 / 006038a0) =====
    void G_SetOrigin(uint ent, float[] origin)
    {
        SetTrajectoryStationary(ent + GE.s_pos, origin);
        WriteVec(ent + GE.r_currentOrigin, origin);
    }

    void G_SetAngle(uint ent, float[] angles)
    {
        SetTrajectoryStationary(ent + GE.s_apos, angles);
        WriteVec(ent + GE.r_currentAngles, angles);
    }

    void SetTrajectoryStationary(uint tr, float[] b)
    {
        WriteVec(tr + (uint)GL.trajectory_t.trBase, b);
        mem.U8(tr + (uint)GL.trajectory_t.trType) = 0;
        mem.I32(tr + (uint)GL.trajectory_t.trTime) = 0;
        mem.I32(tr + (uint)GL.trajectory_t.trDuration) = 0;
        WriteVec(tr + (uint)GL.trajectory_t.trDelta, [0, 0, 0]);
    }

    float[] ReadVec(uint a) => [mem.F32(a), mem.F32(a + 4), mem.F32(a + 8)];

    void WriteVec(uint a, float[] v)
    {
        mem.F32(a) = v[0];
        mem.F32(a + 4) = v[1];
        mem.F32(a + 8) = v[2];
    }

    // ===== t6mp ?: G_SetModel(ent, name) (server 00601550) =====
    void G_SetModel(uint ent, string name) => mem.U16(ent + GE.model) = name.Length == 0 ? (ushort)0 : (ushort)G_ModelIndex(name);

    // ===== t6mp ?: G_SetModelIfLoaded(ent, name) (server 00601580) =====
    // The last configstring 0x437.. index holding the name (SL_FindLowercaseString), else 0.
    void G_SetModelIfLoaded(uint ent, string name)
    {
        if (name.Length == 0)
        {
            mem.U16(ent + GE.model) = 0;
            return;
        }
        uint s = sl.SL_FindLowercaseString(Z(name));
        int found = 0;
        for (int i = 1; i < 0x200; ++i)
        {
            if (sv_configstrings[i + 0x436] == s)
                found = i;
        }
        mem.U16(ent + GE.model) = (ushort)found;
    }

    /// <summary>cached_models[0x200]: the XModel header of each model configstring (the zone address).</summary>
    public readonly uint[] cached_models = new uint[0x200];

    // ===== t6mp ?: G_ModelIndex(name) (server 005ffe10) =====
    // "" is 0. The model's index among configstrings 0x437..0x635 (SL_FindLowercaseString), stopping at the first
    // empty one (scr_const._, the empty string); after level init an unknown model is the script error "model '%s' not
    // precached"; 0x200 is "G_ModelIndex: overflow"; else XModelPrecache_FastFile, cached_models[i], the configstring.
    public int G_ModelIndex(string name)
    {
        if (name.Length == 0)
            return 0;
        uint s = sl.SL_FindLowercaseString(Z(name));
        int i;
        for (i = 1; i < 0x200; ++i)
        {
            if (sv_configstrings[i + 0x436] == scr_const["_"])
                break;
            if (sv_configstrings[i + 0x436] == s)
                return i;
        }
        if (level_initializing == 0)
            GscVm.Scr_Error(inst, $"model '{name}' not precached", false);
        if (i == 0x200)
            throw Com_Error(1, "G_ModelIndex: overflow");
        cached_models[i] = XModelPrecache_FastFile(name);
        SV_SetConfigstring(i + 0x436, name);
        return i;
    }

    // ===== t6mp ?: XModelPrecache_FastFile (DB_FindXAssetHeader(ASSET_TYPE_XMODEL, name): the default model when
    // missing) =====
    uint XModelPrecache_FastFile(string name) => Database.FindXAssetHeader(XAssetType.XModel, name);

    // ===== t6mp 004dd050: G_LoadStructs (server 005f4980) =====
    // codescripts/struct::initstructs, then every script_struct of the entity string through G_SpawnStruct; the
    // parse point reset.
    void G_LoadStructs()
    {
        ExecThreadAndFree(g_scr_data.initstructs);
        while (G_ParseSpawnVars())
        {
            G_SpawnString("classname", "", out string? classname);
            if (classname == "script_struct")
                G_SpawnStruct();
        }
        G_ResetEntityParsePoint();
    }

    // ===== t6mp ?: G_SpawnStruct(spawnVar) (server 005f2d30) =====
    // Unless script_label is random / looper / line_emitter: createstruct (Scr_AddExecThread), its object, and every
    // spawn var that is a keys-file field set on it (SetVariableFieldValue).
    uint G_SpawnStruct()
    {
        G_SpawnString("script_label", "", out string? label);
        if (string.Equals(label, "random", StringComparison.OrdinalIgnoreCase)
            || string.Equals(label, "looper", StringComparison.OrdinalIgnoreCase)
            || string.Equals(label, "line_emitter", StringComparison.OrdinalIgnoreCase))
            return 0;
        GscVm.Scr_AddExecThread(inst, g_scr_data.createstruct, 0);
        uint parentId = GscVm.Scr_GetObject(inst, 0);
        int n = NumSpawnVars;
        for (int i = 0; i < n; ++i)
        {
            uint field = G_SetEntityScriptVariableInternal(SpawnVarKey(i), SpawnVarValue(i));
            if (field == 0)
                continue;
            uint index = GscVariable.Scr_GetVariableFieldIndex(inst, parentId, field);
            inst.gScrVmPub.inparamcount = 0;
            GscVariable.SetVariableFieldValue(inst, index, inst.vmValues[inst.gScrVmPub.top]);
            --inst.gScrVmPub.top;
        }
        return parentId;
    }

    // ===== t6mp 006eebf0: G_InitTargets (server 005fc880) =====
    // targGlob.targetCount = 0; the 32 target configstrings 0x168.. each emptied (targets[i].ent = NULL).
    void G_InitTargets()
    {
        ResetTargetRegistry();
        for (int i = 0; i < 32; ++i)
        {
            int index = 0x168 + i;
            ushort s = sv_configstrings[index];
            if (s == 0 || sl.SL_ConvertToString(s).Length == 0)
                continue;
            sl.SL_RemoveRefToString(s);
            sv_configstrings[index] = (ushort)sl.SL_GetString(Z(""), 0, 1);
            if (sv_state == serverState_t.SS_GAME || sv_restarting != 0)
                throw Trap(0x006eebf0, "G_InitTargets: clearing a target configstring in game (the server command path)");
        }
    }

    // ---- spawn functions ----

    // ===== t6mp 00530270: SP_info_notnull (server 005a5fe0) =====
    void SP_info_notnull(uint ent) => G_SetOrigin(ent, ReadVec(ent + GE.r_currentOrigin));

    // ===== t6mp ?: InitScriptMover (server 005f12b0) =====
    void InitScriptMover(uint ent)
    {
        mem.I32(ent + GE.s_eFlags) |= 0x10;
        mem.U8(ent + GE.handler) = 8;
        mem.U8(ent + GE.r_svFlags) = 0;
        mem.I16(ent + GE.s_eType) = 6;
        WriteVec(ent + GE.s_pos + (uint)GL.trajectory_t.trBase, ReadVec(ent + GE.r_currentOrigin));
        mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType) = 0;
        WriteVec(ent + GE.s_apos + (uint)GL.trajectory_t.trBase, ReadVec(ent + GE.r_currentAngles));
        mem.I32(ent + GE.flags) |= 0x1000;
        mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) = 0;
    }

    // ===== t6mp 00491e30: SP_script_origin (server 005f1450) =====
    void SP_script_origin(uint ent)
    {
        InitScriptMover(ent);
        mem.I32(ent + GE.r_contents) = 0;
        SV_LinkEntity(ent);
        mem.U8(ent + GE.r_svFlags) |= 1;
    }

    // ===== t6mp 0058ff20: SP_script_model (server 005f13b0) =====
    // G_DObjUpdate (the model's DObj), InitScriptMover, svFlags |= 4, contents 0x2080 (| the DObj's contents and
    // its bounds when it has one), SV_LinkEntity, handler 9, spawnflags 1: flags |= 0x40000800.
    void SP_script_model(uint ent)
    {
        G_DObjUpdate(ent);                                                  // 00600f60 (GEntityModel.cs)
        InitScriptMover(ent);
        mem.U8(ent + GE.r_svFlags) |= 4;
        mem.I32(ent + GE.r_contents) = 0x2080;
        G_AddDObjContentsAndBounds(ent);                                    // 0058ff46..0058ff6f
        SV_LinkEntity(ent);
        mem.U8(ent + GE.handler) = 9;
        if ((mem.I32(ent + GE.spawnflags) & 1) != 0)
            mem.I32(ent + GE.flags) |= 0x40000800;
    }

    // ---- C runtime conversions the spawn code uses ----

    static int Atoi(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || (s[i] >= '\t' && s[i] <= '\r')))
            ++i;
        int sign = 1;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            sign = s[i++] == '-' ? -1 : 1;
        long v = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            v = unchecked(v * 10 + (s[i++] - '0'));
        return unchecked((int)(v * sign));
    }

    static double Atof(string s)
    {
        s = s.TrimStart();
        int end = 0;
        while (end < s.Length && "+-0123456789.eE".IndexOf(s[end]) >= 0)
            ++end;
        for (int n = end; n > 0; --n)
        {
            if (double.TryParse(s[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;
        }
        return 0.0;
    }

    // sscanf(value, "%f %f %f"): the fields read in order, the rest left 0.
    static float[] ScanVector(string value)
    {
        float[] v = [0, 0, 0];
        string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < 3 && i < parts.Length; ++i)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
                break;
        }
        return v;
    }
}
