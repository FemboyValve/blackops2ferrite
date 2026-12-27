using System.Text;
using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_vm: the parameter API the builtins use (Scr_Get* read parameter `index` counted down from the top of the
// builtin's out parameters, Scr_Add* push the return value / the parameters of a script call), the thread entry points
// (Scr_ExecThread / Scr_ExecEntThreadNum / Scr_AddExecThread / Scr_AddExecEntThreadNum / Scr_FreeThread), the notifies
// from code (Scr_NotifyId and its per-entity / level forms), the frame tick (Scr_IncTime / Scr_RunCurrentThreads), the
// error entry points (Scr_Error / Scr_ParamError / Scr_ObjectError / Scr_TerminalError) and the native entity field
// bridge (GetEntityFieldValue / SetEntityFieldValue).
//
// Every function is t6mp's (address in its banner) unless marked `t6mp ?` (not found standalone; the reference's
// server body). t6mp's Scr_Get* report a type mismatch through Scr_Error (005bf5e0) with error_index = index + 1 and
// then fall into the "parameter %d does not exist" report (when Scr_Error returns); the transcription keeps both.
// ============================================================================

internal static partial class GscVm
{
    // ---- errors ----

    // ===== t6mp (inlined everywhere: `if (!error_message) { I_strncpyz(error_message, text, 0x400); ... }`):
    // Scr_SetErrorMessage (server 00783dc0) =====
    // The first error of a frame wins; the text is copied into the one shared char[0x400] (02e27c70, at most 0x3ff
    // chars) and error_message points at it. A NULL text leaves the buffer empty.
    public static void Scr_SetErrorMessage(GscInstance inst, string? error)
    {
        if (inst.gScrVarPub.error_message != null)
            return;
        error ??= "";
        g_error_message_buffer = error.Length > 0x3ff ? error[..0x3ff] : error;
        inst.gScrVarPub.error_message = g_error_message_buffer;
    }

    /// <summary>The char[0x400] error buffer both instances copy their message into (t6mp 02e27c70). error_message is
    /// a string in the port, so the buffer's text is kept here for the one reader of the buffer itself
    /// (Scr_TerminalError's second copy).</summary>
    static string g_error_message_buffer = "";

    // ===== t6mp 005bf5e0: Scr_Error (server 00783e20) =====
    public static void Scr_Error(GscInstance inst, string? error, bool force_terminal)
    {
        Scr_SetErrorMessage(inst, error);
        inst.gScrVmPub.terminal_error = force_terminal;
        Scr_ErrorInternal(inst);
    }

    // ===== t6mp 00645aa0: Scr_ParamError (server 00783e50) =====
    public static void Scr_ParamError(GscInstance inst, uint index, string error)
    {
        inst.gScrVarPub.error_index = (int)index + 1;
        Scr_SetErrorMessage(inst, error);
        inst.gScrVmPub.terminal_error = false;
        Scr_ErrorInternal(inst);
    }

    // ===== t6mp ?: Scr_ObjectError (server 00783e80) =====
    public static void Scr_ObjectError(GscInstance inst, string error)
    {
        inst.gScrVarPub.error_index = -1;
        Scr_SetErrorMessage(inst, error);
        inst.gScrVmPub.terminal_error = false;
        Scr_ErrorInternal(inst);
    }

    // ===== t6mp 006cfd90: the terminal script error (inlined in the server's allocators) =====
    // The message, Scr_DumpScriptThreads (0067a7b0), the empty stub 00909e90, terminal_error; a message still unset
    // then (Scr_DumpScriptThreads never clears it) takes the shared buffer's current text (I_strncpyz of the buffer
    // onto itself); Scr_ErrorInternal.
    public static void Scr_TerminalError(GscInstance inst, string error)
    {
        Scr_SetErrorMessage(inst, error);
        Scr_DumpScriptThreads(inst);
        inst.gScrVmPub.terminal_error = true;
        inst.gScrVarPub.error_message ??= g_error_message_buffer;
        Scr_ErrorInternal(inst);
    }

    // The "parameter %d does not exist" arm every Scr_Get* ends with (t6mp: va, the inline Scr_SetErrorMessage,
    // terminal_error = 0, Scr_ErrorInternal).
    static void ParamDoesNotExist(GscInstance inst, uint index)
    {
        Scr_SetErrorMessage(inst, va("parameter %d does not exist", (int)(index + 1)));
        inst.gScrVmPub.terminal_error = false;
        Scr_ErrorInternal(inst);
    }

    static string va(string format, params object[] args) => GscFormat.va(format, args);

    /// <summary>A retail const char* argument as the string list reads it (through its NUL): the bytes as given
    /// when they hold a NUL, else with one appended. Callers may pass the text with or without its terminator.</summary>
    static ReadOnlySpan<byte> CStr(ReadOnlySpan<byte> text)
    {
        if (text.IndexOf((byte)0) >= 0)
            return text;
        var terminated = new byte[text.Length + 1];
        text.CopyTo(terminated);
        return terminated;
    }

    // ---- parameters (index 0 = the top of the out parameters) ----

    static ref VariableValue Param(GscInstance inst, uint index) => ref inst.vmValues[inst.gScrVmPub.top - (int)index];

    // ===== t6mp 00403360: Scr_ClearOutParams (server 0077ad80) =====
    public static void Scr_ClearOutParams(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int top = vm.top;
        uint count = vm.outparamcount;
        vm.top = top - (int)count;
        vm.outparamcount = 0;
        for (; count != 0; --count)
        {
            RemoveRefToValue(inst, inst.vmValues[top].type, inst.vmValues[top].u);
            --top;
        }
    }

    // ===== t6mp (inlined: every builtin reads gScrVmPub.outparamcount): Scr_GetNumParam =====
    public static uint Scr_GetNumParam(GscInstance inst) => inst.gScrVmPub.outparamcount;

    // ===== t6mp 004e5920: Scr_GetInt (server 00782b60) =====
    public static int Scr_GetInt(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_INTEGER)
                return value.intValue;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not an int", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 00581e50: Scr_GetFloat (server 00782df0) =====
    // Returned on the x87 stack: fld of a float parameter, fild of an int one (both exact in a double); the error arm
    // returns fldz.
    public static double Scr_GetFloat(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_FLOAT)
                return value.floatValue;
            if (value.type == VAR_INTEGER)
                return value.intValue;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not a float", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0.0;
    }

    // ===== t6mp 006be970: Scr_GetVector (server 007831c0) =====
    // The three floats copied (fld / fstp: bit-exact).
    public static void Scr_GetVector(GscInstance inst, uint index, Span<float> vectorValue)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_VECTOR)
            {
                vectorValue[0] = VectorComponent(inst, value.u, 0);
                vectorValue[1] = VectorComponent(inst, value.u, 1);
                vectorValue[2] = VectorComponent(inst, value.u, 2);
                return;
            }
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not a vector", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
    }

    // ===== t6mp 004c8ba0: Scr_GetConstString (server 00782eb0) =====
    // The parameter cast to a string (Scr_CastString); a failed cast has set its own message.
    public static uint Scr_GetConstString(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            if (Scr_CastString(inst, ref Param(inst, index)))
                return Param(inst, index).u;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_ErrorInternal(inst);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 005224b0: Scr_GetConstLowercaseString (server 00782f30) =====
    // The string lowercased byte by byte (CRT tolower, "C" locale: 'A'..'Z'), interned (SL_GetString_(s, 0)), the
    // parameter's own string released; the lowercase one takes its place.
    public static uint Scr_GetConstLowercaseString(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (Scr_CastString(inst, ref value))
            {
                uint stringValue = value.u;
                ReadOnlySpan<byte> str = inst.sl.SL_ConvertToString(stringValue);
                Span<byte> lower = stackalloc byte[str.Length + 1];
                for (int i = 0; i < str.Length; ++i)
                    lower[i] = (byte)((uint)(str[i] - 'A') < 26u ? str[i] + 0x20 : str[i]);
                lower[str.Length] = 0;
                value.u = inst.sl.SL_GetString_(lower, 0);
                inst.sl.SL_RemoveRefToString(stringValue);
                return value.u;
            }
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_ErrorInternal(inst);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp ?: Scr_GetString (server 00783090) =====
    // The bytes of Scr_GetConstString's string (without the NUL); empty for 0.
    public static ReadOnlySpan<byte> Scr_GetString(GscInstance inst, uint index)
    {
        uint stringValue = Scr_GetConstString(inst, index);
        return stringValue != 0 ? inst.sl.SL_ConvertToString(stringValue) : ReadOnlySpan<byte>.Empty;
    }

    // ===== t6mp 0056e160: Scr_GetConstIString (server 00783130) =====
    public static uint Scr_GetConstIString(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_ISTRING)
                return value.u;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not a localized string", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp ?: Scr_GetIString: the bytes of Scr_GetConstIString's string =====
    public static ReadOnlySpan<byte> Scr_GetIString(GscInstance inst, uint index)
    {
        uint stringValue = Scr_GetConstIString(inst, index);
        return inst.sl.SL_ConvertToString(stringValue);
    }

    // ===== t6mp 0046e000: Scr_GetDebugString (server 007830c0) =====
    public static ReadOnlySpan<byte> Scr_GetDebugString(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            Scr_CastDebugString(inst, ref value);
            return inst.sl.SL_ConvertToString(value.u);
        }
        Scr_Error(inst, va("parameter %d does not exist", (int)(index + 1)), false);
        return ReadOnlySpan<byte>.Empty;
    }

    // ===== t6mp 006d63a0: Scr_GetType (server 007834f0) =====
    public static int Scr_GetType(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
            return Param(inst, index).type;
        Scr_Error(inst, va("parameter %d does not exist", (int)(index + 1)), false);
        return 0;
    }

    // ===== t6mp 00516980: Scr_GetTypeName (server 00783550) =====
    public static string? Scr_GetTypeName(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
            return var_typename[Param(inst, index).type];
        Scr_Error(inst, va("parameter %d does not exist", (int)(index + 1)), false);
        return null;
    }

    // ===== t6mp 004a2450: Scr_GetPointerType (server 007835b0) =====
    public static int Scr_GetPointerType(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_POINTER)
                return (int)GetObjectType(inst, value.u);
            Scr_Error(inst, va("type %s is not an object", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 005a59a0: Scr_GetEntityRef (server 00783310) =====
    public static scr_entref_t Scr_GetEntityRef(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_POINTER)
            {
                uint id = value.u;
                if (GetObjectType(inst, id) == VAR_ENTITY)
                    return GetEntityRef(inst, id);
                inst.gScrVarPub.error_index = (int)index + 1;
                Scr_Error(inst, va("type %s is not an entity", var_typename[GetObjectType(inst, id)]), false);
            }
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not an entity", var_typename[Param(inst, index).type]), false);
        }
        ParamDoesNotExist(inst, index);
        return default;
    }

    // ===== t6mp 0048c6c0: Scr_GetObject (server 00783450) =====
    public static uint Scr_GetObject(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_POINTER)
                return value.u;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not an object", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 0040af60: Scr_GetFunc (server 00783270) =====
    public static uint Scr_GetFunc(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_FUNCTION)
                return value.u;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_Error(inst, va("type %s is not a function", var_typename[value.type]), false);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 00600860: Scr_GetAnim (server 00782c00) =====
    // A mismatch sets error_message directly (va's buffer, no copy), releases the value, error_index, Scr_ErrorInternal.
    public static uint Scr_GetAnim(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_ANIMATION)
                return value.u;
            inst.gScrVarPub.error_message = va("type %s is not an anim", var_typename[value.type]);
            RemoveRefToValue(inst, value.type, value.u);
            value.type = VAR_UNDEFINED;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_ErrorInternal(inst);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ===== t6mp 00410160: Scr_GetAnimTree (server 00782cd0) =====
    // (index, user): the #animtree value is an integer, the tree's index among the user's loaded trees; the result is
    // xanim_lookup[user][index]. An index past xanim_num[user] or an unloaded tree is "bad anim tree"; either mismatch
    // sets error_message directly, releases the value, error_index, Scr_ErrorInternal.
    public static uint Scr_GetAnimTree(GscInstance inst, uint index, uint user)
        => inst.gScrAnimPub.xanim_lookup[user][Scr_GetAnimTreeIndex(inst, index, user,
            tree => inst.gScrAnimPub.xanim_lookup[user][tree] != 0)];

    /// <summary>The same argument/error contract for hosts with typed animation
    /// owners instead of native XAnim_s pointers. Returns the registered tree index.</summary>
    public static uint Scr_GetAnimTreeIndex(GscInstance inst, uint index, uint user, Func<uint, bool> loaded)
    {
        if (index < inst.gScrVmPub.outparamcount)
        {
            ref VariableValue value = ref Param(inst, index);
            if (value.type == VAR_INTEGER)
            {
                uint tree = value.u;
                if (tree <= inst.gScrAnimPub.xanim_num[user] && loaded(tree))
                    return tree;
                inst.gScrVarPub.error_message = "bad anim tree";
            }
            else
                inst.gScrVarPub.error_message = va("type %s is not an animtree", var_typename[value.type]);
            RemoveRefToValue(inst, value.type, value.u);
            value.type = VAR_UNDEFINED;
            inst.gScrVarPub.error_index = (int)index + 1;
            Scr_ErrorInternal(inst);
        }
        ParamDoesNotExist(inst, index);
        return 0;
    }

    // ---- values pushed (a builtin's return value, a script call's parameters) ----

    // The push every Scr_Add* inlines (t6mp: Scr_ClearOutParams when there are out parameters, the overflow check
    // against maxstack, top + 1, inparamcount + 1).
    static ref VariableValue Push(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        if (vm.outparamcount != 0)
            Scr_ClearOutParams(inst);
        if (vm.top == vm.maxstack)
            Sys_Error("Internal script stack overflow");
        ++vm.top;
        ++vm.inparamcount;
        return ref inst.vmValues[vm.top];
    }

    // ===== t6mp 00577450: Sys_Error (the engine's fatal error: the process ends) =====
    static void Sys_Error(string text) => throw new GscComErrorException(GscSys.ERR_FATAL, "Sys_Error: " + text);

    // ===== t6mp 004099d0: Scr_AddUndefined (server 00783780) =====
    public static void Scr_AddUndefined(GscInstance inst) => Push(inst).type = VAR_UNDEFINED;

    // ===== t6mp 00523b50: Scr_AddInt (server 00783650) =====
    public static void Scr_AddInt(GscInstance inst, int value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_INTEGER;
        slot.intValue = value;
    }

    // ===== t6mp ?: Scr_AddBool (server 00783650: one body with Scr_AddInt, the bool pushed as the int 0 / 1) =====
    public static void Scr_AddBool(GscInstance inst, bool value) => Scr_AddInt(inst, value ? 1 : 0);

    // ===== t6mp 006025a0: Scr_AddFloat (server 007836b0) =====
    public static void Scr_AddFloat(GscInstance inst, float value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_FLOAT;
        slot.floatValue = value;
    }

    // ===== t6mp 0044f420: Scr_AddAnim (server 00783720) =====
    public static void Scr_AddAnim(GscInstance inst, uint value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_ANIMATION;
        slot.u = value;
    }

    // ===== t6mp 00477f50: Scr_AddObject (server 007837e0) =====
    public static void Scr_AddObject(GscInstance inst, uint id)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_POINTER;
        slot.u = id;
        AddRefToObject(inst, id);
    }

    // ===== t6mp ?: Scr_AddEntity (server 005f4050) =====
    // Retail takes the gentity_t and reads its number: the entity object of (entnum, classnum 0 = CLASS_NUM_ENTITY,
    // the primary local client) pushed (Scr_GetEntityId, Scr_AddObject).
    public static void Scr_AddEntity(GscInstance inst, int entnum) =>
        Scr_AddObject(inst, Scr_GetEntityId(inst, entnum, 0, Host(inst).primaryLocalClient));

    // ===== t6mp 0048f350: Scr_AddString (server 00783860) =====
    public static void Scr_AddString(GscInstance inst, ReadOnlySpan<byte> value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_STRING;
        slot.u = inst.sl.SL_GetString_(CStr(value), 0);
    }

    // ===== t6mp 004554a0: Scr_AddIString (server 007838e0) =====
    public static void Scr_AddIString(GscInstance inst, ReadOnlySpan<byte> value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_ISTRING;
        slot.u = inst.sl.SL_GetString_(CStr(value), 0);
    }

    // ===== t6mp 0066b740: Scr_AddConstString (server 00783960) =====
    public static void Scr_AddConstString(GscInstance inst, uint value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_STRING;
        slot.u = value;
        inst.sl.SL_AddRefToString(value);
    }

    // ===== t6mp 004fb520: Scr_AddVectorInternal (server 007839d0) =====
    public static void Scr_AddVectorInternal(GscInstance inst, ReadOnlySpan<float> value)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_VECTOR;
        slot.u = Scr_AllocVector(inst, value[0], value[1], value[2]);
    }

    // ===== t6mp 0052c450: Scr_AddVector (server 00783a60) =====
    // A component whose exponent is all ones (inf / NaN) becomes 0.
    public static void Scr_AddVector(GscInstance inst, ReadOnlySpan<float> value)
    {
        static bool Bad(float f) => (BitConverter.SingleToUInt32Bits(f) & 0x7f800000) == 0x7f800000;
        if (!Bad(value[0]) && !Bad(value[1]) && !Bad(value[2]))
        {
            Scr_AddVectorInternal(inst, value);
            return;
        }
        Span<float> fixedValue = [Bad(value[0]) ? 0.0f : value[0], Bad(value[1]) ? 0.0f : value[1], Bad(value[2]) ? 0.0f : value[2]];
        Scr_AddVectorInternal(inst, fixedValue);
    }

    // ===== t6mp 004783b0: Scr_AddValue (server 00783b50) =====
    public static void Scr_AddValue(GscInstance inst, VariableValue value)
    {
        ref VariableValue slot = ref Push(inst);
        AddRefToValue(inst, value.type, value.u);
        slot = value;
    }

    // ===== t6mp 0049e5e0: Scr_MakeArray (server 00783c10) =====
    public static void Scr_MakeArray(GscInstance inst)
    {
        ref VariableValue slot = ref Push(inst);
        slot.type = VAR_POINTER;
        slot.u = Scr_AllocArray(inst);
    }

    // ===== t6mp ?: Scr_AddArray (server 00783c90) =====
    // The top value appended to the array below it under the next index key (the array's size).
    public static void Scr_AddArray(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        --vm.top;
        --vm.inparamcount;
        uint parentId = inst.vmValues[vm.top].u;
        uint name = (Obj(inst, parentId).u_f_next + 0xff800000u) & 0xffffff;
        uint index = GetNewVariableIndexInternal2(inst, parentId, name, (parentId * 0x65 + name) & CHILD_BUCKET_MASK,
            parentId << 16 | name >> 8);
        ref VariableValue value = ref inst.vmValues[vm.top + 1];
        Child(inst, index).u = value.u;
        Child(inst, index).type = (byte)value.type;
    }

    // ===== t6mp ?: Scr_AddArrayStringIndexed (server 00783d30) =====
    public static void Scr_AddArrayStringIndexed(GscInstance inst, uint stringValue)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        --vm.top;
        --vm.inparamcount;
        uint parentId = inst.vmValues[vm.top].u;
        uint index = GetNewVariableIndexInternal2(inst, parentId, stringValue,
            (parentId * 0x65 + stringValue) & CHILD_BUCKET_MASK, parentId << 16 | stringValue >> 8);
        ref VariableValue value = ref inst.vmValues[vm.top + 1];
        Child(inst, index).u = value.u;
        Child(inst, index).type = (byte)value.type;
    }

    // ---- threads from code ----

    // ===== t6mp 005c56a0: Scr_AllocObject (inlined in the server) =====
    public static uint Scr_AllocObject(GscInstance inst)
    {
        uint id = AllocVariable(inst);
        Obj(inst, id).w = VAR_OBJECT;
        Obj(inst, id).u_f_prev = 0;
        return id;
    }

    // ===== t6mp 004a55a0: Scr_ExecThread (server 00782400) =====
    // A new thread (self level) runs handle with the paramcount values on top; the value it leaves is dropped; the
    // thread's id is returned (the caller frees it: Scr_FreeThread).
    public static ushort Scr_ExecThread(GscInstance inst, uint handle, uint paramcount)
    {
        if (inst.gScrVmPub.function_count == 0)
            inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
        AddRefToObject(inst, inst.gScrVarPub.levelId);
        uint localId = AllocThread(inst, inst.gScrVarPub.levelId);
        uint id = VM_Execute(inst, localId, handle, paramcount);
        DropTop(inst);
        return (ushort)id;
    }

    // ===== t6mp 0066e790: Scr_ExecEntThreadNum (server 007824f0) =====
    public static ushort Scr_ExecEntThreadNum(GscInstance inst, int entnum, uint classnum, uint handle, uint paramcount,
        int localClientNum)
    {
        if (inst.gScrVmPub.function_count == 0)
            inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
        uint entId = Scr_GetEntityId(inst, entnum, classnum, localClientNum);
        AddRefToObject(inst, entId);
        uint localId = AllocThread(inst, entId);
        uint id = VM_Execute(inst, localId, handle, paramcount);
        DropTop(inst);
        return (ushort)id;
    }

    // The tail both Exec functions share: the value the thread left released, undefined, popped.
    static void DropTop(GscInstance inst)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
        inst.vmValues[vm.top].type = VAR_UNDEFINED;
        --vm.top;
        --vm.inparamcount;
    }

    // ===== t6mp 004fc9c0: Scr_AddExecThread (server 007825e0) =====
    // As Scr_ExecThread, the thread released at once; its value stays as an out parameter.
    public static void Scr_AddExecThread(GscInstance inst, uint handle, uint paramcount)
    {
        if (inst.gScrVmPub.function_count == 0)
            inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
        AddRefToObject(inst, inst.gScrVarPub.levelId);
        uint localId = AllocThread(inst, inst.gScrVarPub.levelId);
        RemoveRefToObject(inst, VM_Execute(inst, localId, handle, paramcount));
        ++inst.gScrVmPub.outparamcount;
        --inst.gScrVmPub.inparamcount;
    }

    // ===== t6mp 0059dc80: Scr_AddExecEntThreadNum =====
    public static void Scr_AddExecEntThreadNum(GscInstance inst, int entnum, uint classnum, uint handle, uint paramcount)
    {
        if (inst.gScrVmPub.function_count == 0)
            inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
        uint entId = Scr_GetEntityId(inst, entnum, classnum, 0);
        AddRefToObject(inst, entId);
        uint localId = AllocThread(inst, entId);
        RemoveRefToObject(inst, VM_Execute(inst, localId, handle, paramcount));
        ++inst.gScrVmPub.outparamcount;
        --inst.gScrVmPub.inparamcount;
    }

    // ===== t6mp 005dd4c0: Scr_FreeThread =====
    public static void Scr_FreeThread(GscInstance inst, ushort handle) => RemoveRefToObject(inst, handle);

    // ---- notifies from code ----

    // ===== t6mp 004b28d0: Scr_NotifyId (server 00781770) =====
    // (inst, clientNum (unused), id, stringValue, paramcount): the paramcount values on top are the notify's
    // parameters; the slot below them is marked VAR_PRECODEPOS for the call and restored; the parameters are popped.
    public static void Scr_NotifyId(GscInstance inst, int clientNum, uint id, uint stringValue, uint paramcount)
    {
        _ = clientNum;
        scrVmPub_t vm = inst.gScrVmPub;
        if (vm.outparamcount != 0)
            Scr_ClearOutParams(inst);
        int startTop = vm.top - (int)paramcount;
        uint inparamcount = vm.inparamcount - paramcount;
        if (id != 0)
        {
            int type = inst.vmValues[startTop].type;
            inst.vmValues[startTop].type = VAR_PRECODEPOS;
            vm.inparamcount = 0;
            VM_Notify(inst, id, stringValue, vm.top);
            inst.vmValues[startTop].type = type;
        }
        while (vm.top != startTop)
        {
            RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
            --vm.top;
        }
        vm.inparamcount = inparamcount;
    }

    // ===== t6mp 004bc300: the entity notify (FindEntityId, Scr_NotifyId) =====
    public static void Scr_NotifyNumInternal(GscInstance inst, int clientNum, int entnum, uint classnum, uint stringValue,
        uint paramcount)
    {
        uint id = FindEntityId(inst, entnum, classnum, clientNum);
        Scr_NotifyId(inst, clientNum, id, stringValue, paramcount);
    }

    // ===== t6mp 004f6260: Scr_NotifyNum (server 00781850): instance 0, the primary local client =====
    public static void Scr_NotifyNum(GscInstance inst, int entnum, uint classnum, uint stringValue, uint paramcount)
    {
        int client = Host(inst).primaryLocalClient;
        uint id = FindEntityId(inst, entnum, classnum, client);
        Scr_NotifyId(inst, client, id, stringValue, paramcount);
    }

    // ===== t6mp 006957e0: CScr_NotifyNum (server 007818c0): instance 1 =====
    public static void CScr_NotifyNum(GscInstance inst, int localClientNum, int entnum, uint classnum, uint stringValue,
        uint paramcount)
    {
        uint id = FindEntityId(inst, entnum, classnum, localClientNum);
        Scr_NotifyId(inst, localClientNum, id, stringValue, paramcount);
    }

    // ===== t6mp 006c6500: Scr_NotifyLevel (server 00781930): level of instance 0, inparamcount parameters =====
    public static void Scr_NotifyLevel(GscInstance inst, uint stringValue) =>
        Scr_NotifyId(inst, Host(inst).primaryLocalClient, inst.gScrVarPub.levelId, stringValue, inst.gScrVmPub.inparamcount);

    // ===== t6mp 00508660: Scr_NotifyLevel (server 00781950): the string interned (SL_GetString_(s, 0)) and released =====
    public static void Scr_NotifyLevel(GscInstance inst, ReadOnlySpan<byte> notifyString)
    {
        uint stringValue = inst.sl.SL_GetString_(CStr(notifyString), 0);
        Scr_NotifyId(inst, Host(inst).primaryLocalClient, inst.gScrVarPub.levelId, stringValue, inst.gScrVmPub.inparamcount);
        inst.sl.SL_RemoveRefToString(stringValue);
    }

    // ===== t6mp 006bf110: CScr_NotifyLevel (server 007819d0): level of instance 1 =====
    public static void CScr_NotifyLevel(GscInstance inst, int localClientNum, ReadOnlySpan<byte> notifyString)
    {
        uint stringValue = inst.sl.SL_GetString_(CStr(notifyString), 0);
        Scr_NotifyId(inst, localClientNum, inst.gScrVarPub.levelId, stringValue, inst.gScrVmPub.inparamcount);
        inst.sl.SL_RemoveRefToString(stringValue);
    }

    // ===== t6mp 0053bdb0: CScr_NotifyLevel (the string value form): level of instance 1 =====
    public static void CScr_NotifyLevel(GscInstance inst, int localClientNum, uint stringValue) =>
        Scr_NotifyId(inst, localClientNum, inst.gScrVarPub.levelId, stringValue, inst.gScrVmPub.inparamcount);

    // ===== t6mp 00419a10: Scr_CancelNotifyList (server 00781a60) =====
    // Every thread waiting on an object's notifies (waittill: its waittill cancelled and its stack trimmed; endon: its
    // waittill cancelled, its OBJECT_STACK trimmed, the thread killed) until the object's notify list is gone.
    public static void Scr_CancelNotifyList(GscInstance inst, uint notifyListOwnerId)
    {
        uint index;
        while ((index = FindVariable(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST)) != 0)
        {
            uint notifyListId = Child(inst, index).u;
            uint first = inst.gScrVarGlob.objectVariableChildren[notifyListId].firstChild;
            if (first == 0)
                return;
            uint notifyNameListId = Child(inst, first).u;
            uint waiter = inst.gScrVarGlob.objectVariableChildren[notifyNameListId].firstChild;
            if (waiter == 0)
                return;
            uint startLocalId = ChildObjectName(inst, waiter);
            if (Child(inst, waiter).type == VAR_STACK)
            {
                uint stackValue = Child(inst, waiter).u;
                Scr_CancelWaittill(inst, startLocalId);
                VM_TrimStack(inst, startLocalId, stackValue, false);
            }
            else
            {
                AddRefToObject(inst, startLocalId);
                Scr_CancelWaittill(inst, startLocalId);
                uint threadId = GetStartLocalId(inst, ObjNext(inst, startLocalId));
                uint stackIndex = FindVariable(inst, threadId, OBJECT_STACK);
                if (stackIndex != 0)
                    VM_TrimStack(inst, threadId, Child(inst, stackIndex).u, true);
                KillNotifiedThread(inst, startLocalId);
                RemoveRefToEmptyObject(inst, startLocalId);
            }
        }
    }

    // ===== t6mp 006838e0: RemoveRefToEmptyObject (inlined in the server) =====
    // refCount - 1, or (the last reference) the object freed onto the free list's head.
    static void RemoveRefToEmptyObject(GscInstance inst, uint id)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        ushort refCount = values[id].u_f_prev;
        if (refCount != 0)
        {
            values[id].u_f_prev = (ushort)(refCount - 1);
            return;
        }
        values[id].w = VAR_FREE;
        ushort next = values[0].u_f_next;
        values[id].u_f_prev = 0;
        values[id].u_f_next = next;
        values[next].u_f_prev = (ushort)id;
        values[0].u_f_next = (ushort)id;
    }

    // ---- the frame ----

    // ===== t6mp 00417c90: Scr_IncTime (server 00784020) =====
    // Unless block_execution: the threads due this frame run (VM_SetTime), timed; then the freed entities' objects go
    // (Scr_FreeEntityList) and time advances (24 bits: the top byte cleared).
    public static void Scr_IncTime(GscInstance inst)
    {
        if (!inst.gScrVmPub.block_execution)
        {
            uint start = Host(inst).timeGetTime();
            VM_SetTime(inst);
            inst.gScrNextElapsedTime = (int)Host(inst).timeGetTime();
            inst.gScrExecuteTime += (int)(Host(inst).timeGetTime() - start);
        }
        Scr_FreeEntityList(inst);
        ++inst.gScrVarPub.time;
        inst.gScrVarPub.time &= 0x00ffffff;
    }

    // ===== t6mp 0066d0d0: Scr_RunCurrentThreads (no server counterpart): Scr_IncTime without the free list and time step =====
    public static void Scr_RunCurrentThreads(GscInstance inst)
    {
        if (inst.gScrVmPub.block_execution)
            return;
        uint start = Host(inst).timeGetTime();
        VM_SetTime(inst);
        inst.gScrNextElapsedTime = (int)Host(inst).timeGetTime();
        inst.gScrExecuteTime += (int)(Host(inst).timeGetTime() - start);
    }

    // ---- the native entity fields ----

    // ===== t6mp 0067a590: GetEntityFieldValue (server 00783f70) =====
    // The field getter pushes into gScrVmGlob.eval_stack[0] (top parked at eval_stack - 1); top restored,
    // inparamcount 0.
    public static VariableValue GetEntityFieldValue(GscInstance inst, uint classnum, int entnum, int clientNum, int offset)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int top = vm.top;
        vm.top = GscInstance.VM_EVAL_STACK - 1;
        inst.vmValues[GscInstance.VM_EVAL_STACK].type = VAR_UNDEFINED;
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT)
            Host(inst).CScr_GetEntityField(inst, classnum, entnum, (ushort)clientNum, offset);
        else
            Host(inst).Scr_GetObjectField(inst, classnum, entnum, offset);
        VariableValue value = inst.vmValues[GscInstance.VM_EVAL_STACK];
        vm.top = top;
        vm.inparamcount = 0;
        return value;
    }

    // ===== t6mp 005a8b70: SetEntityFieldValue (server 00783eb0) =====
    // The value as the setter's single out parameter (top = value, outparamcount 1); a field that did not take it:
    // false. A taken value the setter left in place is released and popped.
    public static bool SetEntityFieldValue(GscInstance inst, uint classnum, int entnum, int clientNum, int offset, VariableValue value)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int callerTop = vm.top;
        // Retail receives a pointer to the caller's value. This managed bridge
        // receives a copy in a dedicated scratch slot; that slot must never
        // escape as the active script stack after returning to the caller.
        inst.vmValues[GscInstance.VM_SETFIELD_VALUE] = value;
        vm.top = GscInstance.VM_SETFIELD_VALUE;
        vm.outparamcount = 1;
        try
        {
            bool taken = inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT
                ? Host(inst).CScr_SetEntityField(inst, classnum, entnum, (ushort)clientNum, offset)
                : Host(inst).Scr_SetObjectField(inst, classnum, entnum, offset);
            if (!taken)
            {
                vm.outparamcount = 0;
                return false;
            }
            if (vm.outparamcount != 0)
            {
                RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
                --vm.top;
                vm.outparamcount = 0;
            }
            return true;
        }
        finally { vm.top = callerTop; }
    }

    // ===== t6mp 00841a43..00841afc: an object's child walk (inlined in arraysort) =====
    // The first child of an object (0 when it has none), the next sibling of a child, and (type VAR_POINTER, the object
    // an entity: GetObjectType 0043e9f0 == VAR_ENTITY) the entity number of a child's value (Scr_GetEntityRef 00542780).
    public static uint Scr_GetFirstChild(GscInstance inst, uint objectId) =>
        inst.gScrVarGlob.objectVariableChildren[objectId].firstChild;

    public static uint Scr_GetNextSibling(GscInstance inst, uint childId) =>
        Child(inst, childId).nextSibling;

    public static bool Scr_TryGetChildEntity(GscInstance inst, uint childId, out ushort entnum)
    {
        ref ChildVariableValue child = ref Child(inst, childId);
        entnum = 0;
        if (child.type != VAR_POINTER || GetObjectType(inst, child.u) != VAR_ENTITY)
            return false;
        entnum = GetEntityRef(inst, child.u).entnum;
        return true;
    }
}
