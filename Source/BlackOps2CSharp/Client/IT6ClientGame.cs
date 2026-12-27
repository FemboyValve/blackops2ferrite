using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The client half's context (task B1). Everything the cgame reads that is not the snapshot stream, grouped by the retail owner that
// holds it. T6ListenClientGame (Client/T6ListenClientGame.cs) is the listen host's context: the retail listen-host shortcut, the
// SAME objects as the server (shared process globals). A remote client later supplies its own owners; only IT6ListenServerImage is
// absent there (a remote client has no server memory to read).
// ============================================================================

/// <summary>The loaded fastfiles' asset database (DB_FindXAssetHeader, DB_GetXAssetTypeSize's owner).</summary>
internal interface IT6ClientDatabase
{
    XAssetDatabase Database { get; }
}

/// <summary>The script process (T6ScriptProcess): the string list (SL_*) and the client script instance (SCRIPTINSTANCE_CLIENT).</summary>
internal interface IT6ClientScriptProcess
{
    GscStringList sl { get; }
    /// <summary>SCRIPTINSTANCE_CLIENT, the instance every client builtin runs on.</summary>
    GscInstance clientInst { get; }
}

/// <summary>What the cgame's script host is bound to besides the process (not process-owned: the game's environment and server instance).</summary>
internal interface IT6ClientScriptBindings
{
    /// <summary>The host environment of the client script instance (Com_Printf of its VM).</summary>
    T6ServerEnvironment ClientScriptEnvironment { get; }
    /// <summary>SCRIPTINSTANCE_SERVER (instance 0). Retail quirk, not a client read: the client useweaponmodel builtin (007cf1c1)
    /// reads its render options parameter from instance 0 (Client/T6ClientScriptEntityModels.cs).</summary>
    GscInstance ServerInstance { get; }
}

/// <summary>BG_Weapons / the weapon def table, the live weapon dvars and the G_/BG_ weapon lookups.</summary>
internal interface IT6ClientWeapons
{
    BgWeapons WeaponRegistry { get; }
    IT6WeaponDefs WeaponDefs { get; }
    T6LiveWeaponDvars LiveWeaponDvars { get; }
    uint G_GetWeaponForFullName(string name);
    string? WorldModelName(uint weapon, int index);
    ushort[] WeaponHideTags(uint weapon);
}

/// <summary>The vehicle def table (the vehicle asset registry) and the generic def field reader the cgame shares with the server.</summary>
internal interface IT6ClientVehicles
{
    T6VehicleDefs VehicleDefs { get; }
    void VehicleDef_GetGenericField(GscInstance inst, uint def, fieldtype_t type, int ofs, string field);
}

/// <summary>cm / CG_Trace / gjk: the loaded level's collision data and the queries the cgame runs over it.</summary>
internal interface IT6ClientCollision
{
    T6WorldExtractor.CollisionData LevelCollision { get; }
    uint LevelClipMapHeader();
    IReadOnlyList<byte[]> CM_ClientEntityStrings();
    (Vector3 Mins, Vector3 Maxs) CM_ModelBounds(int model);
    uint CM_SubmodelContents(int model);
    T6Trace CM_PointTraceWorld(Vector3 start, Vector3 end, uint mask);
    T6Trace CM_PointTraceStaticModels(Vector3 start, Vector3 end, uint mask, T6Trace trace);
    void CM_TransformedSubmodelTrace(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
        uint model, uint mask, Vector3 origin, Vector3 angles, ref T6Trace trace);
    bool CM_BoxStartsSolid(Vector3 mins, Vector3 maxs, uint model, Vector3 origin, Vector3 angles);
    int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx);
    int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx,
        out float fraction);
    void Gjk_PreflightBrushModel(ushort model);
    void Gjk_CreateDObjGeom(uint[]? models, T6GjkQueryOutput output, int brushMask, bool fallback, int contents);
    void Gjk_CreateBrushModelGeom(ushort brushModel, int mask, T6GjkQueryOutput output);
    void Gjk_AddGlass(T6GjkQueryInput input, uint glass, T6GjkQueryOutput output);
}

/// <summary>The anim trees the cgame reads: the server-built script mover / player trees (by name) and the actor (AI type) tables.</summary>
internal interface IT6ClientAnimTrees
{
    T6AnimTreeNode?[]? ServerAnimTreeEntriesForClient(string name);
    T6XAnims ResolveActorAnimTree(byte aiType);
    T6ServerGame.ActorAnimStateRow BG_ActorAnimStateRow(byte aiType, int state, int sub);
    /// <summary>CSC precacheanimstatedef of a client with no local server (t6zm 007cd000): the client's own BG_AnimStateDef_Precache.</summary>
    void ClientPrecacheActorAnimStateDef(int aiType, string animTreeName, string stateDefName);
}

/// <summary>The cgame process global the rand()-using builtins advance (task B3; T6CgameGlobals).</summary>
internal interface IT6CgameRandom
{
    /// <summary>The CRT rand() seed (holdrand, t6 d631f8) the client's rand()-using builtins advance.</summary>
    ref uint holdrand_d631f8 { get; }
}

/// <summary>cgameGlob / cgs and the process globals the cgame reads: the CRT random seed, the session mode, the dvar owner, the map
/// and the clock of the level, the dedicated flag, the physics world.</summary>
internal interface IT6CgameGlobals : IT6CgameRandom
{
    /// <summary>sSessionModeState as Pmove / the cgame read it (bit 0x10 = zombies).</summary>
    uint SessionModeStateForPmove { get; }
    Dvars Dvars { get; }
    string MapName { get; }
    /// <summary>The serverinfo the cgame reads (CG_ParseServerInfo: mapname, g_gametype, com_maxclients, sv_hostname, sv_privateClientsForClients).
    /// The listen host reads the shared dvars; a remote client holds what its gamestate's configstring 0 carried (T6ClientGamestateConfig).</summary>
    T6ClientServerInfo ServerInfo { get; }
    /// <summary>level.time (the server's frame time; the cgame's levelTime reader).</summary>
    int level_time { get; }
    /// <summary>The "dedicated" dvar is not 0 (the entity anim rate tables' dedicated case).</summary>
    bool EntityAnimRateDedicated { get; }
    T6PhysWorld PhysWorld { get; }
}

/// <summary>The listen server's memory image read directly (g_entities, the heli height patches). A remote client has none: its
/// <see cref="IT6ClientGame.ServerImage"/> is null and the readers see an empty server.</summary>
internal interface IT6ListenServerImage
{
    T6GameMemory Memory { get; }
    /// <summary>The enabled-or-not heli_height_lock patches mapped in the image (0 when none are mapped).</summary>
    int HeliHeightPatchCount { get; }
}

/// <summary>The client game context: what the cgame reads besides its snapshot stream.</summary>
internal interface IT6ClientGame : IT6ClientDatabase, IT6ClientScriptProcess, IT6ClientScriptBindings, IT6ClientWeapons, IT6ClientVehicles,
    IT6ClientCollision, IT6ClientAnimTrees, IT6CgameGlobals
{
    /// <summary>Null on a remote client (nothing to read); the listen host's server memory otherwise.</summary>
    IT6ListenServerImage? ServerImage { get; }
}
