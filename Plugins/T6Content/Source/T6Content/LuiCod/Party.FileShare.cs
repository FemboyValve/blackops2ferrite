using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The "freeDemoMemory" console command (t6mp 0092b370; the front end's resetGameModes, codbase main/12, execs it when
// a lobby is chosen) and the file-share readiness tests it makes, transcribed from the decrypted t6mp image. The
// file-share tasks are TaskManager2 tasks (Party.Tasks.cs) of the definitions named below; the Demonware lobby
// service (bdLobbyService, one per controller at 01814300) answers only while connected (status 2), which the
// local-only network layer never is.
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>The file-share abort latch (t6mp 03226684), its controller (03226688) and time (0322668c).</summary>
    public bool fileShareAbortIssued;
    public int fileShareAbortController, fileShareAbortTime;

    /// <summary>The theater demo buffer (t6mp 03226678) and its size (0322667c): allocated only by demo playback /
    /// download, which the port does not run, so 0.</summary>
    public uint demoMemory, demoMemorySize;
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0092b370: freeDemoMemory. The primary controller (00576cc0: the primary local client's record at 02560874
    // when its localClientNum matches, else -1). When the file share is not idle (00548350(controller, 0) false), no
    // abort is latched (03226684) and more than 250 ms passed since the last one (Sys_Milliseconds 005bd480 -
    // 0322668c), "fileShareAbortOperation" is executed for the controller (0064b3b0) and the latch set. Then the demo
    // memory (005d5910: 03226678 != 0) is freed (004f5220 with 005cfc30's size).
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_FreeDemoMemory_f()
    {
        var e = E;
        int controller = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
        if (!FileShare_IsIdle_desc(controller, false) && !e.fileShareAbortIssued && Now() - e.fileShareAbortTime > 0xfa)
        {
            throw new HksTrapException(0x0092b3a1,
                "freeDemoMemory with a busy file share: Cmd_ExecuteSingleCommand(\"fileShareAbortOperation\") (0064b3b0)");
        }
        if (e.demoMemory != 0)
            throw new HksTrapException(0x004f5220, "freeDemoMemory with an allocated theater demo buffer");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00548350 (descriptive FileShare_IsIdle): no task of the definitions 00c8a418 / 00c8a438 in progress
    // (005cbc00 = 005f4eb0 != 0) and 0042c1c0(controller, flag).
    // ---------------------------------------------------------------------------------------------------------------
    static bool FileShare_IsIdle_desc(int controller, bool flag)
    {
        bool busy = TaskManager2_TaskGetInProgress(0x00c8a418) != 0;
        bool busy2 = TaskManager2_TaskGetInProgress(0x00c8a438) != 0;
        if (busy || busy2)
            return false;
        return FileShare_TasksIdle_desc(controller, flag);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0042c1c0: none of the file-share / storage tasks 00c8afb8, 00c8afd8, 00c8aff8, 00c8b018, (flag clear:
    // 00c8b038), 00c8b058, 00c8b078, 00c8b098, 00c8b0b8, 00c8b0d8, 00c8b0f8 in progress; then flag set -> true, else
    // 006199a0(controller).
    // ---------------------------------------------------------------------------------------------------------------
    static bool FileShare_TasksIdle_desc(int controller, bool flag)
    {
        bool any = false;
        foreach (uint definition in (ReadOnlySpan<uint>)[0x00c8afb8, 0x00c8afd8, 0x00c8aff8, 0x00c8b018])
            any |= TaskManager2_TaskGetInProgress(definition) != 0;
        bool local = !flag && TaskManager2_TaskGetInProgress(0x00c8b038) != 0;
        any |= TaskManager2_TaskGetInProgress(0x00c8b058) != 0 || local;
        foreach (uint definition in (ReadOnlySpan<uint>)[0x00c8b078, 0x00c8b098, 0x00c8b0b8, 0x00c8b0d8, 0x00c8b0f8])
            any |= TaskManager2_TaskGetInProgress(definition) != 0;
        if (any)
            return false;
        return flag || FileShare_LobbyServiceIdle_desc(controller);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006199a0: the controller's bdLobbyService (004f8ae0 / 006fe480: created on first use at 01814300 +
    // controller * 4, returned only while its status (00a31180) is 2 = connected) has neither its content-streaming
    // (00a31750) nor its storage (00a317e0) service busy (00a361a0). Not connected: both NULL -> true.
    // ---------------------------------------------------------------------------------------------------------------
    static bool FileShare_LobbyServiceIdle_desc(int controller)
    {
        // Connected: NOT RETAIL, the engine's connection has no bdLobbyService content-streaming / storage services: never busy.
        return true;
    }
}
