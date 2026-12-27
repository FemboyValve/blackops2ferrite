namespace T6.Game;

// ============================================================================
// The client's only route to the server (T6ClientConnection talks to the server through nothing else). Every member is named after the
// retail client function it stands for. T6LocalClientLink (Server/T6LocalClientLink.cs) is the in-process link of the listen host:
// today's direct calls. A remote link carries the retail wire instead (the Netchan, CL_WritePacket's usercmd packet).
// ============================================================================

internal interface IT6ClientLink
{
    /// <summary>The message stream CL_ReadPackets drains: the gamestate, the server commands and the snapshots, in arrival order
    /// (the loopback records, or the serializing transport's decoded output).</summary>
    LoopbackSnapshotTransport Transport { get; }

    /// <summary>The server ended the session (SV_Frame's killServer was consumed): no further command or packet goes out.</summary>
    bool SessionEnded { get; }

    /// <summary>CL_Connect / CL_CheckForResend's connect and the gamestate that follows (CL_ParseGamestate), up to the client entering
    /// the world (CL_FirstSnapshot's primed state): the userinfo, the stats uplink. Throws when the server refuses.</summary>
    void CL_Connect(int clientNum, string userinfo, byte[]? stats);

    /// <summary>CL_AddReliableCommand: one tokenized client command (the console's cmd, a menu response) reaches the server.</summary>
    void CL_AddReliableCommand(int clientNum, string[] args);

    /// <summary>CL_WritePacket's usercmd: the command created this frame reaches the server (SV_ClientThink on the local link).</summary>
    void CL_WritePacket(int clientNum, T6UserCmd cmd);

    /// <summary>CL_WritePacket's serverMessageSequence / reliableAcknowledge: the client acknowledges the messages it has received.</summary>
    void CL_WritePacketAcknowledge(int clientNum, int messageAcknowledgment);

    /// <summary>CL_WritePacket's clc.serverMessageSequence AND clc.serverCommandSequence (task A3): the message and the reliable command the client holds.
    /// A link that carries both numbers overrides it; the default keeps the message acknowledgement only.</summary>
    void CL_WritePacketAcknowledge(int clientNum, in T6ClientAck ack) => CL_WritePacketAcknowledge(clientNum, ack.MessageAcknowledge);

    /// <summary>The client's movement dvars follow the server's melee settings (the local link shares the process' dvar owner).</summary>
    void CL_RefreshMeleeMovementDvars(T6MovementDvars dvars);

    /// <summary>The map_restart console command (Cbuf): the server restarts at its next frame.</summary>
    void CL_MapRestart(bool fast);

    /// <summary>Com_Shutdown (killserver / disconnect): the session ends at the server's next frame.</summary>
    void Com_Shutdown(string reason);

    /// <summary>CL_Disconnect: the client leaves the link (the transport detaches from the server).</summary>
    void CL_Disconnect();
}
