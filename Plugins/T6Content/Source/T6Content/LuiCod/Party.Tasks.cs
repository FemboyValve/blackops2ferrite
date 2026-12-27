using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// TaskManager2 (com_tasks.obj), the Live user pumps and the Demonware net status the party system's session tasks
// run on, transcribed from t6mp (addresses in each banner). Memory: Party.Globals.cs.
//
// TaskRecord (0x3c, 0x100 of them at 02a0be88): +0 next, +4 definition, +8 state (1 created, 2 in progress, 3
// completing, 4 / 5 remote waits, 6 succeeded, 7 failed, 8 cancelled), +0xc controller, +0x10 frame, +0x14 time,
// +0x18 id, +0x1c, +0x20 start time, +0x24 timeout, +0x28 delay, +0x2c bdRemoteTask reference, +0x30 parent, +0x34
// payload, +0x38 has-child byte, +0x39 cancel requested, +0x3a no callbacks.
// TaskDefinition (.rdata, 0x20): +0 flags (2 remote Demonware task, 4 XOverlapped, 8 platform, 0x10 local), +8 name,
// +0xc payload size, +0x10 success, +0x14 failure, +0x18 the local task's work function. The port keeps the
// definitions as a table by their retail address (the task records store that address).
//
// DEMONWARE. The Demonware library (bdNetImpl, bdRemoteTask, bdSecurityKeyMap, bdCommonAddr) is not part of the port.
// The session task the offline lobby runs (createNonMatchmakingSession, a LOCAL task) needs three things from it,
// provided by the host's IDwNetLayer seam (a local-only host: no socket, LAN mode started at once, no common
// address, security keys accepted); every remote (flag 2) or platform (flag 8) task, which needs the online
// services, is a loud trap.
// ============================================================================

/// <summary>
/// The Demonware net library calls the offline (LAN / system link) session path makes. Retail runs them on bdNetImpl
/// (a UDP socket bound at dwNetStart(false), Live_Base_Init 0052f788 / Live_Init 006d8f7b) and bdSecurityKeyMap; the
/// port's host is local-only.
/// </summary>
internal interface IDwNetLayer
{
    /// <summary>bdNetImpl::start (00a4bb10) in dwNetStart (004956b0): true when the net starts.</summary>
    bool Start(bool online);

    /// <summary>bdNetImpl::getStatus (00a4ade0): 1 starting, 2 started, &lt; 0 failed.</summary>
    int Status();

    /// <summary>dwGetLocalCommonAddr (005e1f40): the serialized local bdCommonAddr (0x24 bytes), or null when the
    /// net has none.</summary>
    byte[]? LocalCommonAddress();

    /// <summary>dwRegisterSecIDAndKey (0054d810 -> bdSecurityKeyMap::registerKey 00a4fae0): true when registered.</summary>
    bool RegisterSecurityKey(ReadOnlySpan<byte> id, ReadOnlySpan<byte> key);

    /// <summary>XNetUnregisterKey (00558c00): bdSecurityKeyMap::unregisterKey (00a4fc00) and the release of the
    /// Demonware connections of that id (00800470, the connection table 01813ae0).</summary>
    void UnregisterSecurityKey(ReadOnlySpan<byte> id);
}

/// <summary>The local-only host's net: no socket and no common address; LAN mode starts at once; keys register.</summary>
internal sealed class LocalOnlyDwNetLayer : IDwNetLayer
{
    public bool Start(bool online) => !online;
    public int Status() => 2;
    public byte[]? LocalCommonAddress() => null;
    public bool RegisterSecurityKey(ReadOnlySpan<byte> id, ReadOnlySpan<byte> key) => true;
    public void UnregisterSecurityKey(ReadOnlySpan<byte> id) { }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The Demonware net library's seam (see Party.Tasks.cs).</summary>
    public IDwNetLayer DwNet = new LocalOnlyDwNetLayer();

    /// <summary>g_matchmakingInfo (0304f790): the MatchMakingInfo object Live_Init allocates (006d8f3e), 0 before.</summary>
    public uint matchmakingInfo;
}

internal static partial class LuiCodParty
{
    // ---- task definitions (t6mp .rdata) ----------------------------------------------------------------------------

    public const uint task_createHostSession = 0x00c8aac8;
    public const uint task_createNonMatchmakingSession = 0x00c8aae8;
    public const uint task_findSessions = 0x00c8ab08;
    public const uint task_modifySession = 0x00c8ab28;
    public const uint task_createMigratedSession = 0x00c8ab90;
    public const uint task_qosProbe = 0x00c8b368;

    delegate bool TaskCallback(uint task);
    delegate int TaskWork(uint task);

    sealed record TaskDefinition(uint Address, uint Flags, string Name, int PayloadSize, TaskCallback? Success,
                                 TaskCallback? Failure, TaskWork? Work);

    // The definitions the offline path creates or looks up (flags and payload sizes from their .rdata words).
    static readonly Dictionary<uint, TaskDefinition> s_taskDefinitions = new()
    {
        // The remote (flag 2) session tasks carry an engine Work (O3, Party.EngineSession.cs): NOT RETAIL, the Demonware bdRemoteTask is
        // the engine's online calls; the success / failure callbacks are the dedicated server's (007da4f0 / 007da4c0, 007daa10 / 007da930,
        // 007dae80 / 007dae40 [S]). createMigratedSession (migration is disabled, O8) and qosProbe's callbacks are not retail-read.
        [task_createHostSession] = new(task_createHostSession, 2, "createHostSession", 0,
            Session_CreateHostSessionSuccess, Session_CreateHostSessionFailure, EngineTask_Work),
        [task_createNonMatchmakingSession] = new(task_createNonMatchmakingSession, 0x10, "createNonMatchmakingSession", 0,
            Session_CreateNonMatchmakingSessionSuccess, Session_CreateNonMatchmakingSessionFailure, Session_CreateNonMatchmakingSession),
        [task_findSessions] = new(task_findSessions, 2, "findSessions", 8,
            Session_FindSessionsSuccess_NotRetail, Session_FindSessionsFailure_NotRetail, EngineTask_Work),
        [task_modifySession] = new(task_modifySession, 2, "modifySession", 0,
            Session_ModifySessionSuccess, Session_ModifySessionFailure, EngineTask_Work),
        [task_createMigratedSession] = new(task_createMigratedSession, 2, "createMigratedSession", 0, null, null, null),
        [task_qosProbe] = new(task_qosProbe, 2, "qosProbe", 0, null, null, EngineTask_Work),
    };

    static TaskDefinition TaskDef(uint address) =>
        s_taskDefinitions.TryGetValue(address, out var def) ? def
            : throw new HksTrapException(address, $"TaskManager2: the task definition at {address:x8} is not transcribed");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006793c0: TaskManager2_Init: the free list links the 0x100 records (02a0be88, 0x3c apart; the last one's
    // next is 0), the in-progress list is empty, the payload pool (029fbe78, 0x10000 bytes) is zeroed, its rover and the
    // frame counter are 0, and the pool is one free block: header {0x1fff units, flags 1}.
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_Init()
    {
        uint record = s_taskRecords;
        M.W32(s_taskFreeList, record);
        M.W32(s_taskListHead, 0);
        do
        {
            M.W32(record, record + 0x3c);
            record += 0x3c;
        } while (record < 0x02a0fa4c);
        M.W32(0x02a0fa4c, 0);
        MemZero(s_taskPayloadPool, 0x10000);
        M.W32(s_taskPayloadRover, 0);
        M.W32(s_taskFrame, 0);
        M.W32(s_taskPayloadPool, 0x1fff);
        M.W32(s_taskPayloadPool + 4, 1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008c75e0: the task payload allocation (size on the stack): units = (size + 7) / 8; from the rover, the first
    // block whose header count >= units and whose flags are 1 (free), following count + 1 units (wrapping at 0x2000);
    // back at the rover: Com_Error(ERR_DROP, "Could not allocate %d bytes from task memory pool") and NULL. A found block
    // is split: header {units, 0}, the rest (when count - units > 0) a free block {rest - 1, 1} that becomes the rover.
    // Returns the unit after the header.
    // ---------------------------------------------------------------------------------------------------------------
    static uint TaskManager2_AllocPayload_desc(int size)
    {
        int rover = M.I32(s_taskPayloadRover);
        int units = (size + 7) / 8;
        int i = rover;
        while (true)
        {
            int count = M.I32(s_taskPayloadPool + (uint)i * 8);
            if (count >= units && (M.I32(s_taskPayloadPool + (uint)i * 8 + 4) & 1) == 1)
                break;
            int next = count + i + 1;
            next = next == 0x2000 ? 0 : next;
            if (next == rover)
            {
                Com_Error(1, $"Could not allocate {size} bytes from task memory pool\n");
                return 0;
            }
            i = next;
        }
        int blockCount = M.I32(s_taskPayloadPool + (uint)i * 8);
        int rest = blockCount - units;
        M.W32(s_taskPayloadPool + (uint)i * 8, units);
        M.W32(s_taskPayloadPool + (uint)i * 8 + 4, 0);
        int after = units + 1 + i;
        after = after == 0x2000 ? 0 : after;
        if (rest > 0)
        {
            M.W32(s_taskPayloadPool + (uint)after * 8, rest - 1);
            M.W32(s_taskPayloadPool + (uint)after * 8 + 4, 1);
        }
        M.W32(s_taskPayloadRover, after);
        return s_taskPayloadPool + (uint)i * 8 + 8;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008c7560 [ESI = header index, EAX = units]: the payload free. The next block (index + count + 1, wrapping at
    // 0x2000), when it lies above and is free, is merged (its units + 1 added, its header poisoned fe66fe77 / fe44fe55,
    // the rover moved here when it pointed at it); then this header = {units, 1}.
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_FreePayload_desc(int index, int units)
    {
        int next = M.I32(s_taskPayloadPool + (uint)index * 8) + 1 + index;
        next = next == 0x2000 ? 0 : next;
        if (next > index && (M.I32(s_taskPayloadPool + (uint)next * 8 + 4) & 1) == 1)
        {
            units += M.I32(s_taskPayloadPool + (uint)next * 8) + 1;
            M.W32(s_taskPayloadPool + (uint)next * 8, 0xfe66fe77);
            M.W32(s_taskPayloadPool + (uint)next * 8 + 4, 0xfe44fe55);
            if (M.I32(s_taskPayloadRover) == next)
                M.W32(s_taskPayloadRover, index);
        }
        M.W32(s_taskPayloadPool + (uint)index * 8, units);
        M.W32(s_taskPayloadPool + (uint)index * 8 + 4, (units >> 31) | 1);
    }

    /// <summary>The free call sites' arguments (006fcd4b / 008c7783): index = (payload - pool) / 8 - 1, units =
    /// (size + 7) / 8, only when the definition has a payload size and the task a payload.</summary>
    static void TaskManager2_FreeTaskPayload_desc(uint task)
    {
        uint payload = M.U32(task + 0x34);
        int size = TaskDef(M.U32(task + 4)).PayloadSize;
        if (payload != 0 && size > 0)
            TaskManager2_FreePayload_desc((int)((payload - s_taskPayloadPool) >> 3) - 1, (size + 7) / 8);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00662f90: TaskManager2_CreateTask(definition, controller, parent, timeout). No free record: NULL. Otherwise
    // the head of the free list is taken and set up: next 0, parent 0, definition, start time and time now, the next
    // id, the controller, +0x1c 0, a payload of the definition's size (0 without one), the current frame, state 1,
    // the three bytes +0x38..+0x3a and the delay +0x28 cleared, the remote-task reference released (the port never
    // holds one) and cleared; the timeout by flags: 2 -> -1 stays -1, 0 -> 300000, else the argument; 4 -> 0 ->
    // 300000, else the argument; 0x10 -> 0 -> 600000, else the argument; 8 -> the parent is stored and marked
    // (parent +0x38 = 1).
    // ---------------------------------------------------------------------------------------------------------------
    static uint TaskManager2_CreateTask(uint definition, int controller, uint parent, int timeout)
    {
        uint task = M.U32(s_taskFreeList);
        if (task == 0)
            return 0;
        var def = TaskDef(definition);
        M.W32(s_taskFreeList, M.U32(task));
        M.W32(task + 0x0, 0);
        M.W32(task + 0x30, 0);
        M.W32(task + 0x4, definition);
        M.W32(task + 0x20, Now());
        int id = M.I32(s_taskNextId);
        M.W32(task + 0x18, id);
        M.W32(s_taskNextId, id + 1);
        M.W32(task + 0xc, controller);
        M.W32(task + 0x1c, 0);
        M.W32(task + 0x34, def.PayloadSize > 0 ? TaskManager2_AllocPayload_desc(def.PayloadSize) : 0);
        M.W32(task + 0x10, M.U32(s_taskFrame));
        M.W32(task + 0x14, Now());
        M.W32(task + 0x8, 1);
        M.W16(task + 0x38, 0);
        M.W8(task + 0x3a, 0);
        M.W32(task + 0x28, 0);
        // 00663016: the record's previous bdRemoteTask reference (a finished record keeps it until here) is released (recomp
        // TaskManager::ReleaseRemote: drop one reference, delete at 0, clear the field). The port's reference is the engine call list.
        ReleaseRemote_desc(task);
        EngineTask_Forget(task);
        if ((def.Flags & 2) != 0)
            M.W32(task + 0x24, timeout == -1 ? -1 : timeout == 0 ? 0x493e0 : timeout);
        if ((def.Flags & 4) != 0)
            M.W32(task + 0x24, timeout == 0 ? 0x493e0 : timeout);
        if ((def.Flags & 0x10) != 0)
            M.W32(task + 0x24, timeout == 0 ? 0x927c0 : timeout);
        if ((def.Flags & 8) != 0)
        {
            M.W32(task + 0x30, parent);
            if (parent != 0)
                M.W8(parent + 0x38, 1);
        }
        return task;
    }

    /// <summary>t6mp 006ed240: TaskManager2_TaskIsInProgress: state 2, 4 or 5.</summary>
    static bool TaskManager2_TaskIsInProgress(uint task)
    {
        int state = M.I32(task + 8);
        return state == 2 || state == 4 || state == 5;
    }

    /// <summary>t6mp 005f4eb0: TaskManager2_TaskGetInProgress(definition): the first listed task in progress, not
    /// cancelled (+0x39), of that definition; 0 when none.</summary>
    static uint TaskManager2_TaskGetInProgress(uint definition)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (TaskManager2_TaskIsInProgress(task) && M.U8(task + 0x39) == 0 && M.U32(task + 4) == definition)
                return task;
        }
        return 0;
    }

    /// <summary>t6mp 00455d70: TaskManager2_CountTasksInProgress(definition): the listed tasks in progress, not
    /// cancelled, of that definition (any definition for 0).</summary>
    internal static int TaskManager2_CountTasksInProgress(uint definition)
    {
        int count = 0;
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (TaskManager2_TaskIsInProgress(task) && M.U8(task + 0x39) == 0 &&
                (M.U32(task + 4) == definition || definition == 0))
                ++count;
        }
        return count;
    }

    /// <summary>t6mp 0054b360: TaskManager2_ClearTasks(definition): every listed task of that definition is marked
    /// cancelled (+0x39 = 1).</summary>
    static void TaskManager2_ClearTasks(uint definition)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (M.U32(task + 4) == definition)
                M.W8(task + 0x39, 1);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004c5bf0 (TaskManager2_EnumTasksInProgress(fn, arg)) with the one callback the session code passes, 00510cf0
    // (the session task finder: finder {definition, session, result}: a task of that definition whose session -- the
    // payload's +4 for createHostSession / createNonMatchmakingSession, the payload word itself otherwise -- is the
    // session stores itself as the result; the last match wins).
    // ---------------------------------------------------------------------------------------------------------------
    static uint TaskManager2_FindSessionTask_desc(uint definition, uint session)
    {
        uint result = 0;
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (!TaskManager2_TaskIsInProgress(task))
                continue;
            if (M.U32(task + 4) != definition)
                continue;
            uint payload = M.U32(task + 0x34);
            uint taskSession = definition is task_createHostSession or task_createNonMatchmakingSession ? M.U32(payload + 4) : payload;
            if (taskSession == session)
                result = task;
        }
        return result;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005c0820 (descriptive TaskManager2_StartLocalTask_desc): a non-NULL task gets state 2 and is linked at the
    // head of the in-progress list.
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_StartLocalTask_desc(uint task)
    {
        if (task == 0)
            return;
        M.W32(task + 8, 2);
        M.W32(task, M.U32(s_taskListHead));
        M.W32(s_taskListHead, task);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004cd410: TaskManager2_TaskFrame(controller). Not for -1. The frame counter (02a0be7c) and the depth
    // (02a0be84) go up; every listed task of the controller not yet processed this frame: cancelled -> state 8 (the
    // remote reference cancelled for a remote definition); else, in progress (2 / 4 / 5): a remote definition (2)
    // 00475900, an XOverlapped one (4) "XOverlapped task (%s) created on unsupported platform" (Com_Error level 0), a
    // platform one (8) 006f0e90, a local one (0x10) 00473b10; then its frame and time are stamped. The depth goes down
    // and at 0 the completions run (006fccf0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void TaskManager2_TaskFrame(int controller)
    {
        if (controller == -1)
            return;
        M.W32(s_taskFrame, M.I32(s_taskFrame) + 1);
        M.W32(s_taskFrameDepth, M.I32(s_taskFrameDepth) + 1);
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (M.U32(task + 0x10) == M.U32(s_taskFrame) || M.I32(task + 0xc) != controller)
                continue;
            var def = TaskDef(M.U32(task + 4));
            if (M.U8(task + 0x39) != 0)
            {
                M.W32(task + 8, 8);
                // NOT RETAIL (004cd481's cancel of the bdRemoteTask): the engine task's calls are abandoned.
                if ((def.Flags & 2) != 0 && Remote_Has_desc(task))
                    EngineTask_Abandon(task, def);
            }
            else if (M.I32(task + 8) != 3 && TaskManager2_TaskIsInProgress(task))
            {
                if ((def.Flags & 2) != 0)
                    TaskManager2_ProcessRemote_desc(task);      // 00475900 (recomp TaskManager::ProcessRemote), Party.Tasks.Remote.cs
                if ((def.Flags & 4) != 0)
                    Com_Error(0, $"XOverlapped task ({def.Name}) created on unsupported platform\n");
                if ((def.Flags & 8) != 0)
                    TaskManager2_ProcessNested_desc(task);      // 006f0e90 (recomp TaskManager::ProcessNested)
                if ((def.Flags & 0x10) != 0)
                    TaskManager2_ProcessLocalTask_desc(task);
            }
            M.W32(task + 0x10, M.U32(s_taskFrame));
            M.W32(task + 0x14, Now());
        }
        M.W32(s_taskFrameDepth, M.I32(s_taskFrameDepth) - 1);
        if (M.I32(s_taskFrameDepth) == 0)
            TaskManager2_CompleteTasks_desc(controller);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00473b10 (descriptive TaskManager2_ProcessLocalTask_desc): only in state 2 and once the delay (+0x28) since
    // the start (+0x20) has passed: r = the definition's work (+0x18). 1: state 3, the success callback (+0x10) unless
    // +0x3a -- false puts the task back to state 2 --, else state 6 and 008c76b0. 2: state 3, the failure callback
    // (+0x14) unless +0x3a -- false back to state 2 --, else state 7 and 008c76b0. 0 (in progress): nothing.
    // 008c76b0 releases a remote definition's bdRemoteTask reference (none for a local task).
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_ProcessLocalTask_desc(uint task)
    {
        if (M.I32(task + 8) != 2)
            return;
        if (Now() - M.I32(task + 0x20) < M.I32(task + 0x28))
            return;
        var def = TaskDef(M.U32(task + 4));
        int result = def.Work!(task);
        if (result == 1)
        {
            M.W32(task + 8, 3);
            if (def.Success != null && M.U8(task + 0x3a) == 0 && !def.Success(task))
            {
                M.W32(task + 8, 2);
                return;
            }
            M.W32(task + 8, 6);
        }
        else if (result == 2)
        {
            M.W32(task + 8, 3);
            if (def.Failure != null && M.U8(task + 0x3a) == 0 && !def.Failure(task))
            {
                M.W32(task + 8, 2);
                return;
            }
            M.W32(task + 8, 7);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fccf0 (descriptive TaskManager2_CompleteTasks_desc(controller)): not connected to Demonware (0056f690:
    // the Live user record's connectionState != 10) -> 008c76d0(controller) fails the controller's remote / platform
    // tasks. Then every listed task of the controller: in state 3 or in progress, a timed-out non-platform task (timeout
    // != -1, stamped less than 10 s ago, started longer than its timeout ago) is failed (008c77e0); any other state is
    // finished: its payload freed, definition and payload cleared, the record back on the free list, unlinked.
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_CompleteTasks_desc(int controller)
    {
        if (!Live_IsConnectedToDemonware_desc(controller))
            TaskManager2_FailRemoteTasks_desc(controller);
        uint link = s_taskListHead;
        while (M.U32(link) != 0)
        {
            uint task = M.U32(link);
            uint next = M.U32(task);
            if (M.I32(task + 0xc) != controller)
            {
                link = task;
                continue;
            }
            if (M.I32(task + 8) == 3 || TaskManager2_TaskIsInProgress(task))
            {
                var def = TaskDef(M.U32(task + 4));
                if ((def.Flags & 8) == 0 && M.I32(task + 0x24) != -1 && (uint)(Now() - M.I32(task + 0x14)) < 0x2710 &&
                    Now() - M.I32(task + 0x20) > M.I32(task + 0x24))
                    TaskManager2_TimeoutTask_desc(task);
                link = task;
                continue;
            }
            EngineTask_Forget(task);
            TaskManager2_FreeTaskPayload_desc(task);
            M.W32(task + 0x34, 0);
            M.W32(task + 4, 0);
            M.W32(task, M.U32(s_taskFreeList));
            M.W32(s_taskFreeList, task);
            M.W32(link, next);
        }
    }

    /// <summary>t6mp 0056f690: s_winUserData[controller].connectionState == 10.</summary>
    static bool Live_IsConnectedToDemonware_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x0056f690, $"s_winUserData[{controller}]: PC has one Live user record");
        return E.liveConnectionState == 10;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008c76d0 (descriptive TaskManager2_FailRemoteTasks_desc(controller, -1 = all)): every listed task of the
    // controller in progress whose definition is remote (2) or platform (8): the failure callback unless +0x3a, state
    // 8, the remote reference cancelled, the payload freed, the record freed and unlinked. The offline path never has
    // one; reaching one is a loud trap (its remote reference is Demonware's).
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_FailRemoteTasks_desc(int controller)
    {
        for (uint task = M.U32(s_taskListHead); task != 0; task = M.U32(task))
        {
            if (controller != -1 && M.I32(task + 0xc) != controller)
                continue;
            if (!TaskManager2_TaskIsInProgress(task))
                continue;
            var def = TaskDef(M.U32(task + 4));
            if ((def.Flags & 2) == 0 && (def.Flags & 8) == 0)
                continue;
            // Recomp TaskManager::FreeAllPending (008c76d0): "Task %s (%d) is set to cancelled", the failure callback unless +0x3a, state 8
            // (cancelled), the payload freed, the record freed and unlinked. State 3 while the callback runs (NOT RETAIL: the recomp leaves
            // the state; 3 keeps a callback that waits from re-entering this task). The record is freed and unlinked by CompleteTasks' own
            // pass that follows (a state 8 task is neither in progress nor completing), the payload with it. A remote task's calls are
            // abandoned (retail does not cancel the bdRemoteTask here; its reference is released when the record is reused, 00663016).
            // NOT RETAIL: no task_end telemetry (recomp ReportCompletion "cancelled").
            LuiCodSeam.Print($"Task {def.Name} ({M.I32(task + 0x20)}) is set to cancelled\n");
            M.W32(task + 8, 3);
            if (def.Failure != null && M.U8(task + 0x3a) == 0)
                def.Failure(task);
            if ((def.Flags & 2) != 0)
                EngineTask_Abandon(task, def);
            M.W32(task + 8, 8);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008c77e0 [ESI = task]: a task timed out: a remote definition's reference cancelled and released, the
    // failure callback unless +0x3a, then state 5 when +0x38 is clear, else 6... (state = (+0x38 == 0) * 2 + 5... as
    // `sete; lea eax,[eax+eax+5]`: 7 when +0x38 is 0, else 5).
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_TimeoutTask_desc(uint task)
    {
        var def = TaskDef(M.U32(task + 4));
        // 008c77f5: a remote definition's bdRemoteTask is held (refcount +1) while the failure callback runs; the port's call list is not
        // freed by a callback, so the hold has no effect. Recomp TaskManager::HandleTimeout: "Task %s timed out after %dms".
        LuiCodSeam.Print($"Task {def.Name} timed out after {Now() - M.I32(task + 0x20)}ms\n");
        // NOT RETAIL: no task_end telemetry (recomp ReportCompletion "timeout").
        if (def.Failure != null && M.U8(task + 0x3a) == 0)
            def.Failure(task);
        // 008c781e: bdRemoteTask::cancelTask, the hold dropped (delete at 0; the record's own reference stays until 00663016).
        // NOT RETAIL: the engine calls are abandoned. Nothing without a reference.
        if ((def.Flags & 2) != 0 && Remote_Has_desc(task))
            EngineTask_Abandon(task, def);
        M.W32(task + 8, (M.U8(task + 0x38) == 0 ? 1 : 0) * 2 + 5);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005477f0 (descriptive TaskManager2_WaitOnTask_desc(task, startTime, timeoutCheck)): while the task is in
    // progress: the Live user pump (00534480) and the task frame (004cd410) of its controller, Sleep(1); with
    // timeoutCheck, 10 s after startTime a task still in progress and not cancelled (00570d50: +0x39) is marked
    // cancelled (004d48b0: +0x39 = 1).
    // ---------------------------------------------------------------------------------------------------------------
    static void TaskManager2_WaitOnTask_desc(uint task, int startTime, bool timeoutCheck)
    {
        if (!TaskManager2_TaskIsInProgress(task))
            return;
        // NOT RETAIL: an engine task whose calls did not complete inline finishes in the engine's frame poll, which a blocking loop on the game
        // thread never reaches; it is not waited on (retail's session_nonblocking behaviour, the callbacks follow in a later frame).
        if (!EngineTask_BlocksWait(task))
            return;
        do
        {
            Live_UserPump_desc(M.I32(task + 0xc));
            TaskManager2_TaskFrame(M.I32(task + 0xc));
            (Lui.Lui.Engine ?? throw new InvalidOperationException("Lui.Engine is not set")).Sys_Sleep(1);
            if (timeoutCheck && Now() - startTime >= 0x2710 && TaskManager2_TaskIsInProgress(task) && M.U8(task + 0x39) == 0)
                M.W8(task + 0x39, 1);
        } while (TaskManager2_TaskIsInProgress(task));
    }

    // =================================================================================================================
    // The Live user pumps
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00534480 (descriptive Live_UserPump_desc(controller)) and t6mp 0067e600 (the same switch for controller 0,
    // Live_Base_Pump): nothing with G_ExitAfterConnectPaths; else by the Live user record's connectionState (0..0xb,
    // jump tables 0053456c / 0067e70c; above 0xb nothing). State 1 (WIN_STATUS_NOT_CONNECTED) -> 00923ea0: without a
    // logged-on Steam user (004aef10) the state becomes 0xc (offline) and stays. Every other arm is the Demonware
    // connection (ops2-pc-auth.prod.demonware.net ...): NOT RETAIL, the arms run on the engine's online services
    // (LiveOnline.cs: states 0, 1, 8, 9, 10 and 11; the Demonware DNS / ticket states 2..7 are skipped).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Live_UserPump_desc(int controller)
    {
        if (LuiCodGamerProfile.G_ExitAfterConnectPaths())
            return;
        if (controller != 0)
            throw new HksTrapException(0x00534495, $"s_winUserData[{controller}]: PC has one Live user record");
        int state = E.liveConnectionState;
        if ((uint)state > 0xb)
            return;
        Live_ConnectionStateArm_NotRetail(state);
    }

    // =================================================================================================================
    // The Demonware net status (dwNet*)
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004956b0: dwNetStart(online) (Live_Base_Init 0052f788 and Live_Init 006d8f7b pass 0 on a client). By
    // dwNetStatus (jump table 00495948): 3 / 4 (LAN starting / started) return unless online; 5 (online starting)
    // continues only for LAN; 6 returns; 0, 1, 2, 7 start: no bdNetImpl -> status 1; bdNetImpl::start with the STUN
    // server list (the online arm's) -> status online ? 5 : 3, else 0. The start is the IDwNetLayer seam.
    // ---------------------------------------------------------------------------------------------------------------
    public static void dwNetStart(bool online)
    {
        int status = M.I32(g_dwNetStatus);
        if (status is 3 or 4 && !online)
            return;
        if (status == 6)
            return;
        if (status == 5 && online)
            return;
        if (E.DwNet.Start(online))
            M.W32(g_dwNetStatus, online ? 5 : 3);
        else if (M.I32(g_dwNetStatus) != 0)
            M.W32(g_dwNetStatus, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0067c450: dwNetPump. bdNetImpl status 1 (starting) -> its pump (00a4be50, Demonware); status 2 (started):
    // dwNetStatus 3 -> 4, 5 -> 6, then the socket router's pump (0052af80 +0x10) and 0065eb00 (Demonware); a failed
    // net (-1, -2, -3): dwNetStatus 0 (5 -> also 018134d8 = 1).
    // ---------------------------------------------------------------------------------------------------------------
    static void dwNetPump()
    {
        int status = E.DwNet.Status();
        if (status == 2)
        {
            int net = M.I32(g_dwNetStatus);
            if (net == 3)
                M.W32(g_dwNetStatus, 4);
            else if (net == 5)
                M.W32(g_dwNetStatus, 6);
        }
        else if (status is -1 or -2 or -3)
        {
            M.W32(g_dwNetStatus, 0);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Live_Init's (006d8e50 region) MatchMakingInfo: `new MatchMakingInfo` (00a2cb00(0x180), ctor 006fc840) stored in
    // g_matchmakingInfo (0304f790), then dwNetStart(0) unless `dedicated`, and 0304f7e4 = 1. The ctor: the Demonware
    // base bdMatchMakingInfo (00a34120: bdSerializable vtable 00cc6b68, then 00cc6b78; bdSecurityID +4 filled 0x01;
    // +0x10c..+0x118 = 0; +0xc zeroed 0xff bytes), then vtable 00c700b0, +0x15c = 0.0f, +0x120 / +0x124 = 0, +0x13c =
    // 1000 (2000 on a dedicated server), +0x140 = 0, +0x144 = 0x82b, +0x148..+0x17c = 0 (0x15c excepted), +0x128 /
    // +0x130 (8 each) = 0, +0x138 = 0. The object lives on the modelled CRT heap. Run by the host at the boot position
    // of Live_Init (LuiCodHost.ComInit).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Live_Init_MatchMakingInfo(HksMemory mem, bool dedicated)
    {
        uint info = mem.SysAlloc(0x180, 8, "MatchMakingInfo (Live_Init 006d8f3e)");
        mem.Fill(info, 0, 0x180);
        mem.W32(info + 0x0, 0x00c700b0);
        mem.Fill(info + 4, 1, 8);
        mem.WF32(info + 0x15c, 0.0f);
        mem.W32(info + 0x13c, dedicated ? 0x7d0 : 0x3e8);
        mem.W32(info + 0x144, 0x82b);
        E.matchmakingInfo = info;
        if (!dedicated)
            dwNetStart(false);
    }
}
