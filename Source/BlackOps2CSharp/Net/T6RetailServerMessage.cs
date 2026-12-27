using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G7c / G7d: the RETAIL server message loop and the client's reliable-command state, client side (a retail dedicated server is the peer).
// Exists only behind T6RetailWire.Enabled (CreateIfEnabled returns null otherwise); the Ferrite path (T6WireReceiver.ParseMessage) is untouched.
// Design note: Docs/RetailInGameWire.md.
//
// Sources (recomp, recovered source; t6mp function labels):
//   CL_PacketEvent 004df960 (Game/Client/src/ClientCore/cl_main.cpp:2184): after Netchan_Process, clc.serverMessageSequence = the netchan
//     sequence, clc.reliableCommands.acknowledge = the message's first long (refused when older than reliableSequence - 128); an illegible
//     message restores both.
//   CL_ParseServerMessage 004e7fe0 (cl_parse.cpp:962): everything after that long is MSG_ReadBitsCompress-ed (at most 0x10000 bytes out);
//     then svc bytes until svc_EOF 14: 0 nop, 1 gamestate (T6RetailGamestateReader), 10 server command, 12 snapshot (T6RetailSnapshotReader).
//   CL_ParseCommandString 004e7f60 (CIL_library/source_part28.cpp:2379): long sequence, MSG_ReadString(1024); stored in
//     clc.serverCommands[seq & 0x7f] only when newer than clc.serverCommandSequence.
//   CL_WritePacket 004d7c40 (cl_input_mp.cpp:46) is T6UplinkClient (Net/T6Uplink.cs, owned by task G5); this class feeds it the values the
//     server messages set: serverId (atoi of configstring 3), serverMessageSequence, serverCommandSequence, checksumFeed (gamestate trailer),
//     reliableAcknowledge, the server command texts (the usercmd key hashes serverCommands[serverCommandSequence &amp; 0x7f]) and the snapshot
//     state of the clc_move / clc_moveNoDelta choice.
//   CL_AddReliableCommand 004e3040 (cl_main_mp.cpp:9): client commands, 128 in flight; every one leaves only through T6RetailWire's allowlist.
// ============================================================================

/// <summary>A sink that also wants the retail records (the extra gamestate / snapshot data the port's records do not carry).</summary>
internal interface IT6RetailServerMessageSink : IT6ServerMessageSink
{
    void RetailGamestate(T6RetailGamestate gamestate);
    void RetailSnapshot(T6RetailClSnapshot snapshot);
}

/// <summary>The retail client connection's in-game wire state (clientConnection_t's message half) and CL_PacketEvent / CL_ParseServerMessage over it.</summary>
internal sealed class T6RetailClientWire
{
    public const byte SvcNop = 0, SvcGamestate = 1, SvcServerCommand = 10, SvcSnapshot = 12, SvcEof = 14;
    public const int MaxMessage = 0x10000;
    public const int CommandBackup = 128;

    readonly IT6RetailWorld world;
    readonly ulong? xuid;
    readonly T6Msg msg = new();
    readonly byte[] expanded = new byte[MaxMessage + 64];
    readonly string?[] serverCommands = new string?[CommandBackup];
    T6RetailGlassUpdate? pendingGlass;

    /// <summary>The uplink (CL_WritePacket) this wire feeds; null = none (parser-only use, tests).</summary>
    public readonly T6UplinkClient? Uplink;
    public readonly T6RetailSnapshotReader Snapshots = new();

    /// <summary>The client-side producer of the "t6.player-models" lane (T6RetailPlayerPresentation); null = no lane (other players are not drawn).</summary>
    public IT6RetailPlayerLane? PlayerLane { get; set; }

    /// <summary>clc.serverMessageSequence: the netchan sequence of the last legible server message.</summary>
    public int ServerMessageSequence { get; private set; }
    /// <summary>clc.serverCommandSequence: the newest server command received.</summary>
    public int ServerCommandSequence { get; private set; }
    /// <summary>clc.reliableCommands.acknowledge: the newest client command the server executed.</summary>
    public int ReliableAcknowledge { get; private set; }
    /// <summary>The last gamestate (null before the first one).</summary>
    public T6RetailGamestate? Gamestate { get; private set; }
    /// <summary>cl.serverId / clc.checksumFeed / clc.clientNum from the gamestate.</summary>
    public int ServerId { get; private set; }
    public int ChecksumFeed { get; private set; }
    public int ClientNum { get; private set; }
    /// <summary>Messages CL_PacketEvent / CL_ParseServerMessage refused (illegible, stale acknowledge); the reason of the last one.</summary>
    public int Illegible;
    public string? LastIllegibleReason { get; private set; }

    T6RetailClientWire(IT6RetailWorld world, ulong? xuid, T6UplinkClient? uplink)
    {
        this.world = world;
        this.xuid = xuid;
        Uplink = uplink;
    }

    /// <summary>The retail wire for one connection, or null when the gate is off (Ferrite-to-Ferrite play never builds one).
    /// <paramref name="xuid"/> = the signed-in user's xuid (the gamestate's script checksums are xor-ed with it).</summary>
    public static T6RetailClientWire? CreateIfEnabled(IT6RetailWorld world, ulong? xuid, T6UplinkClient? uplink) =>
        T6RetailWire.Enabled ? new T6RetailClientWire(world, xuid, uplink) : null;

    /// <summary>The server command text at <paramref name="sequence"/> (clc.serverCommands[seq &amp; 0x7f]); null when never received.</summary>
    public string? ServerCommand(int sequence) => serverCommands[sequence & (CommandBackup - 1)];

    /// <summary>
    /// CL_PacketEvent's sequenced arm after Netchan_Process: <paramref name="sequence"/> = the message's netchan sequence, <paramref name="payload"/> =
    /// what follows the netchan header ([long reliableAcknowledge][Huffman body]). Returns false for a message retail ignores (the sequences are then
    /// unchanged). Throws <see cref="T6RetailWireDropException"/> where retail drops the connection (ERR_DROP).
    /// </summary>
    public bool ProcessMessage(int sequence, ReadOnlySpan<byte> payload, IT6ServerMessageSink sink)
    {
        if (payload.Length < 4)
            return Refuse("runt packet");
        int previousSequence = ServerMessageSequence, previousAck = ReliableAcknowledge;
        int reliableSequence = Uplink?.ReliableSequence ?? 0;
        ServerMessageSequence = sequence;
        ReliableAcknowledge = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (ReliableAcknowledge < reliableSequence - CommandBackup)
        {
            ReliableAcknowledge = reliableSequence;
            PushToUplink();
            return Refuse("reliable acknowledge out of range");
        }
        ReadOnlySpan<byte> body = payload[4..];
        if (body.Length > MaxMessage)
            throw new T6RetailWireDropException("EXE_ERR", "Compressed msg overflow in CL_ParseServerMessage");
        int length = body.Length == 0 ? 0 : T6MsgHuffman.Decompress(body, expanded.AsSpan(0, MaxMessage));
        if (length < 0)
            return Restore(previousSequence, previousAck, "Huffman body does not decode");
        msg.InitReadOnly(expanded, length);
        string? failure = ParseServerMessage(sink);
        if (failure is not null)
            return Restore(previousSequence, previousAck, failure);
        PushToUplink();
        return true;
    }

    /// <summary>The same over a message T6Netchan.Process accepted (its data starts with the sequence; <c>ReadCount</c> is past the netchan header).</summary>
    public bool ProcessMessage(T6NetMessage message, IT6ServerMessageSink sink)
    {
        if (message.CurSize < 4) return Refuse("runt packet");
        int sequence = BinaryPrimitives.ReadInt32LittleEndian(message.Data);
        return ProcessMessage(sequence, message.Payload, sink);
    }

    bool Refuse(string reason)
    {
        ++Illegible;
        LastIllegibleReason = reason;
        return false;
    }

    bool Restore(int sequence, int ack, string reason)
    {
        ServerMessageSequence = sequence;
        ReliableAcknowledge = ack;
        return Refuse(reason);
    }

    // CL_ParseServerMessage 004e7fe0 over the expanded message; null when legible, else the reason.
    string? ParseServerMessage(IT6ServerMessageSink sink)
    {
        var retailSink = sink as IT6RetailServerMessageSink;
        while (true)
        {
            if (msg.Overflowed) return "overflowed";
            int svc = msg.ReadByte();
            if (svc < 0) return "the message ends without svc_EOF";
            switch (svc)
            {
                case SvcEof:
                    return null;
                case SvcNop:
                    break;
                case SvcServerCommand:
                {
                    // CL_ParseCommandString 004e7f60
                    int number = msg.ReadLong();
                    string text = T6RetailText.Read(msg, T6RetailText.MaxStringChars);
                    if (msg.Overflowed) return "truncated server command";
                    if (ServerCommandSequence < number)
                    {
                        ServerCommandSequence = number;
                        serverCommands[number & (CommandBackup - 1)] = text;
                        PlayerLane?.ServerCommand(text);   // CL_ConfigstringModified of a "2" command, for the lane's own table
                        Uplink?.SetServerCommand(number, text);
                        sink.ServerCommand(number, text);
                    }
                    break;
                }
                case SvcGamestate:
                {
                    T6RetailGamestate g;
                    try
                    {
                        g = T6RetailGamestateReader.Read(msg, world, xuid);
                    }
                    catch (T6RetailWireDropException)
                    {
                        throw;
                    }
                    catch (InvalidDataException e)
                    {
                        return e.Message;
                    }
                    Gamestate = g;
                    // Com_GametypeSettings_Read 006646d0: the host's gametype settings replace the client's (CL_ParseGamestate, cl_parse.cpp:489), so the
                    // cgame, the respawn rules and the loadout restrictions read the match's settings, not the local defaults.
                    T6.Content.LuiCod.LuiCodEngine.CurrentOrNull?.GametypeSettings.Com_GametypeSettings_ApplyRead(g.GametypeSettings);
                    ServerCommandSequence = g.ServerCommandSequence;
                    ClientNum = g.ClientNum;
                    ChecksumFeed = g.ChecksumFeed;
                    ServerId = g.ServerId;
                    Snapshots.Reset();
                    Snapshots.GlassCount = world.GlassCount(g.MapName);
                    pendingGlass = g.Glass.Present ? g.Glass : null;
                    PlayerLane?.Gamestate(g.Configstrings);   // CG_Init / the new level: the client infos and DObj compositions start again
                    retailSink?.RetailGamestate(g);
                    sink.Gamestate(g.ToWireGamestate(ServerMessageSequence));
                    break;
                }
                case SvcSnapshot:
                {
                    T6RetailClSnapshot? snapshot = Snapshots.Parse(msg, ServerMessageSequence, ServerCommandSequence);
                    if (snapshot is null) return "snapshot discarded: " + Snapshots.LastDiscardReason;
                    retailSink?.RetailSnapshot(snapshot);
                    sink.Snapshot(snapshot.ToServerSnapshot(pendingGlass, Snapshots.GlassCount, PlayerLane?.Build(snapshot, ClientNum)));
                    pendingGlass = null;   // the gamestate's glass state reaches the cgame once, with the first snapshot after it
                    break;
                }
                default:
                    return "CL_ParseServerMessage: Illegible server message " + svc;
            }
        }
    }

    /// <summary>Copies the connection values CL_WritePacket reads into the uplink.</summary>
    void PushToUplink()
    {
        T6UplinkClient? u = Uplink;
        if (u is null) return;
        u.ServerId = ServerId;
        u.ServerMessageSequence = ServerMessageSequence;
        u.ServerCommandSequence = ServerCommandSequence;
        u.ChecksumFeed = ChecksumFeed;
        u.ReliableAcknowledge = ReliableAcknowledge;
        T6RetailClSnapshot? snap = Snapshots.Current;
        u.SnapshotValid = snap is { Valid: true };
        u.SnapshotMessageNum = snap?.MessageNum ?? 0;
    }

    /// <summary>
    /// CL_AddReliableCommand 004e3040 under the retail gate: the command leaves only when T6RetailWire.AllowOutgoingClientCommand lets it
    /// (blocked commands are logged there) and fewer than 128 are unacknowledged (retail: Com_Error "client command overflow"). False = not queued.
    /// </summary>
    public bool AddClientCommand(string line)
    {
        if (Uplink is null) return false;
        if (!T6RetailWire.AllowOutgoingClientCommand(line)) return false;
        return Uplink.AddReliableCommand(line);
    }
}
