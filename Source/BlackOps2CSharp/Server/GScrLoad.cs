using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// g_scr_main_mp: the server script load (GScr_LoadScripts and its loaders) and g_scr_data, the script entry points
// the game calls. t6mp's GScr_LoadScripts (0048b880) differs from the dedicated server's (005ccb40): MP has no
// GScr_LoadScriptsForEntities / GScr_LoadScriptAndLabel, the dog anim scripts load before the gametype, and the class
// maps + script fields (the server's GScr_PostLoadScripts) are registered inline before Scr_EndLoadScripts.
// ============================================================================

/// <summary>g_scr_data (t6mp 024277c8..02431204): the script functions the game runs, as code positions (0 = none).</summary>
internal sealed class scr_data_t
{
    public uint level_gamemode_callback_setup;   // 024277c8
    public uint levelscript;                     // 024277cc
    public uint allies, axis;                    // 024277d8 / 024277dc (the teamset scripts)
    // gametype (024277e0..)
    public uint gametype_main;                   // 024277e0
    public uint gametype_startupgametype;        // 024277e4
    public uint gametype_playerconnect;          // 024277e8
    public uint gametype_playerdisconnect;       // 024277ec
    public uint gametype_playerdamage;           // 024277f0
    public uint gametype_playerkilled;           // 024277f4
    public uint gametype_playermelee;            // 024277f8
    public uint gametype_actordamage;            // 02427808
    public uint gametype_actorkilled;            // 0242780c
    public uint gametype_vehicledamage;          // 02427810
    public uint gametype_vehicleradiusdamage;    // 02427814
    public uint gametype_playerlaststand;        // 02427818
    public uint gametype_playermigrated;         // 0242781c
    public uint gametype_hostmigration;          // 02427820
    public uint gametype_hostmigration_save;     // 02427824
    public uint gametype_prehostmigration_save;  // 02427828
    public uint delete_;                         // 024288b0
    public uint initstructs, createstruct, findstruct;   // 024288b4 / 024288b8 / 024288bc
    public readonly uint[] dogAnim = new uint[9];         // 024288c0.. (scr_animscript_t func per anim script)
    public readonly ushort[] dogAnimName = new ushort[9];
    public readonly uint[] zombieAnim = new uint[10];
    public readonly ushort[] zombieAnimName = new ushort[10];
    public readonly uint[] zombieDogAnim = new uint[9];
    public readonly ushort[] zombieDogAnimName = new ushort[9];
    public uint scripted_init;
    public uint destructible_callback;           // 024311d8
    public uint challenge_callback;              // 024311dc
    public uint gunchallenge_callback;           // 024311e0
    public uint rankup_callback;                 // 024311e4
    public uint medal_callback;                  // 024311e8
    public uint playerstat_callback;             // 024311ec
    public uint weaponstat_callback;             // 024311f0
    public uint givecontractrewards_callback;    // 024311f4
    public uint updatespawnpoints;               // 024311f8
    public uint glassSmash;                      // 024311fc
    public uint finalizeInitialization;          // 02431200
    public uint menuresponse_callback;           // 02431204
}

internal sealed partial class T6ServerGame
{
    public readonly scr_data_t g_scr_data = new();

    /// <summary>sv.securityChecksum[3] (the script checksum, program length and end - program buffer).</summary>
    public readonly int[] securityChecksum = new int[3];

    bool g_loadScripts => DvarBool("g_loadScripts");
    internal readonly List<string> DiagnosticMissingRequiredLabels = [];

    /// <summary>Source-only diagnostic of the actual server preload phase. No entities, game threads or frames run.</summary>
    internal void DiagnosticPreloadServerScripts()
    {
        env_.RunDvarCatalogStage(Dvars.BG_RegisterServerDvars);
        GscConsts.GScr_LoadConsts(sl, scr_const);
        GscVm.Scr_InitSystem(inst);
        inst.gScrVmGlob.loading = 1;
        GscVariable.Scr_AllocGameVariable(inst);
        // Model registration belongs to level initialization in the real boot.
        level_initializing = 1;
        // SV_SpawnServer normally creates the empty-string configstring
        // sentinels before G_InitGame. A source-only preload still needs them;
        // zero handles cannot stand in for that model-table contract.
        for (int i = 0; i < sv_configstrings.Length; ++i)
            if (sv_configstrings[i] == 0)
                sv_configstrings[i] = (ushort)sl.SL_GetString(Z(""), 0, 0x13);
        G_ResetEntityParsePoint();
        GScr_LoadScripts(false);
    }

    // The load-and-find step every GScr loader repeats: with g_loadScripts, Scr_LoadScript (0043b2c0) or
    // Com_Error(ERR_DROP, "Could not find script '%s'") (00c247c4), then Scr_GetFunctionHandle (00617550, allowCreate 1)
    // or Com_Error(ERR_DROP, "Could not find label '%s' in script '%s'") (00c41610); without it: 0.
    uint LoadScriptAndLabel(string filename, string label)
    {
        if (!g_loadScripts)
            return 0;
        if (GscMain.Scr_LoadScript(inst, filename) == 0)
            throw Com_Error(1, $"Could not find script '{filename}'");
        uint handle = GscObjCompiler.Scr_GetFunctionHandle(inst, filename, label, out _, true);
        // Preserve the retail nonzero missing-label stub. The diagnostic must not mistake it for a real required export.
        if (handle == inst.scriptMemory!.gServerScriptStubFunction)
            DiagnosticMissingRequiredLabels.Add($"{filename}::{label}");
        if (handle == 0)
            throw Com_Error(1, $"Could not find label '{label}' in script '{filename}'");
        return handle;
    }

    // The optional variant (CodeCallback_GlassSmash, CodeCallback_PreHostMigrationSave): no error when missing.
    uint LoadScriptAndOptionalLabel(string filename, string label)
    {
        if (!g_loadScripts)
            return 0;
        GscMain.Scr_LoadScript(inst, filename);
        return GscObjCompiler.Scr_GetFunctionHandle(inst, filename, label, out _, true);
    }

    // ===== t6mp 0048b880: GScr_LoadScripts(inst, bSaveGame) (server 005ccb40) =====
    internal void GScr_LoadScripts(bool bSaveGame)
    {
        DiagnosticMissingRequiredLabels.Clear();
        GscMain.Scr_BeginLoadScripts(inst, 1);
        g_scr_data.delete_ = LoadScriptAndLabel("codescripts/delete", "main");
        g_scr_data.initstructs = LoadScriptAndLabel("codescripts/struct", "initstructs");
        g_scr_data.createstruct = LoadScriptAndLabel("codescripts/struct", "createstruct");
        g_scr_data.findstruct = LoadScriptAndLabel("codescripts/struct", "findstruct");
        // t6zm 00581620: Zombies uses its authored callback owners. The shared medals object stays MP-named.
        bool zombies = (env_.SessionModeState() & 0x10) != 0;
        string gametypeDirectory = zombies ? "maps/mp/gametypes_zm" : "maps/mp/gametypes";
        string persistence = $"{gametypeDirectory}/_persistence";
        g_scr_data.destructible_callback = LoadScriptAndLabel(zombies ? "maps/mp/zombies/_zm" : "maps/mp/_destructible", "CodeCallback_DestructibleEvent");
        g_scr_data.updatespawnpoints = LoadScriptAndLabel($"{gametypeDirectory}/_spawning", "CodeCallback_UpdateSpawnPoints");
        g_scr_data.challenge_callback = LoadScriptAndLabel(persistence, "CodeCallback_ChallengeComplete");
        g_scr_data.gunchallenge_callback = LoadScriptAndLabel(persistence, "CodeCallback_GunChallengeComplete");
        g_scr_data.rankup_callback = LoadScriptAndLabel($"{gametypeDirectory}/_rank", "CodeCallback_RankUp");
        g_scr_data.medal_callback = LoadScriptAndLabel("maps/mp/_medals", "CodeCallback_Medal");
        g_scr_data.playerstat_callback = LoadScriptAndLabel(persistence, "CodeCallback_OnAddPlayerStat");
        g_scr_data.weaponstat_callback = LoadScriptAndLabel(persistence, "CodeCallback_OnAddWeaponStat");
        g_scr_data.givecontractrewards_callback = LoadScriptAndLabel(persistence, "giveContractRewards");
        if (zombies)
        {
            GScr_LoadZombieAnimScripts(); // t6zm 00845bd0 / 00845c80, before entity script preloads.
            GScr_LoadScriptsForZombiesEntities(bSaveGame);
            g_scr_data.scripted_init = GScr_LoadZombieScriptedInit(); // t6zm 00592ab0.
        }
        else
            GScr_LoadDogAnimScripts();                                              // 0048beb0 008478e0
        GScr_LoadGameTypeScript();                                                  // 0048beb5 00581230
        GScr_LoadLevelScript();                                                     // 0048beba 00847af0
        // 0048bebf: unless bSaveGame, 00573c90(inst, &sv.securityChecksum): the checksum, programLen and
        // endScriptBuffer - programBuffer of the instance.
        if (!bSaveGame)
        {
            securityChecksum[0] = (int)inst.gScrVarPub.checksum;
            securityChecksum[1] = (int)inst.gScrCompilePub.programLen;
            securityChecksum[2] = (int)(inst.gScrVarPub.endScriptBuffer - inst.gScrVarPub.programBuffer);
        }
        // 0048bed1: unless G_ExitAfterConnectPaths (0043b6d0: g_connectpaths >= 2), Path_CallFunctionForNodes (006badb0,
        // with 00847980): the pathnodes' script functions. MP maps have no pathnode scripts in the port's world yet.
        if (!G_ExitAfterConnectPaths())
            PortOmitted(0x006badb0, "Path_CallFunctionForNodes", "pathnodes are not ported (no node has a script function)");
        // 0048bee9: 00909e90(inst): the empty stub.
        // 0048bef4..0048bf02: the six class maps (00467a90(inst, classnum), classnum 0..5): entArrayId then id, each a
        // new empty array.
        Scr_AllocClassMaps();
        GScr_AddFieldsForEntity();                                                  // 0048bf04 004b5f80
        GScr_AddFields(GameFields.HudElemFields, 1, 0);                             // 0048bf09 0049a710
        GScr_AddFields(GameFields.PathnodeFields, 2, 0);                            // 0048bf0e 004bdf20
        GScr_AddFields(GameFields.VehicleNodeFields, 3, 0);                         // 0048bf13 00540640
        Scr_AddFields_FastFile("radiant", "txt");                                   // 0048bf18 006cdf90
        // 0048bf1e 005905c0(inst): LoadScriptGDB ("zone_source/english", "scriptgdb.clump"): the script debugger's
        // database (developer tooling, no script-observable state).
        PortOmitted(0x005905c0, "LoadScriptGDB", "the script debugger's database (no script-observable state)");
        GscMain.Scr_EndLoadScripts(inst);                                          // 0048bf24 00586220
    }

    // ===== t6mp 0043b6d0: G_ExitAfterConnectPaths =====
    bool G_ExitAfterConnectPaths() => DvarInt("g_connectpaths") >= 2;

    // ===== t6mp 00467a90: the class map of a classnum (server: GScr_PostLoadScripts' loop) =====
    // entArrayId, then id: each a new object typed VAR_ARRAY (0x15) with u 0 (t6mp stores entArrayId at +4, id at +0
    // of the 0x10-byte gScrClassMap entry).
    void Scr_AllocClassMap(int classnum)
    {
        inst.gScrClassMap[classnum].entArrayId = GscVariable.Scr_AllocArray(inst);
        inst.gScrClassMap[classnum].id = GscVariable.Scr_AllocArray(inst);
    }

    /// <summary>GScr_LoadScripts' loop over the six class maps (0048bef4..0048bf02); the hud rig boots the VM without loading
    /// scripts and runs the same loop.</summary>
    internal void Scr_AllocClassMaps()
    {
        for (int classnum = 0; classnum < 6; ++classnum)
            Scr_AllocClassMap(classnum);
    }

    // ===== t6mp 004ae4a0: Scr_AddClassField(inst, classnum, name, offset) =====
    // The canonical name (SL_GetCanonicalString 006e9b30, bytecode 1) - 0x800000 as an array index under the class's
    // field object (GetNewVariableIndexInternal2 008f2da0: a new child prepended to the siblings), typed 7 (VAR_INTEGER)
    // with the offset.
    void Scr_AddClassField(int classnum, string name, uint offset)
    {
        uint parentId = inst.gScrClassMap[classnum].id;
        uint canonical = GscObjCompiler.SL_GetCanonicalString(inst, name, true);
        uint key = (canonical + 0xff800000) & 0xffffff;
        uint bucket = (parentId * 0x65 + key) & 0x1ffff;
        uint match = key >> 8 | parentId << 16;
        uint index = GscVariable.GetNewVariableIndexInternal2(inst, parentId, key, bucket, match);
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
        child.type = 7;
        child.u = offset & 0xffff;
    }

    void GScr_AddFields(T6FieldEntry[] table, int classnum, uint classBits)
    {
        for (int i = 0; i < table.Length; ++i)
            Scr_AddClassField(classnum, table[i].Name, (uint)i | classBits);
    }

    // ===== t6mp 004b5f80: GScr_AddFieldsForEntity (server 005f3810) =====
    // The entity fields, then (tail calls) the actor (0058e4e0, | 0x4000), sentient (0042ec10, | 0x2000), client
    // (0048afe0, | 0x6000) and vehicle (005ccf90, | 0x8000) fields, all on classnum 0.
    void GScr_AddFieldsForEntity()
    {
        GScr_AddFields(GameFields.EntityFields, 0, 0);
        GScr_AddFields(GameFields.ActorFields, 0, 0x4000);
        GScr_AddFields(GameFields.SentientFields, 0, 0x2000);
        GScr_AddFields(GameFields.ClientFields, 0, 0x6000);
        GScr_AddFields(GameFields.VehicleFields, 0, 0x8000);
    }

    // ===== t6mp 008478e0: GScr_LoadDogAnimScripts =====
    // The nine dog anim scripts through 00847830 (maps/mp/animscripts/<name>: the name's script string (00501a60,
    // SL_GetString type 1) and main) into g_scr_data.dogAnim; g_animScriptTable[0] = &g_scr_data.dogAnim.
    void GScr_LoadDogAnimScripts()
    {
        string[] names = ["dog_combat", "dog_death", "dog_init", "dog_pain", "dog_move", "dog_stop", "dog_flashed", "dog_jump", "dog_turn"];
        for (int i = 0; i < names.Length; ++i)
        {
            // 00847830: Com_sprintf(buf, 0x40, "maps/mp/animscripts/%s"); anim.name = SL_GetString(name, 1).
            string filename = $"maps/mp/animscripts/{names[i]}";
            g_scr_data.dogAnimName[i] = (ushort)sl.SL_GetString(Z(names[i]), 1, 6);
            g_scr_data.dogAnim[i] = LoadScriptAndLabel(filename, "main");
        }
    }

    // t6zm 00845bd0 / 00845c80: two separate authored animation sets, with zm_scripted only in the zombie set.
    void GScr_LoadZombieAnimScripts()
    {
        string[] zombie = ["zm_combat", "zm_death", "zm_init", "zm_pain", "zm_move", "zm_scripted", "zm_stop", "zm_flashed", "zm_jump", "zm_turn"];
        string[] dog = ["zm_dog_combat", "zm_dog_death", "zm_dog_init", "zm_dog_pain", "zm_dog_move", "zm_dog_stop", "zm_dog_flashed", "zm_dog_jump", "zm_dog_turn"];
        LoadAnimScripts(zombie, g_scr_data.zombieAnim, g_scr_data.zombieAnimName);
        LoadAnimScripts(dog, g_scr_data.zombieDogAnim, g_scr_data.zombieDogAnimName);
    }

    void LoadAnimScripts(string[] names, uint[] handles, ushort[] scriptNames)
    {
        for (int i = 0; i < names.Length; ++i)
        {
            scriptNames[i] = (ushort)sl.SL_GetString(Z(names[i]), 1, 6);
            handles[i] = LoadScriptAndLabel($"maps/mp/animscripts/{names[i]}", "main");
        }
    }

    // File-data type 0 owns the main/precache/spawner handles for each distinct authored actor type.
    // These are script preload owners, not allocated actor slots or an implementation of SP_actor.
    internal sealed record ActorTypeScripts(uint Main, uint Precache, uint Spawner);
    internal readonly Dictionary<string, ActorTypeScripts> actorTypeScripts = new(StringComparer.OrdinalIgnoreCase);

    // t6zm 00845e90: entity walk before the gametype/level scripts. WorldObject prefixes compare ignoring case;
    // barriers compare case-sensitively. Reset the parse point before the later real entity spawn walk.
    void GScr_LoadScriptsForZombiesEntities(bool bSaveGame)
    {
        if (bSaveGame)
            throw Trap(0x00845e90, "GScr_LoadScriptsForEntities: savegame actor/barrier owners are not ported");
        actorTypeScripts.Clear();
        RetireZBarrierPreloads();
        G_ResetEntityParsePoint();
        try
        {
            if (!G_ParseSpawnVars())
                throw Com_Error(1, "GScr_LoadScriptsForEntities: no entities");
            while (G_ParseSpawnVars())
            {
                G_SpawnString("classname", "", out string? classname);
                if (classname == null) continue;
                if (classname.StartsWith("actor_", StringComparison.OrdinalIgnoreCase))
                {
                    string type = classname[6..];
                    if (!actorTypeScripts.ContainsKey(type))
                    {
                        string filename = $"aitype/{type}";
                        actorTypeScripts.Add(type, new(LoadScriptAndLabel(filename, "main"),
                            LoadScriptAndLabel(filename, "precache"), LoadScriptAndLabel(filename, "spawner")));
                    }
                }
                else if (classname.StartsWith("zbarrier_", StringComparison.Ordinal))
                    PreloadZBarrierType(classname[9..]);
            }
        }
        finally { G_ResetEntityParsePoint(); }
    }

    // t6zm 00592ab0: missing script returns zero without printing; disabled scripts return one.
    uint GScr_LoadZombieScriptedInit()
    {
        if (!g_loadScripts) return 1;
        const string filename = "maps/mp/animscripts/zm_scripted";
        if (GscMain.Scr_LoadScript(inst, filename) == 0)
            return 0;
        return GscObjCompiler.Scr_GetFunctionHandle(inst, filename, "init", out _, true);
    }

    // ===== t6mp 00581230: GScr_LoadGameTypeScript (server 005ca0d0) =====
    void GScr_LoadGameTypeScript()
    {
        string gametype = S(DvarString("g_gametype"));
        // t6zm 0052a1c0 uses the same callback label policy under gametypes_zm.
        string directory = (env_.SessionModeState() & 0x10) != 0 ? "maps/mp/gametypes_zm" : "maps/mp/gametypes";
        string filename = $"{directory}/{gametype}";
        string cb = $"{directory}/_callbacksetup";
        g_scr_data.gametype_main = LoadScriptAndLabel(filename, "main");
        g_scr_data.gametype_startupgametype = LoadScriptAndLabel(cb, "CodeCallback_StartGameType");
        g_scr_data.gametype_playerconnect = LoadScriptAndLabel(cb, "CodeCallback_PlayerConnect");
        g_scr_data.gametype_playerdisconnect = LoadScriptAndLabel(cb, "CodeCallback_PlayerDisconnect");
        g_scr_data.gametype_playerdamage = LoadScriptAndLabel(cb, "CodeCallback_PlayerDamage");
        g_scr_data.gametype_playerkilled = LoadScriptAndLabel(cb, "CodeCallback_PlayerKilled");
        g_scr_data.gametype_playermelee = LoadScriptAndLabel(cb, "CodeCallback_PlayerMelee");
        g_scr_data.gametype_actordamage = LoadScriptAndLabel(cb, "CodeCallback_ActorDamage");
        g_scr_data.gametype_actorkilled = LoadScriptAndLabel(cb, "CodeCallback_ActorKilled");
        g_scr_data.gametype_vehicledamage = LoadScriptAndLabel(cb, "CodeCallback_VehicleDamage");
        g_scr_data.gametype_vehicleradiusdamage = LoadScriptAndLabel(cb, "CodeCallback_VehicleRadiusDamage");
        g_scr_data.gametype_playerlaststand = LoadScriptAndLabel(cb, "CodeCallback_PlayerLastStand");
        g_scr_data.glassSmash = LoadScriptAndOptionalLabel(cb, "CodeCallback_GlassSmash");
        g_scr_data.finalizeInitialization = LoadScriptAndLabel(cb, "CodeCallback_FinalizeInitialization");
        g_scr_data.gametype_playermigrated = LoadScriptAndLabel(cb, "CodeCallback_PlayerMigrated");
        g_scr_data.gametype_hostmigration = LoadScriptAndLabel(cb, "CodeCallback_HostMigration");
        g_scr_data.gametype_hostmigration_save = LoadScriptAndLabel(cb, "CodeCallback_HostMigrationSave");
        g_scr_data.gametype_prehostmigration_save = LoadScriptAndOptionalLabel(cb, "CodeCallback_PreHostMigrationSave");
        g_scr_data.menuresponse_callback = LoadScriptAndLabel(cb, "CodeCallback_MenuResponse");
    }

    // ===== t6mp 00847af0: GScr_LoadLevelScript =====
    // mapname (Dvar_RegisterString("mapname", "", 0x44) returns the registered one): "maps/mp/%s". With
    // g_loadScripts: Scr_LoadScript and the optional "gamemode_callback_setup" (Scr_GetFunctionHandle, no error), then
    // Scr_LoadScript again and the optional "main" (the level script; t6mp neither checks the load nor the label).
    // Unless G_ExitAfterConnectPaths: the teamset scripts of the map's allies (006bb950: 00889880 with 1) and axis
    // (00523050) factions: "maps/mp/teams/_teamset_%s" and its main, when the map names one.
    void GScr_LoadLevelScript()
    {
        Dvar mapname = Dvars.Dvar_RegisterString("mapname"u8, ""u8, 0x44, "");
        string map = S(Dvars.Dvar_GetString(mapname));
        string filename = $"maps/mp/{map}";
        uint handle = 0;
        if (g_loadScripts)
        {
            GscMain.Scr_LoadScript(inst, filename);
            handle = GscObjCompiler.Scr_GetFunctionHandle(inst, filename, "gamemode_callback_setup", out _, true);
        }
        g_scr_data.level_gamemode_callback_setup = handle;
        handle = 0;
        if (g_loadScripts)
        {
            GscMain.Scr_LoadScript(inst, filename);
            handle = GscObjCompiler.Scr_GetFunctionHandle(inst, filename, "main", out _, true);
        }
        g_scr_data.levelscript = handle;
        g_scr_data.allies = 0;
        g_scr_data.axis = 0;
        // t6zm 00846630 ends after the level labels and connect-path predicate: there are no MP teamset loads.
        if (G_ExitAfterConnectPaths() || (env_.SessionModeState() & 0x10) != 0)
            return;
        string? allies = TeamsetFaction(map, 1);
        if (allies != null)
            g_scr_data.allies = LoadTeamsetMain(allies);
        string? axis = TeamsetFaction(map, 2);
        if (axis != null)
            g_scr_data.axis = LoadTeamsetMain(axis);
    }

    uint LoadTeamsetMain(string faction)
    {
        string filename = $"maps/mp/teams/_teamset_{faction}";
        if (!g_loadScripts)
            return 0;
        GscMain.Scr_LoadScript(inst, filename);
        return GscObjCompiler.Scr_GetFunctionHandle(inst, filename, "main", out _, true);
    }

    // t6mp 006bb950 (allies: 00889880 with 1) / 00523050 (axis): Com_FactionLookup(map, team) -- the gametype setting
    // teamCount (006c43c0(4), Com_GametypeSettings_GetSettingUInt) at 3 or more selects "multiteam" (allies) or none,
    // else the mapsTable faction -- the lookup the zone loader's faction zones use (XAssetDatabase.FactionLookup).
    string? TeamsetFaction(string map, int team) =>
        Database.FactionLookup(map, team, (int)env_.GametypeSettings.Com_GametypeSettings_GetSettingUInt(4));

    // ===== t6mp 00847a20: GScr_RebuildLevelZBarrierArray() (server 005cbae0; G_InitGame 006a24xx via the 00411730 thunk, restart only) =====
    // A restart keeps the compiled scripts, so only the entity string is walked again: the worldspawn entity must exist ("GScr_LoadScriptsForEntities: no
    // entities" otherwise); every later entity whose classname starts with "zbarrier_" names a zbarrier type file (the file-data hash, type 3) that
    // is entered once in level.zbarrierTypes; retained preload owners are reused
    // and the parse point then returns to the start of the entity string.
    void GScr_RebuildLevelZBarrierArray()
    {
        G_ResetEntityParsePoint();
        levelZBarrierTypes_.Clear();
        try
        {
            if (!G_ParseSpawnVars())
                throw Com_Error(1, "\u0015GScr_LoadScriptsForEntities: no entities");
            while (G_ParseSpawnVars())
            {
                G_SpawnString("classname", "", out string? classname);
                if (classname != null && classname.StartsWith("zbarrier_", StringComparison.Ordinal))
                {
                    if (!zBarrierTypes_.TryGetValue(classname[9..], out var type))
                        throw Trap(0x00847a99, $"GScr_RebuildLevelZBarrierArray: '{classname[9..]}' has no retained preload owner");
                    if (!levelZBarrierTypes_.Contains(type)) levelZBarrierTypes_.Add(type);
                }
            }
        }
        finally { G_ResetEntityParsePoint(); } // 00847adf 006aed10
    }
}
