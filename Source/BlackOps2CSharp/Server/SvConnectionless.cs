using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;

namespace T6.Game;

// ============================================================================
// The connectionless handshake and the connection lifetime, server half (the client half is Net/T6NetConnect.cs; read its header for the wire
// and for the Steam authentication decision).
//
// Retail functions [recomp] (labels of the recomp's banners; recovered sources Game/Server/src/ServerCore/sv_client_mp.cpp, sv_main_mp.cpp,
// sv_client.cpp, Engine/src/CIL_library/source_part115/127.cpp; the t6mp addresses of the port's other files are not repeated here):
//   SV_ConnectionlessPacket 00692890  the dispatch: getchallenge, connect, stats, steamAuth (rcon, getstatus, getinfo, disconnect are not handled here)
//   SV_GetChallenge 00687310 (sv_client_mp)  the 1024 entry challenge table: the entry of the address that is not connected yet, else the oldest
//   SV_DirectConnect 00687ae0         the checks in retail order, the slot search, Netchan_Setup, ClientConnect, connectResponse
//   SV_FreeClient 00687680 / SV_DropClient 00688d00 / SV_SendDisconnect 00688d10   (the game halves are in Server/SvClient.cs)
//   SV_CheckTimeouts 00693340 (sv_main_mp)     sv_timeout / sv_connectTimeout / sv_zombietime, six consecutive misses, EXE_TIMEDOUT
//   SV_PacketEvent 00692c20           connected packets: the client by address and qport, Netchan_Process, the uplink; an unknown sender gets "disconnect"
//   SV_AuthClient 00686a00 -> LiveSteam_Server_ClientSteamAuthentication 007e9380, SV_SteamAuthClientRequest 007e7f70 (the auth request)
//   SV_ReceiveStats [recomp] 00708550 (Server/SvClientMessage.cs T6SvStats)
//   SV_SanitizeName 006896b0 (Net/T6NetConnect.cs T6InfoString)
// The refusal texts are retail's: "error\nEXE_SERVER_IS_DIFFERENT_VER\u0015<version>\n" (protocol, netfieldchk and sessionmode), EXE_BAD_CHALLENGE,
// GAME_INVALIDPASSWORD, EXE_ERR_HIGH_PING_ONLY / EXE_ERR_LOW_PING_ONLY (retail's own, swapped, wording), EXE_ERR_QPORT, EXE_SERVERISFULL, then
// the game's own refusal text from ClientConnect.
//
// The A6 integration surface (what the snapshot transport hookup needs):
//   * <see cref="T6NetServerEndpoint"/> owns the IT6Datagram. <see cref="T6NetServerEndpoint.Frame"/> receives, runs the timeouts, the stats / auth requests and the
//     fragment pump. <see cref="T6NetServerEndpoint.Clients"/>[slot] is the <see cref="T6RemoteClient"/>: Netchan (server -> client channel, qport
//     matched), Uplink (the T6SvClientUplinkState the executor fills: State, acks, LastPacketTime, Stats), Address, QPort, Xuid, SteamId, Auth state.
//   * Outgoing: <see cref="T6NetServerEndpoint.SendMessage"/> (the SV_SendMessageToClient Huffman step + Netchan_Transmit) or rc.Netchan directly.
//   * The host (<see cref="IT6SvConnectionHost"/>) is the game: DirectConnect = T6ServerGame.SV_DirectConnect, DropClient = T6ServerGame.SV_DropClient(slot,
//     reason, false); the uplink members (ClientThink, ClientEnterWorld ...) are the existing <see cref="IT6SvClientMessageHost"/> ones. The state
//     CS_PRIMED (4) is set by the gamestate send (SV_SendClientGameState) on rc.Uplink.State; CS_ACTIVE (5) by ClientEnterWorld.
//   * Disconnect: the client's reliable "disconnect" command is handled here (SV_Disconnect_f 006899c0); everything else goes to the host's
//     ExecuteClientCommand.
//
// NOT RETAIL (each is visible in the API or counted):
//  * Retail's slot search for a reconnecting client runs through the Live session (Session_FindRegisteredUser / Party_FindMember) and svs.xuids; with no
//    Demonware session in this port the equivalent is the connected client with the same xuid (a registered user), taken over when its address is the same
//    (a different address of an in-use slot is refused with EXE_ERR_QPORT). The same-address-and-qport branch (PC) is retail's.
//  * Challenges expire after <see cref="T6SvNetConfig.ChallengeTimeoutMs"/> unless the client is connected (retail only recycles the oldest entry); the challenge
//    of an in-process (NA_LOOPBACK) client is checked when <see cref="T6SvNetConfig.ChallengeForInProcess"/> (retail skips loopback and bots).
//  * The "statresponse 0" answer to a stats packet after the upload completed (retail rejects it silently and a lost final response would leave the client
//    sending stats forever), and the "requeststats" sender (see the client file).
//  * The zombie's lastPacketTime is the drop time (retail leaves it at the last packet).
//  * An active client's disconnect also goes out as the connectionless "disconnect" (retail: the reliable server command only, which A6's transport carries).
//  * A reconnect is refused with sv_reconnectlimit silently, as retail does; getstatus / getinfo / rcon / the migration packets / party and lobby packets
//    (PartyHost_CanHandlePacket) / reserved slots / splitscreen are not handled (the connectionless fuzz counts them as Unknown).
//  * Uncertain readings: sv_timeout's retail default (0x3c on PC: read from the image's register call) and the exact "error" text of a version mismatch
//    (retail formats a version string from a data address that is not recovered: <see cref="T6SvNetConfig.VersionText"/>).
// ============================================================================

/// <summary>The server's connection dvars (sv_timeout, sv_connectTimeout, sv_zombietime, sv_reconnectlimit, sv_minPing, sv_maxPing, g_password, com_maxclients).</summary>
internal sealed class T6SvNetConfig
{
    public int MaxClients = 18;
    /// <summary>The first slot a remote client may take (1 on a listen server whose slot 0 is the local client).</summary>
    public int FirstRemoteSlot;
    public int TimeoutSeconds = 60, ConnectTimeoutSeconds = 90, ZombieSeconds = 4, ReconnectLimitSeconds = 3;
    public int MinPing, MaxPing;
    public string Password = "";
    /// <summary>sSessionModeState bit 4: the server runs an online session (the connect's "sessionmode" must agree).</summary>
    public bool OnlineSession = true;
    public string VersionText = "T6";
    public int ChallengeTimeoutMs = 120_000;
    public bool ChallengeForInProcess = true;
    /// <summary>Send "requeststats" and wait for the stats upload (the retail CA_SENDINGSTATS flow).</summary>
    public bool RequestStats = true;
    public int RequestStatsIntervalMs = 1000;
    /// <summary>The platform ticket check; null = no authentication (retail with no Steam game server).</summary>
    public IT6JoinAuthenticator? Authenticator;
    /// <summary>NOT RETAIL: a connect over a platform address (<see cref="T6NetAddressKind.Platform"/>) is refused (PLATFORM_STEAM_CONNECT_FAIL) unless the transport authenticated the peer
    /// (<see cref="IT6DatagramIdentity"/>); an authenticated peer whose connect string claims another xuid / steamid is always refused. false: unauthenticated peers connect (dev only).</summary>
    public bool RequireVerifiedPlatformIdentity = true;
    /// <summary>NOT RETAIL: a peer the transport authenticated skips the "steamAuthReq" / "steamAuth" ticket step (the Authenticator is not asked): rc.Auth is Authorized at the connect.</summary>
    public bool SkipAuthWhenVerifiedByTransport = true;
    public int AuthRetryMs = 1000, AuthPendingTimeoutMs = 15_000;
    /// <summary>Seeds the challenge generator (tests); null = a cryptographic seed.</summary>
    public int? ChallengeSeed;
}

internal enum T6JoinAuthStatus { Pending, Accepted, Rejected }

/// <summary>The platform half of "steamAuth": begin the ticket check, poll its result. The engine's OnlineServices.Auth implements it (task G4).</summary>
internal interface IT6JoinAuthenticator
{
    /// <summary>Start checking <paramref name="ticket"/> for the id the client claims. Returns a handle (0 or more) or -1 when it cannot start (the client is asked again).</summary>
    int Begin(ReadOnlySpan<byte> ticket, ulong claimedId, in T6NetAddress from);

    /// <summary>The result of a started check; <paramref name="reason"/> is the drop reason when rejected (null = PLATFORM_STEAM_CONNECT_FAIL).</summary>
    T6JoinAuthStatus Poll(int handle, out string? reason);

    /// <summary>The client left (or the check timed out): release the handle (ISteamGameServer::EndAuthSession).</summary>
    void End(int handle);
}

/// <summary>A scripted authenticator: the verdict of <c>decide(claimedId, ticket)</c> arrives <c>delayMs</c> after Begin (never when <c>neverCompletes</c>).</summary>
internal sealed class T6ScriptedJoinAuthenticator : IT6JoinAuthenticator
{
    readonly Func<int> clock;
    readonly int delayMs;
    readonly Func<ulong, byte[], bool> decide;
    readonly bool never;
    readonly Dictionary<int, (int Due, bool Ok)> open = new();
    int next;
    public int Begins, Ends, Polls;
    public ulong LastId;
    public byte[] LastTicket = [];
    /// <summary>The next <see cref="Begin"/> returns -1 this many times (the platform is busy).</summary>
    public int FailBegins;

    public T6ScriptedJoinAuthenticator(Func<int> clock, Func<ulong, byte[], bool> decide, int delayMs = 0, bool neverCompletes = false)
    {
        this.clock = clock;
        this.decide = decide;
        this.delayMs = delayMs;
        never = neverCompletes;
    }

    public int Open => open.Count;

    public int Begin(ReadOnlySpan<byte> ticket, ulong claimedId, in T6NetAddress from)
    {
        if (FailBegins > 0)
        {
            --FailBegins;
            return -1;
        }
        ++Begins;
        LastId = claimedId;
        LastTicket = ticket.ToArray();
        int h = next++;
        open[h] = (clock() + delayMs, decide(claimedId, LastTicket));
        return h;
    }

    public T6JoinAuthStatus Poll(int handle, out string? reason)
    {
        ++Polls;
        reason = null;
        if (never || !open.TryGetValue(handle, out var e) || clock() < e.Due)
            return T6JoinAuthStatus.Pending;
        if (!e.Ok)
            reason = "PLATFORM_STEAM_CONNECT_FAIL";
        return e.Ok ? T6JoinAuthStatus.Accepted : T6JoinAuthStatus.Rejected;
    }

    public void End(int handle)
    {
        if (open.Remove(handle))
            ++Ends;
        else if (never)
            ++Ends;
    }
}

/// <summary>What the endpoint needs from the game: the uplink members plus the connection ones.</summary>
internal interface IT6SvConnectionHost : IT6SvClientMessageHost
{
    /// <summary>SV_DirectConnect's game statements (T6ServerGame.SV_DirectConnect): the slot is (re)initialised, ClientConnect runs. Returns the refusal text
    /// (sent as "error\n" + text) or null. A slot still in use is released first (SV_FreeClient).</summary>
    string? DirectConnect(int slot, string userinfo, bool localAddress);

    /// <summary>The game's SV_DropClient(slot, reason, tellThem = false): SV_FreeClient and the client_t state; the messages are the endpoint's.</summary>
    void DropClient(int slot, string reason);

    /// <summary>The stats upload completed (the assembled 0xc400 byte image and the packet count): LiveStats_DecompressStats and the loadout reads are the host's.</summary>
    void StatsReceived(int slot, byte[] stats, int packetCount);

    /// <summary>SV_SendDisconnect for an active client: the reliable server command with the reason (the snapshot transport carries it).</summary>
    void SendDisconnectCommand(int slot, string reason);

    /// <summary>The client passed the platform check.</summary>
    void ClientAuthorized(int slot);

    /// <summary>A zombie slot became CS_FREE (sv_zombietime passed): the game releases its client_t slot too.</summary>
    void ZombieFreed(int slot);

    /// <summary>A bot (bIsTestClient): it has no network peer, the timeouts skip it.</summary>
    bool IsTestClient(int slot);
}

/// <summary>Defaults for the members of the host that a network-only user does not care about.</summary>
internal abstract class T6NetHostBase : IT6SvConnectionHost
{
    public abstract int ServerTimeMs { get; }
    public virtual int ServerId => 0x35;
    public virtual int ChecksumFeed => 0;
    public virtual int FloodProtect => 0;
    public virtual int LastParsedWeaponIndex => 0xff;
    public virtual bool IsLoopback(int slot) => false;
    public virtual string? ServerReliableCommand(int slot, int sequence) => null;
    public virtual int LastUsercmdServerTime(int slot) => 0;
    public virtual void GetDefaultUsercmd(int slot, Span<byte> cmd) => cmd[..T6UsercmdWire.Size].Clear();
    public virtual bool PlayerHasWeapon(int slot, uint weaponData) => true;
    public virtual uint PlayerWeapon(int slot) => 0;
    public virtual uint PlayerOffHandWeapon(int slot) => 0;
    public virtual void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer) { }
    public virtual void ClientThink(int slot, T6UserCmd cmd) { }
    public virtual void ClientEnterWorld(int slot, T6UserCmd firstCmd) { }
    public virtual void ResendGameState(int slot) { }
    public virtual void MessageAcknowledged(int slot, int messageAcknowledge) { }
    public abstract string? DirectConnect(int slot, string userinfo, bool localAddress);
    public abstract void DropClient(int slot, string reason);
    public virtual void StatsReceived(int slot, byte[] stats, int packetCount) { }
    public virtual void SendDisconnectCommand(int slot, string reason) { }
    public virtual void ClientAuthorized(int slot) { }
    public virtual bool IsTestClient(int slot) => false;
    public virtual void ZombieFreed(int slot) { }
}

internal enum T6RemoteAuthState { None, Requested, Pending, Authorized }

/// <summary>The network half of client_t: its netchan, uplink state, stats state and platform identity.</summary>
internal sealed class T6RemoteClient
{
    public int Slot { get; }
    public T6RemoteClient(int slot) => Slot = slot;

    /// <summary>Server -> client netchan (Netchan_Setup with NS_SERVER and the connect's qport).</summary>
    public readonly T6Netchan Netchan = new();
    /// <summary>client_t members the uplink executor reads and writes (header.state, acks, LastPacketTime, Stats). Replaced by each connect (memset).</summary>
    public T6SvClientUplinkState Uplink { get; private set; } = new() { State = 0 };
    public T6NetAddress Address;
    public int QPort, Challenge, Guid, LastConnectTime, TimeoutCount, LastStatsRequest;
    public ulong Xuid, SteamId;
    /// <summary>NOT RETAIL: the datagram transport authenticated this peer and its id equals the connect string's xuid / steamid (platform connections).</summary>
    public bool VerifiedByTransport;
    public string UserInfo = "";
    public bool StatsComplete;
    public T6RemoteAuthState Auth;
    public int AuthHandle = -1, AuthFailCount, AuthLastRequest, AuthPendingSince;
    public string? DropReason;
    public byte[]? OutgoingBuffer, IncomingBuffer;

    /// <summary>clientConnectState_t of the port's CS_ constants: 0 free, 1 zombie, 3 connected, 4 primed, 5 active.</summary>
    public int State
    {
        get => Uplink.State;
        set => Uplink.State = value;
    }

    public bool InUse => Uplink.State != 0;

    /// <summary>memset(client, 0, ...) of SV_DirectConnect (the netchan buffers and the address are kept: retail keeps netchan memory in client_t).</summary>
    public void Reset()
    {
        Uplink = new T6SvClientUplinkState { State = 0 };
        Challenge = Guid = TimeoutCount = 0;
        Xuid = SteamId = 0;
        VerifiedByTransport = false;
        UserInfo = "";
        StatsComplete = false;
        Auth = T6RemoteAuthState.None;
        AuthHandle = -1;
        AuthFailCount = 0;
        AuthLastRequest = -1_000_000;
        DropReason = null;
    }
}

/// <summary>The server's datagram endpoint: connectionless dispatch, per-client netchan and uplink execution, timeouts and drops.</summary>
internal sealed class T6NetServerEndpoint
{
    public const int ChallengeCount = 0x400;

    struct Challenge
    {
        public T6NetAddress Adr;
        public int Value, Time, FirstTime, PingTime, FirstPing, Guid;
        public bool Connected;
    }

    readonly IT6Datagram transport;
    readonly IT6SvConnectionHost host;
    readonly T6SvNetConfig cfg;
    readonly T6SvClientMessage executor;
    readonly Challenge[] challenges = new Challenge[ChallengeCount];
    readonly Random rng;
    readonly byte[] rx = new byte[0x10000 + 64];
    readonly T6NetMessage rxMsg = new(0x10000 + 64);
    readonly byte[] sendBuffer = new byte[0x10000 + 16];
    public readonly T6RemoteClient[] Clients;

    // ---- statistics (diagnostics, never state)
    /// <summary>NOT RETAIL, diagnostics: the stats upload's progress lines (null: silent).</summary>
    public Action<string>? Log;
    public long Datagrams, Connectionless, Sequenced, Refused, Accepted, Unknown, Dropped, ChallengesIssued, StatsPackets;
    /// <summary>Platform connects refused because the transport did not authenticate the peer or the connect string claimed another id; joins that skipped the ticket step.</summary>
    public long IdentityRefused, AuthSkipped;
    public int InternalFaults;
    public string? LastFault;
    /// <summary>The last refusal text sent, per reason (tests read it).</summary>
    public string? LastRefusal;
    /// <summary>A client was dropped: slot, reason.</summary>
    public event Action<int, string>? ClientDropped;
    /// <summary>A client was accepted (connectResponse sent): slot.</summary>
    public event Action<int>? ClientConnected;

    public T6NetServerEndpoint(IT6Datagram transport, IT6SvConnectionHost host, T6SvNetConfig? config = null)
    {
        this.transport = transport;
        this.host = host;
        cfg = config ?? new T6SvNetConfig();
        rng = cfg.ChallengeSeed is int seed ? new Random(seed) : new Random(System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue));
        executor = new T6SvClientMessage(new HostAdapter(this, host));
        Clients = new T6RemoteClient[cfg.MaxClients];
        for (int i = 0; i < Clients.Length; ++i)
        {
            Clients[i] = new T6RemoteClient(i);
            Clients[i].Reset();
        }
    }

    public T6SvNetConfig Config => cfg;
    public T6SvClientMessage Executor => executor;

    /// <summary>Clients above CS_ZOMBIE (connected, primed, active).</summary>
    public int ConnectedCount
    {
        get
        {
            int n = 0;
            foreach (T6RemoteClient c in Clients)
                if (c.State > 1)
                    ++n;
            return n;
        }
    }

    // ---------------------------------------------------------------- the frame

    /// <summary>One server pass: receive every pending datagram, then SV_CheckTimeouts, the stats / auth requests and the fragment pump.</summary>
    public void Frame()
    {
        ReceiveAll();
        RunClients(host.ServerTimeMs);
    }

    void ReceiveAll()
    {
        int guard = 0;
        while (guard++ < 65536 && transport.TryReceive(rx, out int length, out T6NetAddress from))
            ProcessDatagram(from, rx.AsSpan(0, length));
    }

    /// <summary>SV_PacketEvent for one datagram. Never throws.</summary>
    public void ProcessDatagram(in T6NetAddress from, ReadOnlySpan<byte> data)
    {
        ++Datagrams;
        try
        {
            if (T6NetOob.TryGetPayload(data, out ReadOnlySpan<byte> payload))
            {
                ++Connectionless;
                ConnectionlessPacket(from, payload);
            }
            else
            {
                ++Sequenced;
                SequencedPacket(from, data);
            }
        }
        catch (Exception e)
        {
            ++InternalFaults;
            LastFault = e.ToString();
        }
    }

    // ---------------------------------------------------------------- SV_ConnectionlessPacket

    static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void ConnectionlessPacket(in T6NetAddress from, ReadOnlySpan<byte> payload)
    {
        int nul = payload.IndexOf((byte)0);
        ReadOnlySpan<byte> head = nul < 0 ? payload : payload[..nul];
        ReadOnlySpan<byte> binary = nul < 0 ? default : payload[(nul + 1)..];
        string text = Encoding.Latin1.GetString(head.Length > 0x400 + 16 ? head[..(0x400 + 16)] : head);
        int sep = text.IndexOfAny([' ', '\n', '\t']);
        string cmd = sep < 0 ? text : text[..sep];
        if (Is(cmd, "getchallenge"))
            GetChallenge(from);
        else if (Is(cmd, "connect"))
            DirectConnect(from, text);
        else if (Is(cmd, "stats"))
            ReceiveStats(from, binary);
        else if (Is(cmd, "steamAuth"))
            AuthClient(from, binary);
        else
            ++Unknown; // getstatus, getinfo, rcon, disconnect (retail ignores a client's connectionless disconnect), the party and migration packets
    }

    bool Reply(in T6NetAddress to, string text) => T6NetOob.Print(transport, to, text);

    void Refuse(in T6NetAddress to, string text)
    {
        ++Refused;
        LastRefusal = text;
        Reply(to, "error\n" + text);
    }

    // ---- SV_GetChallenge

    int NextChallengeValue()
    {
        int v = rng.Next();
        return v == 0 ? 1 : v;
    }

    void GetChallenge(in T6NetAddress from)
    {
        int time = host.ServerTimeMs;
        int index = 0, oldest = int.MaxValue;
        int found = -1;
        for (int i = 0; i < ChallengeCount; ++i)
        {
            ref Challenge c = ref challenges[i];
            if (!c.Connected && c.Adr.Equals(from))
            {
                found = i;
                break;
            }
            if (c.Time < oldest)
            {
                index = i;
                oldest = c.Time;
            }
        }
        if (found >= 0 && cfg.ChallengeTimeoutMs > 0 && time - challenges[found].Time > cfg.ChallengeTimeoutMs)
        {
            index = found; // NOT RETAIL: an expired entry is renewed
            found = -1;
        }
        if (found < 0)
        {
            ref Challenge c = ref challenges[index];
            c.Adr = from;
            c.Value = NextChallengeValue();
            c.FirstTime = time;
            c.FirstPing = 0;
            c.Time = time < 1 ? 1 : time;
            c.Connected = false;
            c.Guid = 0;
            found = index;
            ++ChallengesIssued;
        }
        challenges[found].PingTime = time;
        Reply(from, "challengeResponse " + challenges[found].Value.ToString(CultureInfo.InvariantCulture));
    }

    // ---- SV_DirectConnect

    static string ExtractInfo(string text)
    {
        int start = text.IndexOf('"');
        string info;
        if (start >= 0)
        {
            int end = text.IndexOf('"', start + 1);
            info = end < 0 ? text[(start + 1)..] : text[(start + 1)..end];
        }
        else
        {
            int sp = text.IndexOf(' ');
            info = sp < 0 ? "" : text[(sp + 1)..].Trim();
        }
        return info.Length > T6InfoString.MaxLength ? info[..T6InfoString.MaxLength] : info;
    }

    static bool IsLocalAddress(in T6NetAddress a) =>
        a.Kind == T6NetAddressKind.InProcess || (a.Kind == T6NetAddressKind.Udp && IPAddress.IsLoopback(a.ToIPEndPoint().Address));

    string DifferentVersion() => "EXE_SERVER_IS_DIFFERENT_VER\u0015" + cfg.VersionText + "\n";

    void DirectConnect(in T6NetAddress from, string text)
    {
        int time = host.ServerTimeMs;
        string info = ExtractInfo(text);
        if (T6InfoString.Atoi(T6InfoString.Value(info, "protocol")) != T6NetProtocol.Version)
        {
            Refuse(from, DifferentVersion());
            return;
        }
        if (T6InfoString.Atoi(T6InfoString.Value(info, "netfieldchk")) != T6NetProtocol.NetFieldChecksum)
        {
            Refuse(from, DifferentVersion());
            return;
        }
        if ((T6InfoString.Atoi(T6InfoString.Value(info, "sessionmode")) != 0) != cfg.OnlineSession)
        {
            Refuse(from, DifferentVersion());
            return;
        }
        int challenge = T6InfoString.Atoi(T6InfoString.Value(info, "challenge"));
        ulong xuid = T6InfoString.ParseHex64(T6InfoString.Value(info, "xuid"));
        _ = ulong.TryParse(T6InfoString.Value(info, "steamid"), NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId);
        int qport = T6InfoString.Atoi(T6InfoString.Value(info, "qport")) & 0xffff;
        int max = Clients.Length;

        // sv_reconnectlimit: the same base address with the same qport or port, connecting again too soon, is ignored
        for (int i = 0; i < max; ++i)
        {
            T6RemoteClient c = Clients[i];
            if (T6NetClientEndpoint.SameBase(from, c.Address) && (c.QPort == qport || from.Port == c.Address.Port))
            {
                if (time - c.LastConnectTime < cfg.ReconnectLimitSeconds * 1000)
                    return;
                break;
            }
        }

        int guid = 0;
        bool checkChallenge = from.Kind != T6NetAddressKind.None && (from.Kind != T6NetAddressKind.InProcess || cfg.ChallengeForInProcess);
        int entry = -1;
        if (checkChallenge)
        {
            for (int i = 0; i < ChallengeCount; ++i)
            {
                ref Challenge c = ref challenges[i];
                if (c.Value == challenge && c.Adr.Equals(from) && c.Time != 0)
                {
                    if (!c.Connected && cfg.ChallengeTimeoutMs > 0 && time - c.Time > cfg.ChallengeTimeoutMs)
                        continue; // NOT RETAIL: an expired challenge
                    entry = i;
                    guid = c.Guid;
                    break;
                }
            }
            if (entry < 0)
            {
                Refuse(from, "EXE_BAD_CHALLENGE");
                return;
            }
            ref Challenge ch = ref challenges[entry];
            int ping = ch.FirstPing;
            if (ping == 0)
                ch.FirstPing = ping = time - ch.PingTime;
            ch.Connected = true;
            if (cfg.Password.Length > 0 && Value(info, "password") != cfg.Password)
            {
                Refuse(from, "GAME_INVALIDPASSWORD");
                return;
            }
            if (cfg.MinPing != 0 && ping < cfg.MinPing)
            {
                Refuse(from, "EXE_ERR_HIGH_PING_ONLY");
                return;
            }
            if (cfg.MaxPing != 0 && cfg.MaxPing < ping)
            {
                Refuse(from, "EXE_ERR_LOW_PING_ONLY");
                return;
            }
        }

        // NOT RETAIL: a platform peer's identity is the transport's (the engine connection authenticated it), not the connect string's claim: the claim must equal it.
        bool verifiedByTransport = false;
        if (from.Kind == T6NetAddressKind.Platform)
        {
            if (transport is IT6DatagramIdentity identity && identity.TryGetVerifiedId(from, out ulong verifiedId) && verifiedId != 0)
            {
                if ((xuid != 0 && xuid != verifiedId) || (steamId != 0 && steamId != verifiedId) || (xuid == 0 && steamId == 0))
                {
                    ++IdentityRefused;
                    Refuse(from, "PLATFORM_STEAM_CONNECT_FAIL");
                    return;
                }
                verifiedByTransport = true;
            }
            else if (cfg.RequireVerifiedPlatformIdentity)
            {
                ++IdentityRefused;
                Refuse(from, "PLATFORM_STEAM_CONNECT_FAIL");
                return;
            }
        }

        // the slot: the connected client with this xuid (a reconnect), the PC address / qport match, else the first free slot
        int slot = -1;
        for (int i = 0; i < max && slot < 0; ++i)
        {
            T6RemoteClient c = Clients[i];
            if (c.State == 0)
                continue;
            if (xuid != 0 && c.Xuid == xuid)
            {
                if (c.State > 1 && !T6NetClientEndpoint.SameBase(from, c.Address))
                {
                    Refuse(from, "EXE_ERR_QPORT");
                    return;
                }
                slot = i;
            }
            else if (T6NetClientEndpoint.SameBase(from, c.Address) && (c.QPort == qport || from.Port == c.Address.Port))
            {
                if (c.State > 2)
                {
                    Refuse(from, "EXE_ERR_QPORT");
                    return;
                }
                slot = i;
            }
        }
        if (slot < 0)
        {
            for (int i = Math.Clamp(cfg.FirstRemoteSlot, 0, max); i < max; ++i)
            {
                if (Clients[i].State == 0)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
            {
                Refuse(from, "EXE_SERVERISFULL");
                return;
            }
        }

        // 006887df: the slot is cleared and set up, then the game decides
        T6RemoteClient rc = Clients[slot];
        if (rc.AuthHandle >= 0 && cfg.Authenticator is not null)
            cfg.Authenticator.End(rc.AuthHandle);
        rc.Reset();
        rc.Address = from;
        rc.QPort = qport;
        rc.Challenge = challenge;
        rc.Guid = guid;
        rc.Xuid = xuid;
        rc.SteamId = steamId;
        rc.VerifiedByTransport = verifiedByTransport;
        rc.OutgoingBuffer ??= new byte[T6Netchan.MaxTransmit];
        rc.IncomingBuffer ??= new byte[T6Netchan.MaxTransmit];
        rc.Netchan.Setup(T6NetSrc.Server, transport, from, qport, rc.OutgoingBuffer, rc.IncomingBuffer);
        rc.UserInfo = T6InfoString.SanitizeUserinfo(info, slot);
        string? refused = host.DirectConnect(slot, rc.UserInfo, IsLocalAddress(from));
        if (refused is not null)
        {
            Refuse(from, refused);
            return;
        }
        rc.State = 3;
        rc.Uplink.GamestateMessageNum = -1;
        rc.Uplink.LastPacketTime = time;
        rc.LastConnectTime = time;
        bool skipAuth = rc.VerifiedByTransport && cfg.SkipAuthWhenVerifiedByTransport && cfg.Authenticator is not null;
        rc.Auth = cfg.Authenticator is null || skipAuth ? T6RemoteAuthState.Authorized : T6RemoteAuthState.None;
        if (skipAuth)
        {
            ++AuthSkipped;   // NOT RETAIL: the transport already proved the identity the connect string claims; there is no ticket to check
            host.ClientAuthorized(slot);
        }
        rc.StatsComplete = !cfg.RequestStats;
        if (entry >= 0)
            challenges[entry].FirstPing = 0;
        ++Accepted;
        Reply(from, "connectResponse");
        if (cfg.RequestStats)
        {
            rc.LastStatsRequest = time;
            Reply(from, "requeststats");
        }
        ClientConnected?.Invoke(slot);
    }

    static string Value(string info, string key) => T6InfoString.Value(info, key);

    // ---- stats, steamAuth

    T6RemoteClient? FindClient(in T6NetAddress from, int qport, int minState)
    {
        foreach (T6RemoteClient c in Clients)
            if (c.State >= minState && c.State != 0 && c.QPort == qport && T6NetClientEndpoint.SameBase(from, c.Address))
                return c;
        return null;
    }

    void ReceiveStats(in T6NetAddress from, ReadOnlySpan<byte> body)
    {
        if (!T6SvStats.TryPeekQPort(body, out int qport))
            return;
        T6RemoteClient? rc = FindClient(from, qport & 0xffff, 3);
        if (rc is null || rc.State == 1)
            return;
        ++StatsPackets;
        if (Log is { } statsLog && body.Length >= 4)
            statsLog($"T6 stats upload: server got packet {body[2]}/{body[3]} from slot {rc.Slot} ({body.Length - 4} bytes, mask received 0x{rc.Uplink.Stats.PacketsReceived:x})\n");
        if (body.Length >= 4 && T6SvStats.HaveAll(rc.Uplink.Stats.PacketsReceived, body[3]))
        {
            Reply(from, "statresponse 0"); // NOT RETAIL: see the header
            return;
        }
        T6SvStatsResult r = T6SvStats.Receive(rc.Uplink.Stats, body, host.ServerTimeMs, (buf, count) =>
        {
            rc.StatsComplete = true;
            Log?.Invoke($"T6 stats upload: complete for slot {rc.Slot} ({count} packets)\n");
            host.StatsReceived(rc.Slot, buf, count);
        });
        if (r.Response is not null)
            Reply(from, r.Response);
    }

    /// <summary>SV_AuthClient 00686a00 + the guards of LiveSteam_Server_ClientSteamAuthentication 007e9380.</summary>
    void AuthClient(in T6NetAddress from, ReadOnlySpan<byte> body)
    {
        IT6JoinAuthenticator? auth = cfg.Authenticator;
        if (auth is null || body.Length < 10)
            return;
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(body);
        int len = BinaryPrimitives.ReadUInt16LittleEndian(body[8..]);
        if (len > 2048 || body.Length < 10 + len)
            return;
        foreach (T6RemoteClient rc in Clients)
        {
            if (rc.State < 5 || rc.Auth != T6RemoteAuthState.Requested || (rc.Xuid != id && rc.SteamId != id))
                continue;
            if (!T6NetClientEndpoint.SameBase(from, rc.Address)) // NOT RETAIL: the packet must come from the client's address
                return;
            int h = auth.Begin(body.Slice(10, len), id, from);
            if (h < 0)
                return; // retail: the flags are cleared and the request repeats
            rc.AuthHandle = h;
            rc.Auth = T6RemoteAuthState.Pending;
            rc.AuthPendingSince = host.ServerTimeMs;
            return;
        }
    }

    // ---------------------------------------------------------------- SV_PacketEvent (a sequenced packet)

    void SequencedPacket(in T6NetAddress from, ReadOnlySpan<byte> data)
    {
        if (!T6Netchan.PeekQPort(data, out int qport) || data.Length > rxMsg.MaxSize)
        {
            return;
        }
        T6RemoteClient? rc = FindClient(from, qport, 1);
        if (rc is null)
        {
            Reply(from, "disconnect"); // retail: an unknown sender is told it is not connected
            return;
        }
        data.CopyTo(rxMsg.Data);
        rxMsg.CurSize = data.Length;
        if (!rc.Netchan.Process(rxMsg))
            return;
        T6SvClientMessageResult r = executor.Execute(rc.Slot, rc.Uplink, rxMsg.Payload);
        if (r.ShouldDrop && rc.State > 1)
            DropClient(rc.Slot, r.DropReason ?? T6SvDrop.BadUplink, true);
    }

    // ---------------------------------------------------------------- SV_CheckTimeouts and the per-client passes

    void RunClients(int time)
    {
        int connectDrop = time - cfg.ConnectTimeoutSeconds * 1000;
        int dropPoint = time - cfg.TimeoutSeconds * 1000;
        int zombiePoint = time - cfg.ZombieSeconds * 1000;
        for (int i = 0; i < Clients.Length; ++i)
        {
            T6RemoteClient rc = Clients[i];
            T6SvClientUplinkState up = rc.Uplink;
            if (host.IsTestClient(i))
                continue;
            if (time < up.LastPacketTime)
                up.LastPacketTime = time;
            int state = up.State;
            if (state == 0)
                continue;
            if (state == 1)
            {
                if (up.LastPacketTime < zombiePoint)
                {
                    up.State = 0; // CS_ZOMBIE -> CS_FREE
                    up.LastPacketTime = 0;
                    host.ZombieFreed(i);
                }
                continue;
            }
            if ((state == 5 && up.LastPacketTime < dropPoint) || (state > 1 && up.LastPacketTime < connectDrop))
            {
                if (++rc.TimeoutCount > 5)
                {
                    DropClient(i, "EXE_TIMEDOUT", true);
                    continue;
                }
            }
            else
            {
                rc.TimeoutCount = 0;
            }
            RunClient(rc, time);
        }
    }

    void RunClient(T6RemoteClient rc, int time)
    {
        if (rc.State < 3)
            return;
        // SV_Netchan_TransmitNextFragment: the unsent fragments of a large message
        if (rc.Netchan.UnsentFragments && !rc.Netchan.ReliableFragments && !rc.Netchan.TransmitNextFragment())
        {
            DropClient(rc.Slot, "EXE_TRANSMITERROR", false);
            return;
        }
        if (cfg.RequestStats && rc.State == 3 && !rc.StatsComplete && time - rc.LastStatsRequest >= cfg.RequestStatsIntervalMs)
        {
            rc.LastStatsRequest = time;
            Reply(rc.Address, "requeststats");
        }
        IT6JoinAuthenticator? auth = cfg.Authenticator;
        if (auth is null || rc.State < 5)
            return;
        switch (rc.Auth)
        {
            case T6RemoteAuthState.None:
            case T6RemoteAuthState.Requested:
                if (time - rc.AuthLastRequest < cfg.AuthRetryMs)
                    return;
                rc.AuthLastRequest = time;
                if (++rc.AuthFailCount >= 6)
                {
                    DropClient(rc.Slot, "PLATFORM_STEAM_CONNECT_FAIL", true); // the sixth miss kicks (007e7f70's caller)
                    return;
                }
                SendAuthRequest(rc);
                rc.Auth = T6RemoteAuthState.Requested;
                break;
            case T6RemoteAuthState.Pending:
                T6JoinAuthStatus st = auth.Poll(rc.AuthHandle, out string? reason);
                if (st == T6JoinAuthStatus.Accepted)
                {
                    rc.Auth = T6RemoteAuthState.Authorized;
                    host.ClientAuthorized(rc.Slot);
                }
                else if (st == T6JoinAuthStatus.Rejected)
                {
                    DropClient(rc.Slot, reason ?? "PLATFORM_STEAM_CONNECT_FAIL", true);
                }
                else if (time - rc.AuthPendingSince > cfg.AuthPendingTimeoutMs)
                {
                    DropClient(rc.Slot, "PLATFORM_STEAM_CONNECT_FAIL", true);
                }
                break;
        }
    }

    /// <summary>SV_SteamAuthClientRequest 007e7f70: "steamAuthReq\0" + the server's Steam id (this port: zero unless the host has one).</summary>
    void SendAuthRequest(T6RemoteClient rc)
    {
        byte[] b = new byte[13 + 8];
        "steamAuthReq"u8.CopyTo(b);
        b[12] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(13), ServerSteamId);
        T6NetOob.Data(transport, rc.Address, b);
    }

    /// <summary>The server's platform id sent in the auth request (LiveSteam's game server id).</summary>
    public ulong ServerSteamId;

    // ---------------------------------------------------------------- drops and sends

    /// <summary>SV_DropClient 00688d00 (the network half; <see cref="IT6SvConnectionHost.DropClient"/> is the game's): the client becomes a zombie, its challenge entry is
    /// released and the reason is sent when <paramref name="tellThem"/>.</summary>
    public void DropClient(int slot, string reason, bool tellThem)
    {
        if ((uint)slot >= (uint)Clients.Length)
            return;
        T6RemoteClient rc = Clients[slot];
        int oldState = rc.State;
        if (oldState <= 1)
            return;
        if (rc.AuthHandle >= 0 && cfg.Authenticator is not null)
        {
            cfg.Authenticator.End(rc.AuthHandle);
            rc.AuthHandle = -1;
        }
        rc.DropReason = reason;
        host.DropClient(slot, reason);
        rc.State = 1;
        rc.Uplink.LastPacketTime = host.ServerTimeMs; // NOT RETAIL: see the header
        for (int i = 0; i < ChallengeCount; ++i)
        {
            if (challenges[i].Adr.Equals(rc.Address))
            {
                challenges[i].Connected = false;
                break;
            }
        }
        ++Dropped;
        if (tellThem)
            SendDisconnect(rc, oldState, reason);
        ClientDropped?.Invoke(slot, reason);
    }

    /// <summary>SV_FinalMessage 00690ee0's per-client SV_SendDisconnect (the host's quit / shutdown): the connectionless "disconnect &lt;reason&gt;" to the client's
    /// address, whatever its state (the caller runs it twice, as retail's two passes, because datagrams can be lost).</summary>
    public void SendFinalDisconnect(int slot, string reason)
    {
        if ((uint)slot >= (uint)Clients.Length || Clients[slot].State <= 2)
            return;
        Reply(Clients[slot].Address, "disconnect " + reason);
    }

    /// <summary>SV_SendDisconnect 00688d10: below CS_ACTIVE the connectionless "disconnect &lt;reason&gt;"; an active client gets the reliable server command
    /// (the host) and, NOT RETAIL, the connectionless packet as well.</summary>
    void SendDisconnect(T6RemoteClient rc, int oldState, string reason)
    {
        if (oldState == 5)
            host.SendDisconnectCommand(rc.Slot, reason);
        Reply(rc.Address, "disconnect " + reason);
    }

    /// <summary>SV_SendMessageToClient 00698340's tail: the Huffman step and Netchan_Transmit of one server message (the raw message includes its 4 byte header).</summary>
    public bool SendMessage(int slot, ReadOnlySpan<byte> raw, bool reliable = false)
    {
        if ((uint)slot >= (uint)Clients.Length || raw.Length + 5 > sendBuffer.Length)
            return false;
        T6RemoteClient rc = Clients[slot];
        if (rc.State < 3)
            return false;
        int n = T6Netchan.PackMessage(raw, sendBuffer);
        return n > 0 && rc.Netchan.Transmit(sendBuffer.AsSpan(0, n), reliable);
    }

    // ---------------------------------------------------------------- the executor's host: the endpoint's "disconnect" ucmd, then the game's

    sealed class HostAdapter(T6NetServerEndpoint owner, IT6SvConnectionHost inner) : IT6SvClientMessageHost
    {
        public int ServerTimeMs => inner.ServerTimeMs;
        public int ServerId => inner.ServerId;
        public int ChecksumFeed => inner.ChecksumFeed;
        public int FloodProtect => inner.FloodProtect;
        public int LastParsedWeaponIndex => inner.LastParsedWeaponIndex;
        public bool IsLoopback(int slot) => owner.Clients[slot].Address.Kind == T6NetAddressKind.InProcess || inner.IsLoopback(slot);
        public string? ServerReliableCommand(int slot, int sequence) => inner.ServerReliableCommand(slot, sequence);
        public int LastUsercmdServerTime(int slot) => inner.LastUsercmdServerTime(slot);
        public void GetDefaultUsercmd(int slot, Span<byte> cmd) => inner.GetDefaultUsercmd(slot, cmd);
        public bool PlayerHasWeapon(int slot, uint weaponData) => inner.PlayerHasWeapon(slot, weaponData);
        public uint PlayerWeapon(int slot) => inner.PlayerWeapon(slot);
        public uint PlayerOffHandWeapon(int slot) => inner.PlayerOffHandWeapon(slot);

        public void ExecuteClientCommand(int slot, string line, bool clientOk, bool fromOldServer)
        {
            // SV_ExecuteClientCommand 0068ab80 looks in the server's ucmds first: "disconnect" -> SV_Disconnect_f 006899c0 = SV_DropClient(cl, "EXE_DISCONNECTED", true)
            if (string.Equals(line.Trim(), "disconnect", StringComparison.OrdinalIgnoreCase))
            {
                owner.DropClient(slot, "EXE_DISCONNECTED", true);
                return;
            }
            inner.ExecuteClientCommand(slot, line, clientOk, fromOldServer);
        }

        public void ClientThink(int slot, T6UserCmd cmd) => inner.ClientThink(slot, cmd);
        public void ClientEnterWorld(int slot, T6UserCmd firstCmd) => inner.ClientEnterWorld(slot, firstCmd);
        public void ResendGameState(int slot) => inner.ResendGameState(slot);
        public void MessageAcknowledged(int slot, int messageAcknowledge) => inner.MessageAcknowledged(slot, messageAcknowledge);
    }
}

