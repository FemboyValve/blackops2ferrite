using System.Security.Cryptography;
using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The Live sessions a party hosts (live_sessions.obj / live_sessions_dw.obj / live_voice.obj of t6mp), transcribed from
// the decrypted t6mp image. SessionData and its users (0x48 each at +0x60: +0 registered, +1 voice registered, +8
// xuid, +0x10 NAT type, +0x14 netadr (0x14), +0x28 voice connectivity bits, +0x2c + lcn * 4 the last voice update,
// +0x38 voice byte, +0x40 the "local" flag): Party.Globals.cs. netadr_t (0x14): +0 ip, +4 port, +8 type (2
// loopback, 4 ip), +0xc localNetID, +0x10 address handle.
// ============================================================================
internal static partial class LuiCodParty
{
    // ---- the session task callback slots (02f5a928: 0x20 x 8 bytes) ------------------------------------------------

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0044e130: Session_StartHost(session, flags, numPrivateSlots, numPublicSlots, silentFail). The host
    // controller (006e8bb0 with 2 users for a matchmaking (flags & 0xa) session, else 1); the first free callback slot
    // (02f5a929 + i * 8 == 0, i < 0x20; none -> 0): slot session = session, slot +0 = silentFail;
    // Voice_ClearRemoteTalkers(session) (004ed7b0); the create task (006d7be0) with the slot as its payload;
    // XSessionCreate (00592140); session +0x58 = flags, +0x54 = public, +0x50 = private, +0x5c0 = public, +0x5b8 =
    // controller, +0x5c4 = 0; the slot in use (+1 = 1); unless session_nonblocking (0304f7b8) the session's tasks
    // are waited on (0051a430 with now).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_StartHost(uint session, int flags, int numPrivateSlots, int numPublicSlots, bool silentFail)
    {
        int controller = Session_PickController_desc((flags & 0xa) != 0 ? 2 : 1);
        int slot = 0;
        while (slot < 0x20 && M.U8(s_sessionCallbackSlots + 1 + (uint)slot * 8) != 0)
            ++slot;
        if (slot == 0x20)
            slot = 0;
        uint payload = s_sessionCallbackSlots + (uint)slot * 8;
        M.W32(payload + 4, session);
        M.W8(payload, silentFail ? (byte)1 : (byte)0);
        Voice_ClearRemoteTalkers(session);
        uint task = Session_CreateHostTask_desc(controller, flags);
        M.W32(task + 0x34, payload);
        if ((flags & 8) != 0)
            Live_SetPlaylistVersion_NotRetail(0);                    // server 007d9d90 [S]: before the platform create of a matchmaking session
        XSessionCreate(session, flags, numPrivateSlots, numPublicSlots, controller, task);
        M.W32(session + 0x58, flags);
        M.W32(session + 0x54, numPublicSlots);
        M.W32(session + 0x50, numPrivateSlots);
        M.W32(session + 0x5c0, numPublicSlots);
        M.W32(session + 0x5b8, controller);
        M.W32(session + 0x5c4, 0);
        M.W8(payload + 1, 1);
        if (!DvarBool("session_nonblocking"u8))
            Session_WaitOnSessionTasks(session, Now());
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006e8bb0 (descriptive Session_PickController_desc(users)): the primary controller when 005cbd30 (its Live
    // sign-in state; 1 for controller 0 in state 0) >= users and it is not a guest (0042e800: false on PC); else the
    // controller 01226d10 under the same test; else the first controller (0 .. 0) that passes; else -1.
    // ---------------------------------------------------------------------------------------------------------------
    static int Session_PickController_desc(int users)
    {
        int primary = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (Live_SignInStateForSession_desc(primary) >= users)
            return primary;
        // 01226d10: .bss 0 (nothing on the offline path writes it): controller 0.
        if (Live_SignInStateForSession_desc(0) >= users)
            return 0;
        if (Live_SignInStateForSession_desc(0) >= users)
            return 0;
        return -1;
    }

    /// <summary>t6mp 005cbd30: s_winUserData[controller].signInState, except 1 for controller 0 in state 0.</summary>
    static int Live_SignInStateForSession_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x005cbd36, $"s_winUserData[{controller}]: PC has one Live user record");
        int state = E.liveSignInState;
        return state == 0 ? 1 : state;
    }

    // t6mp 006d7be0 (descriptive): g_matchmakingInfo +0x17c = 0; TaskManager2_CreateTask(flags & 8 ? createHostSession :
    // createNonMatchmakingSession, controller, 0, 0).
    static uint Session_CreateHostTask_desc(int controller, int flags)
    {
        M.W32(E.matchmakingInfo + 0x17c, 0);
        return TaskManager2_CreateTask((flags & 8) != 0 ? task_createHostSession : task_createNonMatchmakingSession, controller, 0, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00592140: XSessionCreate(session, flags, private, public, controller, task): a matchmaking session (flags &
    // 8) first 0068bc00(0) (the matchmaking-info refresh while connected to Demonware); then 0066da30: the matchmaking
    // arm (flags & 8, the Demonware session) or, for the others, the local task started (005c0820). Returns 1.
    // ---------------------------------------------------------------------------------------------------------------
    static void XSessionCreate(uint session, int flags, int numPrivateSlots, int numPublicSlots, int controller, uint task)
    {
        // NOT RETAIL (0066da30, the Demonware create): the engine's session create, Party.EngineSession.cs (server body 007db170).
        if ((flags & 8) != 0)
        {
            XSessionCreate_MatchmakingArm_NotRetail(session, flags, numPrivateSlots, numPublicSlots, controller, task);
            return;
        }
        // NOT RETAIL (D1): the client's lobby / party sessions are created without flag 8 (CL_Live_StartPartyHost clears it; retail advertised
        // through the presence session). In an online mode the awake party is still the engine's Party / Match session: created alongside the
        // local task, nothing waits on it.
        XSessionCreate_Alongside_NotRetail(session, flags, numPrivateSlots, numPublicSlots);
        TaskManager2_StartLocalTask_desc(task);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b2280: Session_CreateNonMatchmakingSession (the local task's work). Until dwNetStatus is 4 (LAN) or 6
    // (online): dwNetPump (0067c450), Sleep(10), in progress (0). Then for the payload's session: the local common
    // address serialized into its hostAddress (+0x11; skipped without one); the session ID (+9, 8 bytes) and key
    // (+0x36, 16 bytes) generated (00a4fd20: bdTrulyRandomImpl::getRandomUBytes = CryptGenRandom, then two toString
    // calls into locals); dwRegisterSecIDAndKey (0054d810): failed -> 2, else 1 (the common address reference released).
    // ---------------------------------------------------------------------------------------------------------------
    static int Session_CreateNonMatchmakingSession(uint task)
    {
        int net = M.I32(g_dwNetStatus);
        if (net != 4 && net != 6)
        {
            dwNetPump();
            (Lui.Lui.Engine ?? throw new InvalidOperationException("Lui.Engine is not set")).Sys_Sleep(10);
            return 0;
        }
        uint session = M.U32(M.U32(task + 0x34) + 4);
        byte[]? common = E.DwNet.LocalCommonAddress();
        if (common != null)
            M.Write(session + 0x11, common);
        Span<byte> id = stackalloc byte[8];
        Span<byte> key = stackalloc byte[16];
        RandomNumberGenerator.Fill(id);
        RandomNumberGenerator.Fill(key);
        M.Write(session + 0x9, id);
        M.Write(session + 0x36, key);
        return E.DwNet.RegisterSecurityKey(id, key) ? 1 : 2;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00474350: Session_CreateNonMatchmakingSessionSuccess(task). The payload's slot freed (+1 = 0), the session
    // ID's string (a2ef30, a local), LiveStorage_UploadStats (004c5a70: only signed in to Demonware), sessionHandle
    // (+8) = 1, keysGenerated (+0x46) = 1, sessionStartCalled (+0x47) = 0. Then PartyHost_StartPartyComplete(controller,
    // session) (0041ac60, a CEG-protected thunk) for an online session (0043e970); for the others unless 004ae8f0 (a
    // running server, or the game lobby's host preloading its map), when the session mode is system link (1) or
    // offline (0). Returns true.
    // ---------------------------------------------------------------------------------------------------------------
    static bool Session_CreateNonMatchmakingSessionSuccess(uint task)
    {
        int controller = M.I32(task + 0xc);
        uint payload = M.U32(task + 0x34);
        uint session = M.U32(payload + 4);
        M.W8(payload + 1, 0);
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

    // t6mp 004ae8f0 (descriptive): sv_running (02562bc8) -> !005fad60(0); else the game lobby's areWeHost (012b0584)
    // and hostData.preloadingMap (012b0559).
    static bool Session_SkipStartPartyComplete_desc()
    {
        if (DvarBool("sv_running"u8))
            throw new HksTrapException(0x004ae902, "004ae8f0 with a running server (005fad60) is not transcribed yet");
        return M.I32(g_lobbyData + 0x9584) != 0 && M.U8(g_lobbyData + 0x9559) != 0;
    }

    // t6mp 004c5a70: LiveStorage_UploadStats: only when signed in to Live (004c7c40(0): state 2) and to the Demonware
    // lobby (00672f20(0)) with stats (02fbd37b) -- never offline.
    internal static void LiveStorage_UploadStats_desc()
    {
        if (T6RetailWire.Enabled)
        {
            T6RetailWire.NoteStatsUploadSuppressed();   // retail wire: guaranteed no-op, logged once; nothing is ever sent or routed to a platform
            return;
        }
        if (E.liveSignInState != 2)
            return;
        // 004c5a70 -> 006f7590: the Demonware stats upload. NOT RETAIL: the local profile is the user's stats, nothing to upload.
    }

    // t6mp 006d0540: Session_CreateNonMatchmakingSessionFailure(task): the slot freed (+1 = 0),
    // Live_DelayedComError("EXE_ERROR_CREATING_SESSION_NONMATCH"). Returns true.
    static bool Session_CreateNonMatchmakingSessionFailure(uint task)
    {
        M.W8(M.U32(task + 0x34) + 1, 0);
        Live_DelayedComError("EXE_ERROR_CREATING_SESSION_NONMATCH"u8);
        return true;
    }

    // ---- Live_DelayedComError (0042bc80) / its consumer (005bcaf0) ---------------------------------------------------

    /// <summary>s_comErrorString (02f068d8, 0x400) and s_shouldComError (02f068a8).</summary>
    public static readonly byte[] s_comErrorString = new byte[0x400];
    public static bool s_shouldComError;

    /// <summary>t6mp 0042bc80: Live_DelayedComError(text): I_strncpyz(02f068d8, text, 0x400); 02f068a8 = 1.</summary>
    public static void Live_DelayedComError(ReadOnlySpan<byte> text)
    {
        LuiCodSeam.I_strncpyz(s_comErrorString, LuiCStr.Copy(text), 0x400);
        s_shouldComError = true;
    }

    /// <summary>t6mp 005bcaf0: the delayed Com_Error: when set, cleared and Com_Error(ERR_DROP, "%s", text).</summary>
    public static void Live_RunDelayedComError_desc()
    {
        if (!s_shouldComError)
            return;
        s_shouldComError = false;
        int n = Array.IndexOf(s_comErrorString, (byte)0);
        Com_Error(1, System.Text.Encoding.Latin1.GetString(s_comErrorString, 0, n < 0 ? s_comErrorString.Length : n));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0051a430: Session_WaitOnSessionTasks(session, startTime): for createHostSession, createNonMatchmakingSession
    // and modifySession, the session's task (the 00510cf0 finder) is waited on (005477f0 with the timeout check); for
    // the game lobby's session (02f5d830) every findSessions task is marked (payload +0 = 00704a70, the abort
    // callback) and waited on; then createMigratedSession without the timeout check.
    // t6mp 00517f90: Session_WaitOnSessionTasks(session, Sys_Milliseconds()).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_WaitOnSessionTasks(uint session, int startTime)
    {
        uint task = TaskManager2_FindSessionTask_desc(task_createHostSession, session);
        if (task != 0)
            TaskManager2_WaitOnTask_desc(task, startTime, true);
        task = TaskManager2_FindSessionTask_desc(task_createNonMatchmakingSession, session);
        if (task != 0)
            TaskManager2_WaitOnTask_desc(task, startTime, true);
        task = TaskManager2_FindSessionTask_desc(task_modifySession, session);
        if (task != 0)
            TaskManager2_WaitOnTask_desc(task, startTime, true);
        if (session == g_lobbySession && TaskManager2_CountTasksInProgress(task_findSessions) > 0)
            Session_WaitOnFindSessions_desc(startTime);
        task = TaskManager2_FindSessionTask_desc(task_createMigratedSession, session);
        if (task != 0)
            TaskManager2_WaitOnTask_desc(task, startTime, false);
    }

    public static void Session_WaitOnSessionTasksNow(uint session) => Session_WaitOnSessionTasks(session, Now());

    // t6mp 0051a500 (the findSessions arm of 0051a430): every findSessions task in progress is marked (payload +0 = 00704a70, the abort
    // callback) and waited on. NOT RETAIL: an engine search whose call is still running is not blocked on (WaitOnTask), it keeps running.
    static void Session_WaitOnFindSessions_desc(int startTime)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (M.U32(task + 4) != task_findSessions || !TaskManager2_TaskIsInProgress(task))
                continue;
            uint payload = M.U32(task + 0x34);
            if (payload != 0)
                M.W32(payload, 0x00704a70);
        }
        uint waiting;
        while ((waiting = TaskManager2_TaskGetInProgress(task_findSessions)) != 0)
        {
            TaskManager2_WaitOnTask_desc(waiting, startTime, true);
            if (TaskManager2_TaskIsInProgress(waiting) && M.U8(waiting + 0x39) == 0)
                break;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005170e0: Session_SessionTasksInProgress(session): a createHostSession or modifySession task of the session;
    // for the game lobby's session any findSessions task; createMigratedSession; createNonMatchmakingSession.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool Session_SessionTasksInProgress(uint session)
    {
        if (TaskManager2_FindSessionTask_desc(task_createHostSession, session) != 0)
            return true;
        if (TaskManager2_FindSessionTask_desc(task_modifySession, session) != 0)
            return true;
        if (session == g_lobbySession && TaskManager2_CountTasksInProgress(task_findSessions) > 0)
            return true;
        if (TaskManager2_FindSessionTask_desc(task_createMigratedSession, session) != 0)
            return true;
        return TaskManager2_FindSessionTask_desc(task_createNonMatchmakingSession, session) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00547270: Session_CancelIndividualSessionTasks(session): every createNonMatchmakingSession and
    // createMigratedSession task marked no-callback (0040a5a0: +0x3a = 1); each createHostSession task in progress
    // (00657650) with a payload gets payload +1 = 0 and no-callback (00702040); modifySession marked no-callback; for
    // the game lobby's session the findSessions tasks too.
    // t6mp 004014c0: that, then Live_Base_Pump (0067e600).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_CancelIndividualSessionTasksAndPump(uint session)
    {
        if (TaskManager2_CountTasksInProgress(task_createNonMatchmakingSession) > 0)
            TaskManager2_SetNoCallbacks_desc(task_createNonMatchmakingSession);
        if (TaskManager2_CountTasksInProgress(task_createMigratedSession) > 0)
            TaskManager2_SetNoCallbacks_desc(task_createMigratedSession);
        while (true)
        {
            uint task = TaskManager2_FirstWithCallbacks_desc(task_createHostSession);
            if (task == 0)
                break;
            uint payload = M.U32(task + 0x34);
            if (payload == 0)
                continue;
            M.W8(payload + 1, 0);
            M.W8(task + 0x3a, 1);
        }
        if (TaskManager2_CountTasksInProgress(task_modifySession) > 0)
            TaskManager2_SetNoCallbacks_desc(task_modifySession);
        if (session == g_lobbySession && TaskManager2_CountTasksInProgress(task_findSessions) > 0)
            TaskManager2_SetNoCallbacks_desc(task_findSessions);
        Live_UserPump_desc(0);
    }

    /// <summary>t6mp 0040a5a0: every listed task of the definition gets +0x3a = 1.</summary>
    static void TaskManager2_SetNoCallbacks_desc(uint definition)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (M.U32(task + 4) == definition)
                M.W8(task + 0x3a, 1);
        }
    }

    /// <summary>t6mp 00657650: the first listed task of the definition in progress, not cancelled and with callbacks.</summary>
    static uint TaskManager2_FirstWithCallbacks_desc(uint definition)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (TaskManager2_TaskIsInProgress(task) && M.U8(task + 0x39) == 0 && M.U32(task + 4) == definition &&
                M.U8(task + 0x3a) == 0)
                return task;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00455980: Session_CleanUpSearches: inside the Live critical section (00712070 / 007120c0: entered only by a
    // secondary Live thread, 03607000 = 0 on the main thread), while a findSessions task is in progress it is pumped
    // (Live frame 004cd410, Live user pump 00534480, Sleep(1)) until done.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_CleanUpSearches()
    {
        uint search;
        while ((search = TaskManager2_TaskGetInProgress(task_findSessions)) != 0)
        {
            // 004559a0: the Live frame, the Live user pump and Sleep(1) until the search is done (WaitOnTask's loop). NOT RETAIL: an engine
            // search that completes in the engine's poll is cancelled instead (marked, retired by the task frame).
            if (EngineTask_BlocksWait(search))
            {
                TaskManager2_WaitOnTask_desc(search, Now(), true);
                continue;
            }
            M.W8(search + 0x39, 1);
            TaskManager2_TaskFrame(M.I32(search + 0xc));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ed7b0: Voice_ClearRemoteTalkers(session): for the 18 users, a voice-registered one (+1) is cleared (+1 = 0,
    // +0x28 = 0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Voice_ClearRemoteTalkers(uint session)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint user = session + 0x60 + (uint)i * 0x48;
            if (M.U8(user + 1) != 0)
            {
                M.W8(user + 1, 0);
                M.W32(user + 0x28, 0);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0091b320: Session_DeleteSession(session, 0) (00654590). Wait on its tasks; a QoS-listening session
    // (+0x5c) stops listening (006a1590: the Demonware QoS listener, then +0x5c = 0); the voice talkers cleared. A
    // created session (+8) -- with session_nonblocking and not forced: its users' voice unregistered (005086d0), and it
    // is copied into a deleted-session slot (0091b260) for a later delete; else the Demonware session (+0x47 started:
    // 0051a430 + 004c5a70), 005a6b50 (every user unregistered) and 0049b530 (the matchmaking delete, the key
    // unregistered, stats upload). Then the users (+0x60, 0x558) and +0x5c8 (0x1c8) cleared, the slot counts, +0x46
    // and +0x5c4 zeroed, and the session info of 012bdbe8 set from a fresh (cleared) XSESSION_INFO.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_DeleteSession(uint session)
    {
        Session_WaitOnSessionTasks(session, Now());
        if (M.U8(session + 0x5c) != 0)
            Session_QoSListenStop_NotRetail(session);          // 006a1590 (server 007da460 [S]): NOT RETAIL, no bdQoSProbe listener to stop
        EngineSession_Delete_NotRetail(session);               // NOT RETAIL: the engine session of the matchmaking arm is left (007da360)
        Voice_ClearRemoteTalkers(session);
        if (M.U8(session + 8) != 0)
        {
            if (DvarBool("session_nonblocking"u8))
            {
                // 0091b36e: not forced (00654590 passes 0).
                if (M.U8(session + 4) != 0)
                {
                    for (int i = 0; i < 0x12; ++i)
                    {
                        if (M.U8(SessionUser(session, i)) != 0)
                            Voice_ClearTalker_desc(session, i);
                    }
                }
                uint slot = s_deletedSessions + (uint)Session_AllocDeferredDelete_desc() * 0x7a0;
                M.W8(slot, 1);
                MemCopy(slot + 8, session, 0x798);
                M.W8(session + 8, 0);
            }
            else
            {
                Session_StopStarted_desc(session);
                Session_UnregisterAllUsers_desc(M.I32(session + 0x5b8), session);
                Session_WaitOnSessionTasks(session, Now());
                Session_ClearCreated_desc(session);
            }
        }
        MemZero(session + 0x60, 0x558);
        MemZero(session + 0x5c8, 0x1c8);
        M.W32(session + 0x58, 0);
        M.W32(session + 0x50, 0);
        M.W32(session + 0x54, 0);
        M.W8(session + 0x46, 0);
        M.W32(session + 0x5c4, 0);
        // A local XSESSION_INFO: the bdSecurityID / bdSecurityKey ctors fill 0x01 (00a2d780 / 00a2cc40), then the whole
        // 0x3d bytes are zeroed and copied to 012bdbe8.
        MemZero(s_deletedSessionInfo, 0x3d);
    }

    // t6mp 0091b3bd (and 0091b294 / 0091b4b2): a started session (+0x47: XSessionStart, the Demonware session start,
    // which the offline sessions never run) is ended (the remote screen update, 0051a430, 004c5a70) and +0x47 cleared.
    static void Session_StopStarted_desc(uint session)
    {
        if (M.U8(session + 0x47) == 0)
            return;
        if (M.U8(session + 8) != 0)
            throw new HksTrapException(0x0091b3c7, "ending a started (Demonware) session");
        M.W8(session + 0x47, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0091b260: the deferred-delete slot: the first unused of the four (02f5aa70, 0x7a0 each). None: slot 0 is
    // finished now -- its started session ended, its users unregistered (005a6b50 with 02f5b030, the copy's
    // controller +0x5b8), +1 = 1 while its tasks are waited on (0051a430), the created state cleared (0049b530), +8 and
    // the used byte cleared -- and 0 returned.
    // ---------------------------------------------------------------------------------------------------------------
    static int Session_AllocDeferredDelete_desc()
    {
        for (int i = 0; i < 4; ++i)
        {
            if (M.U8(s_deletedSessions + (uint)i * 0x7a0) == 0)
                return i;
        }
        uint copy = s_deletedSessions + 8;
        int controller = M.I32(copy + 0x5b8);
        Session_StopStarted_desc(copy);
        Session_UnregisterAllUsers_desc(controller, copy);
        M.W8(s_deletedSessions + 1, 1);
        Session_WaitOnSessionTasks(copy, Now());
        M.W8(s_deletedSessions + 1, 0);
        Session_ClearCreated_desc(copy);
        M.W8(copy + 8, 0);
        M.W8(s_deletedSessions, 0);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0091b490 (0040f000's tail): the deferred deletes. 02f5eef8 = 1 while it runs. Every used slot whose session
    // copy (+8) has no task in progress (005170e0): a started session ended; again idle: its users unregistered
    // (005a6b50 with the primary controller 00576cc0); again idle: the created state cleared (0049b530), +8 = 0, the
    // slot's used bytes (+0 / +1) cleared.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_ProcessDeferredDeletes_desc()
    {
        for (int i = 0; i < 4; ++i)
        {
            uint slot = s_deletedSessions + (uint)i * 0x7a0;
            uint copy = slot + 8;
            if (M.U8(slot) == 0 || Session_SessionTasksInProgress(copy))
                continue;
            Session_StopStarted_desc(copy);
            if (Session_SessionTasksInProgress(copy))
                continue;
            Session_UnregisterAllUsers_desc(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), copy);
            if (Session_SessionTasksInProgress(copy))
                continue;
            Session_ClearCreated_desc(copy);
            M.W8(copy + 8, 0);
            M.W8(slot, 0);
            M.W8(slot + 1, 0);
        }
    }

    // t6mp 005a6b50: Session_UnregisterAllUsers(controller, session): its tasks waited on (00517f90); a created session:
    // every user's talker cleared (005086d0) and a registered one unregistered (Voice_UnregisterTalker's body).
    static void Session_UnregisterAllUsers_desc(int controller, uint session)
    {
        _ = controller;
        Session_WaitOnSessionTasks(session, Now());
        if (M.U8(session + 8) == 0)
            return;
        for (int i = 0; i < 0x12; ++i)
            Voice_UnregisterTalker_desc(session, i);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0049b530: the created state cleared: +8 = 0; the matchmaking info's session delete (00607960: only with
    // g_matchmakingInfo +0x174 set, a Demonware session); XNetUnregisterKey(+9) (00558c00: the key map's unregister
    // 00a4fc00 and the connections of that id released 00800470, under critical section 0x2e: the IDwNetLayer); the
    // stats upload (004c5a70: signed in to a Demonware lobby only).
    // ---------------------------------------------------------------------------------------------------------------
    static void Session_ClearCreated_desc(uint session)
    {
        M.W8(session + 8, 0);
        if (M.I32(E.matchmakingInfo + 0x174) != 0)
            Session_DeleteDWSession_NotRetail(session);        // 00607960 (server 007da360 [S]), NOT RETAIL: the engine session was left already
        Span<byte> id = stackalloc byte[8];
        for (int k = 0; k < 8; ++k)
            id[k] = M.U8(session + 9 + (uint)k);
        E.DwNet.UnregisterSecurityKey(id);
        // 004c5a8c: the stats upload (Demonware) while signed in to a lobby. NOT RETAIL: the local profile is the stats, nothing to upload.
    }

    // ---- the voice peer table (02b31788: 36 x 0x870, the peer's netadr +0, in use +0x20) -----------------------------

    public const uint s_voicePeers = 0x02b31788;
    const int VoicePeerCount = 36;

    // t6mp 005c11f0 (through 00574030, which answers "equal"): the netadr comparison of the voice peers: types differ ->
    // a.type - b.type; the localNetIDs differ (neither 4) -> the type difference; loopback (2) or any type but ip (4)
    // -> equal; ip: the handle (+0x10), the port (+4), then the four address bytes.
    static int NET_ComparePeerAdr_desc(uint a, uint b)
    {
        int typeA = M.I32(a + 8), typeB = M.I32(b + 8);
        if (typeA != typeB)
            return typeA - typeB;
        int netA = M.I32(a + 0xc), netB = M.I32(b + 0xc);
        if (netA != netB && netA != 4 && netB != 4)
            return typeA - typeB;
        if (typeA == 2 || typeA != 4)
            return 0;
        int ha = M.U16(a + 0x10), hb = M.U16(b + 0x10);
        if (ha != hb)
            return ha - hb;
        int pa = M.U16(a + 4), pb = M.U16(b + 4);
        if (pa != pb)
            return pa - pb;
        for (uint k = 0; k < 4; ++k)
        {
            int d = M.U8(a + k) - M.U8(b + k);
            if (d != 0)
                return (d >> 31) | 1;
        }
        return 0;
    }

    // t6mp 008cb520 [EDI = netadr]: the voice peer with that address; none: the first slot not in use (+0x20 == 0) gets
    // the address (0x14 bytes) and its index; none free: -1.
    static int Voice_FindOrAddPeer_desc(uint netadr)
    {
        for (int i = 0; i < VoicePeerCount; ++i)
        {
            if (NET_ComparePeerAdr_desc(netadr, s_voicePeers + (uint)i * 0x870) == 0)
                return i;
        }
        for (int i = 0; i < VoicePeerCount; ++i)
        {
            uint slot = s_voicePeers + (uint)i * 0x870;
            if (M.I32(slot + 0x20) == 0)
            {
                MemCopy(slot, netadr, 0x14);
                return i;
            }
        }
        return -1;
    }

    // t6mp 006c3990: the voice peer of that address (008cb520) cleared (0x870).
    static void Voice_RemovePeer_desc(uint netadr)
    {
        int i = Voice_FindOrAddPeer_desc(netadr);
        if (i >= 0)
            MemZero(s_voicePeers + (uint)i * 0x870, 0x870);
    }

    // t6mp 005086d0: the session user's talker state: talking (+1) set -> cleared with +0x28 = 0, true; else false.
    static bool Voice_ClearTalker_desc(uint session, int i)
    {
        uint user = SessionUser(session, i);
        if (M.U8(user + 1) == 0)
            return false;
        M.W8(user + 1, 0);
        M.W32(user + 0x28, 0);
        return true;
    }

    // t6mp 006b0140: the session's modifySession task (the 00510cf0 finder over 00c8ab28), when one runs, waited on for
    // up to 10 s (00676db0: the task frame 004cd410 and the Live user pump 00534480 of its controller, Sleep(1)).
    static void Session_WaitOnModifyTask_desc(uint session)
    {
        uint task = TaskManager2_FindSessionTask_desc(task_modifySession, session);
        if (task == 0)
            return;
        int start = Now();
        while (TaskManager2_TaskIsInProgress(task) && Now() - start < 0x2710)
        {
            TaskManager2_TaskFrame(M.I32(task + 0xc));
            Live_UserPump_desc(M.I32(task + 0xc));
            (Lui.Lui.Engine ?? throw new InvalidOperationException("Lui.Engine is not set")).Sys_Sleep(1);
        }
    }

    // ---- users ------------------------------------------------------------------------------------------------------

    static uint SessionUser(uint session, int i) => session + 0x60 + (uint)i * 0x48;

    /// <summary>t6mp 006181a0: the session user's registered byte (+0x60 + i * 0x48).</summary>
    public static bool Session_IsUserRegistered(uint session, int i) => M.U8(SessionUser(session, i)) != 0;

    /// <summary>t6mp 0060b420: Session_FindRegisteredUser(session, xuid): the registered user with that xuid, else -1.</summary>
    public static int Session_FindRegisteredUser(uint session, ulong xuid)
    {
        for (int i = 0; i < 0x12; ++i)
        {
            uint user = SessionUser(session, i);
            if (M.U8(user) != 0 && M.U32(user + 8) == (uint)xuid && M.U32(user + 0xc) == (uint)(xuid >> 32))
                return i;
        }
        return -1;
    }

    /// <summary>t6mp 00557c90 (descriptive): a createHostSession task of the session is in progress (00510cf0).</summary>
    static bool Session_CreateHostSessionInProgress_desc(uint session) =>
        TaskManager2_FindSessionTask_desc(task_createHostSession, session) != 0;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006593c0: Session_RegisterRemotePlayer(controller, session, xuid, isLocal, memberIndex, natType, netadr).
    // Only a created session (+8): 0064a050 (the user registered with the xuid), then user +0x10 = natType, +0 = 1,
    // +8 = xuid, +0x40 = isLocal, the address (00440e20), and the voice registration (0058a6d0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_RegisterRemotePlayer(int controller, uint session, ulong xuid, bool isLocal, int memberIndex,
                                                    int natType, ReadOnlySpan<byte> netadr)
    {
        if (M.U8(session + 8) == 0)
            return;
        Session_RegisterUser_desc(controller, session, memberIndex, xuid);
        uint user = SessionUser(session, memberIndex);
        M.W32(user + 0x10, natType);
        M.W8(user, 1);
        M.W32(user + 8, (uint)xuid);
        M.W32(user + 0xc, (uint)(xuid >> 32));
        M.W8(user + 0x40, isLocal ? (byte)1 : (byte)0);
        Session_SetUserAddress_desc(session, memberIndex, netadr);
        Voice_RegisterTalker_desc(controller, session, xuid, memberIndex);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0064a050 (descriptive): wait on the session's tasks (00517f90); unless the xuid is already registered in
    // that slot (0060b420 == memberIndex): user +8 = xuid, +0 = 1; with an active matchmaking session (g_matchmakingInfo
    // +0x174) the info is dirty (+0x170 = 1) and, while +0x110 - +0x114 > 0, +0x114 += 1.
    // ---------------------------------------------------------------------------------------------------------------
    static void Session_RegisterUser_desc(int controller, uint session, int memberIndex, ulong xuid)
    {
        _ = controller;
        Session_WaitOnSessionTasks(session, Now());
        if (Session_FindRegisteredUser(session, xuid) == memberIndex)
            return;
        uint user = SessionUser(session, memberIndex);
        M.W32(user + 8, (uint)xuid);
        M.W32(user + 0xc, (uint)(xuid >> 32));
        M.W8(user, 1);
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x174) != 0)
        {
            M.W32(info + 0x170, 1);
            if (M.I32(info + 0x110) - M.I32(info + 0x114) > 0)
                M.W32(info + 0x114, M.I32(info + 0x114) + 1);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00440e20 (descriptive): a loopback ip (7f000001) whose type is not 2 becomes the loopback address (0044f930:
    // type 2, ip 7f000001) with port 0; a registered user stores it at +0x14.
    // ---------------------------------------------------------------------------------------------------------------
    static void Session_SetUserAddress_desc(uint session, int memberIndex, ReadOnlySpan<byte> netadr)
    {
        Span<byte> a = stackalloc byte[0x14];
        netadr.CopyTo(a);
        if (BitConverter.ToUInt32(a[..4]) == 0x7f000001 && BitConverter.ToInt32(a[8..12]) != 2)
        {
            BitConverter.TryWriteBytes(a[8..12], 2);
            BitConverter.TryWriteBytes(a[..4], 0x0100007fu);
            BitConverter.TryWriteBytes(a[4..6], (ushort)0);
        }
        uint user = SessionUser(session, memberIndex);
        if (M.U8(user) != 0)
            M.Write(user + 0x14, a);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0058a6d0 (descriptive Voice_RegisterTalker_desc(controller, session, xuid, memberIndex)). For the party /
    // presence sessions 0048c410(&g_partyData) (result unused). The xuid's voice-registered user (+1 and +8): already
    // memberIndex -> true. A zero xuid -> false. Pending modifySession tasks are waited on (005eb830 / 004842f0); a
    // local xuid (005d0f40) of a session with +4 looks up its controller (00514c20, result unused). Then +1 = 1, +0x28 =
    // 0067e3f0(session, 00475ff0(session)), +0x2c + lcn * 4 = 0 (lcn = the controller's local client), +0x38 = 0, and the
    // voice state sent to the member (004bf0e0). True.
    // ---------------------------------------------------------------------------------------------------------------
    static bool Voice_RegisterTalker_desc(int controller, uint session, ulong xuid, int memberIndex)
    {
        int found = -1;
        for (int i = 0; i < 0x12; ++i)
        {
            uint u = SessionUser(session, i);
            if (M.U8(u + 1) != 0 && M.U32(u + 8) == (uint)xuid && M.U32(u + 0xc) == (uint)(xuid >> 32))
            {
                found = i;
                break;
            }
        }
        if (found == memberIndex)
            return true;
        if (xuid == 0)
            return false;
        // 004842f0: retail waits on a running modifySession task here. NOT RETAIL: the engine's modify calls complete in its frame, the wait never blocks (session_nonblocking behaviour).
        uint user = SessionUser(session, memberIndex);
        M.W8(user + 1, 1);
        M.W32(user + 0x28, Voice_ConnectivityBits_desc(session, Voice_SessionHostNum_desc(session)));
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        M.W32(session + 0x8c + (uint)(lcn + memberIndex * 0x12) * 4, 0);
        M.W8(user + 0x38, 0);
        Voice_SendTalkerState_desc(lcn, session, memberIndex);
        return true;
    }

    // t6mp 00475ff0 (descriptive): the game lobby's session with the lobby in party -> its hostNum (012b04a0); the
    // party's session or presence session with the party in party -> its hostNum (012bb7a8); else 0.
    static int Voice_SessionHostNum_desc(uint session)
    {
        if (M.U32(g_lobbyData) == session && M.I32(g_lobbyData + 0x958c) != 0)
            return M.I32(g_lobbyData + 0x94a0);
        if ((M.U32(g_partyData) == session || M.U32(g_partyData + 4) == session) && M.I32(g_partyData + 0x958c) != 0)
            return M.I32(g_partyData + 0x94a0);
        return 0;
    }

    // t6mp 0067e3f0 (descriptive): index 0x12 -> 0; an unregistered user -> 1 << index; else 007eef80: the bits of the
    // registered users whose address equals that user's (006d4010: NET_CompareBaseAdr 004691b0(a, b, 1) == 0).
    static int Voice_ConnectivityBits_desc(uint session, int index)
    {
        if (index == 0x12)
            return 0;
        uint user = SessionUser(session, index);
        if (M.U8(user) == 0)
            return 1 << index;
        int bits = 0;
        for (int i = 0; i < 0x12; ++i)
        {
            uint other = SessionUser(session, i);
            if (M.U8(other) != 0 && NET_CompareAdr_desc(other + 0x14, user + 0x14, true) == 0)
                bits |= 1 << i;
        }
        return bits;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004691b0: the netadr comparison (a, b, baseOnly): types differ -> a.type - b.type; loopback (2) and bot (0)
    // compare the port; without baseOnly the localNetIDs must match (4 = any); an ip (4) address compares the handle
    // (+0x10) then the four ip bytes (sign | 1 on a difference); else equal (0).
    // ---------------------------------------------------------------------------------------------------------------
    static int NET_CompareAdr_desc(uint a, uint b, bool baseOnly)
    {
        int typeA = M.I32(a + 8), typeB = M.I32(b + 8);
        if (typeA != typeB)
            return typeA - typeB;
        if (typeA == 2 || typeA == 0)
            return M.U16(a + 4) - M.U16(b + 4);
        if (!baseOnly)
        {
            int netA = M.I32(a + 0xc), netB = M.I32(b + 0xc);
            if (netA != netB && netA != 4 && netB != 4)
                return typeA - typeB;
        }
        if (typeA != 4)
            return 0;
        int handle = M.U16(a + 0x10) - M.U16(b + 0x10);
        if (handle != 0)
            return handle;
        if (M.U32(a) == M.U32(b))
            return 0;
        for (int i = 0; i < 4; ++i)
        {
            int d = M.U8(a + (uint)i) - M.U8(b + (uint)i);
            if (d != 0)
                return (d >> 31) | 1;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004bf0e0 (descriptive Voice_SendTalkerState_desc(lcn, session, memberIndex)): only for a registered member;
    // the local controller's registered user (005f8040: the Live user record's xuid); none -> nothing. +0x2c + (lcn +
    // memberIndex * 0x12) * 4 = now. The session's host itself (0046a710: not dedicated and the user is the running
    // party's hostNum) sends nothing; otherwise the "vt" packet to the member (NET_OutOfBandData, a remote peer).
    // ---------------------------------------------------------------------------------------------------------------
    static void Voice_SendTalkerState_desc(int lcn, uint session, int memberIndex)
    {
        if (!Session_IsUserRegistered(session, memberIndex))
            return;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(lcn);
        int local = Session_FindRegisteredUser(session, Live_UserGetXuid_desc(controller));
        if (local < 0)
            return;
        M.W32(session + 0x8c + (uint)(lcn + memberIndex * 0x12) * 4, Now());
        if (Voice_IsSessionHost_desc(session, local))
            return;
        // 004bf147: the "vt" talker-state packet to the remote member. NOT RETAIL: the port has no voice (no talker state to send).
    }

    // t6mp 0046a710 (descriptive): false on a dedicated server; the game lobby's session in party -> index == its
    // hostNum; the party's session / presence session in party -> index == its hostNum; else index == 0.
    static bool Voice_IsSessionHost_desc(uint session, int index)
    {
        if (DvarInt("dedicated"u8) != 0)
            return false;
        if (M.U32(g_lobbyData) == session && M.I32(g_lobbyData + 0x958c) != 0)
            return M.I32(g_lobbyData + 0x94a0) == index;
        if ((M.U32(g_partyData) == session || M.U32(g_partyData + 4) == session) && M.I32(g_partyData + 0x958c) != 0)
            return M.I32(g_partyData + 0x94a0) == index;
        return index == 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00472bc0: Session_UnregisterRemotePlayer(session, memberIndex): a created session only; a user with a xuid
    // on a guest-capable platform (0042e800: never on PC) unregisters its Demonware presence (005ec390); the voice
    // unregistration (004bd440); +0 = 0, +8 = 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Session_UnregisterRemotePlayer(uint session, int memberIndex)
    {
        if (M.U8(session + 8) == 0)
            return;
        Voice_UnregisterTalker_desc(session, memberIndex);
        uint user = SessionUser(session, memberIndex);
        M.W8(user, 0);
        M.W32(user + 8, 0);
        M.W32(user + 0xc, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004bd440 (descriptive): 005086d0 (a voice-registered user: +1 = 0, +0x28 = 0); a registered user: on the
    // main thread (006c0f10) with a modifySession task of the session the task is waited on (006b0140, 10 s); +0 = 0;
    // the user's address removed from the voice peer table (006c3990 -> 008cb520: the 0x870-byte peer slots at
    // 02b31788); the active matchmaking info's user count decremented.
    // ---------------------------------------------------------------------------------------------------------------
    static void Voice_UnregisterTalker_desc(uint session, int memberIndex)
    {
        Voice_ClearTalker_desc(session, memberIndex);
        uint user = SessionUser(session, memberIndex);
        if (M.U8(user) == 0)
            return;
        Session_WaitOnModifyTask_desc(session);          // main thread (006c0f10): the port's only thread
        M.W8(user, 0);
        Voice_RemovePeer_desc(user + 0x14);
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x174) != 0 && M.U32(info + 0x114) != 0)
        {
            M.W32(info + 0x170, 1);
            M.W32(info + 0x114, M.U32(info + 0x114) - 1);
        }
    }

    // =================================================================================================================
    // Live identity and presence
    // =================================================================================================================

    /// <summary>t6mp 0054fbd0: s_winUserData[controller].xuid (03051ca8).</summary>
    public static ulong Live_UserGetXuid_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x0054fbd0, $"s_winUserData[{controller}]: PC has one Live user record");
        return E.liveXuid;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fc740 (descriptive Live_SetRichPresence_desc(controller, property, value)): property 0 -> the context
    // dword (02f5a460 + controller * 0x14) = value; 1..0xf -> the property byte (02f5a464 + controller * 0x14 +
    // property - 1) = value; a change sets the dirty byte 02f5a474. (The Steam rich-presence upload reads the table
    // in the Live frame.)
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_SetRichPresence_desc(int controller, int property, int value)
    {
        if (property == 0)
        {
            uint slot = s_richPresence + (uint)controller * 0x14;
            if (M.I32(slot) != value)
            {
                M.W32(slot, value);
                M.W8(0x02f5a474, 1);
            }
            return;
        }
        if ((uint)(property - 1) > 0xe)
            return;
        uint b = 0x02f5a464 + (uint)controller * 0x14 + (uint)(property - 1);
        if (M.U8(b) != (byte)value)
        {
            M.W8(b, (byte)value);
            M.W8(0x02f5a474, 1);
        }
    }

    // t6mp 005f4ef0: Live_SetLobbyPresence(controller): with xblive_loggedin (0302ec30): presence (02f5a4d0) = 7 in game
    // mode 5 (theater), else 3, and the rich presence property 1 = the same.
    public static void Live_SetLobbyPresence(int controller)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        int presence = GameModeIsMode(5) ? 7 : 3;
        M.W32(s_presence, presence);
        Live_SetRichPresence_desc(controller, 1, presence);
    }

    // t6mp 00526e70: Live_SetPartyPresence(controller): with xblive_loggedin: presence = 4, rich presence 1 = 4.
    public static void Live_SetPartyPresence(int controller)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        M.W32(s_presence, 4);
        Live_SetRichPresence_desc(controller, 1, 4);
    }

    // t6mp 006ba870: with xblive_loggedin: presence = 0, rich presence 1 = 0.
    static void Live_ClearPresence_desc(int controller)
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        M.W32(s_presence, 0);
        Live_SetRichPresence_desc(controller, 1, 0);
    }

    // t6mp 005dc500: Live_SetMapPacks(flags): g_matchmakingInfo +0x148 = flags, dirty (+0x170) when it changed.
    public static void Live_SetMapPacks(int flags)
    {
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x148) == flags)
            return;
        M.W32(info + 0x148, flags);
        M.W32(info + 0x170, 1);
    }

    // t6mp 00458b10: Live_SetCurrentGametype: with xblive_loggedin and local client 0 in use (00598260):
    // 00534d70(0) (its controller, unused), g_matchmakingInfo +0x144 = 0x82b, dirty when it changed.
    public static void Live_SetCurrentGametype()
    {
        if (!DvarBool("xblive_loggedin"u8))
            return;
        if (!LuiCodSeam.Com_LocalClient_IsBeingUsed(0))
            return;
        uint info = E.matchmakingInfo;
        if (M.I32(info + 0x144) == 0x82b)
            return;
        M.W32(info + 0x144, 0x82b);
        M.W32(info + 0x170, 1);
    }
}
