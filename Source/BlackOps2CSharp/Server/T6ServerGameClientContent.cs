using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The "client content shell" of a remote client (task G2 C1). A client that joined a server it does not host has no server game, but the
// cgame still reads level content that the port keeps behind the T6ServerGame class (the clip map and its CM_* queries, the GJK entity
// geometry, the vehicle def table, the player anim trees, the mantle bank). Those readers are instance methods of the server game over the
// level's zone data, not over entities. The shell is a T6ServerGame that is NEVER spawned: no SV_SpawnServer, no G_InitGame, no
// gentities, no clients, no snapshots (its game memory stays zero). It is the content library of the remote client's T6RemoteClientGame.
// NOT RETAIL: retail's cgame has its own cm / DObj / bg code compiled into the client; the port shares one implementation. Docs/T6OnlinePlan.md
// section 11 lists every reader that still goes through the shell (B7/B8/B9 move them).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>True for a game that serves only as the client content of a remote session (never spawned).</summary>
    internal bool IsClientContentShell { get; private set; }

    /// <summary>
    /// CM_LoadMap's client half for a remote client: the level the client's own zones hold. sv_mapname of a spawned server is what
    /// LevelCollision / the level script lookups read; the shell takes the serverinfo's mapname instead.
    /// </summary>
    internal void ClientAdoptLevel(string mapName)
    {
        MapName = mapName;
        IsClientContentShell = true;
    }

    /// <summary>
    /// CG_Init -> CGScr_LoadScriptsAndAnims 004582e0 -> CScr_LoadServerSideScripts 00457240 -> BG_LoadAnim 008317b0 ->
    /// Scr_EndLoadAnimTrees(SERVER): the client loads the server scripts of its OWN zones into SCRIPTINSTANCE_SERVER, only to build the
    /// anim trees (no entity runs, no thread, no frame). This is the managed server's preload phase (DiagnosticPreloadServerScripts:
    /// GScr_LoadScripts over the gametype and level scripts) followed by BG_LoadAnim's player tree and Scr_EndLoadAnimTrees, exactly the
    /// steps G_InitGame runs before any entity exists (GMain.cs 6a2542..6a2550). Needs: Scr_InitSystemBoot done, the weapon registry
    /// filled (CG_SetupWeaponDef), the dvars mapname / g_gametype set (CG_ParseServerInfo / CL_ParseGamestate).
    /// Not ported (so the actor trees of a Zombies client stay empty, see the report): GScr_LoadScriptsForZombiesEntities needs the
    /// entity string walk and the zombie AnimStateDef precache runs in Actor_FinishSpawningAll (a server-side entity pass).
    /// </summary>
    internal void ClientLoadServerSideScripts()
    {
        DiagnosticPreloadServerScripts();
        LoadPlayerAnimationTree();
        GscAnimTree.Scr_EndLoadAnimTrees(inst);
        level_initializing = 0;
        // CG_Init -> Mantle_CreateAnims 005028f0 (cg_main_mp.cpp): the PLAYER_MANTLE bank the prediction's pmove reads.
        CreateMantleAnimations();
    }

    /// <summary>The remote session's teardown of the shell (not a retail routine): the captured streams, the script memory's regions in the
    /// database and the game memory are released; the client keeps its database.</summary>
    internal void ClientReleaseContent()
    {
        RetireMantleAnimations();
        ReleaseHostResources();
    }
}
