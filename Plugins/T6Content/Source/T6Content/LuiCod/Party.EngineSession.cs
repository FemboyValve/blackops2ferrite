using System.Security.Cryptography;
using System.Text;
using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O3, the memory half (Docs/T6OnlinePlan.md section 11): the retail session tasks completing on the engine's online sessions.
// The pure half (settings, attributes, visibility, presence) is PartySessions.cs.
//
// What retail did and what replaces it (NOT RETAIL: Demonware's matchmaking session):
//   XSessionCreate matchmaking arm (t6mp 00592140 -> 0066da30; the recomp's body is Session_StartHost_Platform_DW 007db170 [recomp-unproven])
//       -> XSessionCreate_MatchmakingArm_NotRetail: the MatchMakingInfo statements of 007db170, then the createHostSession task over
//          IT6Online.CreateSession.
//   createHostSession / modifySession / findSessions / qosProbe (remote tasks, trap 00475900 in TaskManager2_TaskFrame)
//       -> engine tasks: the definition's Work polls the IT6Online calls the task started; the retail success / failure callbacks run.
//   Session_DeleteSession's DW delete (007da360 [recomp-unproven]), the QoS listener (007da410 / 007da460 [recomp-unproven]), Session_WaitOnSessionTasks /
//       Session_CleanUpSearches findSessions arms -> leave the engine session / flags / waits that never block on the engine's poll.
//   the periodic matchmaking-info update (t6mp 0056d3f0 [R], timer 00473430) -> Session_Modify (007da870 [recomp-unproven]) -> SetSessionAttributes /
//       SetSessionVisibility.
// Kind (decision D1): g_lobbySession -> Match; g_partySession / g_partyPresenceSession -> Party.
// Blocking: the engine completes calls in its frame poll, so a wait on an engine task that was not already done when it started
// returns at once (retail's session_nonblocking behaviour); the in-process fake completes inline and keeps retail's blocking waits.
// ============================================================================

/// <summary>The IT6Online calls one engine task polls (the stand-in for the bdRemoteTask at TaskRecord +0x2c).</summary>
internal sealed class EngineTaskState
{
    public readonly List<T6OnlineOp> Ops = new();
    /// <summary>The SessionData the task works on.</summary>
    public uint Session;
    /// <summary>Every call was already done when the task started: waits may block (they complete without the engine's poll).</summary>
    public bool Inline;
    /// <summary>No online service / kind: the task fails at its first frame.</summary>
    public bool Unavailable;
    public string Why = "";
    /// <summary>The first failed call.</summary>
    public OnlineResult Failure;
    public T6OnlineOp<IReadOnlyList<T6OnlineSession>>? Find;
    public bool Abandoned;
    /// <summary>The bdRemoteTask reference was released (ReleaseRemote, Party.Tasks.Remote.cs).</summary>
    public bool Released;
}

/// <summary>The engine side of the party system's sessions, per <see cref="LuiCodEngine"/>.</summary>
internal sealed class PartyEngineState
{
    public IT6Online? Online;
    public T6PartySessions? Sessions;
    public readonly Dictionary<uint, EngineTaskState> Tasks = new();
    /// <summary>The SessionData g_matchmakingInfo's active (+0x174) session belongs to (retail has one DW session).</summary>
    public uint MatchmakingSession;
    /// <summary>playlist_versionNum / the playlist file hash for Live_SetPlaylistVersion (set by the playlist owner, O2b).</summary>
    public uint PlaylistVersion;
    /// <summary>The last findSessions task's results (O6's prober searches through T6MatchSearch / IT6Online.FindSessions directly; this task path stays for the retail task bookkeeping).</summary>
    public IReadOnlyList<T6OnlineSession>? FindResults;
    /// <summary>The last qosProbe task's estimates, one per requested location (null: not estimable).</summary>
    public TimeSpan?[]? QosResults;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the party system's engine sessions and the engine tasks' call lists.</summary>
    public readonly PartyEngineState partyEngine_notRetail = new();
}

internal static partial class LuiCodParty
{
    static PartyEngineState PE => E.partyEngine_notRetail;

    // ---- helpers ----------------------------------------------------------------------------------------------------------

    static string DvarTextOrEmpty(string name)
    {
        var dvar = D.Dvar_FindVar(name);
        if (dvar == null)
            return "";
        var bytes = Dvars.Dvar_GetString(dvar);
        int end = bytes.IndexOf((byte)0);
        if (end >= 0)
            bytes = bytes[..end];
        return Encoding.Latin1.GetString(bytes);
    }

    static int DvarIntOr(string name, int fallback)
    {
        var dvar = D.Dvar_FindVar(name);
        return dvar == null ? fallback : Dvars.Dvar_GetInt(dvar);
    }

    static bool DvarBoolOr(string name, bool fallback)
    {
        var dvar = D.Dvar_FindVar(name);
        return dvar == null ? fallback : Dvars.Dvar_GetBool(dvar);
    }

    /// <summary>The online facade a session task may use: a signed-in user while the Live connection is up (state 10).</summary>
    static IT6Online? EngineSession_Online()
    {
        var online = E.liveOnline_notRetail?.Online ?? T6Online.Current;
        if (online == null || online.SignInState != SignInState.SignedIn || E.liveConnectionState != 10)
            return null;
        return online;
    }

    /// <summary>The engine kind of a retail SessionData (D1), null for a session the engine does not mirror.</summary>
    static OnlineSessionKind? EngineSession_KindOf(uint session) =>
        session == g_lobbySession ? OnlineSessionKind.Match
        : session == g_partySession || session == g_partyPresenceSession ? OnlineSessionKind.Party
        : null;

    static uint EngineSession_PartyOf(OnlineSessionKind kind) => kind == OnlineSessionKind.Match ? g_lobbyData : g_partyData;

    /// <summary>
    /// The coordinator of the current online facade (created on demand when <paramref name="create"/>); one over a facade that is gone is
    /// disposed (its sessions leave). The awake flags are seeded from the party memory.
    /// </summary>
    static T6PartySessions? EngineSession_Coordinator(bool create)
    {
        var pe = PE;
        var online = EngineSession_Online();
        if (pe.Sessions != null && !ReferenceEquals(pe.Online, online))
        {
            pe.Sessions.Dispose();
            pe.Sessions = null;
            pe.Online = null;
        }
        if (pe.Sessions == null && create && online != null)
        {
            pe.Online = online;
            pe.Sessions = new T6PartySessions(online);
            pe.Sessions.SetAwake(OnlineSessionKind.Party, Party_IsRunning(g_partyData));
            pe.Sessions.SetAwake(OnlineSessionKind.Match, Party_IsRunning(g_lobbyData));
        }
        return pe.Sessions;
    }

    /// <summary>The engine session mirroring <paramref name="session"/> (null: none, or the kind's slot holds another).</summary>
    static T6PartySession? EngineSession_Binding(uint session)
    {
        if (EngineSession_KindOf(session) is not { } kind)
            return null;
        return PE.Sessions?.Get(kind);
    }

    // ---- the MatchMakingInfo / QoS payload snapshot -----------------------------------------------------------------------

    /// <summary>
    /// Reads what retail published into <see cref="T6SessionInfo"/>: the MatchMakingInfo object g_matchmakingInfo (field offsets from the
    /// the recomp's MatchMakingInfo struct (Engine/Include/ghidra_types.h) [recomp-unproven]: +0x13c server type, +0x140 show in matchmaking, +0x144 netcode, +0x148 map packs, +0x14c playlist version, +0x150
    /// playlist number, +0x154 is empty, +0x158 team size max, +0x15c skill, +0x160..+0x16c geo) and the QoS payload of Session_BuildQoSPayload
    /// (007d8a00 [recomp-unproven]: slots free = max players - members clamped at 0, max local players, allow guests, match ending soon, challenging).
    /// </summary>
    static T6SessionInfo EngineSession_BuildInfo(uint session, OnlineSessionKind kind, IT6Online online)
    {
        uint info = E.matchmakingInfo;
        uint party = EngineSession_PartyOf(kind);
        bool zombies = (E.sessionModeState & 0x10) != 0;
        int maxPlayers = DvarIntOr("party_maxplayers", M.I32(session + 0x54) + M.I32(session + 0x50));
        bool joining;
        try { joining = RenderHostConnectionState() == 5; }          // the host's CA_CHALLENGING (LuiCodHost.Connect.cs)
        catch (InvalidOperationException) { joining = false; }
        return new T6SessionInfo
        {
            ServerType = M.I32(info + 0x13c),
            ShowInMatchmaking = M.I32(info + 0x140) != 0,
            NetcodeVersion = M.I32(info + 0x144),
            MapPacks = M.I32(info + 0x148),
            PlaylistVersion = M.U32(info + 0x14c),
            PlaylistNumber = M.I32(info + 0x150),
            IsEmpty = M.I32(info + 0x154) != 0,
            TeamSizeMax = M.I32(info + 0x158),
            Skill = M.F32(info + 0x15c),
            Geo1 = M.I32(info + 0x160),
            Geo2 = M.I32(info + 0x164),
            Geo3 = M.I32(info + 0x168),
            Geo4 = M.I32(info + 0x16c),
            SlotsFree = Math.Max(maxPlayers - Party_CountMembersEvenIfInactive(party), 0),
            MaxLocalPlayers = DvarIntOr("party_maxlocalplayers", 1),
            AllowGuests = DvarBoolOr("party_allowguests", false),
            MatchEndingSoon = DvarBoolOr("xblive_matchEndingSoon", false),
            Joining = joining,
            Map = DvarTextOrEmpty("ui_mapname"),
            Gametype = DvarTextOrEmpty("ui_gametype"),
            ZmLocation = zombies ? DvarTextOrEmpty("ui_zm_mapstartlocation") : "",
            ZmGroup = zombies ? DvarTextOrEmpty("ui_zm_gamemodegroup") : "",
            PingLocation = online.LocalPingLocation,
            LobbyState = M.U8(party + 0x9620),
        };
    }

    // ---- Live_SetPlaylistVersion / Live_SetPlaylistNum (recomp 007d84d0 / 007d8530 [recomp-unproven]) -----------------------------------

    /// <summary>
    /// Recomp 007d84d0 Live_SetPlaylistVersion(controller): connected (here: the Live connection state 10) -> Live_SetGeographicalRegion
    /// (007d8420: the geo tiers; NOT RETAIL: the engine has no geolocation service, the tiers stay as they are) and the playlist version
    /// into g_matchmakingInfo +0x14c, dirty (+0x170) when it changed. The value is the playlist file hash the playlist owner stored
    /// (<see cref="PartyEngineState.PlaylistVersion"/>); 0 leaves the field alone.
    /// </summary>
    public static void Live_SetPlaylistVersion_NotRetail(int controller)
    {
        _ = controller;
        uint info = E.matchmakingInfo;
        uint version = PE.PlaylistVersion;
        if (info == 0 || E.liveConnectionState != 10 || version == 0 || M.U32(info + 0x14c) == version)
            return;
        LuiCodSeam.Print($"Setting playlist version to {(int)version} for controller {controller}\n");
        M.W32(info + 0x14c, version);
        M.W32(info + 0x170, 1);
    }

    /// <summary>Recomp 007d8530 Live_SetPlaylistNum(controller, playlistNum): with xblive_loggedin, +0x150 = playlistNum (+1000 in Zombies), dirty on change.</summary>
    public static void Live_SetPlaylistNum_NotRetail(int controller, int playlistNum)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        int value = (E.sessionModeState & 0x10) != 0 ? playlistNum + 1000 : playlistNum;
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x150) == value)
            return;
        LuiCodSeam.Print($"Setting playlistId to {playlistNum} for controller {controller}\n");
        M.W32(info + 0x150, value);
        M.W32(info + 0x170, 1);
    }

    // ---- XSessionCreate's matchmaking arm ---------------------------------------------------------------------------------

    /// <summary>
    /// The matchmaking arm of XSessionCreate (t6mp 00592140 -> 0066da30, trap 0066da49). Server Session_StartHost_Platform_DW (007db170
    /// [recomp-unproven]) with flags &amp; 8: a fresh security id (8 bytes) and key (16) (bdSecurityKeyMap::initKey) into the MatchMakingInfo (+0x120 /
    /// +0x128), the slot counts (+0x110 max players = private + public, +0x114 players = 0; [I]: the recovery named both `_padding_`), netcode
    /// 0x82b, show in matchmaking 1, Live_SetTeamSizeRange(public slots), SKILL = Party_GetPartyAverageSkill (not transcribed: 0 here),
    /// then dwCreateSession(task) -- NOT RETAIL: the engine session create.
    /// </summary>
    static void XSessionCreate_MatchmakingArm_NotRetail(uint session, int flags, int numPrivateSlots, int numPublicSlots, int controller,
                                                        uint task)
    {
        _ = controller;
        uint info = E.matchmakingInfo;
        Span<byte> id = stackalloc byte[8];
        Span<byte> key = stackalloc byte[16];
        RandomNumberGenerator.Fill(id);
        RandomNumberGenerator.Fill(key);
        LuiCodSeam.Print($"Calling dwCreateSession (session {session:x8}) with flags {flags}, {numPublicSlots} public and {numPrivateSlots} private slots\n");
        M.W32(info + 0x110, numPrivateSlots + numPublicSlots);
        M.W32(info + 0x114, 0);
        M.Write(info + 0x120, id);
        M.Write(info + 0x128, key);
        M.W32(info + 0x144, 0x82b);
        M.W32(info + 0x140, 1);
        Live_SetTeamSizeRange(numPublicSlots);
        M.WF32(info + 0x15c, 0.0f);

        var state = new EngineTaskState { Session = session };
        PE.Tasks[task] = state;
        var online = EngineSession_Online();
        var kind = EngineSession_KindOf(session);
        var coordinator = online != null && kind != null ? EngineSession_Coordinator(true) : null;
        if (online == null || kind is not { } k || coordinator == null)
        {
            state.Unavailable = true;
            state.Why = online == null ? "no signed-in online service" : "the session has no engine kind";
        }
        else
        {
            var binding = EngineSession_Ensure(coordinator, session, k, flags, numPrivateSlots + numPublicSlots, online);
            state.Ops.Add(binding.CreateOp);
            state.Inline = binding.CreateOp.IsDone;
        }
        TaskManager2_StartLocalTask_desc(task);
    }

    /// <summary>The kind's engine session: the one already created (or still being created) alongside, else a new one.</summary>
    static T6PartySession EngineSession_Ensure(T6PartySessions coordinator, uint session, OnlineSessionKind kind, int flags, int slots, IT6Online online)
    {
        if (coordinator.Get(kind) is { Left: false, IsFailed: false } existing)
            return existing;
        var description = new T6SessionDescription
        {
            Kind = kind,
            Zombies = (E.sessionModeState & 0x10) != 0,
            MaxMembers = Math.Max(slots, 1),
            SessionFlags = flags,
            JoinInProgressAllowed = DvarBoolOr("party_joinInProgressAllowed", true),
            Name = kind == OnlineSessionKind.Match ? "lobby" : "party",
            PublicMatchmaking = kind == OnlineSessionKind.Match && Live_IsOnlineModeEnabled() && (GameModeIsMode(0) || GameModeIsMode(6)),
        };
        return coordinator.Create(description, EngineSession_BuildInfo(session, kind, online));
    }

    /// <summary>
    /// NOT RETAIL (D1): XSessionCreate of a session without flag 8 in an online session mode: the awake party is still the engine's session
    /// of its kind. Created alongside the local createNonMatchmakingSession task; its completion is not waited on (the frame promotes it to the
    /// matchmaking info's active session, <see cref="EngineSession_Frame_NotRetail"/>).
    /// </summary>
    static void XSessionCreate_Alongside_NotRetail(uint session, int flags, int numPrivateSlots, int numPublicSlots)
    {
        if (!Live_IsOnlineModeEnabled() || EngineSession_KindOf(session) is not { } kind || EngineSession_Online() is not { } online)
            return;
        var coordinator = EngineSession_Coordinator(true);
        if (coordinator == null)
            return;
        EngineSession_Ensure(coordinator, session, kind, flags, numPrivateSlots + numPublicSlots, online);
    }

    // ---- the engine tasks ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The Work of an engine task (retail's remote task poll at 00475900 replaced): 0 while a call runs, 1 when every call succeeded
    /// (the success callback runs), 2 when one failed or the service is unavailable (the failure callback).
    /// </summary>
    static int EngineTask_Work(uint task)
    {
        if (!PE.Tasks.TryGetValue(task, out var state) || state.Unavailable)
            return 2;
        foreach (var op in state.Ops)
        {
            if (!op.IsDone)
                return 0;
        }
        foreach (var op in state.Ops)
        {
            if (op.IsFailed)
            {
                state.Failure = op.Result;
                return 2;
            }
        }
        return 1;
    }

    /// <summary>A wait on <paramref name="task"/> may block: not an engine task, or its calls completed inline.</summary>
    static bool EngineTask_BlocksWait(uint task) => !PE.Tasks.TryGetValue(task, out var state) || state.Inline || state.Unavailable;

    /// <summary>The TaskRecord is freed: its call list goes.</summary>
    static void EngineTask_Forget(uint task) => PE.Tasks.Remove(task);

    /// <summary>
    /// The task is cancelled or timed out (retail cancels / releases the bdRemoteTask). The calls cannot be recalled; a create whose session
    /// would arrive later is left by <see cref="T6PartySession.Leave"/>, so the session of a cancelled createHostSession is dropped.
    /// </summary>
    static void EngineTask_Abandon(uint task, TaskDefinition def)
    {
        if (!PE.Tasks.TryGetValue(task, out var state) || state.Abandoned)
            return;
        state.Abandoned = true;
        if (def.Address == task_createHostSession)
            EngineSession_Drop(state.Session);
    }

    /// <summary>Leaves and forgets the engine session mirroring <paramref name="session"/> (no recreation).</summary>
    static void EngineSession_Drop(uint session)
    {
        var binding = EngineSession_Binding(session);
        if (binding != null)
            PE.Sessions?.Delete(binding);
        if (PE.MatchmakingSession == session)
            PE.MatchmakingSession = 0;
    }

    // ---- createHostSession (recomp 007da4c0 / 007da4f0 [recomp-unproven]) ---------------------------------------------------------------------

    /// <summary>
    /// Recomp 007da4f0 Session_CreateHostSessionSuccess. The slot freed (+1 = 0); the session's id (+9, 8) and key (+0x36, 16) from the
    /// MatchMakingInfo (+0x120 / +0x128: the create's answer; here the ones the arm generated), the host address block (+0x11, 37 bytes
    /// from info +0xc) then the local common address serialized over it; dwRegisterSecIDAndKey; g_matchmakingInfo +0x174 (active) = 1;
    /// the "Host called dwCreateSession" print; the stats upload; sessionHandle (+8), keysGenerated (+0x46) = 1, sessionStartCalled (+0x47)
    /// = 0; then PartyHost_StartPartyComplete for an online session (mode bit 4), else when no server runs and a session mode 0 / 1 is
    /// set.
    /// </summary>
    static bool Session_CreateHostSessionSuccess(uint task)
    {
        uint payload = M.U32(task + 0x34);
        M.W8(payload + 1, 0);
        uint info = E.matchmakingInfo;
        uint session = M.U32(payload + 4);
        int controller = M.I32(task + 0xc);
        MemCopy(session + 9, info + 0x120, 8);
        MemCopy(session + 0x36, info + 0x128, 16);
        MemCopy(session + 0x11, info + 0xc, 37);
        byte[]? common = E.DwNet.LocalCommonAddress();
        if (common != null)
            M.Write(session + 0x11, common);
        Span<byte> id = stackalloc byte[8];
        Span<byte> key = stackalloc byte[16];
        for (int i = 0; i < 8; ++i)
            id[i] = M.U8(session + 9 + (uint)i);
        for (int i = 0; i < 16; ++i)
            key[i] = M.U8(session + 0x36 + (uint)i);
        E.DwNet.RegisterSecurityKey(id, key);
        M.W32(info + 0x174, 1);
        PE.MatchmakingSession = session;
        LuiCodSeam.Print($"Host called dwCreateSession and got sessionId {Convert.ToHexString(id)} for session {session:x8}.\n");
        LiveStorage_UploadStats_desc();
        M.W8(session + 8, 1);
        M.W16(session + 0x46, 1);
        if ((E.sessionModeState & 4) != 0)
        {
            PartyHost_StartPartyComplete(controller, session);
        }
        else if (!Session_SkipStartPartyComplete_desc())
        {
            if (SessionModeIsMode(1) || SessionModeIsMode(0))
                PartyHost_StartPartyComplete(controller, session);
        }
        return true;
    }

    /// <summary>
    /// Recomp 007da4c0 Session_CreateHostSessionFailure: the slot freed (+1 = 0); with silentFail (slot +0) only a printed error, else
    /// Live_DelayedComError("EXE_ERROR_CREATING_SESSION"). Always true. NOT RETAIL: the engine session of the failed create is dropped.
    /// </summary>
    static bool Session_CreateHostSessionFailure(uint task)
    {
        uint payload = M.U32(task + 0x34);
        byte silent = M.U8(payload);
        M.W8(payload + 1, 0);
        uint session = M.U32(payload + 4);
        if (PE.Tasks.TryGetValue(task, out var state))
            LuiCodSeam.Print($"EXE_ERROR_CREATING_SESSION: {(state.Unavailable ? state.Why : state.Failure.ToString())}\n");
        EngineSession_Drop(session);
        if (silent != 0)
            return true;
        Live_DelayedComError("EXE_ERROR_CREATING_SESSION"u8);
        return true;
    }

    // ---- Session_Modify (recomp 007da870 [recomp-unproven]) and modifySession (007daa10 / 007da930 [recomp-unproven]) ---------------------------------------

    /// <summary>
    /// Recomp 007da870 Session_Modify(controller, session, flags, publicSlots, privateSlots). Needs a created session (+8) and the active
    /// matchmaking info (+0x174). A modify task already in progress: "Session-modify task already running" and nothing. Else the
    /// modifySession task (payload = the session): dwUpdateSession, or with g_matchmakingInfo +0x17c (recreate) set dwCreateSession; while
    /// it is pending the session's slots / flags are stored. NOT RETAIL: dwUpdateSession is SetSessionAttributes (+ SetSessionVisibility for
    /// a changed privacy), dwCreateSession a new engine session. The info's dirty flag (+0x170) is cleared when the task starts (retail
    /// clears it where the update serializes).
    /// </summary>
    public static void Session_Modify(int controller, uint session, int flags, int publicSlots, int privateSlots)
    {
        uint info = E.matchmakingInfo;
        if (M.U8(session + 8) == 0 || M.I32(info + 0x174) == 0)
            return;
        if (TaskManager2_CountTasksInProgress(task_modifySession) > 0)
        {
            LuiCodSeam.Print("Session-modify task already running\n");
            return;
        }
        LuiCodSeam.Print("Modifying session\n");
        uint task = TaskManager2_CreateTask(task_modifySession, controller, 0, 0);
        if (task == 0)
            return;
        M.W32(task + 0x34, session);
        M.W32(info + 0x170, 0);
        var state = new EngineTaskState { Session = session };
        PE.Tasks[task] = state;
        var online = EngineSession_Online();
        var kind = EngineSession_KindOf(session);
        var coordinator = EngineSession_Coordinator(false);
        if (online == null || kind is not { } k || coordinator == null)
        {
            state.Unavailable = true;
            state.Why = "no signed-in online service or no engine session";
        }
        else if (M.I32(info + 0x17c) != 0)
        {
            // dwCreateSession: the DW session is gone; the engine session is created again.
            coordinator.Delete(k);
            var description = new T6SessionDescription
            {
                Kind = k,
                Zombies = (E.sessionModeState & 0x10) != 0,
                MaxMembers = Math.Max(publicSlots + privateSlots, 1),
                SessionFlags = flags,
                JoinInProgressAllowed = DvarBoolOr("party_joinInProgressAllowed", true),
                Name = k == OnlineSessionKind.Match ? "lobby" : "party",
                PublicMatchmaking = k == OnlineSessionKind.Match && Live_IsOnlineModeEnabled() && (GameModeIsMode(0) || GameModeIsMode(6)),
            };
            var created = coordinator.Create(description, EngineSession_BuildInfo(session, k, online));
            state.Ops.Add(created.CreateOp);
        }
        else if (coordinator.Get(k) is { } binding)
        {
            foreach (var op in binding.Modify(EngineSession_BuildInfo(session, k, online), T6SessionMapping.PrivacyFromFlags(flags)))
                state.Ops.Add(op);
        }
        else
        {
            state.Unavailable = true;
            state.Why = "the session has no engine session";
        }
        state.Inline = state.Ops.TrueForAll(op => op.IsDone);
        TaskManager2_StartLocalTask_desc(task);
        M.W32(session + 0x50, privateSlots);
        M.W32(session + 0x54, publicSlots);
        M.W32(session + 0x58, flags);
    }

    /// <summary>
    /// Recomp 007daa10 Session_ModifySessionSuccess: recreate (+0x17c) = 0; "Session modify complete."; in an online session mode the
    /// session's party re-adds its players (Party_ReAddAllPlayers 004ef760) and a hosted game lobby raises PartyHost_GamestateChanged.
    /// </summary>
    static bool Session_ModifySessionSuccess(uint task)
    {
        M.W32(E.matchmakingInfo + 0x17c, 0);
        uint session = M.U32(task + 0x34);
        LuiCodSeam.Print("Session modify complete.\n");
        if ((E.sessionModeState & 4) == 0)
            return true;
        if (session == M.U32(g_lobbyData))
            Party_ReAddAllPlayers_desc(g_lobbyData);
        else if (session == M.U32(g_partyData) || session == M.U32(g_partyData + 4))
            Party_ReAddAllPlayers_desc(g_partyData);
        if (Party_AreWeHost(g_lobbyData))
            PartyHost_GamestateChanged(g_lobbyData);
        return true;
    }

    /// <summary>
    /// Recomp 004ef760 Party_ReAddAllPlayers (-> _Internal 004ef620): the online party re-registers its members in its session(s). The members
    /// that are the local user are already registered (the sessions are never recreated under them); a remote member needs the
    /// party packets' registration (O4a).
    /// </summary>
    static void Party_ReAddAllPlayers_desc(uint party)
    {
        if (Party_CountMembersEvenIfInactive(party) > Party_CountLocalMembers_desc(party))
            PartyHost_ReRegisterRemoteMembers(party);      // O4a: 004ef760 -> 004ef620 [S names]: the remote members register in the session(s) again
    }

    /// <summary>
    /// Recomp 007da930 Session_ModifySessionFailure (the error code is the engine call's: NotFound is retail's BD_NO_ENTRY_TO_UPDATE, the
    /// session is gone). No code: true. NotFound: print, recreate (+0x17c) + 1. Another error: with recreate 0 only the error is printed;
    /// above 2 "too many times" and Live_DelayedComError("PLATFORM_DEMONWARE_DISCONNECT"); else print and recreate + 1. The info is dirty
    /// again while it is active.
    /// </summary>
    static bool Session_ModifySessionFailure(uint task)
    {
        LuiCodSeam.Print("Session modify failed\n");
        if (!PE.Tasks.TryGetValue(task, out var state) || state.Failure.Code == OnlineResultCode.Ok)
            return true;
        uint info = E.matchmakingInfo;
        int recreate = M.I32(info + 0x17c);
        if (state.Failure.Code == OnlineResultCode.NotFound)
        {
            LuiCodSeam.Print("session modify failed as the session no longer exists. Will try to recreate it.\n");
            M.W32(info + 0x17c, recreate + 1);
        }
        else if (recreate < 1)
        {
            LuiCodSeam.Print($"session modify error {state.Failure.Code}\n");
        }
        else if (recreate > 2)
        {
            LuiCodSeam.Print("session modify/create failed too many times.\n");
            Live_DelayedComError("PLATFORM_DEMONWARE_DISCONNECT"u8);
        }
        else
        {
            LuiCodSeam.Print("session modify/create failed. Will try to recreate it.\n");
            M.W32(info + 0x17c, recreate + 1);
        }
        if (M.I32(info + 0x174) != 0)
            M.W32(info + 0x170, 1);
        return true;
    }

    // ---- the periodic matchmaking-info update (t6mp 0056d3f0 [R]) -----------------------------------------------------------------

    /// <summary>
    /// Replaces the trap 0056d3f0 ("the modify task") behind the 3 s / 180 s timer (00473430): Session_Modify for the session of the running
    /// party that has an engine session (the game lobby first). The session's flags and slots are the ones it was started with.
    /// </summary>
    static void Live_MatchmakingInfoUpdate_NotRetail()
    {
        foreach (uint session in new[] { g_lobbySession, g_partySession, g_partyPresenceSession })
        {
            if (EngineSession_KindOf(session) is not { } kind || !Party_IsRunning(EngineSession_PartyOf(kind)))
                continue;
            if (EngineSession_Binding(session) == null || M.U8(session + 8) == 0)
                continue;
            Session_Modify(0, session, M.I32(session + 0x58), M.I32(session + 0x54), M.I32(session + 0x50));
            return;
        }
    }

    /// <summary>The Live frame's per-frame engine step: the presence follows sessions that finished creating.</summary>
    static void EngineSession_Frame_NotRetail()
    {
        PartyPrivate_Frame();       // O5: invites, join intents, the friends cache (Party.Private.cs)
        PartyMatch_EngineFrame_NotRetail();     // O6: the joined lobby's engine session, mergeData.timeSinceLastJoin (Party.Matchmaking.cs)
        var coordinator = EngineSession_Coordinator(false);
        if (coordinator == null)
            return;
        coordinator.Frame();
        // A session created alongside (no flag 8) becomes the matchmaking info's active session once its engine session exists and the
        // local session is created (+8): the periodic update (3 s / 180 s) then modifies it. Recomp 007da4f0 sets +0x174 where the
        // matchmaking session's create completes.
        uint info = E.matchmakingInfo;
        if (info == 0 || M.I32(info + 0x174) != 0)
            return;
        foreach (uint session in new[] { g_lobbySession, g_partySession, g_partyPresenceSession })
        {
            if (EngineSession_KindOf(session) is { } kind && coordinator.Get(kind) is { IsCreated: true } && M.U8(session + 8) != 0)
            {
                M.W32(info + 0x174, 1);
                PE.MatchmakingSession = session;
                return;
            }
        }
    }

    // ---- QoS (recomp 007da410 / 007da460 / 007d8a00 [recomp-unproven]) ----------------------------------------------------------------------------

    /// <summary>
    /// Session_QoSListenStart_Platform (007da410): the QoS listener is armed with Session_BuildQoSPayload's payload and +0x5c
    /// (qosListenEnabled) = 1. NOT RETAIL: the payload IS the session's attributes (slotsfree, maxlocal, guests, endsoon, joining, netcode);
    /// only a session with an engine session advertises, so only it sets +0x5c.
    /// </summary>
    static void Session_QoSListenStart_NotRetail(uint session)
    {
        if (EngineSession_Binding(session) != null)
            M.W8(session + 0x5c, 1);
    }

    /// <summary>Session_QoSListenStop (007da460): "calling XNetQosListen( DISABLE )", +0x5c = 0.</summary>
    static void Session_QoSListenStop_NotRetail(uint session)
    {
        LuiCodSeam.Print($"calling XNetQosListen( DISABLE ) for session {session:x8}\n");
        M.W8(session + 0x5c, 0);
    }

    /// <summary>
    /// t6mp 005f4c60 under +0x5c: the payload rebuilt (005e81d0) and pushed to the QoS prober (005206e0). NOT RETAIL: the snapshot is rebuilt
    /// and compared with the session's last one; a change marks the MatchMakingInfo dirty so the next timer tick (3 s) sends the attribute
    /// diff.
    /// </summary>
    static void Session_UpdateQoSPayload_NotRetail(uint session)
    {
        var online = PE.Online;
        if (online == null || EngineSession_KindOf(session) is not { } kind || PE.Sessions?.Get(kind) is not { IsCreated: true } binding)
            return;
        if (EngineSession_BuildInfo(session, kind, online) != binding.Info)
            M.W32(E.matchmakingInfo + 0x170, 1);
    }

    // ---- delete (recomp 007da360 Session_DeleteDWSession [recomp-unproven]) ------------------------------------------------------------------------

    /// <summary>
    /// Session_DeleteSession's engine half: the session's createHostSession / modifySession tasks are cancelled and the engine session is
    /// left. The matchmaking info's session delete (007da360) stays in <see cref="Session_DeleteDWSession_NotRetail"/>, run from
    /// Session_ClearCreated_desc.
    /// </summary>
    static void EngineSession_Delete_NotRetail(uint session)
    {
        if (EngineSession_KindOf(session) == null)
            return;
        foreach (uint definition in new[] { task_createHostSession, task_modifySession })
        {
            uint task = TaskManager2_FindSessionTask_desc(definition, session);
            if (task != 0)
                M.W8(task + 0x39, 1);
        }
        EngineSession_Drop(session);
    }

    /// <summary>
    /// Recomp 007da360 Session_DeleteDWSession: with the info active (+0x174): +0x110 / +0x114 = 0, active = 0 and a deleteSession task
    /// (dwDeleteSession). NOT RETAIL: the engine session was already left by <see cref="EngineSession_Delete_NotRetail"/> (no task); retail deletes
    /// the one DW session whichever SessionData is being cleared, here only the matchmaking session's own clear (or any, with none recorded)
    /// resets the info, so clearing the Party's local session does not switch off the lobby's updates.
    /// </summary>
    static void Session_DeleteDWSession_NotRetail(uint session)
    {
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x174) == 0)
            return;
        if (PE.MatchmakingSession != 0 && PE.MatchmakingSession != session)
            return;
        M.W32(info + 0x110, 0);
        M.W32(info + 0x114, 0);
        M.W32(info + 0x174, 0);
        PE.MatchmakingSession = 0;
    }

    // ---- Party_Awake / Party_Sleep (D1) ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Party_Awake: the party is the awake one (flag only; a Party session left on sleep is recreated, keep-together). Nothing without an online
    /// facade yet: the flags are seeded from the party memory when the coordinator is created.
    /// </summary>
    static void EngineSession_PartyAwake_NotRetail(uint party)
    {
        EngineSession_Coordinator(false)?.Awake(party == g_lobbyData ? OnlineSessionKind.Match : OnlineSessionKind.Party);
    }

    /// <summary>Party_Sleep: the members of the g_partyData leave the Party session; the lobby's Match session is retained (it survives the map load).</summary>
    static void EngineSession_PartySleep_NotRetail(uint party)
    {
        EngineSession_Coordinator(false)?.Sleep(party == g_lobbyData ? OnlineSessionKind.Match : OnlineSessionKind.Party);
    }

    /// <summary>The Live connection dropped (the disconnect arm): every engine session is left, the matchmaking info is inactive.</summary>
    static void EngineSession_DropAll_NotRetail()
    {
        var pe = PE;
        pe.Sessions?.Dispose();
        pe.Sessions = null;
        pe.Online = null;
        pe.MatchmakingSession = 0;
        if (E.matchmakingInfo != 0)
            M.W32(E.matchmakingInfo + 0x174, 0);
    }

    // ---- findSessions / qosProbe for the prober (O6) ------------------------------------------------------------------------------------

    /// <summary>
    /// NOT RETAIL, for the prober (O6): starts a findSessions task (the retail dwFindSessions) over IT6Online.FindSessions. The task's payload
    /// (8 bytes: +0 the abort callback slot, +4 unused). The results stay in <see cref="PartyEngineState.FindResults"/> when the task
    /// succeeds. Returns the task (0: no free record).
    /// </summary>
    public static uint Session_StartFindSessions_NotRetail(int controller, OnlineSessionQuery query)
    {
        uint task = TaskManager2_CreateTask(task_findSessions, controller, 0, 0);
        if (task == 0)
            return 0;
        var state = new EngineTaskState();
        PE.Tasks[task] = state;
        var online = EngineSession_Online();
        if (online == null)
        {
            state.Unavailable = true;
            state.Why = "no signed-in online service";
        }
        else
        {
            state.Find = online.FindSessions(query);
            state.Ops.Add(state.Find);
            state.Inline = state.Find.IsDone;
        }
        TaskManager2_StartLocalTask_desc(task);
        return task;
    }

    /// <summary>
    /// Recomp 007dae80 Session_FindSessionsSuccess: the backend's results are handed to the prober (PartyProber_AddHost per result; the
    /// prober is O6, it takes <see cref="PartyEngineState.FindResults"/>), then PartyProber_StartQoS. Always true.
    /// </summary>
    static bool Session_FindSessionsSuccess_NotRetail(uint task)
    {
        if (PE.Tasks.TryGetValue(task, out var state) && state.Find is { IsOk: true } find)
        {
            PE.FindResults = find.Value;
            LuiCodSeam.Print($"Backend returned {find.Value?.Count ?? 0} results\n");
        }
        return true;
    }

    /// <summary>Recomp 007dae40 Session_FindSessionsFailure: Live_DelayedComError("MPUI_FIND_SESSION_FAILURE"). Always true.</summary>
    static bool Session_FindSessionsFailure_NotRetail(uint task)
    {
        _ = task;
        Live_DelayedComError("MPUI_FIND_SESSION_FAILURE"u8);
        return true;
    }

    /// <summary>
    /// NOT RETAIL, for the prober (O6): server Live_StartQoSProbe (live_win 1690 [recomp-unproven]): running probes are cancelled (ClearTasks), then a
    /// qosProbe task. The probe is the ping location estimate of each host (IT6Online.EstimatePing: a local computation), complete at the
    /// task's first frame; results in <see cref="PartyEngineState.QosResults"/>.
    /// </summary>
    public static uint Live_StartQoSProbe_NotRetail(int controller, IReadOnlyList<string> pingLocations)
    {
        if (TaskManager2_CountTasksInProgress(task_qosProbe) > 0)
            TaskManager2_ClearTasks(task_qosProbe);
        if (TaskManager2_CountTasksInProgress(task_qosProbe) > 0)
            return 0;
        uint task = TaskManager2_CreateTask(task_qosProbe, controller, 0, 0);
        if (task == 0)
            return 0;
        var state = new EngineTaskState { Inline = true };
        PE.Tasks[task] = state;
        var online = EngineSession_Online();
        if (online == null)
        {
            state.Unavailable = true;
            state.Why = "no signed-in online service";
        }
        else
        {
            var estimates = new TimeSpan?[pingLocations.Count];
            for (int i = 0; i < estimates.Length; ++i)
                estimates[i] = online.EstimatePing(pingLocations[i]);
            PE.QosResults = estimates;
        }
        TaskManager2_StartLocalTask_desc(task);
        return task;
    }
}
