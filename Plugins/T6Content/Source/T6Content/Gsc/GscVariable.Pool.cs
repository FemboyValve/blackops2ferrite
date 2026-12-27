using System.Buffers.Binary;
using T6.Content.Loader;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable: pool initialisation, allocation, lookup, release and reference counting (t6mp layouts: GscVariable.cs).
// A free object / child is typed VAR_FREE (0x17) and linked into the free list headed by entry 0 (u.f.next = the first
// free entry, u.f.prev = the last); allocation first scans the aligned group of 8 around the last allocation.
// ============================================================================

internal static partial class GscVariable
{
    // ===== t6mp 00515480: Scr_InitVariables (server 007758a0) =====
    // The pools (PMem_AllocNamed(size, 0x80, 1, 4, ...)): objectVariableValue 0x40000, objectVariableChildren 0x40000,
    // childVariableBucket 0x80000 (zeroed), childVariableValue 0x700000, saveIdMap / saveIdMapRev 0x10000 each; then
    // Scr_InitObjectVariables, Scr_InitChildVariables.
    public static void Scr_InitVariables(GscInstance inst)
    {
        scrVarGlob_t g = inst.gScrVarGlob;
        g.objectVariableValue = new ObjectVariableValue[VARIABLELIST_PARENT_SIZE];
        g.objectVariableChildren = new ObjectVariableChildren[VARIABLELIST_PARENT_SIZE];
        g.childVariableBucket = new uint[VARIABLELIST_CHILD_BUCKETS];
        g.childVariableValue = new ChildVariableValue[VARIABLELIST_CHILD_SIZE];
        inst.gScrVarPub.saveIdMap = new ushort[VARIABLELIST_PARENT_SIZE];
        inst.gScrVarPub.saveIdMapRev = new ushort[VARIABLELIST_PARENT_SIZE];
        Scr_InitObjectVariables(inst);
        Scr_InitChildVariables(inst);
    }

    // ===== t6mp 008f2a90: Scr_InitObjectVariables (server 007757f0) =====
    // (eax = inst). Every object free (w 0x17), linked i-1 <- i -> i+1 in 16 bits, no children; the last one's next 0,
    // entry 0's prev the last (0x7fff).
    public static void Scr_InitObjectVariables(GscInstance inst)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        ObjectVariableChildren[] children = inst.gScrVarGlob.objectVariableChildren;
        uint i = 0;
        do
        {
            values[i].w = VAR_FREE;
            values[i].u_f_next = (ushort)(i + 1);
            values[i].u_f_prev = (ushort)(i - 1);
            children[i].firstChild = 0;
            children[i].lastChild = 0;
            ++i;
        }
        while (i < VARIABLELIST_PARENT_SIZE);
        values[i - 1].u_f_next = 0;
        values[0].u_f_prev = (ushort)(i - 1);
    }

    // ===== t6mp 008f2af0: Scr_InitChildVariables (server 00775860) =====
    // (eax = inst). Every child typed free; the links are written from the loop counter's low 16 bits (movzx edx, cx:
    // f.next = (u16)(i + 1), f.prev = (u16)(i - 1)), so the free list t6mp builds runs 0 -> 1 -> ... -> 0xffff -> 0
    // and the entries 0x10000.. are typed free but never linked in; the last entry's next 0, entry 0's prev 0xffff
    // ((u16)0x3ffff), entry 0 typed 0.
    public static void Scr_InitChildVariables(GscInstance inst)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint i = 0;
        do
        {
            values[i].type = VAR_FREE;
            values[i].u_f_next = (ushort)(i + 1);
            values[i].u = (ushort)(i - 1);
            ++i;
        }
        while (i < VARIABLELIST_CHILD_SIZE);
        --i;
        values[VARIABLELIST_CHILD_SIZE - 1].u_f_next = 0;
        values[0].u = (ushort)i;
        values[0].type = 0;
    }

    // ===== t6mp 008f30e0: AllocVariable (server 00776440; MaxScriptObjectVarTerminalError 00775ab0 inlined) =====
    // The first free object of the group of 8 at lastAllocation & 0xfff8 (the group's entry 0 skipped when the group is
    // the first), else the free list's head; none: the terminal error "exceeded maximum number of parent %s script
    // variables" (t6mp 006cfd90) and entry 0. The entry is unlinked and becomes lastAllocation.
    public static uint AllocVariable(GscInstance inst)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        uint start = (uint)(inst.lastAllocation & 0xfff8);
        uint index = start;
        bool found = false;
        if (index != 0 && (values[index].w & VAR_MASK) == VAR_FREE)
            found = true;
        else
        {
            for (int k = 1; k < 8; ++k)
            {
                ++index;
                if ((values[start + k].w & VAR_MASK) == VAR_FREE)
                {
                    found = true;
                    break;
                }
            }
        }
        if (!found)
        {
            index = values[0].u_f_next;
            if (index == 0)
                Scr_TerminalError(inst, va("exceeded maximum number of parent %s script variables",
                    inst.inst != ScriptInstance.SCRIPTINSTANCE_SERVER ? "client" : "server"));
        }
        index = (ushort)index;
        inst.lastAllocation = (ushort)index;
        ushort prev = values[index].u_f_prev;
        ushort next = values[index].u_f_next;
        values[prev].u_f_next = next;
        values[next].u_f_prev = prev;
        return index;
    }

    // ===== t6mp 008f2bd0: AllocChildVariable (server 00775b70; MaxScriptChildVarTerminalError 00775b10 inlined) =====
    // As AllocVariable over the children with the u32 lastAllocations: "exceeded maximum number of child %s script
    // variables".
    public static uint AllocChildVariable(GscInstance inst)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint start = inst.lastAllocations & 0xfffffff8;
        uint index = start;
        bool found = false;
        if (index != 0 && values[index].type == VAR_FREE)
            found = true;
        else
        {
            for (uint k = 1; k < 8; ++k)
            {
                ++index;
                if (values[start + k].type == VAR_FREE)
                {
                    found = true;
                    break;
                }
            }
        }
        if (!found)
        {
            index = values[0].u_f_next;
            if (index == 0)
                Scr_TerminalError(inst, va("exceeded maximum number of child %s script variables",
                    inst.inst != ScriptInstance.SCRIPTINSTANCE_SERVER ? "client" : "server"));
        }
        inst.lastAllocations = index;
        uint prev = values[index].u;
        uint next = values[index].u_f_next;
        values[prev].u_f_next = next;
        values[next].u = prev;
        return index;
    }

    // ===== t6mp 008f2b40: FindVariableIndexInternal2 (server 00775980) =====
    // (ecx = inst, bucket, match). The child with this match in the bucket's chain; a hit past the head is moved to the
    // head.
    public static uint FindVariableIndexInternal2(GscInstance inst, uint bucket, uint match)
    {
        uint[] buckets = inst.gScrVarGlob.childVariableBucket;
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint head = buckets[bucket];
        if (head == 0)
            return 0;
        if (values[head].k_match == match)
            return head;
        uint prev = head;
        uint index = values[head].next;
        while (index != 0)
        {
            if (values[index].k_match == match)
            {
                values[prev].next = values[index].next;
                values[index].next = head;
                buckets[bucket] = index;
                return index;
            }
            prev = index;
            index = values[index].next;
        }
        return 0;
    }

    // ===== t6mp 004eb3b0: FindVariable (server 00775a00) =====
    // FindVariableIndexInternal2 inlined over bucket (parentId * 0x65 + name) & 0x1ffff, match parentId << 16 | name >> 8.
    public static uint FindVariable(GscInstance inst, uint parentId, uint name) =>
        FindVariableIndexInternal2(inst, Bucket(parentId, name), Match(parentId, name));

    // ===== t6mp 008f2cc0: GetNewVariableIndexInternal3 (server 00775c30) =====
    // (eax = bucket, ecx = inst; parentId, name, match). A new child at the bucket's head, typed 0, keyed; a child of an
    // array counts in the array's size (f.next) and holds a reference to its key (a string or an object key).
    public static uint GetNewVariableIndexInternal3(GscInstance inst, uint parentId, uint name, uint bucket, uint match)
    {
        uint index = AllocChildVariable(inst);
        uint[] buckets = inst.gScrVarGlob.childVariableBucket;
        ref ChildVariableValue value = ref inst.gScrVarGlob.childVariableValue[index];
        value.next = buckets[bucket];
        buckets[bucket] = index;
        value.k_match = match;
        value.type = VAR_UNDEFINED;
        value.name_lo = (byte)name;
        ref ObjectVariableValue parent = ref inst.gScrVarGlob.objectVariableValue[parentId];
        if ((parent.w & VAR_MASK) == VAR_ARRAY)
        {
            ++parent.u_f_next;
            VariableValue key = NameValue(name);
            switch (key.type)
            {
                case VAR_POINTER:
                    ++inst.gScrVarGlob.objectVariableValue[key.u].u_f_prev;
                    break;
                case VAR_STRING:
                case VAR_ISTRING:
                    inst.sl.SL_AddRefToString(key.u);
                    break;
            }
        }
        return index;
    }

    // ===== t6mp 008f2da0: GetNewVariableIndexInternal2 (server 00775d40) =====
    // GetNewVariableIndexInternal3, then linked as the parent's first child (an object without children gets the
    // has-children bit 0x80).
    public static uint GetNewVariableIndexInternal2(GscInstance inst, uint parentId, uint name, uint bucket, uint match)
    {
        uint index = GetNewVariableIndexInternal3(inst, parentId, name, bucket, match);
        ref ObjectVariableChildren children = ref inst.gScrVarGlob.objectVariableChildren[parentId];
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint first = children.firstChild;
        children.firstChild = index;
        values[index].prevSibling = 0;
        if (first != 0)
        {
            values[index].nextSibling = first;
            values[first].prevSibling = index;
            return index;
        }
        values[index].nextSibling = 0;
        children.lastChild = index;
        inst.gScrVarGlob.objectVariableValue[parentId].w |= VAR_NAME_HIGH_MASK;
        return index;
    }

    // ===== t6mp 008f2e30: the append form of GetNewVariableIndexInternal2 (inlined in the server's CopyArray) =====
    // GetNewVariableIndexInternal3, then linked as the parent's last child.
    public static uint GetNewVariableIndexReverseInternal2(GscInstance inst, uint parentId, uint name, uint bucket, uint match)
    {
        uint index = GetNewVariableIndexInternal3(inst, parentId, name, bucket, match);
        ref ObjectVariableChildren children = ref inst.gScrVarGlob.objectVariableChildren[parentId];
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint last = children.lastChild;
        children.lastChild = index;
        values[index].nextSibling = 0;
        if (last != 0)
        {
            values[index].prevSibling = last;
            values[last].nextSibling = index;
            return index;
        }
        values[index].prevSibling = 0;
        children.firstChild = index;
        inst.gScrVarGlob.objectVariableValue[parentId].w |= VAR_NAME_HIGH_MASK;
        return index;
    }

    // ===== t6mp 006df440: GetNewVariable (server 00775dd0) =====
    public static uint GetNewVariable(GscInstance inst, uint parentId, uint name) =>
        GetNewVariableIndexInternal2(inst, parentId, name, Bucket(parentId, name), Match(parentId, name));

    // ===== t6mp 006e98e0: GetVariable (server 00775e10) =====
    public static uint GetVariable(GscInstance inst, uint parentId, uint name)
    {
        uint bucket = Bucket(parentId, name);
        uint match = Match(parentId, name);
        uint index = FindVariableIndexInternal2(inst, bucket, match);
        if (index == 0)
            index = GetNewVariableIndexInternal2(inst, parentId, name, bucket, match);
        return index;
    }

    // ===== t6mp 00624f70: GetVariable of an object key (name id + 0x10000; inlined in the server) =====
    public static uint GetObjectVariable(GscInstance inst, uint parentId, uint id) => GetVariable(inst, parentId, id + 0x10000);

    // ===== t6mp 005bbe40: GetVariable of an array index key (name (unsignedValue - 0x800000) & 0xffffff; inlined in the
    // server) =====
    public static uint GetArrayVariableIndex(GscInstance inst, uint parentId, uint unsignedValue) =>
        GetVariable(inst, parentId, (unsignedValue + 0xff800000) & 0xffffff);

    // ===== t6mp 008f2ec0: FreeChildValuePart1 (server 00775e80) =====
    // (eax = parentValue, esi = value, edi = index; inst). A child of an array: the array's size - 1 and the key's
    // reference released. Then the child leaves its bucket chain.
    public static void FreeChildValuePart1(GscInstance inst, uint index, uint parentId)
    {
        ref ChildVariableValue value = ref inst.gScrVarGlob.childVariableValue[index];
        ref ObjectVariableValue parent = ref inst.gScrVarGlob.objectVariableValue[parentId];
        if ((parent.w & VAR_MASK) == VAR_ARRAY)
        {
            --parent.u_f_next;
            VariableValue key = NameValue(value.name);
            RemoveRefToValue(inst, key.type, key.u);
        }
        FreeChildValueUnlinkBucket(inst, index);
    }

    // FreeChildValuePart1's tail (t6mp 008f2f1c..): the bucket of (parentId, name) from the child's own keys.
    static void FreeChildValueUnlinkBucket(GscInstance inst, uint index)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint[] buckets = inst.gScrVarGlob.childVariableBucket;
        ref ChildVariableValue value = ref values[index];
        uint bucket = (value.k_keys_name_hi * 0x100 + value.k_keys_parentId * 0x65 + value.name_lo) & CHILD_BUCKET_MASK;
        uint link = buckets[bucket];
        if (link == index)
        {
            buckets[bucket] = value.next;
            return;
        }
        uint prev;
        do
        {
            prev = link;
            link = values[link].next;
        }
        while (link != index);
        values[prev].next = value.next;
    }

    // ===== t6mp 008f2f80: FreeChildValuePart2 (server 00775f60) =====
    // (eax = value, edx = inst; parentId). The child leaves its parent's sibling list (the parent's has-children bit is
    // cleared with its last child).
    public static void FreeChildValuePart2(GscInstance inst, uint index, uint parentId)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        uint next = values[index].nextSibling;
        uint prev = values[index].prevSibling;
        ref ObjectVariableChildren children = ref inst.gScrVarGlob.objectVariableChildren[parentId];
        if (next != 0)
        {
            values[next].prevSibling = prev;
            if (prev != 0)
            {
                values[prev].nextSibling = next;
                return;
            }
            children.firstChild = next;
            return;
        }
        children.lastChild = prev;
        if (prev != 0)
        {
            values[prev].nextSibling = 0;
            return;
        }
        children.firstChild = 0;
        inst.gScrVarGlob.objectVariableValue[parentId].w &= 0xffffff7f;
    }

    // The free-list push every release inlines (t6mp 004e8fd2.., 0043a002.., 008f30a6..): typed VAR_FREE, u.f.next = the
    // head's next, u.f.prev = 0, linked in after entry 0.
    static void FreeChildVariable(GscInstance inst, uint index)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        values[index].type = VAR_FREE;
        uint next = values[0].u_f_next;
        values[index].u_f_next = next;
        values[index].u = 0;
        values[next].u = index;
        values[0].u_f_next = index;
    }

    // The object free-list push (t6mp 0045cb23.., 00451233..): w 0x17, u.f.next = the head's next, u.f.prev = 0, linked
    // in after entry 0.
    static void FreeObjectVariable(GscInstance inst, uint id)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        values[id].w = VAR_FREE;
        ushort next = values[0].u_f_next;
        values[id].u_f_next = next;
        values[id].u_f_prev = 0;
        values[next].u_f_prev = (ushort)id;
        values[0].u_f_next = (ushort)id;
    }

    // ===== t6mp 004e8f80: RemoveVariableValue (server 00775fe0) =====
    public static void RemoveVariableValue(GscInstance inst, uint parentId, uint index)
    {
        FreeChildValuePart1(inst, index, parentId);
        FreeChildValuePart2(inst, index, parentId);
        ref ChildVariableValue value = ref inst.gScrVarGlob.childVariableValue[index];
        RemoveRefToValue(inst, value.type, value.u);
        FreeChildVariable(inst, index);
    }

    // ===== t6mp ?: RemoveVariable (server 00776830) =====
    public static void RemoveVariable(GscInstance inst, uint parentId, uint unsignedValue)
    {
        uint index = FindVariable(inst, parentId, unsignedValue);
        RemoveVariableValue(inst, parentId, index);
    }

    // ===== t6mp ?: SafeRemoveVariable (server 00776880) =====
    public static void SafeRemoveVariable(GscInstance inst, uint parentId, uint unsignedValue)
    {
        uint index = FindVariable(inst, parentId, unsignedValue);
        if (index != 0)
            RemoveVariableValue(inst, parentId, index);
    }

    // ===== t6mp 008f3020: ClearObjectInternal (server 00776060) =====
    // (edx = parentId; inst). Every child released (FreeChildValuePart1, the value's reference, freed), first to last;
    // the parent loses its children first.
    public static void ClearObjectInternal(GscInstance inst, uint parentId)
    {
        ref ObjectVariableChildren children = ref inst.gScrVarGlob.objectVariableChildren[parentId];
        uint index = children.firstChild;
        if (index == 0)
            return;
        children.firstChild = 0;
        children.lastChild = 0;
        inst.gScrVarGlob.objectVariableValue[parentId].w &= 0xffffff7f;
        do
        {
            ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
            uint next = values[index].nextSibling;
            FreeChildValuePart1(inst, index, parentId);
            RemoveRefToValue(inst, values[index].type, values[index].u);
            FreeChildVariable(inst, index);
            index = next;
        }
        while (index != 0);
    }

    // ===== t6mp 004511f0: ClearObject (server 00776120) =====
    // ClearObjectInternal under a temporary reference; the object is freed when that was the last one.
    public static void ClearObject(GscInstance inst, uint parentId)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        ++values[parentId].u_f_prev;
        ClearObjectInternal(inst, parentId);
        ushort refCount = values[parentId].u_f_prev;
        if (refCount != 0)
        {
            values[parentId].u_f_prev = (ushort)(refCount - 1);
            return;
        }
        FreeObjectVariable(inst, parentId);
    }

    // ===== t6mp 00439fd0: FreeValue (server 00776550) =====
    public static void FreeValue(GscInstance inst, uint id)
    {
        ref ChildVariableValue value = ref inst.gScrVarGlob.childVariableValue[id];
        RemoveRefToValue(inst, value.type, value.u);
        FreeChildVariable(inst, id);
    }

    // ===== t6mp 0045ca50: RemoveRefToObject (server 007765a0; RemoveArrayVariable 00776850 inlined) =====
    // The last reference (refCount 0): cleared if it has children, freed. Else refCount - 1; an entity whose count
    // reaches 0 without children becomes a dead entity (w & 0xffffff93 | 0x13) and leaves its class's entity array
    // (key entnum, + (f.next >> 14) * 0x700 on the client instance for local clients 1..3). Retail removes the found
    // child unchecked (a missing key frees child 0; the reference guards it NOT RETAIL, the port keeps retail).
    public static void RemoveRefToObject(GscInstance inst, uint id)
    {
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
        ushort refCount = value.u_f_prev;
        if (refCount == 0)
        {
            if ((value.w >> 7 & 1) != 0)
                ClearObject(inst, id);
            FreeObjectVariable(inst, id);
            return;
        }
        --refCount;
        value.u_f_prev = refCount;
        if (refCount != 0)
            return;
        uint w = value.w;
        if ((w & VAR_MASK) != VAR_ENTITY || (w >> 7 & 1) != 0)
            return;
        w = (w & 0xffffff93) | 0x13;
        value.w = w;
        uint entArrayId = inst.gScrClassMap[w >> 8].entArrayId;
        uint next = value.u_f_next;
        uint entnum = next & 0x3fff;
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT && (next & 0xc000) != 0)
            entnum += (next >> 14) * 0x700;
        uint index = FindVariable(inst, entArrayId, (entnum + 0xff800000) & 0xffffff);
        RemoveVariableValue(inst, entArrayId, index);
    }

    // ===== t6mp ?: RemoveArrayVariable (server 00776850; inlined in t6mp RemoveRefToObject) =====
    public static void RemoveArrayVariable(GscInstance inst, uint parentId, uint unsignedValue)
    {
        uint index = FindVariable(inst, parentId, (unsignedValue + 0xff800000) & 0xffffff);
        RemoveVariableValue(inst, parentId, index);
    }

    // ===== t6mp 006edb20: RemoveRefToValue (server 00474fc0) =====
    // (inst, type, u): an object reference, a string reference (lock xadd -1, SL_FreeString at 0), a vector reference
    // (RemoveRefToVector inlined: allocated vectors only).
    public static void RemoveRefToValue(GscInstance inst, int type, uint u)
    {
        switch (type)
        {
            case VAR_POINTER:
                RemoveRefToObject(inst, u);
                return;
            case VAR_STRING:
            case VAR_ISTRING:
                inst.sl.SL_RemoveRefToString(u);
                return;
            case VAR_VECTOR:
                RemoveRefToVector(inst, u);
                return;
        }
    }

    // ===== t6mp 00669420: RemoveRefToValue (server 004750c0) =====
    public static void RemoveRefToValue(GscInstance inst, ref VariableValue value) => RemoveRefToValue(inst, value.type, value.u);

    // ===== t6mp ?: AddRefToValue (server 00475060; inlined at every t6mp use) =====
    public static void AddRefToValue(GscInstance inst, int type, uint u)
    {
        switch (type)
        {
            case VAR_POINTER:
                ++inst.gScrVarGlob.objectVariableValue[u].u_f_prev;
                return;
            case VAR_STRING:
            case VAR_ISTRING:
                inst.sl.SL_AddRefToString(u);
                return;
            case VAR_VECTOR:
                AddRefToVector(inst, u);
                return;
        }
    }

    /// <summary>AddRefToObject (inlined everywhere: refCount + 1).</summary>
    public static void AddRefToObject(GscInstance inst, uint id) => ++inst.gScrVarGlob.objectVariableValue[id].u_f_prev;

    // ===== t6mp ?: ClearVariableValue — t6mp 00576440 (inst, id): the value's reference released, typed undefined =====
    public static void ClearVariableValue(GscInstance inst, uint id)
    {
        ref ChildVariableValue value = ref inst.gScrVarGlob.childVariableValue[id];
        RemoveRefToValue(inst, value.type, value.u);
        value.type = VAR_UNDEFINED;
    }

    // ===== t6mp 00581f90: SetVariableValue (server 00775250) =====
    public static void SetVariableValue(GscInstance inst, uint id, VariableValue value)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
        RemoveRefToValue(inst, child.type, child.u);
        child.u = value.u;
        child.type = (byte)value.type;
    }

    // ===== t6mp ?: SetNewVariableValue (server 007752a0) =====
    public static void SetNewVariableValue(GscInstance inst, uint id, VariableValue value)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
        child.u = value.u;
        child.type = (byte)value.type;
    }

    // ===== t6mp 004409a0: SetVariableFieldValue (server 00776b60) =====
    // id 0: the field of the entity Scr_GetVariableFieldIndex left in entId / entFieldName.
    public static void SetVariableFieldValue(GscInstance inst, uint id, VariableValue value)
    {
        if (id != 0)
        {
            SetVariableValue(inst, id, value);
            return;
        }
        SetVariableEntityFieldValue(inst, inst.gScrVarPub.entId, inst.gScrVarPub.entFieldName, value);
    }

    // ===== t6mp 006a4180: Scr_AllocArray (server 00776530) =====
    public static uint Scr_AllocArray(GscInstance inst)
    {
        uint id = AllocVariable(inst);
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[id];
        value.w = VAR_ARRAY;
        value.u_f_prev = 0;
        value.u_f_next = 0;
        return id;
    }

    // ===== t6mp 005b5110: GetArray (server 00776da0) =====
    // An undefined child becomes a new array.
    public static uint GetArray(GscInstance inst, uint id)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
        if (child.type == VAR_UNDEFINED)
        {
            child.type = VAR_POINTER;
            uint array = AllocVariable(inst);
            ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[array];
            value.w = VAR_ARRAY;
            value.u_f_prev = 0;
            value.u_f_next = 0;
            child.u = array;
        }
        return child.u;
    }

    // ===== t6mp 005a3ef0: GetObject (inlined in the server's GetDummyObject 0077ade0) =====
    // An undefined child becomes a new struct (w 0x12, refCount 0; t6mp writes only the refCount word).
    public static uint GetObject(GscInstance inst, uint id)
    {
        ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[id];
        if (child.type == VAR_UNDEFINED)
        {
            child.type = VAR_POINTER;
            uint obj = AllocVariable(inst);
            ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[obj];
            value.w = VAR_OBJECT;
            value.u_f_prev = 0;
            child.u = obj;
            return obj;
        }
        return child.u;
    }

    // ===== t6mp ?: GetDummyObject (server 0077ade0) =====
    // The temp variable cleared, then made a struct.
    public static uint GetDummyObject(GscInstance inst)
    {
        ClearVariableValue(inst, inst.gScrVarPub.tempVariable);
        return GetObject(inst, inst.gScrVarPub.tempVariable);
    }

    // ===== t6mp ?: GetDummyFieldValue (server 0077ae60) =====
    public static uint GetDummyFieldValue(GscInstance inst)
    {
        ClearVariableValue(inst, inst.gScrVarPub.tempVariable);
        return inst.gScrVarPub.tempVariable;
    }

    // ---- vectors ----
    // A vector value (VAR_VECTOR) is a float[3] pointer. Retail: either a constant in a script's code segment (the
    // byte before it is nonzero) or a 0x10-byte memory-tree allocation (Scr_AllocVector: the node's first dword is the
    // header, refCount u16 at v - 4, the byte at v - 1 zero, the floats at v). The port keeps the pointer as an address:
    // a code-segment constant is its zone address (GscInstance.zoneMemory), an allocated one
    // MT_BUFFER_ADDRESS + node * 0x18 + 4. The window lies below the loader's zone region (XAssetDatabase
    // ZoneRegionStart 0x01000000), so the two never overlap.

    /// <summary>The port's address of gScrMemTreePub.mt_buffer (the memory tree's node 0).</summary>
    public const uint MT_BUFFER_ADDRESS = 0x00100000;
    const uint MT_BUFFER_SIZE = GscMemoryTree.MEMORY_NODE_COUNT * GscMemoryTree.NODE_SIZE;

    static bool IsMtAddress(uint address) => address - MT_BUFFER_ADDRESS < MT_BUFFER_SIZE;

    static Span<byte> ScriptBytes(GscInstance inst, uint address, int size)
    {
        if (IsMtAddress(address))
            return inst.sl.mt.nodes.AsSpan((int)(address - MT_BUFFER_ADDRESS), size);
        XMemory memory = inst.zoneMemory ?? throw new GscTrapException(0, $"script memory {address:x8}: no zone memory is set");
        return memory.Span(address, size);
    }

    /// <summary>The byte before a vector: zero for an allocated vector.</summary>
    public static byte VectorFlag(GscInstance inst, uint v) => ScriptBytes(inst, v - 1, 1)[0];

    public static float VectorComponent(GscInstance inst, uint v, int i) =>
        BinaryPrimitives.ReadSingleLittleEndian(ScriptBytes(inst, v + (uint)i * 4, 4));

    public static void SetVectorComponent(GscInstance inst, uint v, int i, float f) =>
        BinaryPrimitives.WriteSingleLittleEndian(ScriptBytes(inst, v + (uint)i * 4, 4), f);

    static ushort VectorRefCount(GscInstance inst, uint v) => BinaryPrimitives.ReadUInt16LittleEndian(ScriptBytes(inst, v - 4, 2));

    static void SetVectorRefCount(GscInstance inst, uint v, ushort count) =>
        BinaryPrimitives.WriteUInt16LittleEndian(ScriptBytes(inst, v - 4, 2), count);

    // ===== t6mp 008f31f0: Scr_AllocVector (server 00776680) =====
    // MT_Alloc(0x10, 2) + 4, the header dword zeroed.
    public static uint Scr_AllocVector(GscInstance inst)
    {
        uint node = inst.sl.mt.MT_Alloc(0x10, 2);
        uint v = MT_BUFFER_ADDRESS + node * GscMemoryTree.NODE_SIZE + 4;
        BinaryPrimitives.WriteUInt32LittleEndian(ScriptBytes(inst, v - 4, 4), 0);
        return v;
    }

    /// <summary>A new allocated vector holding (x, y, z).</summary>
    public static uint Scr_AllocVector(GscInstance inst, float x, float y, float z)
    {
        uint v = Scr_AllocVector(inst);
        SetVectorComponent(inst, v, 0, x);
        SetVectorComponent(inst, v, 1, y);
        SetVectorComponent(inst, v, 2, z);
        return v;
    }

    // ===== t6mp 005104a0: RemoveRefToVector (server 00474f80) =====
    // (inst, v). t6mp tests the constant flag itself: an allocated vector's refCount - 1, freed (MT_Free(v - 4, 0x10))
    // when it was 0.
    public static void RemoveRefToVector(GscInstance inst, uint v)
    {
        if (VectorFlag(inst, v) != 0)
            return;
        ushort count = VectorRefCount(inst, v);
        if (count != 0)
        {
            SetVectorRefCount(inst, v, (ushort)(count - 1));
            return;
        }
        inst.sl.mt.MT_FreeIndex((int)((v - 4 - MT_BUFFER_ADDRESS) / GscMemoryTree.NODE_SIZE), 0x10);
    }

    /// <summary>AddRefToVector (inlined everywhere: an allocated vector's refCount + 1).</summary>
    public static void AddRefToVector(GscInstance inst, uint v)
    {
        if (VectorFlag(inst, v) == 0)
            SetVectorRefCount(inst, v, (ushort)(VectorRefCount(inst, v) + 1));
    }
}
