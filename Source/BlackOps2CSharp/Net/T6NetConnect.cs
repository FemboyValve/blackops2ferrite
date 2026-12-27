using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The connectionless handshake and the connection lifetime, client half (the server half is Server/SvConnectionless.cs).
//
// Retail functions [recomp] (labels of the recomp's banners; the recovered sources are Game/Client/src/ClientCore/cl_main.cpp,
// Engine/src/CIL_library/source_part28.cpp):
//   CL_CheckForResend 004ddb10      the 3000 ms resend of "getchallenge" (CA_CONNECTING) and of the connect packet (CA_CHALLENGING),
//                                   the 100 ms "stats" packets (CA_SENDINGSTATS, T6StatsUplinkClient)
//   CL_ConnectionlessPacket         "challengeResponse %i", "connectResponse", "requeststats", "statresponse %lld", "steamAuthReq",
//                                   "disconnect <reason>", "error\n<text>", "print\n<text>"
//   CL_AuthRequestPacket 004de670   the "steamAuth" reply (the platform ticket) to "steamAuthReq"
//   CL_Disconnect (cl_main_mp)      the reliable client command "disconnect", written into three uplink packets
//   CL_CheckTimeout 007eba60        cl_timeout / cl_connectTimeout / cl_connectionAttempts, six consecutive misses
//   MSG_CRCNetFields 00673a40       msg_NetFieldChecksum
// Wire (connectionless = 0xFFFFFFFF + text):
//   client: getchallenge | connect "<info>" | stats\0 ... | steamAuth\0 [id64][len16][ticket]
//   server: challengeResponse N | connectResponse | requeststats | statresponse M | steamAuthReq\0 [server id64] | disconnect <reason> |
//           error\n<EXE_ text> | print\n<text>
// The connect info string is retail's: the userinfo plus protocol (0x82b), netfieldchk, sessionmode, challenge, invited, xuid (hex), steamid
// (decimal), qport and migrating, set with Info_SetValueForKey semantics (the key replaced, an empty value removing it).
//
// Steam authentication decision (the owner asked to choose the retail way where the images make it clear): retail has NO ticket in the
// connect string. After the client is CS_ACTIVE the server asks for it with the connectionless "steamAuthReq" + its own Steam id (SV_SteamAuthClientRequest
// 007e7f70, repeated every pass until the blob arrives, the client is kicked at the sixth miss with PLATFORM_STEAM_CONNECT_FAIL), the client answers
// "steamAuth" + its id64 + a 16 bit length + the ticket bytes (CL_AuthRequestPacket 004de670), and the server hands them to
// LiveSteam_Server_ClientSteamAuthentication 007e9380 (SV_AuthClient 00686a00 is the dispatch). This port keeps exactly that packet pair; the
// platform call behind it is IT6JoinAuthenticator (Server/SvConnectionless.cs). There is no "authTicket" connect key.
//
// NOT RETAIL (each counted or visible in the API):
//  * msg_NetFieldChecksum: retail seeds a CRC with Party_CRCPartyFields (the Demonware party field tables, not ported) and uses its
//    Com_BlockChecksumKey32; this port chains a standard CRC-32 over the same tables in the same retail order and over the same members (name, bits,
//    hint), so two peers agree exactly when their tables are identical, but the number differs from the retail one.
//  * The "requeststats" trigger: the recovered server sources contain the client's receiving arm only (the sender is not in the recovered
//    sources); the server endpoint sends it after connectResponse and every second until the stats upload is complete.
//  * The client ignores a connectionless reply that does not come from the server's base address (retail trusts "challengeResponse" from anywhere
//    and updates the server address from it).
//  * cl_timeout / cl_connectTimeout defaults (the images keep them in a float global that is not recovered): 60 s / 90 s like the server's.
//  * The client numbers of connstate_t are the ones the recovered comparisons need (CONNECTING 3 .. ACTIVE 9); the cgame owns Loading..Active.
// ============================================================================

/// <summary>connstate_t (the values the recovered CL_ConnectionlessPacket / CL_CheckTimeout comparisons need). Loading, Primed and Active belong to the cgame.</summary>
internal enum T6ClientConnectState
{
    Disconnected = 0,
    Cinematic = 1,
    Logo = 2,
    Connecting = 3,
    Challenging = 4,
    Connected = 5,
    SendingStats = 6,
    Loading = 7,
    Primed = 8,
    Active = 9,
}

/// <summary>The protocol constants and msg_NetFieldChecksum (MsgCRC_Init 00673d00).</summary>
internal static class T6NetProtocol
{
    /// <summary>The protocol number of the connect string (0x82b = 2091).</summary>
    public const int Version = 0x82b;

    static int? checksum;

    /// <summary>MSG_CRCNetFields over the generated tables (Net/T6NetFields.g.cs), computed once.</summary>
    public static int NetFieldChecksum => checksum ??= Compute(RetailOrder());

    /// <summary>The tables in the order of MSG_CRCNetFields 00673a40 (the order is protocol significant).</summary>
    public static IEnumerable<T6NetFieldList> RetailOrder()
    {
        yield return T6NetFields.Entity[0];   // entityStateFields
        yield return T6NetFields.Entity[21];  // eventEntityStateFields
        yield return T6NetFields.Entity[1];   // playerEntityStateFields
        yield return T6NetFields.Entity[2];   // corpseEntityStateFields
        yield return T6NetFields.Entity[14];  // vehicleEntityStateFields
        yield return T6NetFields.Entity[13];  // planeStateFields
        yield return T6NetFields.Entity[3];   // itemEntityStateFields
        yield return T6NetFields.Entity[7];   // soundBlendEntityStateFields
        yield return T6NetFields.Entity[9];   // loopFxEntityStateFields
        yield return T6NetFields.Entity[4];   // missileEntityStateFields
        yield return T6NetFields.Entity[6];   // scriptMoverStateFields
        yield return T6NetFields.Entity[8];   // fxStateFields
        yield return T6NetFields.ArchivedEntity;
        yield return T6NetFields.MatchState;
        yield return T6NetFields.ClientState;
        yield return T6NetFields.PlayerState;
        yield return T6NetFields.Objective;
        yield return T6NetFields.HudElems;
        yield return T6NetFields.Entity[16];  // actorEntityStateFields
        yield return T6NetFields.ActorState;
        yield return T6NetFields.Entity[12];  // helicopterEntityStateFields
        yield return T6NetFields.Entity[11];  // turretEntityStateFields
    }

    static readonly uint[] CrcTable = BuildTable();

    static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; ++i)
        {
            uint c = i;
            for (int k = 0; k < 8; ++k)
                c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    static uint Update(uint running, byte b) => (running >> 8) ^ CrcTable[(b ^ running) & 0xff];

    /// <summary>MSG_CRCNetField per field (NetFieldChecksum::AppendField): the name bytes, the four bytes of <c>bits</c> (little endian) and the hint byte.
    /// The list order and the field order are part of the value.</summary>
    public static int Compute(IEnumerable<T6NetFieldList> lists)
    {
        uint running = 0xffffffffu;
        foreach (T6NetFieldList list in lists)
        {
            foreach (T6NetField f in list.Fields)
            {
                string name = f.Name;
                for (int i = 0; i < name.Length; ++i)
                    running = Update(running, (byte)name[i]);
                int bits = f.Bits;
                running = Update(running, (byte)bits);
                running = Update(running, (byte)(bits >> 8));
                running = Update(running, (byte)(bits >> 16));
                running = Update(running, (byte)(bits >> 24));
                running = Update(running, f.Hint);
            }
        }
        return (int)~running;
    }
}

/// <summary>Info_ValueForKey / Info_SetValueForKey / Info_RemoveKey on "\key\value" strings, and the connect-time sanitising of a received userinfo.</summary>
internal static class T6InfoString
{
    public const int MaxLength = 0x3ff;

    static List<(string Key, string Value)> Pairs(string info)
    {
        var list = new List<(string, string)>();
        string[] t = info.Split('\\');
        for (int i = info.StartsWith('\\') ? 1 : 0; i + 1 < t.Length; i += 2)
            list.Add((t[i], t[i + 1]));
        return list;
    }

    static string Join(List<(string Key, string Value)> pairs)
    {
        var sb = new StringBuilder();
        foreach (var (k, v) in pairs)
            sb.Append('\\').Append(k).Append('\\').Append(v);
        return sb.ToString();
    }

    /// <summary>Info_ValueForKey (t6mp 00508710): the first pair whose key matches ignoring case; empty when absent.</summary>
    public static string Value(string info, string key)
    {
        foreach (var (k, v) in Pairs(info))
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return v;
        return "";
    }

    static string Clean(string s, bool keepHigh = true)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == '"' || c == ';' || c == '\\' || c < 0x20 || (!keepHigh && c > 0x7e))
                continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static string Remove(string info, string key)
    {
        var pairs = Pairs(info);
        pairs.RemoveAll(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
        return Join(pairs);
    }

    /// <summary>Info_SetValueForKey (t6mp 00406830): the key removed, then appended when the value is not empty; refused characters are dropped
    /// (retail prints and refuses the whole pair; a refused pair here is the cleaned one); the result is kept under <see cref="MaxLength"/> bytes
    /// (an overflowing pair is not added).</summary>
    public static string Set(string info, string key, string value)
    {
        key = Clean(key, false);
        value = Clean(value);
        info = Remove(info, key);
        if (key.Length == 0 || value.Length == 0)
            return info;
        string pair = "\\" + key + "\\" + value;
        return info.Length + pair.Length > MaxLength ? info : info + pair;
    }

    /// <summary>
    /// Info_SetValueForKey / Info_SetValueForKey_Big (recomp 00707510 / 00707710; InfoString::Set): the exact retail rules the replicated
    /// dvar strings need, which <see cref="Set"/> (the connect-time userinfo) relaxes. A string already at the limit refuses ("Info_SetValueForKey:
    /// oversize infostring"); the value loses every backslash, semicolon and quote; a key holding one of them is refused with a print; the
    /// key is removed (an exact, case-sensitive key match); an empty value ends there; a pair that would take the string over
    /// <paramref name="limit"/> (1024 / 20480 for the Big form) is refused with a print.
    /// </summary>
    public static string SetValueForKey(string info, string key, string value, int limit, Action<string>? print = null)
    {
        if (info.Length >= limit)
        {
            print?.Invoke("\u0015Info_SetValueForKey: oversize infostring");
            return info;
        }
        var sanitized = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length && i < limit - 1; ++i)
            if (value[i] != '\\' && value[i] != ';' && value[i] != '"')
                sanitized.Append(value[i]);
        if (key.Contains('\\') || key.Contains(';') || key.Contains('"'))
        {
            print?.Invoke($"\u0015Can't use keys with a \\ ; or \"\nkey: '{key}'\nvalue: '{value}'");
            return info;
        }
        info = RemoveExact(info, key);
        if (sanitized.Length == 0)
            return info;
        string pair = "\\" + key + "\\" + sanitized;
        if (pair.Length >= limit)
        {
            print?.Invoke("\u0015Info buffer length exceeded, not including key/value pair in response\n");
            return info;
        }
        if (info.Length + pair.Length > limit)
        {
            print?.Invoke($"\u0015Info string length exceeded\nkey: '{key}'\nvalue: '{value}'\nInfo string:\n{info}\n");
            return info;
        }
        return info + pair;
    }

    /// <summary>InfoString::Remove (Info_RemoveKey 00707320): the first pair whose key equals <paramref name="key"/> exactly is cut out.</summary>
    static string RemoveExact(string info, string key)
    {
        if (key.Contains('\\'))
            return info;
        var pairs = Pairs(info);
        int at = pairs.FindIndex(p => string.Equals(p.Key, key, StringComparison.Ordinal));
        if (at < 0)
            return info;
        pairs.RemoveAt(at);
        return Join(pairs);
    }

    /// <summary>SV_SanitizeName 006896b0: leading spaces dropped, at most 31 characters; true when at least four letters or digits remain.</summary>
    public static bool SanitizeName(string name, out string sanitized)
    {
        var sb = new StringBuilder();
        int alnum = 0;
        foreach (char c in name)
        {
            if (alnum == 0 && c == ' ')
                continue;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                ++alnum;
            sb.Append(c);
            if (sb.Length == 0x1f)
                break;
        }
        sanitized = sb.ToString();
        return alnum > 3;
    }

    /// <summary>What the server stores of a connecting client's userinfo: duplicate keys dropped (the first wins, as Info_ValueForKey reads it), no
    /// pair with an empty key or value, no backslash, quote, semicolon or control character in a key or value, the name cleaned
    /// (SV_UserinfoChanged 0068a... : a name with fewer than four letters or digits becomes "Unknown Soldier N"), the whole under 1023 bytes.</summary>
    public static string SanitizeUserinfo(string info, int slot)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outPairs = new List<(string Key, string Value)>();
        foreach (var (rk, rv) in Pairs(info))
        {
            string k = Clean(rk, false);
            string v = Clean(rv);
            if (k.Length == 0 || v.Length == 0 || !seen.Add(k))
                continue;
            if (string.Equals(k, "name", StringComparison.OrdinalIgnoreCase))
                v = SanitizeName(v, out string clean) ? clean : "Unknown Soldier " + slot.ToString(CultureInfo.InvariantCulture);
            outPairs.Add((k, v));
        }
        if (!seen.Contains("name"))
            outPairs.Add(("name", "Unknown Soldier " + slot.ToString(CultureInfo.InvariantCulture)));
        string joined = Join(outPairs);
        while (joined.Length > MaxLength && outPairs.Count > 0)
        {
            outPairs.RemoveAt(outPairs.Count - 1);
            joined = Join(outPairs);
        }
        return joined;
    }

    /// <summary>The C <c>atoi</c> of a value: optional spaces and sign, then digits; anything else is 0. Wraps like the 32 bit conversion.</summary>
    public static int Atoi(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t'))
            ++i;
        bool neg = false;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            neg = s[i++] == '-';
        long v = 0;
        for (; i < s.Length && s[i] >= '0' && s[i] <= '9'; ++i)
            v = unchecked(v * 10 + (s[i] - '0'));
        return unchecked((int)(neg ? -v : v));
    }

    /// <summary><c>_strtoui64(s, 0, 16)</c>.</summary>
    public static ulong ParseHex64(string s)
    {
        ulong v = 0;
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t'))
            ++i;
        if (i + 1 < s.Length && s[i] == '0' && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            i += 2;
        for (; i < s.Length; ++i)
        {
            char c = s[i];
            int d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
            if (d < 0)
                break;
            v = unchecked(v * 16 + (uint)d);
        }
        return v;
    }
}

/// <summary>Everything the platform supplies for a connect attempt (the caller reads it from OnlineServices; the netcode never asks a platform).</summary>
internal sealed class T6ConnectIdentity
{
    /// <summary>The "xuid" key (hex): retail's s_winUserData xuidString. 0 = the key is omitted.</summary>
    public ulong Xuid;
    /// <summary>The "steamid" key (decimal) and the id of the "steamAuth" reply (LiveSteam_GetUserSteamIDAsXUID). 0 = omitted.</summary>
    public ulong SteamId;
    /// <summary>The platform ticket the "steamAuth" reply carries (at most 2048 bytes); null or empty = an empty ticket.</summary>
    public byte[]? AuthTicket;
    /// <summary>Dvar_InfoString(userinfo): "\name\x\rate\..."; the protocol keys are added to it.</summary>
    public string UserInfo = "";
    /// <summary>The "sessionmode" key = (sSessionModeState >> 4) & 1, the ZOMBIES mode bit (0 for multiplayer); the server refuses a mismatch. NOT an "online" flag: the retail join sets it from the game mode (T6RetailJoin).</summary>
    public bool OnlineSession = true;
    /// <summary>"invited": the client came through a party invite (flags bit 2).</summary>
    public bool Invited = true;
    /// <summary>The compressed stats image of CA_SENDINGSTATS (0xc400 bytes, LiveStats_CompressStats' output) and its packet count.</summary>
    public byte[]? Stats;
    /// <summary>Under <see cref="T6RetailWire.Enabled"/> the ONLY image that may be uploaded (a Demonware read); <see cref="Stats"/> is ignored there. Null = the connect aborts at "requeststats".</summary>
    public T6RetailStatsImage? RetailStats;
    public int StatsPacketCount = T6StatsUplinkClient.MaxPackets;
    /// <summary>NOT RETAIL: the upload pace (see T6StatsUplinkClient.Burst).</summary>
    public int StatsBurst = 1, StatsIntervalMs = T6StatsUplinkClient.ResendIntervalMs, StatsResendAfterMs;
    /// <summary>Compatibility / test overrides of the connect keys (null = this build's values).</summary>
    public int? Protocol, NetFieldChecksum;
    /// <summary>Retail wire only (T6RetailWire.Enabled): LiveSteam_Client_ConnectToSteamServer (007e7e30): the auth blob for the server steam id the server's "steamAuthReq"
    /// names (SteamUser()->InitiateGameConnection(blob, 0x800, serverSteamId, ip 0, port 0, secure true)); null / empty = no blob = the join is dropped.</summary>
    public Func<ulong, byte[]?>? SteamConnectBlob;
    /// <summary>Retail wire only: true while the blob for that server id is still being made by the platform (the engine's Auth service is asynchronous, retail's InitiateGameConnection is not).
    /// The "steamAuth" reply then waits and asks again each frame; once this is false and <see cref="SteamConnectBlob"/> still has no blob, the join is dropped.</summary>
    public Func<ulong, bool>? SteamConnectBlobPending;
    /// <summary>Retail wire only: clientUIActives.migrationState != CMSTATE_INACTIVE (the "migrating" key).</summary>
    public bool Migrating;
    /// <summary>Retail wire only: dwGetConnectionTaskStatus(serverAddress) != TASK_NOTCOMPLETE (CL_CheckForResend sends "getchallenge" only then). Null = complete.</summary>
    public Func<bool>? ConnectionTaskComplete;
}

internal delegate void T6NetMessageHandler(ReadOnlySpan<byte> message);

/// <summary>The client half of the connection: CL_Connect_f's state machine, CL_CheckForResend, the connectionless replies, the stats upload, the
/// disconnect and the timeouts. Loading / Primed / Active are the cgame's (<see cref="SetCgameState"/>). Not thread safe; drive it with <see cref="Frame"/>.</summary>
internal sealed class T6NetClientEndpoint
{
    /// <summary>The connect / getchallenge resend interval (CL_CheckForResend: realtime - connectTime >= 3000).</summary>
    public const int ResendIntervalMs = 3000;
    /// <summary>NOT RETAIL: the re-poll interval while the platform connection to the server is not up yet (see CheckForResend).</summary>
    public const int HeldRetryMs = 250;
    int heldCountTime = -99999;

    // cl_timeout / cl_connectTimeout / cl_connectionAttempts
    public float TimeoutSeconds = 60f, ConnectTimeoutSeconds = 90f;
    public int ConnectionAttempts = 10;

    public T6ClientConnectState State { get; private set; }
    public T6NetAddress ServerAddress { get; private set; }
    public int Challenge { get; private set; }
    public int QPort { get; private set; }
    public readonly T6Netchan Netchan = new();
    /// <summary>The uplink (CL_WritePacket) of this connection; replaced by each <see cref="Connect"/>.</summary>
    public T6UplinkClient Uplink { get; private set; } = new();
    public T6StatsUplinkClient Stats { get; private set; } = new();
    /// <summary>NOT RETAIL, diagnostics: the stats upload's progress lines.</summary>
    public Action<string>? StatsLog;
    /// <summary>NOT RETAIL, diagnostics: a process-wide sink used when no instance hook is set (an endpoint the owner did not reach).</summary>
    public static Action<string>? Trace;
    /// <summary>Every diagnostic line carries a short id of THIS endpoint object, so two endpoints in one process are told apart.</summary>
    public int Id => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    void Emit(string text) => (StatsLog ?? Trace)?.Invoke("[ep " + Id.ToString("x") + "] " + text);
    /// <summary>NOT RETAIL, diagnostics: an INFO line of the connection that owns this endpoint (the gamestate, the first snapshot).</summary>
    public void Note(string text) => Emit(text.EndsWith((char)10) ? text : text + (char)10);
    int lastStatsTrace_ = -99999;
    /// <summary>The last "error" text, the last disconnect reason, the last "print" text.</summary>
    public string? LastError { get; private set; }
    public string? LastDisconnectReason { get; private set; }
    public string? LastServerMessage { get; private set; }
    public int ConnectPacketCount => connectPacketCount;
    public int LastPacketTime => lastPacketTime;
    public bool NetchanReady { get; private set; }
    public long DatagramsReceived, Malformed, SteamAuthSent;
    public int InternalFaults;

    /// <summary>State changes (old, new).</summary>
    public event Action<T6ClientConnectState, T6ClientConnectState>? StateChanged;
    /// <summary>The connection ended: the server's "disconnect" reason, or the local one (EXE_DISCONNECTED for a client-side disconnect).</summary>
    public event Action<string>? Disconnected;
    /// <summary>An ERR_DROP of the connection: a server "error" text or a local failure (EXE_ERR_SERVER_TIMEOUT).</summary>
    public event Action<string>? Failed;
    public event Action<string>? PrintReceived;
    /// <summary>Retail wire: the server's connectionless "loadingnewmap\n&lt;map&gt;\n&lt;gametype&gt;" (CL_DispatchConnectionlessPacket, recomp CIL_library/source_part28.cpp:860..890, retail 004de7b0):
    /// the state went back to CA_CONNECTED (CL_SetupForNewServerMap 004dfa70 / "uploadStats" are the owner's: it unloads the old level and asks Demonware to store the stats).</summary>
    public event Action<string, string>? LoadingNewMap;
    /// <summary>clientConnection_t.isServerRestarting: the server's connectionless "fastrestart" while CA_ACTIVE (source_part28.cpp:891..907).</summary>
    public bool IsServerRestarting { get; private set; }
    /// <summary>clc.lastPacketSentTime of the uplink (CL_WritePacket sets it; CL_ReadyToSendPacket reads it).</summary>
    int lastUplinkSentTime = -9999;
    /// <summary>A complete sequenced message from the server (the netchan payload: the server message the cgame parses).</summary>
    public T6NetMessageHandler? ServerMessage;

    IT6Datagram transport = null!;
    T6NetAddress server;
    T6ConnectIdentity identity = new();
    int now, connectTime, connectPacketCount, lastPacketTime, timeoutCount;
    byte[]? outBuffer, inBuffer;
    readonly byte[] rx = new byte[0x10000 + 64];
    readonly T6NetMessage rxMsg = new(0x10000 + 64);
    readonly byte[] oob = new byte[T6StatsUplinkClient.PacketSize + 64];
    readonly byte[] wire = new byte[0x1000];

    void SetState(T6ClientConnectState s)
    {
        if (State == s)
            return;
        T6ClientConnectState old = State;
        State = s;
        Emit("T6 net client: state " + old + " -> " + s + " (error '" + LastError + "', disconnect reason '" + LastDisconnectReason + "')" + (char)10);
        StateChanged?.Invoke(old, s);
    }

    /// <summary>CL_Connect_f: the server address is the one the caller resolved (a Udp, InProcess or Platform address). <paramref name="qport"/> is the channel's
    /// 16 bit port (retail g_qport + localClientNum).</summary>
    public void Connect(IT6Datagram datagram, in T6NetAddress serverAddress, T6ConnectIdentity id, int qport, int nowMs)
    {
        transport = datagram;
        Drain();
        server = serverAddress;
        ServerAddress = serverAddress;
        identity = id;
        QPort = qport & 0xffff;
        now = nowMs;
        Challenge = 0;
        connectPacketCount = 0;
        connectTime = nowMs - 99999;
        heldCountTime = nowMs - 99999;
        lastPacketTime = 0;
        timeoutCount = 0;
        NetchanReady = false;
        pendingSteamAuth_ = null;
        lastUplinkSentTime = -9999;
        IsServerRestarting = false;
        LastError = LastDisconnectReason = LastServerMessage = null;
        Uplink = new T6UplinkClient();
        Stats = new T6StatsUplinkClient();
        SetState(T6ClientConnectState.Connecting);
    }

    /// <summary>The cgame's transitions after Connected (Loading, Primed, Active; also back to Connected for a map change).</summary>
    public void SetCgameState(T6ClientConnectState s)
    {
        if (State >= T6ClientConnectState.Connected && s >= T6ClientConnectState.Connected)
            SetState(s);
    }

    /// <summary>One client frame: receive, resend, time out.</summary>
    public void Frame(int nowMs)
    {
        now = nowMs;
        if (State == T6ClientConnectState.Disconnected)
        {
            Drain(); // what a closed connection receives is discarded (a late "disconnect" must not end the next attempt)
            return;
        }
        RetryPendingSteamAuth();
        ReceiveAll();
        CheckForResend();
        CheckTimeout();
    }

    void Drain()
    {
        int guard = 0;
        while (transport is not null && guard++ < 65536 && transport.TryReceive(rx, out _, out _))
        {
        }
    }

    void ReceiveAll()
    {
        int guard = 0;
        while (State != T6ClientConnectState.Disconnected && guard++ < 4096 && transport.TryReceive(rx, out int length, out T6NetAddress from))
        {
            ++DatagramsReceived;
            try
            {
                ProcessDatagram(from, rx.AsSpan(0, length));
            }
            catch (Exception)
            {
                ++InternalFaults;
            }
        }
    }

    /// <summary>CL_PacketEvent for one datagram (public for the fuzz test). Never throws on malformed input.</summary>
    public void ProcessDatagram(in T6NetAddress from, ReadOnlySpan<byte> data)
    {
        if (State <= T6ClientConnectState.SendingStats && (Trace is not null || StatsLog is not null))
            Emit("datagram " + data.Length + " bytes in state " + State + (T6NetOob.TryGetPayload(data, out ReadOnlySpan<byte> peek) ? ", connectionless '" + System.Text.Encoding.Latin1.GetString(peek[..Math.Min(peek.Length, 14)]).Replace((char)0, (char)46) + "'" : ", sequenced") + (char)10);
        if (State == T6ClientConnectState.Disconnected)
            return;
        if (T6NetOob.TryGetPayload(data, out ReadOnlySpan<byte> payload))
        {
            Connectionless(from, payload);
            return;
        }
        if (!NetchanReady || State < T6ClientConnectState.Connected || data.Length > rxMsg.MaxSize || !SameBase(from, server))
            return;
        data.CopyTo(rxMsg.Data);
        rxMsg.CurSize = data.Length;
        // CL_PacketEvent 004df960 (recomp cl_main.cpp:2218..2224): lastPacketTime is refreshed for every packet from the server's address BEFORE
        // Netchan_Process, so a fragment, an acknowledgement or a duplicate keeps the connection alive too. The Ferrite wire keeps its own rule.
        if (T6RetailWire.Enabled)
            lastPacketTime = now;
        if (!Netchan.Process(rxMsg))
            return;
        lastPacketTime = now;
        ServerMessage?.Invoke(rxMsg.Payload);
    }

    // ---------------------------------------------------------------- CL_ConnectionlessPacket

    static string Latin1(ReadOnlySpan<byte> b) => Encoding.Latin1.GetString(b);

    void Connectionless(in T6NetAddress from, ReadOnlySpan<byte> payload)
    {
        if (T6RetailWire.Enabled && IsReliableBundle(payload))
        {
            ReliableBundle(from, payload);
            return;
        }
        int nul = payload.IndexOf((byte)0);
        ReadOnlySpan<byte> head = nul < 0 ? payload : payload[..nul];
        ReadOnlySpan<byte> binary = nul < 0 ? default : payload[(nul + 1)..];
        string text = Latin1(head);
        int sep = text.IndexOfAny([' ', '\n']);
        string cmd = sep < 0 ? text : text[..sep];
        string arg = sep < 0 ? "" : text[(sep + 1)..];
        bool fromServer = SameBase(from, server);

        if (Is(cmd, "challengeResponse"))
        {
            if (State != T6ClientConnectState.Connecting || !fromServer)
            {
                // retail: "Unwanted challenge response received.  Ignored." (state != CA_CONNECTING; it has no sender test)
                Emit("T6 connect: challengeResponse IGNORED (state " + State + ", from the server's address " + fromServer + ")" + (char)10);
                return;
            }
            Challenge = T6InfoString.Atoi(arg);
            Emit("T6 connect: challengeResponse received, challenge " + Challenge + ", the connect packet follows at once" + (char)10);
            // CL_DispatchConnectionlessPacket 004de7b0 (source_part28.cpp:565..585): clc.serverAddress = the address the response came from (port included),
            // so the connect packet and everything after it go to the server's real port.
            if (T6RetailWire.Enabled)
            {
                server = from;
                ServerAddress = from;
            }
            SetState(T6ClientConnectState.Challenging);
            connectPacketCount = 0;
            connectTime = now - 99999;
        }
        else if (Is(cmd, "connectResponse"))
        {
            if (State != T6ClientConnectState.Challenging || !fromServer)
            {
                // retail: "Dup connect received.  Ignored." / "connectResponse packet while not connecting.  Ignored." / "connectResponse from a different address.  Ignored."
                Emit("T6 connect: connectResponse IGNORED (state " + State + ", from the server's address " + fromServer + ")" + (char)10);
                return;
            }
            Emit("T6 connect: connectResponse received (state " + State + ")" + (char)10);
            SetupNetchan(from);
            if (T6RetailWire.Enabled)
            {
                // Retail wire (CL_ConnectionlessPacket, recomp CIL_library/source_part28.cpp:686..702): a plain "connectResponse" does NOT connect, it starts the
                // stats upload (CL_SetLocalClientConnectionState(CA_SENDINGSTATS), LiveStats_PreGame, LiveStats_MakeStableStatsBuffer, statPacketSendTime cleared,
                // statPacketsToSend = 0x1ff:ffffffff); only "connectResponseMigration" goes straight to CA_CONNECTED.
                if (!BeginRetailStatsUpload("connectResponse"))
                    return;
                lastPacketTime = now;
                return;
            }
            SetState(T6ClientConnectState.Connected);
            lastPacketTime = now;
        }
        else if (T6RetailWire.Enabled && Is(cmd, "connectResponseMigration"))
        {
            if (State != T6ClientConnectState.Challenging || !fromServer)
                return;
            SetupNetchan(from);
            SetState(T6ClientConnectState.Connected);
            lastPacketTime = now;
        }
        else if (Is(cmd, "requeststats"))
        {
            // retail (source_part28.cpp:~830..847): states below CA_CONNECTING ignore it, CA_SENDINGSTATS already is the state; every other state (CONNECTING included)
            // enters CA_SENDINGSTATS, a loaded level (LOADING..ACTIVE) included: the upload repeats the Demonware-read image only (never a stats write), then CA_CONNECTED and a new gamestate follow.
            if (State < (T6RetailWire.Enabled ? T6ClientConnectState.Connecting : T6ClientConnectState.Challenging) || (T6RetailWire.Enabled ? State == T6ClientConnectState.SendingStats : State >= T6ClientConnectState.SendingStats) || !fromServer)
                return;
            if (T6RetailWire.Enabled)
            {
                // Retail wire: only an image read from Demonware is ever sent. No image = no join (never a zero or local-profile image).
                if (!BeginRetailStatsUpload("requeststats"))
                    return;
                lastPacketTime = now;
                return;
            }
            else
            {
                Stats.Begin(identity.Stats ?? new byte[T6StatsUplinkClient.BufferSize], identity.StatsPacketCount);
                Emit("T6 stats upload: requeststats received, " + identity.StatsPacketCount + " packet(s) to send, image " + (identity.Stats?.Length ?? 0) + " bytes" + (char)10);
            }
            Stats.Burst = Math.Max(1, identity.StatsBurst);
            Stats.IntervalMs = identity.StatsIntervalMs;
            Stats.ResendAfterMs = identity.StatsResendAfterMs;
            Stats.Log = text => Emit(text);
            SetState(T6ClientConnectState.SendingStats);
            lastPacketTime = now;
        }
        else if (Is(cmd, "statresponse"))
        {
            if (State != T6ClientConnectState.SendingStats || !fromServer)
            {
                Emit("T6 connect: statresponse IGNORED (state " + State + ", from the server's address " + fromServer + ")" + (char)10);   // retail: "statresponse packet while not syncing stats.  Ignored."
                return;
            }
            if (!NetchanReady || T6RetailWire.Enabled)   // retail: Netchan_Setup(.., from, g_qport + localClientNum, ..) on EVERY statresponse (source_part28.cpp:~712..730)
                SetupNetchan(from); // the stats upload may finish before connectResponse arrived: the netchan is set up here, as retail's statresponse arm does
            if (!Stats.OnStatResponse(arg.AsSpan()))
                return;
            if (Stats.ResetPacingOnResponse)
                lastUplinkSentTime = -9999;   // the same single clc->lastPacketSentTime the statresponse arm resets (source_part28.cpp:742)
            lastPacketTime = now;
            if (Stats.Done)
            {
                Emit("T6 connect: the server accepted every stats packet (statresponse 0), CA_SENDINGSTATS -> CA_CONNECTED; the gamestate is next" + (char)10);
                SetState(T6ClientConnectState.Connected);
            }
        }
        else if (Is(cmd, "steamAuthReq"))
        {
            // CL_DispatchConnectionlessPacket 004de7b0 (source_part28.cpp:760..764): MSG_ReadInt64 then CL_AuthRequestPacket, with NO state test. The Ferrite wire answers
            // from CA_CONNECTED on; the retail wire answers in any live state (the server's SV_SteamAuthClientRequest may arrive while the connect is still in flight).
            if (State < (T6RetailWire.Enabled ? T6ClientConnectState.Connecting : T6ClientConnectState.Connected) || !fromServer || binary.Length < 8)
                return;
            SendSteamAuth(binary);
        }
        else if (Is(cmd, "disconnect"))
        {
            if (!fromServer || State < T6ClientConnectState.Connecting)
                return;
            if (T6RetailWire.Enabled)
            {
                // CL_DisconnectPacket 004de230 (source_part28.cpp:271..322): while CA_ACTIVE a packet received within the last 3000 ms makes the disconnect a forgery
                // and it is ignored. No reason = ERR_DROP "EXE_SERVER_DISCONNECTED"; a reason goes through CL_DisconnectError 004ddfd0 (cl_main.cpp:850).
                if (State == T6ClientConnectState.Active && now - lastPacketTime < 3000)
                    return;
                string reason = FirstToken(arg);
                Finish(reason.Length == 0 ? "EXE_SERVER_DISCONNECTED" : DisconnectErrorText(reason), fromServer: true);
                return;
            }
            Finish(arg.Length == 0 ? "EXE_DISCONNECTED" : arg.TrimEnd('\n'), fromServer: true);
        }
        else if (T6RetailWire.Enabled && Is(cmd, "loadingnewmap"))
        {
            // source_part28.cpp:848..889: only from the server's base address; the lines after the command are the map (63 characters) and the gametype.
            if (!fromServer || State < T6ClientConnectState.Connected)
                return;
            string[] lines = arg.Split('\n');
            string map = lines.Length > 0 ? Truncate(lines[0], 63) : "";
            string gametype = lines.Length > 1 ? lines[1].TrimEnd('\0') : "";
            Uplink.ForgetUsercmds();
            SetState(T6ClientConnectState.Connected);
            LoadingNewMap?.Invoke(map, gametype);
        }
        else if (T6RetailWire.Enabled && Is(cmd, "fastrestart"))
        {
            // source_part28.cpp:891..907: isServerRestarting is true only while CA_ACTIVE and from the server's address; any other fastrestart clears it.
            IsServerRestarting = State == T6ClientConnectState.Active && fromServer;
        }
        else if (Is(cmd, "error"))
        {
            if (!fromServer)
                return;
            Fail(arg.TrimEnd('\n'));
        }
        else if (Is(cmd, "print"))
        {
            LastServerMessage = arg;
            PrintReceived?.Invoke(arg);
        }
        else
        {
            ++Malformed; // an unknown connectionless command (retail prints "bad connectionless packet")
        }
    }

    // ---------------------------------------------------------------- the reliable connectionless layer ("R" bundles, "RA %i" acknowledges)

    static int LineEnd(ReadOnlySpan<byte> bytes, int start)
    {
        int i = start;
        while (i < bytes.Length && bytes[i] != 0 && bytes[i] != (byte)'\n')
            ++i;
        return i;
    }

    /// <summary>CL_ConnectionlessPacket 004df640 (recomp cl_main.cpp:690..702): the first line is exactly "R".</summary>
    static bool IsReliableBundle(ReadOnlySpan<byte> payload) => LineEnd(payload, 0) == 1 && payload[0] == (byte)'R';

    /// <summary>
    /// CL_ConnectionlessPacket's "R" arm (cl_main.cpp:735..808): after the "R" line come entries of [id byte][net id byte][command line (to a newline or NUL)], each
    /// dispatched as a connectionless command of the same sender; once the data ends, "RA %i" with the id of the last complete entry goes back to the sender
    /// (NET_OutOfBandPrint(NS_MAXCLIENTS, adr, "RA %i"), the ack of the sender's RMsg layer). An id byte without its net id byte ends the bundle (and is still acknowledged);
    /// a bundle with no entry at all is not acknowledged. The entry's binary tail (steamAuthReq's int64) is read from the bundle after its line.
    /// </summary>
    void ReliableBundle(in T6NetAddress from, ReadOnlySpan<byte> payload)
    {
        int pos = Math.Min(LineEnd(payload, 0) + 1, payload.Length);
        int lastId = 0;
        bool any = false;
        while (pos < payload.Length)
        {
            int id = payload[pos++];
            any = true;
            if (pos >= payload.Length)
                break;
            ++pos;   // the net id of the entry (from.localNetID of the dispatch)
            int end = LineEnd(payload, pos);
            ReadOnlySpan<byte> line = payload[pos..end];
            pos = Math.Min(end + 1, payload.Length);
            int tail = Latin1(line).StartsWith("steamAuthReq", StringComparison.OrdinalIgnoreCase) ? Math.Min(8, payload.Length - pos) : 0;
            byte[] entry = new byte[line.Length + 1 + tail];
            line.CopyTo(entry);
            payload.Slice(pos, tail).CopyTo(entry.AsSpan(line.Length + 1));
            pos += tail;
            Connectionless(from, entry);
            lastId = id;
        }
        if (!any)
            return;
        string ack = "RA " + lastId.ToString(CultureInfo.InvariantCulture);
        if (T6RetailWire.AllowOutgoingOob(Encoding.Latin1.GetBytes(ack)))
            T6NetOob.Print(transport, from, ack);
    }

    static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;

    /// <summary>Cmd_Argv(1) of the connectionless line: the first token (a quoted token without its quotes).</summary>
    static string FirstToken(string text)
    {
        text = text.TrimStart(' ', '\t');
        if (text.Length > 0 && text[0] == '"')
        {
            int end = text.IndexOf('"', 1);
            return end < 0 ? text[1..] : text[1..end];
        }
        int stop = text.IndexOfAny([' ', '\t', '\n']);
        return stop < 0 ? text : text[..stop];
    }

    /// <summary>CL_DisconnectError 004ddfd0 (recomp cl_main.cpp:850..921): EXE_MATCHENDED / EXE_SERVERQUIT / hostquit end the connection cleanly (ERR_DISCONNECT
    /// "EXE_DISCONNECTED"); EXE_PLAYERKICKED_BAN is shown as EXE_PLAYERKICKED (and bans the session id, the party layer's); every other reason is the text of
    /// ERR_SERVERDISCONNECT's EXE_SERVERDISCONNECTREASON (the owner translates it).</summary>
    internal static string DisconnectErrorText(string reason)
    {
        if (Is(reason, "EXE_MATCHENDED") || Is(reason, "EXE_SERVERQUIT") || Is(reason, "hostquit"))
            return "EXE_DISCONNECTED";
        return Is(reason, "EXE_PLAYERKICKED_BAN") ? "EXE_PLAYERKICKED" : reason;
    }

    /// <summary>Retail wire: enter CA_SENDINGSTATS with the stats rebuilt by LiveStats_CompressStats from the in-memory stats (seeded by the Demonware read).
    /// The retail arms set statPacketSendTime = 0, statPacketsToSend = 0x1ff:ffffffff, lastPacketSentTime = -9999. False (and the connection is dropped) when there
    /// is no Demonware image or it cannot be used.</summary>
    bool BeginRetailStatsUpload(string trigger)
    {
        if (identity.RetailStats is not { } retailImage)
        {
            Emit("T6 stats upload: ABORT, the retail server asked for stats (" + trigger + ") but no Demonware stats image was read; nothing is sent, disconnecting" + (char)10);
            Disconnect(now, "EXE_ERR_NO_STATS_IMAGE");
            return false;
        }
        if (!T6LiveStats.TryBuildUpload(retailImage, out byte[] compressed, out int length, out int packets, out string error))
        {
            Emit("T6 stats upload: ABORT, " + error + "; nothing is sent, disconnecting" + (char)10);
            Disconnect(now, "EXE_ERR_NO_STATS_IMAGE");
            return false;
        }
        Stats.BeginCompressed(compressed, length);
        // Retail pacing: one packet per 100 ms pass, the oldest unacknowledged first, no resend delay, a pass right after each statresponse.
        Stats.Burst = 1;
        Stats.IntervalMs = T6StatsUplinkClient.ResendIntervalMs;
        Stats.ResendAfterMs = 0;
        Stats.ResetPacingOnResponse = true;
        Stats.Log = text => Emit(text);
        Emit("T6 stats upload: " + trigger + ", LiveStats_CompressStats " + length + " bytes = " + packets + " packet(s) of 0x4c8" + (char)10);
        SetState(T6ClientConnectState.SendingStats);
        return true;
    }

    void SetupNetchan(in T6NetAddress from)
    {
        outBuffer ??= new byte[T6Netchan.MaxTransmit];
        inBuffer ??= new byte[T6Netchan.MaxTransmit];
        Netchan.Setup(T6NetSrc.Client1, transport, from, QPort, outBuffer, inBuffer);
        NetchanReady = true;
        Emit("T6 connect: Netchan_Setup (NS_CLIENT1, qport " + QPort + ", fragment " + Netchan.FragmentBytes + " bytes, remote kind " + from.Kind + ")" + (char)10);
    }

    byte[]? pendingSteamAuth_;

    void RetryPendingSteamAuth()
    {
        if (pendingSteamAuth_ is { } server && State >= T6ClientConnectState.Connected)
        {
            pendingSteamAuth_ = null;
            SendSteamAuth(server);
        }
    }

    /// <summary>CL_AuthRequestPacket 004de670: "steamAuth\0" + id64 + short length + the ticket.</summary>
    void SendSteamAuth(ReadOnlySpan<byte> serverIdBytes)
    {
        byte[] ticket = identity.AuthTicket ?? [];
        ulong claimed = identity.SteamId != 0 ? identity.SteamId : identity.Xuid;
        if (T6RetailWire.Enabled)
        {
            // CL_AuthRequestPacket 004de670: the blob comes from LiveSteam_Client_ConnectToSteamServer(serverSteamID, ...) for the server id read with MSG_ReadInt64
            // (little endian on PC); the packet carries the user's own steam id (LiveSteam_GetUserSteamIDAsXUID, never the xuid substitute), a 16 bit length and the blob.
            ulong serverSteamId = BinaryPrimitives.ReadUInt64LittleEndian(serverIdBytes);
            ticket = identity.SteamConnectBlob?.Invoke(serverSteamId) ?? [];
            if (ticket.Length == 0 && identity.SteamConnectBlobPending?.Invoke(serverSteamId) == true)
            {
                pendingSteamAuth_ = serverIdBytes[..8].ToArray();   // the platform is still making the blob: answer when it is ready
                return;
            }
            pendingSteamAuth_ = null;
            claimed = identity.SteamId;
            if (ticket.Length == 0 || claimed == 0)
            {
                Emit("T6 steamAuth: ABORT, no Steam connect blob / steam id for server " + serverSteamId + "; disconnecting" + (char)10);
                Disconnect(now, "EXE_ERR_NO_AUTH_TICKET");
                return;
            }
        }
        if (ticket.Length > 2048)
            ticket = ticket[..2048];
        Span<byte> b = oob;
        "steamAuth"u8.CopyTo(b);
        int at = 9;
        b[at++] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(b[at..], claimed);
        at += 8;
        BinaryPrimitives.WriteUInt16LittleEndian(b[at..], (ushort)ticket.Length);
        at += 2;
        byte[] packet = new byte[at + ticket.Length];
        b[..at].CopyTo(packet);
        ticket.CopyTo(packet, at);
        if (!SendOobData(packet))
            return;
        ++SteamAuthSent;
    }

    // ---------------------------------------------------------------- CL_CheckForResend

    /// <summary>The connect packet text: <c>connect "&lt;info&gt;"</c> (CL_CheckForResend's CA_CHALLENGING arm).</summary>
    public string BuildConnectText()
    {
        if (T6RetailWire.Enabled)
            return TryBuildRetailConnectText(out string retailText, out _) ? retailText : "";
        string info = identity.UserInfo.Replace("\"", "");
        info = T6InfoString.Set(info, "protocol", (identity.Protocol ?? T6NetProtocol.Version).ToString(CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "netfieldchk", (identity.NetFieldChecksum ?? T6NetProtocol.NetFieldChecksum).ToString(CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "sessionmode", identity.OnlineSession ? "1" : "0");
        info = T6InfoString.Set(info, "challenge", Challenge.ToString(CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "invited", identity.Invited ? "1" : "0");
        info = T6InfoString.Set(info, "xuid", identity.Xuid == 0 ? "" : identity.Xuid.ToString("x", CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "steamid", identity.SteamId == 0 ? "" : identity.SteamId.ToString(CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "qport", QPort.ToString(CultureInfo.InvariantCulture));
        info = T6InfoString.Set(info, "migrating", "0");
        return "connect \"" + info + "\"";
    }

    /// <summary>The retail wire's connect packet (T6RetailConnectInfo.BuildConnectText). False with the reason when netfieldchk cannot be computed (never in practice now: G3's T6RetailChecksums computes it; kept for a missing
    /// value and no explicit T6ConnectIdentity.NetFieldChecksum was given): the join is dropped, a number is never invented.</summary>
    public bool TryBuildRetailConnectText(out string text, out string error)
    {
        // Always computed on the retail wire (owner rule: a captured or hand-supplied checksum is never sent). An explicit identity value
        // is accepted only when it equals the computed one; anything else drops the join.
        if (!T6RetailNetFieldChecksum.TryGet(out int checksum))
        {
            text = "";
            error = "msg_NetFieldChecksum: Party_CRCPartyFields is not installed (T6RetailNetFieldChecksum.PartyCrc)";
            return false;
        }
        if (identity.NetFieldChecksum is { } given && given != checksum)
        {
            text = "";
            error = "netfieldchk: a supplied value (" + given + ") differs from the computed one (" + checksum + "); the retail wire only sends the computed value";
            return false;
        }
        text = T6RetailConnectInfo.BuildConnectText(identity.UserInfo, identity.Protocol ?? T6NetProtocol.Version, checksum, identity.OnlineSession, Challenge,
            identity.Invited, identity.Xuid, identity.SteamId, QPort, identity.Migrating);
        error = "";
        return true;
    }

    /// <summary>NOT RETAIL, diagnostics: the key=value pairs of the connect text in wire order; the identity values (xuid, steamid, teamid, name) are shown by length only.</summary>
    static string DescribeInfoKeys(string connectText)
    {
        int open = connectText.IndexOf('"'), close = connectText.LastIndexOf('"');
        if (open < 0 || close <= open)
            return "?";
        string[] t = connectText[(open + 1)..close].Split('\\');
        var sb = new StringBuilder();
        for (int i = 1; i + 1 < t.Length; i += 2)
        {
            bool hide = t[i] is "xuid" or "steamid" or "teamid" or "name";
            if (sb.Length != 0)
                sb.Append(' ');
            sb.Append(t[i]).Append('=').Append(hide ? "<" + t[i + 1].Length + " chars>" : t[i + 1]);
        }
        return sb.ToString();
    }

    // The client's connectionless sends. Under the retail gate only the allowlisted commands leave (T6RetailWire.AllowOutgoingOob); off it these are T6NetOob.Print / Data unchanged.
    bool SendOobText(string text)
    {
        if (T6RetailWire.Enabled && !T6RetailWire.AllowOutgoingOob(Encoding.Latin1.GetBytes(text)))
            return false;
        return T6NetOob.Print(transport, server, text);
    }

    bool SendOobData(ReadOnlySpan<byte> data)
    {
        if (T6RetailWire.Enabled && !T6RetailWire.AllowOutgoingOob(data))
            return false;
        return T6NetOob.Data(transport, server, data);
    }

    void CheckForResend()
    {
        switch (State)
        {
            case T6ClientConnectState.Connecting:
            case T6ClientConnectState.Challenging:
                if (now - connectTime < ResendIntervalMs)
                    return;
                ++connectPacketCount;
                connectTime = now;
                if (State == T6ClientConnectState.Connecting)
                {
                    // retail: connectPacketCount / connectTime advance first, the packet only leaves once the connection task of the address completed
                    bool taskComplete = !T6RetailWire.Enabled || identity.ConnectionTaskComplete is not { } ready || ready();
                    if (taskComplete)
                    {
                        bool sentOk = SendOobText("getchallenge");
                        Emit("T6 connect: getchallenge " + (sentOk ? "sent" : "NOT sent (transport refused it)") + ", attempt " + connectPacketCount + ", 16 bytes, next resend in " + ResendIntervalMs + " ms" + (char)10);
                    }
                    else
                    {
                        // NOT RETAIL: retail's connection to the host is long up when CL_Connect starts (the party made it); here the first poll of ConnectionTaskComplete starts it, so a
                        // held-back pass is retried after HeldRetryMs instead of 3000 ms. The attempt counter (cl_connectionAttempts) still advances once per 3000 ms window.
                        bool newWindow = now - heldCountTime >= ResendIntervalMs;
                        if (newWindow)
                            heldCountTime = now;
                        else
                            --connectPacketCount;
                        connectTime = now - (ResendIntervalMs - HeldRetryMs);
                        if (newWindow)
                            Emit("T6 connect: getchallenge held back, attempt " + connectPacketCount + ": the platform connection to the server is not up yet (dwGetConnectionTaskStatus), polled again every " + HeldRetryMs + " ms" + (char)10);
                    }
                }
                else if (T6RetailWire.Enabled)
                {
                    if (!TryBuildRetailConnectText(out string connectText, out string why))
                    {
                        Emit("T6 connect: ABORT, " + why + (char)10);
                        Disconnect(now, "EXE_ERR_NO_NETFIELD_CHECKSUM");
                        return;
                    }
                    // retail: a failed NET_OutOfBandData (and no error pending) is Com_Error(ERR_DROP, "EXE_DISCONNECTED")
                    bool connectSent = SendOobText(connectText);
                    Emit("T6 connect: connect " + (connectSent ? "sent" : "NOT sent") + ", attempt " + connectPacketCount + ", " + (4 + connectText.Length) + " bytes, challenge " + Challenge + ", keys " + DescribeInfoKeys(connectText) + (char)10);
                    if (!connectSent)
                        Fail("EXE_DISCONNECTED");
                }
                else
                    SendOobText(BuildConnectText());
                break;
            case T6ClientConnectState.SendingStats:
            {
                if (now - lastStatsTrace_ >= 1000)
                {
                    lastStatsTrace_ = now;
                    Emit("T6 stats upload: SendingStats pass: active " + Stats.Active + ", to send 0x" + Stats.ToSend.ToString("x") + ", burst " + Stats.Burst + ", interval " + Stats.IntervalMs + " ms, " + Stats.PacketsSent + " packets sent so far, transport " + (transport is null ? "none" : "set") + (char)10);
                }
                int stampBefore = Stats.LastPacketSentTime;
                for (int k = 0; k < Stats.Burst; ++k)
                {
                    int n = Stats.BuildPacket(now, QPort, oob, continuation: k > 0);
                    if (n <= 0)
                        break;
                    if (!SendOobData(oob.AsSpan(0, n)) && T6RetailWire.Enabled)
                    {
                        Fail("EXE_DISCONNECTED");   // retail: NET_OutOfBandData failed -> Com_Error(ERR_DROP, "EXE_DISCONNECTED")
                        break;
                    }
                }
                // Retail has ONE clc->lastPacketSentTime: the stats pass stamps it (cl_main.cpp:325), so CL_ReadyToSendPacket (999 ms rule) sends no sequenced
                // message while stats are going out. A sequenced message mid-upload makes a dedicated server resend the gamestate before it has every
                // stats packet and drop the client with EXE_NEEDSTATS (SV_SendClientGameState, server sv_client_mp.cpp:2033; seen live 2026-12-04).
                if (Stats.LastPacketSentTime != stampBefore)
                    lastUplinkSentTime = Stats.LastPacketSentTime;
                break;
            }
        }
    }

    // ---------------------------------------------------------------- CL_CheckTimeout 007eba60

    bool Past(int since, float seconds) => (double)(float)(now - since) > (double)seconds * 1000.0;

    void CountTimeout()
    {
        if (++timeoutCount > 5)
            Fail("EXE_ERR_SERVER_TIMEOUT");
    }

    void CheckTimeout()
    {
        if (State < T6ClientConnectState.Connecting)
        {
            timeoutCount = 0;
            return;
        }
        bool active = State > T6ClientConnectState.Primed;
        if (active && lastPacketTime > 0 && Past(lastPacketTime, TimeoutSeconds))
        {
            CountTimeout();
            return;
        }
        if (State > T6ClientConnectState.Connecting)
        {
            if (!active && lastPacketTime > 0 && Past(lastPacketTime, ConnectTimeoutSeconds))
            {
                CountTimeout();
                return;
            }
        }
        else if (lastPacketTime == 0 && connectPacketCount > ConnectionAttempts)
        {
            CountTimeout();
            return;
        }
        timeoutCount = 0;
    }

    // ---------------------------------------------------------------- uplink, disconnect

    /// <summary>CL_WritePacket + Netchan_Transmit: one uplink message (commands, usercmds). False before the netchan exists or when the message overflowed.</summary>
    public bool SendUplink(int nowMs)
    {
        if (!NetchanReady || State < T6ClientConnectState.Connected)
            return false;
        int len = Uplink.WritePacket(Netchan.OutgoingSequence, nowMs, wire);
        if (len >= 0)
            lastUplinkSentTime = nowMs;   // CL_WritePacket: clc.lastPacketSentTime = cls.realtime
        return len >= 0 && Netchan.Transmit(wire.AsSpan(0, len), false);
    }

    /// <summary>
    /// CL_ReadyToSendPacket 004ccd20 (recomp CIL_library/source_part28.cpp:2805..2832) for a non-loopback server, as CL_SendCmd 00414c90 (cl_frame_client.cpp:983) asks: a
    /// packet goes out in CA_PRIMED / CA_ACTIVE, and in the states before them (CONNECTED, SENDINGSTATS, LOADING) only when more than 999 ms passed since the last one;
    /// always at least 33 ms after the previous packet. The retail frame calls it every frame in CA_CONNECTED..CA_PRIMED (CL_Frame 006dbb20), the cgame in CA_ACTIVE.
    /// </summary>
    public bool ReadyToSendPacket(int nowMs)
    {
        if (!NetchanReady || State < T6ClientConnectState.Connected)
            return false;
        int since = nowMs - lastUplinkSentTime;
        if (State != T6ClientConnectState.Primed && State != T6ClientConnectState.Active && since <= 999)
            return false;
        return since > 0x20;
    }

    /// <summary>CL_Disconnect: once connected the reliable command "disconnect" goes out in three uplink packets (cl_main_mp), then the state is reset.</summary>
    public void Disconnect(int nowMs, string reason = "EXE_DISCONNECTED")
    {
        if (State == T6ClientConnectState.Disconnected)
            return;
        if (State > T6ClientConnectState.Connected && NetchanReady && Uplink.AddReliableCommand("disconnect"))
        {
            SendUplink(nowMs);
            SendUplink(nowMs);
            SendUplink(nowMs);
        }
        Finish(reason, fromServer: false);
    }

    void Finish(string reason, bool fromServer)
    {
        _ = fromServer;
        LastDisconnectReason = reason;
        SetState(T6ClientConnectState.Disconnected);
        NetchanReady = false;
        Disconnected?.Invoke(reason);
    }

    void Fail(string text)
    {
        LastError = text;
        SetState(T6ClientConnectState.Disconnected);
        NetchanReady = false;
        Failed?.Invoke(text);
    }

    /// <summary>The datagram addresses are the same peer (the base address, not the port: retail NET_CompareBaseAdr).</summary>
    public static bool SameBase(in T6NetAddress a, in T6NetAddress b)
    {
        if (a.Equals(b))
            return true;
        if (a.Kind != b.Kind)
            return false;
        if (a.Kind == T6NetAddressKind.Udp)
            return a.ToIPEndPoint().Address.Equals(b.ToIPEndPoint().Address);
        return false;
    }
}
