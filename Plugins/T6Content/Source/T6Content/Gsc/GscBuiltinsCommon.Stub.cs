using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

// ============================================================================
// The stub function of a script instance: what a call to a function no loaded script exports resolves to
// (Scr_GetFunctionHandle answers gServerScriptStubFunction / gClientScriptStubFunction; Scr_ResetObjCompile 0053c7f0 writes
// the handler into the stub). The call is a builtin call like any other: the VM pops its parameters and the script goes on
// with an undefined result.
//
// t6mp 006e2a50 Scr_ServerStubFunctionUseError: push 0; call 004c7bc0. t6mp 00628bf0 Scr_ClientStubFunctionUseError: push 1;
// call 004c7bc0. t6mp 004c7bc0 Scr_StubErrorReport(inst) (server 00770b90): the dedicated build prints "ERROR!  Unimplemented
// %s script function called!" and the call stack; the client build keeps only the walk: with gScrVmPub[inst].function_count
// above 1, Scr_PrintPrevCodePos(inst, 1, gFs[inst].pos, 0) and, from the newest frame down to frame 1,
// Scr_PrintPrevCodePos(inst, 1, frame.pos, frame.localId == 0). Scr_PrintPrevCodePos (005543b0) prints nothing in t6mp.
// ============================================================================
internal static partial class GscBuiltinsCommon
{
    static void RegisterStub()
    {
        GscNatives.Register(GscLinkData.Scr_ServerStubFunctionUseError, Scr_StubErrorReport);
        GscNatives.Register(GscLinkData.Scr_ClientStubFunctionUseError, Scr_StubErrorReport);
    }

    // t6mp 004c7bc0. The instance argument of the two callers is the instance the VM is executing.
    static void Scr_StubErrorReport(GscInstance inst)
    {
        var vm = inst.gScrVmPub;
        if (vm.function_count <= 1)                                              // 004c7bce
            return;
        Scr_PrintPrevCodePos(inst, 1, inst.gFs.pos, 0);                          // 004c7be7
        for (int i = vm.function_count - 1; i >= 1; --i)                         // 004c7bf9..004c7c2b
            Scr_PrintPrevCodePos(inst, 1, vm.function_frame_start[i].pos, vm.function_frame_start[i].localId == 0 ? 1 : 0);
    }
}
