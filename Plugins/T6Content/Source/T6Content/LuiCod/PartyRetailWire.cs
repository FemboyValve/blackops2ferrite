using System.Text;

namespace T6.Content.LuiCod;

// ============================================================================
// Task G3: the retail party wire, behind T6RetailWire.Enabled (Ferrite/T6RetailWire.cs). Off the gate nothing in this file is reached and
// the Ferrite-to-Ferrite bytes are the ones PartyWire.cs always produced.
//
// Sources (the recomp at I:/github/BlackOps2; "recomp" labels are its "// ===== ADDR: name" banners = retail t6mp addresses, from the
// recovered sources, NOT re-read in the installed image; every function below says what was and was not verified):
//   Com_CreateChecksumTable32 00756470 / Com_BlockChecksumKey32 00756510   Engine/ThirdParty/Misc/md4.cpp:8-60
//   Party_CRCPartyFields 004f1bb0                                          Engine/src/party/source_part01.cpp:944-1017
//   MSG_CRCNetFields 00673a40 / MsgCRC_Init 00673d00                       Engine/src/Network/msg_crc.cpp:61-111
//   NET_OutOfBandPrint 00678530 / NET_OutOfBandData 006785e0               Engine/src/Network/PacketRouter.cpp:73-96, net_chan.cpp:145-160
//   Swap_Init 00706ad0 (PC: _BigShort/_BigLong are the identity)           Engine/src/Core/q_shared.cpp:824-843
//   "%ijoinParty" sender 005797e0                                          Game/Client/src/PC/cl_party_pc/cl_party_matchmaking.cpp:232-300
//   PartyHost_SendPartyStateToPlayer 005036f0 (pseg segments 0x4b0)        Engine/src/CIL_library/source_part91.cpp:1286-1450
//   PartyClient_PreParsePartyState 004f4b70                                Engine/src/CIL_library/source_part89.cpp:2618-2660
// ============================================================================

/// <summary>
/// CRC-32 as retail computes it: Com_CreateChecksumTable32 00756470 builds the standard reflected table (polynomial 0xedb88320), Com_BlockChecksumKey32
/// 00756510 continues a running value: <c>u = ~initialCrc; for each byte u = (u &gt;&gt; 8) ^ table[(byte ^ u) &amp; 0xff]; return ~u</c>
/// (recomp Engine/ThirdParty/Misc/md4.cpp:8-60). With initialCrc 0 this is the usual CRC-32 (check value 0xcbf43926 for "123456789").
/// </summary>
internal static class T6RetailCrc32
{
    static readonly uint[] Table = BuildTable();

    static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; ++i)
        {
            uint c = i;
            for (int k = 0; k < 8; ++k)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320u : c >> 1;
            t[i] = c;
        }
        return t;
    }

    /// <summary>Com_BlockChecksumKey32(data, length, initialCrc).</summary>
    public static uint BlockChecksumKey32(ReadOnlySpan<byte> data, uint initialCrc = 0)
    {
        uint u = ~initialCrc;
        foreach (byte b in data)
            u = (u >> 8) ^ Table[(b ^ u) & 0xff];
        return ~u;
    }

    /// <summary>One byte of the running (complemented) form NetFieldChecksum / Party_CRCPartyFields keep.</summary>
    internal static uint Step(uint running, byte b) => (running >> 8) ^ Table[(b ^ running) & 0xff];
}

/// <summary>
/// Party_CRCPartyFields 004f1bb0 (recomp Engine/src/party/source_part01.cpp:944-1017): the last step of MSG_CRCNetFields 00673a40
/// (Engine/src/Network/msg_crc.cpp:87, <c>return Party_CRCPartyFields(checksum.Value())</c>), so msg_NetFieldChecksum (the joinParty "msgChecksum" and the connect
/// string's netfieldchk) = this function applied to the CRC of the snapshot netfield tables.
/// For each of the 44 entries of partyMemberFields (loop bound <c>&amp;partyMemberFields + 716</c>, 16 byte records, the loop variable points at the name:
/// 44 records) the running CRC continues over: the name bytes (without the NUL), then the 4 bytes of <c>bits</c>, then the 4 bytes of
/// <c>size</c> (all little endian on PC; the PS3-range platforms byte swap them, never PC). <c>offset</c> is NOT part of it.
/// Evidence: read in the recomp source; the table values are the [t6mp-data] partyMemberFields records (PartyWire.cs).
/// </summary>
internal static class T6PartyRetailCrc
{
    /// <summary>Party_CRCPartyFields over the real <see cref="T6PartyMemberCodec.Fields"/>: <paramref name="seed"/> is the CRC of the netfield tables.</summary>
    public static uint PartyFieldsCrc(uint seed)
    {
        var fields = new (int Bits, int Size, string Name)[T6PartyMemberCodec.Fields.Length];
        for (int i = 0; i < fields.Length; ++i)
        {
            var f = T6PartyMemberCodec.Fields[i];
            fields[i] = (f.Bits, f.Size, f.Name);
        }
        return PartyFieldsCrc(seed, fields);
    }

    /// <summary>The same walk over any table (tests: known field tables).</summary>
    public static uint PartyFieldsCrc(uint seed, IEnumerable<(int Bits, int Size, string Name)> fields)
    {
        uint running = ~seed;       // checksum -> uVar7 = ~checksum; the per field "checksum = ~uVar7 ... ~checksum" pairs cancel
        foreach (var (bits, size, name) in fields)
        {
            foreach (char c in name)
                running = T6RetailCrc32.Step(running, (byte)c);
            for (int i = 0; i < 4; ++i)
                running = T6RetailCrc32.Step(running, (byte)(bits >> (8 * i)));
            for (int i = 0; i < 4; ++i)
                running = T6RetailCrc32.Step(running, (byte)(size >> (8 * i)));
        }
        return ~running;
    }
}

/// <summary>
/// The value the joinParty packet's msgChecksum and the connect string's netfieldchk carry on the retail wire: msg_NetFieldChecksum = Party_CRCPartyFields
/// chained after the snapshot netfield tables. The GAME assembly owns the snapshot tables (Net/T6NetFields.g.cs) and registers the source from its module
/// initialiser (Net/T6Huffman.cs, T6RetailChecksums); null source = the value is unknown and a retail join is NOT sent (fail closed, critique C4:
/// computed, never a captured constant).
/// </summary>
internal static class T6PartyRetail
{
    /// <summary>Set by the game assembly: msg_NetFieldChecksum (MSG_CRCNetFields 00673a40).</summary>
    public static Func<int>? NetFieldChecksumSource { get; set; }

    /// <summary>Tests: the checksum a retail joinParty carries instead of the source's.</summary>
    public static int? NetFieldChecksumOverride { get; set; }

    public static int? NetFieldChecksum => NetFieldChecksumOverride ?? NetFieldChecksumSource?.Invoke();

    /// <summary>Set by the game assembly: msg_ProtocolNetfieldChecksum (MsgCRC_Init 00673d00), the context 0 dword of the Live rich presence (Party.RichPresence.cs).</summary>
    public static Func<uint>? ProtocolNetFieldChecksumSource { get; set; }

    /// <summary>Tests: the protocol checksum the presence context carries instead of the source's.</summary>
    public static uint? ProtocolNetFieldChecksumOverride { get; set; }

    public static uint? ProtocolNetFieldChecksum => ProtocolNetFieldChecksumOverride ?? ProtocolNetFieldChecksumSource?.Invoke();

    /// <summary>The "to any party host" id digit of the public join request: <c>va("%ijoinParty", 2)</c> (recomp cl_party_matchmaking.cpp:239).</summary>
    public const int AnyPartyId = 2;

    /// <summary>The first four bytes of every connectionless packet (PacketRouter::WriteOutOfBandMarker).</summary>
    public static ReadOnlySpan<byte> OobMarker => [0xff, 0xff, 0xff, 0xff];

    /// <summary>
    /// NET_OutOfBandData 006785e0 / NET_OutOfBandPrint 00678530: <c>FF FF FF FF</c> then the payload (recomp PacketRouter.cpp:73-96). A NET_OutOfBandData payload carries the NUL
    /// of its MSG_WriteString; a NET_OutOfBandPrint text is sent WITHOUT a NUL (the router rescans the copy for the terminator and sends the bytes before it).
    /// </summary>
    public static byte[] FrameOob(ReadOnlySpan<byte> payload)
    {
        var framed = new byte[4 + payload.Length];
        OobMarker.CopyTo(framed);
        payload.CopyTo(framed.AsSpan(4));
        return framed;
    }

    /// <summary>The NET_OutOfBandPrint form: the text up to its NUL, framed, no terminator.</summary>
    public static byte[] FramePrint(string text) => FrameOob(Encoding.Latin1.GetBytes(text));

    /// <summary>True when the packet starts with the connectionless marker.</summary>
    public static bool HasOobMarker(ReadOnlySpan<byte> packet) => packet.Length >= 4 && packet[..4].SequenceEqual(OobMarker);
}

/// <summary>One party-state segment as retail frames it (PartyHost_SendPartyStateToPlayer 005036f0 / PartyClient_PreParsePartyState 004f4b70).</summary>
internal readonly record struct T6RetailStateSegment(int Index, int Sequence, int TotalSize, int Offset, ReadOnlyMemory<byte> Data);

/// <summary>The retail party packets built and parsed without any game memory (pure functions; the senders in Party.Packets*.cs call them under the gate).</summary>
internal static class T6RetailPartyPackets
{
    /// <summary>PartyStatePacket_s data bytes per segment: <c>0x4b0</c> (recomp source_part91.cpp:1286,1293), the packet buffer is 0x4f0 and the state buffer 0x1c20 (six segments).</summary>
    public const int SegmentBytes = 0x4b0;
    public const int StateBufferBytes = 0x1c20;
    public const int SegmentPacketBufferBytes = 0x4f0;
    public const int MaxSegments = 6;

    /// <summary>The arguments of the public join request (recomp SendJoinRequest 005797e0).</summary>
    internal sealed class JoinPartyArgs
    {
        public int Netcode = T6PartyNetcodeValue;
        public int MsgChecksum;
        public int PlaylistVersion;
        public byte PlaylistId;
        /// <summary>The host's slot number as the recomp names it (PartyInfo +124 "ping"); 0 in invite mode or when negative.</summary>
        public short HostSlot;
        /// <summary>Subparties: (members, searchStartUTC, skill). One entry = the single-subparty form of the recomp.</summary>
        public List<(int Count, int SearchStartUtc, float Skill)> Subparties = [(1, 0, 0f)];
        /// <summary>The members' xuids, each preceded by a set bit; the list ends with a clear bit.</summary>
        public List<ulong> Xuids = [];
    }

    public const int T6PartyNetcodeValue = 0x82b;

    /// <summary>
    /// "2joinParty" request, built exactly as 005797e0 writes it: MSG_WriteString("2joinParty"); long 2091; long msg_NetFieldChecksum; long playlist_versionNum;
    /// int64 0 (the optional join challenge key 00840b30, "zero is retail's value with it off"); byte playlistId (255 = HOPPER_IGNORE_PLAYLIST in invite mode); short host slot;
    /// long 0 (006bd280 returns 0 on PC); then
    ///   one subparty:  byte 1, byte players, long searchStartUTC, float skill (the bits as a long);
    ///   n subparties:  byte n, per subparty byte count, long searchStartUTC, float skill;
    /// then per member xuid: bit 1 + int64; and a final bit 0. The leading text is a MSG_WriteString (NUL included) and the whole packet goes out through
    /// NET_OutOfBandData (marker + bytes). The bit stream is retail's msg_t: the first bit reserves a byte at the write cursor, later byte writes append after it
    /// and later bits continue in that first byte (see <see cref="T6PartyMsg"/> retail mode).
    /// Verified: the recomp sequence (reconstruction written against the Steam t6mp dump). NOT verified: the origin of every value (playlistId, host slot, skill).
    /// </summary>
    public static byte[] BuildJoinParty(JoinPartyArgs a)
    {
        var msg = new T6PartyMsg(1024, retail: true);
        msg.WriteString(T6PartyRetail.AnyPartyId.ToString() + "joinParty");
        msg.WriteLong(a.Netcode);
        msg.WriteLong(a.MsgChecksum);
        msg.WriteLong(a.PlaylistVersion);
        msg.WriteInt64(0);
        msg.WriteByte(a.PlaylistId);
        msg.WriteShort(a.HostSlot);
        msg.WriteLong(0);
        if (a.Subparties.Count == 1)
        {
            // "Asking if host has room for 1 subparty with %d players": byte 1, byte players, long start, float skill
            msg.WriteByte(1);
            msg.WriteByte(a.Subparties[0].Count);
            msg.WriteLong(a.Subparties[0].SearchStartUtc);
            msg.WriteLong(BitConverter.SingleToInt32Bits(a.Subparties[0].Skill));
        }
        else
        {
            msg.WriteByte(a.Subparties.Count);
            foreach (var (count, start, skill) in a.Subparties)
            {
                msg.WriteByte(count);
                msg.WriteLong(start);
                msg.WriteLong(BitConverter.SingleToInt32Bits(skill));
            }
        }
        foreach (ulong xuid in a.Xuids)
        {
            msg.WriteBit(true);
            msg.WriteInt64((long)xuid);
        }
        msg.WriteBit(false);
        return T6PartyRetail.FrameOob(msg.Bytes);
    }

    /// <summary>The fixed prefix of a retail joinParty (the host side of the same stream; the first read after the leading text).</summary>
    internal readonly record struct JoinPartyHeader(int Netcode, int MsgChecksum, int PlaylistVersion, int PlaylistId, int HostSlot, int Zero);

    /// <summary>Reads the fixed prefix 2091 / checksum / playlist version / int64 / playlist id / slot / long from a message positioned after the leading text.</summary>
    public static JoinPartyHeader ReadJoinPartyHeader(T6PartyMsg msg)
    {
        int netcode = msg.ReadLong();
        int checksum = msg.ReadLong();
        int version = msg.ReadLong();
        msg.ReadInt64();
        int playlistId = msg.ReadByte();
        int slot = msg.ReadShort();
        int zero = msg.ReadLong();
        return new JoinPartyHeader(netcode, checksum, version, playlistId, slot, zero);
    }

    /// <summary>
    /// One pseg datagram: MSG_WriteString("%ipseg"), byte segment index, long sequence, long total size, short offset, short size, the data
    /// (recomp source_part91.cpp:1306-1360; <c>_BigLong / _BigShort</c> are the identity on PC, so every number is little endian), sent with NET_OutOfBandData.
    /// </summary>
    public static byte[] BuildStateSegment(int partyId, int index, int sequence, int totalSize, int offset, ReadOnlySpan<byte> data)
    {
        var msg = new T6PartyMsg(SegmentPacketBufferBytes, retail: true);
        msg.WriteString(partyId.ToString() + "pseg");
        msg.WriteByte(index);
        msg.WriteLong(sequence);
        msg.WriteLong(totalSize);
        msg.WriteShort(offset);
        msg.WriteShort(data.Length);
        msg.WriteBytes(data);
        return T6PartyRetail.FrameOob(msg.Bytes);
    }

    /// <summary>Cuts an assembled state (cursize bytes) into the pseg datagrams of one send (segments of 0x4b0; at most six: the buffers are 0x1c20 bytes).</summary>
    public static List<byte[]> BuildStateSegments(int partyId, int sequence, ReadOnlySpan<byte> state)
    {
        var packets = new List<byte[]>();
        int segments = (state.Length + SegmentBytes - 1) / SegmentBytes;
        if (segments > MaxSegments || state.Length > StateBufferBytes)
            return packets;
        for (int i = 0; i < segments; ++i)
        {
            int offset = i * SegmentBytes;
            int size = Math.Min(SegmentBytes, state.Length - offset);
            packets.Add(BuildStateSegment(partyId, i, sequence, state.Length, offset, state.Slice(offset, size)));
        }
        return packets;
    }

    /// <summary>PartyClient_PreParsePartyState 004f4b70: after the leading text: byte index, long sequence, long total, short offset, short size, the data.</summary>
    public static bool TryReadStateSegment(T6PartyMsg msg, out T6RetailStateSegment segment)
    {
        int index = msg.ReadByte();
        int sequence = msg.ReadLong();
        int total = msg.ReadLong();
        int offset = msg.ReadShort() & 0xffff;
        int size = msg.ReadShort() & 0xffff;
        segment = default;
        if (msg.Overflowed || index is < 0 or >= MaxSegments || size < 0 || total < 1 || total > StateBufferBytes || offset + size > StateBufferBytes)
            return false;
        var data = msg.ReadBytes(size);
        if (msg.Overflowed)
            return false;
        segment = new T6RetailStateSegment(index, sequence, total, offset, data);
        return true;
    }

    /// <summary>
    /// "%iserverchallenge %u" (cl_party_frame.cpp:1713-1721, lobby of a dedicated host): a NET_OutOfBandPrint, so NO terminating NUL.
    /// NOT verified: where party->serverChallenge (t6mp +0xb2d8) is set (the recomp reconstruction only resends it); the interval is the dvar party_challengeResponseInterval.
    /// </summary>
    public static byte[] BuildServerChallenge(int partyId, uint challenge) => T6PartyRetail.FramePrint($"{partyId}serverchallenge {challenge}");
}

/// <summary>The party state header fields that are fixed in layout (everything before the lobby-only tail), as PartyClient_ParsePartyStateHeaderData reads them.</summary>
internal sealed class T6RetailPartyStateHeader
{
    public int HostChangelist;                 // MSG_ReadLong -> party->hostChangelist (the version 0x1ad225 in the recomp's "Host CL#")
    public int PartyStateChangeTime;
    public byte[] SessionId = [];              // 8
    public byte[] HostAddress = [];            // 0x25
    public byte[] KeyExchangeKey = [];         // 0x10
    public int SessionModeState;               // Com_SessionMode_ReadModes 006659b0: one byte
    public int GameModeState;                  // MSG_ReadShort
    public int PlaylistId;                     // byte -> s_playlistId
    public List<(bool Present, long Xuid)> MigrationNominees = [];   // partyId 0 only: PartyMigrate_ClientRead 0050c030
    public int MigrationHostTimeMs;
    public int UiState, UiEvent;
    public byte[] SessionNonce = [];           // int64 (8 bytes)
    public int SessionFlags;
    public int LobbyFlags;
    public int GameStartRelativeMs, InterEndRelativeMs;
    public int PublicSlots, PrivateSlots, HostNum;
    public int MigrateIndexBits;               // MSG_ReadBits(2)
    public bool PreviousMapVoted;              // one bit
    public int VotePossible;                   // byte
    public bool VetoPassed;                    // one bit
    public bool HasPresenceSession;            // one bit; then long flags and the 0x3d byte XSESSION_INFO
    public int PresenceFlags;
    public byte[] PresenceSessionInfo = [];    // 0x3d
    public bool TeamBased;                     // one bit
    public int AllowedTeams;                   // MSG_ReadBits(10)
    public bool HasLeagueTeam;                 // one bit; then int64 id and a string
    public long LeagueTeamId;
    public string LeagueTeamName = "";
    /// <summary>False when the reader stopped at the partyId 0 (lobby) tail: Com_GametypeSettings_Read 006646d0 / the playlist-entry block are not ported.</summary>
    public bool Complete;
    public int MapPackFlags;
    /// <summary>The lobby tail (<see cref="T6RetailPartyState.ReadLobbyTail"/>): the eight lastEntries bytes (empty when not read), the optional map / game type overrides, the Zombies start location, the zlib gametype settings.</summary>
    public byte[] LastEntries = [];
    public string? MapOverride, GametypeOverride, ZombiesStartLocation;
    public byte[] GametypeSettings = [];
}

/// <summary>PartyClient_ParsePartyStateHeaderData 004f2fd0 (recomp Engine/src/CIL_library/source_part89.cpp:1760-2440) as a pure reader over a retail msg_t.</summary>
internal static class T6RetailPartyState
{

    /// <summary>
    /// The lobby (partyId 0) tail of PartyClient_ParsePartyStateHeaderData 004f2fd0 (recomp Engine/src/CIL_library/source_part89.cpp:2117-2272), after the league block:
    ///   private match (sGameModeState bit 1) clear and not a demo (bit 5): online play (sSessionModeState bits 0..1 clear): eight playlist entry bytes (lastEntries), then a bit and
    ///   a map name override string, a bit and a game type override string; then Com_GametypeSettings_Read 006646d0 (short length at most 0xc00, that many bytes: a zlib stream);
    ///   private match: map name string, game type string, (Zombies) start location string, then the gametype settings;
    ///   a demo: not supported (false).
    /// then the long mapPackFlags (source_part89.cpp:2414). Returns false for a truncated message or an unsupported mode.
    /// </summary>
    public static bool ReadLobbyTail(T6PartyMsg msg, T6RetailPartyStateHeader h, int gameModeState, int sessionModeState)
    {
        if ((gameModeState & 0x20) != 0)
            return false;
        if ((gameModeState & 2) == 0)
        {
            if ((sessionModeState & 3) == 0)
            {
                h.LastEntries = new byte[8];
                for (int i = 0; i < 8; ++i)
                    h.LastEntries[i] = (byte)msg.ReadByte();
            }
            if (msg.ReadBit())
                h.MapOverride = Encoding.Latin1.GetString(msg.ReadString(0x400));
            if (msg.ReadBit())
                h.GametypeOverride = Encoding.Latin1.GetString(msg.ReadString(0x400));
        }
        else
        {
            h.MapOverride = Encoding.Latin1.GetString(msg.ReadString(0x400));
            h.GametypeOverride = Encoding.Latin1.GetString(msg.ReadString(0x400));
            if ((sessionModeState & 0x10) != 0)
                h.ZombiesStartLocation = Encoding.Latin1.GetString(msg.ReadString(0x400));
        }
        int length = msg.ReadShort() & 0xffff;
        if (length > 0xc00)
            return false;
        h.GametypeSettings = msg.ReadBytes(length);
        h.MapPackFlags = msg.ReadLong();
        h.Complete = !msg.Overflowed;
        return h.Complete;
    }
    /// <summary>
    /// Reads the header of a reassembled party state. Verified against the recomp source for the sequence up to the league block; for <paramref name="partyId"/> 0 (the lobby) the
    /// tail (playlist entry bytes, optional map / gametype override strings, Com_GametypeSettings_Read) is NOT ported, so <see cref="T6RetailPartyStateHeader.Complete"/> stays
    /// false and the member list cannot follow. For partyId != 0 the tail is only mapPackFlags (source_part89.cpp:2418) and the result is complete.
    /// The host WRITER (PartyHost_WritePartyState 00502690, source_part91.cpp:2186-3000) writes the same sequence; it is not ported either (a Ferrite client never hosts a retail party).
    /// </summary>
    public static T6RetailPartyStateHeader? ReadHeader(T6PartyMsg msg, int partyId)
    {
        var h = new T6RetailPartyStateHeader
        {
            HostChangelist = msg.ReadLong(),
            PartyStateChangeTime = msg.ReadLong(),
            SessionId = msg.ReadBytes(8),
            HostAddress = msg.ReadBytes(0x25),
            KeyExchangeKey = msg.ReadBytes(0x10),
            SessionModeState = msg.ReadByte(),
            GameModeState = msg.ReadShort(),
            PlaylistId = msg.ReadByte(),
        };
        if (partyId == 0)
        {
            // PartyMigrate_ClientRead 0050c030 (PartyMigrateWire::ReadClientNominees): long host time, then (flag bit, int64) until a clear flag. A truncated message reads as "set".
            h.MigrationHostTimeMs = msg.ReadLong();
            for (int i = 0; i < 0x12 && msg.ReadBit(); ++i)
                h.MigrationNominees.Add((true, msg.ReadInt64()));
        }
        h.UiState = msg.ReadLong();
        h.UiEvent = msg.ReadLong();
        h.SessionNonce = msg.ReadBytes(8);
        h.SessionFlags = msg.ReadLong();
        h.LobbyFlags = msg.ReadByte();
        h.GameStartRelativeMs = msg.ReadLong();
        h.InterEndRelativeMs = msg.ReadLong();
        h.PublicSlots = msg.ReadByte();
        h.PrivateSlots = msg.ReadByte();
        h.HostNum = msg.ReadByte();
        h.MigrateIndexBits = (int)msg.ReadBits(2);
        h.PreviousMapVoted = msg.ReadBit();
        h.VotePossible = msg.ReadByte();
        h.VetoPassed = msg.ReadBit();
        h.HasPresenceSession = msg.ReadBit();
        if (h.HasPresenceSession)
        {
            h.PresenceFlags = msg.ReadLong();
            h.PresenceSessionInfo = msg.ReadBytes(0x3d);
        }
        h.TeamBased = msg.ReadBit();
        h.AllowedTeams = (int)msg.ReadBits(10);
        h.HasLeagueTeam = msg.ReadBit();
        if (h.HasLeagueTeam)
        {
            h.LeagueTeamId = msg.ReadInt64();
            h.LeagueTeamName = Encoding.Latin1.GetString(msg.ReadString(0x20));
        }
        if (msg.Overflowed)
            return null;
        if (partyId == 0)
            return h;       // Complete = false: the lobby tail is not ported
        h.MapPackFlags = msg.ReadLong();
        h.Complete = !msg.Overflowed;
        return h.Complete ? h : null;
    }
}
