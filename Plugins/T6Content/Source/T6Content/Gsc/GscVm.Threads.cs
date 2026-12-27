using T6.Content.Loader;
using static T6.Content.Gsc.GscVariable;
using static T6.Content.Gsc.VarType;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_vm: the thread machinery — saving and restoring a waiting thread's stack (VM_ArchiveStack / VM_UnarchiveStack
// into a VariableStackBuffer in the memory tree), the time array (wait: thread objects keyed by the frame they resume
// on, VM_SetTime / VM_Resume), the pause array (waittill: the object waited on -> the waiting thread, with the notify
// list of the waited-on object: notify name -> waiting threads), notify (VM_Notify: resumes the waiters of a notify
// and terminates the threads that endon it), and the termination of a thread in each state (Scr_TerminateThread).
//
// A thread object's w (ObjectVariableValue.w.typeAndData): VAR_THREAD 0xe running; VAR_NOTIFY_THREAD 0xf waiting for
// a notify (the notify name << 8, 0 for an endon-terminated thread that keeps its stack under OBJECT_STACK);
// VAR_TIME_THREAD 0x10 waiting for a frame (the time << 8); VAR_CHILD_THREAD 0x11 a called function (the parent
// thread << 8); VAR_DEAD_THREAD 0x16. f.next is the thread's self.
//
// t6mp outlines several accessors the server inlines; they are the private helpers below, each with its t6mp address.
// ============================================================================

internal static partial class GscVm
{
    // ---- accessors t6mp outlines (inlined in the server) ----

    // ===== t6mp 00579060: GetParentLocalId (inlined in the server) =====
    static uint GetParentLocalId(GscInstance inst, uint threadId) => Obj(inst, threadId).w >> 8;

    // ===== t6mp 00432190: the object's f.next (a thread's self, an array's size; inlined in the server) =====
    static uint ObjNext(GscInstance inst, uint id) => Obj(inst, id).u_f_next;

    // ===== t6mp 0043e9f0: GetObjectType (inlined in the server) =====
    static uint GetObjectType(GscInstance inst, uint id) => Obj(inst, id).w & VAR_MASK;

    // ===== t6mp 00663b60: the object id a child's name holds (name - 0x10000; inlined in the server) =====
    static uint ChildObjectName(GscInstance inst, uint index)
    {
        ref ChildVariableValue child = ref Child(inst, index);
        return child.k_keys_name_hi * 0x100 + child.name_lo - 0x10000;
    }

    // ===== t6mp 00427fd0: FindObjectVariable (FindVariable of an object key; inlined in the server) =====
    static uint FindObjectVariable(GscInstance inst, uint parentId, uint id) => FindVariable(inst, parentId, id + 0x10000);

    // ===== t6mp 004c61e0: RemoveObjectVariable (inlined in the server) =====
    static void RemoveObjectVariable(GscInstance inst, uint parentId, uint id) =>
        RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, id + 0x10000));

    // ===== t6mp 00677f40: RemoveVariable (FindVariable + RemoveVariableValue; inlined in the server) =====
    static void RemoveVariableByName(GscInstance inst, uint parentId, uint name) =>
        RemoveVariableValue(inst, parentId, FindVariable(inst, parentId, name));

    // ===== t6mp 00530c80: GetNewObjectVariable (GetNewVariableIndexInternal2 of an object key; inlined in the server) =====
    static uint GetNewObjectVariable(GscInstance inst, uint parentId, uint id)
    {
        uint name = id + 0x10000;
        return GetNewVariableIndexInternal2(inst, parentId, name, (parentId * 0x65 + name) & CHILD_BUCKET_MASK,
            parentId << 16 | name >> 8);
    }

    // ===== t6mp 00554320: GetStartLocalId (the thread a child thread runs in; inlined in the server) =====
    static uint GetStartLocalId(GscInstance inst, uint threadId)
    {
        uint w = Obj(inst, threadId).w;
        while ((w & VAR_MASK) == VAR_CHILD_THREAD)
        {
            threadId = w >> 8;
            w = Obj(inst, threadId).w;
        }
        return threadId;
    }

    // ===== t6mp 005abb10: the parent of a child thread, 0 for any other object (inlined in the server) =====
    static uint GetChildThreadParent(GscInstance inst, uint threadId)
    {
        if (threadId == 0)
            return 0;
        uint w = Obj(inst, threadId).w;
        return (w & VAR_MASK) == VAR_CHILD_THREAD ? w >> 8 : 0;
    }

    // ===== t6mp 005d2c40: the thread becomes running (w & 0xffffff8e | VAR_THREAD; inlined in the server) =====
    static void SetThreadRunning(GscInstance inst, uint threadId) =>
        Obj(inst, threadId).w = (Obj(inst, threadId).w & 0xffffff8e) | VAR_THREAD;

    // ===== t6mp 005eb890: the thread waits for a frame (w & 0x80 | time << 8 | VAR_TIME_THREAD; inlined in the server) =====
    static void SetTimeThread(GscInstance inst, uint threadId, uint time) =>
        Obj(inst, threadId).w = (Obj(inst, threadId).w & VAR_NAME_HIGH_MASK) | time << 8 | VAR_TIME_THREAD;

    // ===== t6mp 0062a770: the thread waits for a notify (w & 0x80 | name << 8 | VAR_NOTIFY_THREAD; inlined in the server) =====
    static void SetNotifyThread(GscInstance inst, uint threadId, uint stringValue) =>
        Obj(inst, threadId).w = (Obj(inst, threadId).w & VAR_NAME_HIGH_MASK) | stringValue << 8 | VAR_NOTIFY_THREAD;

    // ===== t6mp 006cf650: an endon-terminated waiter dies (its self released, w & 0xffffff96 | VAR_DEAD_THREAD;
    // inlined in the server's VM_Notify) =====
    static void KillNotifiedThread(GscInstance inst, uint threadId)
    {
        RemoveRefToObject(inst, Obj(inst, threadId).u_f_next);
        Obj(inst, threadId).w = (Obj(inst, threadId).w & 0xffffff96) | VAR_DEAD_THREAD;
    }

    // ===== t6mp 005cfe30: the stub function's code position of the instance (gServerScriptStubFunction /
    // gClientScriptStubFunction, lane C's static region) =====
    static uint Scr_GetStubFunctionPos(GscInstance inst)
    {
        GscScriptMemory memory = inst.scriptMemory ?? throw new GscTrapException(0x005cfe30,
            "the stub function: the instance has no zone address space");
        return inst.inst == ScriptInstance.SCRIPTINSTANCE_CLIENT ? memory.gClientScriptStubFunction : memory.gServerScriptStubFunction;
    }

    // ===== t6mp 008f3fb0: VM_ArchiveStack (server 00780240) =====
    // (inst, top, startTop, pos, localVarCount, localId*). The running thread's stack from startTop + 1 to top saved into
    // a new memory tree buffer (MT_Alloc(size * 5 + 0x10, 1)): per value its type byte and u, the frame markers
    // (VAR_CODEPOS) holding their frame's code position instead; every frame above the thread's is popped (its locals
    // off localVars, localId walks to the parent), then the thread's own frame; the thread object gains a reference.
    public static uint VM_ArchiveStack(GscInstance inst, int top, int startTop, uint pos, uint localVarCount, ref uint localId)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int size = top - startTop;
        int numBytes = size * 5 + 0x10;
        uint stackValue = NodeAddress(inst.sl.mt.MT_Alloc(numBytes, 1));
        VSB_W16(inst, stackValue, VSB_bufLen, (ushort)numBytes);
        VSB_W32(inst, stackValue, VSB_localId, localId);
        VSB_W16(inst, stackValue, VSB_size, (ushort)size);
        VSB_W32(inst, stackValue, VSB_pos, pos);
        VSB_W32(inst, stackValue, VSB_waitTime, 0);
        vm.localVars -= (int)localVarCount;
        int buf = VSB_buf + size * 5;
        for (; size != 0; --size)
        {
            ref VariableValue value = ref inst.vmValues[top];
            if (value.type == VAR_CODEPOS)
            {
                --vm.function_frame;
                --vm.function_count;
                VSB_W32(inst, stackValue, buf - 4, vm.function_frame_start[vm.function_frame].pos);
                vm.localVars -= (int)vm.function_frame_start[vm.function_frame].localVarCount;
                localId = GetParentLocalId(inst, localId);
            }
            else
            {
                VSB_W32(inst, stackValue, buf - 4, value.u);
            }
            buf -= 5;
            VSB_W8(inst, stackValue, buf, (byte)value.type);
            --top;
        }
        --vm.function_count;
        --vm.function_frame;
        AddRefToObject(inst, localId);
        return stackValue;
    }

    // ===== t6mp 008f40c0: Scr_AddLocalVars (server 00780340) =====
    // (edx = inst; localId). The thread's local variables (its children, last to first) pushed on localVars; the count.
    public static uint Scr_AddLocalVars(GscInstance inst, uint localId)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        uint[] localVarsStack = inst.gScrVmGlob.localVarsStack;
        int localVars = vm.localVars;
        uint count = 0;
        for (uint id = inst.gScrVarGlob.objectVariableChildren[localId].lastChild; id != 0; id = Child(inst, id).prevSibling)
        {
            ++localVars;
            localVarsStack[localVars] = id;
            ++count;
        }
        vm.localVars += (int)count;
        return count;
    }

    // ===== t6mp 008f4120: VM_UnarchiveStack (server 007803a0) =====
    // (inst, startLocalId, stackValue). The saved stack back onto the evaluation stack from stack[1] (a frame marker
    // pushes a frame with its code position and keeps the slot's old u); gFs from the buffer; the thread running; the
    // frames' local ids rebuilt from the innermost up (GetParentLocalId), their local variables re-pushed; the buffer
    // freed.
    public static void VM_UnarchiveStack(GscInstance inst, uint startLocalId, uint stackValue)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        uint pos = VSB_U32(inst, stackValue, VSB_pos);
        vm.function_frame_start[vm.function_frame].pos = pos;
        ++vm.function_count;
        ++vm.function_frame;
        uint size = VSB_U16(inst, stackValue, VSB_size);
        int buf = VSB_buf;
        int top = GscInstance.VM_STACK;
        for (; size != 0; --size)
        {
            byte type = VSB_U8(inst, stackValue, buf);
            uint u = VSB_U32(inst, stackValue, buf + 1);
            ++top;
            inst.vmValues[top].type = type;
            if (type == VAR_CODEPOS)
            {
                vm.function_frame_start[vm.function_frame].pos = u;
                ++vm.function_count;
                ++vm.function_frame;
            }
            else
            {
                inst.vmValues[top].u = u;
            }
            buf += 5;
        }
        inst.gFs.top = top;
        inst.gFs.pos = VSB_U32(inst, stackValue, VSB_pos);
        uint localId = VSB_U32(inst, stackValue, VSB_localId);
        inst.gFs.localId = localId;
        SetThreadRunning(inst, startLocalId);
        int count = vm.function_count;
        vm.function_frame_start[count].pos = pos;
        vm.function_frame_start[count].localId = localId;
        for (int i = count - 1; i != 0; --i)
        {
            localId = GetParentLocalId(inst, localId);
            vm.function_frame_start[i].localId = localId;
        }
        for (int i = 1; i != vm.function_count; ++i)
            vm.function_frame_start[i].localVarCount = Scr_AddLocalVars(inst, vm.function_frame_start[i].localId);
        inst.gFs.localVarCount = Scr_AddLocalVars(inst, inst.gFs.localId);
        MT_Free(inst, stackValue, VSB_U16(inst, stackValue, VSB_bufLen));
    }

    // ===== t6mp 00591b10: MT_Free (MT_FreeIndex of the node the pointer is in) =====
    static void MT_Free(GscInstance inst, uint address, int numBytes) =>
        inst.sl.mt.MT_FreeIndex(StackBufferNode(address), numBytes);

    // ===== t6mp 008f42e0: VM_TerminateStack (server 00780570) =====
    // (eax = inst; endLocalId, startLocalId, stackValue). A saved stack unwound from its innermost frame: every value's
    // reference released, every thread of a frame killed; when the frame of endLocalId is reached the rest of the stack
    // (the frames below it) survives as a thread resuming this frame: its marker byte cleared, the buffer's pos the
    // frame's code position and localId its parent, the thread waiting for the current frame in the time array.
    // endLocalId never reached: the whole thread dies and the buffer is freed.
    public static void VM_TerminateStack(GscInstance inst, uint endLocalId, uint startLocalId, uint stackValue)
    {
        int size = VSB_U16(inst, stackValue, VSB_size);
        uint threadId = VSB_U32(inst, stackValue, VSB_localId);
        int buf = VSB_buf + size * 5;
        uint u = 0, parentId = 0;
        while (size != 0)
        {
            u = VSB_U32(inst, stackValue, buf - 4);
            byte type = VSB_U8(inst, stackValue, buf - 5);
            buf -= 5;
            --size;
            if (type != VAR_CODEPOS)
            {
                RemoveRefToValue(inst, type, u);
                continue;
            }
            parentId = GetParentLocalId(inst, threadId);
            Scr_KillThread(inst, threadId);
            RemoveRefToObject(inst, threadId);
            if (threadId == endLocalId)
            {
                VSB_W8(inst, stackValue, buf, 0);
                SetTimeThread(inst, startLocalId, inst.gScrVarPub.time);
                VSB_W32(inst, stackValue, VSB_pos, u);
                VSB_W32(inst, stackValue, VSB_localId, parentId);
                VSB_W16(inst, stackValue, VSB_size, (ushort)(size + 1));
                uint timeId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, inst.gScrVarPub.time));
                uint index = GetNewObjectVariable(inst, timeId, startLocalId);
                Child(inst, index).u = stackValue;
                Child(inst, index).type = VAR_STACK;
                return;
            }
            threadId = parentId;
        }
        Scr_KillThread(inst, threadId);
        RemoveRefToObject(inst, threadId);
        MT_Free(inst, stackValue, VSB_U16(inst, stackValue, VSB_bufLen));
    }

    // ===== t6mp 008f4410: VM_TrimStack (server 00780740) =====
    // (eax = inst; startLocalId, stackValue, fromEndon). A saved stack unwound until a frame whose thread is paused (a
    // waittill of it is pending): the frames above die; the rest keeps waiting, its thread stopped (Scr_StopThread) and,
    // unless called for an endon, made an endon-terminated waiter: w VAR_NOTIFY_THREAD with name 0, the buffer resuming
    // at the stub function, kept under OBJECT_STACK. No paused frame: the whole thread dies (from an endon: its
    // OBJECT_STACK entry removed first).
    public static void VM_TrimStack(GscInstance inst, uint startLocalId, uint stackValue, bool fromEndon)
    {
        int size = VSB_U16(inst, stackValue, VSB_size);
        uint threadId = VSB_U32(inst, stackValue, VSB_localId);
        int buf = VSB_buf + size * 5;
        while (size != 0)
        {
            uint u = VSB_U32(inst, stackValue, buf - 4);
            byte type = VSB_U8(inst, stackValue, buf - 5);
            buf -= 5;
            --size;
            if (type != VAR_CODEPOS)
            {
                RemoveRefToValue(inst, type, u);
                continue;
            }
            if (FindObjectVariable(inst, inst.gScrVarPub.pauseArrayId, threadId) != 0)
            {
                VSB_W32(inst, stackValue, VSB_localId, threadId);
                VSB_W16(inst, stackValue, VSB_size, (ushort)(size + 1));
                Scr_StopThread(inst, threadId);
                if (fromEndon)
                    return;
                SetNotifyThread(inst, startLocalId, 0);
                VSB_W32(inst, stackValue, VSB_pos, Scr_GetStubFunctionPos(inst));
                uint index = GetNewVariable(inst, startLocalId, OBJECT_STACK);
                Child(inst, index).u = stackValue;
                Child(inst, index).type = VAR_STACK;
                return;
            }
            uint parentId = GetParentLocalId(inst, threadId);
            Scr_KillThread(inst, threadId);
            RemoveRefToObject(inst, threadId);
            threadId = parentId;
        }
        if (fromEndon)
            RemoveVariableByName(inst, startLocalId, OBJECT_STACK);
        Scr_KillThread(inst, startLocalId);
        RemoveRefToObject(inst, startLocalId);
        MT_Free(inst, stackValue, VSB_U16(inst, stackValue, VSB_bufLen));
    }

    // ===== t6mp 008f4530: Scr_TerminateRunningThread (server 00780910) =====
    // (inst, localId). The frames from the top down to localId's (the lowest one that is not a child thread's call)
    // jump to g_EndPos: they end when control returns to them. localId not on the frame stack from a non-child frame:
    // nothing.
    public static void Scr_TerminateRunningThread(GscInstance inst, uint localId)
    {
        scrVmPub_t vm = inst.gScrVmPub;
        int topThread = vm.function_count;
        int threadIndex = topThread;
        uint threadId = vm.function_frame_start[topThread].localId;
        if (threadId != localId)
        {
            do
            {
                --topThread;
                if (GetChildThreadParent(inst, threadId) == 0)
                    threadIndex = topThread;
                threadId = vm.function_frame_start[topThread].localId;
            }
            while (threadId != localId);
            if (threadIndex < topThread)
                return;
        }
        for (int i = threadIndex, n = threadIndex - topThread + 1; n != 0; --i, --n)
            vm.function_frame_start[i].pos = g_EndPos;
    }

    // ===== t6mp 008f45b0: Scr_TerminateWaitThread (server 007809a0) =====
    // (esi = inst; localId, startLocalId). A thread waiting in the time array: out of it (the time's entry removed when it
    // empties, unless it is the current frame's), its stack terminated from localId.
    public static void Scr_TerminateWaitThread(GscInstance inst, uint localId, uint startLocalId)
    {
        uint time = GetParentLocalId(inst, startLocalId);
        SetThreadRunning(inst, startLocalId);
        uint timeId = Child(inst, FindVariable(inst, inst.gScrVarPub.timeArrayId, time)).u;
        uint stackValue = Child(inst, FindObjectVariable(inst, timeId, startLocalId)).u;
        RemoveObjectVariable(inst, timeId, startLocalId);
        if (ObjNext(inst, timeId) == 0 && time != inst.gScrVarPub.time)
            RemoveVariableByName(inst, inst.gScrVarPub.timeArrayId, time);
        VM_TerminateStack(inst, localId, startLocalId, stackValue);
    }

    // ===== t6mp 008f4660: Scr_CancelWaittill (server 00780aa0) =====
    // (esi = inst, edi = startLocalId). A waittill undone: the thread leaves the notify list of the object it waits on and
    // the pause array (the self's entry removed when it empties).
    public static void Scr_CancelWaittill(GscInstance inst, uint startLocalId)
    {
        uint selfId = ObjNext(inst, startLocalId);
        uint parentId = Child(inst, FindObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId)).u;
        uint notifyListOwnerId = Child(inst, FindObjectVariable(inst, parentId, startLocalId)).u;
        VM_CancelNotify(inst, notifyListOwnerId, startLocalId);
        RemoveObjectVariable(inst, parentId, startLocalId);
        if (ObjNext(inst, parentId) == 0)
            RemoveObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId);
    }

    // ===== t6mp 008f46e0: Scr_TerminateWaittillThread (server 00780b70) =====
    // (esi = inst, edi = startLocalId; localId). A thread waiting for a notify: an endon-terminated one (name 0) takes its
    // stack from OBJECT_STACK; any other leaves the notify list and the pause array (VM_CancelNotifyInternal inlined).
    // Then its stack is terminated from localId.
    public static void Scr_TerminateWaittillThread(GscInstance inst, uint localId, uint startLocalId)
    {
        uint stringValue = GetParentLocalId(inst, startLocalId) & 0xffff;
        uint stackValue;
        if (stringValue == 0)
        {
            stackValue = Child(inst, FindVariable(inst, startLocalId, OBJECT_STACK)).u;
            RemoveVariableByName(inst, startLocalId, OBJECT_STACK);
        }
        else
        {
            uint selfId = ObjNext(inst, startLocalId);
            uint parentId = Child(inst, FindObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId)).u;
            uint notifyListOwnerId = Child(inst, FindObjectVariable(inst, parentId, startLocalId)).u;
            uint notifyListId = Child(inst, FindVariable(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST)).u;
            uint notifyNameListId = Child(inst, FindVariable(inst, notifyListId, stringValue)).u;
            stackValue = Child(inst, FindObjectVariable(inst, notifyNameListId, startLocalId)).u;
            Scr_RemoveThreadNotifyName(inst, startLocalId);
            RemoveObjectVariable(inst, notifyNameListId, startLocalId);
            if (ObjNext(inst, notifyNameListId) == 0)
            {
                RemoveVariableByName(inst, notifyListId, stringValue);
                if (ObjNext(inst, notifyListId) == 0)
                    RemoveVariableByName(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST);
            }
            RemoveObjectVariable(inst, parentId, startLocalId);
            if (ObjNext(inst, parentId) == 0)
                RemoveObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId);
        }
        VM_TerminateStack(inst, localId, startLocalId, stackValue);
    }

    // ===== t6mp (inlined in VM_Notify 008f4be5..): Scr_TerminateThread (server 00780d30) =====
    // The thread localId runs in terminated according to its state (running / waiting for a notify / for a frame).
    public static void Scr_TerminateThread(GscInstance inst, uint localId)
    {
        uint startLocalId = GetStartLocalId(inst, localId);
        switch (GetObjectType(inst, startLocalId))
        {
            case VAR_THREAD:
                Scr_TerminateRunningThread(inst, localId);
                return;
            case VAR_NOTIFY_THREAD:
                Scr_TerminateWaittillThread(inst, localId, startLocalId);
                return;
            case VAR_TIME_THREAD:
                Scr_TerminateWaitThread(inst, localId, startLocalId);
                return;
        }
    }

    // ===== t6mp 008f4850: VM_Notify (server 00780da0) =====
    // (inst, notifyListOwnerId, stringValue, top). On the server, death and disconnect first notify death_or_disconnect;
    // the notify listener hears it. Then each thread on the notify name's list (from the last added), under evaluate:
    //   an endon (the child undefined): the thread leaves the lists, dies, and its running thread is terminated;
    //   a waittill: a waittillmatch compares its match values (kept at the end of its saved stack, VariableValue by
    //   VariableValue from the notify's first parameter, Scr_EvalEquality; an error reports through RuntimeError and
    //   skips the waiter), a mismatch skips it; else the thread moves to the time array (resumes this frame), leaves the
    //   lists, and the notify's parameters (down to the VAR_PRECODEPOS marker) are appended to its saved stack (the
    //   buffer regrown when its memory tree block is too small).
    // A handled waiter restarts the walk from the list's last child.
    public static void VM_Notify(GscInstance inst, uint notifyListOwnerId, uint stringValue, int top)
    {
        if (inst.inst == ScriptInstance.SCRIPTINSTANCE_SERVER)
        {
            GscScrConst scrConst = ScrConst(inst);
            if (stringValue == scrConst["death"])
                VM_Notify(inst, notifyListOwnerId, scrConst["death_or_disconnect"], top);
            else if (stringValue == scrConst["disconnect"])
                VM_Notify(inst, notifyListOwnerId, scrConst["death_or_disconnect"], top);
        }
        inst.gScrVmPub.notifyListeners[0]?.Invoke(notifyListOwnerId, stringValue);
        uint notifyListIndex = FindVariable(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST);
        if (notifyListIndex == 0)
            return;
        uint notifyListId = Child(inst, notifyListIndex).u;
        uint notifyNameListIndex = FindVariable(inst, notifyListId, stringValue);
        if (notifyNameListIndex == 0)
            return;
        uint notifyNameListId = Child(inst, notifyNameListIndex).u;
        AddRefToObject(inst, notifyNameListId);
        inst.gScrVarPub.evaluate = true;
    restart:
        uint index = inst.gScrVarGlob.objectVariableChildren[notifyNameListId].lastChild;
    next:
        if (index == 0)
        {
            RemoveRefToObject(inst, notifyNameListId);
            inst.gScrVarPub.evaluate = false;
            return;
        }
        uint startLocalId = ChildObjectName(inst, index);
        uint selfId = ObjNext(inst, startLocalId);
        uint parentId = Child(inst, FindObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId)).u;
        if (Child(inst, index).type == VAR_UNDEFINED)
        {
            // endon
            Scr_RemoveThreadNotifyName(inst, startLocalId);
            RemoveObjectVariable(inst, notifyNameListId, startLocalId);
            if (ObjNext(inst, notifyNameListId) == 0)
            {
                RemoveVariableByName(inst, notifyListId, stringValue);
                if (ObjNext(inst, notifyListId) == 0)
                    RemoveVariableByName(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST);
            }
            KillNotifiedThread(inst, startLocalId);
            RemoveObjectVariable(inst, parentId, startLocalId);
            if (ObjNext(inst, parentId) == 0)
                RemoveObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId);
            Scr_TerminateThread(inst, selfId);
            goto restart;
        }
        uint stackValue = Child(inst, index).u;
        uint stackPos = VSB_U32(inst, stackValue, VSB_pos);
        XMemory code = CodeMemory(inst);
        bool noParams;
        if (CodeU8(code, stackPos - 1) == GscOp.OP_WaitTillMatch)
        {
            uint matchCount = CodeU8(code, stackPos);
            int size = VSB_U16(inst, stackValue, VSB_size);
            int buf = VSB_buf + (size - (int)matchCount) * 5;
            int param = top;
            while (true)
            {
                if (matchCount == 0)
                    break;
                if (inst.vmValues[param].type == VAR_PRECODEPOS)
                {
                    index = Child(inst, index).prevSibling;
                    goto next;
                }
                --matchCount;
                byte matchType = VSB_U8(inst, stackValue, buf);
                if (matchType == VAR_PRECODEPOS)
                    break;
                var match = new VariableValue(matchType, VSB_U32(inst, stackValue, buf + 1));
                buf += 5;
                AddRefToValue(inst, match.type, match.u);
                var value = inst.vmValues[param];
                AddRefToValue(inst, value.type, value.u);
                Scr_EvalEquality(inst, ref match, ref value);
                if (inst.gScrVarPub.error_message != null)
                {
                    RuntimeError(inst, stackPos, (int)(CodeU8(code, stackPos) - matchCount + 3), inst.gScrVarPub.error_message,
                        inst.gScrVmGlob.dialog_error_message);
                    inst.gScrVarPub.error_message = null;
                    inst.gScrVmGlob.dialog_error_message = null;
                    inst.gScrVarPub.error_index = 0;
                    index = Child(inst, index).prevSibling;
                    goto next;
                }
                if (match.u == 0)
                {
                    index = Child(inst, index).prevSibling;
                    goto next;
                }
                --param;
            }
            VSB_W32(inst, stackValue, VSB_pos, stackPos + 1);
            noParams = true;
        }
        else
        {
            noParams = inst.vmValues[top].type == VAR_PRECODEPOS;
        }
        uint timeId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, inst.gScrVarPub.time));
        uint timeIndex = GetNewObjectVariable(inst, timeId, startLocalId);
        Child(inst, timeIndex).type = VAR_STACK;
        Child(inst, timeIndex).u = stackValue;
        Scr_RemoveThreadNotifyName(inst, startLocalId);
        RemoveObjectVariable(inst, notifyNameListId, startLocalId);
        if (ObjNext(inst, notifyNameListId) == 0)
        {
            RemoveVariableByName(inst, notifyListId, stringValue);
            if (ObjNext(inst, notifyListId) == 0)
                RemoveVariableByName(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST);
        }
        RemoveObjectVariable(inst, parentId, startLocalId);
        if (ObjNext(inst, parentId) == 0)
            RemoveObjectVariable(inst, inst.gScrVarPub.pauseArrayId, selfId);
        SetTimeThread(inst, startLocalId, inst.gScrVarPub.time);
        if (noParams)
            goto restart;
        int oldSize = VSB_U16(inst, stackValue, VSB_size);
        int newSize = oldSize;
        int marker = top;
        do
        {
            --marker;
            ++newSize;
        }
        while (inst.vmValues[marker].type != VAR_PRECODEPOS);
        int bufLen = VSB_U16(inst, stackValue, VSB_bufLen);
        int newBufLen = newSize * 5 + 0x10;
        if (!inst.sl.mt.MT_Realloc(bufLen, newBufLen))
        {
            uint newValue = NodeAddress(inst.sl.mt.MT_Alloc(newBufLen, 1));
            VSB_W16(inst, newValue, VSB_bufLen, (ushort)newBufLen);
            VSB_W32(inst, newValue, VSB_pos, VSB_U32(inst, stackValue, VSB_pos));
            VSB_W32(inst, newValue, VSB_localId, VSB_U32(inst, stackValue, VSB_localId));
            VSB_W32(inst, newValue, VSB_waitTime, VSB_U32(inst, stackValue, VSB_waitTime));
            StackBufferBytes(inst, stackValue, VSB_buf, oldSize * 5).CopyTo(StackBufferBytes(inst, newValue, VSB_buf, oldSize * 5));
            MT_Free(inst, stackValue, bufLen);
            stackValue = newValue;
            Child(inst, timeIndex).u = newValue;
        }
        VSB_W16(inst, stackValue, VSB_size, (ushort)newSize);
        int dst = VSB_buf + oldSize * 5;
        for (int n = newSize - oldSize; n != 0; --n)
        {
            ++marker;
            ref VariableValue param = ref inst.vmValues[marker];
            AddRefToValue(inst, param.type, param.u);
            VSB_W8(inst, stackValue, dst, (byte)param.type);
            VSB_W32(inst, stackValue, dst + 1, param.u);
            dst += 5;
        }
        goto restart;
    }

    // ===== t6mp 008f4eb0: VM_TerminateTime (server 00781c10) =====
    // (esi = inst; timeId). Every thread waiting on a time entry has its stack terminated (Scr_ShutdownSystem).
    public static void VM_TerminateTime(GscInstance inst, uint timeId)
    {
        AddRefToObject(inst, timeId);
        uint index;
        while ((index = inst.gScrVarGlob.objectVariableChildren[timeId].firstChild) != 0)
        {
            uint startLocalId = ChildObjectName(inst, index);
            uint stackValue = Child(inst, index).u;
            RemoveObjectVariable(inst, timeId, startLocalId);
            SetThreadRunning(inst, startLocalId);
            VM_TerminateStack(inst, startLocalId, startLocalId, stackValue);
        }
        RemoveRefToObject(inst, timeId);
    }

    // ===== t6mp 008f9360: VM_Resume (server 00781d50) =====
    // (esi = inst; timeId). starttime = Sys_Milliseconds; every thread of the time entry, first to first again: out of
    // the entry; a realwait with time left (waitTime minus the ms since the last Scr_IncTime) goes to the next frame;
    // else its stack is restored and run (VM_Execute), the thread and the value it left released. Last the entry, the
    // temp variable, and the stack reset.
    public static void VM_Resume(GscInstance inst, uint timeId)
    {
        inst.gScrVmGlob.starttime = Host(inst).Sys_Milliseconds();
        AddRefToObject(inst, timeId);
        inst.gFs.startTop = GscInstance.VM_STACK;
        inst.gThreadCount = 0;
        uint index;
        while ((index = inst.gScrVarGlob.objectVariableChildren[timeId].firstChild) != 0)
        {
            uint startLocalId = ChildObjectName(inst, index);
            uint stackValue = Child(inst, index).u;
            RemoveObjectVariable(inst, timeId, startLocalId);
            int waitTime = (int)VSB_U32(inst, stackValue, VSB_waitTime);
            if (waitTime > 0)
            {
                waitTime += inst.gScrNextElapsedTime - (int)Host(inst).timeGetTime();
                VSB_W32(inst, stackValue, VSB_waitTime, (uint)waitTime);
                if (waitTime > 0)
                {
                    uint time = (inst.gScrVarPub.time + 1) & 0xffffff;
                    uint nextId = GetArray(inst, GetVariable(inst, inst.gScrVarPub.timeArrayId, time));
                    uint nextIndex = GetNewObjectVariable(inst, nextId, startLocalId);
                    Child(inst, nextIndex).type = VAR_STACK;
                    Child(inst, nextIndex).u = stackValue;
                    SetThreadRunning(inst, startLocalId);
                    SetTimeThread(inst, startLocalId, time);
                    continue;
                }
            }
            VM_UnarchiveStack(inst, startLocalId, stackValue);
            uint localId = VM_Execute(inst);
            RemoveRefToObject(inst, localId);
            ref VariableValue value = ref inst.vmValues[GscInstance.VM_STACK + 1];
            RemoveRefToValue(inst, value.type, value.u);
        }
        RemoveRefToObject(inst, timeId);
        ClearVariableValue(inst, inst.gScrVarPub.tempVariable);
        inst.gScrVmPub.top = GscInstance.VM_STACK;
    }

    // ===== t6mp 008f9710: VM_SetTime (server 007826a0) =====
    // (eax = inst). The threads waiting for the current frame resume; the frame's entry is removed.
    public static void VM_SetTime(GscInstance inst)
    {
        if (inst.gScrVarPub.timeArrayId == 0)
            return;
        uint index = FindVariable(inst, inst.gScrVarPub.timeArrayId, inst.gScrVarPub.time);
        if (index == 0)
            return;
        VM_Resume(inst, Child(inst, index).u);
        SafeRemoveVariable(inst, inst.gScrVarPub.timeArrayId, inst.gScrVarPub.time);
    }

    // ===== t6mp ?: VM_CancelNotifyInternal (server 00780110) =====
    // The thread leaves the notify name's list (its name released); the list, then the owner's notify list, removed
    // when they empty.
    public static void VM_CancelNotifyInternal(GscInstance inst, uint notifyListOwnerId, uint startLocalId, uint notifyListId,
        uint notifyNameListId, uint stringValue)
    {
        Scr_RemoveThreadNotifyName(inst, startLocalId);
        RemoveObjectVariable(inst, notifyNameListId, startLocalId);
        if (ObjNext(inst, notifyNameListId) != 0)
            return;
        RemoveVariableByName(inst, notifyListId, stringValue);
        if (ObjNext(inst, notifyListId) != 0)
            return;
        RemoveVariableByName(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST);
    }

    // ===== t6mp 0058a4e0: VM_CancelNotify (server 007801c0) =====
    // (inst, notifyListOwnerId, startLocalId). The waiting thread's notify name (its w >> 8, as u16) locates its lists.
    public static void VM_CancelNotify(GscInstance inst, uint notifyListOwnerId, uint startLocalId)
    {
        uint notifyListId = Child(inst, FindVariable(inst, notifyListOwnerId, OBJECT_NOTIFY_LIST)).u;
        uint stringValue = GetParentLocalId(inst, startLocalId) & 0xffff;
        uint notifyNameListId = Child(inst, FindVariable(inst, notifyListId, stringValue)).u;
        VM_CancelNotifyInternal(inst, notifyListOwnerId, startLocalId, notifyListId, notifyNameListId, stringValue);
    }
}
