using System.Numerics;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The listen host's client game context (task B1): an adapter over the T6ServerGame that shares this process. Every member forwards
// to the SAME object the client half read directly before, so the listen host's behaviour is unchanged (retail's listen-host
// shortcut: client and server are one process with shared globals). A remote client has its own owners instead (later B tasks).
// ============================================================================

internal sealed class T6ListenClientGame(T6ServerGame game) : IT6ClientGame
{
    readonly ListenServerImage image = new(game);

    /// <summary>The server object this context adapts (the listen host's link and diagnostics own it; the client half does not read it).</summary>
    internal T6ServerGame Server => game;

    // ---- IT6ClientDatabase ----
    public XAssetDatabase Database => game.Database;

    // ---- IT6ClientScriptProcess ----
    public GscStringList sl => game.ScriptProcess.sl;
    public GscInstance clientInst => game.ScriptProcess.clientInst;
    public T6ServerEnvironment ClientScriptEnvironment => game.ClientScriptEnvironment;
    public GscInstance ServerInstance => game.inst;

    // ---- IT6ClientWeapons ----
    public BgWeapons WeaponRegistry => game.WeaponRegistry;
    public IT6WeaponDefs WeaponDefs => game.WeaponDefs;
    public T6LiveWeaponDvars LiveWeaponDvars => game.LiveWeaponDvars;
    public uint G_GetWeaponForFullName(string name) => game.G_GetWeaponForFullName(name);
    public string? WorldModelName(uint weapon, int index) => game.WorldModelName(weapon, index);
    public ushort[] WeaponHideTags(uint weapon) => game.WeaponHideTags(weapon);

    // ---- IT6ClientVehicles ----
    public T6VehicleDefs VehicleDefs => game.VehicleDefs;
    public void VehicleDef_GetGenericField(GscInstance inst, uint def, fieldtype_t type, int ofs, string field) =>
        game.VehicleDef_GetGenericField(inst, def, type, ofs, field);

    // ---- IT6ClientCollision ----
    public T6WorldExtractor.CollisionData LevelCollision => game.LevelCollision;
    public uint LevelClipMapHeader() => game.LevelClipMapHeader();
    public IReadOnlyList<byte[]> CM_ClientEntityStrings() => game.CM_ClientEntityStrings();
    public (Vector3 Mins, Vector3 Maxs) CM_ModelBounds(int model) => game.CM_ModelBounds(model);
    public uint CM_SubmodelContents(int model) => game.CM_SubmodelContents(model);
    public T6Trace CM_PointTraceWorld(Vector3 start, Vector3 end, uint mask) => game.CM_PointTraceWorld(start, end, mask);
    public T6Trace CM_PointTraceStaticModels(Vector3 start, Vector3 end, uint mask, T6Trace trace) =>
        game.CM_PointTraceStaticModels(start, end, mask, trace);
    public void CM_TransformedSubmodelTrace(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
        uint model, uint mask, Vector3 origin, Vector3 angles, ref T6Trace trace) =>
        game.CM_TransformedSubmodelTrace(start, end, mins, maxs, model, mask, origin, angles, ref trace);
    public bool CM_BoxStartsSolid(Vector3 mins, Vector3 maxs, uint model, Vector3 origin, Vector3 angles) =>
        game.CM_BoxStartsSolid(mins, maxs, model, origin, angles);
    public int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx) =>
        game.CM_SightTracePoint(oldHitNum, start, end, in ctx);
    public int CM_SightTracePoint(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, in T6ServerGame.SightContext ctx,
        out float fraction) => game.CM_SightTracePoint(oldHitNum, start, end, in ctx, out fraction);
    public void Gjk_PreflightBrushModel(ushort model) => game.Gjk_PreflightBrushModel(model);
    public void Gjk_CreateDObjGeom(uint[]? models, T6GjkQueryOutput output, int brushMask, bool fallback, int contents) =>
        game.Gjk_CreateDObjGeom(models, output, brushMask, fallback, contents);
    public void Gjk_CreateBrushModelGeom(ushort brushModel, int mask, T6GjkQueryOutput output) =>
        game.Gjk_CreateBrushModelGeom(brushModel, mask, output);
    public void Gjk_AddGlass(T6GjkQueryInput input, uint glass, T6GjkQueryOutput output) => game.Gjk_AddGlass(input, glass, output);

    // ---- IT6ClientAnimTrees ----
    public T6AnimTreeNode?[]? ServerAnimTreeEntriesForClient(string name) => game.ServerAnimTreeEntriesForClient(name);
    public T6XAnims ResolveActorAnimTree(byte aiType) => game.ResolveActorAnimTree(aiType);
    public T6ServerGame.ActorAnimStateRow BG_ActorAnimStateRow(byte aiType, int state, int sub) =>
        game.BG_ActorAnimStateRow(aiType, state, sub);
    // A listen client has sv_running: the CSC builtin returns before this (the server's precache owns the tables).
    public void ClientPrecacheActorAnimStateDef(int aiType, string animTreeName, string stateDefName) =>
        throw new InvalidOperationException("A listen client's actor anim state definitions are the server's.");

    // ---- IT6CgameGlobals ----
    public ref uint holdrand_d631f8 => ref game.CgameGlobals.holdrand_d631f8;
    public uint SessionModeStateForPmove => game.SessionModeStateForPmove;
    public Dvars Dvars => game.Dvars;
    public string MapName => game.MapName;
    public T6ClientServerInfo ServerInfo => T6ClientServerInfo.FromSharedDvars(game.Dvars, game.MapName);   // the host IS the server: CG_ParseServerInfo's inputs are its own dvars
    public int level_time => game.level_time;
    public bool EntityAnimRateDedicated => game.EntityAnimRateDedicated;
    public T6PhysWorld PhysWorld => game.PhysWorld;

    // ---- the listen server's memory ----
    public IT6ListenServerImage? ServerImage => image;

    sealed class ListenServerImage(T6ServerGame game) : IT6ListenServerImage
    {
        public T6GameMemory Memory => game.mem;
        public int HeliHeightPatchCount => game.HeliHeightPatchCount;
    }
}
