using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable: arrays. An array is an object typed VAR_ARRAY whose f.next counts its children; a key is an array
// index (name 0x800000 + i), a string, or an object (name 0x10000 + id), and a string / object key holds a reference.
// New keys go to the head of the sibling list (GetNewVariableIndexInternal2), so insertion order runs from lastChild
// back through prevSibling (getfirstarraykey / getnextarraykey); getarraykeys (Scr_AddArrayKeys) walks firstChild
// forward. Arrays are values: a write through a shared array (refCount != 0) copies it first (Scr_EvalArrayRef,
// ClearArray).
// ============================================================================

internal static partial class GscVariable
{
    // ===== t6mp ?: Scr_GetArrayIndexValue (server 007733b0; inlined in t6mp) =====
    public static VariableValue Scr_GetArrayIndexValue(GscInstance inst, uint name) => NameValue(name);

    // ===== t6mp 008f3450: Scr_GetArrayValue (server 007790c0) =====
    // (eax = inst, ecx = id): the key of a child as a value.
    public static VariableValue Scr_GetArrayValue(GscInstance inst, uint id) =>
        NameValue(inst.gScrVarGlob.childVariableValue[id].name);

    // ===== t6mp 00666b70: Scr_EvalVariable (server 0076cc70) =====
    // A child's value with a new reference.
    public static VariableValue Scr_EvalVariable(GscInstance inst, uint id)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
        AddRefToValue(inst, child.type, child.u);
        return new VariableValue(child.type, child.u);
    }

    // ===== t6mp 008f32c0: Scr_FindArrayIndex (server 00778620) =====
    // (eax = index, ecx = inst; parentId). The child of the key; the key's own reference is released. An int out of
    // range -> "array index %d out of range", another type -> "%s is not an array index" (Scr_Error, then the parent
    // gains a reference and 0 is returned). An animation key looks up its name (lane C).
    public static uint Scr_FindArrayIndex(GscInstance inst, uint parentId, VariableValue index)
    {
        switch (index.type)
        {
            case VAR_INTEGER:
            {
                int i = index.intValue;
                if ((uint)(i + 0x7e8000) <= 0xfe7fff)
                    return FindVariable(inst, parentId, ((uint)i + 0xff800000) & 0xffffff);
                Scr_Error(inst, va("array index %d out of range", i), false);
                break;
            }
            case VAR_STRING:
            {
                uint id = FindVariable(inst, parentId, index.u);
                inst.sl.SL_RemoveRefToString(index.u);
                return id;
            }
            case VAR_ANIMATION:
            {
                byte[] name = XAnimGetAnimName(inst, index.u);
                uint stringValue = inst.sl.SL_GetStringOfSize(name, 0, (uint)GscStringList.CLen(name) + 1, 0xf);
                uint id = FindVariable(inst, parentId, stringValue);
                inst.sl.SL_RemoveRefToString(stringValue);
                return id;
            }
            default:
                Scr_Error(inst, va("%s is not an array index", var_typename[index.type]), false);
                break;
        }
        ++inst.gScrVarGlob.objectVariableValue[parentId].u_f_prev;
        return 0;
    }

    // ===== t6mp 008f33d0: Scr_FindArrayIndex2 (server 00778830) =====
    // (ecx = index, edx = parentId, esi = inst). As Scr_FindArrayIndex without releasing the key; errors through
    // Scr_ParamError(1, ...) (error_index 2).
    public static uint Scr_FindArrayIndex2(GscInstance inst, uint parentId, VariableValue index)
    {
        if (index.type == VAR_INTEGER)
        {
            int i = index.intValue;
            if ((uint)(i + 0x7e8000) <= 0xfe7fff)
                return FindVariable(inst, parentId, ((uint)i + 0xff800000) & 0xffffff);
            Scr_ParamError(inst, 1, va("array index %d out of range", i));
            return 0;
        }
        if (index.type == VAR_STRING)
            return FindVariable(inst, parentId, index.u);
        Scr_ParamError(inst, 1, va("%s is not an array index", var_typename[index.type]));
        return 0;
    }

    // ===== t6mp 00704eb0: Scr_EvalArray (server 007788f0) =====
    // value[index] into *index: an array's element (with a reference; the array's reference released), a string's
    // character as a one-character string (the string released), a vector's component. Errors (Scr_Error): "%s is not
    // an array" / "%s is not an array, string, or vector" (error_index 1), "%s is not a string index", "string index
    // %d out of range", "%s is not a vector index", "vector index %d out of range".
    public static void Scr_EvalArray(GscInstance inst, ref VariableValue value, ref VariableValue index)
    {
        switch (value.type)
        {
            case VAR_POINTER:
            {
                uint id = value.u;
                uint type = inst.gScrVarGlob.objectVariableValue[id].w & VAR_MASK;
                if (type == VAR_ARRAY)
                {
                    uint child = Scr_FindArrayIndex(inst, id, index);
                    index = Scr_EvalVariable(inst, child);
                    RemoveRefToObject(inst, value.u);
                    return;
                }
                inst.gScrVarPub.error_index = 1;
                Scr_Error(inst, va("%s is not an array", var_typename[type]), false);
                return;
            }
            case VAR_STRING:
            {
                if (index.type != VAR_INTEGER)
                {
                    Scr_Error(inst, va("%s is not a string index", var_typename[index.type]), false);
                    return;
                }
                int i = index.intValue;
                if (i >= 0)
                {
                    ReadOnlySpan<byte> s = inst.sl.SL_ConvertToString(value.u);
                    if (i < s.Length)
                    {
                        index.type = VAR_STRING;
                        Span<byte> c = [s[i], 0];
                        index.u = inst.sl.SL_GetStringOfSize(c, 0, 2, 0xf);
                        inst.sl.SL_RemoveRefToString(value.u);
                        return;
                    }
                }
                Scr_Error(inst, va("string index %d out of range", i), false);
                return;
            }
            case VAR_VECTOR:
            {
                if (index.type != VAR_INTEGER)
                {
                    Scr_Error(inst, va("%s is not a vector index", var_typename[index.type]), false);
                    return;
                }
                uint i = index.u;
                if (i >= 3)
                {
                    Scr_Error(inst, va("vector index %d out of range", (int)i), false);
                    return;
                }
                index.type = VAR_FLOAT;
                // fld / fstp: the component's float32 bits through the x87 stack.
                index.floatValue = VectorComponent(inst, value.u, (int)i);
                RemoveRefToVector(inst, value.u);
                return;
            }
            default:
                inst.gScrVarPub.error_index = 1;
                Scr_Error(inst, va("%s is not an array, string, or vector", var_typename[value.type]), false);
                return;
        }
    }

    // ===== t6mp 006d2b00: Scr_EvalArrayRef (server 00778b40) =====
    // The array a keyed write goes into: id 0 = the native field Scr_GetVariableFieldIndex left (a field holding an
    // array whose refCount is 0 is read-only: "read-only array cannot be changed", error_index 1); else the child: an
    // undefined child becomes a new array, a shared array (refCount != 0) is copied first. Errors (error_index 1):
    // "string characters cannot be individually changed", "vector components cannot be individually changed",
    // "%s is not an array".
    public static uint Scr_EvalArrayRef(GscInstance inst, uint id)
    {
        int type;
        uint u;
        bool hasChild;
        uint childIndex = 0;
        if (id == 0)
        {
            uint entId = inst.gScrVarPub.entId;
            uint entFieldName = inst.gScrVarPub.entFieldName;
            ref ObjectVariableValue entValue = ref inst.gScrVarGlob.objectVariableValue[entId];
            uint classnum = entValue.w >> 8;
            uint index = FindVariable(inst, inst.gScrClassMap[classnum].id, (entFieldName + 0xff800000) & 0xffffff);
            VariableValue field = default;
            if (index != 0)
            {
                uint next = inst.gScrVarGlob.objectVariableValue[entId].u_f_next;
                field = GetEntityFieldValue(inst, classnum, next & 0x3fff, next >> 14,
                    (int)inst.gScrVarGlob.childVariableValue[index].u);
            }
            if (index != 0 && field.type != VAR_UNDEFINED)
            {
                if (field.type == VAR_POINTER && inst.gScrVarGlob.objectVariableValue[field.u].u_f_prev == 0)
                {
                    RemoveRefToValue(inst, ref field);
                    inst.gScrVarPub.error_index = 1;
                    Scr_Error(inst, "read-only array cannot be changed", false);
                    return 0;
                }
                RemoveRefToValue(inst, field.type, field.u);
                hasChild = false;
                type = field.type;
                u = field.u;
            }
            else
            {
                childIndex = GetNewVariableIndexInternal2(inst, entId, entFieldName, Bucket(entId, entFieldName),
                    Match(entId, entFieldName));
                return NewArrayInChild(inst, childIndex);
            }
        }
        else
        {
            childIndex = id;
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
            if (child.type == VAR_UNDEFINED)
                return NewArrayInChild(inst, childIndex);
            hasChild = true;
            type = child.type;
            u = child.u;
        }
        if (type != VAR_POINTER)
        {
            inst.gScrVarPub.error_index = 1;
            if (type == VAR_STRING)
            {
                Scr_Error(inst, "string characters cannot be individually changed", false);
                return 0;
            }
            if (type == VAR_VECTOR)
            {
                Scr_Error(inst, "vector components cannot be individually changed", false);
                return 0;
            }
            Scr_Error(inst, va("%s is not an array", var_typename[type]), false);
            return 0;
        }
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[u];
        uint objType = value.w & VAR_MASK;
        if (objType != VAR_ARRAY)
        {
            inst.gScrVarPub.error_index = 1;
            Scr_Error(inst, va("%s is not an array", var_typename[objType]), false);
            return 0;
        }
        if (hasChild && value.u_f_prev != 0)
        {
            uint shared = u;
            RemoveRefToObject(inst, shared);
            u = Scr_AllocArray(inst);
            CopyArray(inst, shared, u);
            inst.gScrVarGlob.childVariableValue[childIndex].u = u;
        }
        return u;
    }

    // Scr_EvalArrayRef's tail (t6mp 006d2c6f..): the child typed pointer, holding a new array.
    static uint NewArrayInChild(GscInstance inst, uint childIndex)
    {
        inst.gScrVarGlob.childVariableValue[childIndex].type = VAR_POINTER;
        uint id = AllocVariable(inst);
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
        value.w = VAR_ARRAY;
        value.u_f_prev = 0;
        value.u_f_next = 0;
        inst.gScrVarGlob.childVariableValue[childIndex].u = id;
        return id;
    }

    // ===== t6mp 006fd320: ClearArray (server 00778de0) =====
    // array[index] = undefined: the element is removed (a shared array is copied first). id 0 = a native entity field
    // (as Scr_EvalArrayRef; t6mp then copies a shared array and stores the copy through a null child pointer, which
    // the port traps). Errors: "%s is not an array" (error_index 1), "array index %d out of range", "%s is not an array
    // index", "read-only array cannot be changed" (error_index 1).
    public static void ClearArray(GscInstance inst, uint id, VariableValue index)
    {
        int type;
        uint arrayId;
        bool hasChild;
        if (id == 0)
        {
            uint entId = inst.gScrVarPub.entId;
            ref ObjectVariableValue entValue = ref inst.gScrVarGlob.objectVariableValue[entId];
            uint classnum = entValue.w >> 8;
            uint fieldIndex = FindVariable(inst, inst.gScrClassMap[classnum].id,
                (inst.gScrVarPub.entFieldName + 0xff800000) & 0xffffff);
            VariableValue field = new(VAR_UNDEFINED, 0);
            if (fieldIndex != 0)
            {
                uint next = inst.gScrVarGlob.objectVariableValue[entId].u_f_next;
                field = GetEntityFieldValue(inst, classnum, next & 0x3fff, next >> 14,
                    (int)inst.gScrVarGlob.childVariableValue[fieldIndex].u);
                if (field.type != VAR_UNDEFINED)
                {
                    if (field.type == VAR_POINTER && inst.gScrVarGlob.objectVariableValue[field.u].u_f_prev == 0)
                    {
                        RemoveRefToValue(inst, ref field);
                        inst.gScrVarPub.error_index = 1;
                        Scr_Error(inst, "read-only array cannot be changed", false);
                        return;
                    }
                    RemoveRefToValue(inst, field.type, field.u);
                }
            }
            hasChild = false;
            type = field.type;
            arrayId = field.u;
        }
        else
        {
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
            hasChild = true;
            type = child.type;
            arrayId = child.u;
        }
        if (type != VAR_POINTER)
        {
            inst.gScrVarPub.error_index = 1;
            Scr_Error(inst, va("%s is not an array", var_typename[type]), false);
            return;
        }
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[arrayId];
        uint objType = value.w & VAR_MASK;
        if (objType != VAR_ARRAY)
        {
            inst.gScrVarPub.error_index = 1;
            Scr_Error(inst, va("%s is not an array", var_typename[objType]), false);
            return;
        }
        if (value.u_f_prev != 0)
        {
            uint shared = arrayId;
            RemoveRefToObject(inst, shared);
            arrayId = AllocVariable(inst);
            ref ObjectVariableValue copy = ref inst.gScrVarGlob.objectVariableValue[arrayId];
            copy.w = VAR_ARRAY;
            copy.u_f_prev = 0;
            copy.u_f_next = 0;
            CopyArray(inst, shared, arrayId);
            if (!hasChild)
                throw new GscTrapException(0x006fd4df,
                    "ClearArray: retail stores the copied field array through a null child pointer");
            inst.gScrVarGlob.childVariableValue[id].u = arrayId;
        }
        if (index.type == VAR_INTEGER)
        {
            int i = index.intValue;
            if ((uint)(i + 0x7e8000) > 0xfe7fff)
            {
                Scr_Error(inst, va("array index %d out of range", i), false);
                return;
            }
            uint element = FindVariable(inst, arrayId, ((uint)i + 0xff800000) & 0xffffff);
            if (element != 0)
                RemoveVariableValue(inst, arrayId, element);
            return;
        }
        if (index.type == VAR_STRING)
        {
            inst.sl.SL_RemoveRefToString(index.u);
            SafeRemoveVariable(inst, arrayId, index.u);
            return;
        }
        Scr_Error(inst, va("%s is not an array index", var_typename[index.type]), false);
    }

    // ===== t6mp 00579080: CopyArray (server 007768a0) =====
    // (inst, parentId, newParentId). Every child appended (t6mp: the append form 008f2e30) with a new reference; a nested
    // array is copied too (a new array per level).
    public static void CopyArray(GscInstance inst, uint parentId, uint newParentId)
    {
        uint index = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        while (index != 0)
        {
            ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
            uint name = values[index].name;
            byte type = values[index].type;
            uint newIndex = GetNewVariableIndexReverseInternal2(inst, newParentId, name, Bucket(newParentId, name),
                Match(newParentId, name));
            values = inst.gScrVarGlob.childVariableValue;
            values[newIndex].type = type;
            uint u = values[index].u;
            if (type == VAR_POINTER)
            {
                if ((inst.gScrVarGlob.objectVariableValue[u].w & VAR_MASK) == VAR_ARRAY)
                {
                    uint array = AllocVariable(inst);
                    ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[array];
                    value.w = VAR_ARRAY;
                    value.u_f_prev = 0;
                    value.u_f_next = 0;
                    inst.gScrVarGlob.childVariableValue[newIndex].u = array;
                    CopyArray(inst, inst.gScrVarGlob.childVariableValue[index].u, array);
                }
                else
                {
                    values[newIndex].u = u;
                    ++inst.gScrVarGlob.objectVariableValue[u].u_f_prev;
                }
            }
            else
            {
                values[newIndex].u = u;
                values[newIndex].u_f_next = values[index].u_f_next;
                switch (type)
                {
                    case VAR_STRING:
                    case VAR_ISTRING:
                        inst.sl.SL_AddRefToString(u);
                        break;
                    case VAR_VECTOR:
                        AddRefToVector(inst, u);
                        break;
                }
            }
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
        }
    }

    // ===== t6mp 006cc3c0: Scr_AddArrayKeys (server 00779120) =====
    // getarraykeys: a new array on the VM stack with every key (first child to last): a string key as its string, an
    // index as its int, an object key as undefined.
    public static void Scr_AddArrayKeys(GscInstance inst, uint parentId)
    {
        Scr_MakeArray(inst);
        uint index = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        while (index != 0)
        {
            VariableValue key = NameValue(inst.gScrVarGlob.childVariableValue[index].name);
            if (key.type == VAR_STRING)
                Scr_AddConstString(inst, key.u);
            else if (key.type == VAR_INTEGER)
                Scr_AddInt(inst, key.intValue);
            Scr_AddArray(inst);
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
        }
    }

    // ===== t6mp 006280d0: Scr_NextArrayKey (server 007791f0) =====
    // getnextarraykey: the key after value (its prevSibling), undefined at the end ("not an array key": Scr_ParamError).
    // t6mp writes only the result's type 0 first; the port's u is 0.
    public static VariableValue Scr_NextArrayKey(GscInstance inst, uint parentId, VariableValue value)
    {
        VariableValue result = new(VAR_UNDEFINED, 0);
        uint id = Scr_FindArrayIndex2(inst, parentId, value);
        if (id == 0)
            Scr_ParamError(inst, 1, "not an array key");
        uint prev = inst.gScrVarGlob.childVariableValue[id].prevSibling;
        if (prev != 0)
            result = Scr_GetArrayValue(inst, prev);
        return result;
    }

    // ===== t6mp 00417cf0: Scr_AddFirstArrayKey =====
    // getfirstarraykey: the key of the first element in insertion order (the list's lastChild); nothing pushed when the
    // array is empty (the builtin then returns undefined).
    public static void Scr_AddFirstArrayKey(GscInstance inst, uint parentId)
    {
        uint id = inst.gScrVarGlob.objectVariableChildren[parentId].lastChild;
        if (id != 0)
            Scr_AddValue(inst, Scr_GetArrayValue(inst, id));
    }

    // ===== t6mp 00510df0: Scr_AddLastArrayKey =====
    // getlastarraykey: the key of the newest element (the list's firstChild); nothing pushed when the array is empty.
    public static void Scr_AddLastArrayKey(GscInstance inst, uint parentId)
    {
        uint id = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        if (id != 0)
            Scr_AddValue(inst, Scr_GetArrayValue(inst, id));
    }

    // ===== t6mp 0041a2f0: Scr_AddNextArrayKey (server 00779270) =====
    public static void Scr_AddNextArrayKey(GscInstance inst, uint parentId, VariableValue value)
    {
        uint id = Scr_FindArrayIndex2(inst, parentId, value);
        if (id == 0)
            Scr_ParamError(inst, 1, "not an array key");
        uint prev = inst.gScrVarGlob.childVariableValue[id].prevSibling;
        if (prev != 0)
            Scr_AddValue(inst, Scr_GetArrayValue(inst, prev));
    }

    // ===== t6mp 00526ea0: Scr_AddPrevArrayKey (server 00779300) =====
    public static void Scr_AddPrevArrayKey(GscInstance inst, uint parentId, VariableValue value)
    {
        uint id = Scr_FindArrayIndex2(inst, parentId, value);
        if (id == 0)
            Scr_ParamError(inst, 1, "not an array key");
        uint next = inst.gScrVarGlob.childVariableValue[id].nextSibling;
        if (next != 0)
            Scr_AddValue(inst, Scr_GetArrayValue(inst, next));
    }

    // ===== t6mp 0062be90: ArrayInsertVariable (server 00779fa0) =====
    // (inst, arrayId, index, value): the value gains a reference. index >= size: a new element keyed size. Else a new
    // element keyed size (typed undefined), every element from it to index shifted one key up (towards the head: each
    // takes its nextSibling's value, that one typed undefined), and value stored at index (the old value released).
    public static void ArrayInsertVariable(GscInstance inst, uint arrayId, uint index, VariableValue value)
    {
        AddRefToValue(inst, value.type, value.u);
        uint size = inst.gScrVarGlob.objectVariableValue[arrayId].u_f_next;
        uint name = (size + 0xff800000) & 0xffffff;
        if (index >= size)
        {
            uint appended = GetNewVariableIndexInternal2(inst, arrayId, name, Bucket(arrayId, name), Match(arrayId, name));
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[appended];
            child.u = value.u;
            child.type = (byte)value.type;
            return;
        }
        uint id = GetNewVariableIndexInternal2(inst, arrayId, name, Bucket(arrayId, name), Match(arrayId, name));
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        values[id].u = value.u;
        values[id].type = VAR_UNDEFINED;
        uint target = Scr_FindArrayIndex(inst, arrayId, new VariableValue(VAR_INTEGER, index));
        values = inst.gScrVarGlob.childVariableValue;
        while (id != target)
        {
            uint next = values[id].nextSibling;
            values[id].type = values[next].type;
            values[id].u = values[next].u;
            values[id].u_f_next = values[next].u_f_next;
            values[next].type = VAR_UNDEFINED;
            id = next;
        }
        RemoveRefToValue(inst, values[id].type, values[id].u);
        values[id].u = value.u;
        values[id].type = (byte)value.type;
    }

    // ===== t6mp 005b7c10: ArrayRemoveVariable (server 0077a170) =====
    // (inst, arrayId, value, preserve_keys): every element equal to value (same type and bits, or undefined) removed,
    // last child first; then the keys renumbered unless preserve_keys.
    public static void ArrayRemoveVariable(GscInstance inst, uint arrayId, VariableValue value, bool preserve_keys)
    {
        uint index = inst.gScrVarGlob.objectVariableChildren[arrayId].lastChild;
        while (index != 0)
        {
            ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
            uint prev = values[index].prevSibling;
            byte type = values[index].type;
            if (type == value.type && (values[index].u == value.u || type == VAR_UNDEFINED))
                RemoveVariableValue(inst, arrayId, FindVariable(inst, arrayId, values[index].name));
            index = prev;
        }
        if (!preserve_keys)
            ArrayRegenerateKeys(inst, arrayId);
    }

    // ===== t6mp 00467d00: ArrayRemoveIndex =====
    // (inst, arrayId, index, preserve_keys): the element keyed by the integer index removed (FindVariable then
    // RemoveVariableValue, unchecked: retail passes a missing key's 0 straight on), then the keys renumbered unless
    // preserve_keys.
    public static void ArrayRemoveIndex(GscInstance inst, uint arrayId, uint index, bool preserve_keys)
    {
        uint name = (index + 0xff800000) & 0xffffff;
        RemoveVariableValue(inst, arrayId, FindVariable(inst, arrayId, name));
        if (!preserve_keys)
            ArrayRegenerateKeys(inst, arrayId);
    }

    // ===== t6mp 00464530: ArrayRegenerateKeys (server 0077a290) =====
    // Every key (last child first) leaves its bucket and releases its reference; then the keys become 0, 1, ... from the
    // last child back (insertion order), each linked at its new bucket's head.
    public static void ArrayRegenerateKeys(GscInstance inst, uint arrayId)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint[] buckets = inst.gScrVarGlob.childVariableBucket;
        uint index = inst.gScrVarGlob.objectVariableChildren[arrayId].lastChild;
        while (index != 0)
        {
            uint prev = values[index].prevSibling;
            FreeChildValueUnlinkBucket(inst, index);
            VariableValue key = NameValue(values[index].name);
            RemoveRefToValue(inst, key.type, key.u);
            index = prev;
        }
        index = inst.gScrVarGlob.objectVariableChildren[arrayId].lastChild;
        uint name = 0xff800000;
        while (index != 0)
        {
            uint prev = values[index].prevSibling;
            name &= 0xffffff;
            values[index].k_match = (values[index].k_match & 0xffff0000) | (name >> 8);
            values[index].name_lo = (byte)name;
            uint bucket = (values[index].k_keys_parentId * 0x65 + (name >> 8 << 8) + (name & 0xff)) & CHILD_BUCKET_MASK;
            values[index].next = buckets[bucket];
            buckets[bucket] = index;
            ++name;
            index = prev;
        }
    }

    // ===== t6mp 00661d40: ArrayCombine (server 0077a410) =====
    // (inst, a1, a2, allowDuplicates, preserveKeys) -> a new array on the VM stack. Both arrays gain a reference for the
    // duration. preserveKeys holds only when both arrays' last keys are strings; then retail's duplicate-key check runs,
    // comparing each key of a2 (last to first) against one element of a1 — a1's last child first, then the element the
    // previous comparison stopped on (0 when it found none) — once per element of a1: "Duplicate key found when merging
    // arrays". Then every element of a1 and of a2 (last to first; a2's elements equal to one of a1 skipped unless
    // allowDuplicates) is pushed with its string key (preserveKeys) or appended.
    public static void ArrayCombine(GscInstance inst, uint a1, uint a2, bool allowDuplicates, bool preserveKeys)
    {
        ObjectVariableValue[] objects = inst.gScrVarGlob.objectVariableValue;
        ObjectVariableChildren[] children = inst.gScrVarGlob.objectVariableChildren;
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        ++objects[a1].u_f_prev;
        ++objects[a2].u_f_prev;
        if (preserveKeys)
        {
            uint last1 = objects[a1].u_f_next != 0 ? children[a1].lastChild : 0;
            uint last2 = objects[a2].u_f_next != 0 ? children[a2].lastChild : 0;
            if (last1 != 0 && NameValue(values[last1].name).type != VAR_STRING)
                preserveKeys = false;
            if (last2 != 0 && NameValue(values[last2].name).type != VAR_STRING)
                preserveKeys = false;
            else if (preserveKeys)
            {
                uint compared = last1;
                for (uint key2 = children[a2].lastChild; key2 != 0; key2 = values[key2].prevSibling)
                {
                    uint probe = compared;
                    compared = children[a1].lastChild;
                    while (compared != 0)
                    {
                        if (values[probe].type == values[key2].type &&
                            (values[probe].u == values[key2].u || values[probe].type == VAR_UNDEFINED))
                        {
                            Scr_Error(inst, "Duplicate key found when merging arrays", false);
                            break;
                        }
                        compared = values[compared].prevSibling;
                    }
                }
            }
        }
        Scr_MakeArray(inst);
        if (objects[a1].u_f_next != 0)
        {
            for (uint index = children[a1].lastChild; index != 0; index = values[index].prevSibling)
                ArrayCombinePush(inst, index, preserveKeys);
        }
        if (objects[a2].u_f_next != 0)
        {
            for (uint index = children[a2].lastChild; index != 0; index = values[index].prevSibling)
            {
                if (!allowDuplicates && objects[a1].u_f_next != 0)
                {
                    bool duplicate = false;
                    for (uint other = children[a1].lastChild; other != 0; other = values[other].prevSibling)
                    {
                        if (values[other].type == values[index].type &&
                            (values[other].u == values[index].u || values[other].type == VAR_UNDEFINED))
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate)
                        continue;
                }
                ArrayCombinePush(inst, index, preserveKeys);
            }
        }
        RemoveRefToObject(inst, a1);
        RemoveRefToObject(inst, a2);
    }

    // ArrayCombine's push (t6mp 00661f80..): Scr_AddValue of the element, then Scr_AddArrayStringIndexed with its key or
    // Scr_AddArray.
    static void ArrayCombinePush(GscInstance inst, uint index, bool preserveKeys)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
        Scr_AddValue(inst, new VariableValue(child.type, child.u));
        if (preserveKeys)
            Scr_AddArrayStringIndexed(inst, inst.gScrVarGlob.childVariableValue[index].name);
        else
            Scr_AddArray(inst);
    }

    // ===== t6mp 005265a0: IsInArray (server 0077a8f0) =====
    public static bool IsInArray(GscInstance inst, uint arrayId, VariableValue value)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        for (uint index = inst.gScrVarGlob.objectVariableChildren[arrayId].lastChild; index != 0; index = values[index].prevSibling)
        {
            if (values[index].type == value.type && (values[index].u == value.u || values[index].type == VAR_UNDEFINED))
                return true;
        }
        return false;
    }

    // ===== t6mp 008f3960: Scr_MakeValuePrimitive (server 00779d10) =====
    // An array keeps only primitive values: codepos .. animation (types 8 .. 12) removed, nested arrays made primitive
    // (removed when they are not arrays). Returns 0 for a non-array.
    public static int Scr_MakeValuePrimitive(GscInstance inst, uint parentId)
    {
        if ((inst.gScrVarGlob.objectVariableValue[parentId].w & VAR_MASK) != VAR_ARRAY)
            return 0;
        restart:
        uint index = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        while (index != 0)
        {
            ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
            uint name = values[index].name;
            byte type = values[index].type;
            if (type == VAR_POINTER)
            {
                if (Scr_MakeValuePrimitive(inst, values[index].u) == 0)
                {
                    RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, name));
                    goto restart;
                }
            }
            else if (type > VAR_INTEGER && type <= VAR_ANIMATION)
            {
                RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, name));
                goto restart;
            }
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
        }
        return 1;
    }

    // ---- hooks ----

    static void Scr_AddValue(GscInstance inst, VariableValue value) =>
        (inst.Scr_AddValueHook ?? throw new GscTrapException(0x004783b0, "Scr_AddValue: the VM is not registered"))(inst, value);

    static void Scr_AddInt(GscInstance inst, int value) =>
        (inst.Scr_AddIntHook ?? throw new GscTrapException(0x00523b50, "Scr_AddInt: the VM is not registered"))(inst, value);

    static void Scr_AddConstString(GscInstance inst, uint value) =>
        (inst.Scr_AddConstStringHook ?? throw new GscTrapException(0x0066b740,
            "Scr_AddConstString: the VM is not registered"))(inst, value);

    static void Scr_MakeArray(GscInstance inst) =>
        (inst.Scr_MakeArrayHook ?? throw new GscTrapException(0x0049e5e0, "Scr_MakeArray: the VM is not registered"))(inst);

    static void Scr_AddArray(GscInstance inst) =>
        (inst.Scr_AddArrayHook ?? throw new GscTrapException(0x00502320, "Scr_AddArray: the VM is not registered"))(inst);

    static void Scr_AddArrayStringIndexed(GscInstance inst, uint stringValue) =>
        (inst.Scr_AddArrayStringIndexedHook ?? throw new GscTrapException(0x006b3090,
            "Scr_AddArrayStringIndexed: the VM is not registered"))(inst, stringValue);

    static byte[] XAnimGetAnimName(GscInstance inst, uint anim) =>
        (inst.XAnimGetAnimNameHook ?? throw new GscTrapException(0x00501b50,
            "XAnimGetAnimName: the animtrees are not registered"))(inst, anim);
}
