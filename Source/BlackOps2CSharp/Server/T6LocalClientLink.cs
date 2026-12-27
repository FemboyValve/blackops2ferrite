namespace T6.Game;

// ============================================================================
// The listen host's in-process IT6ClientLink: the client half's calls into the server half are today's direct calls (SV_DirectConnect,
// ReceiveClientStats, SV_SendClientGameState, SV_ClientEnterWorld, the ClientCommand dispatch, SV_ClientThink,
// SV_AcknowledgeClientMessage, RefreshMeleeMovementDvars). The env-gated T6_DIAG_* diagnostic commands exist ONLY here: a remote
// client never reaches them.
// ============================================================================

internal sealed class T6LocalClientLink : IT6ClientLink
{
    readonly T6ListenServer server;
    T6ServerGame Game => server.Game;

    public T6LocalClientLink(T6ListenServer server)
    {
        this.server = server;
        // G1b: the host's own client receives decoded retail wire bytes (T6_NET_SERIALIZE=0 keeps the record loopback for comparison).
        T6SnapshotWire.Stats.Reset();
        Transport = T6SnapshotWire.SerializeEnabled
            ? new SerializingLoopbackTransport { Warn = text => server.Game.SV_TransportWarning(text) }
            : new LoopbackSnapshotTransport();
    }

    public LoopbackSnapshotTransport Transport { get; }

    public bool SessionEnded => server.SessionEnded;

    public void CL_Connect(int clientNum, string userinfo, byte[]? stats)
    {
        string? refused = Game.SV_DirectConnect(clientNum, userinfo, localAddress: true, testClient: false);
        if (refused != null)
            throw new InvalidOperationException($"the local client was refused: {refused}");
        if (stats is not null)
            Game.ReceiveClientStats(clientNum, stats);
        Game.SV_SendClientGameState(clientNum);
        Game.SV_ClientEnterWorld(clientNum, new T6UserCmd { ServerTime = Game.svs_time });
    }

    public void CL_AddReliableCommand(int clientNum, string[] args)
    {
        // NOT RETAIL: the diagnostic streak grant, only with T6_DIAG_GIVEKILLSTREAK=1 (GKillstreakGrantDiagnostic.cs).
        if (Game.KillstreakGrantClientCommand(clientNum, args)) return;
        // NOT RETAIL: the graphics harness' fixed pose, only with T6_DIAG_SETVIEWPOS=1 (GViewPosDiagnostic.cs).
        if (Game.ViewPosClientCommand(clientNum, args)) return;
        // NOT RETAIL: the client mover probe's moving platform, only with T6_DIAG_MOVERPLATFORM=1 (GMoverPlatformDiagnostic.cs).
        if (Game.MoverPlatformClientCommand(clientNum, args)) return;
        // NOT RETAIL: the power-up flow's drop threshold, only with T6_DIAG_ZOMBIE_DROP_ITEM=1 (GZPowerupsDropDiagnostic.cs).
        if (Game.PowerupDropItemClientCommand(clientNum, args)) return;
        // NOT RETAIL: the carpenter / fire-sale flows' level threads, only with T6_DIAG_ZOMBIE_POWERUP_PATHS=1 (GZPowerupsPathDiagnostic.cs).
        if (Game.PowerupPathClientCommand(clientNum, args)) return;
        // NOT RETAIL: the box-move flows' zombie spawn hold, only with T6_DIAG_ZOMBIE_BOX_PATHS=1 (GZMysteryBoxPathDiagnostic.cs).
        if (Game.MysteryBoxPathClientCommand(clientNum, args)) return;
        Game.ClientCommand(clientNum, args);
    }

    public void CL_WritePacket(int clientNum, T6UserCmd cmd) => Game.SV_ClientThink(clientNum, cmd);

    public void CL_WritePacketAcknowledge(int clientNum, int messageAcknowledgment)
        => CL_WritePacketAcknowledge(clientNum, new T6ClientAck(messageAcknowledgment, 0));

    // SV_ExecuteClientMessage 0068b5a0 reads messageAcknowledge / reliableAcknowledge: the latency frame it closes, and (when the transport
    // sends bytes) the delta base, the command window and the end of the gamestate resend. The A4 / A6 uplink calls the same sink.
    public void CL_WritePacketAcknowledge(int clientNum, in T6ClientAck ack)
    {
        Game.SV_AcknowledgeClientMessage(clientNum, ack.MessageAcknowledge);
        if (Transport is IT6ClientAckSink sink)
            sink.ClientAcknowledged(clientNum, ack);
    }

    public void CL_RefreshMeleeMovementDvars(T6MovementDvars dvars) => Game.RefreshMeleeMovementDvars(dvars);

    public void CL_MapRestart(bool fast) => server.RequestMapRestart(fast);

    public void Com_Shutdown(string reason)
    {
        Game.ShutdownReason = reason;
        Game.ShutdownRequested = true;
    }

    public void CL_Disconnect()
    {
        if (Game.Transport is T6RemoteSnapshotTransport router && ReferenceEquals(router.Local, Transport))
        {
            router.Local = null;           // the remote clients keep their routes (T6ListenServer.EnableNetwork)
            Game.svs_clients[server.LocalClient].latency.Reset();
        }
        else if (ReferenceEquals(Game.Transport, Transport))
        {
            Game.Transport = null;
            foreach (var client in Game.svs_clients) client.latency.Reset();
        }
    }
}
