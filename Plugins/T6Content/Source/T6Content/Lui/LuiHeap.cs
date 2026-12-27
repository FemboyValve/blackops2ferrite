using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_heap.cpp / lui_heap.h: LUI's out-of-memory handler (unit S6-HEAP). LUI::LUI_Init (005501e0) stores it
// in HksStateSettings[3] (global_State+0x300), which hksM_outOfMemory (0061a5b0) calls before it throws
// "Error: Out of memory.".
// ============================================================================

internal static partial class Lui
{
    /// <summary>t6mp address of LUI_EmergencyGCFailure (the value LUI_Init stores in HksStateSettings.outOfMemory).</summary>
    public const uint T6_LUI_EmergencyGCFailure = 0x0049e650;

    // ---------------------------------------------------------------------------
    // t6mp 0049e650: LUI::LUI_EmergencyGCFailure. RETAIL NAME, prototype LUI.obj 8290db08
    // (?LUI_EmergencyGCFailure@LUI@@YAXPAUlua_State@@I@Z), matched on the t6mp body: critical section,
    // GarbageCollector::freeEmergencyMemoryReserve (005cab10) on L->l_G->gc, and only when it released something:
    // hks_traceback(L, L, 0, 0x20) (00617860, reached through the thunk 006fe230), pop the traceback string,
    // GarbageCollector::resetEmergencyMemoryReserve (006e1060); leave the section; Com_Error(0, "LUI: Out of memory")
    // as a tail jump. Differences from the prototype, t6mp transcribed: the critical section is 0x28 (CRITSECT_LUI) not
    // 0x2a, the four LUI_Interface_HKSLog dump lines and LUI_ReportMemoryUsage are absent from the PC body (the log
    // function is empty on PC, so the string arguments were dropped with it). The size argument is unused on PC.
    // ---------------------------------------------------------------------------
    public static void LUI_EmergencyGCFailure(uint L, uint size)
    {
        _ = size;
        Sys_EnterCriticalSection(CRITSECT_LUI);
        try
        {
            uint gc = L_G(L) + HL.global_State.gc;
            if (hksC_freeEmergencyMemoryReserve(gc) != 0)
            {
                hks_traceback(L, L, 0, 0x20);
                L_settop(L, L_top(L) - 8);
                hksC_resetEmergencyMemoryReserve(gc);
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_LUI);
        }
        Com_Error(ERR_FATAL, "LUI: Out of memory");
    }
}
