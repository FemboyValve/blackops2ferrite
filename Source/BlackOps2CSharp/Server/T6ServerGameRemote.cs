namespace T6.Game;

// ============================================================================
// The members of the server game a REMOTE client's network host needs (Server/T6NetServerHost.cs) and that are private to the game
// otherwise. A remote client reaches the game through these and through the retail entry points (SV_DirectConnect, SV_ClientThink,
// ClientCommand ...) only; nothing diagnostic (T6_DIAG_*) is reachable from here.
// ============================================================================

internal sealed partial class T6ServerGame
{
    T6PlayerState? remotePs;

    /// <summary>sv.state == SS_GAME (SV_ExecuteClientCommand 0068ab80 runs the game's ClientCommand only then).</summary>
    internal bool RemoteGameRunning => sv_state == serverState_t.SS_GAME;

    /// <summary>The sv_floodprotect dvar (0 when the dvar is not registered).</summary>
    internal int RemoteFloodProtect => DvarIntOrZero("sv_floodprotect");

    /// <summary>The newest registered weapon index (the usercmd weapon filter of SV_UserMove 0068b0a0 compares against it).</summary>
    internal int RemoteLastParsedWeaponIndex => WeaponDefs.LastParsedWeaponIndex;

    /// <summary>gclient_t.ps.weapon of a client: the weapon a filtered usercmd falls back to.</summary>
    internal uint RemotePlayerWeapon(int slot) => mem.U32(T6GameMemory.Client(slot) + GL.playerState_s.weapon);

    /// <summary>gclient_t.ps.offHandWeapon of a client.</summary>
    internal uint RemotePlayerOffHandWeapon(int slot) => mem.U32(T6GameMemory.Client(slot) + GL.playerState_s.offHandWeapon);

    /// <summary>SV_UserMove 0068b0a0's weapon filter: does the player hold <paramref name="weapon"/> (BG_PlayerHasWeapon over its playerState).</summary>
    internal bool RemotePlayerHasWeapon(int slot, uint weapon)
    {
        remotePs ??= new T6PlayerState();
        T6PlayerStateBridge.Load(mem, T6GameMemory.Client(slot), remotePs);
        return T6BgWeaponsPs.PlayerHasWeapon(remotePs, weapon);
    }

    /// <summary>SV_UpdateUserinfo_f (the ucmd "userinfo"): the sanitised string replaces client_t.userinfo, then SV_UserinfoChanged and the game's ClientUserinfoChanged.</summary>
    internal void RemoteUserinfo(int slot, string userinfo)
    {
        if ((uint)slot >= (uint)level_maxclients)
            return;
        client_t cl = svs_clients[slot];
        // D2: a client below CS_CONNECTED has no game entity yet (ClientConnect has not run), and ClientUserinfoChanged writes through it
        if (cl.state < CS_CONNECTED)
            return;
        string clean = T6InfoString.SanitizeUserinfo(userinfo, slot);
        cl.userinfo = clean.Length > 0x3ff ? clean[..0x3ff] : clean;
        SV_UserinfoChanged(cl);
        // D2: the game's callback only runs inside a running game (a loading / restarting server has no level to write the client state into)
        if (sv_state == serverState_t.SS_GAME)
            ClientUserinfoChanged(slot);
    }

    /// <summary>
    /// Set by the network host: drops a REMOTE slot through the endpoint (netchan, challenge entry, the disconnect message) and returns true; false
    /// for a slot the endpoint does not own (the host's own client, a bot), which <see cref="SV_GameDropClient"/> drops in the game only.
    /// </summary>
    internal Func<int, string, bool>? NetworkDropClient;

    // ===== sv_game.cpp:388 [recomp]: SV_GameDropClient(clientNum) =====
    // A client number inside com_maxclients: SV_DropClient(svs.clients + clientNum, "GAME_DROPPEDFORINACTIVITY", true).
    internal void SV_GameDropClient(int clientNum)
    {
        if ((uint)clientNum >= (uint)level_maxclients)
            return;
        const string reason = "GAME_DROPPEDFORINACTIVITY";
        if (NetworkDropClient?.Invoke(clientNum, reason) == true)
            return;
        SV_DropClient(clientNum, reason, true);
    }

    /// <summary>A map change on this game object (T6ListenServer.RequestMapChange): the per-level caches that are keyed on nothing but "the loaded level"
    /// are dropped before SV_SpawnServer reads the new level (the collision extraction; the entity string is keyed on the level zone).</summary>
    internal void ResetLevelForMapChange() => levelCollision_ = null;

    /// <summary>SV_FinalMessage's SV_SendDisconnect for an active remote client: the reliable server command 0x35 (SV_DropClient's state 5 arm, SvClient.cs).</summary>
    internal void RemoteSendDisconnectCommand(int slot, string reason)
    {
        if ((uint)slot >= (uint)level_maxclients || svs_clients[slot].state <= 2)
            return;
        SV_SendServerCommand(svs_clients[slot], 1, $"{(char)0x35} \"{reason.Replace("\"", "")}\"");
    }

    /// <summary>SV_CheckTimeouts' CS_ZOMBIE -> CS_FREE for a slot the network layer released.</summary>
    internal void RemoteSlotFreed(int slot)
    {
        if ((uint)slot < (uint)svs_clients.Length && svs_clients[slot].state == CS_ZOMBIE)
            svs_clients[slot].state = CS_FREE;
    }
}
