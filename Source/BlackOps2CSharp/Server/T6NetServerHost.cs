namespace T6.Game;

// ============================================================================
// The game side of the network endpoint (task A6): IT6SvConnectionHost / IT6SvClientMessageHost over T6ServerGame, for REMOTE clients.
// The endpoint (Server/SvConnectionless.cs) does the handshake, the netchan and the clc parse; this class is what it calls into:
//
//   DirectConnect          SV_DirectConnect 00687ae0 (T6ServerGame.SV_DirectConnect, a non-local, non-test client)
//   gamestate send         SV_SendClientGameState 006891b0 once the stats upload is complete (the endpoint's client is CS_PRIMED = 4 then, set
//                          by T6RemoteSnapshotTransport.SendGamestate as A5 requires)
//   ClientEnterWorld       SV_ClientEnterWorld 006898b0 (and the endpoint's client becomes CS_ACTIVE = 5)
//   ClientThink            SV_ClientThink 0068afd0 (it keeps its own copy of the usercmd: client_t.lastCmd)
//   ExecuteClientCommand   SV_ExecuteClientCommand 0068ab80: the ucmds table ("userinfo"), then ClientCommand(clientNum) while sv.state is SS_GAME.
//                          The endpoint handles "disconnect" (SV_Disconnect_f 006899c0). NO T6_DIAG_* path exists here, and a command named
//                          t6diag_* is refused (counted) even if a game build knew it.
//   MessageAcknowledged    SV_ExecuteClientMessage 0068b5a0's messageAcknowledge: the latency frame (SV_AcknowledgeClientMessage) and the transport's
//                          IT6ClientAckSink seam (delta base, command window, end of the gamestate resend)
//   DropClient             SV_DropClient 00688d00's game half (T6ServerGame.SV_DropClient(slot, reason, tellThem: false); the messages are the endpoint's)
//   IsTestClient           client_t.bIsTestClient
//
// REMOTE INPUT NEVER THROWS PAST THIS CLASS: any exception from the game while it serves a remote client's connect, command, usercmd or
// enter-world (a T6GameTrap for a feature the port does not have, a script error ...) drops THAT client (SV_DropClient with EXE_BAD_UPLINK and
// the exception recorded in <see cref="Faults"/>); the host and every other client continue.
//
// NOT RETAIL:
//  * The gamestate is sent by the host frame as soon as the stats upload is complete (<see cref="Frame"/>); retail's client asks for it from its connected
//    state (the sequence of CL_CheckForResend / SV_SendClientGameState's trigger is not recovered).
//  * The checksum feed is 0 on both ends: the port's gamestate does not carry sv.checksumFeed, so the usercmd XOR key is Com_HashKey(command) ^ messageNumber.
//  * The first usercmd of a packet is delta coded against T6RemoteUplinkDefaults (zero angles), see Net/T6RemoteLinkSupport.cs.
//  * The stats upload is stored per slot (<see cref="RemoteStats"/>); the per-client CAC is task B9. The host's own client keeps its in-process path.
//  * SV_SendDisconnect's reliable command for an active client is not sent (the endpoint's connectionless "disconnect <reason>" carries the reason).
//  * The download ucmds (download, nextdl, stopdl, donedl, retransdl, wwwdl), "cp" and "vdr" are not served.
// ============================================================================

internal sealed class T6NetServerHost : T6NetHostBase
{
    readonly T6ServerGame game;
    readonly T6RemoteSnapshotTransport transport;
    readonly T6SvClientCommandDispatcher dispatcher = new();
    readonly bool[] gamestateSent = new bool[T6GameMemory.MAX_CLIENTS];
    T6NetServerEndpoint? endpoint;

    /// <summary>The assembled stats upload of each remote slot (the 0xc400 byte image), null before it completed.</summary>
    public readonly byte[]?[] RemoteStats = new byte[T6GameMemory.MAX_CLIENTS][];
    public readonly int[] RemoteStatsPackets = new int[T6GameMemory.MAX_CLIENTS];

    /// <summary>Exceptions of the game while serving a remote client (slot, where, exception text): each one dropped that client.</summary>
    public readonly List<(int Slot, string Where, string Text)> Faults = [];
    /// <summary>Remote commands named t6diag_* that were refused.</summary>
    public int DiagnosticsRefused;
    public int Connects, Refusals, GamestatesSent, EnterWorlds, Thinks, CommandsRun, ResendRequests, Drops;
    public readonly List<(int Slot, string Reason)> DropLog = [];

    public T6NetServerHost(T6ServerGame game, T6RemoteSnapshotTransport transport)
    {
        this.game = game;
        this.transport = transport;
        dispatcher.GameRunning = () => game.RemoteGameRunning;
        dispatcher.GameClientCommand = (slot, args) => game.ClientCommand(slot, args);
        dispatcher.Register("userinfo", (slot, args) =>
        {
            if (args.Length >= 2)
                game.RemoteUserinfo(slot, args[1]);
        }, allowFromOldServer: false);
        transport.DropRequested += (slot, reason) => endpoint?.DropClient(slot, reason, true);
        // SV_GameDropClient 00..(sv_game.cpp:388) for a remote slot: the network half (netchan, challenge, the disconnect message) belongs to the endpoint.
        game.NetworkDropClient = (slot, reason) =>
        {
            if (!transport.IsRemote(slot) || endpoint is null)
                return false;
            endpoint.DropClient(slot, reason, true);
            return true;
        };
    }

    /// <summary>The client commands a remote client may send that the port has no retail behaviour for (<see cref="IsUnportedRemoteCommand"/>), refused with
    /// SV_DropClient instead of reaching a trap: (slot, command line).</summary>
    public readonly List<(int Slot, string Command)> UnportedCommands = [];

    /// <summary>
    /// D2: the client commands of ClientCommand (GCmds.cs) whose retail behaviour is not ported and traps there: say / say_team (Cmd_Say_f 0058dfc0, chat),
    /// callvote / vote (Cmd_CallVote_f 0058d1c0), spawndebug_user_badspawn and "mr ... badspawn" (SpawnSystem_Cmd_User_BadSpawn). A remote client can send any
    /// of them with no preconditions, so they are recognised BEFORE the game runs (the trap would otherwise be the only thing between a client and a
    /// faulted frame) and the client is dropped (NOT RETAIL; retail runs the command).
    /// </summary>
    internal static bool IsUnportedRemoteCommand(string line)
    {
        string[] args = T6SvClientCommandDispatcher.Tokenize(line);
        if (args.Length == 0)
            return false;
        bool Is(string a, string name) => string.Equals(a, name, StringComparison.OrdinalIgnoreCase);
        string c = args[0];
        if (Is(c, "say") || Is(c, "say_team") || Is(c, "callvote") || Is(c, "vote") || Is(c, "spawndebug_user_badspawn"))
            return true;
        // Cmd_MenuResponse_f 0058dcc0: the response "badspawn" is the spawn system's report (trapped), whatever the menu
        return Is(c, "mr") && args.Length == 4 && Is(args[3], "badspawn");
    }

    /// <summary>Binds the endpoint that calls this host (created with this host as its IT6SvConnectionHost).</summary>
    public void Attach(T6NetServerEndpoint serverEndpoint)
    {
        endpoint = serverEndpoint;
        transport.Attach(serverEndpoint);
    }

    public T6RemoteSnapshotTransport Transport => transport;

    // ------------------------------------------------------------------ the frame

    /// <summary>Com_EventLoop's packet pass and the per-client service: every pending datagram is parsed (usercmds run through SV_ClientThink), the
    /// clients that finished the handshake get their gamestate, the reliable fragment pump runs.</summary>
    public void Frame()
    {
        if (endpoint is null)
            return;
        endpoint.Frame();
        for (int slot = 0; slot < endpoint.Clients.Length && slot < T6GameMemory.MAX_CLIENTS; ++slot)
        {
            T6RemoteClient rc = endpoint.Clients[slot];
            if (rc.State == 3 && rc.StatsComplete && !gamestateSent[slot])
                SendGamestate(slot);
        }
        transport.Service();
    }

    void SendGamestate(int slot)
    {
        gamestateSent[slot] = true;
        try
        {
            game.SV_SendClientGameState(slot);
            ++GamestatesSent;
        }
        catch (Exception e)
        {
            Fault(slot, "SV_SendClientGameState", e);
        }
    }

    /// <summary>SV_MapRestart's tail for the remote clients (T6ListenServer, after SV_MapRestart): every client past the handshake gets the new gamestate and,
    /// as the host's own client, enters the world at once (SV_ReconnectClients 00684280 did it for an active client).</summary>
    public void AfterMapRestart()
    {
        if (endpoint is null)
            return;
        for (int slot = 0; slot < endpoint.Clients.Length && slot < T6GameMemory.MAX_CLIENTS; ++slot)
        {
            T6RemoteClient rc = endpoint.Clients[slot];
            if (rc.State < 4 || !transport.IsRemote(slot) || game.svs_clients[slot].state <= 1)
                continue;
            try
            {
                game.SV_SendClientGameState(slot);
                if (game.svs_clients[slot].state == 4)
                {
                    game.SV_ClientEnterWorld(slot, new T6UserCmd { ServerTime = game.svs_time });
                    rc.State = 5;
                }
            }
            catch (Exception e)
            {
                Fault(slot, "map restart", e);
            }
        }
    }

    void Fault(int slot, string where, Exception e)
    {
        Faults.Add((slot, where, e.GetType().Name + ": " + e.Message));
        if (endpoint is not null && (uint)slot < (uint)endpoint.Clients.Length && endpoint.Clients[slot].State > 1)
            endpoint.DropClient(slot, T6SvDrop.BadUplink, true);
    }

    // ------------------------------------------------------------------ IT6SvClientMessageHost

    public override int ServerTimeMs => game.svs_time;
    public override int ServerId => game.sv_serverId;
    // NOT RETAIL: both ends use 0 (see the header).
    public override int ChecksumFeed => 0;
    public override int FloodProtect => game.RemoteFloodProtect;
    public override int LastParsedWeaponIndex => game.RemoteLastParsedWeaponIndex;
    public override string? ServerReliableCommand(int slot, int sequence) => transport.CommandText(slot, sequence);
    public override int LastUsercmdServerTime(int slot) => game.svs_clients[slot].lastCmd.ServerTime;

    // SV_UserMove 0068b0a0: the first command of a clc_move is coded against the default command of the snapshot the client acknowledged
    // (client_t.deltaMessage = messageAcknowledge); clc_moveNoDelta against zero.
    public override void GetDefaultUsercmd(int slot, Span<byte> cmd)
    {
        cmd[..T6UsercmdWire.Size].Clear();
        if (endpoint is null)
            return;
        T6SvClientUplinkState up = endpoint.Clients[slot].Uplink;
        if (up.DeltaMessage >= 0 && transport.TryGetDefaultInputs(slot, up.DeltaMessage, out T6UsercmdDefaultInputs inputs))
            T6RemoteUplinkDefaults.Fill(in inputs, cmd);
    }

    public override bool PlayerHasWeapon(int slot, uint weaponData)
    {
        try { return game.RemotePlayerHasWeapon(slot, weaponData); }
        catch (Exception e) { Fault(slot, "weapon filter", e); return false; }
    }

    public override uint PlayerWeapon(int slot) => game.RemotePlayerWeapon(slot);
    public override uint PlayerOffHandWeapon(int slot) => game.RemotePlayerOffHandWeapon(slot);

    public override void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer)
    {
        ++CommandsRun;
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("t6diag_", StringComparison.OrdinalIgnoreCase))
        {
            ++DiagnosticsRefused;        // NOT RETAIL diagnostics exist only on the host's own link (T6LocalClientLink)
            return;
        }
        try
        {
            if (clientOk && !fromOldServer && IsUnportedRemoteCommand(line))
            {
                // D2 (NOT RETAIL): see IsUnportedRemoteCommand. SV_DropClient with a reason, not a faulted frame.
                UnportedCommands.Add((slot, trimmed.Length > 120 ? trimmed[..120] : trimmed));
                if (endpoint is not null && (uint)slot < (uint)endpoint.Clients.Length && endpoint.Clients[slot].State > 1)
                    endpoint.DropClient(slot, T6SvDrop.UnsupportedCommand, true);
                return;
            }
            dispatcher.Execute(slot, line, clientOk, fromOldServer);
        }
        catch (Exception e)
        {
            Fault(slot, "client command", e);
        }
    }

    public override void ClientThink(int slot, T6UserCmd cmd)
    {
        ++Thinks;
        try
        {
            game.SV_ClientThink(slot, cmd);      // keeps its own copy (client_t.lastCmd = cmd.Copy())
        }
        catch (Exception e)
        {
            Fault(slot, "SV_ClientThink", e);
        }
    }

    public override void ClientEnterWorld(int slot, T6UserCmd firstCmd)
    {
        try
        {
            game.SV_ClientEnterWorld(slot, firstCmd);
            ++EnterWorlds;
            if (endpoint is not null)
                endpoint.Clients[slot].State = 5;
        }
        catch (Exception e)
        {
            Fault(slot, "SV_ClientEnterWorld", e);
        }
    }

    // The gamestate is resent inside every message until acknowledged (T6RemoteSnapshotTransport): nothing to do.
    public override void ResendGameState(int slot) => ++ResendRequests;

    public override void MessageAcknowledged(int slot, int messageAcknowledge)
    {
        try
        {
            game.SV_AcknowledgeClientMessage(slot, messageAcknowledge);
            if (endpoint is not null)
                transport.ClientAcknowledged(slot, new T6ClientAck(messageAcknowledge, endpoint.Clients[slot].Uplink.ReliableAcknowledge));
        }
        catch (Exception e)
        {
            Fault(slot, "acknowledge", e);
        }
    }

    // ------------------------------------------------------------------ IT6SvConnectionHost

    public override string? DirectConnect(int slot, string userinfo, bool localAddress)
    {
        try
        {
            if ((uint)slot >= (uint)game.level_maxclients || (game.svs_clients[slot].state > 1 && !transport.IsRemote(slot)))
            {
                ++Refusals;
                return "EXE_SERVERISFULL";       // the slot belongs to the host's own client or a bot
            }
            string? refused = game.SV_DirectConnect(slot, userinfo, localAddress, testClient: false);
            if (refused is not null)
            {
                ++Refusals;
                return refused;
            }
            transport.Open(slot);
            gamestateSent[slot] = false;
            RemoteStats[slot] = null;
            RemoteStatsPackets[slot] = 0;
            game.EquipRemoteClientDefaultClasses(slot);        // B9: the slot never inherits the class data of its previous client
            ++Connects;
            return null;
        }
        catch (Exception e)
        {
            Faults.Add((slot, "SV_DirectConnect", e.GetType().Name + ": " + e.Message));
            ++Refusals;
            return "EXE_SERVER_ERROR";
        }
    }

    public override void DropClient(int slot, string reason)
    {
        ++Drops;
        DropLog.Add((slot, reason));
        try
        {
            game.SV_DropClient(slot, reason, tellThem: false);
        }
        catch (Exception e)
        {
            Faults.Add((slot, "SV_DropClient", e.GetType().Name + ": " + e.Message));
        }
    }

    public override void StatsReceived(int slot, byte[] stats, int packetCount)
    {
        RemoteStats[slot] = (byte[])stats.Clone();
        RemoteStatsPackets[slot] = packetCount;
        try
        {
            // B9: the client's own stats are the buffer its loadout is read from (client_t + 0x40298)
            if (game.ReceiveRemoteClientStats(slot, stats))
                ++StatsApplied;
        }
        catch (Exception e)
        {
            Fault(slot, "stats upload", e);
        }
    }

    /// <summary>Remote stats uploads that replaced a slot's default classes (B9).</summary>
    public int StatsApplied;

    // ------------------------------------------------------------------ D1: the session lifecycle seen from the remote clients

    /// <summary>
    /// SV_FinalMessage 00690ee0 [recomp] (SV_Shutdown's first step for a running server): two passes over every client past CS_CONNECTED; a non-loopback client
    /// gets SV_SendDisconnect (below CS_ACTIVE the connectionless "disconnect &lt;reason&gt;", an active client the reliable server command; this port sends the
    /// connectionless packet in both cases, SvConnectionless.SendDisconnect). The retail snapshot write that follows each message carries the same command;
    /// the port's transport has no separate pass, the command is flushed with it. The client then shows <paramref name="reason"/> (EXE_SERVERKILLED for
    /// killserver / quit, hostquit ...). The slots are released afterwards (SV_DropAllClients).
    /// </summary>
    public void FinalMessage(string reason)
    {
        if (endpoint is null)
            return;
        for (int pass = 0; pass < 2; ++pass)
        {
            for (int slot = 0; slot < endpoint.Clients.Length && slot < T6GameMemory.MAX_CLIENTS; ++slot)
            {
                T6RemoteClient rc = endpoint.Clients[slot];
                if (rc.State > 2 && transport.IsRemote(slot))
                {
                    try
                    {
                        if (pass == 0)
                            game.RemoteSendDisconnectCommand(slot, reason);
                        transport.FlushCommands(slot);
                    }
                    catch (Exception e)
                    {
                        Faults.Add((slot, "SV_FinalMessage", e.GetType().Name + ": " + e.Message));
                    }
                    endpoint.SendFinalDisconnect(slot, reason);
                }
            }
        }
        ++FinalMessages;
        for (int slot = 0; slot < endpoint.Clients.Length && slot < T6GameMemory.MAX_CLIENTS; ++slot)
            if (endpoint.Clients[slot].State > 1 && transport.IsRemote(slot))
                endpoint.DropClient(slot, reason, false);       // SV_DropAllClients: already told
    }

    /// <summary>SV_FinalMessage runs (counter for the scenario reports).</summary>
    public int FinalMessages;

    /// <summary>
    /// SV_SpawnServer's tail for the remote clients after a FULL restart or a map change (SV_MapRestart's non-fast path, `map`): the game moved every client that was
    /// past CS_CONNECTED back to CS_CONNECTED (ClientConnect again); each remote client's endpoint state follows and the next <see cref="Frame"/> sends the new
    /// gamestate (a new serverId, the new level's configstrings). A client the game refused or dropped (the zombie, free slots) is left to the endpoint.
    /// </summary>
    public void AfterSpawnServer()
    {
        if (endpoint is null)
            return;
        for (int slot = 0; slot < endpoint.Clients.Length && slot < T6GameMemory.MAX_CLIENTS; ++slot)
        {
            T6RemoteClient rc = endpoint.Clients[slot];
            if (rc.State < 3 || !transport.IsRemote(slot))
                continue;
            if (game.svs_clients[slot].state < 3)
            {
                endpoint.DropClient(slot, T6SvDrop.BadUplink, true);          // the game refused the client's reconnect (SV_SpawnServer already dropped it)
                continue;
            }
            rc.State = 3;
            gamestateSent[slot] = false;
            ++Respawns;
        }
    }

    /// <summary>Remote clients moved back to CS_CONNECTED by a full restart (D1 counter).</summary>
    public int Respawns;

    public override bool IsTestClient(int slot) => (uint)slot < (uint)game.svs_clients.Length && game.svs_clients[slot].bIsTestClient;

    public override void ZombieFreed(int slot)
    {
        game.RemoteSlotFreed(slot);
        transport.Release(slot);
        gamestateSent[slot] = false;
    }
}
