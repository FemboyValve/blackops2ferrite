using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The client game context of a client that joined a server it does not host (task G2 C1): the remote counterpart of T6ListenClientGame.
// Nothing here reads the host's server game: ServerImage is null, the serverinfo is what the received gamestate carried, the weapon
// registry was built from the received weapon configstrings (T6ClientWeaponRegistry.CG_SetupWeaponDef, B6), the live weapon dvars are
// the client's own replicated dvars (T6ClientGamestateConfig.LiveWeaponDvars), the script process, the RNG, the database and the
// physics world are the client process's.
//
// The remaining members forward to a "client content shell" (Server/T6ServerGameClientContent.cs): a T6ServerGame that was never
// spawned and only supplies the level-content readers the port keeps behind that class (clip map queries, GJK entity geometry, vehicle
// defs, the anim trees built by ClientLoadServerSideScripts). Each of them is listed in Docs/T6OnlinePlan.md section 11 for B7..B9.
// ============================================================================

internal sealed class T6RemoteClientGame : IT6ClientGame
{
    readonly T6ServerGame content;
    readonly T6ServerEnvironment env;
    readonly Func<int> levelTime;
    readonly T6ClientServerInfo serverInfo;
    T6LiveWeaponDvars? liveWeaponDvars;

    /// <param name="content">The never-spawned content shell (<see cref="T6ServerGame.ClientAdoptLevel"/> done, scripts booted).</param>
    /// <param name="env">The client host's environment (the shell was built over it).</param>
    /// <param name="serverInfo">CG_ParseServerInfo's result over the gamestate (T6ClientGamestateConfig.ApplyGamestate).</param>
    /// <param name="levelTime">level.time as a client knows it: the newest snapshot's serverTime.</param>
    public T6RemoteClientGame(T6ServerGame content, T6ServerEnvironment env, T6ClientServerInfo serverInfo, Func<int> levelTime)
    {
        this.content = content;
        this.env = env;
        this.serverInfo = serverInfo;
        this.levelTime = levelTime;
    }

    /// <summary>The content shell (the session's teardown and diagnostics own it; the client half does not read it).</summary>
    internal T6ServerGame ContentShell => content;

    // ---- IT6ClientDatabase ----
    public XAssetDatabase Database => env.Database;

    // ---- IT6ClientScriptProcess (the process's own: T6ScriptProcess.ForHost) ----
    public GscStringList sl => env.ScriptProcess.sl;
    public GscInstance clientInst => env.ScriptProcess.clientInst;
    public T6ServerEnvironment ClientScriptEnvironment => env;
    /// <summary>SCRIPTINSTANCE_SERVER of the client process: it holds the scripts CScr_LoadServerSideScripts loaded for the anim trees.</summary>
    public GscInstance ServerInstance => content.inst;

    // ---- IT6ClientWeapons (B6: the registry the configstrings rebuilt, the client's replicated dvars) ----
    public BgWeapons WeaponRegistry => content.WeaponRegistry;
    public IT6WeaponDefs WeaponDefs => content.WeaponDefs;
    public T6LiveWeaponDvars LiveWeaponDvars => liveWeaponDvars ??= T6ClientGamestateConfig.LiveWeaponDvars(Dvars);
    public uint G_GetWeaponForFullName(string name) => content.G_GetWeaponForFullName(name);
    public string? WorldModelName(uint weapon, int index) => content.WorldModelName(weapon, index);
    public ushort[] WeaponHideTags(uint weapon) => content.WeaponHideTags(weapon);

    // ---- IT6ClientVehicles (shell: the def table is zone data) ----
    public T6VehicleDefs VehicleDefs => content.VehicleDefs;
    public void VehicleDef_GetGenericField(GscInstance inst, uint def, fieldtype_t type, int ofs, string field) =>
        content.VehicleDef_GetGenericField(inst, def, type, ofs, field);

    // ---- IT6ClientCollision (shell: the level zone's clip map) ----
    public T6WorldExtractor.CollisionData LevelCollision => content.LevelCollision;
    public uint LevelClipMapHeader() => content.LevelClipMapHeader();
    public IReadOnlyList<byte[]> CM_ClientEntityStrings() => content.CM_ClientEntityStrings();
    public (Vector3 Mins, Vector3 Maxs) CM_ModelBounds(int model) => content.CM_ModelBounds(model);
    public uint CM_SubmodelContents(int model) => content.CM_SubmodelContents(model);
    public T6Trace CM_PointTraceWorld(Vector3 start, Vector3 end, uint mask) => content.CM_PointTraceWorld(start, end, mask);
    public T6Trace CM_PointTraceStaticModels(Vector3 start, Vector3 end, uint mask, T6Trace trace) =>
        content.CM_PointTraceStaticModels(start, end, mask, trace);
    public void CM_TransformedSubmodelTrace(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
        uint model, uint mask, Vector3 origin, Vector3 angles, ref T6Trace trace) =>
        content.CM_TransformedSubmodelTrace(start, end, mins, maxs, model, mask, origin, angles, ref trace);
    public bool CM_BoxStartsSolid(Vector3 mins, Vector3 maxs, uint model, Vector3 origin, Vector3 angles) =>
        content.CM_BoxStartsSolid(mins, maxs, model, origin, angles);
    public int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx) =>
        content.CM_SightTracePoint(oldHitNum, start, end, in ctx);
    public int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx,
        out float fraction) => content.CM_SightTracePoint(oldHitNum, start, end, in ctx, out fraction);
    public void Gjk_PreflightBrushModel(ushort model) => content.Gjk_PreflightBrushModel(model);
    public void Gjk_CreateDObjGeom(uint[]? models, T6GjkQueryOutput output, int brushMask, bool fallback, int contents) =>
        content.Gjk_CreateDObjGeom(models, output, brushMask, fallback, contents);
    public void Gjk_CreateBrushModelGeom(ushort brushModel, int mask, T6GjkQueryOutput output) =>
        content.Gjk_CreateBrushModelGeom(brushModel, mask, output);
    public void Gjk_AddGlass(T6GjkQueryInput input, uint glass, T6GjkQueryOutput output) => content.Gjk_AddGlass(input, glass, output);

    // ---- IT6ClientAnimTrees: the trees the CLIENT built from its own zones (ClientLoadServerSideScripts), not the server's ----
    public T6AnimTreeNode?[]? ServerAnimTreeEntriesForClient(string name) => content.ServerAnimTreeEntriesForClient(name);
    public T6XAnims ResolveActorAnimTree(byte aiType) => content.ResolveActorAnimTree(aiType);
    public T6ServerGame.ActorAnimStateRow BG_ActorAnimStateRow(byte aiType, int state, int sub) => content.BG_ActorAnimStateRow(aiType, state, sub);
    public void ClientPrecacheActorAnimStateDef(int aiType, string animTreeName, string stateDefName) =>
        content.ClientPrecacheZombieAnimStateDef(aiType, animTreeName, stateDefName);

    // ---- IT6CgameGlobals (the process's) ----
    public ref uint holdrand_d631f8 => ref env.CgameGlobals.holdrand_d631f8;
    public uint SessionModeStateForPmove => env.SessionModeState();
    public Dvars Dvars => env.Dvars;
    public string MapName => serverInfo.MapName;
    public T6ClientServerInfo ServerInfo => serverInfo;
    public int level_time => levelTime();
    public bool EntityAnimRateDedicated => content.EntityAnimRateDedicated;
    public T6PhysWorld PhysWorld => env.PhysWorld;

    // ---- no server memory ----
    public IT6ListenServerImage? ServerImage => null;
}
