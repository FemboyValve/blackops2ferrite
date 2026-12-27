using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable: entities and fields. An entity is an object typed VAR_ENTITY (w = classnum << 8 | 0x14, f.next =
// clientNum << 14 | entnum) held by its class's entity array (gScrClassMap[classnum].entArrayId, key entnum, + 0x700 per
// local client on the client instance); its native fields are the children of the class's field object
// (gScrClassMap[classnum].id, key the canonical field name as an array index, value the field offset), read and written
// through GetEntityFieldValue / SetEntityFieldValue (the game's field tables, the GscInstance hooks). Script-defined
// fields are ordinary children of the entity.
// ============================================================================

internal static partial class GscVariable
{
    // ===== t6mp ?: Scr_InitClassMap (server 00775760) =====
    public static void Scr_InitClassMap(GscInstance inst)
    {
        for (int classnum = 0; classnum < CLASS_NUM_COUNT; ++classnum)
        {
            inst.gScrClassMap[classnum].entArrayId = 0;
            inst.gScrClassMap[classnum].id = 0;
        }
    }

    // ===== t6mp 00629da0: Scr_GetEntityId (server 00778570) =====
    // (inst, entnum, classnum, clientNum). The entity object of (classnum, entnum): the entity array's child (entnum,
    // + clientNum * 0x700 on the client instance), made on first use: w = classnum << 8 | 0x14, f.next = clientNum << 14
    // | entnum (the entnum without the client offset), refCount 0.
    public static uint Scr_GetEntityId(GscInstance inst, int entnum, uint classnum, int clientNum)
    {
        int key = entnum;
        if (clientNum != 0 && inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT)
            key = entnum + clientNum * 0x700;
        uint index = GetArrayVariableIndex(inst, inst.gScrClassMap[classnum].entArrayId, (uint)key);
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
        if (child.type != VAR_UNDEFINED)
            return child.u;
        uint id = AllocVariable(inst);
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
        value.w = classnum << 8 | VAR_ENTITY;
        value.u_f_next = (ushort)((clientNum << 14) | (ushort)entnum);
        value.u_f_prev = 0;
        child.type = VAR_POINTER;
        child.u = id;
        return id;
    }

    // ===== t6mp 004c7e80: FindEntityId (server 00778510) =====
    // The entity object of (classnum, entnum), 0 when script never referenced it.
    public static uint FindEntityId(GscInstance inst, int entnum, uint classnum, int clientNum)
    {
        if (clientNum != 0 && inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT)
            entnum += clientNum * 0x700;
        uint index = FindVariable(inst, inst.gScrClassMap[classnum].entArrayId, ((uint)entnum + 0xff800000) & 0xffffff);
        if (index == 0)
            return 0;
        return inst.gScrVarGlob.childVariableValue[index].u;
    }

    // ===== t6mp 004a0c00: Scr_FreeEntityNum (server 007782d0) =====
    // The game freed an entity: its object (if script holds one) becomes a dead entity with a reference, is queued on
    // freeEntList (through f.next) and leaves the entity array. Only once the variables are inited (bInited).
    public static void Scr_FreeEntityNum(GscInstance inst, int entnum, uint classnum)
    {
        if (!inst.gScrVarPub.bInited)
            return;
        uint parentId = inst.gScrClassMap[classnum].entArrayId;
        if (parentId == 0)
            return;
        uint name = ((uint)entnum + 0xff800000) & 0xffffff;
        uint index = FindVariable(inst, parentId, name);
        if (index == 0)
            return;
        uint id = inst.gScrVarGlob.childVariableValue[index].u;
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
        value.w = (value.w & 0xffffff93) | 0x13;
        ++value.u_f_prev;
        value.u_f_next = (ushort)inst.gScrVarPub.freeEntList;
        inst.gScrVarPub.freeEntList = id;
        RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, name));
    }

    // ===== t6mp 004014e0: Scr_FreeEntityList (server 00778390) =====
    // Every queued dead entity: off the list (f.next 0), its notify list cancelled, its children cleared, the queue's
    // reference released.
    public static void Scr_FreeEntityList(GscInstance inst)
    {
        while (inst.gScrVarPub.freeEntList != 0)
        {
            uint id = inst.gScrVarPub.freeEntList;
            ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
            inst.gScrVarPub.freeEntList = value.u_f_next;
            value.u_f_next = 0;
            Scr_CancelNotifyList(inst, id);
            if ((inst.gScrVarGlob.objectVariableValue[id].w >> 7 & 1) != 0)
                ClearObjectInternal(inst, id);
            RemoveRefToObject(inst, id);
        }
    }

    // ===== t6mp 00690510: Scr_FreeObjects (server 00778410) =====
    // Every struct and dead entity (ids 1 .. 0x7fff): its notify list cancelled, its children cleared under a temporary
    // reference, freed if that was the last. t6mp first calls 0099b580 (an engine-side check outside the script VM in
    // the protected code region: a machine-identity query, no script state); not ported.
    public static void Scr_FreeObjects(GscInstance inst)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        for (uint id = 1; id < VARIABLELIST_PARENT_SIZE; ++id)
        {
            uint type = values[id].w & VAR_MASK;
            if (type != VAR_OBJECT && type != VAR_DEAD_ENTITY)
                continue;
            Scr_CancelNotifyList(inst, id);
            ++values[id].u_f_prev;
            ClearObjectInternal(inst, id);
            ushort refCount = values[id].u_f_prev;
            if (refCount != 0)
            {
                values[id].u_f_prev = (ushort)(refCount - 1);
                continue;
            }
            FreeObjectVariable(inst, id);
        }
    }

    // ===== t6mp 008f34b0: CopyEntity (server 00779390) =====
    // (ecx = parentId; inst, newParentId: t6mp takes the instance, the server hard-codes 0). Every child but the one keyed
    // 0x18000 copied into newParentId (found or made), with a new reference to its value.
    public static void CopyEntity(GscInstance inst, uint parentId, uint newParentId)
    {
        uint index = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        while (index != 0)
        {
            ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
            uint name = values[index].name;
            if (name != OBJECT_NAME_END)
            {
                uint bucket = Bucket(newParentId, name);
                uint match = Match(newParentId, name);
                uint newIndex = FindVariableIndexInternal2(inst, bucket, match);
                if (newIndex == 0)
                    newIndex = GetNewVariableIndexInternal2(inst, newParentId, name, bucket, match);
                values = inst.gScrVarGlob.childVariableValue;
                byte type = values[index].type;
                uint u = values[index].u;
                values[newIndex].type = type;
                values[newIndex].u = u;
                AddRefToValue(inst, type, u);
            }
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
        }
    }

    // ===== t6mp ?: Scr_GetOffset (server 007784c0) =====
    // The field offset of a native field of classnum (its canonical name), -1 when the class has no such field.
    public static int Scr_GetOffset(GscInstance inst, uint classnum, uint canonicalName)
    {
        uint index = FindVariable(inst, inst.gScrClassMap[classnum].id, (canonicalName + 0xff800000) & 0xffffff);
        if (index != 0)
            return (int)inst.gScrVarGlob.childVariableValue[index].u;
        return -1;
    }

    // ===== t6mp 004a23b0: Scr_FindField (server 007797e0) =====
    // The keys-file field of this name (case-insensitive): its canonical string, *type its type byte; 0 when none.
    public static uint Scr_FindField(GscInstance inst, ReadOnlySpan<byte> name, out int type)
    {
        type = 0;
        byte[]? buffer = inst.gScrVarPub.fieldBuffer;
        if (buffer == null)
            throw new GscTrapException(0x004a23b0, "Scr_FindField: no field buffer (Scr_AddFields_FastFile has not run)");
        int s = 0;
        while (buffer[s] != 0)
        {
            int len = GscStringList.CLen(buffer.AsSpan(s)) + 1;
            if (I_stricmp(name, buffer.AsSpan(s, len - 1)) == 0)
            {
                type = (sbyte)buffer[s + len + 2];
                return (uint)(buffer[s + len] | buffer[s + len + 1] << 8);
            }
            s += len + 3;
        }
        return 0;
    }

    // I_stricmp (t6mp 005b9a00): the bytes compared with 'A'..'Z' folded to lower case, to the first NUL.
    static int I_stricmp(ReadOnlySpan<byte> s0, ReadOnlySpan<byte> s1)
    {
        for (int i = 0; ; ++i)
        {
            int c0 = i < s0.Length ? s0[i] : 0;
            int c1 = i < s1.Length ? s1[i] : 0;
            if (c0 != c1)
            {
                if (c0 >= 'A' && c0 <= 'Z')
                    c0 += 'a' - 'A';
                if (c1 >= 'A' && c1 <= 'Z')
                    c1 += 'a' - 'A';
                if (c0 != c1)
                    return c0 < c1 ? -1 : 1;
            }
            if (c0 == 0)
                return 0;
        }
    }

    // ===== t6mp 004fd050: Scr_GetVariableFieldIndex (server 007766b0) =====
    // The child of a field write: objects up to struct (type <= 0x12) find or make it; an entity finds a script field,
    // else leaves (entId, entFieldName) for SetVariableFieldValue's native path and returns 0; other types: "cannot set
    // field of %s".
    public static uint Scr_GetVariableFieldIndex(GscInstance inst, uint parentId, uint name)
    {
        uint w = inst.gScrVarGlob.objectVariableValue[parentId].w;
        uint type = w & VAR_MASK;
        if (type <= VAR_OBJECT)
            return GetVariable(inst, parentId, name);
        if (type != VAR_ENTITY)
        {
            Scr_Error(inst, va("cannot set field of %s", var_typename[type]), false);
            return 0;
        }
        if ((w >> 7 & 1) != 0)
        {
            uint index = FindVariable(inst, parentId, name);
            if (index != 0)
                return index;
        }
        inst.gScrVarPub.entId = parentId;
        inst.gScrVarPub.entFieldName = name;
        return 0;
    }

    // ===== t6mp 0042d4f0: ClearVariableField (server 00776760) =====
    // A script field is removed; a native field of an entity is set to undefined through SetEntityFieldValue with the VM
    // slot above value (retail writes value[1].type = 0 and passes value + 1: valueAbove here).
    public static void ClearVariableField(GscInstance inst, uint parentId, uint name, ref VariableValue valueAbove)
    {
        if (FindVariable(inst, parentId, name) != 0)
        {
            RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, name));
            return;
        }
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[parentId];
        if ((value.w & VAR_MASK) != VAR_ENTITY)
            return;
        uint classnum = value.w >> 8;
        uint index = FindVariable(inst, inst.gScrClassMap[classnum].id, (name + 0xff800000) & 0xffffff);
        if (index == 0)
            return;
        valueAbove.type = VAR_UNDEFINED;
        uint next = value.u_f_next;
        SetEntityFieldValue(inst, classnum, next & 0x3fff, next >> 14,
            (int)inst.gScrVarGlob.childVariableValue[index].u, valueAbove);
    }

    // ===== t6mp 006565f0: SetVariableEntityFieldValue (server 00776a80) =====
    // A native field SetEntityFieldValue takes; otherwise a new script field of the entity holding the value (moved, no
    // new reference).
    public static void SetVariableEntityFieldValue(GscInstance inst, uint entId, uint fieldName, VariableValue value)
    {
        ref ObjectVariableValue entValue = ref inst.gScrVarGlob.objectVariableValue[entId];
        uint classnum = entValue.w >> 8;
        uint index = FindVariable(inst, inst.gScrClassMap[classnum].id, (fieldName + 0xff800000) & 0xffffff);
        if (index != 0)
        {
            uint next = inst.gScrVarGlob.objectVariableValue[entId].u_f_next;
            if (SetEntityFieldValue(inst, classnum, next & 0x3fff, next >> 14,
                    (int)inst.gScrVarGlob.childVariableValue[index].u, value))
                return;
        }
        uint newIndex = GetNewVariableIndexInternal2(inst, entId, fieldName, Bucket(entId, fieldName), Match(entId, fieldName));
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[newIndex];
        child.type = (byte)value.type;
        child.u = value.u;
    }

    // ===== t6mp 008f3210: Scr_EvalVariableEntityField (server 00776bd0) =====
    // (ecx = entId; inst, fieldName). The native field's value (GetEntityFieldValue); undefined when the class has no such
    // field (retail leaves u uninitialised there; the port returns 0).
    public static VariableValue Scr_EvalVariableEntityField(GscInstance inst, uint entId, uint fieldName)
    {
        ref ObjectVariableValue entValue = ref inst.gScrVarGlob.objectVariableValue[entId];
        uint classnum = entValue.w >> 8;
        uint index = FindVariable(inst, inst.gScrClassMap[classnum].id, (fieldName + 0xff800000) & 0xffffff);
        if (index == 0)
            return new VariableValue(VAR_UNDEFINED, 0);
        uint next = inst.gScrVarGlob.objectVariableValue[entId].u_f_next;
        return GetEntityFieldValue(inst, classnum, next & 0x3fff, next >> 14, (int)inst.gScrVarGlob.childVariableValue[index].u);
    }

    // ===== t6mp 006f2e00: Scr_EvalFieldObject (server 00777110) =====
    // The object a field access reads from, parked in tempVariable: an object below array (type &lt; 0x15). Else the value
    // is released and "%s is not a field object" (the value's type, or the object's type for an object).
    public static uint Scr_EvalFieldObject(GscInstance inst, uint tempVariable, VariableValue value)
    {
        int type = value.type;
        if (type == VAR_POINTER)
        {
            uint id = value.u;
            type = (int)(inst.gScrVarGlob.objectVariableValue[id].w & VAR_MASK);
            if (type < VAR_ARRAY)
            {
                ref ChildVariableValue temp = ref inst.gScrVarGlob.childVariableValue[tempVariable];
                RemoveRefToValue(inst, temp.type, temp.u);
                temp.u = id;
                temp.type = VAR_POINTER;
                return id;
            }
        }
        RemoveRefToValue(inst, value.type, value.u);
        Scr_Error(inst, va("%s is not a field object", var_typename[type]), false);
        return 0;
    }

    // ===== t6mp ?: Scr_AllocGameVariable (server 00779ed0) =====
    // gameId: a child of no parent holding a new array.
    public static void Scr_AllocGameVariable(GscInstance inst)
    {
        if (inst.gScrVarPub.gameId != 0)
            return;
        uint index = AllocChildVariable(inst);
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
        child.type = VAR_UNDEFINED;
        child.k_match &= 0x0000ffff;
        inst.gScrVarPub.gameId = index;
        uint array = Scr_AllocArray(inst);
        child = ref inst.gScrVarGlob.childVariableValue[index];
        RemoveRefToValue(inst, child.type, child.u);
        child.type = VAR_POINTER;
        child.u = array;
    }

    // ===== t6mp ?: Scr_FreeGameVariable (server 00779f50) =====
    public static void Scr_FreeGameVariable(GscInstance inst, int bComplete)
    {
        if (bComplete != 0)
        {
            FreeValue(inst, inst.gScrVarPub.gameId);
            inst.gScrVarPub.gameId = 0;
            return;
        }
        Scr_MakeValuePrimitive(inst, inst.gScrVarGlob.childVariableValue[inst.gScrVarPub.gameId].u);
    }

    // ---- hooks ----

    static void Scr_CancelNotifyList(GscInstance inst, uint notifyListOwnerId) =>
        (inst.Scr_CancelNotifyListHook ?? throw new GscTrapException(0x00419a10,
            "Scr_CancelNotifyList: the VM is not registered"))(inst, notifyListOwnerId);

    static VariableValue GetEntityFieldValue(GscInstance inst, uint classnum, uint entnum, uint clientNum, int offset) =>
        (inst.GetEntityFieldValueHook ?? throw new GscTrapException(0x0067a590,
            "GetEntityFieldValue: the game's entity fields are not registered"))(inst, classnum, entnum, clientNum, offset);

    static bool SetEntityFieldValue(GscInstance inst, uint classnum, uint entnum, uint clientNum, int offset, VariableValue value) =>
        (inst.SetEntityFieldValueHook ?? throw new GscTrapException(0x005a8b70,
            "SetEntityFieldValue: the game's entity fields are not registered"))(inst, classnum, entnum, clientNum, offset, value);
}
