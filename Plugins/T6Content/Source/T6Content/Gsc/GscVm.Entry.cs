using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_vm: the entry that runs a thread (VM_Execute(inst, localId, pos, paramcount)), the VM's init / system init /
// shutdown, and the attachment of an instance to the VM (the hooks the other lanes call through).
// ============================================================================

internal static partial class GscVm
{
    // ===== t6mp 008f94e0: VM_Execute (the thread entry; server 007821c0) =====
    // The paramcount values on top are the thread's parameters; the slot below them is marked VAR_PRECODEPOS for the
    // run and restored, and the thread's return value takes its place (top = startTop + 1, inparamcount + 1). The
    // caller's gFs and gThreadCount are saved around the nested VM_Execute. A frame is pushed for the entry position
    // (a nested entry first marks the running frame's localId 0) and one for the thread. 30 frames deep: the thread
    // is killed, inparamcount - paramcount values popped (retail pops by the parameter count left before the call,
    // not by paramcount), an undefined result pushed, and "script stack overflow" reported.
    public static uint VM_Execute(GscInstance inst, uint localId, uint pos, uint paramcount)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        VariableValue[] v = inst.vmValues;
        if (vm.outparamcount != 0)
            Scr_ClearOutParams(inst);
        int startTop = vm.top - (int)paramcount;
        uint inparamcount = vm.inparamcount - paramcount;
        if (vm.function_count >= 0x1e)
        {
            Scr_KillThread(inst, localId);
            vm.inparamcount = inparamcount + 1;
            for (uint i = inparamcount; i != 0; --i)
            {
                RemoveRefToValue(inst, v[vm.top].type, v[vm.top].u);
                --vm.top;
            }
            v[vm.top + 1].type = VAR_UNDEFINED;
            ++vm.top;
            RuntimeError(inst, pos, 0, "script stack overflow (too many embedded function calls)", null);
            return localId;
        }
        int threadCount = inst.gThreadCount;
        function_stack_t fs = inst.gFs;
        inst.gFs.localId = localId;
        inst.gFs.startTop = startTop;
        if (vm.function_count != 0)
        {
            ++vm.function_count;
            ++vm.function_frame;
            vm.function_frame_start[vm.function_frame].localId = 0;
        }
        vm.function_frame_start[vm.function_frame].pos = pos;
        ++vm.function_frame;
        ++vm.function_count;
        vm.function_frame_start[vm.function_frame].localId = localId;
        int type = v[startTop].type;
        v[startTop].type = VAR_PRECODEPOS;
        vm.inparamcount = 0;
        inst.gFs.top = vm.top;
        inst.gFs.pos = pos;
        inst.gFs.localVarCount = 0;
        inst.gThreadCount = 0;
        uint result = VM_Execute(inst);
        inst.gThreadCount = threadCount;
        inst.gFs = fs;
        v[startTop].type = type;
        vm.top = startTop + 1;
        vm.inparamcount = inparamcount + 1;
        ClearVariableValue(inst, inst.gScrVarPub.tempVariable);
        if (vm.function_count != 0)
        {
            --vm.function_count;
            --vm.function_frame;
        }
        return result;
    }

    // ===== t6mp 008f3db0: Scr_VM_Init (server 0077a950) =====
    // (edi = inst). The stack empty (top = stack[0], a VAR_CODEPOS marker; maxstack = stack[2047]), no frames,
    // localVars one below localVarsStack, the error state clear, tempVariable a fresh value (AllocValue 006c20d0: a
    // parentless child, undefined), the system objects unset, gScrNextElapsedTime = timeGetTime(), gOpcodeDepth 0; the
    // server instance registers sv_clientside. PORT-OMITTED (no VM state): the two anti-tamper code checksums t6mp
    // runs here (0041af30, 007090c0: code-region hashes whose mismatch path calls 0044bd20) and the one-time
    // Cmd_AddCommand("deadcode", the empty stub 00909e90).
    public static void Scr_VM_Init(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        vm.maxstack = GscInstance.VM_STACK + scrVmPub_t.STACK_SIZE - 1;
        vm.top = GscInstance.VM_STACK;
        vm.function_count = 0;
        vm.function_frame = 0;
        vm.localVars = -1;
        inst.gScrVarPub.evaluate = false;
        vm.debugCode = false;
        vm.block_execution = false;
        inst.gScrVarPub.error_message = null;
        inst.gScrVmGlob.dialog_error_message = null;
        inst.gScrVarPub.error_index = 0;
        vm.terminal_error = false;
        vm.outparamcount = 0;
        vm.inparamcount = 0;
        inst.gScrVarPub.tempVariable = AllocValue(inst);
        inst.gScrVarPub.timeArrayId = 0;
        inst.gScrVarPub.pauseArrayId = 0;
        inst.gScrVarPub.levelId = 0;
        inst.gScrVarPub.gameId = 0;
        inst.gScrVarPub.animId = 0;
        inst.gScrVarPub.freeEntList = 0;
        inst.vmValues[GscInstance.VM_STACK].type = VAR_CODEPOS;
        inst.gScrVmGlob.loading = 0;
        inst.gScrNextElapsedTime = (int)Host(inst).timeGetTime();
        inst.gOpcodeDepth = 0;
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER)
            inst.sv_clientside = Host(inst).Dvars.Dvar_RegisterBool("sv_clientside"u8, false, 0, "");
    }

    // ===== t6mp 006c20d0: AllocValue (server: inlined in Scr_VM_Init) =====
    // A child variable with no parent: type undefined, k.keys.parentId 0.
    static uint AllocValue(GscInstance inst)
    {
        uint index = AllocChildVariable(inst);
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
        child.type = VAR_UNDEFINED;
        child.k_match &= 0x0000ffff;
        return index;
    }

    // ===== t6mp 0051a710: Scr_InitSystem (server 00782710) =====
    // The time table (an object), the pause table (an array), level and anim (objects); no script error level; time 0.
    public static void Scr_InitSystem(GscInstance inst)
    {
        inst.gScrVarPub.timeArrayId = Scr_AllocObject(inst);
        inst.gScrVarPub.pauseArrayId = Scr_AllocArray(inst);
        inst.gScrVarPub.levelId = Scr_AllocObject(inst);
        inst.g_script_error_level = -1;
        inst.gScrVarPub.animId = Scr_AllocObject(inst);
        inst.gScrVarPub.time = 0;
    }

    // ===== t6mp 006ecc60: Scr_ShutdownSystem (server 007827c0) =====
    // The freed entities released; when the system is up: the game variable freed (bComplete), every waiting thread
    // terminated (the time table's frames: VM_TerminateTime; the pause table: the notify lists of the objects waited
    // on cancelled), level / anim / the time table cleared and freed, the pause table freed, the objects left freed.
    // A shutdown while scripts run (function_count) re-initialises the instance (bInited false, Scr_Init).
    public static void Scr_ShutdownSystem(GscInstance inst, bool bComplete)
    {
        Scr_FreeEntityList(inst);
        if (inst.gScrVarPub.timeArrayId == 0)
            return;
        Scr_FreeGameVariable(inst, bComplete ? 1 : 0);
        int functionCount = inst.gScrVmPub.function_count;
        inst.gScrVmPub.function_count = 0;
        ObjectVariableChildren[] children = inst.gScrVarGlob.objectVariableChildren;
        for (uint index = children[inst.gScrVarPub.timeArrayId].firstChild; index != 0; index = Child(inst, index).nextSibling)
            VM_TerminateTime(inst, Child(inst, index).u);
        uint first;
        while ((first = children[inst.gScrVarPub.pauseArrayId].firstChild) != 0)
        {
            uint objectEntry = Child(inst, first).u;
            uint id = Child(inst, children[objectEntry].firstChild).u;
            AddRefToObject(inst, id);
            Scr_CancelNotifyList(inst, id);
            RemoveRefToObject(inst, id);
        }
        ClearObject(inst, inst.gScrVarPub.levelId);
        RemoveRefToEmptyObject(inst, inst.gScrVarPub.levelId);
        inst.gScrVarPub.levelId = 0;
        ClearObject(inst, inst.gScrVarPub.animId);
        RemoveRefToEmptyObject(inst, inst.gScrVarPub.animId);
        inst.gScrVarPub.animId = 0;
        ClearObject(inst, inst.gScrVarPub.timeArrayId);
        RemoveRefToEmptyObject(inst, inst.gScrVarPub.timeArrayId);
        inst.gScrVarPub.timeArrayId = 0;
        RemoveRefToEmptyObject(inst, inst.gScrVarPub.pauseArrayId);
        inst.gScrVarPub.pauseArrayId = 0;
        Scr_FreeObjects(inst);
        if (functionCount != 0)
        {
            inst.gScrVarPub.bInited = false;
            GscMain.Scr_Init(inst);
        }
    }

    // ---- attaching an instance to the VM ----

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GscStringList, GscInstance?[]> s_instancesBySl = new();

    /// <summary>Attaches an instance to the VM: the host, the hooks the variable / string / memory-tree / loader lanes
    /// call the VM through (Scr_Error family, the Scr_Add* the array builtins use, the notify-list cancel, the entity
    /// field bridge, the thread entry points, the stack-buffer reader), and by default the VM's init (Scr_VM_Init).
    /// Boot can defer that init to Scr_Init; host rebinding can preserve an already initialized instance. The string
    /// list's and memory tree's instance-number hooks route to the instances attached on them.</summary>
    public static void Attach(GscInstance inst, IGscHost host, bool initializeVm = true)
    {
        inst.host = host;
        MapVmStatics(inst);
        inst.Scr_ErrorHook = Scr_Error;
        inst.Scr_ParamErrorHook = Scr_ParamError;
        inst.Scr_TerminalErrorHook = Scr_TerminalError;
        inst.Scr_AddValueHook = Scr_AddValue;
        inst.Scr_AddIntHook = Scr_AddInt;
        inst.Scr_AddConstStringHook = Scr_AddConstString;
        inst.Scr_MakeArrayHook = Scr_MakeArray;
        inst.Scr_AddArrayHook = Scr_AddArray;
        inst.Scr_AddArrayStringIndexedHook = Scr_AddArrayStringIndexed;
        inst.Scr_CancelNotifyListHook = Scr_CancelNotifyList;
        inst.VM_CancelNotifyHook = VM_CancelNotify;
        inst.GetEntityFieldValueHook = (i, classnum, entnum, clientNum, offset) =>
            GetEntityFieldValue(i, classnum, (int)entnum, (int)clientNum, offset);
        inst.SetEntityFieldValueHook = (i, classnum, entnum, clientNum, offset, value) =>
            SetEntityFieldValue(i, classnum, (int)entnum, (int)clientNum, offset, value);
        inst.ReadStackBufferHook = ReadStackBuffer;
        inst.Scr_PrintPrevCodePosHook = Scr_PrintPrevCodePos;
        inst.Scr_ExecThreadHook = Scr_ExecThread;
        inst.Scr_FreeThreadHook = Scr_FreeThread;

        GscInstance?[] byIndex = s_instancesBySl.GetValue(inst.sl, _ => new GscInstance?[2]);
        byIndex[(int)inst.inst] = inst;
        inst.sl.Scr_DumpScriptThreads = i => Scr_DumpScriptThreads(InstanceOf(inst.sl, i));
        inst.sl.mt.Scr_TerminalError = (i, error) => Scr_TerminalError(InstanceOf(inst.sl, i), error);
        // Boot binds the engine hooks before Scr_Init (which owns Scr_VM_Init).
        // A later cgame host binding must preserve the already initialized VM.
        if (initializeVm) Scr_VM_Init(inst);
    }

    static GscInstance InstanceOf(GscStringList sl, ScriptInstance i) =>
        (s_instancesBySl.TryGetValue(sl, out GscInstance?[]? byIndex) ? byIndex[(int)i] : null)
        ?? throw new GscTrapException(0x006cfd90, $"GSC VM: script instance {i} is not attached");

    /// <summary>A VariableStackBuffer's saved state (for Scr_DumpScriptThreads / Scr_GetThreadUsage): the position, the
    /// local id and the (type, u) of each saved value, bottom first (buf: 5 bytes each, type then u).</summary>
    static (uint pos, uint localId, (byte type, uint u)[] values) ReadStackBuffer(GscInstance inst, uint stackValue)
    {
        int size = VSB_U16(inst, stackValue, VSB_size);
        var values = new (byte type, uint u)[size];
        for (int i = 0; i < size; ++i)
            values[i] = (VSB_U8(inst, stackValue, VSB_buf + i * 5), VSB_U32(inst, stackValue, VSB_buf + i * 5 + 1));
        return (VSB_U32(inst, stackValue, VSB_pos), VSB_U32(inst, stackValue, VSB_localId), values);
    }
}

internal sealed partial class GscInstance
{
    /// <summary>sv_clientside (t6mp 02e22b38): registered by the server instance's Scr_VM_Init.</summary>
    public LuiCod.Dvar? sv_clientside;
}
