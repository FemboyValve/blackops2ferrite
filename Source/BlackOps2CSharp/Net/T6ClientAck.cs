namespace T6.Game;

// ============================================================================
// What a client tells the server about the server->client stream (task A3 seam; the uplink codec of task A4 and the remote link of A6 feed it).
//
// Retail source: CL_WritePacket writes, in every clc packet, clc.serverMessageSequence (the newest server message the client parsed:
// client_t.messageAcknowledge after SV_ExecuteClientMessage 0068b5a0 read it) and clc.serverCommandSequence (the newest reliable server
// command it holds: client_t.reliableAcknowledge). SV_ExecuteClientMessage turns the first into the delta base of the next snapshot
// (client_t.deltaMessage), the second into the lower bound of the commands SV_UpdateServerCommandsToClient 00697cf0 puts into the next
// message, and the first also decides whether the gamestate has to be sent again (the gamestate went out in message gamestateMessageNum).
//
// NOT RETAIL: retail carries the two numbers inside the packet parser; the port names them as a value so the same call serves the
// in-process listen host (T6ClientDelivery -> IT6ClientLink.CL_WritePacketAcknowledge) and, later, the parsed clc packets of a remote client.
// ============================================================================

/// <summary>The acknowledgement a client sends: the newest server message it parsed and the newest reliable server command it holds.</summary>
internal readonly record struct T6ClientAck(int MessageAcknowledge, int ReliableAcknowledge);

/// <summary>
/// The seam of the server->client stream: whatever parses the client's packets (the in-process client's per-frame acknowledgement now;
/// task A4's clc codec, task A6's remote client link later) calls <see cref="ClientAcknowledged"/>. A transport that implements it
/// advances its delta base (client_t.deltaMessage), its reliable command window (client_t.reliableAcknowledge) and stops resending the
/// gamestate (client_t.gamestateMessageNum &lt; messageAcknowledge).
/// </summary>
internal interface IT6ClientAckSink
{
    void ClientAcknowledged(int slot, in T6ClientAck ack);
}

/// <summary>
/// The receive side of CL_ParseServerMessage 004e7fe0: what the parsed message hands on, in message order. The snapshot object belongs to
/// the receiver's ring and is valid until the ring slot comes round again (32 snapshots).
/// </summary>
internal interface IT6ServerMessageSink
{
    /// <summary>CL_ParseCommandString 004e7f60: a server command not seen before (the receiver drops the ones it already holds, by sequence).</summary>
    void ServerCommand(int sequence, string text);
    /// <summary>CL_ParseGamestate 004e7a60: a gamestate not processed before (a repeat is dropped by the receiver).</summary>
    void Gamestate(in T6WireGamestate gamestate);
    /// <summary>CL_ParseSnapshot 004e8810.</summary>
    void Snapshot(ServerSnapshot snapshot);
}
