using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Live rich presence the client publishes to Demonware: what a friend's client reads to show us as joinable. Port of the recomp commit 2cbd09a
// ("Add Demonware rich presence publishing", Game/Client/src/PC/cl_party_pc/cl_live_frame.cpp: CL_Live_PresenceFrame_desc / CL_Live_PublishPresence_desc /
// CL_Live_AreWeJoinable_desc / CL_dwSetRichPresence_desc), against the retail chain verified at runtime (dump addresses of the installed Steam t6mp, the
// "dump" address space the recomp uses; the port's t6mp image addresses of the other functions are named where this file touches them):
//
//   00873960  the Live frame, Demonware-connected arm   -> 00850480 (controller 0) -> CL_Client_OnlineServicesFrame
//   00850480  every 5000 ms: context 14 = Live_AreWeJoinable (00870df0, forInvite 0, &reason), then 0084fdb0
//   0084fdb0  connectionState 10, the table dirty (02e7c9f4) and no task_PresenceSet (00b39ef0: category 2, no callbacks) running: copy the 20 byte
//             context table (02e7c9e0) into the bdRichPresenceInfo (+5, m_count 20), print "Setting presence for controller %d", dwSetRichPresence
//             (005a1850) -> bdLobbyService::getRichPresence (009e6130) -> bdRichPresenceService::setInfo (009e8c40: task buffer 0x6a, initTaskBuffer
//             (0x44, 1), writeUInt64(0), writeBlob(info + 5, count), startTask), then the dirty byte is cleared. The task completes in about 200 ms.
//   008503a0  Live init: the table cleared, context 1 = 0, context 0 = msg_ProtocolNetfieldChecksum, timer 0, publishing enabled.
//   00870df0  Live_AreWeJoinable(forInvite, &reason), the client body of the session-flag test with the party privacy.
//
// The context table is the port's existing one (Party.Session.cs Live_SetRichPresence_desc, t6mp 006fc740: s_richPresence 02f5a460 + 0x14 per controller,
// the dirty byte 02f5a474 right after controller 0's row): ctx0 dword = the protocol hash, ctx1..15 bytes (ctx1 presence state, ctx5 gametype index,
// ctx6 map index, ctx14 joinable). The engine side is the Presence context call (OnlineServices.Presence.SetContextAsync, routed with Storage: the
// DEMONWARE platform, which publishes it as bdRichPresenceService::setInfo, the ONE Demonware write the plugin sends, owner decision 2026-12-04).
//
// NOT RETAIL (each marked where it happens): the retail context setters (008507b0 gametype, 00850890 map) run at map load and are reconstructed by the
// recomp as a mirror at the 5 s tick, which the port copies; the port also derives the in-game presence from ui_mapname / ui_gametype at the tick because
// nothing here calls Live_SetCurrentMapname / Live_SetGametype; a publish with no signed-in engine online facade is skipped (retail's dwSetRichPresence
// returns no task and clears the dirty byte).
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>008503a0 ran: the table was set up and publishing is enabled (02e7ca68).</summary>
    public bool richPresenceEnabled;

    /// <summary>The time of the last 5 s tick (02e7ca64), CL_Party_Milliseconds.</summary>
    public int richPresenceLastTime;

    /// <summary>s_presenceData.map (mapRichPresenceInfo index, Live_SetCurrentMapname) and s_presenceData.gametype (the gametypeRichPresenceInfo context, Live_SetGametype).</summary>
    public int richPresenceMapIndex, richPresenceGametypeContext;

    /// <summary>The task_PresenceSet task in flight (00b39ef0, one per controller); null or done = none.</summary>
    public T6OnlineOp? presenceSetTask;
}

internal static partial class LuiCodParty
{
    /// <summary>The period of the presence frame (00850480: 5000 ms).</summary>
    internal const int RichPresenceIntervalMs = 5000;

    /// <summary>The size of the context table row the bdRichPresenceInfo carries (m_count).</summary>
    internal const int RichPresenceBytes = 20;

    /// <summary>e_JoinRejectionReason (recomp ghidra_types.h).</summary>
    internal const int ReasonNone = 0, ReasonPartyPrivacyClosed = 1, ReasonPartyPrivacyInviteOnly = 2, ReasonPartyPrivacyFriendOnly = 3, ReasonSystemlinkLobby = 4;

    const uint RichPresenceDirtyByte = 0x02f5a474;                        // 02f5a460 + 0x14: right after controller 0's row (dump 02e7c9f4)

    // dump 00ab7e60 gametypeRichPresenceInfo[24] (the names in table order; the 24th entry is the empty terminator). The recomp's mirror publishes the INDEX as context 5.
    static readonly string[] s_gametypeRichPresence =
    [
        "dm", "tdm", "dom", "sd", "sab", "ctf", "koth", "hq", "twar", "dem", "oic", "sas", "gun", "shrp", "tdef", "conf", "hack", "res",
        "zclassic", "zstandard", "zgrief", "zcleansed", "oneflag",
    ];

    // ---------------------------------------------------------------------------------------------------------------
    // dump 008503a0: Live init for the presence: the table cleared, context 1 = 0, context 0 = msg_ProtocolNetfieldChecksum, timer 0, enabled.
    // NOT RETAIL: the port has no Live_Init call at the right time, so the setup runs at the first presence frame; the table is zero from boot and already
    // holds the presence writes since (clearing it there would drop them), so it is not cleared. The protocol hash comes from the game assembly's module
    // initialiser; a source that is not registered yet leaves context 0 at 0 and the tick sets it when the source appears.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Live_RichPresenceInit_desc()
    {
        var e = E;
        Live_RichPresenceSetProtocolHash();
        e.richPresenceLastTime = 0;
        e.richPresenceEnabled = true;
        e.presenceSetTask = null;
        e.richPresenceMapIndex = 0;
        e.richPresenceGametypeContext = 0;
    }

    static void Live_RichPresenceSetProtocolHash()
    {
        if (T6PartyRetail.ProtocolNetFieldChecksum is { } hash)
            Live_SetRichPresence_desc(0, 0, unchecked((int)hash));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 007d87e0 / 007d85c0 (recomp live_presence_win.cpp Live_SetCurrentMapname / Live_SetGametype), with xblive_loggedin: the map index and the presence
    // (1 in Multiplayer, 6 for zclassic and 9 for the other Zombies modes) / the gametype context.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Live_SetCurrentMapname_desc(ReadOnlySpan<byte> mapname)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        int presence = 1;
        if ((E.sessionModeState & 0x10) != 0)
        {
            string gametype = DvarText("ui_gametype");
            presence = string.Equals(gametype, "zclassic", StringComparison.OrdinalIgnoreCase) ? 6 : 9;
        }
        int index = LuiCodHost.Live_GetMapIndex_desc(mapname);
        if (index == -1)
            return;                                                           // retail prints "Unknown map!  We must add %s to live_presence_win.cpp!"
        M.W32(s_presence, presence);
        E.richPresenceMapIndex = index;
    }

    internal static void Live_SetGametype_desc(string gametype)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        // The recomp reads the table entry's context; the context of entry i is not recoverable without the image, so the INDEX is the context (the recomp's own
        // mirror publishes the index as context 5, and a lookup by context there finds entry i with context == i).
        int index = Array.FindIndex(s_gametypeRichPresence, name => string.Equals(name, gametype, StringComparison.Ordinal));
        if (index >= 0)
            E.richPresenceGametypeContext = index;                           // an unknown gametype only warns in retail
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 00870df0 (recomp cl_live_frame.cpp CL_Live_AreWeJoinable_desc): Live_AreWeJoinable(forInvite, &reason). The party / lobby session flags (SessionData
    // +0x58 dyn.flags: bit 8 / 9 closed to joins, bit 10 not joinable outside a party), the party privacy (PartyData +0x95c0: g_partyData's setting while a party
    // runs, g_lobbyData's when the session mode has bits 4 and 8), the system-link lobby and the session id (all zero: not joinable). Privacy 2 (invite only)
    // refuses with reason 2 unless the request is an invite; privacy 3 refuses with reason 1 always.
    // NOT RETAIL: g_serverSession (the dedicated session of a hosting process) is not modelled by the client port: its flags and session id are zero, so
    // outside a party and a lobby the answer is false (retail's own zero session id test).
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool Live_AreWeJoinable_desc(bool forInvite, out int reason)
    {
        reason = ReasonNone;
        int privacy = 0;
        bool joinable;
        bool partyActive = Party_IsRunningInParty(g_partyData);                 // 00561050: party_systemActive == 1 && inParty != 0
        uint session;
        if (partyActive)
        {
            privacy = M.I32(g_partyData + 0x95c0);                              // g_partyPrivacy_t6mp_desc[1], 012bb8c8
            session = M.U32(g_partyData);
            uint flags = M.U32(session + 0x58);
            joinable = ((~(flags >> 8) | ~(flags >> 9)) & 1) != 0;
        }
        else if (M.I32(g_lobbyData + 0x958c) == 0)                              // g_lobbyData.inParty == 0
        {
            session = 0;                                                        // g_serverSession: not modelled (flags 0, session id 0)
            joinable = false;
        }
        else
        {
            if ((E.sessionModeState & 4) != 0 && (E.sessionModeState & 8) != 0)
                privacy = M.I32(g_lobbyData + 0x95c0);                          // g_partyPrivacy_t6mp_desc[0], 012b05c0
            session = M.U32(g_lobbyData);
            if (E.demoPlaying)
                joinable = false;
            else
            {
                uint flags = M.U32(session + 0x58);
                joinable = (flags & 0x100) == 0 || (flags & 0x200) == 0;
                if (M.I32(g_lobbyData + 0x9590) == 0)                           // g_lobbyData.party_systemActive
                    joinable = joinable && (flags & 0x400) == 0;
            }
        }
        if (joinable)
        {
            if (privacy == 2)
            {
                if (!forInvite)
                {
                    reason = ReasonPartyPrivacyInviteOnly;
                    joinable = false;
                }
            }
            else if (privacy == 3)
            {
                reason = ReasonPartyPrivacyClosed;
                joinable = false;
            }
        }
        if ((E.sessionModeState & 2) != 0)
        {
            joinable = false;
            reason = ReasonSystemlinkLobby;
        }
        // The session id must not be all zero (retail tests the 8 bytes twice: inline and with bdSecurityID::operator==).
        bool zeroId = true;
        if (session != 0)
            for (uint i = 0; i < 8; ++i)
                zeroId = zeroId && M.U8(session + 9 + i) == 0;
        return !zeroId && joinable;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 0084fdb0: Live_PublishPresence(controller). Only with connection state 10, the dirty byte set and no task_PresenceSet in flight: the 20 byte row is
    // copied, "Setting presence for controller %d" printed, the table sent (dwSetRichPresence 005a1850) and the dirty byte cleared. The in-flight check is
    // TaskManager2_TaskGetInProgressForController(task_PresenceSet, controller): one publish at a time.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Live_PublishPresence_desc(int controller)
    {
        var e = E;
        if (e.liveConnectionState != 10 || M.U8(RichPresenceDirtyByte) == 0 || e.presenceSetTask is { IsDone: false })
            return;
        var online = EngineSession_Online();
        if (online == null)
            return;                                                             // NOT RETAIL: no engine facade (retail's dwSetRichPresence would find no lobby); the dirty byte stays set
        var context = M.Bytes(s_richPresence + (uint)controller * 0x14, RichPresenceBytes).ToArray();
        LuiCodSeam.Print($"Setting presence for controller {controller}\n");
        e.presenceSetTask = online.PublishPresenceContext(context);             // dwSetRichPresence 005a1850 -> setInfo 009e8c40 (the engine's Presence context call)
        M.W8(RichPresenceDirtyByte, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // dump 00850480: the presence frame (controller 0), from the Live frame's Demonware-connected arm. Every 5000 ms: the setters' context writes (mirrored,
    // see the header), context 14 = Live_AreWeJoinable(forInvite 0), then Live_PublishPresence.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void Live_PresenceFrame_desc(int controller)
    {
        var e = E;
        if (!e.richPresenceEnabled)
            Live_RichPresenceInit_desc();
        int now = PNow();
        if (now < e.richPresenceLastTime + RichPresenceIntervalMs)
            return;
        e.richPresenceLastTime = now;
        if (M.I32(s_richPresence) == 0)
            Live_RichPresenceSetProtocolHash();                                 // NOT RETAIL: the hash source registered after the init
        RichPresence_MirrorSetters_NotRetail(controller);
        bool joinable = Live_AreWeJoinable_desc(false, out _);
        Live_SetRichPresence_desc(controller, 14, joinable ? 1 : 0);
        Live_PublishPresence_desc(controller);
    }

    // The recomp's reconstruction of the setters (008507b0 context 5 = the gametype index, 00850890 context 6 = the map index and context 1 = the presence
    // state): s_presenceData is mirrored into the table at the tick. NOT RETAIL placement: the port derives s_presenceData from the running map first (nothing
    // calls Live_SetCurrentMapname / Live_SetGametype at map load).
    static void RichPresence_MirrorSetters_NotRetail(int controller)
    {
        var e = E;
        if ((e.clientUIActiveFlags >> 5 & 1) != 0)
        {
            string map = DvarText("ui_mapname");
            if (map.Length != 0)
            {
                Live_SetCurrentMapname_desc(System.Text.Encoding.Latin1.GetBytes(map));
                Live_SetGametype_desc(DvarText("ui_gametype"));
            }
        }
        Live_SetRichPresence_desc(controller, 1, M.I32(s_presence));
        Live_SetRichPresence_desc(controller, 5, e.richPresenceGametypeContext);
        Live_SetRichPresence_desc(controller, 6, e.richPresenceMapIndex);
    }
}
