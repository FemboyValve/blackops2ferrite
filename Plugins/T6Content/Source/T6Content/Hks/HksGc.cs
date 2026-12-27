using GCo = T6.Content.Hks.HL.HksGarbageCollector;
using GS = T6.Content.Hks.HL.global_State;
using LS = T6.Content.Hks.HL.lua_State;
using RS = T6.Content.Hks.HL.HksGCResumeState;

namespace T6.Content.Hks;

// ============================================================================
// HavokScript garbage collector: hks::GarbageCollector as linked into t6mp.exe. 1:1 C# transcription of the
// BlackOps2 reconstruction's Game/Client/Executable/modules/hks_pc/hks_gc.cpp (unit S6-GC), plus
// GarbageCollector::freeEmergencyMemoryReserve (005cab10), which the reference keeps in hks_heap.cpp
// (T6HksPortContract.md, "Decisions": it belongs to the GC unit). Every banner names the t6mp function; names are the
// reference's (the Xbox 360 prototype's where it has them, "desc" otherwise).
//
// Shape of the collector (all read from 004bd870):
//   * increment() is ONE resumable pass over states 0..6 (switch with fall-through), not one state per call. It runs
//     under a setjmp; the work budget `debt` (gc+4) is charged by every mark/sweep action, and yield() (00654ee0)
//     longjmps out of the pass when debt < debtLimit (gc+0) or when the mark recursion depth (starting at 200,
//     unsigned) wraps. Progress survives in the grey stack (0x14-byte resume records), in the sweep cursor
//     (g+0x24), the intern-list cursor (gc+0xd0) and the userdata cursor (gc+0xd8).
//   * debtLimit is 1 for an incremental step and 0x80000000 for a full collection (stepNonIncremental / the
//     allocation-failure path), so a full collection never yields on debt.
//   * Strings are not in rootgc; processInternList frees them from the string table. Userdata are not in rootgc
//     either; the finalizer thread (luaWrapper_finalizeUserdata) walks g->udataList, calls __gc and frees.
//
// Port of setjmp/longjmp: yield() throws HksGcYield, which only hksC_increment catches (the setjmp is there). As in
// retail, all progress lives in VM memory, so discarding the C# frames between the two is exactly the longjmp. The
// jmp_buf gc+0x40 points at is a 0x40-byte x86 jmp_buf on the emulated C stack (only its address is observable:
// increment tests it against 0, luaWrapper_finalizeUserdata against -1). A Lua error (HksThrow, e.g.
// OutOfMemoryError from a grey-stack growth) escapes increment WITHOUT clearing gc+0x40, as retail's longjmp to the
// state's error handler does.
//
// Arithmetic: debt/cost words are signed 32-bit and wrap as x86 does (the project is compiled unchecked; a full
// collection can run debt past int.MinValue); addresses are uint.
//
// Verification (T6ContentTests hks-gc trace --dump): every GC operation of the scripted scenario (443 incremental
// steps across three cycles with barriers, back barriers, weak tables and __gc userdata, two full collections,
// lua_close) was replayed on the reference C++ collector with LUI_Main mapped at the same address in an x86 process;
// the resulting heaps are byte-identical. Against t6mp directly: increment 004bd870 (state and grey-record jump
// tables), finalizeUserdataWorker 005e3f40, finalizeUserdata 00547460, createFinalizerState 005a5ad0,
// freeEmergencyMemoryReserve 005cab10, markGreyStack 00678f80 and the CRT qsort 00a730f0 / 00a73060 were read from
// the disassembly and match the transcription.
// ============================================================================

/// <summary>hks::GarbageCollector::yield's longjmp (t6mp 00654ee0) to increment's setjmp (004bd870).</summary>
internal sealed class HksGcYield() : Exception("hks::GarbageCollector::yield (longjmp to increment)");

internal static partial class Hks
{
    // t6mp addresses of the functions this unit stores as pointers.
    public const uint T6_hks_luaWrapper_finalizeUserdata = 0x005da000;
    public const uint T6_hks_qsort = 0x00a730f0;                      // the statically linked CRT qsort
    public const uint T6_hks_gc_cmp00959f10 = 0x00959f10;
    public const uint T6_hks_CodeGenerator_markMethods = 0x004b2aa0;

    static int gcNativesRegistered_;

    // Registers the C function the finalizer thread holds (luaWrapper_finalizeUserdata 005da000). Idempotent.
    static void RegisterGcNatives()
    {
        if (Interlocked.Exchange(ref gcNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_hks_luaWrapper_finalizeUserdata, hks_luaWrapper_finalizeUserdata,
                            "&GarbageCollector::luaWrapper_finalizeUserdata");
    }

    // The inline accounting every allocation site repeats (totalbytes += n; peakbytes = max(peakbytes, totalbytes)).
    static void hks_gc_account(uint g, int size)
    {
        var m = M;
        uint t = m.U32(g + GS.totalbytes) + (uint)size;
        m.W32(g + GS.totalbytes, t);
        uint peak = m.U32(g + GS.peakbytes);
        if (t < peak)
            t = peak;
        m.W32(g + GS.peakbytes, t);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00654ee0: hks::GarbageCollector::yield (prototype 828b3b58; same body: rotate the marked-thread list so the
    // thread markStateStacks was scanning goes to the tail, then longjmp(gc+0x40, 1)).
    // ---------------------------------------------------------------------------
    static void hks_gc_yield(uint gc)
    {
        var m = M;
        uint cur = m.U32(gc + GCo.grayThreadCur);
        if (cur != 0)
        {
            if (cur != m.U32(gc + GCo.grayThreadTail))
            {
                uint head = m.U32(gc + GCo.grayThreadHead);
                m.W32(gc + GCo.grayThreadHead, m.U32(cur + LS.grayNext));
                m.W32(cur + LS.grayNext, 0u);
                m.W32(m.U32(gc + GCo.grayThreadTail) + LS.grayNext, head);
                m.W32(gc + GCo.grayThreadTail, m.U32(gc + GCo.grayThreadCur));
            }
            m.W32(gc + GCo.grayThreadCur, 0u);
        }
        throw new HksGcYield();
    }

    // The grey-stack push every mark function inlines (0041b341..0041b3f8 and the identical blocks in 00637e80 /
    // 006bbb20 / 006cf7f0 / 00541600 / 0061f410 / 007070e0 / 00631810): ++grayTop; grow by 0x20 records when it
    // reaches the capacity (alloc, OutOfMemoryError retry, category 0x17, copy, free old). Returns the record address.
    static uint hks_gc_greyPush(uint gc)
    {
        var m = M;
        int top = m.I32(gc + GCo.grayTop);
        int cap = m.I32(gc + GCo.grayCap);
        m.W32(gc + GCo.grayTop, top + 1);
        if (top + 1 >= cap)
        {
            int bytes = (cap * 5 + 0xa0) * 4;
            uint p;
            uint g;
            for (; ; )
            {
                g = m.U32(gc + GCo.g);
                p = hks_gAlloc(g, 0, 0, (uint)bytes);
                if (p != 0)
                    break;
                hksM_outOfMemory(m.U32(gc + GCo.L), (uint)bytes);
            }
            hksM_countAlloc(0x17, bytes);
            hks_gc_account(g, bytes);
            m.Copy(p, m.U32(gc + GCo.grayStack), cap * 0x14);
            {
                uint old = m.U32(gc + GCo.grayStack);
                uint lg = L_G(m.U32(gc + GCo.L));
                hksM_countFree(0x17, cap * 0x14);
                m.W32(lg + GS.totalbytes, m.U32(lg + GS.totalbytes) - (uint)(cap * 0x14));
                hks_gAlloc(lg, old, (uint)(cap * 0x14), 0);
            }
            m.W32(gc + GCo.grayCap, m.I32(gc + GCo.grayCap) + 0x20);
            m.W32(gc + GCo.grayStack, p);
        }
        return m.U32(gc + GCo.grayStack) + (uint)(top + 1) * 0x14;
    }

    static uint hks_gc_greyTopRecord(uint gc)
    {
        var m = M;
        return m.U32(gc + GCo.grayStack) + (uint)m.I32(gc + GCo.grayTop) * 0x14;
    }

    // ---------------------------------------------------------------------------
    // t6mp 007070e0: hks::GarbageCollector::markTRegister (prototype 828f61a8; the value is passed by value, tag then
    // payload). Strings are marked in place (fixed strings never); userdata is the markUserdata body inlined (same
    // push, env mark, debt/depth yields, pop, metatable mark), called here.
    // ---------------------------------------------------------------------------
    static void hks_gc_markTRegister(uint gc, uint t, uint v, uint depth)
    {
        switch (t & 0xf)
        {
            case HKS_TSTRING:
            {
                var m = M;
                if ((m.U32(v + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
                {
                    uint old = m.U32(v + HL.HksString.gch);
                    m.W32(v + HL.HksString.gch, old | 1);
                    if ((old & 1) == 0)
                    {
                        int d = m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark);
                        if (d < m.I32(gc + GCo.debtLimit))
                            hks_gc_yield(gc);
                        m.W32(gc + GCo.debt, d);
                    }
                }
                return;
            }
            case HKS_TTABLE:
                hks_gc_markTable(gc, v, 0, depth);
                return;
            case HKS_TUSERDATA:
                hks_gc_markUserdata(gc, v, 0, depth);
                return;
            case HKS_TTHREAD:
                hks_gc_markState(gc, v, 0, depth);
                return;
            case HKS_TIFUNCTION:
                hks_gc_markClosure(gc, v, 0, depth);
                return;
            case HKS_TCFUNCTION:
                hks_gc_markCClosure(gc, v, 0, depth);
                return;
            default:
                return;
        }
    }

    // t6mp 0061f410: hks::GarbageCollector::markTObject (prototype 828f3c48). The same switch as markTRegister
    // (007070e0) over the HksObject at address o.
    static void hks_gc_markTObject(uint gc, uint o, uint depth)
    {
        var m = M;
        hks_gc_markTRegister(gc, m.U32(o + HL.HksObject.t), m.U32(o + HL.HksObject.v), depth);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005e7950: hks::GarbageCollector::pushWeakTable (prototype 828eed50): a 12-byte node {mode, table, next}
    // (category 0x18) at the head of gc+0x7c, weakCount++.
    // ---------------------------------------------------------------------------
    static void hks_gc_pushWeakTable(uint gc, uint t, uint mode)
    {
        var m = M;
        uint n;
        uint g;
        for (; ; )
        {
            g = m.U32(gc + GCo.g);
            n = hks_gAlloc(g, 0, 0, 0xc);
            if (n != 0)
                break;
            hksM_outOfMemory(m.U32(gc + GCo.L), 0xc);
        }
        hksM_countAlloc(0x18, 0xc);
        hks_gc_account(g, 0xc);
        m.W32(n + HL.HksGCWeakNode.table, t);
        m.W32(n + HL.HksGCWeakNode.mode, mode);
        m.W32(n + HL.HksGCWeakNode.next, m.U32(gc + GCo.weakTables));
        m.W32(gc + GCo.weakCount, m.I32(gc + GCo.weakCount) + 1);
        m.W32(gc + GCo.weakTables, n);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005adb00: hks::GarbageCollector::markWeakTable (prototype 828f6480). Resumes from the record's array index
    // (i8) and node index (ic); a weak side is still traversed for strings (strings are never cleared from weak
    // tables).
    // ---------------------------------------------------------------------------
    static void hks_gc_markWeakTable(uint gc, uint t, uint e, uint depth)
    {
        var m = M;
        uint n = m.U32(t + HL.HksTable.sizearray);
        uint mode = (uint)m.I32(e + RS.i10);
        bool strongValues = ((~mode) & 1) != 0;
        bool strongKeys = ((~(mode >> 1)) & 1) != 0;
        uint i = (uint)m.I32(e + RS.i8);
        for (; i < n;)
        {
            uint a = m.U32(t + HL.HksTable.array) + i * 8;
            uint at = m.U32(a + HL.HksObject.t);
            if (strongValues || (at & 0xf) == HKS_TSTRING)
                hks_gc_markTRegister(gc, at, m.U32(a + HL.HksObject.v), depth - 1);
            i++;
            e = hks_gc_greyTopRecord(gc);
            m.W32(e + RS.i8, (int)i);
        }
        i = (uint)m.I32(e + RS.ic);
        uint cnt = (uint)m.I32(t + HL.HksTable.hashmask) + 1;
        uint node = m.U32(t + HL.HksTable.node);
        if (i < cnt)
        {
            uint nd = node + i * (uint)HL.HksNode.Size;
            do
            {
                uint keyT = m.U32(nd + HL.HksNode.key + HL.HksObject.t);
                uint kt = keyT & 0xf;
                if (kt != 0)
                {
                    if (strongKeys || kt == HKS_TSTRING)
                        hks_gc_markTRegister(gc, keyT, m.U32(nd + HL.HksNode.key + HL.HksObject.v), depth - 1);
                    uint valT = m.U32(nd + HL.HksNode.val + HL.HksObject.t);
                    if (strongValues || (valT & 0xf) == HKS_TSTRING)
                        hks_gc_markTRegister(gc, valT, m.U32(nd + HL.HksNode.val + HL.HksObject.v), depth - 1);
                }
                i++;
                nd += (uint)HL.HksNode.Size;
                m.W32(hks_gc_greyTopRecord(gc) + RS.ic, (int)i);
            } while (i < cnt);
        }
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00637e80: hks::GarbageCollector::markTable (prototype 828f65c8). First visit: read __mode from the
    // metatable ('k' -> 2, 'v' -> 1), push the record {5, t, 0, 0, mode}, register a weak table, mark, mark the
    // metatable, charge costMark, yield on debt or on depth wrap. Then the weak traversal, or the strong one resuming
    // from i8 (array) / ic (node).
    // ---------------------------------------------------------------------------
    static void hks_gc_markTable(uint gc, uint t, uint e, uint depth)
    {
        var m = M;
        uint i;
        uint n;
        if (e == 0)
        {
            uint mode = 0;
            if ((m.U32(t + HL.HksTable.gch) & 1) != 0)
                return;
            if (m.U32(t + HL.HksTable.metatable) != 0)
            {
                uint g = L_G(m.U32(gc + GCo.L));
                HksObject mo = hksH_getstr(m.U32(t + HL.HksTable.metatable), HKS_TSTRING,
                                           m.U32(g + GS.tmname + HKS_TM_MODE * 4));
                if ((mo.t & 0xf) == HKS_TSTRING)
                {
                    uint len = m.U32(mo.v + HL.HksString.lenflags) & 0x3fffffffu;
                    for (uint k = 0; k < len; ++k)
                    {
                        byte c = m.U8(mo.v + HL.HksString.data + k);
                        if (c == (byte)'k')
                            mode |= 2;
                        else if (c == (byte)'v')
                            mode |= 1;
                    }
                }
            }
            e = hks_gc_greyPush(gc);
            m.W32(e + RS.type, (int)HKS_TTABLE);
            m.W32(e + RS.obj, t);
            m.W32(e + RS.i8, 0);
            m.W32(e + RS.ic, 0);
            m.W32(e + RS.i10, (int)mode);
            if (mode != 0)
                hks_gc_pushWeakTable(gc, t, mode);
            m.W32(t + HL.HksTable.gch, m.U32(t + HL.HksTable.gch) | 1);
            if (m.U32(t + HL.HksTable.metatable) != 0)
            {
                hks_gc_markTable(gc, m.U32(t + HL.HksTable.metatable), 0, depth - 1);
                e = hks_gc_greyTopRecord(gc);
            }
            int d = m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark);
            if (d < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            m.W32(gc + GCo.debt, d);
            if (depth > 200)
                hks_gc_yield(gc);
            if (mode != 0)
            {
                hks_gc_markWeakTable(gc, t, e, depth - 1);
                return;
            }
        }
        else
        {
            t = m.U32(e + RS.obj);
            if (m.I32(e + RS.i10) != 0)
            {
                hks_gc_markWeakTable(gc, t, e, depth - 1);
                return;
            }
        }
        n = m.U32(t + HL.HksTable.sizearray);
        for (i = (uint)m.I32(e + RS.i8); i < n;)
        {
            uint a = m.U32(t + HL.HksTable.array) + i * 8;
            hks_gc_markTRegister(gc, m.U32(a + HL.HksObject.t), m.U32(a + HL.HksObject.v), depth - 1);
            i++;
            e = hks_gc_greyTopRecord(gc);
            m.W32(e + RS.i8, (int)i);
        }
        {
            uint cnt = (uint)m.I32(t + HL.HksTable.hashmask) + 1;
            uint nodes = m.U32(t + HL.HksTable.node);
            i = (uint)m.I32(e + RS.ic);
            if (i < cnt)
            {
                uint nd = nodes + i * (uint)HL.HksNode.Size;
                do
                {
                    uint keyT = m.U32(nd + HL.HksNode.key + HL.HksObject.t);
                    if ((keyT & 0xf) != 0)
                    {
                        hks_gc_markTRegister(gc, keyT, m.U32(nd + HL.HksNode.key + HL.HksObject.v), depth - 1);
                        hks_gc_markTRegister(gc, m.U32(nd + HL.HksNode.val + HL.HksObject.t),
                                             m.U32(nd + HL.HksNode.val + HL.HksObject.v), depth - 1);
                    }
                    i++;
                    nd += (uint)HL.HksNode.Size;
                    m.W32(hks_gc_greyTopRecord(gc) + RS.ic, (int)i);
                } while (i < cnt);
            }
        }
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006bbb20: hks::GarbageCollector::markUserdata (prototype 828f1a80). Record {7, u}; env (+4) is marked
    // before the yields, the metatable (+8) after the record is popped.
    // ---------------------------------------------------------------------------
    static void hks_gc_markUserdata(uint gc, uint u, uint e, uint depth)
    {
        var m = M;
        if (e == 0)
        {
            if ((m.U32(u + HL.HksUserData.gch) & 1) != 0)
                return;
            e = hks_gc_greyPush(gc);
            m.W32(e + RS.type, (int)HKS_TUSERDATA);
            m.W32(e + RS.obj, u);
            m.W32(u + HL.HksUserData.gch, m.U32(u + HL.HksUserData.gch) | 1);
            m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark));
            if (m.U32(u + HL.HksUserData.env) != 0)
                hks_gc_markTable(gc, m.U32(u + HL.HksUserData.env), 0, depth - 1);
            if (m.I32(gc + GCo.debt) < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            if (depth >= 0xc9)
                hks_gc_yield(gc);
        }
        else
        {
            u = m.U32(e + RS.obj);
        }
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
        if (m.U32(u + HL.HksUserData.metatable) != 0)
            hks_gc_markTable(gc, m.U32(u + HL.HksUserData.metatable), 0, depth - 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0052f3a0: hks::GarbageCollector::markMethod (prototype 828b3bb0; same order: the proto, debug source/name,
    // locvar names, upvalue names, string constants, then the child protos recursively). Returns the number of
    // objects it marked, which markClosure multiplies by costMark.
    // ---------------------------------------------------------------------------
    static int hks_gc_markMethod(uint p)
    {
        var m = M;
        int n = 1;
        uint i;
        m.W32(p + HL.HksProto.gch, m.U32(p + HL.HksProto.gch) | 1);
        uint d = m.U32(p + HL.HksProto.debug);
        if (d != 0)
        {
            uint s = m.U32(d + HL.HksProtoDebug.source);
            if (s != 0)
            {
                hks_gc_markStringInPlace(s);
                n = 2;
            }
            s = m.U32(d + HL.HksProtoDebug.name);
            if (s != 0)
            {
                hks_gc_markStringInPlace(s);
                n++;
            }
            // locvars: 12-byte records {HksString *name; int startpc; int endpc} (hks_types.h, anonymous struct).
            for (i = 0; i < (uint)m.I32(d + HL.HksProtoDebug.sizelocvars); ++i)
                hks_gc_markStringInPlace(m.U32(m.U32(d + HL.HksProtoDebug.locvars) + i * 12));
            int nloc = m.I32(d + HL.HksProtoDebug.sizelocvars);
            for (i = 0; i < (uint)m.I32(d + HL.HksProtoDebug.sizeupvalnames); ++i)
                hks_gc_markStringInPlace(m.U32(m.U32(d + HL.HksProtoDebug.upvalnames) + i * 4));
            n = n + nloc + m.I32(d + HL.HksProtoDebug.sizeupvalnames);
        }
        for (i = 0; i < (uint)m.I32(p + HL.HksProto.sizek); ++i)
        {
            uint k = m.U32(p + HL.HksProto.k) + i * 8;
            if ((m.U32(k + HL.HksObject.t) & 0xf) == HKS_TSTRING)
            {
                hks_gc_markStringInPlace(m.U32(k + HL.HksObject.v));
                n++;
            }
        }
        for (i = 0; i < (uint)m.I32(p + HL.HksProto.sizep); ++i)
            n += hks_gc_markMethod(m.U32(m.U32(p + HL.HksProto.p) + i * 4));
        return n;
    }

    // `if ((s->lenflags & HKS_STR_FIXED) == 0) s->gch |= 1;` (the in-place string mark markMethod / markState /
    // markCClosure repeat).
    static void hks_gc_markStringInPlace(uint s)
    {
        var m = M;
        if ((m.U32(s + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
            m.W32(s + HL.HksString.gch, m.U32(s + HL.HksString.gch) | 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006cf7f0: hks::GarbageCollector::markClosure (prototype 828f1c68). Record {9, cl, i8}: i8 = -2 before the
    // env mark, -1 after it, then the number of upvalues still to visit (walked from the last one down). Each upvalue
    // is marked in place and the value it points at is marked with depth - 2. The proto is marked with markMethod
    // after the record is popped. (The reference's gotos env / count / upvals are the three entry stages below.)
    // ---------------------------------------------------------------------------
    static void hks_gc_markClosure(uint gc, uint cl, uint e, uint depth)
    {
        var m = M;
        int i = 0;
        int stage;   // 0 env, 1 count, 2 upvals
        if (e == 0)
        {
            if ((m.U32(cl + HL.HksLClosure.gch) & 1) != 0)
                return;
            e = hks_gc_greyPush(gc);
            m.W32(e + RS.type, (int)HKS_TIFUNCTION);
            m.W32(e + RS.obj, cl);
            m.W32(e + RS.i8, -2);
            m.W32(cl + HL.HksLClosure.gch, m.U32(cl + HL.HksLClosure.gch) | 1);
            int d = m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark);
            if (d < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            m.W32(gc + GCo.debt, d);
            if (depth > 200)
                hks_gc_yield(gc);
            stage = 0;
        }
        else
        {
            i = m.I32(e + RS.i8);
            cl = m.U32(e + RS.obj);
            stage = i == -2 ? 0 : i != -1 ? 2 : 1;
        }
        if (stage == 0)
        {
            m.W32(e + RS.i8, -1);
            if (m.U32(cl + HL.HksLClosure.env) != 0)
            {
                hks_gc_markTable(gc, m.U32(cl + HL.HksLClosure.env), 0, depth - 1);
                e = hks_gc_greyTopRecord(gc);
            }
            stage = 1;
        }
        if (stage == 1)
        {
            i = m.U16(m.U32(cl + HL.HksLClosure.p) + HL.HksProto.nups);
            m.W32(e + RS.i8, i);
        }
        while (i > 0)
        {
            i--;
            m.W32(e + RS.i8, i);
            uint uv = m.U32(cl + HL.HksLClosure.upvals + (uint)i * 4);
            if (uv != 0)
            {
                m.W32(uv + HL.HksUpVal.gch, m.U32(uv + HL.HksUpVal.gch) | 1);
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark));
                hks_gc_markTObject(gc, m.U32(uv + HL.HksUpVal.v), depth - 2);
                e = hks_gc_greyTopRecord(gc);
            }
        }
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
        uint p = m.U32(cl + HL.HksLClosure.p);
        if ((m.U32(p + HL.HksProto.gch) & 1) == 0)
        {
            int n = hks_gc_markMethod(p);
            m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark) * n);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00541600: hks::GarbageCollector::markCClosure (prototype 828f1f20). Record {10, cl, i8 = remaining
    // upvalues (signed short count)}; the debug name is marked in place, the env after the record is popped.
    // ---------------------------------------------------------------------------
    static void hks_gc_markCClosure(uint gc, uint cl, uint e, uint depth)
    {
        var m = M;
        int n;
        if (e == 0)
        {
            if ((m.U32(cl + HL.HksCClosure.gch) & 1) != 0)
                return;
            n = m.I16(cl + HL.HksCClosure.nupvalues);
            e = hks_gc_greyPush(gc);
            m.W32(e + RS.type, (int)HKS_TCFUNCTION);
            m.W32(e + RS.obj, cl);
            m.W32(e + RS.i8, n);
            m.W32(cl + HL.HksCClosure.gch, m.U32(cl + HL.HksCClosure.gch) | 1);
            int d = m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark);
            if (d < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            m.W32(gc + GCo.debt, d);
            if (depth >= 0xc9)
                hks_gc_yield(gc);
        }
        else
        {
            cl = m.U32(e + RS.obj);
            n = m.I32(e + RS.i8);
        }
        while (n > 0)
        {
            n--;
            m.W32(e + RS.i8, n);
            hks_gc_markTObject(gc, cl + HL.HksCClosure.upvalue + (uint)n * 8, depth - 1);
            e = hks_gc_greyTopRecord(gc);
        }
        uint debugName = m.U32(cl + HL.HksCClosure.debugName);
        if (debugName != 0 && (m.U32(debugName + HL.HksString.lenflags) & HKS_STR_FIXED) == 0)
            m.W32(debugName + HL.HksString.gch, m.U32(debugName + HL.HksString.gch) | 1);
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
        if (m.U32(cl + HL.HksCClosure.env) != 0)
            hks_gc_markTable(gc, m.U32(cl + HL.HksCClosure.env), 0, depth - 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0041b320: hks::GarbageCollector::markState (prototype 828f5680). Record {8, L1, i8 = stage, ic = next open
    // upvalue}. First visit also marks the name, appends L1 to the marked-thread list (gc+0x8c/+0x90 through L1+0x5c;
    // markStateStacks scans their stacks in the atomic phase). Stages: 0 open upvalues, 1 globals, 2 registry (main
    // thread only), 3/4/5 the finalizer thread (main thread only). (The reference's switch fall-through is the stage
    // chain below.)
    // ---------------------------------------------------------------------------
    static void hks_gc_markState(uint gc, uint L1, uint e, uint depth)
    {
        var m = M;
        if (e == 0)
        {
            if ((m.U32(L1 + LS.gch) & 1) != 0)
                return;
            e = hks_gc_greyPush(gc);
            m.W32(e + RS.type, (int)HKS_TTHREAD);
            m.W32(e + RS.obj, L1);
            m.W32(e + RS.i8, 0);
            m.W32(e + RS.ic, m.U32(L1 + LS.openupval));
            m.W32(L1 + LS.gch, m.U32(L1 + LS.gch) | 1);
            m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark));
            uint name = m.U32(L1 + LS.name);
            if (name != 0)
            {
                hks_gc_markStringInPlace(name);
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark));
            }
            m.W32(L1 + LS.grayNext, 0u);
            if (m.U32(gc + GCo.grayThreadHead) != 0)
                m.W32(m.U32(gc + GCo.grayThreadTail) + LS.grayNext, L1);
            else
                m.W32(gc + GCo.grayThreadHead, L1);
            m.W32(gc + GCo.grayThreadTail, L1);
            if (m.I32(gc + GCo.debt) < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            if (depth > 200)
                hks_gc_yield(gc);
        }
        else
        {
            L1 = m.U32(e + RS.obj);
        }
        int stage = m.I32(e + RS.i8);
        if (stage < 0 || stage > 5)
            return;   // default: return (no pop)
        if (stage == 0)
        {
            uint uv = (uint)m.I32(e + RS.ic);
            while (uv != 0)
            {
                m.W32(uv + HL.HksUpVal.gch, m.U32(uv + HL.HksUpVal.gch) | 1);
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costMark));
                hks_gc_markTObject(gc, m.U32(uv + HL.HksUpVal.v), depth - 2);
                uv = m.U32(uv + HL.HksUpVal.nextOpen);
                e = hks_gc_greyTopRecord(gc);
                m.W32(e + RS.ic, uv);
            }
            m.W32(e + RS.i8, 1);
            stage = 1;
        }
        if (stage == 1)
        {
            m.W32(e + RS.i8, 2);
            hks_gc_markTable(gc, m.U32(L1 + LS.gt + HL.HksObject.v), 0, depth - 1);
            e = hks_gc_greyTopRecord(gc);
            stage = 2;
        }
        if (stage == 2)
        {
            uint g = L_G(L1);
            if (m.U32(g + GS.mainthread2) != L1)
                goto pop;
            m.W32(e + RS.i8, 3);
            hks_gc_markTable(gc, m.U32(g + GS.registry + HL.HksObject.v), 0, depth - 1);
            e = hks_gc_greyTopRecord(gc);
            stage = 3;
        }
        if (stage == 3)
        {
            m.W32(e + RS.i8, 4);
            e = hks_gc_greyTopRecord(gc);
            stage = 4;
        }
        if (stage == 4)
            m.W32(e + RS.i8, 5);
        if (m.U32(gc + GCo.finalizerState) != 0)
            hks_gc_markState(gc, m.U32(gc + GCo.finalizerState), 0, depth);
    pop:
        m.W32(gc + GCo.grayTop, m.I32(gc + GCo.grayTop) - 1);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00678f80: hks::GarbageCollector::markGreyStack (prototype 828f6970). Re-traverses what the write barriers
    // queued: the barrier list (gc+0x64, newest first, mark bit cleared so markTObject walks it again), then the table
    // back-barrier list (gc+0x70) after qsort (00a730f0) with t6mp's comparator 00959f10, which subtracts the two
    // ELEMENT ADDRESSES (not the table pointers they hold); duplicates adjacent after the sort are skipped.
    // ---------------------------------------------------------------------------
    static int hks_gc_cmp00959f10(uint a, uint b) => (int)(a - b);

    static void hks_gc_markGreyStack(uint gc, uint depth)
    {
        var m = M;
        uint @base = m.U32(gc + GCo.barrierList);
        if (@base != 0)
        {
            uint p = @base + (uint)(m.I32(gc + GCo.barrierCount) - 1) * 8;
            while (p >= @base)
            {
                uint ot = m.U32(p + HL.HksObject.t);
                uint h = m.U32(p + HL.HksObject.v);
                m.W32(h + HL.HksGCHeader.gch, m.U32(h + HL.HksGCHeader.gch) & ~1u);
                m.W32(gc + GCo.barrierCount, m.I32(gc + GCo.barrierCount) - 1);
                p -= 8;
                hks_gc_markTRegister(gc, ot, h, depth - 1);   // markTObject of the local copy {ot, h} (0061f410)
                @base = m.U32(gc + GCo.barrierList);
            }
        }
        if (m.U32(gc + GCo.tableList) != 0 && m.I32(gc + GCo.tableListCap) != 0)
        {
            hks_qsort(m.U32(gc + GCo.tableList), (uint)m.I32(gc + GCo.tableListCount), 4, hks_gc_cmp00959f10);
            uint p = m.U32(gc + GCo.tableList) + (uint)(m.I32(gc + GCo.tableListCount) - 1) * 4;
            while (p >= m.U32(gc + GCo.tableList))
            {
                uint t = m.U32(p);
                uint lo = m.U32(gc + GCo.tableList);
                do
                {
                    m.W32(gc + GCo.tableListCount, m.I32(gc + GCo.tableListCount) - 1);
                    p -= 4;
                } while (p >= lo && m.U32(p) == t);
                m.W32(t + HL.HksTable.gch, m.U32(t + HL.HksTable.gch) & ~1u);
                hks_gc_markTable(gc, t, 0, depth - 1);
            }
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00a730f0: qsort, the CRT's (statically linked; read from the disassembly: the median-of-three partition
    // with CUTOFF 8, shortsort 00a73060, the explicit 30-entry lo/hi stack at ebp-0x88 / ebp-0x100, byte-wise swaps).
    // Transcribed rather than replaced because markGreyStack's comparator (00959f10) compares ELEMENT ADDRESSES, so
    // the result is whatever this algorithm does with them. comp receives element addresses. The invalid-parameter
    // path (base 0 with num != 0, width 0, comp 0: errno EINVAL + _invalid_parameter) cannot be reached from the GC
    // (it tests the list and its capacity first) and is a loud trap.
    // ---------------------------------------------------------------------------
    internal static void hks_qsort(uint @base, uint num, uint width, Func<uint, uint, int> comp)
    {
        if ((@base == 0 && num != 0) || width == 0)
            throw new HksTrapException(T6_hks_qsort, "qsort invalid parameter");
        if (num < 2)
            return;
        var lostk = new uint[30];
        var histk = new uint[30];
        int stkptr = 0;
        uint lo = @base;
        uint hi = @base + (num - 1) * width;
        for (; ; )
        {
            uint size = (hi - lo) / width + 1;
            if (size <= 8)
            {
                hks_qsort_shortsort(lo, hi, width, comp);
            }
            else
            {
                uint mid = lo + (size / 2) * width;
                if (comp(lo, mid) > 0)
                    hks_qsort_swap(lo, mid, width);
                if (comp(lo, hi) > 0)
                    hks_qsort_swap(lo, hi, width);
                if (comp(mid, hi) > 0)
                    hks_qsort_swap(mid, hi, width);
                uint loguy = lo;
                uint higuy = hi;
                for (; ; )
                {
                    if (mid > loguy)
                    {
                        do
                        {
                            loguy += width;
                        } while (loguy < mid && comp(loguy, mid) <= 0);
                    }
                    if (mid <= loguy)
                    {
                        do
                        {
                            loguy += width;
                        } while (loguy <= hi && comp(loguy, mid) <= 0);
                    }
                    do
                    {
                        higuy -= width;
                    } while (higuy > mid && comp(higuy, mid) > 0);
                    if (higuy < loguy)
                        break;
                    hks_qsort_swap(loguy, higuy, width);
                    if (mid == higuy)
                        mid = loguy;
                }
                higuy += width;
                if (mid < higuy)
                {
                    do
                    {
                        higuy -= width;
                    } while (higuy > mid && comp(higuy, mid) == 0);
                }
                if (mid >= higuy)
                {
                    do
                    {
                        higuy -= width;
                    } while (higuy > lo && comp(higuy, mid) == 0);
                }
                if ((int)(higuy - lo) >= (int)(hi - loguy))
                {
                    if (lo < higuy)
                    {
                        lostk[stkptr] = lo;
                        histk[stkptr] = higuy;
                        ++stkptr;
                    }
                    if (loguy < hi)
                    {
                        lo = loguy;
                        continue;
                    }
                }
                else
                {
                    if (loguy < hi)
                    {
                        lostk[stkptr] = loguy;
                        histk[stkptr] = hi;
                        ++stkptr;
                    }
                    if (lo < higuy)
                    {
                        hi = higuy;
                        continue;
                    }
                }
            }
            --stkptr;
            if (stkptr < 0)
                return;
            lo = lostk[stkptr];
            hi = histk[stkptr];
        }
    }

    // t6mp 00a73060: the CRT qsort's shortsort (selection of the maximum, swapped to the end).
    static void hks_qsort_shortsort(uint lo, uint hi, uint width, Func<uint, uint, int> comp)
    {
        while (hi > lo)
        {
            uint max = lo;
            for (uint p = lo + width; p <= hi; p += width)
            {
                if (comp(p, max) > 0)
                    max = p;
            }
            hks_qsort_swap(max, hi, width);
            hi -= width;
        }
    }

    // The CRT qsort's byte-wise swap (skipped when a == b).
    static void hks_qsort_swap(uint a, uint b, uint width)
    {
        if (a == b)
            return;
        var m = M;
        for (uint k = 0; k < width; ++k)
        {
            byte t = m.U8(a + k);
            m.W8(a + k, m.U8(b + k));
            m.W8(b + k, t);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00631810: hks::GarbageCollector::markStateStacks (prototype 828f4070). For each marked thread in the
    // gc+0x8c list: clear the dead stack part above top (((stack_last - top + 0x28) >> 3) * 8 - 8 bytes), then mark
    // every slot from stack to top (the markTObject switch inlined in retail, with depth-1). gc+0x94 names the thread
    // being scanned so yield can requeue it.
    // ---------------------------------------------------------------------------
    static void hks_gc_markStateStacks(uint gc, uint depth)
    {
        var m = M;
        uint L1 = m.U32(gc + GCo.grayThreadHead);
        if (L1 == 0)
        {
            m.W32(gc + GCo.grayThreadCur, 0u);
            return;
        }
        do
        {
            m.W32(gc + GCo.grayThreadCur, L1);
            if ((m.U32(L1 + LS.gch) & 1) != 0)
            {
                uint top = m.U32(L1 + LS.top);
                if (top != 0)
                {
                    int n = (int)(m.U32(L1 + LS.stack_last) - top + 0x28) >> 3;
                    m.Fill(top, 0, n * 8 - 8);
                }
                for (uint o = m.U32(L1 + LS.stack); o < m.U32(L1 + LS.top); o += 8)
                    hks_gc_markTObject(gc, o, depth - 1);
            }
            L1 = m.U32(L1 + LS.grayNext);
        } while (L1 != 0);
        m.W32(gc + GCo.grayThreadCur, 0u);
    }

    // t6mp 00959f20: methodAndChildrenMarker (desc from the prototype's increment, 828f6a98, which passes a function
    // of that name to markMethods and calls it on each reader's root method): marks a proto and, recursively, its
    // children (only the proto objects; the reader owns the rest).
    static void hks_gc_methodAndChildrenMarker(uint L, uint p)
    {
        var m = M;
        m.W32(p + HL.HksProto.gch, m.U32(p + HL.HksProto.gch) | 1);
        for (uint i = 0; i < (uint)m.I32(p + HL.HksProto.sizep); ++i)
        {
            uint c = m.U32(m.U32(p + HL.HksProto.p) + i * 4);
            m.W32(c + HL.HksProto.gch, m.U32(c + HL.HksProto.gch) | 1);
            hks_gc_methodAndChildrenMarker(L, c);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00630cb0: hks::GarbageCollector::processAllCoroutines (prototype 828f2430). Walks the thread chain from
    // the collector's own thread (L+0x58). A thread that was not marked is dead: its open upvalues that point into its
    // stack are closed (value copied in, barrier as 006b8c00 when propagating) and unlinked, and the thread is
    // unlinked from the chain (it is freed later by the sweep).
    // ---------------------------------------------------------------------------
    static void hks_gc_processAllCoroutines(uint gc)
    {
        var m = M;
        uint link = m.U32(gc + GCo.L) + LS.nextThread;
        for (uint L1 = m.U32(link); L1 != 0; L1 = m.U32(link))
        {
            if ((m.U32(L1 + LS.gch) & 1) != 0)
            {
                link = L1 + LS.nextThread;
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costThreadLive));
                continue;
            }
            {
                uint stack = m.U32(L1 + LS.stack);
                uint uv = m.U32(L1 + LS.openupval);
                uint prev = uv;
                for (; uv != 0; uv = m.U32(uv + HL.HksUpVal.nextOpen))
                {
                    uint v = m.U32(uv + HL.HksUpVal.v);
                    if (v < stack)
                    {
                        prev = uv;
                        continue;
                    }
                    setobj(uv + HL.HksUpVal.value, getobj(v));
                    m.W32(uv + HL.HksUpVal.v, uv + HL.HksUpVal.value);
                    if (m.I32(L_G(L1) + GS.gc + GCo.state) == 1)
                        hksC_barrier(uv, getobj(uv + HL.HksUpVal.value));
                    if (uv == m.U32(L1 + LS.openupval))
                    {
                        m.W32(L1 + LS.openupval, m.U32(uv + HL.HksUpVal.nextOpen));
                        prev = m.U32(L1 + LS.openupval);
                    }
                    else
                    {
                        m.W32(prev + HL.HksUpVal.nextOpen, m.U32(uv + HL.HksUpVal.nextOpen));
                    }
                }
            }
            m.W32(link, m.U32(L1 + LS.nextThread));
            m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costThreadDead));
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 0044f6d0: hks::GarbageCollector::cleanWeakTables (prototype 828d72e0). For each registered weak table, walk
    // it with next (retail inlines HashTable::getNext: 00491d90 for nil / array keys, 0044f130 + the node scan
    // otherwise; hksH_next is that same dispatch) and rawset to nil every entry whose weak key or weak value is an
    // unmarked collectable (tags 5..10; strings are never cleared). Then free the node. The key / value locals live on
    // the emulated C stack (hksH_next writes them through pointers).
    // ---------------------------------------------------------------------------
    static void hks_gc_cleanWeakTables(uint gc)
    {
        var m = M;
        uint w = m.U32(gc + GCo.weakTables);
        HksObject nil = HksObject.Nil;
        uint mark = CStackMark();
        try
        {
            uint key = CStackAlloc(8);
            uint val = CStackAlloc(8);
            while (w != 0)
            {
                uint t = m.U32(w + HL.HksGCWeakNode.table);
                uint mode = m.U32(w + HL.HksGCWeakNode.mode);
                setobj(key, HksObject.Nil);
                setobj(val, HksObject.Nil);
                if (!hksH_next(t, key, val))
                    m.W32(val + HL.HksObject.t, 0u);
                while ((m.U32(val + HL.HksObject.t) & 0xf) != 0)
                {
                    uint kt = m.U32(key + HL.HksObject.t) & 0xf;
                    uint vt = m.U32(val + HL.HksObject.t) & 0xf;
                    if (kt >= 5 && kt <= 10 && (mode & 2) != 0 &&
                        (m.U32(m.U32(key + HL.HksObject.v) + HL.HksGCHeader.gch) & 1) == 0)
                    {
                        hksH_set(t, m.U32(gc + GCo.L), getobj(key), nil);
                        m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costWeakClear));
                    }
                    if (vt >= 5 && vt <= 10 && (mode & 1) != 0 &&
                        (m.U32(m.U32(val + HL.HksObject.v) + HL.HksGCHeader.gch) & 1) == 0)
                    {
                        hksH_set(t, m.U32(gc + GCo.L), getobj(key), nil);
                        m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costWeakClear));
                    }
                    if (!hksH_next(t, key, val))
                        m.W32(val + HL.HksObject.t, 0u);
                }
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debt) - m.I32(gc + GCo.costWeakTable));
                uint next = m.U32(w + HL.HksGCWeakNode.next);
                hksM_free(m.U32(gc + GCo.L), w, 0xc, 0x18);
                w = next;
            }
        }
        finally
        {
            CStackRelease(mark);
        }
        m.W32(gc + GCo.weakTables, 0u);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005e3f40: hks::GarbageCollector::finalizeUserdataWorker (prototype 828edf18). Runs ON the finalizer thread
    // (L here is the thread whose stack was swapped with the finalizer's). Walks g->udataList from the saved cursor
    // (gc+0xd8): an unmarked userdata is unlinked, its __gc (metatable g->tmname[__gc]) is called with
    // vm_call_internal(L, 1, 0, 0), and it is freed (category 0x1b, size = header >> 10); a marked one becomes the
    // cursor and the previous cursor's mark is cleared. Pushes 1.0 when the list is done, 0.0 when the budget ran out
    // (finalizeUserdata then yields).
    // ---------------------------------------------------------------------------
    static void hks_gc_finalizeUserdataWorker(uint gc, uint L)
    {
        var m = M;
        uint u = m.U32(gc + GCo.udataPrev);
        float result;
        if (u == 0)
        {
            u = m.U32(L_G(m.U32(gc + GCo.L)) + GS.udataList);
            if (u == 0)
                goto done;
        }
        for (; ; )
        {
            uint next = m.U32(u + HL.HksUserData.next);
            uint prev = m.U32(gc + GCo.udataPrev);
            int d;
            if ((m.U32(u + HL.HksUserData.gch) & 1) == 0)
            {
                int cost;
                if (prev == 0)
                {
                    uint head = m.U32(L_G(L) + GS.udataList);
                    if (u == head)
                    {
                        m.W32(L_G(L) + GS.udataList, next);
                        goto unlinked;
                    }
                    m.W32(gc + GCo.udataPrev, head);
                    next = m.U32(u + HL.HksUserData.next);
                    prev = head;
                }
                m.W32(prev + HL.HksUserData.next, next);
            unlinked:
                m.W32(gc + GCo.udataCurrent, u);
                {
                    bool called = false;
                    cost = 0;
                    if (m.U32(u + HL.HksUserData.metatable) != 0)
                    {
                        uint g = L_G(m.U32(gc + GCo.L));
                        HksObject tm = hksH_getstr(m.U32(u + HL.HksUserData.metatable), HKS_TSTRING,
                                                   m.U32(g + GS.tmname + HKS_TM_GC * 4));
                        if ((tm.t & 0xf) != 0)
                        {
                            uint top = L_top(L);
                            setobj(top, tm);
                            setobj(top + 8, HksObject.Of(HKS_TUSERDATA, u));
                            L_settop(L, top + 16);
                            vm_call_internal(L, 1, 0, 0);
                            cost = m.I32(gc + GCo.costUdataFinalize);
                            called = true;
                        }
                    }
                    if (!called)
                        cost = m.I32(gc + GCo.costUdataFree);
                }
                if (m.U32(gc + GCo.udataPrev) == 0)
                    next = m.U32(L_G(L) + GS.udataList);
                else
                    next = m.U32(u + HL.HksUserData.next);
                uint size = m.U32(u + HL.HksUserData.gch) >> 10;
                hksM_free(m.U32(gc + GCo.L), u, size, 0x1b);
                d = m.I32(gc + GCo.debt) - cost;
                if (d < m.I32(gc + GCo.debtLimit))
                {
                    result = 0.0f;
                    goto push;
                }
            }
            else
            {
                if (prev != 0 && prev != u)
                    m.W32(prev + HL.HksUserData.gch, m.U32(prev + HL.HksUserData.gch) & ~1u);
                d = m.I32(gc + GCo.debt) - m.I32(gc + GCo.costUdataKeep);
                m.W32(gc + GCo.udataPrev, u);
                if (d < m.I32(gc + GCo.debtLimit))
                {
                    result = 0.0f;
                    goto push;
                }
            }
            m.W32(gc + GCo.debt, d);
            u = next;
            if (u == 0)
                break;
        }
    done:
        {
            uint prevU = m.U32(gc + GCo.udataPrev);
            if (prevU != 0)
            {
                m.W32(prevU + HL.HksUserData.gch, m.U32(prevU + HL.HksUserData.gch) & ~1u);
                m.W32(gc + GCo.udataPrev, 0u);
            }
        }
        result = 1.0f;   // 00c6bca8
    push:
        L_push(L, HksObject.Number(result));
    }

    // ---------------------------------------------------------------------------
    // t6mp 005c91f0: hks::GarbageCollector::finalizeALLUserdataWorker (prototype 828eddc0): the shutdown variant
    // (gc->jmp == -1): every userdata is unlinked, __gc'd and freed; pushes 1.0.
    // ---------------------------------------------------------------------------
    static void hks_gc_finalizeALLUserdataWorker(uint gc, uint L)
    {
        var m = M;
        uint u = m.U32(L_G(m.U32(gc + GCo.L)) + GS.udataList);
        m.W32(gc + GCo.finalizing, 1);
        while (u != 0)
        {
            m.W32(L_G(L) + GS.udataList, m.U32(u + HL.HksUserData.next));
            m.W32(gc + GCo.udataCurrent, u);
            if (m.U32(u + HL.HksUserData.metatable) != 0)
            {
                uint g = L_G(m.U32(gc + GCo.L));
                HksObject tm = hksH_getstr(m.U32(u + HL.HksUserData.metatable), HKS_TSTRING,
                                           m.U32(g + GS.tmname + HKS_TM_GC * 4));
                if ((tm.t & 0xf) != 0)
                {
                    uint top = L_top(L);
                    setobj(top, tm);
                    setobj(top + 8, HksObject.Of(HKS_TUSERDATA, u));
                    L_settop(L, top + 16);
                    vm_call_internal(L, 1, 0, 0);
                }
            }
            uint size = m.U32(u + HL.HksUserData.gch) >> 10;
            hksM_free(m.U32(gc + GCo.L), u, size, 0x1b);
            u = m.U32(L_G(L) + GS.udataList);
        }
        m.W32(gc + GCo.finalizing, 0);
        L_push(L, HksObject.Number(1.0f));
    }

    // ---------------------------------------------------------------------------
    // t6mp 005da000: hks::GarbageCollector::luaWrapper_finalizeUserdata (retail closure debug name
    // "&GarbageCollector::luaWrapper_finalizeUserdata", 005a5ad0). Not a function in the Ghidra/IDA databases before
    // this unit (only referenced as data by 005a5ad0); created at 005da000.
    // ---------------------------------------------------------------------------
    public static int hks_luaWrapper_finalizeUserdata(uint L)
    {
        uint gc = L_G(L) + GS.gc;
        if (M.U32(gc + GCo.jmp) == 0xffffffffu)
            hks_gc_finalizeALLUserdataWorker(gc, L);
        else
            hks_gc_finalizeUserdataWorker(gc, L);
        return 1;
    }

    // Swap the call-state words +0xc..+0x34 and the name (+0x54) of two threads (the SSE qword swaps at the head and
    // tail of 00547460).
    static void hks_gc_swapThreadState(uint a, uint b)
    {
        var m = M;
        for (uint i = 0xc / 4; i <= 0x34 / 4; ++i)
        {
            uint t = m.U32(a + i * 4);
            m.W32(a + i * 4, m.U32(b + i * 4));
            m.W32(b + i * 4, t);
        }
        {
            uint t = m.U32(a + 0x54);
            m.W32(a + 0x54, m.U32(b + 0x54));
            m.W32(b + 0x54, t);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00547460: hks::GarbageCollector::finalizeUserdata (prototype 828f21f8). L borrows the finalizer thread's
    // stack and call state, pushes the finalizer closure (top[-1] of that stack) and pcalls it (0 args, 1 result). On
    // an error the userdata being finalized is freed and the call is retried. The result is converted like tonumber
    // (number, numeric string via 00697ce0, else 0) and truncated with cvttss2si; 0 means "budget ran out", so the
    // pass yields after the state is swapped back.
    // ---------------------------------------------------------------------------
    static void hks_gc_finalizeUserdata(uint gc, uint L)
    {
        var m = M;
        int status;
        int r;
        uint lim;
        m.W32(gc + GCo.finalizing, 1);
        if (m.U32(gc + GCo.finalizerState) == 0)
            hks_createFinalizerState(gc);
        hks_gc_swapThreadState(L, m.U32(gc + GCo.finalizerState));
        L_push(L, getobj(L_top(L) - 8));
        status = hksi_lua_pcall(L, 0, 1, 0);
        while (status != 0)
        {
            lim = m.U32(L + LS.@base) + 8;
            for (uint p = L_top(L); p < lim; p += 8)
                m.W32(p + HL.HksObject.t, 0u);
            L_settop(L, lim);
            uint u = m.U32(gc + GCo.udataCurrent);
            uint size = m.U32(u + HL.HksUserData.gch) >> 10;
            hksM_free(m.U32(gc + GCo.L), u, size, 0x1b);
            L_push(L, getobj(L_top(L) - 8));
            status = hksi_lua_pcall(L, 0, 1, 0);
        }
        if (m.U32(L + LS.@base) + 8 < L_top(L))
        {
            uint res = m.U32(L + LS.@base) + 8;
            uint t = m.U32(res + HL.HksObject.t) & 0xf;
            float f = 0.0f;
            if (t == HKS_TNUMBER)
            {
                f = m.F32(res + HL.HksObject.v);
            }
            else if (t == HKS_TSTRING)
            {
                uint s = m.U32(res + HL.HksObject.v);
                f = hks_str2number(m.Bytes(s + HL.HksString.data, (int)(m.U32(s + HL.HksString.lenflags) & 0x3fffffffu)),
                                   out float @out) ? @out : 0.0f;
            }
            r = hks_ftoi_trunc(f);   // cvttss2si
        }
        else
        {
            r = 0;
        }
        lim = m.U32(L + LS.@base) + 8;
        for (uint p = L_top(L); p < lim; p += 8)
            m.W32(p + HL.HksObject.t, 0u);
        L_settop(L, lim);
        hks_gc_swapThreadState(L, m.U32(gc + GCo.finalizerState));
        m.W32(gc + GCo.finalizing, 0);
        if (r == 0)
            hks_gc_yield(gc);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0063c2f0: StringTable::removeItem (prototype name from processInternList's callee, 828c97e0; t6mp 004bbdd0
    // calls 0063c2f0 at the same point). Frees the string at index i0 and closes the linear-probing gap by moving
    // later entries back; returns the index the sweep continues at. Entries moved into the part already swept are
    // re-marked so the sweep keeps them. Transcribed from the disassembly (register/stack roles in the reference).
    // ---------------------------------------------------------------------------
    static uint hks_strt_removeItem(uint strt, uint L, uint i0)
    {
        var m = M;
        uint g = L_G(L);
        uint j;       // EBX / [esp+0x20]: first empty slot after the run (unmasked)
        uint hole;    // [esp+0x14]
        uint k;       // [esp+0x18]
        uint result;  // [esp+0x1c]
        m.W32(strt + HL.HksStringTable.nuse, m.U32(strt + HL.HksStringTable.nuse) - 1);
        uint s = m.U32(m.U32(strt + HL.HksStringTable.hash) + i0 * 4);
        uint size = (m.U32(s + HL.HksString.lenflags) & 0x3fffffffu) + 0xf;
        hksM_countFree(0x1c, (int)size);
        m.W32(g + GS.totalbytes, m.U32(g + GS.totalbytes) - size);
        hks_gAlloc(g, s, size, 0);
        m.W32(m.U32(strt + HL.HksStringTable.hash) + i0 * 4, 0u);
        if (Slot(strt, (i0 + 1) & m.U32(strt + HL.HksStringTable.mask)) == 0)
            return i0;
        j = i0 + 2;
        if (Slot(strt, j & m.U32(strt + HL.HksStringTable.mask)) != 0)
        {
            do
            {
                j++;
            } while (Slot(strt, j & m.U32(strt + HL.HksStringTable.mask)) != 0);
        }
        hole = i0;
        result = i0;
        k = j - 1;
        if (k <= i0)
            return result;
        for (; ; )
        {
            uint mask = m.U32(strt + HL.HksStringTable.mask);
            uint hash = m.U32(strt + HL.HksStringTable.hash);
            uint slot = mask & k;
            uint home = m.U32(m.U32(hash + slot * 4) + HL.HksString.hash) & mask;
            uint next;
            bool wrap;
            bool a;
            bool b;
            bool c;
            if (j >= mask + 1)
                wrap = true;
            else
                wrap = home > k;
            uint jm = mask & j;
            if (!wrap && home <= hole)
            {
                a = true;
                b = false;
            }
            else
            {
                a = false;
                b = wrap && home <= hole && home > jm;
            }
            c = wrap && home >= i0 && hole < jm;
            if (a || b || c)
            {
                uint hm = mask & hole;
                m.W32(hash + hm * 4, m.U32(hash + slot * 4));
                m.W32(m.U32(strt + HL.HksStringTable.hash) + slot * 4, 0u);
                hole = k;
                next = j;
                if (hm < result)
                {
                    if (slot >= result)
                    {
                        for (uint q = hm + 1; q < result; ++q)
                        {
                            uint ms = Slot(strt, q);
                            if (ms != 0)
                                hks_gc_markStringInPlace(ms);
                        }
                        result = hm;
                    }
                }
                else if (slot < result)
                {
                    hks_gc_markStringInPlace(Slot(strt, hm));
                }
            }
            else
            {
                next = k;
            }
            next--;
            k = next;
            if (k <= hole)
                break;
        }
        return result;

        static uint Slot(uint strt, uint index)
        {
            var mm = M;
            return mm.U32(mm.U32(strt + HL.HksStringTable.hash) + index * 4);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 004bbdd0: hks::GarbageCollector::processInternList (prototype 828c97e0). Sweeps the string table from the
    // saved cursor: unmarked strings that are neither fixed nor held by a bytecode reader are removed; marked ones
    // are unmarked. The debt is kept in a local and only written back at the end (a yield leaves gc->debt to
    // increment's reset).
    // ---------------------------------------------------------------------------
    static void hks_gc_processInternList(uint gc)
    {
        var m = M;
        uint L = m.U32(gc + GCo.L);
        uint g = L_G(L);
        uint strt = g + GS.strt;
        uint size = m.U32(strt + HL.HksStringTable.mask) + 1;
        if (size != m.U32(gc + GCo.internSize))
        {
            m.W32(gc + GCo.internSize, size);
            m.W32(gc + GCo.internIndex, 0u);
        }
        uint i = m.U32(gc + GCo.internIndex);
        int debt = m.I32(gc + GCo.debt);
        while (i < size)
        {
            uint s = m.U32(m.U32(strt + HL.HksStringTable.hash) + (i & m.U32(strt + HL.HksStringTable.mask)) * 4);
            if (s == 0 || (m.U32(s + HL.HksString.lenflags) & HKS_STR_FIXED) != 0)
            {
                i++;
                continue;
            }
            if ((m.U32(s + HL.HksString.gch) & 1) == 0 && (m.U32(s + HL.HksString.lenflags) & HKS_STR_INREADER) == 0)
            {
                i = hks_strt_removeItem(strt, L, i);
                debt -= m.I32(gc + GCo.costStringFree);
            }
            else
            {
                m.W32(s + HL.HksString.gch, m.U32(s + HL.HksString.gch) & ~1u);
                i++;
            }
            debt -= m.I32(gc + GCo.costStringVisit);
            m.W32(gc + GCo.internIndex, i);
            if (debt < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
        }
        m.W32(gc + GCo.debt, debt);
        m.W32(gc + GCo.internIndex, 0u);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00407fa0: MemoryManager::SweepChunk (the prototype's MemoryManager::sweep, 828c2a30, calls SweepChunk at
    // this point). Frees one rootgc object and what it owns, by the category in its header: 0 table (node block,
    // array), 5 proto (code unless shared, constants, children array, debug block), 0xe thread (stack, CallInfo
    // array).
    // ---------------------------------------------------------------------------
    static void hks_mm_rawfree(uint g, uint p, uint size, int category)
    {
        var m = M;
        hksM_countFree(category, (int)size);
        m.W32(g + GS.totalbytes, m.U32(g + GS.totalbytes) - size);
        hks_gAlloc(g, p, size, 0);
    }

    static void hks_mm_sweepChunk(uint g, uint o)
    {
        var m = M;
        uint gch = m.U32(o + HL.HksGCHeader.gch);
        uint category = (gch >> 2) & 0xff;
        uint size = gch >> 10;
        if (category == 0)
        {
            uint t = o;
            uint node = m.U32(t + HL.HksTable.node);
            if (node != 0)
            {
                int n = m.I32(t + HL.HksTable.hashmask) + 1;
                uint bytes;
                uint block;
                if (n == 1)
                {
                    bytes = 0x28;
                    block = node - 8;
                }
                else
                {
                    bytes = (uint)n * 0x14;
                    block = node - (uint)(n * 4);
                }
                hks_mm_rawfree(g, block, bytes, 1);
            }
            uint array = m.U32(t + HL.HksTable.array);
            if (array != 0)
                hks_mm_rawfree(g, array, m.U32(t + HL.HksTable.sizearray) * 8, 2);
        }
        else if (category == 5)
        {
            uint p = o;
            uint code = m.U32(p + HL.HksProto.code);
            if (code != 0 && (m.U8(p + HL.HksProto.is_vararg) & 8) == 0)
                hks_mm_rawfree(g, code, (uint)m.I32(p + HL.HksProto.sizecode) * 4, 10);
            uint k = m.U32(p + HL.HksProto.k);
            if (k != 0)
                hks_mm_rawfree(g, k, (uint)m.I32(p + HL.HksProto.sizek) * 8, 6);
            uint pp = m.U32(p + HL.HksProto.p);
            if (pp != 0)
                hks_mm_rawfree(g, pp, (uint)m.I32(p + HL.HksProto.sizep) * 4, 0xb);
            uint d = m.U32(p + HL.HksProto.debug);
            if (d != 0)
            {
                uint bytes = (uint)(m.I32(d + HL.HksProtoDebug.sizelineinfo) + m.I32(d + HL.HksProtoDebug.sizeupvalnames) +
                                    m.I32(d + HL.HksProtoDebug.sizelocvars) * 3) * 4 + 0x28;
                hks_mm_rawfree(g, d, bytes, 0x25);
            }
        }
        else if (category == 0xe)
        {
            uint L1 = o;
            uint stack = m.U32(L1 + LS.stack);
            if (stack != 0)
            {
                uint bytes = (uint)(((int)(m.U32(L1 + LS.stack_last) - stack) >> 3) * 8 + 0x28);
                hks_mm_rawfree(g, stack, bytes, 0xf);
            }
            uint baseCi = m.U32(L1 + LS.base_ci);
            if (baseCi != 0)
            {
                uint bytes = (m.U32(L1 + LS.end_ci) - baseCi) & 0xfffffff0u;
                hks_mm_rawfree(g, baseCi, bytes, 0x10);
            }
        }
        hks_mm_rawfree(g, o, size, (int)category);
    }

    // ---------------------------------------------------------------------------
    // t6mp 004563f0: MemoryManager::sweep (prototype 828c2a30, same body). this = g. Walks the list parked at g+0x20
    // from the cursor g+0x24, charging costFree / costKeep; stops early when debt < limit. At the end the survivors
    // are spliced in front of the objects allocated during the sweep (g+0x18) and become rootgc.
    // ---------------------------------------------------------------------------
    static int hks_mm_sweep(uint g, int debt, int costFree, int costKeep, int limit)
    {
        var m = M;
        uint o = m.U32(m.U32(g + GS.sweepCursor) + HL.HksGCHeader.next);
        if (o != 0)
        {
            for (; ; )
            {
                uint next = m.U32(o + HL.HksGCHeader.next);
                if ((m.U32(o + HL.HksGCHeader.gch) & 1) != 0)
                {
                    debt -= costKeep;
                    m.W32(g + GS.sweepCursor, o);
                    m.W32(o + HL.HksGCHeader.gch, m.U32(o + HL.HksGCHeader.gch) & ~1u);
                }
                else
                {
                    debt -= costFree;
                    m.W32(m.U32(g + GS.sweepCursor) + HL.HksGCHeader.next, next);
                    hks_mm_sweepChunk(g, o);
                }
                o = next;
                if (debt < limit)
                    return debt;
                if (next == 0)
                    break;
            }
        }
        m.W32(m.U32(g + GS.sweepCursor) + HL.HksGCHeader.next, m.U32(g + GS.rootgc));
        m.W32(g + GS.rootgc, m.U32(g + GS.sweepHead + HL.HksGCHeader.next));
        m.W32(g + GS.sweepHead + HL.HksGCHeader.next, 0u);
        m.W32(g + GS.sweepCursor, 0u);
        return debt;
    }

    // hks::CodeGenerator::markMethods (004b2aa0) over the gc+0xa0 chain. That chain belongs to the source compiler,
    // which this VM does not have (the bytecode path never links a CodeGenerator), so it is always empty here; a
    // linked generator is a loud trap (the reference raises Com_Error at the same point).
    static void hks_gc_markCodeGenerators(uint gc)
    {
        if (M.U32(gc + GCo.codeGenerators) != 0)
            throw new HksTrapException(T6_hks_CodeGenerator_markMethods,
                "hks GC: a CodeGenerator is linked, but the source compiler (004b2aa0 markMethods) is not transcribed");
    }

    // ---------------------------------------------------------------------------
    // t6mp 004bd870: hks::GarbageCollector::increment (prototype 828f6a98: the same states in the same order; the
    // prototype's profiler/PIX events are absent on PC). One resumable pass:
    //   0 reset the grey stack and the thread list, mark the collector's thread
    //   1 drain the grey stack, markGreyStack (barrier lists), the two pinned roots, markStateStacks, compiler/reader
    //     protos; new objects are born marked (g->currentwhite = 1)
    //   2 processAllCoroutines, cleanWeakTables
    //   3 finalizeUserdata
    //   4 processInternList; new objects born unmarked; park rootgc for the sweep
    //   5 MemoryManager::sweep
    //   6 threshold = totalbytes * pause / 100 (x87 at double precision, truncated), estimate
    // A yield lands in the setjmp branch: jmp cleared, debt reset, return 0. Verified against the t6mp disassembly
    // (jump tables 004bdb10 states / 004bdb2c grey-record types 5..10, constants 00c474b0 = 0.01, 00c59bc8 = 2^32).
    // ---------------------------------------------------------------------------
    public static int hksC_increment(uint gc, uint L)
    {
        var m = M;
        if (m.U32(gc + GCo.jmp) != 0)
            return 0;
        uint mark = CStackMark();
        try
        {
            uint jb = CStackAlloc(0x40);   // jmp_buf (x86: 16 ints) at [ebp-0x50]
            m.W32(gc + GCo.jmp, jb);
            try
            {
                hks_gc_incrementPass(gc, L);
            }
            catch (HksGcYield)
            {
                m.W32(gc + GCo.jmp, 0u);
                m.W32(gc + GCo.debt, m.I32(gc + GCo.debtReset));
                return 0;
            }
            m.W32(gc + GCo.jmp, 0u);
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // The body of 004bd870 after its setjmp (the switch over gc->state with fall-through).
    static void hks_gc_incrementPass(uint gc, uint L)
    {
        var m = M;
        int state = m.I32(gc + GCo.state);
        if (state < 0 || state > 6)
            return;   // default: break
        if (state == 0)
        {
            m.W32(gc + GCo.grayTop, -1);
            m.W32(gc + GCo.grayThreadHead, 0u);
            m.W32(gc + GCo.grayThreadTail, 0u);
            m.W32(gc + GCo.grayThreadCur, 0u);
            m.W32(gc + GCo.state, 1);
            hks_gc_markState(gc, m.U32(gc + GCo.L), 0, 200);
            state = 1;
        }
        if (state == 1)
        {
            while (m.I32(gc + GCo.grayTop) >= 0)
            {
                uint e = hks_gc_greyTopRecord(gc);
                switch ((uint)m.I32(e + RS.type))
                {
                    case HKS_TTABLE: hks_gc_markTable(gc, 0, e, 200); break;
                    case HKS_TUSERDATA: hks_gc_markUserdata(gc, 0, e, 200); break;
                    case HKS_TTHREAD: hks_gc_markState(gc, 0, e, 200); break;
                    case HKS_TIFUNCTION: hks_gc_markClosure(gc, 0, e, 200); break;
                    case HKS_TCFUNCTION: hks_gc_markCClosure(gc, 0, e, 200); break;
                    default: break;   // 6 (and anything else): nothing, retail loops again
                }
            }
            hks_gc_markGreyStack(gc, 200);
            if ((m.U32(gc + GCo.pinnedValue + HL.HksObject.t) & 0xf) != 0)
                hks_gc_markTObject(gc, gc + GCo.pinnedValue, 200);
            if ((m.U32(gc + GCo.pinnedValue2 + HL.HksObject.t) & 0xf) != 0)
                hks_gc_markTObject(gc, gc + GCo.pinnedValue2, 200);
            hks_gc_markStateStacks(gc, 200);
            hks_gc_markCodeGenerators(gc);
            for (uint r = m.U32(gc + GCo.readers); r != 0; r = m.U32(r + HL.HksBytecodeReader.nextState))
            {
                uint root = m.U32(r + HL.HksBytecodeReader.root);
                if (root != 0)
                    hks_gc_methodAndChildrenMarker(0, root);
            }
            m.W32(m.U32(gc + GCo.g) + GS.currentwhite, 1);
            m.W32(gc + GCo.state, 2);
            state = 2;
        }
        if (state == 2)
        {
            hks_gc_processAllCoroutines(gc);
            hks_gc_cleanWeakTables(gc);
            m.W32(gc + GCo.state, 3);
            state = 3;
        }
        if (state == 3)
        {
            hks_gc_finalizeUserdata(gc, L);
            m.W32(gc + GCo.state, 4);
            state = 4;
        }
        if (state == 4)
        {
            hks_gc_processInternList(gc);
            m.W32(m.U32(gc + GCo.g) + GS.currentwhite, 0);
            uint g = m.U32(gc + GCo.g);
            m.W32(g + GS.sweepHead + HL.HksGCHeader.next, m.U32(g + GS.rootgc));
            m.W32(g + GS.sweepCursor, g + GS.sweepHead);
            m.W32(g + GS.rootgc, 0u);
            m.W32(gc + GCo.state, 5);
            state = 5;
        }
        if (state == 5)
        {
            int d = hks_mm_sweep(m.U32(gc + GCo.g), m.I32(gc + GCo.debt), m.I32(gc + GCo.costSweepFree),
                                 m.I32(gc + GCo.costSweepKeep), m.I32(gc + GCo.debtLimit));
            m.W32(gc + GCo.debt, d);
            if (d < m.I32(gc + GCo.debtLimit))
                hks_gc_yield(gc);
            m.W32(gc + GCo.state, 6);
        }
        {
            m.W32(gc + GCo.estimate, (m.I32(gc + GCo.weakCount) + m.I32(gc + GCo.grayCap) * 2) * 0x14 + 0x900);
            m.W32(gc + GCo.weakCount, 0);
            uint totalbytes = m.U32(m.U32(gc + GCo.g) + GS.totalbytes);
            double total = (int)totalbytes;
            if ((int)totalbytes < 0)
                total += 4294967296.0;   // 00c59bc8
            m.W32(gc + GCo.state, 0);
            // FILD pause; FMUL [00c474b0] (0.01); FILD totalbytes; FMULP; FISTP qword under a truncating control word
            // (the x87 runs at the MSVC CRT's 53-bit precision, i.e. double).
            m.W32(gc + GCo.threshold, (uint)(long)(m.I32(gc + GCo.pause) * 0.01 * total));
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00562ca0: hks::GarbageCollector::stepIncremental (prototype 828f73e0, same body): lua_gc(LUA_GCSTEP, n). A
    // non-zero n sets the per-step budget to avgsize * n; debtLimit 1 for the pass.
    // ---------------------------------------------------------------------------
    public static int hksC_stepIncremental(uint gc, uint L, int n)
    {
        var m = M;
        uint trigger = m.U32(gc + GCo.trigger);
        if (trigger != 0 && HksNatives.Call(trigger, m.U32(gc + GCo.L)) != 0)
            return 0;
        if (n != 0)
            m.W32(gc + GCo.debtReset, n * m.I32(gc + GCo.avgsize));
        int saved = m.I32(gc + GCo.debtLimit);
        m.W32(gc + GCo.debt, m.I32(gc + GCo.debtReset));
        m.W32(gc + GCo.debtLimit, 1);
        int r = hksC_increment(gc, L);
        m.W32(gc + GCo.debtLimit, saved);
        return r;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006e1060: hks::GarbageCollector::resetEmergencyMemoryReserve (prototype 828c3f40): allocate the
    // emergencySize reserve (category 0x17) unless it exists; true when it exists afterwards.
    // ---------------------------------------------------------------------------
    public static int hksC_resetEmergencyMemoryReserve(uint gc)
    {
        var m = M;
        if (m.U32(gc + GCo.emergencyBuffer) != 0)
            return 1;
        uint g = m.U32(gc + GCo.g);
        int size = m.I32(gc + GCo.emergencySize);
        uint p = hks_gAlloc(g, 0, 0, (uint)size);
        if (p != 0)
        {
            hksM_countAlloc(0x17, size);
            hks_gc_account(g, size);
        }
        m.W32(gc + GCo.emergencyBuffer, p);
        return p != 0 ? 1 : 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005cab10: hks::GarbageCollector::freeEmergencyMemoryReserve (prototype 828c3fa8 by map symbol; the
    // reference keeps it in hks_heap.cpp). Read from the t6mp body: ECX = gc, gc+0x50 buffer, gc+0xb8 size, gc+0x4c
    // global_State, counter 00521070 on category 0x17, totalbytes -= size, g->alloc(ud, buf, size, 0), buffer = 0;
    // returns AL = 1 when something was released, 0 otherwise. Its only t6mp caller is LUI_EmergencyGCFailure
    // (0049e650).
    // ---------------------------------------------------------------------------
    public static int hksC_freeEmergencyMemoryReserve(uint gc)
    {
        var m = M;
        uint buf = m.U32(gc + GCo.emergencyBuffer);
        if (buf != 0)
        {
            int size = m.I32(gc + GCo.emergencySize);
            uint g = m.U32(gc + GCo.g);
            hksM_countFree(0x17, size);
            m.W32(g + GS.totalbytes, m.U32(g + GS.totalbytes) - (uint)size);
            hks_gAlloc(g, buf, (uint)size, 0);
            m.W32(gc + GCo.emergencyBuffer, 0u);
            return 1;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004c5d10: hks::GarbageCollector::stepNonIncremental (prototype 828c4010, same body): lua_gc(LUA_GCCOLLECT)
    // passes freeReserve = 0. With freeReserve the emergency reserve is released first (freeEmergencyMemoryReserve
    // inlined). The pass runs with debtLimit 0x80000000 (never yields on debt); the reserve is re-created after, and
    // an OutOfMemoryError is raised if that fails.
    // ---------------------------------------------------------------------------
    public static int hksC_stepNonIncremental(uint gc, uint L, int freeReserve)
    {
        var m = M;
        uint trigger = m.U32(gc + GCo.trigger);
        if (trigger != 0 && HksNatives.Call(trigger, m.U32(gc + GCo.L)) != 0)
            return 0;
        if ((byte)freeReserve != 0 && m.U32(gc + GCo.emergencyBuffer) != 0)
        {
            uint e = m.U32(gc + GCo.emergencyBuffer);
            int size = m.I32(gc + GCo.emergencySize);
            uint g = m.U32(gc + GCo.g);
            hksM_countFree(0x17, size);
            m.W32(g + GS.totalbytes, m.U32(g + GS.totalbytes) - (uint)size);
            hks_gAlloc(g, e, (uint)size, 0);
            m.W32(gc + GCo.emergencyBuffer, 0u);
        }
        int saved = m.I32(gc + GCo.debtLimit);
        m.W32(gc + GCo.debtLimit, int.MinValue);
        int r = hksC_increment(gc, L);
        m.W32(gc + GCo.debtLimit, saved);
        if (hksC_resetEmergencyMemoryReserve(gc) == 0)
            hksM_outOfMemory(m.U32(gc + GCo.L), (uint)m.I32(gc + GCo.emergencySize));
        return r;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00470fb0: lua_gc(LUA_GCSETSTEPMUL) body (desc: out of line on PC, inlined in the prototype's hksi_lua_gc
    // 828f7468; same stores). Returns the old multiplier. A multiplier <= 0 stores 1 and makes every step a full one
    // (debtLimit 0x80000000).
    // ---------------------------------------------------------------------------
    public static int hksC_setStepMultiplier(uint gc, int stepmul)
    {
        var m = M;
        int old = m.I32(gc + GCo.stepmul);
        int d = m.I32(gc + GCo.avgsize);
        if (stepmul <= 0)
        {
            m.W32(gc + GCo.stepmul, 1);
            m.W32(gc + GCo.debtLimit, int.MinValue);
        }
        else
        {
            d *= stepmul;
            m.W32(gc + GCo.stepmul, stepmul);
            m.W32(gc + GCo.debtLimit, 1);
        }
        m.W32(gc + GCo.debt, d);
        m.W32(gc + GCo.debtReset, d);
        return old;
    }

    // ---------------------------------------------------------------------------
    // The emergency collection every allocator repeats inline after a failed allocation (005e1c6b..005e1d45 in
    // 005e1c00; the same block in 006e8fb0, 006d1110, 005a4630, 00413f10). Descriptive helper; the retail order is
    // kept: trigger veto, release the reserve (g+0x7c, category 0x17), run a full pass (debtLimit 0x80000000), restore
    // the limit, and re-create the reserve only if the pass did not (OutOfMemoryError when that fails).
    // ---------------------------------------------------------------------------
    public static void hksC_emergencyCollect(uint g, uint L)
    {
        var m = M;
        uint gc = g + GS.gc;
        uint trigger = m.U32(gc + GCo.trigger);
        if (trigger != 0 && HksNatives.Call(trigger, m.U32(gc + GCo.L)) != 0)
            return;
        if (m.U32(gc + GCo.emergencyBuffer) != 0)
        {
            uint e = m.U32(gc + GCo.emergencyBuffer);
            int size = m.I32(gc + GCo.emergencySize);
            uint mg = m.U32(gc + GCo.g);
            hksM_countFree(0x17, size);
            m.W32(mg + GS.totalbytes, m.U32(mg + GS.totalbytes) - (uint)size);
            hks_gAlloc(mg, e, (uint)size, 0);
            m.W32(gc + GCo.emergencyBuffer, 0u);
        }
        int saved = m.I32(gc + GCo.debtLimit);
        m.W32(gc + GCo.debtLimit, int.MinValue);
        hksC_increment(gc, L);
        m.W32(gc + GCo.debtLimit, saved);
        if (m.U32(gc + GCo.emergencyBuffer) == 0)
        {
            int size = m.I32(gc + GCo.emergencySize);
            uint mg = m.U32(gc + GCo.g);
            uint p = hks_gAlloc(mg, 0, 0, (uint)size);
            if (p != 0)
            {
                hksM_countAlloc(0x17, size);
                hks_gc_account(mg, size);
            }
            m.W32(gc + GCo.emergencyBuffer, p);
            if (p == 0)
                hksM_outOfMemory(m.U32(gc + GCo.L), (uint)size);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00610110: hks::GarbageCollector::initVisitStack (prototype 828eeb10): the 0x280-byte grey stack (0x20
    // records), category 0x17, zeroed.
    // ---------------------------------------------------------------------------
    public static void hksC_initVisitStack(uint gc)
    {
        var m = M;
        uint s;
        for (; ; )
        {
            uint g = m.U32(gc + GCo.g);
            s = hks_gAlloc(g, 0, 0, 0x280);
            if (s != 0)
            {
                hksM_countAlloc(0x17, 0x280);
                hks_gc_account(g, 0x280);
            }
            m.W32(gc + GCo.grayStack, s);
            if (s != 0)
                break;
            hksM_outOfMemory(m.U32(gc + GCo.L), 0x280);
        }
        m.Fill(s, 0, 0x280);
        m.W32(gc + GCo.grayTop, -1);
        m.W32(gc + GCo.grayCap, 0x20);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005a5ad0: hks::GarbageCollector::createFinalizerState (prototype 828f2180): a new thread named
    // "KoreInternal_GCFinalizerState" (g+0x198) holding the luaWrapper_finalizeUserdata C closure (fn = 005da000) on
    // its stack; the thread value newthread pushed on the collector's thread is popped again. The closure env is the
    // inline current-env selection (ci below base_ci: the thread's globals), hks_curenv.
    // ---------------------------------------------------------------------------
    public static void hks_createFinalizerState(uint gc)
    {
        RegisterGcNatives();
        var m = M;
        uint L1 = hksi_lua_newthread(m.U32(gc + GCo.L));
        m.W32(gc + GCo.finalizerState, L1);
        m.W32(L1 + LS.name, m.U32(L_G(m.U32(gc + GCo.L)) + GS.fixedStrings + 3 * 8 + HL.HksObject.v));
        uint cl = hksM_newobject(L1, 0x18, 3);
        m.W32(cl + HL.HksCClosure.fn, T6_hks_luaWrapper_finalizeUserdata);
        m.W32(cl + HL.HksCClosure.env, hks_curenv(L1));
        m.W16(cl + HL.HksCClosure.nupvalues, 0);
        m.W16(cl + HL.HksCClosure.flags, 0);
        m.W32(cl + HL.HksCClosure.debugName, 0u);
        L_push(L1, HksObject.Of(HKS_TCFUNCTION, cl));
        hks_setdebugname(L1, "&GarbageCollector::luaWrapper_finalizeUserdata"u8);   // 00bf892c
        uint gL = m.U32(gc + GCo.L);
        L_settop(gL, L_top(gL) - 8);
    }

    // ===========================================================================
    // State teardown (unit S9-WIRE): lua_close and the three shutdowns it calls. Here because they reuse this unit's
    // finalizeUserdata and SweepChunk. Names from the prototype's lua_close (HavokScriptVM-all.obj 828fa210,
    // ?lua_close@@YAXPAUlua_State@@@Z), whose call order t6mp 0048d9f0 follows minus the profiler / debugger / file
    // blocks the PC build compiled out.
    // ===========================================================================

    // ---------------------------------------------------------------------------
    // t6mp 005361b0: hks::GarbageCollector::shutdown (prototype name at the same call in lua_close; this = gc in ECX,
    // 0048da07). Disassembly: jmp = -1, debt = 1, debtLimit = 0x80000000 (never yields), finalizeUserdata(gc, gc->L)
    // (00547460), g->udataList = 0, finalizerState = 0, then the four collector-owned blocks back to the allocator:
    // barrier list (cap * 8, category 0x19), table-rehash list (cap * 4, 0x1a), grey stack (grayCap * 0x14, 0x17), and
    // every weak-table node (0xc, 0x18). Each free is the inline sequence (counter, totalbytes -= size, g->alloc).
    // ---------------------------------------------------------------------------
    static void hks_gc_shutdown(uint gc)
    {
        var m = M;
        m.W32(gc + GCo.jmp, 0xffffffffu);
        m.W32(gc + GCo.debt, 1);
        m.W32(gc + GCo.debtLimit, int.MinValue);
        hks_gc_finalizeUserdata(gc, m.U32(gc + GCo.L));
        uint g = L_G(m.U32(gc + GCo.L));
        m.W32(g + GS.udataList, 0u);
        m.W32(gc + GCo.finalizerState, 0u);
        if (m.U32(gc + GCo.barrierList) != 0)
            hks_mm_rawfree(g, m.U32(gc + GCo.barrierList), (uint)m.I32(gc + GCo.barrierCap) * 8, 0x19);
        if (m.U32(gc + GCo.tableList) != 0)
            hks_mm_rawfree(g, m.U32(gc + GCo.tableList), (uint)m.I32(gc + GCo.tableListCap) * 4, 0x1a);
        if (m.U32(gc + GCo.grayStack) != 0)
            hks_mm_rawfree(g, m.U32(gc + GCo.grayStack), (uint)m.I32(gc + GCo.grayCap) * 0x14, 0x17);
        uint next;
        for (uint w = m.U32(gc + GCo.weakTables); w != 0; w = next)
        {
            next = m.U32(w + HL.HksGCWeakNode.next);
            hks_mm_rawfree(g, w, 0xc, 0x18);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 004b7460: hks::StringTable::shutdown (prototype name at the same call; this = &g->strt in ECX, L on the
    // stack). Every slot 0..mask whose string is not fixed (lenflags bit 31 clear: `jl` skips it) is freed with
    // (len & 0x3fffffff) + 0xf bytes, category 0x1c; then the slot array, mask * 4 + 4 bytes, category 0x1d. Uses L's
    // global_State allocator.
    // ---------------------------------------------------------------------------
    static void hks_strt_shutdown(uint strt, uint L)
    {
        var m = M;
        uint g = L_G(L);
        if (m.U32(strt + HL.HksStringTable.mask) != 0xffffffffu)
        {
            for (uint i = 0; i < m.U32(strt + HL.HksStringTable.mask) + 1; ++i)
            {
                uint s = m.U32(m.U32(strt + HL.HksStringTable.hash) + i * 4);
                if (s != 0 && m.I32(s + HL.HksString.lenflags) >= 0)
                    hks_mm_rawfree(g, s, (m.U32(s + HL.HksString.lenflags) & 0x3fffffffu) + 0xf, 0x1c);
            }
        }
        hks_mm_rawfree(g, m.U32(strt + HL.HksStringTable.hash), m.U32(strt + HL.HksStringTable.mask) * 4 + 4, 0x1d);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0069e1d0: hks::MemoryManager::shutdown (prototype name at the same call; this = g in ECX).
    // g->mainthread = 0; every rootgc object is freed with what it owns (the loop body is SweepChunk 00407fa0
    // inlined: tables, protos, threads, by header category), then every object parked on the sweep list (g+0x20,
    // linked through +4) through SweepChunk itself; rootgc, the parked list and the sweep cursor are cleared.
    // ---------------------------------------------------------------------------
    static void hks_mm_shutdown(uint g)
    {
        var m = M;
        uint next;
        m.W32(g + GS.mainthread, 0u);
        for (uint o = m.U32(g + GS.rootgc); o != 0; o = next)
        {
            next = m.U32(o + HL.HksGCHeader.next);
            hks_mm_sweepChunk(g, o);
        }
        for (uint o = m.U32(g + GS.sweepHead + HL.HksGCHeader.next); o != 0; o = next)
        {
            next = m.U32(o + HL.HksGCHeader.next);
            hks_mm_sweepChunk(g, o);
        }
        m.W32(g + GS.rootgc, 0u);
        m.W32(g + GS.sweepHead + HL.HksGCHeader.next, 0u);
        m.W32(g + GS.sweepCursor, 0u);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0048d9f0: lua_close (prototype ?lua_close@@YAXPAUlua_State@@@Z; t6mp matched call for call from the
    // disassembly): g+0x2f4 = -1, the collector's shutdown, the string table's, the memory manager's, then the
    // 0x308-byte global_State itself through the allocator read before the memory manager shut down.
    // ---------------------------------------------------------------------------
    public static void hksi_lua_close(uint L)
    {
        var m = M;
        m.W32(L_G(L) + GS.w2f4, -1);
        hks_gc_shutdown(L_G(L) + GS.gc);
        uint g = L_G(L);
        hks_strt_shutdown(g + GS.strt, L);
        uint ud = m.U32(g + GS.ud);
        uint alloc = m.U32(g + GS.alloc);
        hks_mm_shutdown(g);
        HksNatives.GetAlloc(alloc)(m, ud, g, 0x308, 0);
    }
}
