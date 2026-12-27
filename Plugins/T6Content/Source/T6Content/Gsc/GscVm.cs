using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using T6.Content.Loader;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_vm: the GSC interpreter (Docs/T6GscVmContract.md lane D) — VM_Execute and the thread machinery around it
// (wait / waittill / notify / endon, the time and pause arrays), the Scr_Add* / Scr_Get* parameter API the builtins
// use, the thread entry points (Scr_ExecThread, Scr_ExecEntThreadNum, Scr_AddExecThread) and the error paths
// (Scr_Error -> Scr_ErrorInternal -> the longjmp into VM_Execute's recovery, RuntimeError).
//
// Transcribed from t6mp (the retail client, which runs both script instances), checked against the dedicated
// server's compile of the same code (the BlackOps2 reference with its PDB: CoDMPServer_s_PC.exe, whose VM_Execute
// labels and locals — localFs_pos, localFs_top, objectId, fieldValueId, fieldValueRemoveOk, ... — name the port's
// locals). The two compiles run the same algorithm; t6mp calls some helpers the server inlines (GetNewVariable,
// SetVariableValue, Scr_Error) and has the bigger t6mp pools (GscVariable.cs), whose limits appear here as the
// notify-list key 0x18000 (the server's 0x14000 / 0x16000).
//
// t6mp globals (per instance: gScrVmPub stride 0x42a8, gScrVmGlob stride 0x2020, gFs stride 0x14):
//   gScrVmPub 02e1a5d0 (localVars +0, maxstack +4, function_count +8, function_frame +0xc, top +0x10, debugCode
//   +0x14, abort_on_error +0x15, terminal_error +0x16, block_execution +0x17, inparamcount +0x18, outparamcount +0x1c,
//   function_frame_start[32] +0x20, stack[2048] +0x2a0, notifyListeners[1] +0x42a0), gScrVmGlob 02e23c30
//   (eval_stack[2] +0, dialog_error_message +0x10, loading +0x14, starttime +0x18, localVarsStack[2048] +0x1c),
//   gFs 02e23c08 (pos, top, localId, localVarCount, startTop), g_script_error 02e22b48 (jmp_buf[33] per instance),
//   g_script_error_level 02e23bc8, gScrThreadCount 02e23bd0, gOpcode 02e23bd8 (u8[16] per instance),
//   gOpcodeDepth 02e23bf8, gScrNextElapsedTime 02e23c00, gScrOpcodesRetired 02e1a5c8, error_message 02e27c70
//   (char[0x400], shared), level.time 02367318.
//
// Memory model (the contract): the evaluation stack, the frames and the local variable stack are arrays indexed like
// the retail pointers into them (VariableValue* -> an index into GscInstance.vmValues, function_frame_t* -> an index
// into function_frame_start, localVars -> an index into localVarsStack, -1 = the slot before it). Code positions are
// zone addresses (GscScriptMemory); saved thread stacks (VariableStackBuffer) live in the memory tree at
// GscVariable.MT_BUFFER_ADDRESS + node * 0x18. g_EndPos, the one code byte the VM owns (an OP_End the terminated
// running threads jump to), is mapped into the zone address space next to the linker's static data.
//
// Errors: retail's setjmp / longjmp (g_script_error[inst][g_script_error_level[inst]]) is GscScriptErrorException,
// thrown by Scr_ErrorInternal with the level it targets and caught only by the VM_Execute that armed that level.
// ============================================================================

/// <summary>function_stack_t (0x14): a thread's execution state (pos, top, localId, localVarCount, startTop); top and
/// startTop are indices into GscInstance.vmValues.</summary>
internal struct function_stack_t
{
    public uint pos;
    public int top;
    public uint localId;
    public uint localVarCount;
    public int startTop;
}

/// <summary>scrVmPub_t (0x42a8). The retail pointers are indices: localVars into localVarsStack, maxstack / top into
/// vmValues, function_frame into function_frame_start.</summary>
internal sealed class scrVmPub_t
{
    public const int FUNCTION_FRAME_COUNT = 32;
    public const int STACK_SIZE = 2048;

    public int localVars;
    public int maxstack;
    public int function_count;
    public int function_frame;
    public int top;
    public bool debugCode;
    public bool abort_on_error;
    public bool terminal_error;
    public bool block_execution;
    public uint inparamcount;
    public uint outparamcount;
    public readonly function_stack_t[] function_frame_start = new function_stack_t[FUNCTION_FRAME_COUNT];
    /// <summary>notifyListeners[1] (+0x42a0): called with (id, stringValue) on every notify (the client's mixer lights).</summary>
    public readonly Action<uint, uint>?[] notifyListeners = new Action<uint, uint>?[1];
}

/// <summary>scrVmGlob_t (0x2020).</summary>
internal sealed class scrVmGlob_t
{
    public string? dialog_error_message;
    public int loading;
    public int starttime;
    public readonly uint[] localVarsStack = new uint[scrVmPub_t.STACK_SIZE];
}

/// <summary>The longjmp of Scr_ErrorInternal (t6mp 008f3ef0) to g_script_error[inst][level]: caught by the
/// VM_Execute that armed that level (its setjmp returns -1).</summary>
internal sealed class GscScriptErrorException(ScriptInstance inst, int level) : Exception("script exception")
{
    public readonly ScriptInstance Inst = inst;
    public readonly int Level = level;
}

/// <summary>Lane D's part of a script instance's globals (the VM's).</summary>
internal sealed partial class GscInstance
{
    /// <summary>The evaluation stack gScrVmPub.stack[2048] followed by one guard slot and gScrVmGlob.eval_stack[2]:
    /// one array, so a VariableValue* of either (gScrVmPub.top, gFs.top, startTop, GetEntityFieldValue's
    /// eval_stack - 1) is an index into it. eval_stack - 1 is the guard slot, never equal to maxstack.</summary>
    public readonly VariableValue[] vmValues = new VariableValue[scrVmPub_t.STACK_SIZE + 1 + 2 + 1];

    public const int VM_STACK = 0;
    public const int VM_EVAL_STACK = scrVmPub_t.STACK_SIZE + 1;

    /// <summary>The slot SetEntityFieldValue points gScrVmPub.top at: retail passes the VariableValue* of its caller
    /// (a VM stack slot or a local); the port's callers pass the value itself, so it is placed here for the field
    /// setter to read (the reference the setter releases is the caller's, exactly once, as retail).</summary>
    public const int VM_SETFIELD_VALUE = VM_EVAL_STACK + 2;

    public readonly scrVmPub_t gScrVmPub = new();
    public readonly scrVmGlob_t gScrVmGlob = new();
    public function_stack_t gFs;

    public int g_script_error_level;
    public int gThreadCount;
    public int gScrThreadCount;
    public int gCaseCount;
    public int gOpcodeDepth;
    /// <summary>gOpcode[inst][16]: the opcode each nested VM_Execute is running (the error recovery reads it).</summary>
    public readonly byte[] gOpcode = new byte[16];
    public int gScrOpcodesRetired;
    public int gScrNextElapsedTime;
    public int gScrExecuteTime;

    /// <summary>The engine around the VM (time, dvars, the console, level.time, entity fields).</summary>
    public IGscHost? host;

    /// <summary>scr_const (t6mp 024e5588, GScr_LoadConsts): the shared script-string constants VM_Notify compares
    /// against (death / disconnect / death_or_disconnect).</summary>
    public GscScrConst? scr_const;

    /// <summary>A diagnostic observer (not retail): called at VM_Execute's dispatch with (pos, opcode, top) before
    /// the opcode runs, as the oracle transcript records it.</summary>
    public Action<GscInstance, uint, byte, int>? OpcodeObserver;

    /// <summary>Diagnostic observation before retail RuntimeError reporting policy; never changes recovery.</summary>
    public Action<GscInstance, uint, int, string?, string?>? RuntimeErrorObserver;
}

internal static partial class GscVm
{
    // ---- the VM's own code byte (g_EndPos) ----

    /// <summary>The zone address of g_EndPos (t6mp: a zero byte in the image, OP_End): the VM static region sits after
    /// the linker's (GscScriptMemory.StaticRegion) and the stand-in's.</summary>
    public const uint VmStaticRegion = 0xf0f0_0000;
    public const uint g_EndPos = VmStaticRegion;

    static readonly ConditionalWeakTable<XMemory, object> s_mappedStatics = new();

    /// <summary>Maps the VM's static code bytes into the zone address space of the instance (once per space).</summary>
    public static void MapVmStatics(GscInstance inst)
    {
        XMemory memory = CodeMemory(inst);
        lock (s_mappedStatics)
        {
            if (s_mappedStatics.TryGetValue(memory, out _))
                return;
            memory.Map(VmStaticRegion, 0x10, "GSC VM static data (g_EndPos)");
            s_mappedStatics.Add(memory, new object());
        }
    }

    static XMemory CodeMemory(GscInstance inst) =>
        (inst.scriptMemory ?? throw new GscTrapException(0x008f55b0, "VM_Execute: the instance has no zone address space")).Memory;

    // ---- code reads (retail dereferences the code position) ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static byte CodeU8(XMemory m, uint pos) => m.U8(pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ushort CodeU16(XMemory m, uint pos) => m.U16(pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static short CodeI16(XMemory m, uint pos) => m.I16(pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint CodeU32(XMemory m, uint pos) => m.U32(pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int CodeI32(XMemory m, uint pos) => m.I32(pos);

    // ---- the memory tree bytes of a saved thread stack (VariableStackBuffer, at MT_BUFFER_ADDRESS + node * 0x18).
    //      t6mp's layout (VM_ArchiveStack 008f3fb0: MT_Alloc(size * 5 + 0x10, 1)): pos +0, waitTime +4, size u16 +8,
    //      bufLen u16 +0xa, localId u32 +0xc, buf +0x10, 5 bytes per saved value (type, u); the server's build keeps
    //      localId as u16 and buf at +0xe ----

    const int VSB_pos = 0, VSB_waitTime = 4, VSB_size = 8, VSB_bufLen = 0xa, VSB_localId = 0xc, VSB_buf = 0x10;

    static Span<byte> StackBufferBytes(GscInstance inst, uint stackValue, int offset, int count)
    {
        uint rel = stackValue - GscVariable.MT_BUFFER_ADDRESS;
        if (rel >= GscMemoryTree.MEMORY_NODE_COUNT * GscMemoryTree.NODE_SIZE)
            throw new GscTrapException(0x008f55b0, $"a thread stack at {stackValue:x8} outside the memory tree");
        return inst.sl.mt.nodes.AsSpan((int)rel + offset, count);
    }

    static uint VSB_U32(GscInstance inst, uint s, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(StackBufferBytes(inst, s, offset, 4));
    static void VSB_W32(GscInstance inst, uint s, int offset, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(StackBufferBytes(inst, s, offset, 4), v);
    static ushort VSB_U16(GscInstance inst, uint s, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(StackBufferBytes(inst, s, offset, 2));
    static void VSB_W16(GscInstance inst, uint s, int offset, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(StackBufferBytes(inst, s, offset, 2), v);
    static byte VSB_U8(GscInstance inst, uint s, int offset) => StackBufferBytes(inst, s, offset, 1)[0];
    static void VSB_W8(GscInstance inst, uint s, int offset, byte v) => StackBufferBytes(inst, s, offset, 1)[0] = v;

    /// <summary>The memory tree node of a stack buffer address.</summary>
    static int StackBufferNode(uint stackValue) => (int)((stackValue - GscVariable.MT_BUFFER_ADDRESS) / GscMemoryTree.NODE_SIZE);

    /// <summary>The address of memory tree node <paramref name="node"/> (a MemoryNode*).</summary>
    static uint NodeAddress(uint node) => GscVariable.MT_BUFFER_ADDRESS + node * GscMemoryTree.NODE_SIZE;

    // ---- small helpers the retail code inlines everywhere ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ref ObjectVariableValue Obj(GscInstance inst, uint id) => ref inst.gScrVarGlob.objectVariableValue[id];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ref ChildVariableValue Child(GscInstance inst, uint id) => ref inst.gScrVarGlob.childVariableValue[id];

    /// <summary>The key of the notify list a thread object keeps (0x10000 + VARIABLELIST_PARENT_SIZE: t6mp 0x18000,
    /// the server's 0x14000 / 0x16000 by instance).</summary>
    const uint OBJECT_NOTIFY_LIST = GscVariable.OBJECT_NAME_END;

    /// <summary>The key of the saved stack an endon-terminated thread keeps on its thread object (0x18001).</summary>
    const uint OBJECT_STACK = GscVariable.OBJECT_NAME_END + 1;

    /// <summary>scriptInstance_t as an int (the retail `inst != SCRIPTINSTANCE_SERVER` selects).</summary>
    static bool IsServer(GscInstance inst) => inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER;
}
