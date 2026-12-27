using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O1 (Docs/T6OnlinePlan.md section 8): the Live sign-in on the engine's online services (IT6Online). Everything here is
// NOT RETAIL: retail connects to Demonware (ops2-pc-auth / ops2-pc-lobby.prod.demonware.net) with a Steam encrypted app
// ticket; the port connects to the platform through the online seam. The retail STATE MACHINE (the connection state of the
// Live user record, s_winUserData +0, t6mp 03050c60) is kept; its contents are substituted. Evidence tags:
//   [A] the port's own transcription of the reference image t6mp (an address banner in the file that cites it);
//   [B] the recomp's docs/CLIENT_ONLINE_RESTORATION_RESEARCH.md / CLIENT_ONLINE_SIGNIN_PRODUCER_AUDIT.md address tables (the
//       recomp's Demonware code itself is unverified: only its address / role tables are used);
//   [C] inferred from the roles in [B] (no disassembly available here): marked where used.
//
// Connection state (t6mp / t6zm arm), [B]: 0 failure accounting (009242c0 / 009211d0), 1 Steam eligibility (00923ea0 /
// 00920db0), 2 DNS (00923f60 / 00920e70), 3 reset ticket, 4 clear handle, 5 encrypted ticket (00924060 / 00920f70), 6
// retrieve ticket + Steam authorization (00423b50 / 00418730), 7 ticket error recovery (00924000 / 00920f10), 8 authorization
// + lobby DNS / connect preparation (009241c0 / 009210d0), 9 pump the lobby, status 2 permits 10 (00924220 / 00921130), 10
// maintain the connected lobby (00924280 / 00921190), 11 wait for the retry time then 1, 12 Steam / VAC ineligible (an explicit
// xsigninlive re-enables). Failure delays 3, 10, 60 s; failure count +0x1018, retry time +0x101c of the record.
//
// Port path: 1 (platform signed in + Multiplayer privilege) -> 8 (the engine net layer is attached) -> 9 (the "party" channel
// listens and the sessions service is available) -> 10; 2..7 are skipped. Any failure -> 0 (retail backoff) -> 11 -> 1.
// Entering 10 runs the signed-in producer stand-in (retail 005f2d60 / t6zm 004b0e80 through the connected wrapper 00924950 /
// 00921900); leaving it runs the disconnect stand-in (retail 00561780).
// ============================================================================

/// <summary>The "party" channel and Live bookkeeping of one engine's online link (NOT RETAIL).</summary>
internal sealed class LiveOnlineLink
{
    /// <summary>The seam this link runs on (the facade installed when the link was made).</summary>
    public IT6Online Online = null!;
    /// <summary>The state-1 privilege check in flight.</summary>
    public T6OnlineOp<bool>? Privilege;
    /// <summary>The engine net layer while the link is attached (states 8..10).</summary>
    public EngineDwNetLayer? Layer;
    /// <summary>Why the last attempt failed (logged once per change).</summary>
    public string LastFailure = "";
    public bool NoSeamLogged;
}

/// <summary>
/// NOT RETAIL: the Demonware net layer on the engine's online services (IDwNetLayer, Party.Tasks.cs). Retail runs bdNetImpl on a
/// UDP socket (dwNetStart 004956b0 -> bdNetImpl::start 00a4bb10) and the security key map (bdSecurityKeyMap); the port's net is the
/// platform: the party packets go over the seam's "party" channel (one receive group) and a registered security key lets the
/// member that joined with it connect (AllowPeer bookkeeping).
/// </summary>
internal sealed class EngineDwNetLayer : IDwNetLayer, IDisposable
{
    /// <summary>The purpose of the party packet channel (plan D3).</summary>
    public const string PartyPurpose = "party";
    /// <summary>The receive group the party channel claims (the party packet handlers, O4a, read this channel's group).</summary>
    public const uint PartyReceiveGroup = 5;
    /// <summary>The size of the serialised local common address (the retail bdCommonAddr slot, Party.Session.cs +0x11 / s_xnaddr).</summary>
    public const int CommonAddressSize = 0x24;
    const uint CommonAddressMagic = 0x41433654;   // "T6CA"
    const int MaxKeys = 256;

    readonly IT6Online online_;
    readonly Dictionary<string, byte[]> keys_ = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<OnlineUserId>> vouched_ = new(StringComparer.Ordinal);
    IT6OnlineChannel? channel_;
    bool onlineMode_, listening_, disposed_;

    public EngineDwNetLayer(IT6Online online) => online_ = online;

    public IT6Online Online => online_;

    /// <summary>The listening "party" channel, null before the online net started or after it stopped.</summary>
    public IT6OnlineChannel? PartyChannel => listening_ && !disposed_ ? channel_ : null;

    /// <summary>The reason the last start failed ("" none).</summary>
    public string LastError { get; private set; } = "";

    // dwNetStart(online) 004956b0 -> bdNetImpl::start: LAN (online false) needs no platform: a LAN session is local. Online: the party
    // channel is opened and listens (true), which needs a signed-in user.
    public bool Start(bool online)
    {
        if (disposed_)
            return false;
        if (!online)
        {
            onlineMode_ = false;
            return true;
        }
        onlineMode_ = true;
        return OpenParty();
    }

    /// <summary>Opens the party channel and starts listening; true when it listens (also when it already did).</summary>
    public bool OpenParty()
    {
        if (disposed_)
            return false;
        if (listening_)
            return true;
        if (online_.SignInState != SignInState.SignedIn)
        {
            LastError = "not signed in";
            return false;
        }
        if (channel_ == null)
        {
            var open = online_.OpenChannel(PartyPurpose, PartyReceiveGroup);
            if (open.IsError)
            {
                LastError = "the party channel did not open: " + open.Result;
                return false;
            }
            channel_ = open.Value;
        }
        var listen = channel_.Listen();
        if (listen.IsError && T6RetailWire.Enabled && listen.Code == OnlineResultCode.NotSupported)
        {
            // Retail wire: the platform has no accept path (hosting is out of scope: a Ferrite client never hosts a retail match). A joiner dials out and the peer
            // answers on that same connection, so the channel runs outbound only; peers that dial in are not accepted.
            LuiCodSeam.Print("T6 Live: the retail platform cannot listen; the party channel runs outbound only (join, no hosting)\n");
        }
        else if (listen.IsError)
        {
            LastError = "the party channel does not listen: " + listen;
            return false;
        }
        listening_ = true;
        LastError = "";
        return true;
    }

    // bdNetImpl::getStatus (00a4ade0): 1 starting, 2 started, < 0 failed. LAN: started. Online: failed without a signed-in user,
    // starting until the channel listens.
    public int Status()
    {
        if (disposed_)
            return -1;
        if (!onlineMode_)
            return 2;
        if (online_.SignInState != SignInState.SignedIn)
            return -1;
        return listening_ ? 2 : 1;
    }

    // dwGetLocalCommonAddr (005e1f40): the serialised local bdCommonAddr (0x24 bytes). NOT RETAIL layout (only the port reads it):
    //   +0 "T6CA" (u32), +4 version 1, +5 platform name length (<= 10), +6 id size (<= 18), +7 0,
    //   +8 platform name (ASCII, 10 bytes, zero padded), +0x12 id bytes (18 bytes, zero padded).
    // null without a signed-in user, or when the id does not fit (then the net has no common address, as a LAN host).
    public byte[]? LocalCommonAddress()
    {
        if (disposed_ || online_.SignInState != SignInState.SignedIn || online_.UserId is not { IsValid: true } id)
            return null;
        if (T6RetailWire.Enabled)
        {
            // Retail wire: the platform's own serialized bdCommonAddr (37 bytes, dwGetLocalCommonAddr + bdCommonAddr::serialize, recomp source_part03.cpp:131-134): the address the
            // other members of the lobby dial (the host relays it in the member list). The stand-in below is used only while the platform has none (the network layer is still starting).
            byte[]? real = online_.LocalNetworkLocation();
            bool usable = real is { Length: RetailCommonAddressSize };
            if (usable != retailAddressLogged_ || !retailAddressSeen_)
            {
                retailAddressSeen_ = true;
                retailAddressLogged_ = usable;
                LuiCodSeam.Print(usable
                    ? "T6 Live: local common address = the retail platform's own (37 bytes)\n"
                    : "T6 Live: the retail platform has no local common address yet; the Ferrite stand-in is used until it has\n");
            }
            if (usable)
                return real;
        }
        return SerializeCommonAddress(id);
    }

    /// <summary>The size of a serialized retail bdCommonAddr (bdCommonAddr::serialize: 5 local addresses, the public address, the NAT type).</summary>
    public const int RetailCommonAddressSize = 37;
    bool retailAddressLogged_, retailAddressSeen_;

    internal static byte[]? SerializeCommonAddress(OnlineUserId id)
    {
        string platform = id.Platform;
        ReadOnlySpan<byte> raw = id.GetBytes();
        if (platform.Length == 0 || platform.Length > 10 || raw.Length == 0 || raw.Length > 18)
            return null;
        byte[] result = new byte[CommonAddressSize];
        BitConverter.TryWriteBytes(result.AsSpan(0, 4), CommonAddressMagic);
        result[4] = 1;
        result[5] = (byte)platform.Length;
        result[6] = (byte)raw.Length;
        for (int i = 0; i < platform.Length; ++i)
            result[8 + i] = (byte)(platform[i] < 0x80 ? platform[i] : '?');
        raw.CopyTo(result.AsSpan(0x12));
        return result;
    }

    /// <summary>The user a serialised common address (<see cref="LocalCommonAddress"/> of another port) names; false for anything else.</summary>
    public static bool TryParseCommonAddress(ReadOnlySpan<byte> address, out OnlineUserId user)
    {
        user = default;
        if (address.Length < CommonAddressSize || BitConverter.ToUInt32(address[..4]) != CommonAddressMagic || address[4] != 1)
            return false;
        int platformLength = address[5], idSize = address[6];
        if (platformLength is < 1 or > 10 || idSize is < 1 or > 18)
            return false;
        string platform = System.Text.Encoding.ASCII.GetString(address.Slice(8, platformLength));
        user = new OnlineUserId(platform, address.Slice(0x12, idSize));
        return true;
    }

    // dwRegisterSecIDAndKey (0054d810 -> bdSecurityKeyMap::registerKey 00a4fae0): the table is bookkeeping only (the platform
    // authenticates the peers); false (the caller's result 2) when the table is full.
    public bool RegisterSecurityKey(ReadOnlySpan<byte> id, ReadOnlySpan<byte> key)
    {
        if (id.IsEmpty)
            return false;
        string name = Convert.ToHexString(id);
        if (!keys_.ContainsKey(name) && keys_.Count >= MaxKeys)
            return false;
        keys_[name] = key.ToArray();
        return true;
    }

    // XNetUnregisterKey (00558c00): the key and the peers that were vouched through it.
    public void UnregisterSecurityKey(ReadOnlySpan<byte> id)
    {
        string name = Convert.ToHexString(id);
        keys_.Remove(name);
        vouched_.Remove(name);
    }

    /// <summary>True while a key is registered for <paramref name="id"/>.</summary>
    public bool HasSecurityKey(ReadOnlySpan<byte> id) => keys_.ContainsKey(Convert.ToHexString(id));

    /// <summary>
    /// NOT RETAIL: lets <paramref name="user"/> connect to the party channel because it presented the session id registered under
    /// <paramref name="securityId"/> (the party join protocol vouches for it first). False without that registered key.
    /// </summary>
    public bool VouchPeer(ReadOnlySpan<byte> securityId, OnlineUserId user)
    {
        string name = Convert.ToHexString(securityId);
        if (!keys_.ContainsKey(name) || !user.IsValid)
            return false;
        online_.AllowPeer(user);
        if (!vouched_.TryGetValue(name, out var list))
            vouched_[name] = list = [];
        if (!list.Contains(user))
            list.Add(user);
        return true;
    }

    public void Dispose()
    {
        if (disposed_)
            return;
        disposed_ = true;
        listening_ = false;
        channel_?.Dispose();
        channel_ = null;
        keys_.Clear();
        vouched_.Clear();
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the online link of the Live user (null until the state machine first reaches state 1 signed in).</summary>
    public LiveOnlineLink? liveOnline_notRetail;
    public bool partyChannelAnnounced_notRetail;

    /// <summary>
    /// NOT RETAIL: the signed-in stats stand-in. True (the default): the local profile is the user's stats, so
    /// LiveStorage_DoWeHaveAllStats (004b9f10, <see cref="liveStorageHaveAllStats"/>) is true while connected (UIExpression
    /// AreStatsFetched, 008b7a70). False keeps it false (the menus then wait for stats that never come).
    /// </summary>
    public bool liveStatsStandInReady = true;
}

internal static partial class LuiCodParty
{
    // Retail backoff, [B]: failure delays 3, 10, then 60 seconds.
    static int Live_BackoffMs(int failures) => failures <= 1 ? 3000 : failures == 2 ? 10000 : 60000;

    static void Live_Log(string text) => LuiCodSeam.Print("T6 Live: " + text + "\n");

    static LiveOnlineLink Live_Link(IT6Online online)
    {
        var link = E.liveOnline_notRetail;
        if (link == null || !ReferenceEquals(link.Online, online))
        {
            Live_DetachLayer_NotRetail();
            link = E.liveOnline_notRetail = new LiveOnlineLink { Online = online };
        }
        return link;
    }

    // The failure arm every state shares: connection state 0 (retail 009242c0 / 009211d0 accounts the failure and schedules the retry).
    static void Live_Fail_NotRetail(LiveOnlineLink? link, string why)
    {
        if (link != null && link.LastFailure != why)
        {
            link.LastFailure = why;
            Live_Log("online connection failed: " + why);
        }
        if (link != null)
            link.Privilege = null;
        E.liveConnectionState = 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // NOT RETAIL: the per-state arms of Live_UserPump_desc (t6mp 00534480 jump table 0053456c; t6zm 00693130), 0..11.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_ConnectionStateArm_NotRetail(int state)
    {
        var e = E;
        switch (state)
        {
            case 0:
                // 009242c0 / 009211d0 [B]: failure accounting, schedule the retry; [C] the count is +0x1018, the retry time +0x101c
                // (the sign-in resets both, LiveSignIn.cs), the next state is 11.
                ++e.liveUserData1018_desc;
                e.liveUserData101c_desc = Now() + Live_BackoffMs(e.liveUserData1018_desc);
                e.liveConnectionState = 11;
                return;
            case 11:
                // [B] wait for the retry time, return to 1.
                if (Now() - e.liveUserData101c_desc >= 0)
                    e.liveConnectionState = 1;
                return;
            case 1:
                Live_Eligibility_NotRetail();
                return;
            case >= 2 and <= 7:
                // 00923f60 .. 00924000 (Demonware DNS, encrypted ticket, Steam authorization): skipped, the platform authenticates.
                e.liveConnectionState = e.liveOnline_notRetail?.Online != null ? 8 : 0;
                return;
            case 8:
                Live_AttachNet_NotRetail();
                return;
            case 9:
                Live_PumpLobby_NotRetail();
                return;
            case 10:
                Live_Maintain_NotRetail();
                return;
        }
    }

    // State 1 (00923ea0 / 00920db0): Steam eligibility. t6mp [A] (Party.Tasks.cs): no logged-on Steam user -> 0xc. NOT RETAIL: the
    // eligibility is the seam's: the platform user is signed in (the SteamUser answers from it) and holds the Multiplayer
    // privilege; the Demonware DNS start of retail's arm is not needed.
    static void Live_Eligibility_NotRetail()
    {
        var e = E;
        e.steamUserLoggedOn = e.SteamUser.LoggedOn;   // 004aef10 reads the Steam client every time; the port cached it at construction
        if (!e.steamUserLoggedOn)
        {
            LuiCodSeam.Print("T6 Live: the platform user is not signed in (" + e.SteamUser.Describe() + ")\n");
            e.liveConnectionState = 0xc;
            return;
        }
        var online = T6Online.Current;
        if (online == null || !online.IsAvailable)
        {
            var none = e.liveOnline_notRetail ??= new LiveOnlineLink();
            if (!none.NoSeamLogged)
            {
                none.NoSeamLogged = true;
                Live_Log("a platform user is logged on but the process has no online seam (IT6Online): the Live user stays offline");
            }
            e.liveConnectionState = 0xc;
            return;
        }
        var link = Live_Link(online);
        link.NoSeamLogged = false;
        if (online.SignInState != SignInState.SignedIn)
        {
            e.liveConnectionState = 0xc;
            return;
        }
        link.Privilege ??= online.RefreshMultiplayerPrivilege();
        if (!link.Privilege.IsDone)
            return;   // the next pump
        var privilege = link.Privilege;
        link.Privilege = null;
        if (privilege.IsFailed)
        {
            Live_Fail_NotRetail(link, "the Multiplayer privilege check failed: " + privilege.Result);
            return;
        }
        if (!privilege.Value)
        {
            // Retail state 12: ineligible; an explicit xsigninlive re-enables.
            Live_Log("the platform user does not hold the Multiplayer privilege");
            e.liveConnectionState = 0xc;
            return;
        }
        link.LastFailure = "";
        e.liveConnectionState = 8;
    }

    // State 8 (009241c0 / 009210d0: authorization pump + lobby connect preparation): the engine net layer replaces the Demonware
    // one for the connected session.
    static void Live_AttachNet_NotRetail()
    {
        var e = E;
        var link = e.liveOnline_notRetail;
        if (link == null || link.Online.SignInState != SignInState.SignedIn)
        {
            Live_Fail_NotRetail(link, "the platform user signed out while connecting");
            return;
        }
        if (link.Layer == null)
        {
            link.Layer = new EngineDwNetLayer(link.Online);
            e.DwNet = link.Layer;
        }
        e.liveConnectionState = 9;
    }

    // State 9 (00924220 / 00921130: pump the lobby; its status 2 permits state 10): the party channel listens and the sessions
    // service is available.
    static void Live_PumpLobby_NotRetail()
    {
        var e = E;
        var link = e.liveOnline_notRetail;
        if (link?.Layer == null || link.Online.SignInState != SignInState.SignedIn)
        {
            Live_Fail_NotRetail(link, "the platform user signed out while connecting");
            return;
        }
        if (!link.Online.HasCapability(OnlineService.Sessions, OnlineCapability.Sessions))
        {
            Live_Fail_NotRetail(link, "the platform has no sessions service");
            return;
        }
        if (!link.Layer.OpenParty())
        {
            Live_Fail_NotRetail(link, link.Layer.LastError);
            return;
        }
        // NOT RETAIL (O7): the party datagram (the channel's accept policy and the receive pump) exists from the moment the channel listens, not at the first send:
        // a host must accept the joinParty connection of a searcher that arrives before it sent anything.
        if (PartyNet_Datagram() != null && !e.partyChannelAnnounced_notRetail)
        {
            e.partyChannelAnnounced_notRetail = true;
            LuiCodSeam.Print($"T6 party: the party channel listens for {link.Online.UserId?.Platform}:{link.Online.UserId?.Text} (the party datagram is up)\n");
        }
        e.liveConnectionState = 10;
    }

    // State 10 (00924280 / 00921190: maintain the connected lobby): a lost sign-in or channel drops the connection.
    static void Live_Maintain_NotRetail()
    {
        var link = E.liveOnline_notRetail;
        if (link?.Layer == null || link.Online.SignInState != SignInState.SignedIn || link.Layer.PartyChannel == null)
            Live_Fail_NotRetail(link, "the platform connection was lost");
    }

    // The connected wrapper 00924950 / 00921900 (run by 005f4330 / 004d70d0 on entering and while in state 10): the signed-in
    // producer 005f2d60 / 004b0e80 runs once, then the connection is maintained. Retail's producer (216 bytes): the identity
    // producer 00924610 / 009215c0, sign-in state 2 stored (and record byte +1065 cleared), the bandwidth request 0065a790, the
    // required-file / profile chain 005724a0 (stats file read through 004c8d10 / 00922180 and the class sets), the fetched-stat reset
    // 006f6da0, the read-stat wrapper 00484ef0, the profile upload 004dc760 (not in Zombies), the content / DLC discovery 006b3f00, the
    // settings UI notification 00629670, the local client's in-use mark and the transition predicate 00924740 [B]. NOT RETAIL stand-ins:
    // the identity statements run again, the stats are the local profile (fetched at once), the bandwidth request, file chain, upload
    // and Demonware content discovery do nothing.
    static void Live_ConnectedArm_NotRetail()
    {
        var e = E;
        if (e.liveSignInState != 2)
        {
            Live_SignInLocally_Identity_desc(0);
            e.liveSignInState = 2;
            e.demonwareLobbyConnected = true;
            e.liveStorageHaveAllStats = e.liveStatsStandInReady && Live_PrepareLocalStats_NotRetail();   // the local stats file (LiveStatsLocal.cs)
            Live_Log("signed in to the platform's online services (NOT RETAIL stand-in for the Demonware connection)");
        }
        if (T6RetailWire.Enabled)
            Live_RetailStatsArm_NotRetail();   // retail wire: the account's stats come from the platform's storage (T6RetailStats), read only
        if (T6RetailWire.Enabled)
            Live_RetailOnlineDataArm_NotRetail();
        if (T6RetailWire.Enabled && E.liveOnline_notRetail?.Online is { } groupsOnline)
            LuiCodGroups.Frame(groupsOnline, Live_Log_Raw);   // LiveGroups_GetCounts (Live_Frame, controller 0): the online player count
        Live_SaveLocalStats_NotRetail(false);
        Live_Maintain_NotRetail();
    }

    // Retail wire only (T6RetailWire.Enabled): starts the read of the account's stats file once, and takes the stats as the in-memory stats when it completed.
    // Until then liveStorageHaveAllStats stays false (the stats UI shows none); a failed read stays failed (T6RetailStats.LastError) and the join aborts.
    static void Live_RetailStatsArm_NotRetail()
    {
        var e = E;
        var link = e.liveOnline_notRetail;
        if (link?.Online is not { } online)
            return;
        // CL_Client_OnlineStatsDownloadFrame: the stats file, then mpClassSets while tu8_useClassSets is set; retried until the routed platform sign-in is up (T6RetailStats).
        bool requireClassSets = Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu8_useClassSets"u8));
        T6RetailStats.Update(online, e.ModeProfile.IsZombies, requireClassSets, Live_Log_Raw);
        // LiveStorage_DoWeHaveAllStats: every file of the read set is in
        if (T6RetailStats.IsComplete && !e.liveStorageHaveAllStats)
            e.liveStorageHaveAllStats = e.liveStatsStandInReady && Live_PrepareLocalStats_NotRetail();
    }

    static void Live_Log_Raw(string text) => LuiCodSeam.Print(text);

    // The leave hook 00561780 (the Demonware disconnect): back to the local sign-in state, the engine net layer removed.
    static void Live_DisconnectArm_NotRetail()
    {
        var e = E;
        if (T6RetailWire.Enabled)
            T6RetailStats.Reset();   // the read stats belong to the connection
        if (T6RetailWire.Enabled)
            T6RetailOnlineData.Reset();   // the publisher files are read again after the next connect
        Live_SaveLocalStats_NotRetail(true);
        if (e.liveSignInState == 2)
            e.liveSignInState = 1;
        e.demonwareLobbyConnected = false;
        e.liveStorageHaveAllStats = false;
        e.connectionPumpBusy = false;
        EngineSession_DropAll_NotRetail();     // O3: the engine sessions of the connection are left, the matchmaking info is inactive
        Live_DetachLayer_NotRetail();
    }

    static void Live_DetachLayer_NotRetail()
    {
        var e = E;
        var link = e.liveOnline_notRetail;
        if (link?.Layer == null)
            return;
        link.Layer.Dispose();
        link.Layer = null;
        e.DwNet = new LocalOnlyDwNetLayer();
        M.W32(g_dwNetStatus, 0);   // the next dwNetStart(false) starts the LAN net again
    }

    // Live_IsSignedInToLive_desc (0064eec0) feeds the remote party members' re-registration (0059e300, run by 006fa530 when signed in
    // to Live): it only has work for members that are not local. NOT RETAIL for the remote ones (the party packet handlers, O4a).
    static void Live_ReRegisterRemoteMembers_desc(uint party)
    {
        // 0059e300 [recomp cl_online_services_frame.cpp CL_Client_OnlinePartyRegistration]: it is the MET-PLAYERS list (the recent players: every status-3 member that is not the local
        // player, has a gamertag and is not a friend is added, every metPlayerListUpdateInterval), a Demonware profile feature, NOT the session registration (that is
        // PartyHost_ReRegisterRemoteMembers over the engine session, Party.PacketsHost.cs). NOT RETAIL: the port keeps no met-players list, so there is nothing to record.
        _ = party;
    }
}


internal static partial class LuiCodParty
{
    static bool s_connectivityPrevious;

    // ---------------------------------------------------------------------------------------------------------------
    // Live_GetConnectivityInformation(controller, out mask, outputDebugInfo): the client's check at t6mp 0083efb0 [t6mp-runtime via the recomp team].
    // Bits and their producers in the port:
    //   0x1 not a guest (optional): set.                          0x2 connected to Live = connection state 10.
    //   0x4 connected to Demonware = signed in and the lobby service connected = demonwareLobbyConnected (the engine connection).
    //   0x8 has stats (LiveStorage_DoWeHaveAllStats) = liveStorageHaveAllStats (the local stats file).   0x10 MP privileges (optional): the seam's.
    //   0x20 networking: g_dwNetStatus == 6 (the engine net layer started online).
    //   0x40 FFOTD retrieved / 0x100 FFOTD valid (FFOTD, online WAD, minimum version): NOT RETAIL, there is no FFOTD service: set once connected.
    //   0x80 playlists = s_havePlaylists: the authored playlists are loaded (O2a, Playlists.cs HavePlaylists).
    //   0x200 time synced (s_UTCSynced, LiveStorage_SyncTime after the lobby connects): NOT RETAIL, the machine's UTC clock is the time: set once connected.
    //   0x400 contracts (optional) and 0x2000 Elite (optional): NOT RETAIL, set once connected.
    //   0x800 leagues (s_haveLeagues; MP only): NOT RETAIL, no league service: set once connected.
    //   0x1000 geo location (getUserGeoLocationData after the lobby connects): NOT RETAIL, none: set once connected.
    //   0x40000 not VAC banned (ISteamApps BIsVACBanned false) = the host's SteamApps_BIsVACBanned_desc.
    // Required: 0x41bee (MP); Zombies lacks only 0x800 (leagues): 0x413ee. (0x10000, the signed stats keys, is optional on the client; the dedicated
    // server's 0x51bee, which the port used before, required it.)
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool Live_GetConnectivityInformation_NotRetail(int controller, out int mask, bool outputDebugInfo)
    {
        var e = E;
        mask = 1;
        if (controller != 0)
            return false;
        bool zombies = e.ModeProfile.IsZombies || (e.sessionModeState & 0x10) != 0;
        int required = zombies ? 0x413ee : 0x41bee;
        bool connected = e.liveConnectionState == 10;
        if (connected)
        {
            mask |= 2;
            if (e.demonwareLobbyConnected)
                mask |= 4;
        }
        if (M.I32(g_dwNetStatus) == 6)
            mask |= 0x20;
        if (e.liveStorageHaveAllStats)
            mask |= 8;
        mask |= 0x10;
        if (connected && e.demonwareLobbyConnected)
        {
            mask |= 0x40 | 0x100 | 0x200 | 0x400 | 0x1000 | 0x2000;
            if (!zombies)
                mask |= 0x800;
            if (LuiCodPlaylists.Ui() is { Playlists.HavePlaylists: true })
                mask |= 0x80;
        }
        if (!e.SteamApps_BIsVACBanned_desc())
            mask |= 0x40000;
        bool ok = (mask & required) == required;
        if (outputDebugInfo && (!ok || s_connectivityPrevious != ok))
        {
            s_connectivityPrevious = ok;
            LuiCodSeam.Print($"Can play online (controller: {controller}): {(ok ? "true" : "false")} (connectivity 0x{mask:x}, required 0x{required:x})\n");
        }
        return ok;
    }
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // Console command "initiateDemonWareConnect" (t6mp 004f7350; the front end issues it at boot). The retail body is not read here
    // (evidence C: the name and the boot-time call); it asks the Live user for a (re)connection to Demonware. NOT RETAIL: it starts or
    // restarts the Live connection state machine on the engine's online services: a failed / waiting / offline connection (states 0, 11,
    // 12) returns to state 1 with the failure count and retry time cleared (as xsigninlive's reset does, LiveSignIn.cs); a connection in
    // progress (1, 8, 9) or up (10) is left alone. Without a logged-on platform user nothing happens (state 12 stays, no error popup).
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_InitiateConnect_NotRetail()
    {
        var e = E;
        e.steamUserLoggedOn = e.SteamUser.LoggedOn;
        if (!e.steamUserLoggedOn)
            return;
        if (e.liveConnectionState is 0 or 11 or 0xc)
        {
            e.liveUserData1018_desc = 0;
            e.liveUserData101c_desc = 0;
            e.liveConnectionState = 1;
        }
    }
}

internal static partial class LuiCodParty
{
    // The Steam DLC-ownership verification state (t6mp byte 0301e424, read by 00515050): retail's state machine (009229b0) queries the Steam user's owned DLC
    // after sign-in and sets it once the verification finished. NOT RETAIL: the ownership is the host's Steam client (IT6SteamUser: the platform user /
    // the installed DLC zones, ContentPacks.cs) and the verification is immediate: done while the Live user is signed in online with a logged-on Steam user.
    internal static bool Live_DlcOwnershipCheckDone_NotRetail() => E.liveSignInState == 2 && E.steamUserLoggedOn;
}
