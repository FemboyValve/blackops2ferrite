using System.Globalization;
using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O7: the match start of a public online lobby (Docs/T6OnlinePlan.md section 17): the "go" party packet, the host's network request for its listen server, and the
// client's connect. Evidence tags: Party.PacketsCore.cs.
//
//   Host   PartyHost_StartMatch (t6mp 006981c0, Party.Frame.cs) -> PartyHost_SendGo (t6mp 006bdb80; the recomp's 00501400 + 00501300) to every remote member with status >= 3:
//          "<partyId>go <playlistId> <entry> <private> <wager> <league> <map> <gametype>", sent TWICE (PartyHost_SendGo_Internal's loop of 2) -> Party_Sleep -> the sv map
//          preload (007f4e50) -> Party_RunFrame's `map` command -> the game's listen server boots. The go also records the members in T6OnlineMatch: the game module serves
//          them over the engine's connections (T6ListenServer.EnableNetworkOnPlatform) when that server starts.
//   Client PartyClient_HandleGoMsg (t6mp 0056a4e0, recomp 004f64d0): game modes from the flags, the playlist rules of the entry (online), CL_ConnectFromParty (004e2d20)
//          to the host, Party_Sleep, PartyClient_MarkPacketReceived, Party_ResetReportedConnStates.
//
// NOT RETAIL: the go carries no connection target, as retail's: retail's client reads the host's XSESSION_INFO (currentHost.sessionInfo, the Demonware address + key) and
// connects to its netadr; the port connects to the platform user the go's packet came from (the party channel authenticates it), as `connect <PLATFORM>:<id>`
// (LOCAL:<hex> / STEAM:<id>) over the engine's connections (E2). The host's accept policy is the explicit member list of the go (AllowUser), not the session membership.
// ============================================================================

/// <summary>What the party code hands the game module about the match it is starting (the game module reads it when the listen server boots).</summary>
internal static class T6OnlineMatch
{
    static readonly List<OnlineUserId> s_members = [];
    static bool s_hostRequested;

    /// <summary>A public online lobby started its match with remote members: the listen server must also serve them over the platform.</summary>
    public static bool HostRequested => s_hostRequested;

    /// <summary>Starts a new request (PartyHost_StartMatch begins).</summary>
    public static void Reset()
    {
        s_members.Clear();
        s_hostRequested = false;
    }

    /// <summary>A remote member the host sent a go to.</summary>
    public static void AddRemoteMember(OnlineUserId user)
    {
        if (!s_members.Contains(user))
            s_members.Add(user);
        s_hostRequested = true;
    }

    /// <summary>NOT RETAIL: this process joined the host's match through a party go (the lobby sleeps meanwhile). The host ending the match (EXE_MATCHENDED / EXE_SERVERKILLED) is then the normal return to the lobby, not an error to show.</summary>
    public static bool ClientJoinedFromGo { get; set; }

    /// <summary>The game module's listen server boots: true once per request, with the members the go went to.</summary>
    public static bool TakeHostRequest(out OnlineUserId[] members)
    {
        members = s_hostRequested ? s_members.ToArray() : [];
        bool had = s_hostRequested;
        Reset();
        return had;
    }

    /// <summary>The text form of a platform user in the `connect` command, the ONE definition (T6PlatformAddress.Format / TryParse delegate here): "STEAM:<decimal steam id>" (the 8 id bytes as a little-endian
    /// integer, how a SteamID64 is written), every other platform "<NAME>:<hex of the id BYTES in order>" (LOCAL:656D0126174EC2FE is the id whose bytes are 65 6D 01 ...). It is built from the bytes the engine
    /// reports, never from <see cref="OnlineUserId.Text"/> (a platform's display text may order the digits differently), so Format then TryParse returns the identical id bytes.</summary>
    public static string Endpoint(OnlineUserId user) =>
        user.Platform + ":" + (user.Platform == "STEAM" && user.TryGetUInt64(out ulong steam) ? steam.ToString(CultureInfo.InvariantCulture) : Convert.ToHexString(user.GetBytes()));

    /// <summary>The inverse of <see cref="Endpoint"/>: false for a text that is not a platform name, a colon and a valid id (STEAM: a non-zero decimal; others an even number of hex digits, 1..47 bytes).</summary>
    public static bool TryParseEndpoint(string text, out OnlineUserId user)
    {
        user = default;
        text = text.Trim();
        int colon = text.IndexOf(':');
        if (colon < 2 || colon == text.Length - 1)
            return false;
        string platform = text[..colon].ToUpperInvariant();
        string id = text[(colon + 1)..];
        if (platform == "STEAM")
        {
            if (!ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong steam) || steam == 0)
                return false;
            Span<byte> raw = stackalloc byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(raw, steam);
            user = new OnlineUserId(platform, raw, id);
            return true;
        }
        if (id.Length is 0 or > 94 || id.Length % 2 != 0 || !id.All(char.IsAsciiHexDigit))
            return false;
        user = new OnlineUserId(platform, Convert.FromHexString(id));
        return user.IsValid;
    }
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 006bdb80, recomp 00501400 / 00501300] PartyHost_SendGo(party, slot, mapname, gametype): the message is va("%igo %i %i %i %i %i %s %s", partyId, s_playlistId,
    // lastEntries[currentEntry], sGameModeState bit 1 (private match), bit 3 (wager), bit 6 (league), mapname, gametype); PartyHost_SendGo_Internal sends it to the member's
    // address twice (a loop of two NET_OutOfBandPrint).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyHost_SendGo_desc(uint party, int slot, ReadOnlySpan<byte> mapname, ReadOnlySpan<byte> gametype)
    {
        int playlistId = LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId;
        int entry = M.U8(party + 0xb2ac + M.U32(party + 0xb2b4));
        string text = string.Create(CultureInfo.InvariantCulture,
            $"go {playlistId} {entry} {(GameModeIsMode(1) ? 1 : 0)} {(GameModeIsMode(3) ? 1 : 0)} {(GameModeIsMode(6) ? 1 : 0)} {Encoding.Latin1.GetString(mapname)} {Encoding.Latin1.GetString(gametype)}");
        byte[] address = PartyNet_MemberAddress(party, slot);
        PartyNet_Send(party, address, text, default, 2);
        // NOT RETAIL: the member is served over the platform; the user the go's address names is the one the game's connection accepts.
        var datagram = PN.Datagram;
        if (datagram != null && datagram.TryUserOf(address, out OnlineUserId user))
            T6OnlineMatch.AddRemoteMember(user);
        PartyNet_Log($"Sent go to member {slot}: {text}");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // [t6mp 0056a4e0, recomp 004f64d0] PartyClient_HandleGoMsg ("go"). argv: 1 playlistId, 2 entry (0xff: none), 3 private match, 4 wager, 5 league, 6 map, 7 gametype.
    // party_systemActive must be 1 ("Ignoring stray go message"); in party; from the host (Party_PacketIsFromHost): PartyProber_Clear; game modes 1 / 6 / 3 set from the flags; in
    // a public online game s_playlistId = argv 1, Playlist_RunRules(entry) unless 0xff, Party_CheckPlaylistRules, the display names, the recent playlist ring; the host's session info
    // (all-zero id: "Received Go Message but currentHost sessionID is all zeroes") -> CL_ConnectFromParty(controller, hostInfo, addr), Party_Sleep, PartyClient_MarkPacketReceived,
    // the voice connectivity bits (voice: none in the port), Party_ResetReportedConnStates.
    // The retail check of "Local mapname is %s but ui_mapname is %s" first sets ui_mapname to the go's map.
    // NOT RETAIL: the goResumeTime guard (a go within a moment of the last party resume) is not kept; the connection target is the host's platform user (see the banner); the
    // gametype of the go is also applied to ui_gametype (retail's party state carries it before the go).
    // ---------------------------------------------------------------------------------------------------------------
    static void PartyClient_GoReceived(uint party, int controller, byte[] from, string[] argv)
    {
        if (M.I32(party + 0x9590) != 1)
        {
            PartyNet_Log("Ignoring stray go message");
            return;
        }
        int playlistId = PartyNet_Atoi(PartyNet_Arg(argv, 1));
        int entry = PartyNet_Atoi(PartyNet_Arg(argv, 2));
        int isPrivate = PartyNet_Atoi(PartyNet_Arg(argv, 3));
        int wager = PartyNet_Atoi(PartyNet_Arg(argv, 4));
        int league = PartyNet_Atoi(PartyNet_Arg(argv, 5));
        string map = PartyNet_Arg(argv, 6);
        string gametype = PartyNet_Arg(argv, 7);
        PartyNet_Log($"Received party go message for controller {controller}: playlist {playlistId} entry {entry} map '{map}' gametype '{gametype}'");
        byte[] mapBytes = Encoding.Latin1.GetBytes(map);
        if (!Dvars.Dvar_GetString(Dv("ui_mapname"u8)).SequenceEqual((ReadOnlySpan<byte>)mapBytes))
        {
            PartyNet_Log($"PartyClient_HandleGoMsg: Local mapname is {Encoding.Latin1.GetString(Dvars.Dvar_GetString(Dv("ui_mapname"u8)))} but ui_mapname is {map}");
            SetString("ui_mapname"u8, mapBytes);
        }
        if (gametype.Length != 0 && !Dvars.Dvar_GetString(Dv("ui_gametype"u8)).SequenceEqual((ReadOnlySpan<byte>)Encoding.Latin1.GetBytes(gametype)))
            SetString("ui_gametype"u8, Encoding.Latin1.GetBytes(gametype));      // NOT RETAIL (see the banner)
        if (M.I32(party + 0x958c) == 0)
        {
            PartyNet_Log("Ignoring stray go message");
            return;
        }
        if (Com_LocalClients_GetUsedControllerCount_desc() > DvarInt("party_maxlocalplayers"u8))
        {
            Lui.Lui.Com_Error(1, "EXE_ERR_MAX_LOCAL_PLAYERS");
            return;
        }
        if (!Party_PacketIsFromHost(party, from))
            return;
        PartyProber_Reset_desc(s_partyProber);
        SetGameMode(1, isPrivate > 0);
        SetGameMode(6, league > 0);
        SetGameMode(3, wager > 0);
        if (SessionModeIsMode(2))                                                  // Com_SessionMode_IsPublicOnlineGame
        {
            LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId = playlistId;
            if (entry != 0xff && !Playlist_RunRules(controller, entry))
                return;
            if (!Party_CheckPlaylistRules_desc(controller))
                return;
            Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
            Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
            party_mostRecentPlaylistEntryIndex = (party_mostRecentPlaylistEntryIndex + 1) % 3;
            party_recentPlaylistEntries[party_mostRecentPlaylistEntryIndex] = (byte)(entry + 1);
        }
        string endpoint;
        if (T6RetailWire.Enabled)
        {
            // Retail: CL_ConnectFromParty(controller, hostInfo, addr) connects to currentHost.sessionInfo (the XSESSION_INFO the join registered), not to whoever sent the go.
            // "Received Go Message but currentHost sessionID is all zeroes" when there is none. The recorded host is the game host peer of the session joined at ASSOCIATING.
            if (PM.CurrentHostUser is not { } currentHost)
            {
                PartyNet_Log("Received Go Message but currentHost sessionID is all zeroes");
                return;
            }
            endpoint = T6OnlineMatch.Endpoint(currentHost);
        }
        else
        {
            var datagram = PN.Datagram;
            if (datagram == null || !datagram.TryUserOf(from, out OnlineUserId hostUser))
            {
                PartyNet_Log("Received Go Message but the host's platform user is unknown");
                return;
            }
            endpoint = T6OnlineMatch.Endpoint(hostUser);
        }
        PartyNet_Log($"Go from the host: connecting to {endpoint}");
        if (T6RetailWire.Enabled && DvarBoolOr("useMapPreloading", true))
        {
            // CL_ConnectFromParty 005525a0 (recomp cl_main.cpp:700-703): under !sv_running && useMapPreloading the client starts the map's zones (CL_Client_PartyPreloadMap_desc,
            // dump 005524d0), THEN connects in the same call: the load runs on the database thread while the handshake goes on, and CL_ParseGamestate finds the configStrings
            // table (retail DB_FindXAssetHeader waits on the load in progress). Waiting for the load before connecting never ended (the party frame is asleep after the go), and the
            // preload's level hand-over only waits for the connection (WalkingCharacter: no listen server boots without the map command).
            PartyNet_Log($"Go: preloading '{map}' ({Encoding.Latin1.GetString(Dvars.Dvar_GetString(Dv("ui_gametype"u8)))}) before the connect (CL_Client_PartyPreloadMap 005524d0)");
            Client.CL_Client_PartyPreloadMap(mapBytes, Encoding.Latin1.GetBytes(gametype.Length != 0 ? gametype : Encoding.Latin1.GetString(Dvars.Dvar_GetString(Dv("ui_gametype"u8)))));
            PartyNet_Log("Go: the preload started; connecting");
        }
        PartyGo_ConnectFromParty(endpoint);
        Party_Sleep(party);
        PartyClient_MarkPacketReceived(party);
        for (uint slot = 0x012a7228; slot < 0x012a8938; slot += 0x148)             // Party_ResetReportedConnStates 005d4640
            M.W32(slot, 0);
    }

    /// <summary>The go's connect once the preload (retail wire) has finished: called each Live frame; connects when no zones are loading.</summary>
    static void PartyRetail_GoFrame()
    {
        if (PM.PendingGoEndpoint is not { } endpoint || Client.DB_LoadingAssets())
            return;
        PM.PendingGoEndpoint = null;
        PartyGo_ConnectFromParty(endpoint);
    }

    // CL_ConnectFromParty 004e2d20: the same connect `connect <endpoint>` runs (LuiCodHost.Connect.cs).
    static void PartyGo_ConnectFromParty(string endpoint)
    {
        var commands = E.ServerCommands ?? throw new HksTrapException(0x004e2d20, "CL_ConnectFromParty: the host has no server command owner");
        try
        {
            T6OnlineMatch.ClientJoinedFromGo = true;
            commands.CL_ConnectFromParty(endpoint);
            PartyNet_Log($"CL_ConnectFromParty returned (connection state {Client.ConnectionState})");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            PartyNet_Log($"CL_ConnectFromParty threw {error.GetType().Name}: {error.Message}");
            throw;
        }
    }

    /// <summary>Com_GameMode_SetMode(mode, value) (00402a30): bit <paramref name="mode"/> of sGameModeState.</summary>
    static void SetGameMode(int mode, bool value) =>
        E.gameModeState = value ? E.gameModeState | (1 << mode) : E.gameModeState & ~(1 << mode);

    /// <summary>
    /// PartyMigrate_RequestFindBestHost (t6mp 0054b7f0) NOT RETAIL: a documented no-op while host migration is disabled (plan O8): the post-match lobby of a host that left is
    /// the party client's "host timed out" path (PartyClient_HostTimedOut), which ends the party with "@XBOXLIVE_PARTYENDED".
    /// </summary>
    static void PartyMigrate_RequestFindBestHost_NotRetail() =>
        PartyNet_Log("PartyMigrate_RequestFindBestHost: host migration is disabled (O8); staying in the lobby");
}
