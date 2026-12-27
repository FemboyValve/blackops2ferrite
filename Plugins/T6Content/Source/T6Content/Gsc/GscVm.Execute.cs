using T6.Content.Loader;
using static T6.Content.Gsc.GscOp;
using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// VM_Execute (t6mp 008f55b0, server 0077bb50): the interpreter loop, and VM_Execute(inst, localId, pos, paramcount)
// (t6mp 008f94e0, server 007821c0), the entry that runs a thread to its first wait.
//
// The loop keeps the running thread in locals (the server PDB names them): localFs_pos (the code position), localFs_top
// (the evaluation stack top), localFs_localId (the thread / function object), localFs_localVarCount, localFs_startTop
// (the thread's stack bottom), objectId (the object a field access works on), fieldValueId / fieldValueRemoveOk (the
// variable a SetVariableField writes; removable: an undefined assignment removes it), and mirrors pos / top into gFs at
// every dispatch (the error recovery and the builtins read them from there).
//
// Frames: a script call pushes a frame (function_frame_start[function_count], the return position and the caller's
// local variable count), a child thread object (VAR_CHILD_THREAD, parent << 8) and a VAR_CODEPOS marker left by
// OP_CheckClearParams; a thread call (OP_ScriptThreadCall ...) starts a new thread object (VAR_THREAD) running on top of
// the caller's stack until its first wait (gThreadCount counts them: thread_end returns to the caller then).
// A wait / waittill archives the running thread (VM_ArchiveStack) and leaves through thread_end.
//
// Errors: every error path is the retail one — the message set once (Scr_SetErrorMessage, inlined in t6mp as
// I_strncpyz into error_message), terminal_error false, Scr_ErrorInternal; when Scr_ErrorInternal longjmps (the usual
// case) control arrives at `error` below, which fixes error_index for the opcode, reports (RuntimeError), and repairs the
// stack for the opcode (the t6mp tables at 008f9234 / 008f92f0) before re-arming setjmp. When Scr_ErrorInternal returns
// (evaluate or script_loading set) execution falls through into the code that follows the call in t6mp, as retail
// does; the transcription keeps those fallthroughs.
// ============================================================================

internal static partial class GscVm
{
    // ===== t6mp 008f55b0: VM_Execute (server 0077bb50) =====
    public static uint VM_Execute(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        VariableValue[] v = inst.vmValues;
        uint[] localVarsStack = inst.gScrVmGlob.localVarsStack;
        XMemory code = CodeMemory(inst);

        ++inst.gOpcodeDepth;
        ++inst.gScrThreadCount;
        ++inst.g_script_error_level;
        uint localFs_pos = inst.gFs.pos;
        int localFs_top = inst.gFs.top;
        uint localFs_localId = inst.gFs.localId;
        uint localFs_localVarCount = inst.gFs.localVarCount;
        int localFs_startTop = inst.gFs.startTop;

        // Locals whose stale value retail can read after an error returns (see the fallthroughs).
        uint objectId = 0, fieldValueId = 0, parentLocalId = 0, caseValue = 0, stackValue;
        bool fieldValueRemoveOk = false;
        int waitTime = 0;
        float angle = 0;
        VariableValue tempValue;
        byte opcode;

    restart:
        int level = inst.g_script_error_level;
        try
        {
            goto loop;

        post_builtin:
            // t6mp 008f6428: the builtin's out parameters popped, its return value (inparamcount) moved down over the
            // frame's VAR_PRECODEPOS, else undefined in its place.
            localFs_top = vm.top;
            localFs_pos = vm.function_frame_start[vm.function_frame].pos;
            if (vm.outparamcount != 0)
            {
                uint count = vm.outparamcount;
                vm.outparamcount = 0;
                vm.top = localFs_top - (int)count;
                do
                {
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    --localFs_top;
                }
                while (--count != 0);
            }
            if (vm.inparamcount != 0)
            {
                vm.inparamcount = 0;
                v[localFs_top - 1] = v[localFs_top];
                --localFs_top;
                goto loop;
            }
            v[localFs_top].type = VAR_UNDEFINED;
            goto loop;

        loop:
            opcode = CodeU8(code, localFs_pos);
            inst.OpcodeObserver?.Invoke(inst, localFs_pos, opcode, localFs_top);
            inst.gOpcode[inst.gOpcodeDepth] = opcode;
            ++inst.gScrOpcodesRetired;
            ++localFs_pos;
            inst.gFs.pos = localFs_pos;
            inst.gFs.top = localFs_top;
            if (opcode > 0x7b)
                goto loop;
            switch (opcode)
            {
                case OP_End:
                    parentLocalId = GetChildThreadParent(inst, localFs_localId);
                    Scr_KillThread(inst, localFs_localId);
                    vm.localVars -= (int)localFs_localVarCount;
                    while (v[localFs_top].type != VAR_CODEPOS)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    --vm.function_count;
                    --vm.function_frame;
                    if (parentLocalId == 0)
                    {
                        v[localFs_startTop + 1].type = VAR_UNDEFINED;
                        goto thread_end;
                    }
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto thread_return;

                case OP_Return:
                    parentLocalId = GetChildThreadParent(inst, localFs_localId);
                    Scr_KillThread(inst, localFs_localId);
                    vm.localVars -= (int)localFs_localVarCount;
                    tempValue = v[localFs_top];
                    --localFs_top;
                    while (v[localFs_top].type != VAR_CODEPOS)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    --vm.function_count;
                    --vm.function_frame;
                    if (parentLocalId == 0)
                    {
                        v[localFs_top + 1] = tempValue;
                        goto thread_end;
                    }
                    v[localFs_top] = tempValue;
                    goto thread_return;

                case OP_GetUndefined:
                case OP_ProfileStop:
                    v[++localFs_top].type = VAR_UNDEFINED;
                    goto loop;

                case OP_GetZero:
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = 0;
                    goto loop;

                case OP_GetByte:
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    goto loop;

                case OP_GetNegByte:
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = (uint)-CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    goto loop;

                case OP_GetUnsignedShort:
                    localFs_pos = Align2(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    goto loop;

                case OP_GetNegUnsignedShort:
                    localFs_pos = Align2(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = (uint)-CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    goto loop;

                case OP_GetInteger:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    goto loop;

                case OP_GetFloat:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_FLOAT;
                    v[localFs_top].u = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    goto loop;

                case OP_GetString:
                case OP_GetIString:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint stringValue = CodeU16(code, localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = opcode == OP_GetString ? VAR_STRING : VAR_ISTRING;
                    v[localFs_top].u = stringValue;
                    inst.sl.SL_AddRefToString(stringValue);
                    localFs_pos += 2;
                    goto loop;
                }

                case OP_GetVector:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_VECTOR;
                    v[localFs_top].u = localFs_pos;
                    localFs_pos += 12;
                    goto loop;

                case OP_GetLevelObject:
                    objectId = inst.gScrVarPub.levelId;
                    goto loop;

                case OP_GetAnimObject:
                    objectId = inst.gScrVarPub.animId;
                    goto loop;

                case OP_GetSelf:
                {
                    uint selfId = ObjNext(inst, localFs_localId);
                    ++localFs_top;
                    v[localFs_top].type = VAR_POINTER;
                    v[localFs_top].u = selfId;
                    AddRefToObject(inst, selfId);
                    goto loop;
                }

                case OP_GetLevel:
                    ++localFs_top;
                    v[localFs_top].type = VAR_POINTER;
                    v[localFs_top].u = inst.gScrVarPub.levelId;
                    AddRefToObject(inst, inst.gScrVarPub.levelId);
                    goto loop;

                case OP_GetGame:
                    ++localFs_top;
                    v[localFs_top] = Scr_EvalVariable(inst, inst.gScrVarPub.gameId);
                    goto loop;

                case OP_GetAnim:
                    ++localFs_top;
                    v[localFs_top].type = VAR_POINTER;
                    v[localFs_top].u = inst.gScrVarPub.animId;
                    AddRefToObject(inst, inst.gScrVarPub.animId);
                    goto loop;

                case OP_GetAnimation:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_ANIMATION;
                    v[localFs_top].u = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    goto loop;

                case OP_GetGameRef:
                    fieldValueRemoveOk = false;
                    fieldValueId = inst.gScrVarPub.gameId;
                    goto loop;

                case OP_GetFunction:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_FUNCTION;
                    v[localFs_top].u = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    goto loop;

                case OP_CreateLocalVariable:
                    goto case_CreateLocalVariable;

                case OP_SafeCreateLocalVariables:
                {
                    uint count = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    for (; count != 0; --count)
                    {
                        ++vm.localVars;
                        ++localFs_localVarCount;
                        localFs_pos = Align2(localFs_pos);
                        uint name = CodeU16(code, localFs_pos);
                        localFs_pos += 2;
                        uint id = GetNewVariable(inst, localFs_localId, name);
                        localVarsStack[vm.localVars] = id;
                        ref ChildVariableValue child = ref Child(inst, localVarsStack[vm.localVars]);
                        if (v[localFs_top].type != VAR_PRECODEPOS)
                        {
                            // SetVariableValue (inlined)
                            VariableValue value = v[localFs_top];
                            RemoveRefToValue(inst, child.type, child.u);
                            child.type = (byte)value.type;
                            child.u = value.u;
                            --localFs_top;
                        }
                        else
                        {
                            RemoveRefToValue(inst, child.type, child.u);
                            child.type = VAR_UNDEFINED;
                            child.u = 0;
                        }
                    }
                    inst.gFs.localVarCount = localFs_localVarCount;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    inst.gOpcode[inst.gOpcodeDepth] = OP_CheckClearParams;
                    goto case_CheckClearParams;
                }

                case OP_CheckClearParams:
                    goto case_CheckClearParams;

                case OP_RemoveLocalVariables:
                {
                    byte removeCount = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    localFs_localVarCount -= removeCount;
                    vm.localVars -= removeCount;
                    for (; removeCount != 0; --removeCount)
                        RemoveNextVariable(inst, localFs_localId);
                    inst.gFs.localVarCount = localFs_localVarCount;
                    goto loop;
                }

                case OP_ClearParams:
                    while (v[localFs_top].type != VAR_CODEPOS && v[localFs_top].type != VAR_PRECODEPOS)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    goto loop;

                case OP_EvalLocalVariableCached:
                {
                    uint id = localVarsStack[vm.localVars - CodeU8(code, localFs_pos)];
                    ++localFs_top;
                    v[localFs_top] = Scr_EvalVariable(inst, id);
                    ++localFs_pos;
                    goto loop;
                }

                case OP_EvalArray:
                    Scr_EvalArray(inst, ref v[localFs_top], ref v[localFs_top - 1]);
                    --localFs_top;
                    goto loop;

                case OP_EvalLocalArrayRefCached:
                    fieldValueId = localVarsStack[vm.localVars - CodeU8(code, localFs_pos)];
                    ++localFs_pos;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    goto case_EvalArrayRef;

                case OP_EvalArrayRef:
                    goto case_EvalArrayRef;

                case OP_ClearArray:
                    ClearArray(inst, fieldValueId, v[localFs_top]);
                    --localFs_top;
                    goto loop;

                case OP_EmptyArray:
                    ++localFs_top;
                    v[localFs_top].type = VAR_POINTER;
                    v[localFs_top].u = Scr_AllocArray(inst);
                    goto loop;

                case OP_GetSelfObject:
                    objectId = ObjNext(inst, localFs_localId);
                    if (IsObject(inst, objectId))
                        goto loop;
                    notAnObjectType = GetObjectType(inst, objectId);
                    goto not_an_object;

                case OP_EvalFieldVariable:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint name = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    VariableValue value = Scr_EvalFieldVariable(inst, objectId, name);
                    ++localFs_top;
                    v[localFs_top] = value;
                    goto loop;
                }

                case OP_EvalFieldVariableRef:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint name = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    fieldValueId = Scr_GetVariableFieldIndex(inst, objectId, name);
                    fieldValueRemoveOk = true;
                    goto loop;
                }

                case OP_ClearFieldVariable:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint name = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    ClearVariableField(inst, objectId, name, ref v[localFs_top + 1]);
                    goto loop;
                }

                case OP_SafeSetVariableFieldCached:
                {
                    if (v[localFs_top].type == VAR_PRECODEPOS)
                    {
                        ++localFs_pos;
                        goto loop;
                    }
                    uint id = localVarsStack[vm.localVars - CodeU8(code, localFs_pos)];
                    SetVariableValueInline(inst, id, v[localFs_top]);
                    ++localFs_pos;
                    --localFs_top;
                    goto loop;
                }

                case OP_SafeSetWaittillVariableFieldCached:
                {
                    uint id = localVarsStack[vm.localVars - CodeU8(code, localFs_pos)];
                    if (v[localFs_top].type != VAR_CODEPOS)
                    {
                        SetVariableValueInline(inst, id, v[localFs_top]);
                        ++localFs_pos;
                        --localFs_top;
                        goto loop;
                    }
                    ClearVariableValue(inst, id);
                    ++localFs_pos;
                    goto loop;
                }

                case OP_EvalLocalVariableRefCached:
                    fieldValueRemoveOk = false;
                    fieldValueId = localVarsStack[vm.localVars - CodeU8(code, localFs_pos)];
                    ++localFs_pos;
                    goto loop;

                case OP_SetVariableField:
                    if (fieldValueId == 0)
                    {
                        // t6mp 0051e000: SetVariableEntityFieldValue(inst, entId, entFieldName, *top)
                        SetVariableEntityFieldValue(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName, v[localFs_top]);
                        --localFs_top;
                        goto loop;
                    }
                    if (v[localFs_top].type == VAR_UNDEFINED && fieldValueRemoveOk)
                    {
                        RemoveVariableValue(inst, objectId, fieldValueId);
                        --localFs_top;
                        goto loop;
                    }
                    SetVariableValueInline(inst, fieldValueId, v[localFs_top]);
                    --localFs_top;
                    goto loop;

                case OP_EvalLocalVariable:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint name = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    ++localFs_top;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    uint id = FindVariable(inst, localFs_localId, name);
                    v[localFs_top] = Scr_EvalVariable(inst, id);
                    goto loop;
                }

                case OP_EvalLocalVariableRef:
                {
                    localFs_pos = Align2(localFs_pos);
                    uint name = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    fieldValueRemoveOk = false;
                    fieldValueId = FindVariable(inst, localFs_localId, name);
                    if (fieldValueId != 0)
                        goto loop;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    VmError(inst, "cannot create a new local variable in the debugger");
                    goto case_PreScriptCall;
                }

                case OP_PreScriptCall:
                case OP_VoidCodePos:
                    goto case_PreScriptCall;

                case OP_CallBuiltin:
                {
                    vm.outparamcount = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    localFs_pos = Align4(localFs_pos);
                    uint func = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    vm.function_frame_start[vm.function_frame].pos = localFs_pos;
                    vm.top = localFs_top;
                    GscNatives.Function(func)(inst);
                    goto post_builtin;
                }

                case OP_CallBuiltinMethod:
                {
                    uint count = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    localFs_pos = Align4(localFs_pos);
                    vm.outparamcount = count;
                    vm.top = localFs_top - 1;
                    uint method = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    if (v[localFs_top].type == VAR_POINTER)
                    {
                        objectId = v[localFs_top].u;
                        if (GetObjectType(inst, objectId) == VAR_ENTITY)
                        {
                            scr_entref_t entref = GetEntityRef(inst, objectId);
                            RemoveRefToObject(inst, objectId);
                            vm.function_frame_start[vm.function_frame].pos = localFs_pos;
                            GscNatives.Method(method)(inst, entref);
                            goto post_builtin;
                        }
                        uint objectType = GetObjectType(inst, objectId);
                        RemoveRefToObject(inst, objectId);
                        inst.gScrVarPub.error_index = -1;
                        VmError(inst, va("%s is not an entity", var_typename[objectType]));
                    }
                    int type = v[localFs_top].type;
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    inst.gScrVarPub.error_index = -1;
                    VmError(inst, va("%s is not an entity", var_typename[type]));
                    goto case_IsDefined;
                }

                case OP_IsDefined:
                    goto case_IsDefined;

                case OP_ScriptFunctionCall:
                    if (vm.function_count < 0x1f)
                    {
                        uint selfId = ObjNext(inst, localFs_localId);
                        AddRefToObject(inst, selfId);
                        localFs_localId = AllocChildThread(inst, selfId, localFs_localId);
                        uint site = Align4(localFs_pos + 1);
                        uint target = CodeU32(code, site);
                        vm.function_frame_start[vm.function_frame].pos = site + 4;
                        localFs_pos = target;
                        goto function_call;
                    }
                    VmError(inst, "script stack overflow (too many embedded function calls)");
                    goto case_ScriptFunctionCallPointer;

                case OP_ScriptFunctionCallPointer:
                    goto case_ScriptFunctionCallPointer;

                case OP_ScriptMethodCall:
                    goto case_ScriptMethodCall;

                case OP_ScriptMethodCallPointer:
                    if (v[localFs_top].type == VAR_FUNCTION)
                    {
                        uint func = v[localFs_top].u;
                        --localFs_top;
                        if (v[localFs_top].type != VAR_POINTER)
                            goto not_an_object_index2;
                        if (vm.function_count >= 0x1f)
                            goto stack_overflow_error_index1;
                        localFs_localId = AllocChildThread(inst, v[localFs_top].u, localFs_localId);
                        --localFs_top;
                        vm.function_frame_start[vm.function_frame].pos = localFs_pos + 1;
                        localFs_pos = func;
                        goto function_call;
                    }
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    --localFs_top;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    VmError(inst, va("%s is not a function pointer", var_typename[v[localFs_top + 1].type]));
                    goto case_ScriptThreadCall;

                case OP_ScriptThreadCall:
                    goto case_ScriptThreadCall;

                case OP_ScriptThreadCallPointer:
                    goto case_ScriptThreadCallPointer;

                case OP_ScriptMethodThreadCall:
                    goto case_ScriptMethodThreadCall;

                case OP_ScriptMethodThreadCallPointer:
                    if (v[localFs_top].type == VAR_FUNCTION)
                    {
                        uint func = v[localFs_top].u;
                        --localFs_top;
                        if (v[localFs_top].type != VAR_POINTER)
                            goto not_an_object_index2;
                        if (vm.function_count >= 0x1f)
                            goto stack_overflow_error_index1;
                        localFs_localId = AllocThread(inst, v[localFs_top].u);
                        vm.function_frame_start[vm.function_frame].pos = localFs_pos;
                        vm.function_frame_start[vm.function_frame].startTop = localFs_startTop;
                        uint paramcount = CodeU8(code, vm.function_frame_start[vm.function_frame].pos);
                        --localFs_top;
                        localFs_startTop = localFs_top - (int)paramcount;
                        vm.function_frame_start[vm.function_frame].pos = localFs_pos + 1;
                        localFs_pos = func;
                        goto thread_call;
                    }
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    --localFs_top;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    VmError(inst, va("%s is not a function pointer", var_typename[v[localFs_top + 1].type]));
                    goto case_Wait;

                case OP_Wait:
                    goto case_Wait;

                case OP_WaitTillFrameEnd:
                    goto case_WaitTillFrameEnd;

                case OP_DecTop:
                    goto case_DecTop;

                case OP_SafeDecTop:
                    if (v[localFs_top].type == VAR_CODEPOS)
                        goto loop;
                    goto case_DecTop;

                case OP_CastFieldObject:
                    objectId = Scr_EvalFieldObject(inst, inst.gScrVarPub.tempVariable, v[localFs_top]);
                    --localFs_top;
                    goto loop;

                case OP_CastBool:
                    if (v[localFs_top].type == VAR_INTEGER)
                    {
                        v[localFs_top].u = v[localFs_top].u != 0 ? 1u : 0u;
                        goto loop;
                    }
                    Scr_CastBool_NonInteger(inst, ref v[localFs_top]);
                    goto loop;

                case OP_BoolNot:
                    Scr_EvalBoolNot(inst, ref v[localFs_top]);
                    goto loop;

                case OP_BoolComplement:
                    Scr_EvalBoolComplement(inst, ref v[localFs_top]);
                    goto loop;

                case OP_JumpOnFalse:
                case OP_JumpOnTrue:
                {
                    bool isTrue = Scr_IsTrueInline(inst, ref v[localFs_top]);
                    localFs_pos = Align2(localFs_pos);
                    short offset = CodeI16(code, localFs_pos);
                    localFs_pos += 2;
                    if (isTrue == (opcode == OP_JumpOnTrue))
                        localFs_pos += (uint)offset;
                    --localFs_top;
                    goto loop;
                }

                case OP_JumpOnFalseExpr:
                case OP_JumpOnTrueExpr:
                {
                    int value;
                    if (v[localFs_top].type == VAR_INTEGER)
                    {
                        value = v[localFs_top].u != 0 ? 1 : 0;
                        v[localFs_top].u = (uint)value;
                    }
                    else
                    {
                        value = Scr_CastBool_NonInteger(inst, ref v[localFs_top]);
                    }
                    localFs_pos = Align2(localFs_pos);
                    short offset = CodeI16(code, localFs_pos);
                    localFs_pos += 2;
                    if ((value != 0) == (opcode == OP_JumpOnTrueExpr))
                    {
                        localFs_pos += (uint)offset;
                        goto loop;
                    }
                    --localFs_top;
                    goto loop;
                }

                case OP_Jump:
                case OP_DevblockBegin:
                {
                    localFs_pos = Align2(localFs_pos);
                    short offset = CodeI16(code, localFs_pos);
                    localFs_pos = localFs_pos + (uint)offset + 2;
                    goto loop;
                }

                case OP_JumpBack:
                case OP_Nop:
                    goto loop;

                case OP_Inc:
                case OP_Dec:
                    goto case_IncDec;

                case OP_Bit_Or:
                case OP_Bit_Xor:
                case OP_Bit_And:
                case OP_Equal:
                case OP_NotEqual:
                case OP_LessThan:
                case OP_GreaterThan:
                case OP_LessThanOrEqualTo:
                case OP_GreaterThanOrEqualTo:
                case OP_ShiftLeft:
                case OP_ShiftRight:
                case OP_Plus:
                case OP_Minus:
                case OP_Multiply:
                case OP_Divide:
                case OP_Modulus:
                    goto case_Binary;

                case OP_SizeOf:
                    Scr_EvalSizeValue(inst, ref v[localFs_top]);
                    goto loop;

                case OP_WaitTillMatch:
                case OP_WaitTill:
                {
                    if (v[localFs_top].type != VAR_POINTER)
                        goto not_an_object_index2;
                    if (!IsObject(inst, v[localFs_top].u))
                        goto not_an_object_type_index2;
                    uint obj = v[localFs_top].u;
                    if (v[localFs_top - 1].type != VAR_STRING)
                    {
                        inst.gScrVarPub.error_index = 3;
                        inst.gFs.pos = localFs_pos;
                        inst.gFs.top = localFs_top;
                        Scr_Error(inst, "first parameter of waittill must evaluate to a string", false);
                        goto not_an_object_type_index2;
                    }
                    uint stringValue = v[localFs_top - 1].u;
                    localFs_top -= 2;
                    stackValue = VM_ArchiveStack(inst, localFs_top, localFs_startTop, localFs_pos, localFs_localVarCount, ref localFs_localId);
                    uint notifyListId = GetArray(inst, GetVariable(inst, obj, OBJECT_NOTIFY_LIST));
                    uint notifyNameListId = GetArray(inst, GetVariable(inst, notifyListId, stringValue));
                    uint index = GetNewObjectVariable(inst, notifyNameListId, localFs_localId);
                    Child(inst, index).type = VAR_STACK;
                    Child(inst, index).u = stackValue;
                    uint selfId = ObjNext(inst, localFs_localId);
                    uint pauseId = GetArray(inst, GetObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId));
                    uint pauseIndex = GetNewObjectVariable(inst, pauseId, localFs_localId);
                    Child(inst, pauseIndex).type = VAR_POINTER;
                    Child(inst, pauseIndex).u = obj;
                    SetNotifyThread(inst, localFs_localId, stringValue);
                    v[localFs_startTop + 1].type = VAR_UNDEFINED;
                    goto thread_end;
                }

                case OP_Notify:
                {
                    if (v[localFs_top].type != VAR_POINTER)
                        goto not_an_object_index2;
                    uint obj = v[localFs_top].u;
                    if (!IsObject(inst, obj))
                        goto not_an_object_type_index2;
                    if (v[localFs_top - 1].type != VAR_STRING)
                    {
                        inst.gScrVarPub.error_index = 1;
                        inst.gFs.pos = localFs_pos;
                        inst.gFs.top = localFs_top;
                        Scr_Error(inst, "first parameter of notify must evaluate to a string", false);
                        goto not_an_object_type_index2;
                    }
                    uint stringValue = v[localFs_top - 1].u;
                    localFs_top -= 2;
                    vm.function_frame_start[vm.function_frame].pos = localFs_pos;
                    VM_Notify(inst, obj, stringValue, localFs_top);
                    localFs_pos = vm.function_frame_start[vm.function_frame].pos;
                    RemoveRefToObject(inst, obj);
                    inst.sl.SL_RemoveRefToString(stringValue);
                    if (v[localFs_top].type == VAR_PRECODEPOS)
                    {
                        --localFs_top;
                        goto loop;
                    }
                    do
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    while (v[localFs_top].type != VAR_PRECODEPOS);
                    --localFs_top;
                    goto loop;
                }

                case OP_EndOn:
                {
                    if (v[localFs_top].type != VAR_POINTER)
                        goto not_an_object_index1;
                    if (!IsObject(inst, v[localFs_top].u))
                    {
                        notAnObjectType = GetObjectType(inst, v[localFs_top].u);
                        goto not_an_object_type_index1;
                    }
                    if (v[localFs_top - 1].type != VAR_STRING)
                    {
                        Scr_Error(inst, "first parameter of endon must evaluate to a string", false);
                        notAnObjectType = GetObjectType(inst, v[localFs_top].u);
                        goto not_an_object_type_index1;
                    }
                    uint stringValue = v[localFs_top - 1].u;
                    AddRefToObject(inst, localFs_localId);
                    uint threadId = AllocThread(inst, localFs_localId);
                    uint notifyListId = GetArray(inst, GetVariable(inst, v[localFs_top].u, OBJECT_NOTIFY_LIST));
                    uint notifyNameListId = GetArray(inst, GetVariable(inst, notifyListId, stringValue));
                    GetObjectVariable(inst, notifyNameListId, threadId);
                    RemoveRefToObject(inst, threadId);
                    uint obj = v[localFs_top].u;
                    uint pauseId = GetArray(inst, GetObjectVariable(inst, inst.gScrVarPub.pauseArrayId, localFs_localId));
                    uint pauseIndex = GetNewObjectVariable(inst, pauseId, threadId);
                    Child(inst, pauseIndex).type = VAR_POINTER;
                    Child(inst, pauseIndex).u = obj;
                    SetNotifyThread(inst, threadId, stringValue);
                    localFs_top -= 2;
                    goto loop;
                }

                case OP_Switch:
                {
                    uint table = Align4(localFs_pos);
                    table = (uint)(CodeI32(code, table) + (int)table + 7) & ~3u;
                    inst.gCaseCount = CodeI32(code, table);
                    localFs_pos = table + 4;
                    int type = v[localFs_top].type;
                    if (type == VAR_STRING)
                    {
                        caseValue = v[localFs_top].u;
                    }
                    else if (type == VAR_INTEGER)
                    {
                        if (IsValidArrayIndex(inst, v[localFs_top].u))
                        {
                            caseValue = GetArrayIndexName(inst, v[localFs_top].u);
                        }
                        else
                        {
                            inst.gFs.pos = localFs_pos;
                            inst.gFs.top = localFs_top;
                            Scr_Error(inst, va("switch index %d out of range", v[localFs_top].intValue), false);
                            caseValue = v[localFs_top].u;
                        }
                    }
                    else
                    {
                        inst.gFs.pos = localFs_pos;
                        inst.gFs.top = localFs_top;
                        VmError(inst, va("cannot switch on %s", var_typename[v[localFs_top].type]));
                    }
                    if (inst.gCaseCount != 0)
                    {
                        uint caseKey, caseOffset;
                        do
                        {
                            localFs_pos = Align4(localFs_pos);
                            caseKey = CodeU32(code, localFs_pos);
                            localFs_pos = (localFs_pos + 7) & ~3u;
                            caseOffset = CodeU32(code, localFs_pos);
                            localFs_pos += 4;
                            if (v[localFs_top].type == VAR_STRING)
                                caseKey >>= 16;
                            if (caseKey == caseValue)
                                goto case_found;
                        }
                        while (--inst.gCaseCount != 0);
                        if (caseKey != 0)
                            goto case_done;
                    case_found:
                        localFs_pos += caseOffset;
                    }
                case_done:
                    if (v[localFs_top].type == VAR_STRING)
                        inst.sl.SL_RemoveRefToString(v[localFs_top].u);
                    --localFs_top;
                    goto loop;
                }

                case OP_EndSwitch:
                {
                    localFs_pos = Align4(localFs_pos);
                    int count = CodeI32(code, localFs_pos);
                    inst.gCaseCount = count;
                    localFs_pos = ((localFs_pos + 7) & ~3u) + (uint)(count * 8);
                    goto loop;
                }

                case OP_Vector:
                    localFs_top -= 2;
                    Scr_CastVector(inst, v.AsSpan(localFs_top, 3));
                    goto loop;

                case OP_GetHash:
                    localFs_pos = Align4(localFs_pos);
                    ++localFs_top;
                    v[localFs_top].type = VAR_HASH;
                    v[localFs_top].u = CodeU32(code, localFs_pos);
                    localFs_pos += 4;
                    goto loop;

                case OP_RealWait:
                {
                    int type = v[localFs_top].type;
                    if (type == VAR_FLOAT)
                    {
                        float f = v[localFs_top].floatValue;
                        if (0.0f > f)
                            goto negWait;
                        waitTime = X87RoundWait(f * 1000.0f);
                        if (waitTime == 0 && !(f == 0.0f))
                        {
                            waitTime = 1;
                            goto realwait_starttime;
                        }
                    }
                    else if (type == VAR_INTEGER)
                    {
                        waitTime = v[localFs_top].intValue * 1000;
                    }
                    else
                    {
                        inst.gScrVarPub.error_index = 2;
                        VmError(inst, va("type %s is not a float", var_typename[v[localFs_top].type]));
                    }
                    if ((uint)waitTime >= 0xffffff)
                    {
                        inst.gScrVarPub.error_index = 2;
                        if (waitTime < 0)
                            goto negWait;
                        Scr_Error(inst, "wait is too long", false);
                        goto negWait;
                    }
                    if (waitTime == 0)
                        goto realwait_archive;
                realwait_starttime:
                    inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
                realwait_archive:
                    --localFs_top;
                    stackValue = VM_ArchiveStack(inst, localFs_top, localFs_startTop, localFs_pos, localFs_localVarCount, ref localFs_localId);
                    VSB_W32(inst, stackValue, VSB_waitTime, (uint)waitTime);
                    uint time = (inst.gScrVarPub.time + 1) & 0xffffff;
                    uint timeId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, time));
                    uint index = GetNewObjectVariable(inst, timeId, localFs_localId);
                    Child(inst, index).type = VAR_STACK;
                    Child(inst, index).u = stackValue;
                    SetTimeThread(inst, localFs_localId, time);
                    v[localFs_startTop + 1].type = VAR_UNDEFINED;
                    goto thread_end;
                }

                case OP_VectorConstant:
                {
                    byte flags = CodeU8(code, localFs_pos);
                    float x = (flags & 0x20) != 0 ? 1.0f : (flags & 0x10) != 0 ? -1.0f : 0.0f;
                    float y = (flags & 8) != 0 ? 1.0f : (flags & 4) != 0 ? -1.0f : 0.0f;
                    float z = (flags & 2) != 0 ? 1.0f : (flags & 1) != 0 ? -1.0f : 0.0f;
                    ++localFs_pos;
                    uint vec = Scr_AllocVector(inst, x, y, z);
                    ++localFs_top;
                    v[localFs_top].type = VAR_VECTOR;
                    v[localFs_top].u = vec;
                    goto loop;
                }

                case OP_VectorScale:
                {
                    if (v[localFs_top].type != VAR_VECTOR)
                        VmError(inst, va("vector scale expecting vector, given %s)", var_typename[v[localFs_top].type]));
                    float scale;
                    if (v[localFs_top - 1].type == VAR_FLOAT)
                    {
                        scale = v[localFs_top - 1].floatValue;
                    }
                    else if (v[localFs_top - 1].type == VAR_INTEGER)
                    {
                        scale = v[localFs_top - 1].intValue;
                    }
                    else
                    {
                        VmError(inst, va("vector scale expecting float, given %s)", var_typename[v[localFs_top - 1].type]));
                        scale = vectorScaleStale;
                    }
                    vectorScaleStale = scale;
                    uint vec = v[localFs_top].u;
                    float x = scale * VectorComponent(inst, vec, 0);
                    float y = VectorComponent(inst, vec, 1) * scale;
                    float z = VectorComponent(inst, vec, 2) * scale;
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    v[localFs_top - 1].type = VAR_VECTOR;
                    v[localFs_top - 1].u = Scr_AllocVector(inst, x, y, z);
                    v[localFs_top].type = VAR_UNDEFINED;
                    --localFs_top;
                    goto loop;
                }

                case OP_AnglesToUp:
                case OP_AnglesToRight:
                case OP_AnglesToForward:
                {
                    if (v[localFs_top].type != VAR_VECTOR)
                        VmError(inst, va(opcode == OP_AnglesToUp ? "anglestoup expecting vector, given %s)"
                            : opcode == OP_AnglesToRight ? "anglestoright expecting vector, given %s)"
                            : "anglestoforward expecting vector, given %s)", var_typename[v[localFs_top].type]));
                    uint vec = v[localFs_top].u;
                    Span<float> angles = [VectorComponent(inst, vec, 0), VectorComponent(inst, vec, 1), VectorComponent(inst, vec, 2)];
                    Span<float> result = stackalloc float[3];
                    if (opcode == OP_AnglesToUp)
                        GscVmMath.AngleVectors(angles, [], [], result);
                    else if (opcode == OP_AnglesToRight)
                        GscVmMath.AngleVectors(angles, [], result, []);
                    else
                        GscVmMath.AngleVectors(angles, result, [], []);
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    v[localFs_top].u = Scr_AllocVector(inst, result[0], result[1], result[2]);
                    goto loop;
                }

                case OP_AngleClamp180:
                {
                    if (v[localFs_top].type == VAR_FLOAT)
                    {
                        angle = v[localFs_top].floatValue;
                    }
                    else if (v[localFs_top].type == VAR_INTEGER)
                    {
                        angle = v[localFs_top].intValue;
                    }
                    else
                    {
                        VmError(inst, va("angleclamp180 expecting float, given %s)", var_typename[v[localFs_top - 1].type]));
                    }
                    angle = GscVmMath.AngleClamp180Scaled(angle);
                    v[localFs_top].type = VAR_FLOAT;
                    v[localFs_top].floatValue = angle > 180.0f ? angle - 360.0f : angle;
                    goto loop;
                }

                case OP_VectorToAngles:
                {
                    if (v[localFs_top].type != VAR_VECTOR)
                        VmError(inst, va("vectorstoangle expecting vector, given %s)", var_typename[v[localFs_top].type]));
                    uint vec = v[localFs_top].u;
                    Span<float> dir = [VectorComponent(inst, vec, 0), VectorComponent(inst, vec, 1), VectorComponent(inst, vec, 2)];
                    Span<float> angles = stackalloc float[3];
                    GscVmMath.vectoangles(dir, angles);
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    v[localFs_top].u = Scr_AllocVector(inst, angles[0], angles[1], angles[2]);
                    goto loop;
                }

                case OP_Abs:
                    if (v[localFs_top].type == VAR_FLOAT)
                    {
                        float f = v[localFs_top].floatValue;
                        v[localFs_top].floatValue = 0.0f > f ? -1.0f * f : 1.0f * f;
                        goto loop;
                    }
                    if (v[localFs_top].type == VAR_INTEGER)
                    {
                        int i = v[localFs_top].intValue;
                        v[localFs_top].intValue = ((i >= 0 ? 1 : 0) * 2 - 1) * i;
                        goto loop;
                    }
                    VmError(inst, va("abs expecting float or int, given %s)", var_typename[v[localFs_top - 1].type]));
                    goto loop;

                case OP_GetTime:
                    ++localFs_top;
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].intValue = Host(inst).levelTime;
                    goto loop;

                case OP_GetDvar:
                    Scr_GetDvar(inst, ref v[localFs_top]);
                    goto loop;

                case OP_GetDvarInt:
                    Scr_GetDvarInt(inst, ref v[localFs_top]);
                    goto loop;

                case OP_GetDvarFloat:
                    Scr_GetDvarFloat(inst, ref v[localFs_top]);
                    goto loop;

                case OP_GetDvarVector:
                    Scr_GetDvarVector(inst, ref v[localFs_top]);
                    goto loop;

                case OP_GetDvarColorRed:
                    Scr_GetDvarColor(inst, ref v[localFs_top], 0);
                    goto loop;

                case OP_GetDvarColorGreen:
                    Scr_GetDvarColor(inst, ref v[localFs_top], 1);
                    goto loop;

                case OP_GetDvarColorBlue:
                    Scr_GetDvarColor(inst, ref v[localFs_top], 2);
                    goto loop;

                case OP_GetDvarColorAlpha:
                    Scr_GetDvarColor(inst, ref v[localFs_top], 3);
                    goto loop;

                case OP_FirstArrayKey:
                {
                    VariableValue array = v[localFs_top];
                    --localFs_top;
                    if (array.type != VAR_POINTER || GetObjectType(inst, array.u) != VAR_ARRAY)
                    {
                        RemoveRefToValue(inst, array.type, array.u);
                        ++localFs_top;
                        v[localFs_top].type = VAR_UNDEFINED;
                        VmError(inst, "Object must be an array");
                    }
                    VariableValue result = Scr_FirstArrayKey(inst, array.u);
                    ++localFs_top;
                    v[localFs_top] = result;
                    AddRefToValue(inst, result.type, result.u);
                    RemoveRefToValue(inst, array.type, array.u);
                    goto loop;
                }

                case OP_NextArrayKey:
                {
                    VariableValue array = v[localFs_top];
                    VariableValue key = v[localFs_top - 1];
                    localFs_top -= 2;
                    if (array.type != VAR_POINTER || GetObjectType(inst, array.u) != VAR_ARRAY)
                    {
                        RemoveRefToValue(inst, array.type, array.u);
                        RemoveRefToValue(inst, key.type, key.u);
                        ++localFs_top;
                        v[localFs_top].type = VAR_UNDEFINED;
                        VmError(inst, "Object must be an array");
                    }
                    VariableValue result = Scr_NextArrayKey(inst, array.u, key);
                    ++localFs_top;
                    v[localFs_top] = result;
                    AddRefToValue(inst, result.type, result.u);
                    RemoveRefToValue(inst, array.type, array.u);
                    RemoveRefToValue(inst, key.type, key.u);
                    goto loop;
                }

                case OP_ProfileStart:
                    localFs_pos = Align4(localFs_pos) + 4;
                    ++localFs_top;
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto loop;

                case OP_Abort:
                    --inst.g_script_error_level;
                    --inst.gOpcodeDepth;
                    return 0;

                case OP_Object:
                {
                    localFs_pos = Align4(localFs_pos);
                    uint classnum = CodeU32(code, localFs_pos);
                    localFs_pos = (localFs_pos + 7) & ~3u;
                    int entnum = CodeI32(code, localFs_pos);
                    localFs_pos += 4;
                    uint id = FindEntityId(inst, entnum, classnum, Host(inst).primaryLocalClient);
                    v[localFs_top + 1].u = id;
                    if (id != 0)
                    {
                        ++localFs_top;
                        goto object_ref;
                    }
                    v[localFs_top + 1].type = VAR_UNDEFINED;
                    ++localFs_top;
                    inst.gFs.pos = localFs_pos;
                    inst.gFs.top = localFs_top;
                    VmError(inst, "unknown object");
                    goto object_ref;
                }

                case OP_ThreadObject:
                    localFs_pos = Align2(localFs_pos);
                    v[localFs_top + 1].type = VAR_POINTER;
                    v[localFs_top + 1].u = CodeU16(code, localFs_pos);
                    localFs_pos += 2;
                    ++localFs_top;
                    goto object_ref;

                default:
                    throw new GscTrapException(0x008f56a3, $"VM_Execute: opcode {opcode:x2} has no case");
            }

        // ---- shared case bodies (retail case labels reached by fallthrough / goto) ----

        case_CreateLocalVariable:
            {
                ++localFs_localVarCount;
                ++vm.localVars;
                localFs_pos = Align2(localFs_pos);
                uint name = CodeU16(code, localFs_pos);
                localFs_pos += 2;
                uint id = GetNewVariable(inst, localFs_localId, name);
                localVarsStack[vm.localVars] = id;
                inst.gFs.localVarCount = localFs_localVarCount;
                goto loop;
            }

        case_CheckClearParams:
            if (v[localFs_top].type == VAR_PRECODEPOS)
            {
                v[localFs_top].type = VAR_CODEPOS;
                goto loop;
            }
            VmError(inst, "function called with too many parameters");
            goto case_CreateLocalVariable;

        case_EvalArrayRef:
            {
                objectId = Scr_EvalArrayRef(inst, fieldValueId);
                int type = v[localFs_top].type;
                if (type == VAR_INTEGER)
                {
                    if (!IsValidArrayIndex(inst, v[localFs_top].u))
                        VmError(inst, va("array index %d out of range", v[localFs_top].intValue));
                    fieldValueId = GetArrayVariableIndex(inst, objectId, v[localFs_top].u);
                }
                else if (type == VAR_STRING)
                {
                    uint stringValue = v[localFs_top].u;
                    fieldValueId = GetVariable(inst, objectId, stringValue);
                    inst.sl.SL_RemoveRefToString(stringValue);
                }
                else if (type == VAR_ANIMATION)
                {
                    uint stringValue = inst.sl.SL_GetString(CStr(XAnimGetAnimName(inst, v[localFs_top].u)), 0, 0xf);
                    fieldValueId = GetVariable(inst, objectId, stringValue);
                    inst.sl.SL_RemoveRefToString(stringValue);
                }
                else
                {
                    VmError(inst, va("%s is not an array index", var_typename[type]));
                    fieldValueId = 0;
                }
                --localFs_top;
                fieldValueRemoveOk = true;
                goto loop;
            }

        case_PreScriptCall:
            ++localFs_top;
            v[localFs_top].type = VAR_PRECODEPOS;
            v[localFs_top].u = localFs_pos;
            goto loop;

        case_IsDefined:
            {
                int type = v[localFs_top].type;
                if (type == VAR_POINTER)
                {
                    uint objectType = GetObjectType(inst, v[localFs_top].u);
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    v[localFs_top].type = VAR_INTEGER;
                    v[localFs_top].u = objectType < VAR_DEAD_THREAD && objectType != VAR_DEAD_ENTITY ? 1u : 0u;
                    goto loop;
                }
                RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                v[localFs_top].type = VAR_INTEGER;
                v[localFs_top].u = type < VAR_DEAD_THREAD && type != VAR_UNDEFINED ? 1u : 0u;
                goto loop;
            }

        case_ScriptFunctionCallPointer:
            if (v[localFs_top].type == VAR_FUNCTION)
            {
                if (vm.function_count < 0x1f)
                {
                    uint selfId = ObjNext(inst, localFs_localId);
                    AddRefToObject(inst, selfId);
                    localFs_localId = AllocChildThread(inst, selfId, localFs_localId);
                    vm.function_frame_start[vm.function_frame].pos = localFs_pos + 1;
                    localFs_pos = v[localFs_top].u;
                    --localFs_top;
                    goto function_call;
                }
                inst.gScrVarPub.error_index = 1;
                VmError(inst, "script stack overflow (too many embedded function calls)");
            }
            VmError(inst, va("%s is not a function pointer", var_typename[v[localFs_top].type]));
            goto case_ScriptMethodCall;

        case_ScriptMethodCall:
            {
                if (v[localFs_top].type != VAR_POINTER)
                    goto not_an_object_index1;
                if (vm.function_count >= 0x1f)
                {
                    VmError(inst, "script stack overflow (too many embedded function calls)");
                    goto not_an_object_index1;
                }
                localFs_localId = AllocChildThread(inst, v[localFs_top].u, localFs_localId);
                uint site = Align4(localFs_pos + 1);
                uint target = CodeU32(code, site);
                --localFs_top;
                vm.function_frame_start[vm.function_frame].pos = site + 4;
                localFs_pos = target;
                goto function_call;
            }

        case_ScriptThreadCall:
            {
                if (vm.function_count >= 0x1f)
                {
                    inst.gScrVarPub.error_index = 1;
                    VmError(inst, "script stack overflow (too many embedded function calls)");
                    goto case_ScriptThreadCallPointer;
                }
                uint selfId = ObjNext(inst, localFs_localId);
                AddRefToObject(inst, selfId);
                localFs_localId = AllocThread(inst, selfId);
                vm.function_frame_start[vm.function_frame].startTop = localFs_startTop;
                localFs_startTop = localFs_top - CodeU8(code, localFs_pos);
                uint site = (localFs_pos + 4) & ~3u;
                uint target = CodeU32(code, site);
                vm.function_frame_start[vm.function_frame].pos = site + 4;
                localFs_pos = target;
                goto thread_call;
            }

        case_ScriptThreadCallPointer:
            if (v[localFs_top].type == VAR_FUNCTION)
            {
                if (vm.function_count < 0x1f)
                {
                    uint func = v[localFs_top].u;
                    --localFs_top;
                    uint selfId = ObjNext(inst, localFs_localId);
                    AddRefToObject(inst, selfId);
                    localFs_localId = AllocThread(inst, selfId);
                    vm.function_frame_start[vm.function_frame].pos = localFs_pos;
                    vm.function_frame_start[vm.function_frame].startTop = localFs_startTop;
                    uint framePos = vm.function_frame_start[vm.function_frame].pos;
                    localFs_startTop = localFs_top - CodeU8(code, framePos);
                    vm.function_frame_start[vm.function_frame].pos = framePos + 1;
                    localFs_pos = func;
                    goto thread_call;
                }
                inst.gScrVarPub.error_index = 1;
                VmError(inst, "script stack overflow (too many embedded function calls)");
            }
            VmError(inst, va("%s is not a function pointer", var_typename[v[localFs_top].type]));
            goto case_ScriptMethodThreadCall;

        case_ScriptMethodThreadCall:
            {
                if (v[localFs_top].type != VAR_POINTER)
                    goto not_an_object_index2;
                if (vm.function_count >= 0x1f)
                {
                    inst.gScrVarPub.error_index = 1;
                    VmError(inst, "script stack overflow (too many embedded function calls)");
                    goto not_an_object_index2;
                }
                localFs_localId = AllocThread(inst, v[localFs_top].u);
                vm.function_frame_start[vm.function_frame].startTop = localFs_startTop;
                --localFs_top;
                localFs_startTop = localFs_top - CodeU8(code, localFs_pos);
                uint site = (localFs_pos + 4) & ~3u;
                uint target = CodeU32(code, site);
                vm.function_frame_start[vm.function_frame].pos = site + 4;
                localFs_pos = target;
                goto thread_call;
            }

        case_Wait:
            {
                int type = v[localFs_top].type;
                if (type == VAR_FLOAT)
                {
                    float f = v[localFs_top].floatValue;
                    if (0.0f > f)
                        goto negWait;
                    waitTime = X87RoundWait((float)(IsServer(inst) ? 0x14 : 0x3c) * f);
                    if (waitTime == 0 && !(f == 0.0f))
                    {
                        waitTime = 1;
                        goto wait_starttime;
                    }
                }
                else if (type == VAR_INTEGER)
                {
                    waitTime = (IsServer(inst) ? 0x14 : 0x3c) * v[localFs_top].intValue;
                }
                else
                {
                    inst.gScrVarPub.error_index = 2;
                    VmError(inst, va("type %s is not a float", var_typename[v[localFs_top].type]));
                }
                if ((uint)waitTime >= 0xffffff)
                {
                    inst.gScrVarPub.error_index = 2;
                    if (waitTime < 0)
                        goto negWait;
                    VmError(inst, "wait is too long");
                    goto negWait;
                }
                if (waitTime == 0)
                    goto wait_archive;
            wait_starttime:
                inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
            wait_archive:
                uint time = (inst.gScrVarPub.time + (uint)waitTime) & 0xffffff;
                --localFs_top;
                stackValue = VM_ArchiveStack(inst, localFs_top, localFs_startTop, localFs_pos, localFs_localVarCount, ref localFs_localId);
                uint timeId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, time));
                uint index = GetNewObjectVariable(inst, timeId, localFs_localId);
                Child(inst, index).type = VAR_STACK;
                Child(inst, index).u = stackValue;
                SetTimeThread(inst, localFs_localId, time);
                v[localFs_startTop + 1].type = VAR_UNDEFINED;
                goto thread_end;
            }

        negWait:
            VmError(inst, "negative wait is not allowed");
            goto case_WaitTillFrameEnd;

        case_WaitTillFrameEnd:
            {
                stackValue = VM_ArchiveStack(inst, localFs_top, localFs_startTop, localFs_pos, localFs_localVarCount, ref localFs_localId);
                uint timeId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, inst.gScrVarPub.time));
                uint index = GetNewObjectVariableReverse(inst, timeId, localFs_localId);
                Child(inst, index).type = VAR_STACK;
                Child(inst, index).u = stackValue;
                SetTimeThread(inst, localFs_localId, inst.gScrVarPub.time);
                v[localFs_startTop + 1].type = VAR_UNDEFINED;
                goto thread_end;
            }

        case_DecTop:
            RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
            --localFs_top;
            goto loop;

        case_IncDec:
            {
                VariableValue value = Scr_EvalVariableField(inst, fieldValueId);
                if (value.type == VAR_INTEGER)
                {
                    uint n = opcode == OP_Inc ? value.u + 1 : value.u - 1;
                    if (fieldValueId == 0)
                    {
                        v[localFs_top + 1].type = VAR_INTEGER;
                        v[localFs_top + 1].u = n;
                        SetVariableEntityFieldValue(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName, v[localFs_top + 1]);
                        goto loop;
                    }
                    ref ChildVariableValue child = ref Child(inst, fieldValueId);
                    RemoveRefToValue(inst, child.type, child.u);
                    child.type = VAR_INTEGER;
                    child.u = n;
                    goto loop;
                }
                RemoveRefToValue(inst, value.type, value.u);
                VmError(inst, va(opcode == OP_Inc ? "++ must be applied to an int (applied to %s)"
                    : "-- must be applied to an int (applied to %s)", var_typename[v[localFs_top + 1].type]));
                if (opcode == OP_Inc)
                {
                    opcode = OP_Dec;
                    goto case_IncDec;
                }
                opcode = OP_Bit_Or;
                goto case_Binary;
            }

        case_Binary:
            {
                ref VariableValue value1 = ref v[localFs_top - 1];
                ref VariableValue value2 = ref v[localFs_top];
                switch (opcode)
                {
                    case OP_Bit_Or: Scr_EvalOr(inst, ref value1, ref value2); break;
                    case OP_Bit_Xor: Scr_EvalExOr(inst, ref value1, ref value2); break;
                    case OP_Bit_And: Scr_EvalAnd(inst, ref value1, ref value2); break;
                    case OP_Equal: Scr_EvalEquality(inst, ref value1, ref value2); break;
                    case OP_NotEqual: Scr_EvalInequality(inst, ref value1, ref value2); break;
                    case OP_LessThan: Scr_EvalLess(inst, ref value1, ref value2); break;
                    case OP_GreaterThan: Scr_EvalGreater(inst, ref value1, ref value2); break;
                    case OP_LessThanOrEqualTo: Scr_EvalLessEqual(inst, ref value1, ref value2); break;
                    case OP_GreaterThanOrEqualTo: Scr_EvalGreaterEqual(inst, ref value1, ref value2); break;
                    case OP_ShiftLeft: Scr_EvalShiftLeft(inst, ref value1, ref value2); break;
                    case OP_ShiftRight: Scr_EvalShiftRight(inst, ref value1, ref value2); break;
                    case OP_Plus: Scr_EvalPlus(inst, ref value1, ref value2); break;
                    case OP_Minus: Scr_EvalMinus(inst, ref value1, ref value2); break;
                    case OP_Multiply: Scr_EvalMultiply(inst, ref value1, ref value2); break;
                    case OP_Divide: Scr_EvalDivide(inst, ref value1, ref value2); break;
                    case OP_Modulus: Scr_EvalMod(inst, ref value1, ref value2); break;
                }
                --localFs_top;
                goto loop;
            }

        object_ref:
            // t6mp 008f8888: the pushed object (OP_Object / OP_ThreadObject) gains a reference.
            v[localFs_top].type = VAR_POINTER;
            AddRefToObject(inst, v[localFs_top].u);
            goto loop;

        function_call:
            // t6mp 008f6c9b
            inst.gFs.localId = localFs_localId;
            vm.function_frame_start[vm.function_frame].localVarCount = localFs_localVarCount;
            inst.gFs.localVarCount = 0;
            localFs_localVarCount = 0;
            ++vm.function_count;
            ++vm.function_frame;
            vm.function_frame_start[vm.function_frame].localId = localFs_localId;
            goto loop;

        thread_call:
            // t6mp 008f6c83
            inst.gFs.startTop = localFs_startTop;
            vm.function_frame_start[vm.function_frame].top = localFs_startTop;
            ++inst.gThreadCount;
            goto function_call;

        thread_end:
            // t6mp 008f7873
            if (inst.gThreadCount == 0)
            {
                --inst.g_script_error_level;
                --inst.gOpcodeDepth;
                inst.gFs.localVarCount = localFs_localVarCount;
                inst.gFs.pos = localFs_pos;
                inst.gFs.top = localFs_top;
                inst.gFs.localId = localFs_localId;
                inst.gFs.startTop = localFs_startTop;
                return localFs_localId;
            }
            --inst.gThreadCount;
            RemoveRefToObject(inst, localFs_localId);
            {
                function_stack_t frame = vm.function_frame_start[vm.function_frame];
                localFs_localId = frame.localId;
                localFs_top = frame.top;
                localFs_localVarCount = frame.localVarCount;
                localFs_pos = frame.pos;
                localFs_startTop = frame.startTop;
            }
            inst.gFs.localVarCount = localFs_localVarCount;
            inst.gFs.localId = localFs_localId;
            inst.gFs.startTop = localFs_startTop;
            v[localFs_top] = v[localFs_top + 1];
            goto loop;

        thread_return:
            // t6mp 008f78f5
            RemoveRefToObject(inst, localFs_localId);
            localFs_pos = vm.function_frame_start[vm.function_frame].pos;
            localFs_localVarCount = vm.function_frame_start[vm.function_frame].localVarCount;
            inst.gFs.localVarCount = localFs_localVarCount;
            localFs_localId = parentLocalId;
            inst.gFs.localId = parentLocalId;
            goto loop;

        // ---- the "is not an object" errors (t6mp 008f8926 / 008f8933, 008f8a31, 008f8ae3, 008f8a07, 008f8b14) ----

        stack_overflow_error_index1:
            // t6mp 008f8a07
            inst.gScrVarPub.error_index = 1;
            inst.gFs.pos = localFs_pos;
            inst.gFs.top = localFs_top;
            Scr_Error(inst, "script stack overflow (too many embedded function calls)", false);
            goto not_an_object_index2;

        not_an_object_type_index2:
            // t6mp 008f8ae3
            notAnObjectType = GetObjectType(inst, v[localFs_top].u);
            inst.gScrVarPub.error_index = 2;
            goto not_an_object;

        not_an_object_index2:
            // t6mp 008f8a31
            notAnObjectType = (uint)v[localFs_top].type;
            inst.gScrVarPub.error_index = 2;
            goto not_an_object;

        not_an_object_index1:
            // t6mp 008f8926
            notAnObjectType = (uint)v[localFs_top].type;
            inst.gScrVarPub.error_index = 1;
            goto not_an_object;

        not_an_object_type_index1:
            // t6mp 008f8b14 -> 008f8928
            inst.gScrVarPub.error_index = 1;
            goto not_an_object;

        not_an_object:
            // t6mp 008f8933
            inst.gFs.pos = localFs_pos;
            inst.gFs.top = localFs_top;
            VmError(inst, va("%s is not an object", var_typename[notAnObjectType]));
            goto error;

        error:
            // Reached by fallthrough when Scr_ErrorInternal returned: retail runs the recovery below as if the longjmp
            // had happened (t6mp 008f8996 follows the not-an-object report).
            throw new GscScriptErrorFallthrough();
        }
        catch (Exception e) when ((e is GscScriptErrorException se && se.Inst == inst.inst && se.Level == level)
            || e is GscScriptErrorFallthrough)
        {
            // ===== t6mp 008f8996: the setjmp's -1 return (server 0077f721) =====
            localFs_pos = inst.gFs.pos;
            localFs_localId = inst.gFs.localId;
            localFs_top = inst.gFs.top;
            localFs_localVarCount = inst.gFs.localVarCount;
            localFs_startTop = inst.gFs.startTop;
            byte errorOpcode = inst.gOpcode[inst.gOpcodeDepth];
            switch (errorOpcode)
            {
                case OP_EvalLocalArrayRefCached:
                case OP_EvalArrayRef:
                case OP_ClearArray:
                case OP_EvalLocalVariableRef:
                    if (inst.gScrVarPub.error_index < 0)
                        inst.gScrVarPub.error_index = 1;
                    break;
                case OP_EvalFieldVariable:
                case OP_ClearFieldVariable:
                case OP_SetVariableField:
                case OP_Inc:
                case OP_Dec:
                    inst.gScrVarPub.error_index = 0;
                    break;
                case OP_CallBuiltin:
                    if (inst.gScrVarPub.error_index > 0)
                        inst.gScrVarPub.error_index = (int)vm.outparamcount - inst.gScrVarPub.error_index + 1;
                    break;
                case OP_CallBuiltinMethod:
                    if (inst.gScrVarPub.error_index > 0)
                        inst.gScrVarPub.error_index = (int)vm.outparamcount - inst.gScrVarPub.error_index + 2;
                    else if (inst.gScrVarPub.error_index < 0)
                        inst.gScrVarPub.error_index = 1;
                    break;
            }
            RuntimeError(inst, localFs_pos, inst.gScrVarPub.error_index, inst.gScrVarPub.error_message,
                inst.gScrVmGlob.dialog_error_message);
            inst.gScrVmGlob.dialog_error_message = null;
            inst.gScrVarPub.error_message = null;
            inst.gScrVarPub.error_index = 0;
            switch (errorOpcode)
            {
                case OP_EvalFieldVariableRef:
                    fieldValueRemoveOk = false;
                    fieldValueId = GetDummyFieldValue(inst);
                    goto restart;
                case OP_EvalLocalArrayRefCached:
                case OP_EvalArrayRef:
                case OP_EvalLocalVariableRef:
                    fieldValueRemoveOk = false;
                    fieldValueId = GetDummyFieldValue(inst);
                    goto recovery_pop;
                case OP_CastFieldObject:
                case OP_GetSelfObject:
                    objectId = GetDummyObject(inst);
                    goto restart;
                case OP_ClearFieldVariable:
                    if (vm.outparamcount != 0)
                        vm.outparamcount = 0;
                    goto restart;
                case OP_SetVariableField:
                    if (vm.outparamcount != 0)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                        vm.outparamcount = 0;
                        goto restart;
                    }
                    --localFs_top;
                    goto restart;
                case OP_CallBuiltin:
                case OP_CallBuiltinMethod:
                    localFs_pos = Align4(localFs_pos) + 4;
                    if (vm.outparamcount != 0)
                        Scr_ClearOutParams(inst);
                    localFs_top = vm.top;
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto restart;
                case OP_JumpBack:
                {
                    uint at = Align2(localFs_pos);
                    localFs_pos = at + 2 - CodeU16(code, at);
                    goto restart;
                }
                case OP_WaitTillMatch:
                    ++localFs_pos;
                    goto case_recovery_waittill;
                case OP_WaitTill:
                case OP_EndOn:
                    goto case_recovery_waittill;
                case OP_EvalArray:
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    --localFs_top;
                    RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto restart;
                case OP_CheckClearParams:
                    while (v[localFs_top].type != VAR_PRECODEPOS)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    v[localFs_top].type = VAR_CODEPOS;
                    goto restart;
                case OP_ScriptFunctionCall:
                case OP_ScriptMethodCall:
                    localFs_pos = Align4(localFs_pos + 1) + 4;
                    goto case_recovery_pop_to_precodepos;
                case OP_ScriptFunctionCallPointer:
                case OP_ScriptMethodCallPointer:
                    ++localFs_pos;
                    goto case_recovery_pop_to_precodepos;
                case OP_ScriptThreadCall:
                case OP_ScriptMethodThreadCall:
                {
                    uint count = CodeU8(code, localFs_pos);
                    localFs_pos = Align4(localFs_pos + 1) + 4;
                    for (; count != 0; --count)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    ++localFs_top;
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto restart;
                }
                case OP_EvalFieldVariable:
                    ++localFs_top;
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto restart;
                case OP_ScriptThreadCallPointer:
                case OP_ScriptMethodThreadCallPointer:
                {
                    uint count = CodeU8(code, localFs_pos);
                    ++localFs_pos;
                    for (; count != 0; --count)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    ++localFs_top;
                    v[localFs_top].type = VAR_UNDEFINED;
                    goto restart;
                }
                case OP_JumpOnFalse:
                case OP_JumpOnTrue:
                case OP_JumpOnFalseExpr:
                case OP_JumpOnTrueExpr:
                    localFs_pos = Align2(localFs_pos) + 2;
                    --localFs_top;
                    goto restart;
                case OP_Notify:
                    while (v[localFs_top].type != VAR_PRECODEPOS)
                    {
                        RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                        --localFs_top;
                    }
                    goto recovery_pop;
                case OP_Switch:
                    if (inst.gCaseCount != 0)
                        localFs_pos = Align4(localFs_pos) + (uint)(inst.gCaseCount * 8);
                    goto recovery_pop;
                case OP_ClearArray:
                case OP_Wait:
                case OP_RealWait:
                    goto recovery_pop;
                case OP_Bit_Or:
                case OP_Bit_Xor:
                case OP_Bit_And:
                case OP_Equal:
                case OP_NotEqual:
                case OP_LessThan:
                case OP_GreaterThan:
                case OP_LessThanOrEqualTo:
                case OP_GreaterThanOrEqualTo:
                case OP_ShiftLeft:
                case OP_ShiftRight:
                case OP_Plus:
                case OP_Minus:
                case OP_Multiply:
                case OP_Divide:
                case OP_Modulus:
                case OP_VectorScale:
                    --localFs_top;
                    goto restart;
                default:
                    goto restart;
            }

        case_recovery_waittill:
            // t6mp 008f8d76: the object, then (below) the string
            RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
            --localFs_top;
            goto recovery_pop;

        case_recovery_pop_to_precodepos:
            // t6mp 008f8e1b / 008f8e4b
            while (v[localFs_top].type != VAR_PRECODEPOS)
            {
                RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
                --localFs_top;
            }
            v[localFs_top].type = VAR_UNDEFINED;
            goto restart;

        recovery_pop:
            // t6mp 008f8f2b
            RemoveRefToValue(inst, v[localFs_top].type, v[localFs_top].u);
            --localFs_top;
            goto restart;
        }
    }

    /// <summary>The fallthrough into the error recovery after an error Scr_ErrorInternal did not longjmp for (t6mp
    /// 008f8933 -> 008f8996): internal to VM_Execute.</summary>
    sealed class GscScriptErrorFallthrough : Exception
    {
    }

    // The type the "%s is not an object" report prints (t6mp: eax at 008f8933; a VM_Execute local in retail).
    [ThreadStatic] static uint notAnObjectType;

    // The last VectorScale scale (t6mp [ebp-0x10]: read uninitialised when the scale is not a number and the error
    // returned).
    [ThreadStatic] static float vectorScaleStale;

    // The animation name of a VAR_ANIMATION value (t6mp 004d1120: XAnimGetAnimName over gScrAnimPub.xanim_lookup),
    // the anim-tree lane's.
    static byte[] XAnimGetAnimName(GscInstance inst, uint anim) =>
        (inst.XAnimGetAnimNameHook ?? throw new GscTrapException(0x004d1120, "XAnimGetAnimName: the anim-tree lane has not registered it"))(inst, anim);

    static uint Align2(uint pos) => (pos + 1) & ~1u;

    static uint Align4(uint pos) => (pos + 3) & ~3u;

    // The retail error sequence every opcode inlines (t6mp: `if (!gScrVarPub.error_message) { I_strncpyz(error_message,
    // text, 0x400); gScrVarPub.error_message = error_message; } gScrVmPub.terminal_error = 0; Scr_ErrorInternal()`).
    static void VmError(GscInstance inst, string text)
    {
        Scr_SetErrorMessage(inst, text);
        inst.gScrVmPub.terminal_error = false;
        Scr_ErrorInternal(inst);
    }

    // SetVariableValue (t6mp 00581f90, inlined in VM_Execute): the child's old value released, the new one moved in.
    static void SetVariableValueInline(GscInstance inst, uint id, VariableValue value)
    {
        ref ChildVariableValue child = ref Child(inst, id);
        RemoveRefToValue(inst, child.type, child.u);
        child.type = (byte)value.type;
        child.u = value.u;
    }

    // ===== t6mp 0054b470: RemoveNextVariable (inlined in the server's OP_RemoveLocalVariables) =====
    // (inst, parentId): the parent's first child removed.
    static void RemoveNextVariable(GscInstance inst, uint parentId) =>
        RemoveVariableValue(inst, parentId, inst.gScrVarGlob.objectVariableChildren[parentId].firstChild);

    // ===== t6mp 0055b220: IsObject (the object's type below VAR_ARRAY; inlined in the server) =====
    static bool IsObject(GscInstance inst, uint id) => (Obj(inst, id).w & VAR_MASK) < VAR_ARRAY;

    // ===== t6mp 006f1c40: IsValidArrayIndex (inlined in the server) =====
    // (inst, unsignedValue): unsignedValue + 0x7e8000 <= 0xfe7fff: an int in [-0x7e8000, 0x7fffff].
    static bool IsValidArrayIndex(GscInstance inst, uint unsignedValue) => unsignedValue + 0x7e8000u <= 0xfe7fffu;

    // ===== t6mp 005bde20: GetArrayIndexName (the array index key (u - 0x800000) & 0xffffff; inlined in the server) =====
    static uint GetArrayIndexName(GscInstance inst, uint unsignedValue) => (unsignedValue + 0xff800000u) & 0xffffff;

    // ===== t6mp 005ad000: AllocChildThread (inlined in the server) =====
    // A function call's thread object: w = parentLocalId << 8 | VAR_CHILD_THREAD, refCount 0, self.
    static uint AllocChildThread(GscInstance inst, uint self, uint parentLocalId)
    {
        uint id = AllocVariable(inst);
        ref ObjectVariableValue value = ref Obj(inst, id);
        value.w = parentLocalId << 8 | VAR_CHILD_THREAD;
        value.u_f_prev = 0;
        value.u_f_next = (ushort)self;
        return id;
    }

    // ===== t6mp 0056f210: AllocThread (inlined in the server) =====
    // A thread object: w = VAR_THREAD, refCount 0, self.
    static uint AllocThread(GscInstance inst, uint self)
    {
        uint id = AllocVariable(inst);
        ref ObjectVariableValue value = ref Obj(inst, id);
        value.w = VAR_THREAD;
        value.u_f_prev = 0;
        value.u_f_next = (ushort)self;
        return id;
    }

    // ===== t6mp 004b3ce0: GetNewObjectVariableReverse (the append form of GetNewObjectVariable; inlined in the server's
    // OP_WaitTillFrameEnd) =====
    static uint GetNewObjectVariableReverse(GscInstance inst, uint parentId, uint id)
    {
        uint name = id + 0x10000;
        return GetNewVariableIndexReverseInternal2(inst, parentId, name, (parentId * 0x65 + name) & CHILD_BUCKET_MASK,
            parentId << 16 | name >> 8);
    }

    // ===== t6mp 00542780: the scr_entref_t of an entity object (inlined in the server's OP_CallBuiltinMethod) =====
    // entnum = f.next & 0x3fff, classnum = w >> 8, client = f.next >> 14.
    static scr_entref_t GetEntityRef(GscInstance inst, uint entId)
    {
        ref ObjectVariableValue value = ref Obj(inst, entId);
        return new scr_entref_t((ushort)(value.u_f_next & 0x3fff), (ushort)(value.w >> 8), value.u_f_next >> 14);
    }

    // ===== t6mp 004c6020: Scr_EvalFieldVariable (OP_EvalFieldVariable's lookup; inlined in the server) =====
    // (inst, objectId, name): a script field of an object with children, else a native entity field, else undefined.
    static VariableValue Scr_EvalFieldVariable(GscInstance inst, uint objectId, uint name)
    {
        uint w = Obj(inst, objectId).w;
        if (((w >> 7) & 1) != 0)
        {
            uint id = FindVariable(inst, objectId, name);
            if (id != 0)
                return Scr_EvalVariable(inst, id);
        }
        if ((Obj(inst, objectId).w & VAR_MASK) != VAR_ENTITY)
            return new VariableValue(VAR_UNDEFINED, 0);
        return Scr_EvalVariableEntityField(inst, objectId, name);
    }

    // ===== t6mp 004f8c00: Scr_EvalVariableField (OP_Inc / OP_Dec's read; inlined in the server) =====
    // id 0: the entity field Scr_GetVariableFieldIndex left in entId / entFieldName.
    static VariableValue Scr_EvalVariableField(GscInstance inst, uint id)
    {
        if (id != 0)
            return Scr_EvalVariable(inst, id);
        return Scr_EvalVariableEntityField(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName);
    }

    // ===== t6mp 00546120: Scr_FirstArrayKey (inlined in the server's OP_FirstArrayKey) =====
    // The last child's key (the iteration runs last to first), undefined for an empty array.
    static VariableValue Scr_FirstArrayKey(GscInstance inst, uint arrayId)
    {
        uint id = inst.gScrVarGlob.objectVariableChildren[arrayId].lastChild;
        if (id == 0)
            return new VariableValue(VAR_UNDEFINED, 0);
        return Scr_GetArrayValue(inst, id);
    }

    // The inlined Scr_IsTrue of OP_JumpOnFalse / OP_JumpOnTrue (t6mp 008f7929..): int != 0, float != 0.0 (NaN is true);
    // anything else released, undefined, "cannot cast %s to bool", false.
    static bool Scr_IsTrueInline(GscInstance inst, ref VariableValue value)
    {
        int type = value.type;
        if (type == VAR_INTEGER)
            return value.u != 0;
        if (type == VAR_FLOAT)
            return !(value.floatValue == 0.0f);
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_UNDEFINED;
        VmError(inst, va("cannot cast %s to bool", var_typename[type]));
        return false;
    }

    // ===== t6mp 00601140: Scr_EvalBoolNot (inlined in the server) =====
    static void Scr_EvalBoolNot(GscInstance inst, ref VariableValue value)
    {
        if (value.type == VAR_INTEGER)
            value.u = value.u != 0 ? 1u : 0u;
        else
            Scr_CastBool_NonInteger(inst, ref value);
        if (value.type == VAR_INTEGER)
            value.u = value.u == 0 ? 1u : 0u;
    }

    // ===== t6mp 00636d10: Scr_EvalBoolComplement (inlined in the server) =====
    static void Scr_EvalBoolComplement(GscInstance inst, ref VariableValue value)
    {
        int type = value.type;
        if (type == VAR_INTEGER)
        {
            value.u = ~value.u;
            return;
        }
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_UNDEFINED;
        Scr_Error(inst, va("~ cannot be applied to \"%s\"", var_typename[type]), false);
    }

    // ===== t6mp 004b8a20: Scr_EvalOr (inlined in the server) =====
    static void Scr_EvalOr(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            value1.u |= value2.u;
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 006e00c0: Scr_EvalExOr (inlined in the server) =====
    static void Scr_EvalExOr(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            value1.u ^= value2.u;
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 0044df90: Scr_EvalAnd (inlined in the server) =====
    static void Scr_EvalAnd(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            value1.u &= value2.u;
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 006d7230: Scr_EvalInequality (inlined in the server) =====
    static void Scr_EvalInequality(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        Scr_EvalEquality(inst, ref value1, ref value2);
        value1.u = value1.u == 0 ? 1u : 0u;
    }

    // ===== t6mp 00448f40: Scr_EvalLessEqual (inlined in the server) =====
    static void Scr_EvalLessEqual(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        Scr_EvalGreater(inst, ref value1, ref value2);
        value1.u = value1.u == 0 ? 1u : 0u;
    }

    // ===== t6mp 00674750: Scr_EvalGreaterEqual (inlined in the server) =====
    static void Scr_EvalGreaterEqual(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        Scr_EvalLess(inst, ref value1, ref value2);
        value1.u = value1.u == 0 ? 1u : 0u;
    }

    // ===== t6mp 004f8eb0: Scr_EvalShiftLeft (inlined in the server) =====
    static void Scr_EvalShiftLeft(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            value1.u <<= (int)(value2.u & 0x1f);
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 00656850: Scr_EvalShiftRight (inlined in the server) =====
    static void Scr_EvalShiftRight(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            value1.intValue >>= (int)(value2.u & 0x1f);
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // ===== t6mp 004084f0: Scr_EvalMod (inlined in the server) =====
    static void Scr_EvalMod(GscInstance inst, ref VariableValue value1, ref VariableValue value2)
    {
        if (value1.type == VAR_INTEGER && value2.type == VAR_INTEGER)
        {
            int divisor = value2.intValue;
            if (divisor != 0)
            {
                // idiv: int.MinValue % -1 raises #DE in retail (an unhandled exception).
                if (divisor == -1 && value1.intValue == int.MinValue)
                    throw new GscTrapException(0x0040850e, "Scr_EvalMod: idiv overflow (int.MinValue % -1 faults in retail)");
                value1.intValue %= divisor;
                return;
            }
            value1.u = 0;
            Scr_Error(inst, "divide by 0", false);
            return;
        }
        Scr_UnmatchingTypesError(inst, ref value1, ref value2);
    }

    // The wait conversion of OP_Wait / OP_RealWait (t6mp 008f6d9a / 008f70c7): fld (float) + fadd 2^-30 (double, x87
    // extended) + fistp (round to nearest even). For a non-negative float v the extended sum v + 2^-30 is exact, so the
    // result is floor(v) + 1 when frac(v) >= 0.5 and floor(v) otherwise; NaN and values of 2^31 and above give the
    // integer indefinite 0x80000000 (read back as negative).
    static int X87RoundWait(float value)
    {
        if (float.IsNaN(value) || value >= 2147483648.0f)
            return int.MinValue;
        double floor = Math.Floor(value);
        double frac = value - floor;
        return (int)(frac >= 0.5 ? floor + 1 : floor);
    }
}
