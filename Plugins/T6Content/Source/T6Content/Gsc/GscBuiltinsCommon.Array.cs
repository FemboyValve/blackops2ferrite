using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.GscVm;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the array builtins of common_functions, transcribed from t6mp over lane B's cscr_variable array primitives
// (GscVariable.Array.cs). Every handler that takes an array first checks Scr_GetPointerType == VAR_ARRAY and reports
// "Parameter (%s) must be an array" (the parameter's type name) through Scr_ParamError, which longjmps.
// arraysort (00841990) is not here: it sorts entities by distance (g_entities, 0x31c-byte gentity_t) and belongs to the
// entity lane (G2).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    static void RegisterArray()
    {
        GscNatives.Register(0x008414b0, GScr_Array);
        GscNatives.Register(0x00841600, GScr_ArrayRemoveValue);
        GscNatives.Register(0x00841690, GScr_ArrayRemoveIndex);
        GscNatives.Register(0x00841720, GScr_ArrayInsert);
        GscNatives.Register(0x00841790, GScr_ArrayCombine);
        GscNatives.Register(0x00841850, GScr_ArrayCopy);
        GscNatives.Register(0x008418e0, GScr_IsInArray);
        GscNatives.Register(0x0083e850, GScr_GetArrayKeys);
        GscNatives.Register(0x0083e8d0, GScr_GetFirstArrayKey);
        GscNatives.Register(0x0083e920, GScr_GetNextArrayKey);
        GscNatives.Register(0x0083e980, GScr_GetLastArrayKey);
        GscNatives.Register(0x0083e9d0, GScr_GetPrevArrayKey);
    }

    // ===== t6mp 005894a0: the parameter's VariableValue (name not recovered) =====
    // index < outparamcount: the stack slot top - index; else Scr_Error va("parameter %d does not exist", index + 1).
    // Retail returns the slot's address; every caller here only reads it before the stack changes, so the port copies.
    static VariableValue GetParamValue(GscInstance inst, uint index)
    {
        if (index < inst.gScrVmPub.outparamcount)
            return inst.vmValues[inst.gScrVmPub.top - (int)index];
        Scr_Error(inst, GscFormat.va("parameter %d does not exist", (int)(index + 1)), false);
        return default;
    }

    /// <summary>The inline check every array builtin opens with.</summary>
    static void CheckArrayParam(GscInstance inst, uint index)
    {
        if (Scr_GetPointerType(inst, index) != VAR_ARRAY)
            Scr_ParamError(inst, index, GscFormat.va("Parameter (%s) must be an array", Scr_GetTypeName(inst, index)));
    }

    // ===== t6mp 008414b0: GScr_Array =====
    // The parameters up to the first undefined one are copied (each gaining a reference: the stack is cleared by the
    // first push), then pushed as a new array (Scr_MakeArray, then Scr_AddValue + Scr_AddArray each, releasing the copy's
    // reference). Retail copies into a 0x100-entry frame buffer; a script call carries at most 0xff parameters.
    static void GScr_Array(GscInstance inst)
    {
        int count = (int)Scr_GetNumParam(inst);
        var values = new VariableValue[Math.Max(count, 0)];
        for (int i = 0; i < count; i++)
        {
            if (Scr_GetType(inst, (uint)i) == VAR_UNDEFINED)
            {
                count = i;
                break;
            }
            values[i] = GetParamValue(inst, (uint)i);
            AddRefToValue(inst, values[i].type, values[i].u);
        }
        Scr_MakeArray(inst);
        for (int i = 0; i < count; i++)
        {
            Scr_AddValue(inst, values[i]);
            Scr_AddArray(inst);
            RemoveRefToValue(inst, values[i].type, values[i].u);
        }
    }

    // ===== t6mp 00841600: GScr_ArrayRemoveValue =====
    // (array, value [, preserve_keys]): preserve_keys is Scr_GetInt(2) != 0 only when exactly three parameters came.
    static void GScr_ArrayRemoveValue(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        VariableValue value = GetParamValue(inst, 1);
        int preserve = 0;
        if (Scr_GetNumParam(inst) == 3)
            preserve = Scr_GetInt(inst, 2);
        ArrayRemoveVariable(inst, arrayId, value, preserve != 0);
    }

    // ===== t6mp 00841690: GScr_ArrayRemoveIndex =====
    // (array, index [, preserve_keys]): as arrayremovevalue, the element keyed by the integer index.
    static void GScr_ArrayRemoveIndex(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        uint index = (uint)Scr_GetInt(inst, 1);
        int preserve = 0;
        if (Scr_GetNumParam(inst) == 3)
            preserve = Scr_GetInt(inst, 2);
        ArrayRemoveIndex(inst, arrayId, index, preserve != 0);
    }

    // ===== t6mp 00841720: GScr_ArrayInsert =====  (array, value, index).
    static void GScr_ArrayInsert(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        VariableValue value = GetParamValue(inst, 1);
        uint index = (uint)Scr_GetInt(inst, 2);
        ArrayInsertVariable(inst, arrayId, index, value);
    }

    // ===== t6mp 00841790: GScr_ArrayCombine =====  (array1, array2, allow_duplicates, preserve_keys).
    static void GScr_ArrayCombine(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint a1 = Scr_GetObject(inst, 0);
        CheckArrayParam(inst, 1);
        uint a2 = Scr_GetObject(inst, 1);
        int allowDuplicates = Scr_GetInt(inst, 2);
        int preserveKeys = Scr_GetInt(inst, 3);
        ArrayCombine(inst, a1, a2, allowDuplicates != 0, preserveKeys != 0);
    }

    // ===== t6mp 00841850: GScr_ArrayCopy =====
    // A new array (Scr_AllocArray) filled by CopyArray, pushed as a pointer, then released (the stack holds it).
    static void GScr_ArrayCopy(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        uint newId = Scr_AllocArray(inst);
        CopyArray(inst, arrayId, newId);
        Scr_AddValue(inst, new VariableValue(VAR_POINTER, newId));
        RemoveRefToValue(inst, VAR_POINTER, newId);
    }

    // ===== t6mp 008418e0: GScr_IsInArray =====  (array, value): Scr_AddInt(IsInArray).
    static void GScr_IsInArray(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        VariableValue value = GetParamValue(inst, 1);
        Scr_AddInt(inst, IsInArray(inst, arrayId, value) ? 1 : 0);
    }

    // ===== t6mp 0083e850: GScr_GetArrayKeys =====
    // Retail runs the array check twice (the second is unreachable when the first fails: Scr_ParamError longjmps).
    static void GScr_GetArrayKeys(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        CheckArrayParam(inst, 0);
        Scr_AddArrayKeys(inst, Scr_GetObject(inst, 0));
    }

    // ===== t6mp 0083e8d0: GScr_GetFirstArrayKey =====
    static void GScr_GetFirstArrayKey(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        Scr_AddFirstArrayKey(inst, Scr_GetObject(inst, 0));
    }

    // ===== t6mp 0083e920: GScr_GetNextArrayKey =====  (array, key).
    static void GScr_GetNextArrayKey(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        Scr_AddNextArrayKey(inst, arrayId, GetParamValue(inst, 1));
    }

    // ===== t6mp 0083e980: GScr_GetLastArrayKey =====
    static void GScr_GetLastArrayKey(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        Scr_AddLastArrayKey(inst, Scr_GetObject(inst, 0));
    }

    // ===== t6mp 0083e9d0: GScr_GetPrevArrayKey =====  (array, key).
    static void GScr_GetPrevArrayKey(GscInstance inst)
    {
        CheckArrayParam(inst, 0);
        uint arrayId = Scr_GetObject(inst, 0);
        Scr_AddPrevArrayKey(inst, arrayId, GetParamValue(inst, 1));
    }
}
