using T6.Content.Loader;

namespace T6.Content.Gsc;

// ============================================================================
// The script error core: Scr_ErrorInternal (the longjmp into the running VM_Execute, or the terminal report) and
// RuntimeError (cscr_parser: the call stack print and the terminal Com_Error). t6mp prints nothing for a non-terminal
// error unless developer is set; a terminal one is Com_Error(ERR_SCRIPT (5) / ERR_SCRIPT_DROP (6), ...).
// ============================================================================

internal static partial class GscVm
{
    /// <summary>errorParm_t ERR_SCRIPT: RuntimeError's Com_Error code is ERR_SCRIPT + terminal_error.</summary>
    public const int ERR_SCRIPT = 5;

    // ===== t6mp 008f3ef0: Scr_ErrorInternal (server 0077ac00) =====
    // (eax = inst). Outside evaluate and script loading: developer with gScrVmGlob.loading makes every error terminal;
    // a non-terminal error inside a running script (function_count or debugCode) longjmps to the innermost VM_Execute
    // (g_script_error[inst][g_script_error_level[inst]]). Every other case reports through RuntimeError, which only
    // acts for developer or a terminal error; evaluate / script_loading return for a non-terminal one.
    public static void Scr_ErrorInternal(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        if (!inst.gScrVarPub.evaluate && !inst.gScrCompilePub.script_loading)
        {
            if (inst.gScrVarPub.developer && inst.gScrVmGlob.loading != 0)
                vm.terminal_error = true;
            if (!vm.terminal_error && (vm.function_count != 0 || vm.debugCode))
                throw new GscScriptErrorException(inst.inst, inst.g_script_error_level);
        }
        else if (!vm.terminal_error)
        {
            return;
        }
        RuntimeError(inst, inst.gFs.pos, 0, inst.gScrVarPub.error_message, "Terminal script error");
    }

    // ===== t6mp 005ff040: RuntimeError (server 00773080) =====
    // (inst, codePos, index, msg, dialogMessage). Nothing without developer or a terminal error. debugCode: only the
    // terminal case goes on. Else the error position and the call stack print through Scr_PrintPrevCodePos (channel
    // 0x15 when the error aborts (abort_on_error or terminal), else 8; each frame on channel 0 from the innermost,
    // "top" when its localId is 0 (a VM_Execute entry frame), the outermost last); a non-aborting error ends there. An aborting one is
    // Com_Error(ERR_SCRIPT + terminal_error, "\x15%s script runtime error\n%s%s%s\n%s:%d\n", "client" / "server", msg,
    // "\n" and dialogMessage when there is one (else "" and ""), the file of codePos - 1 and its line + 1).
    public static void RuntimeError(GscInstance inst, uint codePos, int index, string? msg, string? dialogMessage)
    {
        inst.RuntimeErrorObserver?.Invoke(inst, codePos, index, msg, dialogMessage);
        scrVmPub_t vm = inst.gScrVmPub;
        if (!inst.gScrVarPub.developer && !vm.terminal_error)
            return;
        bool abort_terminal;
        if (vm.debugCode)
        {
            abort_terminal = vm.terminal_error;
        }
        else
        {
            abort_terminal = vm.abort_on_error || vm.terminal_error;
            Scr_PrintPrevCodePos(inst, abort_terminal ? 0x15 : 8, codePos, index);
            if (vm.function_count != 0)
            {
                for (int i = vm.function_count - 1; i >= 1; --i)
                {
                    Scr_PrintPrevCodePos(inst, 0, vm.function_frame_start[i].pos,
                        vm.function_frame_start[i].localId == 0 ? 1 : 0);
                }
                Scr_PrintPrevCodePos(inst, 0, vm.function_frame_start[0].pos, 1);
            }
        }
        if (!abort_terminal)
            return;
        GscObjCompiler.Scr_GetFileAndLineNum(inst, codePos - 1, out string filename, out int lineNum, out _);
        string sep = dialogMessage != null ? "\n" : "";
        string dialog = dialogMessage ?? "";
        GscSys.Com_Error(ERR_SCRIPT + (vm.terminal_error ? 1 : 0), GscFormat.va("\x15%s script runtime error\n%s%s%s\n%s:%d\n",
            inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT ? "client" : "server", msg ?? "", sep, dialog, filename,
            lineNum + 1));
    }

    // ===== t6mp 005543b0: Scr_PrintPrevCodePos (server 00772d10) =====
    // (inst, channel, codePos, index). t6mp keeps the lookups and drops the prints: nothing for a NULL position or
    // g_EndPos, nor without developer on a non-dedicated host (Dvar_GetInt(dedicated) 00441060 on [02562bc0]); else
    // Scr_GetFileAndLineNum(codePos - 1), then (a line found) a walk over the source line's leading blanks, or (no
    // line) over the next 64 code bytes to their first NUL; neither result is used.
    public static void Scr_PrintPrevCodePos(GscInstance inst, int channel, uint codePos, int index)
    {
        _ = channel;
        _ = index;
        if (codePos == 0 || codePos == g_EndPos)
            return;
        if (!inst.gScrVarPub.developer && LuiCod.Dvars.Dvar_GetInt(Host(inst).Dvars.Dvar_FindVar("dedicated")) == 0)
            return;
        GscObjCompiler.Scr_GetFileAndLineNum(inst, codePos - 1, out _, out int lineNum, out string sourceLine);
        if (lineNum >= 0)
        {
            for (int i = 0; i < sourceLine.Length && (sourceLine[i] == ' ' || sourceLine[i] == '	'); ++i)
            {
            }
            return;
        }
        XMemory code = CodeMemory(inst);
        for (uint i = 0; i < 0x40 && CodeU8(code, codePos + i) != 0; ++i)
        {
        }
    }

    /// <summary>The engine around the VM: an instance without a host is a loud trap at its first engine read.</summary>
    static IGscHost Host(GscInstance inst) =>
        inst.host ?? throw new GscTrapException(0x008f55b0, "GSC VM: no IGscHost attached to the instance");

    /// <summary>scr_const (GScr_LoadConsts): unset is a loud trap.</summary>
    static GscScrConst ScrConst(GscInstance inst) =>
        inst.scr_const ?? throw new GscTrapException(0x00565f30, "GSC VM: scr_const is not loaded (GScr_LoadConsts)");
}
