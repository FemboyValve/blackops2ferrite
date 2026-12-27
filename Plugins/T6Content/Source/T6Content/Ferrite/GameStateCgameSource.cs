using System.Text;
using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Content.FerriteUi;

// ============================================================================
// The cgame's snapshot source on Ferrite (LuiCodCgame.cs): the host's game is the running play session, read through
// the SDK's generic game framework state (Engine.GameState: Unreal's AGameState / APlayerState), never through the
// project's own classes. Mapped:
//   snapshot exists     the session's GameState has begun play (AGameStateBase::HasBegunPlay)
//   serverTime          GetServerWorldTimeSeconds in milliseconds (retail: the server's level time of the snapshot);
//                       a new value is a new snapshot (the snapshot transition runs the HUD hook)
//   cg.clientNum        the local player's slot: PlayerArray index 0 (Engine.GetPlayerState(0), the session's local
//                       player); ps.clientNum the same
//   clientinfo[i]       one valid client per PlayerArray entry (the first MAX_CLIENTS), name = APlayerState name
//   hud_visible flag    clientinfo +0x65c bit 0 = PlayerState.HasPawn (the gametype's spawn-time UI flag)
//   sceneViewport       the whole display (the Ferrite viewport draws the world full screen)
//   refdef.vieworg / refdefViewAngles   the camera the engine rendered this frame (APlayerCameraManager's camera cache,
//                       Engine.GetPlayerCameraManager(0)): the game's CG_CalcViewValues result
//   predictedPlayerState.viewangles     the local controller's rotation (APlayerController::GetControlRotation)
// Everything else a t6 server sends has no generic source in the SDK (team, clan tag, weapons and ammo, momentum,
// the game end time, team scores, rounds, objectives, killcam...): those fields keep the zeroed
// value and are listed in cg.Unsourced, so the first binding that reads one reports it.
// The project supplies the local simulated origin through the plugin; travel clears that publication.
// ============================================================================
internal sealed class GameStateCgameSource : ILuiCodCgameSource
{
    // The Ferrite pawn exists before the T6 gametype has admitted/spawned the client. Normal play must wait for
    // the actual server snapshot so CL_FirstSnapshot cannot dismiss loading from that placeholder pawn.
    internal bool AwaitServerSnapshot { get; init; }
    Vector3? localPlayerOrigin;

    // The game publishes its simulated foot origin; the camera can include lean and view offsets.
    internal void SetLocalPlayerOrigin(Vector3 origin) => localPlayerOrigin = origin;
    internal void ResetLocalPlayer() => localPlayerOrigin = null;

    static readonly string[] s_unsourced =
    [
        "cgs.gameEndTime", "clientinfo.team", "clientinfo.clanAbbrev", "matchState.teamScores", "matchState.roundsPlayed",
        "ps.momentum", "ps.weapon", "predictedPlayerState.origin", "cg_entities.flagCarrier", "cg.ctfFlagState",
        "cg.serverVisibilityBits", "clientinfo.uiVisibilityFlags.1-3", "predictedPlayerState.fWeaponPosFrac",
        "predictedPlayerState.viewlocked_entNum", "cg.shellShock", "predictedPlayerState.perks", "ps.float5dc",
        "cg.thirdPerson", "cg.weaponSelect", "cg.extraCam", "predictedPlayerState.weaponstate", "cg.localObjectives",
    ];

    public bool HasSnapshot => !AwaitServerSnapshot && Engine.GameState is { HasBegunPlay: true } state && state.PlayerArray.Count > 0;

    public bool GetSnapshot(LuiCodSnapshot snapshot, LuiCodCgame cg, LuiCodCgs cgs)
    {
        if (AwaitServerSnapshot)
            return false;
        GameState? state = Engine.GameState;
        if (state == null || !state.HasBegunPlay)
            return false;
        IReadOnlyList<PlayerState> players = state.PlayerArray;
        if (players.Count == 0)
            return false;
        snapshot.serverTime = (int)Math.Floor(state.ServerWorldTimeSeconds * 1000.0);
        snapshot.ps.clientNum = 0;
        cg.clientNum = 0;
        for (int i = 0; i < LuiCodCgame.MAX_CLIENTS; ++i)
        {
            var info = cg.clientinfo[i];
            info.infoValid = i < players.Count;
            info.name = info.infoValid ? ClientName(players[i].PlayerName) : [];
            // clientInfo +0x65c bit 0 is the server's "hud_visible" client UI flag, which the MP gametype scripts
            // raise while the player is spawned (setclientuivisibilityflag("hud_visible", 1) at spawn, 0 on death /
            // intermission): the generic "the player has a pawn" (APlayerState::GetPawn). Bits 1..3 have no source.
            info.uiVisibilityFlags = info.infoValid && players[i].HasMovableObject ? 1u : 0u;
        }
        foreach (string field in s_unsourced)
            cg.Unsourced.Add(field);
        ApplyLocalPlayerOrigin(snapshot, cg, players[0].HasMovableObject);
        return true;
    }

    internal void ApplyLocalPlayerOrigin(LuiCodSnapshot snapshot, LuiCodCgame cg, bool hasMovableObject)
    {
        // Snapshot buffers alternate, so clear the previous world's origin when no pawn is available.
        Array.Clear(snapshot.ps.origin);
        cg.Unsourced.Add("predictedPlayerState.origin");
        if (!hasMovableObject)
            ResetLocalPlayer();
        if (localPlayerOrigin is { } origin && hasMovableObject)
        {
            snapshot.ps.origin[0] = origin.X;
            snapshot.ps.origin[1] = origin.Y;
            snapshot.ps.origin[2] = origin.Z;
            cg.Unsourced.Remove("predictedPlayerState.origin");
        }
    }

    public void GetView(LuiCodCgame cg)
    {
        PlayerCameraManager? camera = Engine.GetPlayerCameraManager(0);
        if (camera is { HasCameraCache: true })
        {
            MinimalViewInfo pov = camera.CameraCachePOV;
            cg.refdefVieworg[0] = pov.Location.X;
            cg.refdefVieworg[1] = pov.Location.Y;
            cg.refdefVieworg[2] = pov.Location.Z;
            cg.refdefViewAngles[0] = pov.Rotation.Pitch;
            cg.refdefViewAngles[1] = pov.Rotation.Yaw;
            cg.refdefViewAngles[2] = pov.Rotation.Roll;
        }
        else
        {
            cg.Unsourced.Add("cg.refdef.vieworg");
            cg.Unsourced.Add("cg.refdefViewAngles");
        }
        if (Engine.GetPlayerController(0) is { } controller && camera is { HasCameraCache: true })
        {
            EulerRotation control = controller.ControlRotation;
            cg.predictedViewAngles[0] = control.Pitch;
            cg.predictedViewAngles[1] = control.Yaw;
            cg.predictedViewAngles[2] = control.Roll;
        }
        else
            cg.Unsourced.Add("predictedPlayerState.viewangles");
    }

    // The Ferrite viewport renders the session's world over the whole display: {0, 0, 1, 1}.
    public void GetSceneViewport(Span<float> viewport)
    {
        viewport[0] = 0.0f;
        viewport[1] = 0.0f;
        viewport[2] = 1.0f;
        viewport[3] = 1.0f;
    }

    // clientInfo_t.name is char[32]: the UTF-8 bytes of the name, at most 31 of them.
    static byte[] ClientName(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        return bytes.Length <= 31 ? bytes : bytes[..31];
    }
}
