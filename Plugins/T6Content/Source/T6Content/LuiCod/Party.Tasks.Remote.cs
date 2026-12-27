using Ferrite.Managed;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// TaskManager2's remote (Demonware, flag 2) and nested (platform, flag 8) arms: poll, failure, timeout, release. Retail t6mp addresses in
// each banner; the bodies follow the recomp's TaskManager (Engine/src/Core/TaskManager.cpp: ProcessRemote, ProcessNested, FreeAllPending,
// HandleTimeout, ReleaseRemote) [recomp-unproven against the t6mp asm]. The bdRemoteTask (TaskRecord +0x2c) is NOT RETAIL the engine call
// list of the record (EngineTaskState, Party.EngineSession.cs): its status comes from the IT6Online calls the native online plugin completes.
// ============================================================================

internal static partial class LuiCodParty
{
    /// <summary>A bdRemoteTask reference is held: +0x2c, or an engine call list not released yet.</summary>
    static bool Remote_Has_desc(uint task) =>
        M.U32(task + 0x2c) != 0 || (PE.Tasks.TryGetValue(task, out var state) && !state.Released);

    /// <summary>Recomp TaskManager::ReleaseRemote (00663016 in CreateTask, 00475900 / 006f0e90 on completion): the reference dropped, +0x2c
    /// cleared. The call list stays readable until the record is freed.</summary>
    static void ReleaseRemote_desc(uint task)
    {
        M.W32(task + 0x2c, 0);
        if (PE.Tasks.TryGetValue(task, out var state))
            state.Released = true;
    }

    // bdLobbyErrorCode values (recomp ghidra_types.h). NOT RETAIL: retail reads the code from the server's answer; here it is mapped from the
    // engine result. The names are the enumerators' (dwLobbyErrorCodeToString's text is not verified).
    const int BD_TOO_MANY_TASKS = 1, BD_ACCESS_DENIED = 101, BD_PARAM_PARSE_ERROR = 106, BD_SERVICE_NOT_AVAILABLE = 108,
              BD_CONNECTION_RESET = 109, BD_LOBBY_PROTOCOL_VERSION_FAILURE = 111, BD_LOBBY_INTERNAL_FAILURE = 112, BD_NO_FILE = 1000;

    static string BdLobbyErrorName(int code) => code switch
    {
        0 => "BD_NO_ERROR",
        BD_TOO_MANY_TASKS => "BD_TOO_MANY_TASKS",
        BD_ACCESS_DENIED => "BD_ACCESS_DENIED",
        BD_PARAM_PARSE_ERROR => "BD_PARAM_PARSE_ERROR",
        BD_SERVICE_NOT_AVAILABLE => "BD_SERVICE_NOT_AVAILABLE",
        BD_CONNECTION_RESET => "BD_CONNECTION_RESET",
        BD_LOBBY_PROTOCOL_VERSION_FAILURE => "BD_LOBBY_PROTOCOL_VERSION_FAILURE",
        BD_LOBBY_INTERNAL_FAILURE => "BD_LOBBY_INTERNAL_FAILURE",
        BD_NO_FILE => "BD_NO_FILE",
        _ => "BD_UNKNOWN",
    };

    static int BdLobbyErrorOf(OnlineResultCode code) => code switch
    {
        OnlineResultCode.ServiceUnavailable or OnlineResultCode.NotSignedIn or OnlineResultCode.NotSupported => BD_SERVICE_NOT_AVAILABLE,
        OnlineResultCode.NetworkError => BD_CONNECTION_RESET,
        OnlineResultCode.AccessDenied or OnlineResultCode.PrivilegeDenied or OnlineResultCode.Banned or OnlineResultCode.AgeRestricted => BD_ACCESS_DENIED,
        OnlineResultCode.VersionMismatch => BD_LOBBY_PROTOCOL_VERSION_FAILURE,
        OnlineResultCode.RateLimited or OnlineResultCode.Busy => BD_TOO_MANY_TASKS,
        OnlineResultCode.InvalidArgument => BD_PARAM_PARSE_ERROR,
        _ => BD_LOBBY_INTERNAL_FAILURE,
    };

    /// <summary>
    /// The bdRemoteTask's status (recomp TaskManager::RemoteStatus): 1 pending, 2 done, 3 failed, 4 timed out, 5 cancelled. NOT RETAIL: derived
    /// from the engine calls the task started (a Timeout result is 4, Cancelled 5); no calls (no online service / kind, or a task nothing
    /// started: it never reached a server) fail with BD_SERVICE_NOT_AVAILABLE.
    /// </summary>
    static int EngineTask_RemoteStatus_desc(uint task, out int bdError)
    {
        bdError = 0;
        if (!PE.Tasks.TryGetValue(task, out var state) || state.Unavailable)
        {
            bdError = BD_SERVICE_NOT_AVAILABLE;
            return 3;
        }
        foreach (var op in state.Ops)
        {
            if (!op.IsDone)
                return 1;
        }
        foreach (var op in state.Ops)
        {
            if (!op.IsFailed)
                continue;
            state.Failure = op.Result;
            bdError = BdLobbyErrorOf(op.Result.Code);
            return op.Result.Code == OnlineResultCode.Timeout ? 4 : op.Result.Code == OnlineResultCode.Cancelled ? 5 : 3;
        }
        return 2;
    }

    /// <summary>Recomp TaskManager::IsTimedIn: the delay (+0x28) since the start (+0x20) has passed.</summary>
    static bool TaskManager2_IsTimedIn(uint task) => Now() - M.I32(task + 0x20) >= M.I32(task + 0x28);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00475900 (recomp TaskManager::ProcessRemote): only in state 2. The bdRemoteTask's status: below 2 or above 5 nothing (pending);
    // done (2) or failed (3) wait for the delay. State 3 (in callback); the success (done) or failure callback unless +0x3a: false puts the
    // task back to 2. Done: "Demonware task '%s'(%d) for controller %d completed in %dms", state 6 (4 for a child); failed: state 7 (5 for a
    // child), "... failed [%s (%d)] after %dms"; timed out (4) / cancelled (5): the "timed out after" / "cancelled after" lines, state 7 / 5.
    // A non-child task's bdRemoteTask is released (ReleaseRemote). NOT RETAIL: the task_end telemetry (ReportCompletion) is not sent and the
    // transaction id is 0.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void TaskManager2_ProcessRemote_desc(uint task)
    {
        if (M.I32(task + 8) != 2)
            return;
        var def = TaskDef(M.U32(task + 4));
        int status = EngineTask_RemoteStatus_desc(task, out int error);
        if (status < 2 || status > 5)
            return;
        if ((status == 2 || status == 3) && !TaskManager2_IsTimedIn(task))
            return;
        M.W32(task + 8, 3);
        var callback = status == 2 ? def.Success : def.Failure;
        if (callback != null && M.U8(task + 0x3a) == 0 && !callback(task))
        {
            M.W32(task + 8, 2);
            return;
        }
        bool child = M.U8(task + 0x38) != 0;
        int start = M.I32(task + 0x20);
        int elapsed = Now() - start;
        int controller = M.I32(task + 0xc);
        if (status == 2)
        {
            LuiCodSeam.Print($"Demonware task '{def.Name}'({start}) for controller {controller} completed in {elapsed}ms (transaction ID: 0)\n");
            M.W32(task + 8, child ? 4 : 6);
        }
        else
        {
            if (status == 3)
                LuiCodSeam.Print($"Demonware task '{def.Name}'({start}) for controller {controller} failed [{BdLobbyErrorName(error)} ({error})] after {elapsed}ms (transaction ID: 0)\n");
            else if (status == 4)
                LuiCodSeam.Print($"Demonware task '{def.Name}' for controller {controller} timed out after {elapsed}ms (transaction ID: 0)\n");
            else
                LuiCodSeam.Print($"Demonware task '{def.Name}' for controller {controller} cancelled after {elapsed}ms (transaction ID: 0)\n");
            M.W32(task + 8, child ? 5 : 7);
        }
        if (!child)
            ReleaseRemote_desc(task);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006f0e90 (recomp TaskManager::ProcessNested): only in state 2. The task takes the state of its nested task (+0x30; a missing or
    // invalid one fails it). Neither completed (4 / 6) nor failed (5 / 7): nothing (NOT RETAIL: the recomp leaves the child's state in the
    // task, which would then never be polled again; the port keeps 2). State 3; the success / failure callback unless +0x3a (false: back to
    // 2). Completed: the nested task's state 6, the task 6 (4 for a child), the nested task's bdRemoteTask released; failed: the nested task
    // (when valid) 7, the task 7 (5 for a child). NOT RETAIL: no task_end telemetry.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void TaskManager2_ProcessNested_desc(uint task)
    {
        if (M.I32(task + 8) != 2)
            return;
        var def = TaskDef(M.U32(task + 4));
        uint nested = M.U32(task + 0x30);
        int childState = nested == 0 || M.I32(nested + 8) == 0 ? 7 : M.I32(nested + 8);
        bool succeeded = childState is 4 or 6;
        bool failed = childState is 5 or 7;
        if (!succeeded && !failed)
            return;
        M.W32(task + 8, 3);
        var callback = succeeded ? def.Success : def.Failure;
        if (callback != null && M.U8(task + 0x3a) == 0 && !callback(task))
        {
            M.W32(task + 8, 2);
            return;
        }
        bool child = M.U8(task + 0x38) != 0;
        int start = M.I32(task + 0x20);
        int controller = M.I32(task + 0xc);
        if (succeeded)
        {
            LuiCodSeam.Print($"Nested task '{def.Name}'(startms {start}) for controller {controller} completed in {Now() - start}ms\n");
            M.W32(nested + 8, 6);
            M.W32(task + 8, child ? 4 : 6);
            if (Remote_Has_desc(nested))
                ReleaseRemote_desc(nested);
        }
        else
        {
            LuiCodSeam.Print($"Nested task '{def.Name}'({start}) for controller {controller} failed in {Now() - start}ms\n");
            if (nested != 0 && M.I32(nested + 8) != 0)
                M.W32(nested + 8, 7);
            M.W32(task + 8, child ? 5 : 7);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Offline test seams (T6ContentTests: online-sessions). NOT RETAIL.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The test clock (null: Sys_Milliseconds).</summary>
    internal static Func<int>? TestClock;

    internal static void TaskTest_Map(HksMemory mem)
    {
        if (!mem.IsMapped(TaskBlockStart, 4))
            mem.Map(TaskBlockStart, TaskBlockEnd - TaskBlockStart, "t6mp .bss 029fbe78 TaskManager2");
        TaskManager2_Init();
    }

    internal static uint TaskTest_Register(uint address, uint flags, string name, Func<uint, bool>? success, Func<uint, bool>? failure)
    {
        s_taskDefinitions[address] = new TaskDefinition(address, flags, name, 0, success == null ? null : t => success(t),
                                                         failure == null ? null : t => failure(t), null);
        return address;
    }

    internal static uint TaskTest_Start(uint definition, int controller, uint child, int timeout, IEnumerable<T6OnlineOp>? ops, bool unavailable = false)
    {
        uint task = TaskManager2_CreateTask(definition, controller, child, timeout);
        if (ops != null || unavailable)
        {
            var state = new EngineTaskState { Unavailable = unavailable };
            if (ops != null)
                state.Ops.AddRange(ops);
            PE.Tasks[task] = state;
        }
        TaskManager2_StartLocalTask_desc(task);
        return task;
    }

    internal static uint TaskTest_Create(uint definition, int controller, uint child, int timeout) => TaskManager2_CreateTask(definition, controller, child, timeout);
    internal static void TaskTest_StartCreated(uint task) => TaskManager2_StartLocalTask_desc(task);
    internal static bool TaskTest_IsFree(uint task) => M.U32(task + 4) == 0;
    internal static int TaskTest_State(uint task) => M.I32(task + 8);
    internal static bool TaskTest_Abandoned(uint task) => PE.Tasks.TryGetValue(task, out var s) && s.Abandoned;
}
