namespace T6.Game;

// ============================================================================
// What a loaded world's session request (WalkingCharacter -> T6RemoteClientHost) means for the remote connection of its host.
//
// A party client preloads the map in CL_ConnectFromParty (005525a0 -> 005524d0) and CL_ParseGamestate then skips the level load on CUI flag 8 (cl_cgame_mp.cpp:1012-1040), so the
// ONE load can finish before the gamestate arrives (driver still in Handshake) or after it (driver in Loading). A request that finds the preloaded level while the gamestate is
// still to come waits (it neither boots a listen server nor gives up); the request that finds the driver in Loading for the same map joins.
// ============================================================================
internal enum T6RemoteSessionRequest
{
    /// <summary>No remote connection wants this world: the listen server path (as without a connect).</summary>
    NotRemote,
    /// <summary>A connection is in its handshake and the loaded level is the one it preloaded: retry until its gamestate arrives.</summary>
    WaitForGamestate,
    /// <summary>The gamestate named another level than the loaded one.</summary>
    MapMismatch,
    /// <summary>The gamestate is parsed, the connection waits in Loading and the loaded level is its level: join.</summary>
    Join,
}

internal static class T6RemoteSessionRequests
{
    public static T6RemoteSessionRequest Classify(T6RemoteClientDriver.Stage stage, string? preloadedMap, string levelMap, string loadedMap) => stage switch
    {
        T6RemoteClientDriver.Stage.Loading => string.Equals(levelMap, loadedMap, StringComparison.OrdinalIgnoreCase)
            ? T6RemoteSessionRequest.Join : T6RemoteSessionRequest.MapMismatch,
        T6RemoteClientDriver.Stage.Handshake when !string.IsNullOrEmpty(preloadedMap) && string.Equals(preloadedMap, loadedMap, StringComparison.OrdinalIgnoreCase)
            => T6RemoteSessionRequest.WaitForGamestate,
        _ => T6RemoteSessionRequest.NotRemote,
    };
}
