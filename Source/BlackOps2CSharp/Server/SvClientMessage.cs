using System.Buffers.Binary;
using System.Text;

namespace T6.Game;

// ============================================================================
// The retail uplink, server half: what the server does with a client -> server netchan message [recomp] (SV_ExecuteClientMessage and friends).
//   SV_PacketEvent 00692c20 (the tail after Netchan_Process: serverId / messageAcknowledge / reliableAcknowledge and their range checks)
//   SV_ExecuteClientMessage 0068b5a0   decompress, serverId test, the command loop, the move
//   SV_ProcessClientCommands 0068af70  clc_clientCommand* then the next command byte
//   SV_ClientCommand 0068ac90          sequence dedupe, "lost clientCommands" drop, sv_floodprotect, string read
//   SV_ExecuteClientCommand 0068ab80   the ucmds table first, then ClientCommand(clientNum) in SS_GAME (T6SvClientCommandDispatcher)
//   SV_UserMove 0068b0a0               the usercmd decode (MSG_ReadDeltaUsercmdKey 00674be0), weapon filter, predicted origin / vehicle,
//                                      SV_ClientEnterWorld at state 4, the order / time filter, SV_ClientThink per command
//   SV_ClientThink 0068afd0            the host's (T6ServerGame.SV_ClientThink)
//   SV_ReceiveStats t6mp 00708550      the connectionless "stats" packets (T6SvStats)
// Recovered sources: Game/Server/src/ServerCore/sv_client_mp.cpp, sv_main_mp.cpp, Engine/src/CIL_library/source_part125/126.cpp,
// Game/Client/src/PC/sv_client_pc/sv_receive_stats_client.cpp. The client half is Net/T6Uplink.cs; the key formula is in its header.
//
// The executor never throws: malformed input returns a status and a drop reason (SV_DropClient semantics: the caller drops the client).
// It touches the game only through IT6SvClientMessageHost, which has NO diagnostic command path (the dispatcher takes the retail
// ucmds table and the game's ClientCommand only).
//
// NOT RETAIL (hardening, each counted): a message that overflows while being parsed is not executed (retail executes the garbage);
// a command string without its NUL, a count of 0 or more than 32 usercmds, a bad command byte and an undecodable Huffman block are
// Malformed (retail prints and ignores); the predicted origin / vehicle are committed only when the whole message parsed;
// sv_pure (pureAuthentic) is not modelled; Scr_NotifyLevel(snapacknowledged) is the host's (MessageAcknowledged).
// ============================================================================

internal enum T6SvClientMessageStatus
{
    /// <summary>Parsed and executed.</summary>
    Ok,
    /// <summary>Retail ignores it silently (a free slot, an invalid / out of range acknowledge, nothing to run).</summary>
    Ignored,
    /// <summary>Not parseable (NOT RETAIL: retail would act on the garbage). <see cref="T6SvClientMessageResult.DropReason"/> is set.</summary>
    Malformed,
    /// <summary>SV_DropClient was due (retail: lost client commands). <see cref="T6SvClientMessageResult.DropReason"/> is set.</summary>
    Dropped,
}

internal enum T6SvClientMessageIgnore
{
    None,
    /// <summary>client_t.state == CS_ZOMBIE: SV_PacketEvent does not call SV_ExecuteClientMessage.</summary>
    ClientFree,
    InvalidMessageAcknowledge,
    ReliableAcknowledgeOutOfRange,
    /// <summary>0x7f &lt; reliableSequence - reliableAcknowledge in SV_UserMove: the client is too far behind to take a move.</summary>
    TooManyUnacknowledgedServerCommands,
    /// <summary>The serverId belongs to another map instance: only its commands ran.</summary>
    OldServer,
    /// <summary>Same map, a restart (low nibble): nothing ran.</summary>
    ServerIdRestart,
    /// <summary>clc_EOF: no move in the message.</summary>
    NoMove,
}

internal readonly struct T6SvClientMessageResult
{
    public T6SvClientMessageStatus Status { get; init; }
    public T6SvClientMessageIgnore Ignore { get; init; }
    /// <summary>The reason SV_DropClient is called with (a retail EXE_ string, or <see cref="T6SvDrop.BadUplink"/>).</summary>
    public string? DropReason { get; init; }
    /// <summary>What went wrong, for logs and tests.</summary>
    public string? Detail { get; init; }
    public int CommandsRun { get; init; }
    public int UsercmdsDecoded { get; init; }
    public int UsercmdsExecuted { get; init; }
    public bool ShouldDrop => DropReason is not null;
}

internal static class T6SvDrop
{
    /// <summary>SV_ClientCommand 0068ac90: a client command sequence gap ("Client %s lost %i clientCommands").</summary>
    public const string LostReliableCommands = "EXE_LOSTRELIABLECOMMANDS";
    /// <summary>NOT RETAIL: an uplink message that cannot be parsed.</summary>
    public const string BadUplink = "EXE_BAD_UPLINK";
    /// <summary>NOT RETAIL (D2): a client command the port has no retail behaviour for (chat, votes, the bad-spawn report). The text is retail's kick text.</summary>
    public const string UnsupportedCommand = "EXE_PLAYERKICKED";
}

/// <summary>The predicted vehicle of client_t.header.predictedVehicle.</summary>
internal sealed class T6SvPredictedVehicle
{
    public float OriginX, OriginY, OriginZ, AnglesX, AnglesY, AnglesZ, TVelX, TVelY, TVelZ, AVelX, AVelY, AVelZ;
    public int ServerTime;
    public bool FullPhysics;

    public void Clear()
    {
        OriginX = OriginY = OriginZ = AnglesX = AnglesY = AnglesZ = TVelX = TVelY = TVelZ = AVelX = AVelY = AVelZ = 0f;
        ServerTime = 0;
        FullPhysics = false;
    }
}

/// <summary>The connectionless stats upload state of a client (client_t.stats / statPacketsReceived).</summary>
internal sealed class T6SvStatsState
{
    public readonly byte[] Stats = new byte[T6StatsUplinkClient.BufferSize];
    public ulong PacketsReceived;
    public int LastPacketTime;
    public int PacketsAccepted;
}

/// <summary>The members of client_t the uplink reads and writes.</summary>
internal sealed class T6SvClientUplinkState
{
    /// <summary>client_t.header.state: 1 free / zombie, 4 primed, 5 active (the values of the port's CS_ constants).</summary>
    public int State = 5;
    public int ServerId, MessageAcknowledge, ReliableAcknowledge;
    /// <summary>client_t.reliableSequence: the sequence of the last server command queued for the client.</summary>
    public int ReliableSequence;
    /// <summary>client_t.gamestateMessageNum.</summary>
    public int GamestateMessageNum;
    public int LastClientCommand;
    public string? LastClientCommandString;
    public int NextReliableTime, NextReliableCount;
    public int LastPacketTime;
    /// <summary>header.deltaMessage: -1 for a clc_moveNoDelta, else messageAcknowledge (the snapshot the next delta is from).</summary>
    public int DeltaMessage = -1;
    /// <summary>header.predictedOrigin / predictedOriginServerTime: what ClientArchive's server side compares the playerstate with.</summary>
    public float PredictedOriginX, PredictedOriginY, PredictedOriginZ;
    public int PredictedOriginServerTime;
    public readonly T6SvPredictedVehicle PredictedVehicle = new();
    public readonly T6SvStatsState Stats = new();
}

/// <summary>What the executor needs from the server (svs / sv / the game); implemented once by the integration.</summary>
internal interface IT6SvClientMessageHost
{
    /// <summary>svs.time.</summary>
    int ServerTimeMs { get; }
    /// <summary>sv_serverId_value.</summary>
    int ServerId { get; }
    /// <summary>sv.checksumFeed.</summary>
    int ChecksumFeed { get; }
    /// <summary>The sv_floodprotect integer (0 = off).</summary>
    int FloodProtect { get; }
    /// <summary>bg_lastParsedWeaponIndex.</summary>
    int LastParsedWeaponIndex { get; }
    /// <summary>The slot's netchan remote address is NA_LOOPBACK (flood protection skips it).</summary>
    bool IsLoopback(int slot);
    /// <summary>client_t.reliableCommandInfo[sequence &amp; 0x7f].cmd: the server command text the usercmd key hashes.</summary>
    string? ServerReliableCommand(int slot, int sequence);
    /// <summary>client_t.lastUsercmd.serverTime (SV_ClientThink sets it).</summary>
    int LastUsercmdServerTime(int slot);
    /// <summary>MSG_SetDefaultUserCmd(&amp;ps, &amp;cmd) of the slot's game playerState (the first command of a packet is a delta from it).</summary>
    void GetDefaultUsercmd(int slot, Span<byte> cmd);
    /// <summary>BG_PlayerHasWeapon(ps, weapon).</summary>
    bool PlayerHasWeapon(int slot, uint weaponData);
    uint PlayerWeapon(int slot);
    uint PlayerOffHandWeapon(int slot);
    /// <summary>SV_ExecuteClientCommand 0068ab80 (see <see cref="T6SvClientCommandDispatcher"/>).</summary>
    void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer);
    /// <summary>SV_ClientThink(cl, cmd): the command is only valid during the call (the executor reuses it).</summary>
    void ClientThink(int slot, T6UserCmd cmd);
    /// <summary>SV_ClientEnterWorld(cl, firstCmd) (state 4 -> 5).</summary>
    void ClientEnterWorld(int slot, T6UserCmd firstCmd);
    /// <summary>SV_SendClientGameState (the client's messages from an old server id show it lost the gamestate).</summary>
    void ResendGameState(int slot);
    /// <summary>frames[messageAcknowledge &amp; mask].messageAcked, the snapshot acknowledgement (SV_AcknowledgeClientMessage of the port).</summary>
    void MessageAcknowledged(int slot, int messageAcknowledge);
}

/// <summary>Cmd_TokenizeStringKernel (quotes, // and /* */ comments) and SV_ExecuteClientCommand 0068ab80: the server's ucmds first, then the game's ClientCommand.</summary>
internal sealed class T6SvClientCommandDispatcher
{
    public delegate void UserCommand(int slot, string[] args);

    readonly Dictionary<string, (UserCommand Fn, bool AllowFromOldServer)> ucmds = new(StringComparer.Ordinal);

    /// <summary>sv.state == SS_GAME.</summary>
    public Func<bool> GameRunning { get; set; } = () => true;
    /// <summary>ClientCommand(clientNum): the game's client command table (retail only; never a diagnostic command).</summary>
    public Action<int, string[]> GameClientCommand { get; set; } = static (_, _) => { };

    public void Register(string name, UserCommand fn, bool allowFromOldServer) => ucmds[name] = (fn, allowFromOldServer);

    public const int MaxArgs = 0x200;

    public static string[] Tokenize(string text)
    {
        var args = new List<string>(8);
        int i = 0, n = text.Length;
        while (args.Count < MaxArgs)
        {
            while (i < n && text[i] <= ' ')
                ++i;
            if (i >= n)
                break;
            if (text[i] == '/' && i + 1 < n && text[i + 1] == '/')
                break;
            if (text[i] == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                    break;
                i = end + 2;
                continue;
            }
            if (text[i] == '"')
            {
                int start = ++i;
                while (i < n && text[i] != '"')
                    ++i;
                args.Add(text.Substring(start, i - start));
                if (i < n)
                    ++i;
                continue;
            }
            int s = i;
            while (i < n && text[i] > ' ')
                ++i;
            args.Add(text.Substring(s, i - s));
        }
        return [.. args];
    }

    public void Execute(int slot, string line, bool clientOk, bool fromOldServer)
    {
        string[] args = Tokenize(line);
        if (args.Length > 0 && ucmds.TryGetValue(args[0], out var entry))
        {
            if (!fromOldServer || entry.AllowFromOldServer)
                entry.Fn(slot, args);
            return;
        }
        if (clientOk && GameRunning())
            GameClientCommand(slot, args);
    }
}

/// <summary>SV_ExecuteClientMessage and everything it calls, over <see cref="IT6SvClientMessageHost"/>. One instance serves every slot (not thread safe).</summary>
internal sealed class T6SvClientMessage
{
    public const int MaxPacketUsercmds = 32;
    public const int MaxClientCommandChars = 1024;

    readonly IT6SvClientMessageHost host;
    readonly T6Msg msg = new();
    readonly byte[] msgBuffer = new byte[0x10000];
    readonly byte[] nullCmd = new byte[T6UsercmdWire.Size];
    readonly byte[] cmdBytes = new byte[MaxPacketUsercmds * T6UsercmdWire.Size];
    readonly T6UserCmd[] cmds = [.. Enumerable.Range(0, MaxPacketUsercmds).Select(_ => new T6UserCmd())];
    readonly byte[] stringBuffer = new byte[MaxClientCommandChars];

    // ---- statistics (diagnostics, never state)
    public long Packets, Ok, Ignored, Malformed, Dropped, InternalFaults;
    public long CommandsRun, CommandsDuplicate, CommandsFloodIgnored, UsercmdsDecoded, UsercmdsExecuted, UsercmdsStale;
    public string? LastFault;

    public T6SvClientMessage(IT6SvClientMessageHost host) => this.host = host;

    static T6SvClientMessageResult Fail(T6SvClientMessageStatus status, string? reason, string detail, int commands = 0, int decoded = 0) =>
        new() { Status = status, DropReason = reason, Detail = detail, CommandsRun = commands, UsercmdsDecoded = decoded };

    static T6SvClientMessageResult Ignore(T6SvClientMessageIgnore why, int commands = 0, int decoded = 0) =>
        new() { Status = T6SvClientMessageStatus.Ignored, Ignore = why, CommandsRun = commands, UsercmdsDecoded = decoded };

    /// <summary>
    /// SV_PacketEvent (after Netchan_Process) + SV_ExecuteClientMessage for one client message: <paramref name="payload"/> is what the netchan
    /// delivered ([serverId][messageAcknowledge][reliableAcknowledge] raw, the rest Huffman-compressed). Never throws.
    /// </summary>
    public T6SvClientMessageResult Execute(int slot, T6SvClientUplinkState cl, ReadOnlySpan<byte> payload)
    {
        ++Packets;
        T6SvClientMessageResult r;
        try
        {
            r = ExecuteCore(slot, cl, payload);
        }
        catch (Exception e)
        {
            ++InternalFaults;
            LastFault = e.ToString();
            r = Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "internal fault: " + e.GetType().Name);
        }
        switch (r.Status)
        {
            case T6SvClientMessageStatus.Ok: ++Ok; break;
            case T6SvClientMessageStatus.Ignored: ++Ignored; break;
            case T6SvClientMessageStatus.Malformed: ++Malformed; break;
            default: ++Dropped; break;
        }
        return r;
    }

    T6SvClientMessageResult ExecuteCore(int slot, T6SvClientUplinkState cl, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < T6UplinkClient.HeaderSize)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "short header");
        cl.ServerId = payload[0];
        int messageAck = BinaryPrimitives.ReadInt32LittleEndian(payload[1..]);
        cl.MessageAcknowledge = messageAck;
        if (messageAck < 0)
            return Ignore(T6SvClientMessageIgnore.InvalidMessageAcknowledge);
        int reliableAck = BinaryPrimitives.ReadInt32LittleEndian(payload[5..]);
        cl.ReliableAcknowledge = reliableAck;
        if (0x7f < unchecked(cl.ReliableSequence - reliableAck))
        {
            cl.ReliableAcknowledge = cl.ReliableSequence;
            return Ignore(T6SvClientMessageIgnore.ReliableAcknowledgeOutOfRange);
        }
        if (cl.State == 1)
            return Ignore(T6SvClientMessageIgnore.ClientFree);
        cl.LastPacketTime = host.ServerTimeMs;

        // ---- SV_ExecuteClientMessage 0068b5a0
        int size = T6MsgHuffman.Decompress(payload[T6UplinkClient.HeaderSize..], msgBuffer);
        if (size < 0)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "undecodable block");
        T6Msg m = msg;
        m.InitReadOnly(msgBuffer, size);

        int hostServerId = host.ServerId;
        if (cl.ServerId != hostServerId)
        {
            if (((cl.ServerId ^ hostServerId) & 0xf0) != 0)
            {
                // a client of another map instance: its commands still run (fromOldServer = 1), the gamestate may have been lost
                var old = ProcessClientCommands(slot, cl, m, fromOldServer: true, out int oldLast, out int oldRun);
                if (old is not null)
                    return old.Value;
                if (cl.GamestateMessageNum < cl.MessageAcknowledge)
                    host.ResendGameState(slot);
                return Ignore(T6SvClientMessageIgnore.OldServer, oldRun);
            }
            if (cl.State == 4)
            {
                // SV_ClientEnterWorld(cl, &cl->lastUsercmd): the host's last command (a zero one before any)
                T6UserCmd last = cmds[0];
                T6UsercmdWire.FromBytes(EmptyCmd, last);
                last.ServerTime = host.LastUsercmdServerTime(slot);
                host.ClientEnterWorld(slot, last);
            }
            return Ignore(T6SvClientMessageIgnore.ServerIdRestart);
        }

        var bad = ProcessClientCommands(slot, cl, m, fromOldServer: false, out int lastCommand, out int run);
        if (bad is not null)
            return bad.Value;

        // lastCommand: 0 clc_move (delta), 1 clc_moveNoDelta, 3 clc_EOF
        if (lastCommand == 0 || lastCommand == 1)
            return UserMove(slot, cl, m, delta: lastCommand == 0, run);
        if (lastCommand == 3)
            return Ignore(T6SvClientMessageIgnore.NoMove, run);
        return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "bad command byte " + lastCommand, run);
    }

    static readonly byte[] EmptyCmd = new byte[T6UsercmdWire.Size];

    /// <summary>SV_ProcessClientCommands 0068af70. Returns null to go on (lastCommand = the next command byte), else the final result (a drop / malformed).</summary>
    T6SvClientMessageResult? ProcessClientCommands(int slot, T6SvClientUplinkState cl, T6Msg m, bool fromOldServer, out int lastCommand, out int commandsRun)
    {
        commandsRun = 0;
        lastCommand = m.ReadBits(3);
        while (lastCommand == 2)
        {
            var r = ClientCommand(slot, cl, m, fromOldServer, ref commandsRun);
            if (r is not null)
                return r;
            if (cl.State == 1)
                return Ignore(T6SvClientMessageIgnore.ClientFree, commandsRun);
            lastCommand = m.ReadBits(3);
        }
        if (m.Overflowed && lastCommand < 0)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "truncated message", commandsRun);
        return null;
    }

    static bool StartsWith(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>SV_ClientCommand 0068ac90. Null = handled (a duplicate counts as handled), else the result to return.</summary>
    T6SvClientMessageResult? ClientCommand(int slot, T6SvClientUplinkState cl, T6Msg m, bool fromOldServer, ref int commandsRun)
    {
        int seq = m.ReadLong();
        string line = ReadString(m);
        if (m.Overflowed)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "truncated client command");

        bool flood = false;
        int floodProtect = host.FloodProtect;
        if (floodProtect != 0 && cl.State >= 5 && !host.IsLoopback(slot))
            flood = true;

        int last = cl.LastClientCommand;
        if (seq <= last)
        {
            ++CommandsDuplicate;
            return null;
        }
        if ((long)last + 1 < seq)
            return Fail(T6SvClientMessageStatus.Dropped, T6SvDrop.LostReliableCommands, "client lost " + ((long)seq - last - 1) + " client commands");

        // the flood-exempt commands: "team ", "score", "mr "
        if (flood && (StartsWith(line, "team ") || StartsWith(line, "score") || StartsWith(line, "mr ")))
            flood = false;

        bool clientOk = true;
        int now = host.ServerTimeMs;
        if (!fromOldServer)
        {
            if (flood && cl.NextReliableCount == 0 && now < cl.NextReliableTime)
            {
                clientOk = false;
                ++CommandsFloodIgnored;
            }
        }
        else
        {
            clientOk = false;
        }
        if (flood)
        {
            if (now < cl.NextReliableTime)
            {
                int c = cl.NextReliableCount - 1;
                cl.NextReliableCount = c < 1 ? 0 : c;
            }
            else
            {
                cl.NextReliableCount = floodProtect - 1;
            }
            cl.NextReliableTime = now + 800;
        }
        host.ExecuteClientCommand(slot, line, clientOk, fromOldServer);
        cl.LastClientCommand = seq;
        cl.LastClientCommandString = line;
        ++CommandsRun;
        ++commandsRun;
        return null;
    }

    /// <summary>MSG_ReadString(msg, buf, 0x400): at most 1023 characters kept, the rest read and dropped, 0x92 becomes an apostrophe; a string without its NUL overflows the message.</summary>
    string ReadString(T6Msg m)
    {
        int length = 0;
        for (;;)
        {
            int b = m.ReadByte();
            if (b <= 0) // NUL, or the end of the message (ReadByte sets Overflowed)
                break;
            if (length < MaxClientCommandChars - 1)
                stringBuffer[length++] = b == 0x92 ? (byte)'\'' : (byte)b;
        }
        return length == 0 ? "" : Encoding.Latin1.GetString(stringBuffer, 0, length);
    }

    /// <summary>SV_UserMove 0068b0a0.</summary>
    T6SvClientMessageResult UserMove(int slot, T6SvClientUplinkState cl, T6Msg m, bool delta, int commandsRun)
    {
        cl.DeltaMessage = delta ? cl.MessageAcknowledge : -1;
        if (0x7f < unchecked(cl.ReliableSequence - cl.ReliableAcknowledge))
            return Ignore(T6SvClientMessageIgnore.TooManyUnacknowledgedServerCommands, commandsRun);

        int count = m.ReadByte();
        if (count < 1)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "cmdCount < 1", commandsRun);
        if (count > MaxPacketUsercmds)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "cmdCount > MAX_PACKET_USERCMDS", commandsRun);

        int key = T6ComHash.UsercmdKey(host.ServerReliableCommand(slot, cl.ReliableAcknowledge), host.ChecksumFeed, cl.MessageAcknowledge);
        host.GetDefaultUsercmd(slot, nullCmd);
        ReadOnlySpan<byte> from = nullCmd;
        int lastParsed = host.LastParsedWeaponIndex + 1;
        for (int i = 0; i < count; ++i)
        {
            Span<byte> to = cmdBytes.AsSpan(i * T6UsercmdWire.Size, T6UsercmdWire.Size);
            T6MsgDelta.ReadDeltaUsercmdKey(m, key, from, to);
            // the weapon filter: an index past the parsed weapons, or a weapon the player does not have, becomes the player's own
            uint weapon = BinaryPrimitives.ReadUInt32LittleEndian(to[GL.usercmd_s.weapon..]);
            if (lastParsed <= (weapon & 0xff) || !host.PlayerHasWeapon(slot, weapon))
                BinaryPrimitives.WriteUInt32LittleEndian(to[GL.usercmd_s.weapon..], host.PlayerWeapon(slot));
            uint offHand = BinaryPrimitives.ReadUInt32LittleEndian(to[GL.usercmd_s.offHandWeapon..]);
            if (lastParsed <= (offHand & 0xff) || !host.PlayerHasWeapon(slot, offHand))
                BinaryPrimitives.WriteUInt32LittleEndian(to[GL.usercmd_s.offHandWeapon..], host.PlayerOffHandWeapon(slot));
            from = to; // the delta chain continues from the FILTERED command (retail: cmd = pWVar9)
            if (m.Overflowed)
                break;
        }
        UsercmdsDecoded += count;
        float ox = BitConverter.Int32BitsToSingle(m.ReadLong());
        float oy = BitConverter.Int32BitsToSingle(m.ReadLong());
        float oz = BitConverter.Int32BitsToSingle(m.ReadLong());
        int originTime = m.ReadLong();
        int hasVehicle = m.ReadBit();
        float vox = 0, voy = 0, voz = 0, vax = 0, vay = 0, vaz = 0, vtx = 0, vty = 0, vtz = 0, vwx = 0, vwy = 0, vwz = 0;
        bool full = false;
        if (hasVehicle > 0)
        {
            vox = BitConverter.Int32BitsToSingle(m.ReadLong());
            voy = BitConverter.Int32BitsToSingle(m.ReadLong());
            voz = BitConverter.Int32BitsToSingle(m.ReadLong());
            if (m.ReadBit() > 0)
            {
                full = true;
                vax = BitConverter.Int32BitsToSingle(m.ReadLong());
                vay = BitConverter.Int32BitsToSingle(m.ReadLong());
                vaz = BitConverter.Int32BitsToSingle(m.ReadLong());
                vtx = BitConverter.Int32BitsToSingle(m.ReadLong());
                vty = BitConverter.Int32BitsToSingle(m.ReadLong());
                vtz = BitConverter.Int32BitsToSingle(m.ReadLong());
                vwx = BitConverter.Int32BitsToSingle(m.ReadLong());
                vwy = BitConverter.Int32BitsToSingle(m.ReadLong());
                vwz = BitConverter.Int32BitsToSingle(m.ReadLong());
            }
        }
        if (m.Overflowed)
            return Fail(T6SvClientMessageStatus.Malformed, T6SvDrop.BadUplink, "truncated move", commandsRun, count);

        cl.PredictedOriginX = ox;
        cl.PredictedOriginY = oy;
        cl.PredictedOriginZ = oz;
        cl.PredictedOriginServerTime = originTime;
        T6SvPredictedVehicle v = cl.PredictedVehicle;
        if (hasVehicle <= 0)
        {
            v.Clear();
        }
        else
        {
            v.OriginX = vox; v.OriginY = voy; v.OriginZ = voz;
            if (full)
            {
                v.AnglesX = vax; v.AnglesY = vay; v.AnglesZ = vaz;
                v.TVelX = vtx; v.TVelY = vty; v.TVelZ = vtz;
                v.AVelX = vwx; v.AVelY = vwy; v.AVelZ = vwz;
                v.ServerTime = originTime;
                v.FullPhysics = true;
            }
        }
        host.MessageAcknowledged(slot, cl.MessageAcknowledge);

        for (int i = 0; i < count; ++i)
            T6UsercmdWire.FromBytes(cmdBytes.AsSpan(i * T6UsercmdWire.Size, T6UsercmdWire.Size), cmds[i]);

        if (cl.State == 4)
            host.ClientEnterWorld(slot, cmds[0]);
        if (cl.State != 5)
        {
            cl.DeltaMessage = -1;
            return new T6SvClientMessageResult { Status = T6SvClientMessageStatus.Ok, CommandsRun = commandsRun, UsercmdsDecoded = count };
        }

        // only commands newer than the last executed one, none newer than the packet's newest (out-of-order packets look like loss)
        int newest = cmds[count - 1].ServerTime;
        int executed = 0;
        for (int i = 0; i < count; ++i)
        {
            T6UserCmd cmd = cmds[i];
            if (cmd.ServerTime <= newest && host.LastUsercmdServerTime(slot) < cmd.ServerTime)
            {
                host.ClientThink(slot, cmd);
                ++executed;
            }
            else
            {
                ++UsercmdsStale;
            }
        }
        UsercmdsExecuted += executed;
        return new T6SvClientMessageResult { Status = T6SvClientMessageStatus.Ok, CommandsRun = commandsRun, UsercmdsDecoded = count, UsercmdsExecuted = executed };
    }
}

/// <summary>The result of one connectionless "stats" packet.</summary>
internal readonly struct T6SvStatsResult
{
    public bool Accepted { get; init; }
    /// <summary>The upload completed with this packet (<see cref="T6SvStats.Receive"/> called its callback).</summary>
    public bool Complete { get; init; }
    /// <summary>The reply text ("statresponse %lld"), null when the packet is ignored.</summary>
    public string? Response { get; init; }
    public string? Rejected { get; init; }
}

/// <summary>SV_ReceiveStats t6mp 00708550 (the body of the "stats" connectionless command after the command word).</summary>
internal static class T6SvStats
{
    /// <summary>The qport the server finds the client by (SV_FindClientByAddress(from, qport)).</summary>
    public static bool TryPeekQPort(ReadOnlySpan<byte> body, out int qport)
    {
        qport = 0;
        if (body.Length < 2)
            return false;
        qport = BinaryPrimitives.ReadInt16LittleEndian(body);
        return true;
    }

    /// <summary>SV_DoWeHaveAllStatsPackets 006861a0 (the shift count past 63 gives 0 like _allshl).</summary>
    public static bool HaveAll(ulong received, int count)
    {
        for (int i = 0; i < count; ++i)
            if (i >= 64 || (received & (1UL << i)) == 0)
                return false;
        return true;
    }

    /// <summary>One "stats" packet: [qport : short][packet : byte][count : byte][data]. <paramref name="onComplete"/> gets the assembled buffer and the packet
    /// count once (LiveStats_DecompressStats and the unlock bit derivations are the callback's; NOT RETAIL: no 005918b0 probe).</summary>
    public static T6SvStatsResult Receive(T6SvStatsState st, ReadOnlySpan<byte> body, int serverTimeMs, Action<byte[], int>? onComplete)
    {
        if (body.Length < 4)
            return new T6SvStatsResult { Rejected = "short stats packet" };
        int packet = body[2];
        int count = body[3];
        if (HaveAll(st.PacketsReceived, count))
            return new T6SvStatsResult { Rejected = "all packets already received" };
        if (packet >= T6StatsUplinkClient.MaxPackets)
            return new T6SvStatsResult { Rejected = "invalid stat packet " + packet };
        int size = Math.Min(T6StatsUplinkClient.BufferSize - packet * T6StatsUplinkClient.PacketSize, T6StatsUplinkClient.PacketSize);
        if (body.Length - 4 < size) // NOT RETAIL: MSG_ReadData fills a short packet with 0xff and accepts it
            return new T6SvStatsResult { Rejected = "short stats data" };
        body.Slice(4, size).CopyTo(st.Stats.AsSpan(packet * T6StatsUplinkClient.PacketSize));
        st.PacketsReceived |= 1UL << packet;
        st.LastPacketTime = serverTimeMs;
        ++st.PacketsAccepted;
        bool complete = false;
        if (HaveAll(st.PacketsReceived, count))
        {
            complete = true;
            onComplete?.Invoke(st.Stats, count);
            st.PacketsReceived = 0x1ffUL << 32 | 0xffffffffUL;
        }
        // Retail computes (1 << (count & 0x1f)) - 1 in int arithmetic, which is right for the counts its COMPRESSED stats image produces (at most 31 packets). NOT RETAIL: the port uploads the
        // uncompressed 0xc400 byte image (up to 41 packets), where the wrapped shift made the mask 7 bits wide for 39 packets and the upload could never complete: a 64 bit mask for 32..63.
        ulong mask = count >= 32 ? count >= 64 ? ulong.MaxValue : (1UL << count) - 1 : (ulong)(long)((1 << (count & 0x1f)) - 1);
        ulong missing = ~st.PacketsReceived & mask;
        return new T6SvStatsResult { Accepted = true, Complete = complete, Response = "statresponse " + (long)missing };
    }
}
