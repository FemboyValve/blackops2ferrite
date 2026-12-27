using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's party system (party.obj / partyhost.obj / live_sessions / com_tasks of t6mp), transcribed from the
// decrypted t6mp image: every function carries its t6mp address; the dedicated server's recovered bodies (the
// reference's Engine/Modules party.obj, partyhost.obj, live_sessions_dw.obj) and its client port (commits 2fc5060,
// 2a8f157, 71c953a, 126db83: cl_party_pc, lui_cod_party_awake_mp.cpp, lui_cod_lobby_*.cpp) name the fields and are
// the evidence only where t6mp's body is CEG-encrypted (said at the call).
//
// MEMORY. The party state lives at its retail addresses in the LUI VM's address space (HksMemory), so every
// transcription reads and writes the offsets the disassembly shows: g_lobbyData 012a7000 and g_partyData 012b2308
// (PartyData, 0xb308 bytes apart), s_migrateClientData 012bd810 / s_migrateHostData 012bda10, the three sessions
// (0x798 bytes: the game lobby's 02f5d830, g_partySession 02f5dfc8, g_partyPresenceSession 02f5e760), the session
// task callback slots 02f5a928 (0x20 x 8), the deleted-session table 02f5aa70 (0x7a0 each), the rich-presence table
// 02f5a460, s_partyProber 012be3c8 (.data pointer 00d4a5f8), and TaskManager2's pools 029fbe78..02a0fac8. Pointers
// stored in them are retail addresses (a party's session pointer is 02f5d830, a task's definition 00c8aae8, ...).
//
// PartyData offsets used (t6mp; the engine's PartyData_s equals them up to +0x9590, see Party_*.cs banners):
//   +0 session, +4 presenceSession, +0x208 + i * 0x148 partyMembers[18], +0x6798 + i * 0xe8 memberLeagueData,
//   +0x7a80 subparties (0x14c each), +0x9324 subpartyCount, +0x9328 lobbyBans (0x100), +0x9430 currentHost
//   (+0x9434 port, +0x943c localNetID, +0x9444 sessionInfo 0x3d, +0x9490 lastPacketTime, +0x9494 lastPacketSentTime,
//   +0x9498 numPrivateSlots, +0x949c numPublicSlots, +0x94a0 hostNum, +0x94a8 challenge, +0x94ac isDedicated),
//   +0x94b0 potentialHost (0x80), +0x9530 hostData (0x30: +0x9530 / +0x9534 times, +0x9538 stateSequenceNumber,
//   +0x953c expectedPlayers, +0x9540 vetoPassTime, +0x9544 uiState, +0x9558 votePossible, +0x9559 preloadingMap,
//   +0x955a firstLobby, +0x955b migrateAfterRound, +0x955c stopAfterRound, +0x955d readyToStart, +0x955e
//   initialAckComplete), +0x9564 mergeData.lastSessionSearch, +0x9568 mergeData.dedicatedState, +0x9578
//   localPlayerFlags[0], +0x957c lastMemberUpdateTime[0], +0x9580 memberUpdateInterval[0], +0x9584 areWeHost,
//   +0x9588 joiningAnotherParty, +0x958c inParty, +0x9590 party_systemActive, +0x9594 veto, +0x9598
//   enteringStartReadyState, +0x9599 ready, +0x959c wagerTime, +0x95a4 teamBased, +0x95a8 demoFileId (8), +0x95b0
//   demoFileSize, +0x95b6 retryDemoDownload, +0x95c0 the party-privacy profile setting (client only), +0x95c4
//   partyId, +0x95d0 mapPackFlags, +0x9604 gameStartTime, +0x9608 countDownTimeLeft, +0x960c interEndTime, +0x9610
//   partyTimer, +0x9614 restartMatchmakingTimer, +0x9620 lobbyFlags (u8), +0x9624 partyToNotify, +0x9629 rejoining,
//   +0xb2ac lastEntries (8), +0xb2b4 currentEntry, +0xb2c0 lobbyBeginTime, +0xb2c8 soundEvents, +0xb2cc
//   hostChangelist, +0xb2d0 partyStartTimeMs.
// PartyMember (0x148): +0 status, +0x8 lastPacketTime, +0x24 invited, +0x25 headsetPresent, +0x29 isReady, +0x2a
//   isGuest, +0x2b splitscreen, +0x2c connectionType, +0x30 natType, +0x38 player (xuid), +0x40 gamertag[32], +0x60
//   localControllerIndex, +0x64 profile value 0x53, +0x8c clanAbbrev[5], +0x91 clanAbbrev_IsEliteValidated, +0x94
//   codPoints, +0x98 affinityBits, +0x9c platformAddr.netAddr (+0x9c ip, +0xa0 port, +0xa4 type, +0xa8 localNetID),
//   +0xb0 platformAddr xnaddr (0x25), +0xd8 availableMapPackFlags, +0xdc privatePartyId (8), +0xe4 rank, +0xe8
//   prestige, +0xec deaths, +0xf0 / +0xf4 skill, +0xf8 teamInfo.team, +0xfc switchTeam, +0x100 switchTeamTime, +0x108
//   score, +0x10c vetoedMap, +0x110 / +0x114 demo, +0x118 maximumPing, +0x11c specialFlags, +0x120 clanTagFeature,
//   +0x124 voiceConnectivityBits, +0x128 leagueTeamID (8), +0x130 leagueMemberCount, +0x134 searchStartUTC, +0x138
//   uploadBandwidth, +0x13c probation, +0x13d..0x13f recent playlist entries.
// SessionData (0x798): +8 sessionHandle, +9 sessionInfo (0x3d: sessionID +9, hostAddress +0x11, keyExchangeKey
//   +0x36), +0x46 keysGenerated, +0x47 sessionStartCalled, +0x48 sessionNonce (8), +0x50 / +0x54 / +0x58 the slot
//   counts, +0x5c qosListenEnabled, +0x60 + i * 0x48 users[18] (+0 registered, +1 talking, +0x28 ...), +0x5b8
//   sessionCreateController, +0x5c0, +0x5c4, +0x5c8 (0x1c8).
// ============================================================================
internal static partial class LuiCodParty
{
    static HksMemory M => HksVm.Current.Memory;
    static LuiCodEngine E => LuiCodEngine.Current;
    static Dvars D => Dvars.Current;

    // ---- addresses (t6mp) ------------------------------------------------------------------------------------------

    public const uint g_lobbyData = 0x012a7000;
    public const uint g_partyData = 0x012b2308;
    const uint PartyBlockStart = 0x012a7000;
    const uint PartyBlockEnd = 0x012bdc28;               // g_partyData + 0xb308 .. s_migrateHostData + 0x1b8, 012bdbe8 + 0x3d
    public const uint s_migrateClientData = 0x012bd810;  // 0x1e0
    public const uint s_migrateHostData = 0x012bda10;    // 0x1b8
    public const uint s_deletedSessionInfo = 0x012bdbe8; // Session_DeleteSession's last session info (0x3d)
    public const uint g_dontUpdateTeamsHack = 0x012bd654;
    public const uint g_lobbyBans = 0x012b0328;          // g_lobbyData.lobbyBans (0x100)

    public const uint s_partyProber = 0x012be3c8;        // *(00d4a5f8)
    // sizeof(PartyProber) == 8288 (recomp Engine/Checks/pdb_layout_checks.cpp:21372; struct Engine/Include/ghidra_types.h:51877): 50 hosts (0x1db0), the scalars, echoHost, the
    // agree / disagree times, hostAddr ... retryCount (+0x1f5c) and errorMessage[256] at +0x1f60 (the dump's 00578960 strncpy's into prober + 8032).
    const uint PartyProberSize = 0x2060;

    public const uint g_lobbySession = 0x02f5d830;
    public const uint g_partySession = 0x02f5dfc8;
    public const uint g_partyPresenceSession = 0x02f5e760;
    public const uint SessionSize = 0x798;
    public const uint s_sessionCallbackSlots = 0x02f5a928;   // 0x20 x {u8 silentFail, u8 inUse, pad, u32 session}
    public const uint s_deletedSessions = 0x02f5aa70;        // 4 x 0x7a0: {u8 used, pad, SessionData copy}
    public const uint s_richPresence = 0x02f5a460;           // per controller 0x14: {u32 context, u8 properties[15]} + 02f5a474 dirty
    public const uint s_presence = 0x02f5a4d0;               // s_presenceData.presence
    const uint SessionBlockStart = 0x02f5a460;
    const uint SessionBlockEnd = 0x02f5eef8;

    // TaskManager2 (com_tasks.obj): the payload pool (0x2000 units of 8 bytes, a header dword pair each), its rover and
    // the frame counters, the 0x100 TaskRecords (0x3c each), the in-progress list head and the free list.
    public const uint s_taskPayloadPool = 0x029fbe78;
    public const uint s_taskPayloadRover = 0x02a0be78;
    public const uint s_taskFrame = 0x02a0be7c;
    public const uint s_taskNextId = 0x02a0be80;
    public const uint s_taskFrameDepth = 0x02a0be84;
    public const uint s_taskRecords = 0x02a0be88;
    public const uint s_taskListHead = 0x02a0fa88;
    public const uint s_taskFreeList = 0x02a0fac4;
    const uint TaskBlockStart = 0x029fbe78;
    const uint TaskBlockEnd = 0x02a0fac8;

    // dwNetStatus (00d4ba90, .data initial 2) and the NAT type (01046918).
    public const uint g_dwNetStatus = 0x00d4ba90;
    public const uint g_natType = 0x01046918;

    /// <summary>Maps the party system's .data / .bss at their t6mp addresses (idempotent) and runs the statements of
    /// the boot functions that set them before anything reads them: TaskManager2_Init (006793c0, WinMain 0055d808) and
    /// Party_Init's (0055d990, from Live_Init) non-dvar statements. The boot catalog replays Party_Init's registrations
    /// (DvarCatalog.g.cs); nothing reads the party state between WinMain and Live_Init, so running them at the host's
    /// creation is the same state. Runs inside the host's Enter() (the VM's memory is current).</summary>
    public static void Party_MapGlobals(HksMemory mem)
    {
        if (mem.IsMapped(PartyBlockStart, 4))
            return;
        mem.Map(PartyBlockStart, PartyBlockEnd - PartyBlockStart, "t6mp .bss 012a7000 g_lobbyData / g_partyData / s_migrate*");
        mem.Map(s_partyProber, PartyProberSize, "t6mp .bss 012be3c8 s_partyProber");
        mem.Map(SessionBlockStart, SessionBlockEnd - SessionBlockStart, "t6mp .bss 02f5a460 sessions / presence");
        mem.Map(TaskBlockStart, TaskBlockEnd - TaskBlockStart, "t6mp .bss 029fbe78 TaskManager2");
        mem.Map(g_dwNetStatus, 4, "t6mp .data 00d4ba90 dwNetStatus");
        mem.W32(g_dwNetStatus, 2);
        mem.Map(g_natType, 4, "t6mp .data 01046918 g_natType");
        UserDataCache_Map_desc(mem);
        mem.Map(s_voicePeers, 36 * 0x870, "t6mp .bss 02b31788 voice peers");
        // holdrand (irand 0056b250 / flrand 006d2690): .data 00d631f8 = 0x89abcdef until G_InitGame's seed (004a0ac0).
        mem.Map(g_irandSeed, 4, "t6mp .data 00d631f8 holdrand");
        mem.W32(g_irandSeed, 0x89abcdef);
        TaskManager2_Init();
        Party_Init_State();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0055d990: Party_Init's non-dvar statements, in order: 00670b00 (PartyMigrate_Init: dvars only); the two
    // 0x28-byte clears (012b22e0, 012a6fd8: zero already); the two memsets of 0055d9f9 / 0055da0a (zero); 012a6ed4 = 0
    // and the 0x10-byte free-list links 012a6ae4..012a6ec4 (the party's pending message pool, not part of this map:
    // nothing on the offline path reads it); 012a6edc = 012a6ad8; g_lobbyData.session = 02f5d830, g_lobbyData.partyId
    // (+0x95c4) = 0, g_lobbyData.partyToNotify (+0x9624) = &g_partyData; the 0055da64 memset (zero); g_partyData.session
    // = 02f5dfc8, g_partyData.partyId = 1; 012a6fd0 (8 bytes) = 0, the recent playlist entries 012a69c0..c2 = 0,
    // 012a6ef4 = 0 and 012a6f18 + i * 4 = i (i < 0x12). The rest registers dvars.
    // g_lobbyData.presenceSession / g_partyData.presenceSession stay 0 (no Party_Init statement writes them).
    // ---------------------------------------------------------------------------------------------------------------
    static void Party_Init_State()
    {
        M.W32(g_lobbyData + 0x0, g_lobbySession);
        M.W32(g_lobbyData + 0x95c4, 0);
        M.W32(g_lobbyData + 0x9624, g_partyData);
        M.W32(g_partyData + 0x0, g_partySession);
        M.W32(g_partyData + 0x95c4, 1);
    }

    // ---- recent playlist entries and party globals outside the map (C# state, t6mp addresses) ----------------------

    /// <summary>party_recentPlaylistEntries (012a69c0, 3 bytes) and party_mostRecentPlaylistEntryIndex (012a6ef4).</summary>
    public static readonly byte[] party_recentPlaylistEntries = new byte[3];
    public static int party_mostRecentPlaylistEntryIndex;

    // ---- small readers (t6mp 0048c410 / 0048fad0 / 0050ef60 ...) ---------------------------------------------------

    /// <summary>t6mp 0048c410: Party_IsRunning: party_systemActive (+0x9590) == 1.</summary>
    public static bool Party_IsRunning(uint party) => M.I32(party + 0x9590) == 1;

    /// <summary>t6mp 0048fad0 (descriptive Party_IsRunningInParty): party_systemActive == 1 and inParty (+0x958c).</summary>
    public static bool Party_IsRunningInParty(uint party) => M.I32(party + 0x9590) == 1 && M.I32(party + 0x958c) != 0;

    /// <summary>t6mp 0050ef60 (descriptive Party_AreWeHost): party_systemActive == 1, areWeHost (+0x9584), inParty.</summary>
    public static bool Party_AreWeHost(uint party) =>
        M.I32(party + 0x9590) == 1 && M.I32(party + 0x9584) != 0 && M.I32(party + 0x958c) != 0;

    /// <summary>The address of partyMembers[i].</summary>
    public static uint Member(uint party, int i) => party + 0x208 + (uint)i * 0x148;

    public static uint PartySession(uint party) => M.U32(party + 0x0);
    public static int PartyId(uint party) => M.I32(party + 0x95c4);
    public static byte LobbyFlags(uint party) => M.U8(party + 0x9620);
    public static int HostNum(uint party) => M.I32(party + 0x94a0);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0056b180: Party_CountMembersEvenIfInactive(party): 0 unless inParty; else the members with status >= 3 and
    // specialFlags (+0x11c) bit 1 (value 2) clear (the 18 slots unrolled 3 x 6).
    // ---------------------------------------------------------------------------------------------------------------
    public static int Party_CountMembersEvenIfInactive(uint party)
    {
        if (M.I32(party + 0x958c) == 0)
            return 0;
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 3 && (M.U8(member + 0x11c) & 2) == 0)
                ++count;
        }
        return count;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0067f340 (descriptive Party_CountLocalMembers): 0 unless inParty (+0x958c); else the members with status >= 3
    // whose player (+0x38) is a Live user's xuid (005d0f40: s_winUserData 03051ca8, one 0x1070-byte record on PC).
    // ---------------------------------------------------------------------------------------------------------------
    public static int Party_CountLocalMembers_desc(uint party)
    {
        if (M.I32(party + 0x958c) == 0)
            return 0;
        int count = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            ulong xuid = M.U32(member + 0x38) | (ulong)M.U32(member + 0x3c) << 32;
            if (xuid == E.liveXuid && M.U8(member) >= 3)
                ++count;
        }
        return count;
    }

    /// <summary>t6mp 004cfde0: party_systemActive == 0 -> 0, else Party_CountMembersEvenIfInactive.</summary>
    public static int Party_CountMembersIfActive_desc(uint party) =>
        M.I32(party + 0x9590) == 0 ? 0 : Party_CountMembersEvenIfInactive(party);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00673f60: Party_FindMemberByXUID(party, xuid): the first member with status >= 2 and player (+0x38) == xuid;
    // -1 when none.
    // ---------------------------------------------------------------------------------------------------------------
    public static int Party_FindMemberByXUID(uint party, ulong xuid)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint member = Member(party, i);
            if (M.U8(member) >= 2 && M.U32(member + 0x38) == (uint)xuid && M.U32(member + 0x3c) == (uint)(xuid >> 32))
                return i;
        }
        return -1;
    }

    /// <summary>t6mp 006d37b0: the member's platformAddr.netAddr.type (+0xa4) == 2 (NA_LOOPBACK).</summary>
    public static bool Party_MemberIsLocal_desc(uint member) => M.I32(member + 0xa4) == 2;

    /// <summary>t6mp 00548cf0 (descriptive): the running party we are in: the game lobby when 0048fad0(lobby), else the
    /// party when 0048fad0(party), else 0 (NULL).</summary>
    public static uint Party_GetRunningInParty_desc()
    {
        if (Party_IsRunningInParty(g_lobbyData))
            return g_lobbyData;
        if (Party_IsRunningInParty(g_partyData))
            return g_partyData;
        return 0;
    }

    // ---- session-mode / game-mode tests ----------------------------------------------------------------------------

    /// <summary>t6mp 0064a740: Com_SessionMode_IsMode (sSessionModeState 02562ac4).</summary>
    internal static bool SessionModeIsMode(int mode) => (E.sessionModeState & (1 << (mode & 0x1f))) != 0;

    /// <summary>t6mp 005b44c0: Com_GameMode_IsMode (sGameModeState 02560890).</summary>
    internal static bool GameModeIsMode(int mode) => (E.gameModeState & (1 << (mode & 0x1f))) != 0;

    /// <summary>t6mp 0040ca80: Live_IsOnlineModeEnabled: session-mode bit 2 set and bit 3 clear.</summary>
    public static bool Live_IsOnlineModeEnabled() => (E.sessionModeState & 4) != 0 && (E.sessionModeState & 8) == 0;

    /// <summary>t6mp 004ebd70 (descriptive): sGameModeState != 0.</summary>
    static bool GameModeIsSet_desc() => E.gameModeState != 0;

    // ---- dvars (the retail dvar pointers, found by name) -------------------------------------------------------------

    internal static Dvar Dv(ReadOnlySpan<byte> name) =>
        D.Dvar_FindVar(name) ?? throw new InvalidOperationException($"dvar {System.Text.Encoding.Latin1.GetString(name)} is not registered");

    internal static bool DvarBool(ReadOnlySpan<byte> name) => Dvars.Dvar_GetBool(Dv(name));
    internal static int DvarInt(ReadOnlySpan<byte> name) => Dvars.Dvar_GetInt(Dv(name));

    /// <summary>t6mp 0059d510: Dvar_SetBool(dvar, value) (Dvar_SetBoolFromSource, DVAR_SOURCE_INTERNAL).</summary>
    static void SetBool(ReadOnlySpan<byte> name, bool value) => D.Dvar_SetBool(Dv(name), value);

    /// <summary>t6mp 004100c0 -> 00413900(dvar, value, 0): Dvar_SetIntFromSource(dvar, value, DVAR_SOURCE_INTERNAL).</summary>
    static void SetInt(ReadOnlySpan<byte> name, int value) => D.Dvar_SetIntFromSource(Dv(name), value, DvarSetSource.Internal);

    /// <summary>t6mp 0047f0a0: Dvar_SetString(dvar, value).</summary>
    static void SetString(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value) => D.Dvar_SetStringFromSource(Dv(name), value);

    /// <summary>The NUL-terminated bytes at an address.</summary>
    static ReadOnlySpan<byte> MemCStr(uint address)
    {
        int n = 0;
        while (M.U8(address + (uint)n) != 0)
            ++n;
        return M.Bytes(address, n);
    }

    /// <summary>I_strncpyz into VM memory.</summary>
    static void MemStrncpyz(uint dest, ReadOnlySpan<byte> src, int size)
    {
        int n = Math.Min(src.Length, size - 1);
        int i = 0;
        for (; i < n && src[i] != 0; ++i)
            M.W8(dest + (uint)i, src[i]);
        M.W8(dest + (uint)i, 0);
    }

    /// <summary>memset(address, 0, size) (00a72f50).</summary>
    static void MemZero(uint address, int size) => M.Fill(address, 0, size);

    /// <summary>memcpy / rep movs (non-overlapping).</summary>
    static void MemCopy(uint dest, uint src, int size) => M.Copy(dest, src, size);

    internal static int Now() => TestClock?.Invoke() ?? Sys_Milliseconds();
}
