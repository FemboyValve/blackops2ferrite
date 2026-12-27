using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_variable: the variable side of threads. A thread is an object (VAR_THREAD .. VAR_CHILD_THREAD, u.f.next = self,
// w >> 8 = its notify name or parent local id); pauseArrayId maps a thread (key 0x10000 + id) to the object of the
// notifies it waits on (endon). The VM (lane D) owns the thread stacks (VariableStackBuffer, t6mp layout: size u16 +8,
// localId u32 +0xc, 5-byte saved values from +0x10), read here through GscInstance.ReadStackBufferHook.
// ============================================================================

internal static partial class GscVariable
{
    // ===== t6mp 005ea2b0: Scr_StopThread (server 00776180) =====
    // The thread's locals cleared, its self released, self = level (a new reference to level).
    public static void Scr_StopThread(GscInstance inst, uint threadId)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        if ((values[threadId].w >> 7 & 1) != 0)
            ClearObjectInternal(inst, threadId);
        RemoveRefToObject(inst, values[threadId].u_f_next);
        values[threadId].u_f_next = (ushort)inst.gScrVarPub.levelId;
        ++values[inst.gScrVarPub.levelId].u_f_prev;
    }

    // ===== t6mp 00603370: Scr_RemoveThreadNotifyName (server 007761e0) =====
    // The notify name (w >> 8 & 0xffff) released; the object becomes a plain thread (w & 0xffffff8e | 0xe).
    public static void Scr_RemoveThreadNotifyName(GscInstance inst, uint startLocalId)
    {
        ref ObjectVariableValue value = ref inst.gScrVarGlob.objectVariableValue[startLocalId];
        uint stringValue = (value.w >> 8) & 0xffff;
        inst.sl.SL_RemoveRefToString(stringValue);
        value = ref inst.gScrVarGlob.objectVariableValue[startLocalId];
        value.w = (value.w & 0xffffff8e) | 0xe;
    }

    // ===== t6mp 00507f10: Scr_KillThread (server 00776260) =====
    // The thread's locals cleared, its self released; every endon it waits on cancelled (VM_CancelNotify, the waiting
    // thread's self released, it becomes a dead thread, the entry removed), its pauseArrayId entry removed; the thread
    // becomes a dead thread (w & 0xffffff96 | 0x16).
    public static void Scr_KillThread(GscInstance inst, uint parentId)
    {
        ObjectVariableValue[] values = inst.gScrVarGlob.objectVariableValue;
        if ((values[parentId].w >> 7 & 1) != 0)
            ClearObjectInternal(inst, parentId);
        RemoveRefToObject(inst, values[parentId].u_f_next);
        uint index = FindVariable(inst, inst.gScrVarPub.pauseArrayId, parentId + 0x10000);
        if (index != 0)
        {
            uint notifyListId = inst.gScrVarGlob.childVariableValue[index].u;
            uint child;
            while ((child = inst.gScrVarGlob.objectVariableChildren[notifyListId].firstChild) != 0)
            {
                uint startLocalId = inst.gScrVarGlob.childVariableValue[child].name - 0x10000;
                uint entry = FindVariable(inst, notifyListId, startLocalId + 0x10000);
                VM_CancelNotify(inst, inst.gScrVarGlob.childVariableValue[entry].u, startLocalId);
                RemoveRefToObject(inst, values[startLocalId].u_f_next);
                values[startLocalId].w = (values[startLocalId].w & 0xffffff96) | 0x16;
                RemoveVariableValue(inst, notifyListId, FindVariable(inst, notifyListId, startLocalId + 0x10000));
            }
            uint pauseArrayId = inst.gScrVarPub.pauseArrayId;
            RemoveVariableValue(inst, pauseArrayId, FindVariable(inst, pauseArrayId, parentId + 0x10000));
        }
        values[parentId].w = (values[parentId].w & 0xffffff96) | 0x16;
    }

    // ===== t6mp 0040bf80: Scr_GetObjectUsage (server 007794f0) =====
    // The variables an object accounts for, each object counted once (visited bits): 1 for the object, then per child
    // (sub + 1) where sub is a struct's / array's own usage over (its refCount + 1) (x87 fild / fadd / fdivp, stored as
    // float), 0 otherwise.
    public static float Scr_GetObjectUsage(GscInstance inst, uint[] visited, uint parentId)
    {
        uint bit = 0x80000000u >> (int)(parentId & 0x1f);
        if ((visited[parentId >> 5] & bit) != 0)
            return 0.0f;
        visited[parentId >> 5] |= bit;
        float usage = 1.0f;
        uint index = inst.gScrVarGlob.objectVariableChildren[parentId].firstChild;
        while (index != 0)
        {
            ref ChildVariableValue child = ref inst.gScrVarGlob.childVariableValue[index];
            float sub = 0.0f;
            if (child.type == VAR_POINTER)
            {
                uint id = child.u;
                uint type = inst.gScrVarGlob.objectVariableValue[id].w & VAR_MASK;
                if (type == VAR_ARRAY || type == VAR_OBJECT)
                {
                    float objectUsage = Scr_GetObjectUsage(inst, visited, id);
                    sub = objectUsage / (inst.gScrVarGlob.objectVariableValue[id].u_f_prev + 1.0f);
                }
            }
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
            usage = sub + 1.0f + usage;
        }
        return usage;
    }

    // ===== t6mp 004d7390: Scr_GetEndonObjectUsage (server 007794b0) =====
    // 1 + 2 per endon.
    public static float Scr_GetEndonObjectUsage(GscInstance inst, uint selfNameId)
    {
        float usage = 1.0f;
        uint index = inst.gScrVarGlob.objectVariableChildren[selfNameId].firstChild;
        while (index != 0)
        {
            index = inst.gScrVarGlob.childVariableValue[index].nextSibling;
            usage += 2.0f;
        }
        return usage;
    }

    // ===== t6mp 004d4060: Scr_GetThreadUsage (server 00779600) =====
    // A saved thread's usage: its local object's, then from the top of its saved stack down: for each code position
    // the parent local object's usage (the local id moves to w >> 8) and its endons, for each struct / array value its
    // usage over (refCount + 1). *endonUsage: the endon usage of the thread and of each parent.
    public static float Scr_GetThreadUsage(GscInstance inst, uint stackValue, out float endonUsage)
    {
        var visited = new uint[0x400];
        (uint _, uint localId, (byte type, uint u)[] saved) = ReadStackBuffer(inst, stackValue);
        float usage = Scr_GetObjectUsage(inst, visited, localId);
        uint index = FindVariable(inst, inst.gScrVarPub.pauseArrayId, localId + 0x10000);
        endonUsage = index != 0 ? Scr_GetEndonObjectUsage(inst, inst.gScrVarGlob.childVariableValue[index].u) : 0.0f;
        for (int i = saved.Length - 1; i >= 0; --i)
        {
            (byte type, uint u) = saved[i];
            if (type == VAR_CODEPOS)
            {
                localId = inst.gScrVarGlob.objectVariableValue[localId].w >> 8;
                usage = Scr_GetObjectUsage(inst, visited, localId) + usage;
                uint endon = FindVariable(inst, inst.gScrVarPub.pauseArrayId, localId + 0x10000);
                float parentEndon = endon != 0 ? Scr_GetEndonObjectUsage(inst, inst.gScrVarGlob.childVariableValue[endon].u) : 0.0f;
                endonUsage += parentEndon;
                continue;
            }
            if (type == VAR_POINTER)
            {
                uint objType = inst.gScrVarGlob.objectVariableValue[u].w & VAR_MASK;
                if (objType == VAR_ARRAY || objType == VAR_OBJECT)
                {
                    float objectUsage = Scr_GetObjectUsage(inst, visited, u);
                    usage = objectUsage / (inst.gScrVarGlob.objectVariableValue[u].u_f_prev + 1.0f) + usage;
                    continue;
                }
            }
            usage = 0.0f + usage;
        }
        return usage;
    }

    /// <summary>The per-thread record Scr_DumpScriptThreads sorts (0x8c: pos[32], count +0x80, usage, endonUsage).</summary>
    public sealed class ThreadDebugInfo
    {
        public readonly uint[] pos = new uint[32];
        public int count;
        public float varUsage;
        public float endonUsage;
    }

    // ===== t6mp 008f2a40: ThreadInfoCompare (server 007752d0) =====
    // By the position lists (int difference of the first unequal code positions), then by count.
    public static int ThreadInfoCompare(ThreadDebugInfo info1, ThreadDebugInfo info2)
    {
        for (int i = 0; i < info1.count && i < info2.count; ++i)
        {
            if (info1.pos[i] != info2.pos[i])
                return (int)(info1.pos[i] - info2.pos[i]);
        }
        return info1.count - info2.count;
    }

    // ===== t6mp 0067a7b0: Scr_DumpScriptThreads (server 00775320) =====
    // Every saved thread (a VAR_STACK child): its code positions (the saved codepos values, then its pos), newest last
    // reversed; sorted by ThreadInfoCompare; each group of identical call stacks printed once through
    // Scr_PrintPrevCodePos(inst, 0x15, pos, 0) per position. The retail client prints nothing else: the usage sums and the
    // per-class entity usage it still computes are not printed (the server's Com_Printf lines are not in t6mp). Retail
    // records at most 32 positions per thread (a deeper stack overwrites its counter: trapped here).
    public static void Scr_DumpScriptThreads(GscInstance inst)
    {
        ChildVariableValue[] values = inst.gScrVarGlob.childVariableValue;
        int count = 0;
        for (uint i = 0; i < VARIABLELIST_CHILD_SIZE; ++i)
        {
            if (values[i].type == VAR_STACK)
                ++count;
        }
        if (count == 0)
            return;
        var infos = new List<ThreadDebugInfo>(count);
        for (uint i = 0; i < VARIABLELIST_CHILD_SIZE; ++i)
        {
            if (values[i].type != VAR_STACK)
                continue;
            (uint pos, uint _, (byte type, uint u)[] saved) = ReadStackBuffer(inst, values[i].u);
            var local = new List<uint>(33);
            foreach ((byte type, uint u) in saved)
            {
                if (type == VAR_CODEPOS)
                    local.Add(u);
            }
            local.Add(pos);
            if (local.Count > 32)
                throw new GscTrapException(0x0067a89c, "Scr_DumpScriptThreads: more than 32 code positions (retail overwrites its counter)");
            var info = new ThreadDebugInfo();
            info.varUsage = Scr_GetThreadUsage(inst, values[i].u, out info.endonUsage);
            info.count = local.Count;
            for (int k = 0; k < info.count; ++k)
                info.pos[k] = local[info.count - 1 - k];
            infos.Add(info);
        }
        infos.Sort(ThreadInfoCompare);
        int index = 0;
        while (index < infos.Count)
        {
            ThreadDebugInfo info = infos[index];
            do
                ++index;
            while (index < infos.Count && ThreadInfoCompare(info, infos[index]) == 0);
            Scr_PrintPrevCodePos(inst, 0x15, info.pos[0], 0);
            for (int k = 1; k < info.count; ++k)
                Scr_PrintPrevCodePos(inst, 0x15, info.pos[k], 0);
        }
        var visited = new uint[0x400];
        for (int classnum = 0; classnum < CLASS_NUM_COUNT; ++classnum)
        {
            uint entArrayId = inst.gScrClassMap[classnum].entArrayId;
            if (entArrayId == 0)
                continue;
            for (uint entry = inst.gScrVarGlob.objectVariableChildren[entArrayId].firstChild; entry != 0;
                 entry = inst.gScrVarGlob.childVariableValue[entry].nextSibling)
            {
                if (inst.gScrVarGlob.childVariableValue[entry].type == VAR_POINTER)
                    Scr_GetObjectUsage(inst, visited, inst.gScrVarGlob.childVariableValue[entry].u);
            }
        }
    }

    // ---- hooks ----

    static void VM_CancelNotify(GscInstance inst, uint notifyListOwnerId, uint startLocalId) =>
        (inst.VM_CancelNotifyHook ?? throw new GscTrapException(0x0058a4e0, "VM_CancelNotify: the VM is not registered"))(
            inst, notifyListOwnerId, startLocalId);

    static (uint pos, uint localId, (byte type, uint u)[] values) ReadStackBuffer(GscInstance inst, uint stackValue) =>
        (inst.ReadStackBufferHook ?? throw new GscTrapException(0x004d4086,
            "the thread stacks (VariableStackBuffer) are not registered"))(inst, stackValue);

    static void Scr_PrintPrevCodePos(GscInstance inst, int channel, uint codePos, int index) =>
        (inst.Scr_PrintPrevCodePosHook ?? throw new GscTrapException(0x005543b0,
            "Scr_PrintPrevCodePos: the loader is not registered"))(inst, channel, codePos, index);
}
