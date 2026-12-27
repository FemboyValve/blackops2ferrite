using System.Runtime.CompilerServices;

namespace T6.Content.Hks;

// ============================================================================
// hks::execute<0> (t6mp 00b69000): the interpreter LUI's state runs. C# transcription of the BlackOps2
// reconstruction's Game/Client/Executable/modules/hks_pc/hks_vm.cpp (hks_execute0 and its two file-static helpers),
// every case in the reference's order with its S6-SPEC audit notes. Port conventions: HksState.cs's header.
//
// Which template instantiation retail uses (High): global_State+0x11c is HksStateSettings[0x15]; HksStateSettings
// (00470bf0) writes 0 there and LUI::LUI_Init (005501e0) keeps it, so vm_call_internal 005538a0 dispatches to
// 00b69000. execute<1>/<2> (00b6b390/00b6d320, the debug-hook and referenced-bytecode variants) are not transcribed;
// vm_call_internal (hks_do) reports them as the reference does.
//
// Instruction encoding (from the body): op = ins >> 25, A = ins & 0xff, C = ins >> 8 & 0x1ff, B = ins >> 17 & 0xff
// (RK forms use 9 bits with >= 0x100 meaning constant K[x & 0xff]), Bx = ins >> 8 & 0x1ffff, sBx = Bx - 0xffff.
// Tests are followed by a JMP whose sBx the test consumes. GETFIELD/GETTABLE-family results skip the two DATA words
// that follow them (pc = ins + 3), CLOSURE consumes one DATA word per upvalue.
//
// Self-modifying specialisation (mode 0): generic CALL / GETTABLE / SETTABLE / TAILCALL / CALL_I-on-a-C-function
// rewrite themselves in place through 00688360 (hks_replace_opcode) exactly as retail does, so the second execution
// takes the specialised case. The code arrays live in the VM's HksMemory, so the rewrite is a store to VM memory.
//
// "R1" opcodes reuse the previous instruction's result (`last`, retail's uStack_bc) instead of re-reading R(A)/R(B).
//
// S6-SPEC audit (2026-09-18, reference): every case was re-read against the disassembly of 00b69000..00b6b23c (jump
// table 00b6b23c, index bytes 00b6b328; ops 0x1f..0x24, 0x4b..0x57, 0x59, 0x5a and > 0x5b go straight back to the
// fetch at 00b69041). Frame slots: ESP+0x10 pc, +0x14 k, +0x20/+0x24 `last`, +0x2c cl, +0x3c tailTop, +0x40 callTop
// (both zeroed at 00b6902f), ARG3 at +0xe8 nexeccalls. Deviations found there are marked RECOVERY FIX (S6-SPEC).
//
// Port notes (no behaviour change):
//   * Pointers are uint addresses; `p + i` on an HksObject* is `p + i * 8`, on an hks_u32* `p + i * 4`, with the
//     same 32-bit wrap-around as retail's pointer arithmetic (sBx jumps add a wrapped unsigned offset).
//   * Numbers are float32 (RyuJIT evaluates float expressions in single precision, as retail's SSE code does).
//   * The C++ `goto`s between cases are C# labels in the switch block (same targets); the one goto into an `else`
//     block (TFORLOOP's generic path) becomes a flag, as C# cannot jump into a nested block.
//   * C functions are called through their t6mp address (HksNatives), which is what HksCClosure.fn holds.
// ============================================================================
internal static partial class Hks
{
    // hks_vm.cpp: static inline int hks_truthy(const HksObject *o).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool hks_truthy(HksObject o) =>
        !((o.t & 0xf) == HKS_TNIL || ((o.t & 0xf) == HKS_TBOOLEAN && o.v == 0));

    // hks_vm.cpp: static inline HksObject hks_pop1(lua_State *L): the comparison/arith result of a metamethod call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static HksObject hks_pop1(HksMemory m, uint L)
    {
        uint top = m.U32(L + HL.lua_State.top) - 8;
        var r = new HksObject(m.U32(top), m.U32(top + 4));
        m.W32(L + HL.lua_State.top, top);
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static HksObject vm_get(HksMemory m, uint address) => new(m.U32(address), m.U32(address + 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void vm_set(HksMemory m, uint address, HksObject o)
    {
        m.W32(address, o.t);
        m.W32(address + 4, o.v);
    }

    // addss / mulss with retail's operand order. The value is the IEEE result either way; only a NaN result depends
    // on the order: SSE returns the FIRST operand when it is a NaN (quieted), else the second, and the default NaN
    // 0xffc00000 when neither operand is one (inf - inf, 0 * inf). RyuJIT may commute `a + b` / `a * b`, so the NaN
    // case is resolved explicitly (retail `c + b` with both NaN gives c's payload).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float vm_addss(float first, float second)
    {
        float r = first + second;
        return float.IsNaN(r) ? vm_ssenan(first, second) : r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float vm_mulss(float first, float second)
    {
        float r = first * second;
        return float.IsNaN(r) ? vm_ssenan(first, second) : r;
    }

    static float vm_ssenan(float first, float second) =>
        float.IsNaN(first) ? BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(first) | 0x00400000u)
        : float.IsNaN(second) ? BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(second) | 0x00400000u)
        : BitConverter.UInt32BitsToSingle(0xffc00000u);

    // RKB(i) / RKC(i): a register, or K[x & 0xff] when the 9-bit field is >= 0x100.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint vm_RKB(uint ins, uint @base, uint k) =>
        (ins >> 17 & 0x1ff) < 0x100 ? @base + (ins >> 17 & 0x1ff) * 8 : k + (ins >> 17 & 0xff) * 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint vm_RKC(uint ins, uint @base, uint k) =>
        (ins >> 8 & 0x1ff) < 0x100 ? @base + (ins >> 8 & 0x1ff) * 8 : k + (ins >> 8 & 0x1ff & 0xff) * 8;

    // The metamethod-call sequences push three values at L->top; L->stack_last < L->top + n compares addresses.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool vm_stackShort(HksMemory m, uint L, uint n) =>
        m.U32(L + HL.lua_State.stack_last) < m.U32(L + HL.lua_State.top) + n * 8;

    // L->l_G->gc.state == 1 (write barriers active).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool vm_gcMarking(HksMemory m, uint L) =>
        m.I32(m.U32(L + HL.lua_State.l_G) + HL.global_State.gc + HL.HksGarbageCollector.state) == 1;

    /// <summary>Port diagnostic (not retail): when non-null, hks_execute0 counts every dispatched instruction by
    /// opcode (index = ins &gt;&gt; 25, 128 entries; FORPREP's fall-through into FORLOOP counts as FORPREP only).</summary>
    [ThreadStatic] public static long[]? hks_execute0_histogram;

    // ---------------------------------------------------------------------------
    // t6mp 00b69000: hks::execute<0>(L, pc, nexeccalls). Returns the number of results of the outermost frame, or
    // the negative value of a C function that yields.
    // ---------------------------------------------------------------------------
    public static uint hks_execute0(uint L, uint pc_in, int nexeccalls)
    {
        var m = M;
        uint pc = pc_in;                                       // the code is self-specialising (00688360 writes through it)
        uint @base = m.U32(L + HL.lua_State.@base);
        uint cl = m.U32(@base - 8 + HL.HksObject.v);           // (HksLClosure *)base[-1].v.ptr
        uint k = m.U32(cl + HL.HksLClosure.k);
        uint callTop = 0;                                      // retail puStack_9c: top computed by a __call shuffle for the next CALL
        uint tailTop = 0;                                      // retail puStack_a0: same for TAILCALL
        HksObject last = default;                              // retail uStack_bc: the previous instruction's result for R1 forms
        uint cur;
        uint ins;
        uint ra;
        HksObject obj, key, r;                                 // GETFIELD family (shared by the three entry cases)
        long[]? histogram = hks_execute0_histogram;

        for (; ; )
        {
            cur = pc;
            m.W32(L + HL.lua_State.savedpc, cur);
            ins = m.U32(cur);
            pc = cur + 4;
            ra = @base + (ins & 0xff) * 8;
            if (histogram != null)
                histogram[ins >> 25]++;                        // port diagnostic, off (null) unless a test sets it

            switch (ins >> 25)
            {
                // ---- GETFIELD R(A) = R(B)[K(C)] ---------------------------------- 0
                case 0:
                    obj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                    goto getfield;
                // ---- GETFIELD_R1: R(A) = last[K(C)] ------------------------------ 0x49
                case 0x49:
                    obj = last;
                    goto getfield;
                // ---- GETFIELD_MM: like GETFIELD, always the metamethod path for non-tables 0x58
                case 0x58:
                    obj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                getfield:
                    key = vm_get(m, k + (ins >> 8 & 0x1ff & 0xff) * 8);
                    if ((obj.t & 0xf) == HKS_TTABLE)
                    {
                        r = hksH_getstr(obj.v, key.t, key.v);
                        if ((r.t & 0xf) == 0)
                            r = Hks_GettableEventOutofline(L, obj.t, obj.v, key.t, key.v, pc, 0x20);
                    }
                    else
                    {
                        r = hks_gettable_event(L, obj.t, obj.v, key.t, key.v, pc, 0x20);
                    }
                    last = r;
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, r);
                    pc = cur + 3 * 4;
                    continue;

                // ---- TEST / TEST_R1 ---------------------------------------------- 1 / 0x47
                case 1:
                    last = vm_get(m, ra);
                    goto case 0x47;
                case 0x47:
                {
                    uint truth = hks_truthy(last) ? 1u : 0u;
                    if (truth == (ins >> 8 & 0x1ff & 0xff))
                        pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    else
                        pc = cur + 2 * 4;
                    continue;
                }

                // ---- CALL family --------------------------------------------------
                // 2 CALL_I (Lua closure expected), 3 CALL_C (C function expected),
                // 0x1d CALL_M, 0x1e CALL (generic), 0x45 CALL_I_R1.
                case 0x1e:                                     // CALL: dispatch by callee type, self-specialise
                {
                    uint tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TIFUNCTION)
                        goto call_lua;
                    if (tag == HKS_TCFUNCTION)
                        goto call_c;
                    goto call_m;
                }
                case 0x1d:                                     // CALL_M: __call metamethod shuffle
                call_m:
                {
                    uint tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TCFUNCTION || tag == HKS_TIFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x1e));
                        pc = cur;
                        continue;
                    }
                    uint top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    callTop = hksD_tryfuncTM(L, ra, top);
                    @base = m.U32(L + HL.lua_State.@base);
                    ra = @base + (ins & 0xff) * 8;
                    tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TIFUNCTION)
                    {
                        last = vm_get(m, ra);
                        goto call_lua_body;
                    }
                    if (tag == HKS_TCFUNCTION)
                        goto call_c_body;
                    hks_luaL_error(L, "function expected instead of %s"u8, HksPrintfArg.Str(hks_typenames[tag]));
                    continue;
                }
                case 2:                                        // CALL_I
                call_lua:
                    if ((m.U32(ra) & 0xf) != HKS_TIFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 3));   // -> CALL_C
                        pc = cur;
                        continue;
                    }
                    last = vm_get(m, ra);
                    goto call_lua_body;
                case 0x45:                                     // CALL_I_R1
                call_lua_body:
                {
                    if ((last.t & 0xf) != HKS_TIFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 3));
                        pc = cur;
                        continue;
                    }
                    uint top;
                    if (callTop == 0)
                    {
                        top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    }
                    else
                    {
                        top = callTop;
                        callTop = 0;
                    }
                    cl = m.U32(ra + HL.HksObject.v);
                    nexeccalls++;
                    @base = hksD_precallLua(L, (int)(ins >> 8 & 0x1ff & 0xff) - 1, ra, top, pc);
                    k = m.U32(cl + HL.HksLClosure.k);
                    pc = m.U32(cl + HL.HksLClosure.code);
                    continue;
                }
                case 3:                                        // CALL_C
                call_c:
                    if ((m.U32(ra) & 0xf) != HKS_TCFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x1d));   // -> CALL_M
                        pc = cur;
                        continue;
                    }
                    goto call_c_body;
                call_c_body:
                {
                    uint top;
                    if (callTop == 0)
                    {
                        top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    }
                    else
                    {
                        top = callTop;
                        callTop = 0;
                    }
                    uint ccl = m.U32(ra + HL.HksObject.v);
                    Hks_PushCallInfo(L, (int)(ins >> 8 & 0x1ff & 0xff) - 1, ra, top, pc);
                    uint fn = m.U32(ccl + HL.HksCClosure.fn);
                    int nCcalls = m.I32(L + HL.lua_State.nCcalls) + 1;
                    m.W32(L + HL.lua_State.nCcalls, nCcalls);
                    if (nCcalls > 0x80)
                        hks_luaL_error(L, "C stack overflow: too many (%d) nested C function calls.\n"u8, 0x80);
                    int n = HksNatives.Call(fn, L);
                    m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) - 1);
                    if (n < 0)
                        return (uint)n;                        // coroutine yield path
                    @base = hksD_poscallC_vm(L, (uint)n);
                    continue;
                }

                // ---- EQ / EQ_BK: if ((RK(B) == RK(C)) == A) jump --------------- 4 / 5
                case 4:
                case 5:
                {
                    HksObject b = vm_get(m, vm_RKB(ins, @base, k));
                    HksObject c = vm_get(m, vm_RKC(ins, @base, k));
                    uint tb = b.t & 0xf;
                    uint res = 0;
                    if (tb == (c.t & 0xf))
                    {
                        if (tb == HKS_TNIL)
                        {
                            res = 1;
                        }
                        else
                        {
                            bool eq = (tb == HKS_TBOOLEAN || tb != HKS_TNUMBER) ? b.v == c.v : b.n == c.n;
                            if (eq)
                            {
                                res = 1;
                            }
                            else if (tb == HKS_TTABLE || tb == HKS_TUSERDATA)
                            {
                                HksObject tm = hks_equal_tm(L, b, c, HKS_TM_EQ);
                                if ((tm.t & 0xf) != 0)
                                {
                                    if (vm_stackShort(m, L, 3))
                                        hksD_growstack(L, 3);
                                    uint top = m.U32(L + HL.lua_State.top);
                                    vm_set(m, top, tm);
                                    vm_set(m, top + 8, b);
                                    vm_set(m, top + 16, c);
                                    m.W32(L + HL.lua_State.top, top + 3 * 8);
                                    vm_call_internal(L, 2, 1, pc);
                                    HksObject rr = hks_pop1(m, L);
                                    @base = m.U32(L + HL.lua_State.@base);
                                    res = hks_truthy(rr) ? 1u : 0u;
                                }
                            }
                        }
                    }
                    if (res != (ins & 0xff))
                        pc = cur + 2 * 4;
                    else
                        pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    continue;
                }

                // ---- GETGLOBAL / GETGLOBAL_MEM: R(A) = env[K(Bx)] --------------- 6 / 0x5b
                case 6:
                case 0x5b:
                {
                    HksObject gkey = vm_get(m, k + (ins >> 8 & 0x1ffff) * 8);
                    uint env = m.U32(cl + HL.HksLClosure.env);
                    HksObject gr = hksH_getstr(env, gkey.t, gkey.v);
                    if ((gr.t & 0xf) == 0)
                    {
                        uint mt = m.U32(env + HL.HksTable.metatable);
                        if (mt != 0)
                        {
                            HksObject tm = hks_fasttm(L, mt, HKS_TM_INDEX);
                            if ((tm.t & 0xf) != 0)
                            {
                                gr = hks_gettable_event_tail(L, HKS_TTABLE, env, gkey.t, gkey.v, pc, tm, 0x20);
                                @base = m.U32(L + HL.lua_State.@base);
                                vm_set(m, @base + (ins & 0xff) * 8, gr);
                                last = gr;
                                continue;
                            }
                        }
                        m.W32(ra, HKS_TNIL);                  // tag only: ra->t = HKS_TNIL
                        last = gr;
                        continue;
                    }
                    vm_set(m, ra, gr);
                    last = gr;
                    continue;
                }

                // ---- MOVE ------------------------------------------------------- 7
                case 7:
                    last = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                    vm_set(m, ra, last);
                    continue;

                // ---- SELF: R(A+1) = R(B); R(A) = R(B)[RK(C)] --------------------- 8
                case 8:
                {
                    HksObject sobj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                    HksObject skey = vm_get(m, vm_RKC(ins, @base, k));
                    HksObject sr;
                    vm_set(m, ra + 8, sobj);
                    if ((sobj.t & 0xf) == HKS_TTABLE)
                    {
                        sr = hksH_getstr(sobj.v, skey.t, skey.v);
                        if ((sr.t & 0xf) == 0)
                            sr = Hks_GettableEventOutofline(L, sobj.t, sobj.v, skey.t, skey.v, pc, 0x20);
                    }
                    else
                    {
                        sr = hks_gettable_event(L, sobj.t, sobj.v, skey.t, skey.v, pc, 0x20);
                    }
                    last = sr;
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, sr);
                    continue;
                }

                // ---- RETURN ----------------------------------------------------- 9
                case 9:
                {
                    uint n = (ins >> 17 & 0xff) - 1;          // 0xffffffff = all up to top
                    if (m.U8(cl + HL.HksLClosure.hasOpenUpvals) != 0)
                        hksF_close(L, @base);
                    if (nexeccalls < 1)
                    {
                        if (n == 0xffffffff)
                            return (uint)((int)(m.U32(L + HL.lua_State.top) - ra) >> 3);
                        m.W32(L + HL.lua_State.top, ra + n * 8);
                        return n;
                    }
                    uint ci = m.U32(L + HL.lua_State.ci);
                    nexeccalls--;
                    uint wanted = (uint)m.I32(ci + HL.HksCallInfo.nresults);
                    uint avail = (uint)((int)(m.U32(L + HL.lua_State.top) - ra) >> 3);
                    if (n <= avail)
                        avail = n;
                    n = wanted;
                    if (avail < wanted)
                        n = avail;
                    int nvarargs = m.I16(ci + HL.HksCallInfo.nvarargs);
                    uint res = m.U32(L + HL.lua_State.@base) - (uint)(nvarargs + 1) * 8;
                    for (uint i = 0; i < n; ++i)
                        vm_set(m, res + i * 8, vm_get(m, ra + i * 8));
                    @base = m.U32(ci + HL.HksCallInfo.@base);
                    cl = m.U32(@base - 8 + HL.HksObject.v);
                    uint newtop;
                    if (wanted == 0xffffffff)
                    {
                        newtop = res + n * 8;
                    }
                    else
                    {
                        newtop = @base + (uint)(m.U16(cl + HL.HksLClosure.maxstacksize) + nvarargs) * 8;
                        for (uint p = res + n * 8; p < newtop; p += 8)
                            m.W32(p, HKS_TNIL);
                    }
                    pc = m.U32(ci + HL.HksCallInfo.savedpc);
                    m.W32(L + HL.lua_State.@base, @base);
                    m.W32(L + HL.lua_State.top, newtop);
                    m.W32(L + HL.lua_State.ci, ci - HL.HksCallInfo.Size);
                    k = m.U32(cl + HL.HksLClosure.k);
                    continue;
                }

                // ---- GETTABLE_S: R(A) = R(B)[RK(C)] with a string key ------------ 10
                case 10:
                {
                    uint kp = vm_RKC(ins, @base, k);
                    if ((m.U32(kp) & 0xf) == HKS_TSTRING)
                    {
                        HksObject tobj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                        HksObject tkey = vm_get(m, kp);
                        HksObject tr;
                        if ((tobj.t & 0xf) == HKS_TTABLE)
                        {
                            tr = hksH_getstr(tobj.v, tkey.t, tkey.v);
                            if ((tr.t & 0xf) == 0)
                                tr = Hks_GettableEventOutofline(L, tobj.t, tobj.v, tkey.t, tkey.v, pc, 0x20);
                        }
                        else
                        {
                            tr = hks_gettable_event(L, tobj.t, tobj.v, tkey.t, tkey.v, pc, 0x20);
                        }
                        // RECOVERY FIX (S6-SPEC): retail does not update `last` here. Every GETTABLE_S / _N /
                        // GETTABLE exit (00b69214, 00b69235, 00b6924e, 00b692d4, 00b692f8, 00b69315, 00b693cd,
                        // 00b693ed, 00b69405) jumps to 00b6910a, which stores the result to base[A] only; the
                        // `last` store (00b69102) belongs to GETFIELD / GETFIELD_R1 / GETFIELD_MM.
                        @base = m.U32(L + HL.lua_State.@base);
                        vm_set(m, @base + (ins & 0xff) * 8, tr);
                        pc = cur + 3 * 4;
                        continue;
                    }
                    m.W32(cur, hks_replace_opcode(ins, 0xb));   // -> GETTABLE_N
                    pc = cur;
                    continue;
                }
                // ---- GETTABLE_N: number key ------------------------------------- 0xb
                case 0xb:
                {
                    uint kp = vm_RKC(ins, @base, k);
                    if ((m.U32(kp) & 0xf) == HKS_TNUMBER)
                    {
                        float nkey = m.F32(kp + HL.HksObject.v);
                        HksObject tobj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                        HksObject tr;
                        if ((tobj.t & 0xf) == HKS_TTABLE)
                        {
                            tr = hksH_getnum(tobj.v, nkey);
                            if ((tr.t & 0xf) == 0)
                                tr = hks_gettable_num_table(L, tobj.t, tobj.v, nkey, pc, 0x20);
                        }
                        else
                        {
                            tr = hks_gettable_num_event(L, tobj.t, tobj.v, nkey, pc, 0x20);
                        }
                        // RECOVERY FIX (S6-SPEC): no `last` store (exits to 00b6910a), see GETTABLE_S.
                        @base = m.U32(L + HL.lua_State.@base);
                        vm_set(m, @base + (ins & 0xff) * 8, tr);
                        pc = cur + 3 * 4;
                        continue;
                    }
                    m.W32(cur, hks_replace_opcode(ins, 0xc));   // -> GETTABLE
                    pc = cur;
                    continue;
                }
                // ---- GETTABLE: generic key -------------------------------------- 0xc
                case 0xc:
                {
                    HksObject tobj = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                    uint kp = vm_RKC(ins, @base, k);
                    HksObject tr;
                    if ((tobj.t & 0xf) == HKS_TTABLE)
                    {
                        if ((m.U32(kp) & 0xf) == HKS_TSTRING)
                        {
                            tr = hksH_getstr(tobj.v, m.U32(kp), m.U32(kp + HL.HksObject.v));
                        }
                        else if ((m.U32(kp) & 0xf) == HKS_TNUMBER)
                        {
                            tr = hksH_getnum(tobj.v, m.F32(kp + HL.HksObject.v));
                        }
                        else
                        {
                            uint node = hksH_get_node(tobj.v, vm_get(m, kp));
                            tr = node == 0 ? default : vm_get(m, node + HL.HksNode.val);
                        }
                        if ((tr.t & 0xf) == 0)
                            tr = hks_gettable_obj_table(L, tobj.t, tobj.v, vm_get(m, kp), pc, 0x20);
                    }
                    else
                    {
                        tr = hks_gettable_obj_event(L, tobj.t, tobj.v, vm_get(m, kp), pc, 0x20);
                    }
                    // RECOVERY FIX (S6-SPEC): no `last` store (exits to 00b6910a), see GETTABLE_S.
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, tr);
                    pc = cur + 3 * 4;
                    continue;
                }

                // ---- LOADBOOL: R(A) = B; if C then pc += C ----------------------- 0xd
                case 0xd:
                    m.W32(ra + HL.HksObject.v, ins >> 17 & 0xff);
                    m.W32(ra, HKS_TBOOLEAN);
                    pc = pc + (ins >> 8 & 0x1ff & 0xff) * 4;
                    continue;

                // ---- TFORLOOP ---------------------------------------------------- 0xe
                case 0xe:
                {
                    uint c = ins >> 8 & 0x1ff & 0xff;
                    uint r3 = 0;
                    bool generic = true;
                    if (c == 2 && (m.U32(ra) & 0xf) == HKS_TCFUNCTION)
                    {
                        uint f = m.U32(m.U32(ra + HL.HksObject.v) + HL.HksCClosure.fn);
                        if (f == 0x0064faf0u)            // hks_base_ipairs_aux
                        {
                            float idx = m.F32(ra + 2 * 8 + HL.HksObject.v);
                            HksObject v = hksH_getint(m.U32(ra + 1 * 8 + HL.HksObject.v), (uint)(hks_ftoi_trunc(idx) + 1));
                            vm_set(m, ra + 4 * 8, v);
                            if ((v.t & 0xf) == 0)
                                m.W32(ra + 2 * 8, HKS_TNIL);
                            else
                                m.WF32(ra + 2 * 8 + HL.HksObject.v, idx + 1.0f);
                            r3 = ra + 3 * 8;
                            m.W32(r3, m.U32(ra + 2 * 8));
                            m.W32(r3 + HL.HksObject.v, m.U32(ra + 2 * 8 + HL.HksObject.v));
                            generic = false;
                        }
                        else if (f == 0x00445590u)       // hks_base_next_aux (the `next` C function)
                        {
                            // `v` is a C local whose address hksH_next writes through: a slot of the emulated C stack.
                            uint mark = CStackMark();
                            uint vslot = CStackAlloc(8);
                            HksObject v;
                            if (!hksH_next(m.U32(ra + 1 * 8 + HL.HksObject.v), ra + 2 * 8, vslot))
                            {
                                v = default;
                                m.W32(ra + 2 * 8, HKS_TNIL);
                            }
                            else
                            {
                                v = vm_get(m, vslot);
                            }
                            CStackRelease(mark);
                            r3 = ra + 3 * 8;
                            vm_set(m, r3, vm_get(m, ra + 2 * 8));
                            vm_set(m, ra + 4 * 8, v);
                            generic = false;
                        }
                        else if (f == 0x00968300u)       // LUI_LuaCall_Print (the hpairs sentinel)
                        {
                            r3 = ra + 3 * 8;
                            hksH_next_index(m.U32(ra + 1 * 8 + HL.HksObject.v), ra + 2 * 8, r3, ra + 4 * 8);
                            if ((m.U32(ra + 2 * 8) & 0xf) == 0)
                                m.W32(r3, HKS_TNIL);
                            generic = false;
                        }
                    }
                    if (generic)
                    {
                        // tforloop_generic:
                        if (vm_stackShort(m, L, 3))
                        {
                            hksD_growstack(L, 3);
                            @base = m.U32(L + HL.lua_State.@base);
                            ra = @base + (ins & 0xff) * 8;
                        }
                        uint top = m.U32(L + HL.lua_State.top);
                        vm_set(m, top, vm_get(m, ra));
                        vm_set(m, top + 8, vm_get(m, ra + 8));
                        vm_set(m, top + 16, vm_get(m, ra + 16));
                        m.W32(L + HL.lua_State.top, top + 3 * 8);
                        vm_call_internal(L, 2, (int)c, pc);
                        @base = m.U32(L + HL.lua_State.@base);
                        ra = @base + (ins & 0xff) * 8;
                        for (int i = (int)c - 1; i >= 0; --i)
                        {
                            uint t = m.U32(L + HL.lua_State.top) - 8;
                            vm_set(m, ra + (uint)(3 + i) * 8, vm_get(m, t));
                            m.W32(L + HL.lua_State.top, t);
                        }
                        r3 = ra + 3 * 8;
                        vm_set(m, ra + 2 * 8, vm_get(m, ra + 3 * 8));
                    }
                    if ((m.U32(r3) & 0xf) == 0)
                        pc = cur + 2 * 4;
                    else
                        pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    continue;
                }

                // ---- SETFIELD / SETFIELD_R1: R(A)[K(B)] = RK(C) ------------------ 0xf / 0x4a
                case 0xf:
                    last = vm_get(m, ra);
                    goto case 0x4a;
                case 0x4a:
                {
                    uint val = vm_RKC(ins, @base, k);
                    uint skey = m.U32(k + (ins >> 17 & 0xff) * 8 + HL.HksObject.v);
                    if ((last.t & 0xf) == HKS_TTABLE && m.U32(last.v + HL.HksTable.metatable) == 0)
                        hksH_setstr(last.v, L, skey, vm_get(m, val));
                    else
                        hks_settable_event_outofline_string(L, last.t, last.v, skey, vm_get(m, val), pc, 0x20);
                    @base = m.U32(L + HL.lua_State.@base);
                    continue;
                }

                // ---- SETTABLE_S / _BK: string RK(B) key ------------------------- 0x10 / 0x11
                case 0x10:
                case 0x11:
                {
                    uint kp = vm_RKB(ins, @base, k);
                    if ((m.U32(kp) & 0xf) == HKS_TSTRING)
                    {
                        uint val = vm_RKC(ins, @base, k);
                        if ((m.U32(ra) & 0xf) == HKS_TTABLE && m.U32(m.U32(ra + HL.HksObject.v) + HL.HksTable.metatable) == 0)
                            hksH_setstr(m.U32(ra + HL.HksObject.v), L, m.U32(kp + HL.HksObject.v), vm_get(m, val));
                        else
                            hks_settable_event_outofline_string(L, m.U32(ra), m.U32(ra + HL.HksObject.v),
                                                                m.U32(kp + HL.HksObject.v), vm_get(m, val), pc, 0x20);
                        @base = m.U32(L + HL.lua_State.@base);
                        continue;
                    }
                    m.W32(cur, hks_replace_opcode(ins, 0x12));  // -> SETTABLE_N
                    pc = cur;
                    continue;
                }
                // ---- SETTABLE_N / _BK: number key ------------------------------- 0x12 / 0x13
                case 0x12:
                case 0x13:
                {
                    uint kp = vm_RKB(ins, @base, k);
                    if ((m.U32(kp) & 0xf) == HKS_TNUMBER)
                    {
                        uint val = vm_RKC(ins, @base, k);
                        if ((m.U32(ra) & 0xf) == HKS_TTABLE && m.U32(m.U32(ra + HL.HksObject.v) + HL.HksTable.metatable) == 0)
                            hksH_setnum(m.U32(ra + HL.HksObject.v), L, m.F32(kp + HL.HksObject.v), vm_get(m, val));
                        else
                            hks_settable_event_outofline_number(L, m.U32(ra), m.U32(ra + HL.HksObject.v),
                                                                m.F32(kp + HL.HksObject.v), vm_get(m, val), pc, 0x20);
                        @base = m.U32(L + HL.lua_State.@base);
                        continue;
                    }
                    m.W32(cur, hks_replace_opcode(ins, 0x14));  // -> SETTABLE
                    pc = cur;
                    continue;
                }
                // ---- SETTABLE / _BK: generic key -------------------------------- 0x14 / 0x15
                case 0x14:
                case 0x15:
                {
                    uint kp = vm_RKB(ins, @base, k);
                    uint val = vm_RKC(ins, @base, k);
                    if ((m.U32(ra) & 0xf) == HKS_TTABLE && m.U32(m.U32(ra + HL.HksObject.v) + HL.HksTable.metatable) == 0)
                        hksH_set(m.U32(ra + HL.HksObject.v), L, vm_get(m, kp), vm_get(m, val));
                    else
                        hks_settable_event_outofline(L, m.U32(ra), m.U32(ra + HL.HksObject.v), vm_get(m, kp), vm_get(m, val), pc, 0x20);
                    @base = m.U32(L + HL.lua_State.@base);
                    continue;
                }

                // ---- TAILCALL family ---------------------------------------------
                // 0x16 TAILCALL_I, 0x17 TAILCALL_C, 0x18 TAILCALL_M, 0x25 TAILCALL, 0x44 TAILCALL_I_R1
                case 0x25:                                     // TAILCALL generic
                {
                    uint tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TIFUNCTION)
                    {
                        last = vm_get(m, ra);
                        goto tailcall_lua_body;
                    }
                    if (tag == HKS_TCFUNCTION)
                        goto tailcall_c_body;
                    goto tailcall_m;
                }
                case 0x18:                                     // TAILCALL_M
                tailcall_m:
                {
                    uint tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TIFUNCTION || tag == HKS_TCFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x25));
                        pc = cur;
                        continue;
                    }
                    uint top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    tailTop = hksD_tryfuncTM(L, ra, top);
                    @base = m.U32(L + HL.lua_State.@base);
                    ra = @base + (ins & 0xff) * 8;
                    tag = m.U32(ra) & 0xf;
                    if (tag == HKS_TIFUNCTION)
                    {
                        last = vm_get(m, ra);
                        goto tailcall_lua_body;
                    }
                    if (tag == HKS_TCFUNCTION)
                        goto tailcall_c_body;
                    hks_luaL_error(L, "function expected instead of %s"u8, HksPrintfArg.Str(hks_typenames[tag]));
                    continue;
                }
                case 0x16:                                     // TAILCALL_I
                    if ((m.U32(ra) & 0xf) != HKS_TIFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x17));   // -> TAILCALL_C
                        pc = cur;
                        continue;
                    }
                    last = vm_get(m, ra);
                    goto tailcall_lua_body;
                case 0x44:                                     // TAILCALL_I_R1
                tailcall_lua_body:
                {
                    if ((last.t & 0xf) != HKS_TIFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x17));
                        pc = cur;
                        continue;
                    }
                    uint top;
                    if (tailTop == 0)
                    {
                        top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    }
                    else
                    {
                        top = tailTop;
                        tailTop = 0;
                    }
                    if (m.U8(cl + HL.HksLClosure.hasOpenUpvals) != 0)
                        hksF_close(L, @base);
                    cl = m.U32(ra + HL.HksObject.v);
                    hksD_tailcall(L, ra, top);
                    k = m.U32(cl + HL.HksLClosure.k);
                    @base = m.U32(L + HL.lua_State.@base);
                    pc = m.U32(cl + HL.HksLClosure.code);
                    continue;
                }
                case 0x17:                                     // TAILCALL_C
                    if ((m.U32(ra) & 0xf) != HKS_TCFUNCTION)
                    {
                        m.W32(cur, hks_replace_opcode(ins, 0x18));   // -> TAILCALL_M
                        pc = cur;
                        continue;
                    }
                    goto tailcall_c_body;
                tailcall_c_body:
                {
                    uint ccl = m.U32(ra + HL.HksObject.v);
                    uint top;
                    if (tailTop == 0)
                    {
                        top = (ins >> 17 & 0xff) == 0 ? m.U32(L + HL.lua_State.top) : ra + (ins >> 17 & 0xff) * 8;
                    }
                    else
                    {
                        top = tailTop;
                        tailTop = 0;
                    }
                    Hks_PushCallInfo(L, -1, ra, top, pc);
                    uint fn = m.U32(ccl + HL.HksCClosure.fn);
                    int nCcalls = m.I32(L + HL.lua_State.nCcalls) + 1;
                    m.W32(L + HL.lua_State.nCcalls, nCcalls);
                    if (nCcalls > 0x80)
                        hks_luaL_error(L, "C stack overflow: too many (%d) nested C function calls.\n"u8, 0x80);
                    int n = HksNatives.Call(fn, L);
                    m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) - 1);
                    if (n < 0)
                        return (uint)n;
                    @base = hksD_poscallC_vm(L, (uint)n);
                    continue;
                }

                // ---- LOADK ------------------------------------------------------ 0x19
                case 0x19:
                    vm_set(m, ra, vm_get(m, k + (ins >> 8 & 0x1ffff) * 8));
                    continue;

                // ---- LOADNIL R(A..B) -------------------------------------------- 0x1a
                case 0x1a:
                    for (uint p = ra; p <= @base + (ins >> 17 & 0xff) * 8; p += 8)
                        m.W32(p, HKS_TNIL);
                    continue;

                // ---- SETGLOBAL env[K(Bx)] = R(A) -------------------------------- 0x1b
                case 0x1b:
                {
                    uint gkey = m.U32(k + (ins >> 8 & 0x1ffff) * 8 + HL.HksObject.v);
                    uint env = m.U32(cl + HL.HksLClosure.env);
                    if (m.U32(env + HL.HksTable.metatable) == 0)
                        hksH_setstr(env, L, gkey, vm_get(m, ra));
                    else
                        hks_settable_event_outofline_string(L, HKS_TTABLE, env, gkey, vm_get(m, ra), pc, 0x20);
                    @base = m.U32(L + HL.lua_State.@base);
                    continue;
                }

                // ---- JMP -------------------------------------------------------- 0x1c
                case 0x1c:
                    pc = cur + ((ins >> 8 & 0x1ffff) - 0xfffe) * 4;
                    continue;

                // ---- GETUPVAL --------------------------------------------------- 0x26
                case 0x26:
                    last = vm_get(m, m.U32(m.U32(cl + HL.HksLClosure.upvals + (ins >> 17 & 0xff) * 4) + HL.HksUpVal.v));
                    vm_set(m, ra, last);
                    continue;

                // ---- SETUPVAL / SETUPVAL_R1 -------------------------------------- 0x27 / 0x46
                case 0x27:
                    last = vm_get(m, ra);
                    goto case 0x46;
                case 0x46:
                {
                    uint uv = m.U32(cl + HL.HksLClosure.upvals + (ins >> 17 & 0xff) * 4);
                    vm_set(m, m.U32(uv + HL.HksUpVal.v), last);
                    if (vm_gcMarking(m, L))
                        hksC_barrier(uv, vm_get(m, m.U32(uv + HL.HksUpVal.v)));
                    continue;
                }

                // ---- arithmetic -------------------------------------------------
                case 0x28:
                case 0x29:                                     // ADD
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER && (m.U32(c) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, vm_addss(m.F32(c + HL.HksObject.v), m.F32(b + HL.HksObject.v)));
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_add(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }
                case 0x2a:
                case 0x2b:                                     // SUB
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER && (m.U32(c) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, m.F32(b + HL.HksObject.v) - m.F32(c + HL.HksObject.v));
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_sub(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }
                case 0x2c:
                case 0x2d:                                     // MUL
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(c) & 0xf) == HKS_TNUMBER && (m.U32(b) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, vm_mulss(m.F32(c + HL.HksObject.v), m.F32(b + HL.HksObject.v)));
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_mul(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }
                case 0x2e:
                case 0x2f:                                     // DIV
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER && (m.U32(c) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, m.F32(b + HL.HksObject.v) / m.F32(c + HL.HksObject.v));
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_div(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }
                case 0x30:
                case 0x31:                                     // MOD
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER && (m.U32(c) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, hks_fmod_retail(m.F32(b + HL.HksObject.v), m.F32(c + HL.HksObject.v)));
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_mod(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }
                case 0x32:
                case 0x33:                                     // POW
                {
                    uint b = vm_RKB(ins, @base, k);
                    uint c = vm_RKC(ins, @base, k);
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER && (m.U32(c) & 0xf) == HKS_TNUMBER)
                    {
                        m.WF32(ra + HL.HksObject.v, MathF.Pow(m.F32(b + HL.HksObject.v), m.F32(c + HL.HksObject.v)));   // __libm_sse2_powf
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_pow(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(c), m.U32(c + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }

                // ---- NEWTABLE R(A) = {} (sizes B, C in fb form) ------------------ 0x34
                case 0x34:
                {
                    uint t = hksH_new(L, (int)hks_fb2int(ins >> 17 & 0xff), (int)hks_fb2int(ins >> 8 & 0x1ff & 0xff));
                    @base = m.U32(L + HL.lua_State.@base);
                    ra = @base + (ins & 0xff) * 8;
                    m.W32(ra + HL.HksObject.v, t);
                    m.W32(ra, HKS_TTABLE);
                    last = vm_get(m, ra);
                    continue;
                }

                // ---- UNM -------------------------------------------------------- 0x35
                case 0x35:
                {
                    uint b = @base + (ins >> 17 & 0xff) * 8;
                    if ((m.U32(b) & 0xf) == HKS_TNUMBER)
                    {
                        m.W32(ra + HL.HksObject.v, m.U32(b + HL.HksObject.v) ^ 0x80000000u);
                        m.W32(ra, HKS_TNUMBER);
                        continue;
                    }
                    HksObject ar = hks_arith_unm(L, m.U32(b), m.U32(b + HL.HksObject.v), m.U32(b), m.U32(b + HL.HksObject.v), pc);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, ar);
                    continue;
                }

                // ---- NOT / NOT_R1 ------------------------------------------------ 0x36 / 0x48
                case 0x36:
                    last = vm_get(m, @base + (ins >> 17 & 0xff) * 8);
                    goto case 0x48;
                case 0x48:
                    m.W32(ra + HL.HksObject.v, hks_truthy(last) ? 0u : 1u);
                    m.W32(ra, HKS_TBOOLEAN);
                    continue;

                // ---- LEN -------------------------------------------------------- 0x37
                case 0x37:
                {
                    uint b = @base + (ins >> 17 & 0xff) * 8;
                    uint tag = m.U32(b) & 0xf;
                    if (tag == HKS_TSTRING)
                    {
                        // 00b6ac0a: `and 0x3fffffff; cvtsi2ss` (a signed conversion).
                        m.WF32(ra + HL.HksObject.v, (float)(int)(m.U32(m.U32(b + HL.HksObject.v) + HL.HksString.lenflags) & 0x3fffffffu));
                        m.W32(ra, HKS_TNUMBER);
                    }
                    else if (tag == HKS_TTABLE)
                    {
                        // RECOVERY FIX (S6-SPEC): 00b6abe2 converts on the x87 stack: `fild` (exact), `fadd
                        // 4294967296.0f` when negative (exact in the 64-bit mantissa), one rounding at `fstp dword`.
                        // That is the correctly rounded float of the unsigned count; the old `(float)n + 2^32f`
                        // rounded twice.
                        uint n = hksH_getn(m.U32(b + HL.HksObject.v));
                        m.WF32(ra + HL.HksObject.v, (float)(double)n);
                        m.W32(ra, HKS_TNUMBER);
                    }
                    else
                    {
                        if (vm_stackShort(m, L, 3))
                        {
                            hksD_growstack(L, 3);
                            @base = m.U32(L + HL.lua_State.@base);
                            b = @base + (ins >> 17 & 0xff) * 8;
                        }
                        HksObject nilv = default;
                        callBinaryHandler(L, vm_get(m, b), nilv, HKS_TM_LEN, "#"u8, pc);
                        HksObject lr = hks_pop1(m, L);
                        @base = m.U32(L + HL.lua_State.@base);
                        vm_set(m, @base + (ins & 0xff) * 8, lr);
                    }
                    continue;
                }

                // ---- LT / LT_BK: if ((RK(B) < RK(C)) == A) jump ------------------ 0x38 / 0x39
                case 0x38:
                case 0x39:
                {
                    HksObject b = vm_get(m, vm_RKB(ins, @base, k));
                    HksObject c = vm_get(m, vm_RKC(ins, @base, k));
                    uint res;
                    if ((c.t & 0xf) == HKS_TNUMBER && (b.t & 0xf) == HKS_TNUMBER)
                    {
                        // RECOVERY FIX (S6-SPEC): 00b69f99 `comiss c, b; jbe -> 0`: an unordered compare (NaN) is
                        // 0. The old `(c < b || c == b) ? 0 : 1` gave 1 for NaN.
                        res = c.n > b.n ? 1u : 0u;
                    }
                    else if ((c.t & 0xf) == HKS_TSTRING && (b.t & 0xf) == HKS_TSTRING)
                    {
                        res = hks_strcmp(b.v, c.v) < 0 ? 1u : 0u;
                    }
                    else
                    {
                        HksObject tm = Hks_ArithOpChecked(L, b, c, HKS_TM_LT, "<"u8);
                        if (vm_stackShort(m, L, 3))
                            hksD_growstack(L, 3);
                        uint top = m.U32(L + HL.lua_State.top);
                        vm_set(m, top, tm);
                        vm_set(m, top + 8, b);
                        vm_set(m, top + 16, c);
                        m.W32(L + HL.lua_State.top, top + 3 * 8);
                        vm_call_internal(L, 2, 1, pc);
                        HksObject rr = hks_pop1(m, L);
                        @base = m.U32(L + HL.lua_State.@base);
                        res = hks_truthy(rr) ? 1u : 0u;
                    }
                    if (res == (ins & 0xff))
                        pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    else
                        pc = cur + 2 * 4;
                    continue;
                }

                // ---- LE / LE_BK: if ((RK(B) <= RK(C)) == A) jump ----------------- 0x3a / 0x3b
                case 0x3a:
                case 0x3b:
                {
                    uint a = ins & 0xff;
                    uint bp = vm_RKB(ins, @base, k);
                    uint cp = vm_RKC(ins, @base, k);
                    bool jump;
                    if ((m.U32(bp) & 0xf) == HKS_TNUMBER && (m.U32(cp) & 0xf) == HKS_TNUMBER)
                    {
                        // RECOVERY FIX (S6-SPEC): 00b6a7bf `comiss c, b; jb -> 0`: CF is also set on an unordered
                        // compare, so NaN gives 0. The old `(c < b) ? (a == 0) : (a == 1)` gave 1 for NaN.
                        jump = (m.F32(cp + HL.HksObject.v) >= m.F32(bp + HL.HksObject.v) ? 1u : 0u) == a;
                    }
                    else if ((m.U32(bp) & 0xf) == HKS_TSTRING && (m.U32(cp) & 0xf) == HKS_TSTRING)
                    {
                        jump = (hks_strcmp(m.U32(bp + HL.HksObject.v), m.U32(cp + HL.HksObject.v)) < 1 ? 1u : 0u) == a;
                    }
                    else
                    {
                        HksObject tm = hks_equal_tm(L, vm_get(m, bp), vm_get(m, cp), HKS_TM_LE);
                        if (vm_stackShort(m, L, 3))
                        {
                            hksD_growstack(L, 3);
                            @base = m.U32(L + HL.lua_State.@base);
                            bp = vm_RKB(ins, @base, k);
                            cp = vm_RKC(ins, @base, k);
                        }
                        if ((tm.t & 0xf) != 0)
                        {
                            uint top = m.U32(L + HL.lua_State.top);
                            vm_set(m, top, tm);
                            vm_set(m, top + 8, vm_get(m, bp));
                            vm_set(m, top + 16, vm_get(m, cp));
                            m.W32(L + HL.lua_State.top, top + 3 * 8);
                            vm_call_internal(L, 2, 1, pc);
                            HksObject rr = hks_pop1(m, L);
                            @base = m.U32(L + HL.lua_State.@base);
                            jump = hks_truthy(rr) ? a == 1 : a == 0;
                        }
                        else
                        {
                            // not (c < b) through __lt with the operands swapped
                            HksObject b = vm_get(m, bp);
                            HksObject c = vm_get(m, cp);
                            tm = Hks_ArithOpChecked(L, b, c, HKS_TM_LT, "<"u8);
                            uint top = m.U32(L + HL.lua_State.top);
                            vm_set(m, top, tm);
                            vm_set(m, top + 8, c);
                            vm_set(m, top + 16, b);
                            m.W32(L + HL.lua_State.top, top + 3 * 8);
                            vm_call_internal(L, 2, 1, pc);
                            HksObject rr = hks_pop1(m, L);
                            @base = m.U32(L + HL.lua_State.@base);
                            jump = (!hks_truthy(rr) ? 1u : 0u) == a;
                        }
                    }
                    if (jump)
                        pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    else
                        pc = cur + 2 * 4;
                    continue;
                }

                // ---- CONCAT R(A) = R(B) .. ... .. R(C) --------------------------- 0x3c
                case 0x3c:
                {
                    uint b = ins >> 17 & 0xff;
                    int n = (int)((ins >> 8 & 0x1ff & 0xff) - b) + 1;
                    if (m.U32(L + HL.lua_State.stack_last) < m.U32(L + HL.lua_State.top) + (uint)n * 8)
                    {
                        hksD_growstack(L, n);
                        @base = m.U32(L + HL.lua_State.@base);
                    }
                    uint top = m.U32(L + HL.lua_State.top);
                    m.Copy(top, @base + b * 8, n * 8);
                    m.W32(L + HL.lua_State.top, top + (uint)n * 8);
                    hks_concat(L, n);
                    HksObject cr = hks_pop1(m, L);
                    @base = m.U32(L + HL.lua_State.@base);
                    vm_set(m, @base + (ins & 0xff) * 8, cr);
                    continue;
                }

                // ---- TESTSET: if (truthy(R(B)) == C) { R(A) = R(B); jump } ------- 0x3d
                case 0x3d:
                {
                    uint b = @base + (ins >> 17 & 0xff) * 8;
                    uint truth = hks_truthy(vm_get(m, b)) ? 1u : 0u;
                    if (truth != (ins >> 8 & 0x1ff & 0xff))
                    {
                        pc = cur + 2 * 4;
                        continue;
                    }
                    vm_set(m, ra, vm_get(m, b));
                    pc = cur + ((m.U32(pc) >> 8 & 0x1ffff) - 0xfffd) * 4;
                    continue;
                }

                // ---- FORPREP ---------------------------------------------------- 0x3e
                case 0x3e:
                {
                    float init = 0.0f, limit = 0.0f, step = 0.0f;
                    bool ok = vm_fornum(m, ra, out init);
                    if (ok)
                        ok = vm_fornum(m, ra + 8, out limit);
                    if (ok)
                        ok = vm_fornum(m, ra + 16, out step);
                    if (!ok)
                        hks_luaL_error(L, "number expected for loop variables"u8);
                    float count = (limit - init) / step;
                    // RECOVERY FIX (S6-SPEC): 00b6a63b / 00b6a654 are `comiss x, 0; jae keep` then load -1.0f
                    // (00c26a30): an unordered result (NaN, e.g. step 0 with limit == init) also takes -1, giving
                    // a counter of 0. The old `if (count < 0)` kept NaN, and cvttss2si made the counter 0x80000001
                    // (the loop still did not run, but R(A+1) differed).
                    if (!(count >= 0.0f))
                        count = -1.0f;
                    if (!(1073741824.0f - count >= 0.0f))      // 00c22460 = 2^30
                        count = -1.0f;
                    m.W32(ra + 1 * 8 + HL.HksObject.v, (uint)(hks_ftoi_trunc(count) + 1));
                    m.W32(ra + 2 * 8, HKS_TNUMBER);
                    m.W32(ra + 0 * 8, HKS_TNUMBER);
                    m.W32(ra + 3 * 8, HKS_TNUMBER);
                    m.W32(ra + 1 * 8, HKS_TLIGHTUSERDATA);    // retail tag 2 for the iteration counter
                    m.WF32(ra + 2 * 8 + HL.HksObject.v, step);
                    m.WF32(ra + 3 * 8 + HL.HksObject.v, init);
                    m.WF32(ra + 0 * 8 + HL.HksObject.v, init - step);
                    // jump to the FORLOOP and execute it immediately
                    cur = cur + ((ins >> 8 & 0x1ffff) - 0xfffe) * 4;
                    m.W32(L + HL.lua_State.savedpc, cur);
                    ins = m.U32(cur);
                    ra = @base + (ins & 0xff) * 8;
                    pc = cur + 4;
                    goto case 0x3f;
                }
                // ---- FORLOOP ---------------------------------------------------- 0x3f
                case 0x3f:
                {
                    float next = vm_addss(m.F32(ra + 2 * 8 + HL.HksObject.v), m.F32(ra + 0 * 8 + HL.HksObject.v));
                    if (m.I32(ra + 1 * 8 + HL.HksObject.v) > 0)
                    {
                        m.W32(ra + 1 * 8 + HL.HksObject.v, m.U32(ra + 1 * 8 + HL.HksObject.v) - 1);
                        m.WF32(ra + 0 * 8 + HL.HksObject.v, next);
                        m.W32(ra + 0 * 8, HKS_TNUMBER);
                        m.WF32(ra + 3 * 8 + HL.HksObject.v, next);
                        m.W32(ra + 3 * 8, HKS_TNUMBER);
                        pc = pc + ((ins >> 8 & 0x1ffff) - 0xffff) * 4;
                    }
                    continue;
                }

                // ---- SETLIST ---------------------------------------------------- 0x40
                case 0x40:
                {
                    uint b = ins >> 17 & 0xff;
                    uint c = ins >> 8 & 0x1ff;
                    if (c == 0)
                    {
                        c = m.U32(pc) >> 8 & 0x1ffff;
                        pc = cur + 2 * 4;
                    }
                    uint first = c * 0x32 - 0x32;
                    uint t = m.U32(ra + HL.HksObject.v);
                    uint n = b;
                    if (b == 0)
                    {
                        n = (uint)(((int)(m.U32(L + HL.lua_State.top) - ra) >> 3) - 1);
                        hksH_ensurearray(t, L, first + n);
                    }
                    hksH_setlist(t, L, c * 0x32 - 0x31, first + n, ra + 8);
                    // 00b6ae7f: lua_settop(L, cl->maxstacksize) through the API function 006aee30 (= hks_settop,
                    // body compared instruction by instruction); retail does not reload base afterwards (settop
                    // never moves the stack).
                    hks_settop(L, m.U16(cl + HL.HksLClosure.maxstacksize));
                    continue;
                }

                // ---- CLOSE ------------------------------------------------------- 0x41
                case 0x41:
                    hksF_close(L, ra);
                    continue;

                // ---- CLOSURE R(A) = closure(p[Bx]); then one DATA per upvalue ---- 0x42
                case 0x42:
                {
                    uint p = m.U32(m.U32(m.U32(cl + HL.HksLClosure.p) + HL.HksProto.p) + (ins >> 8 & 0x1ffff) * 4);
                    uint ncl = hksF_newLclosure(L, p, m.U32(cl + HL.HksLClosure.env));
                    uint nup = m.U16(p + HL.HksProto.nups);
                    @base = m.U32(L + HL.lua_State.@base);
                    ra = @base + (ins & 0xff) * 8;
                    m.W32(ra + HL.HksObject.v, ncl);
                    m.W32(ra, HKS_TIFUNCTION);
                    for (uint i = 0; i < nup; ++i)
                        m.W32(ncl + HL.HksLClosure.upvals + i * 4, 0u);
                    for (uint i = 0; i < nup; ++i)
                    {
                        uint d = m.U32(pc);
                        pc += 4;
                        uint idx = d >> 8 & 0x1ffff;
                        uint uv;
                        if ((byte)d == 1)
                        {
                            // a local of this frame: find or create the open upvalue
                            uint slot = @base + idx * 8;
                            for (uv = m.U32(L + HL.lua_State.openupval); uv != 0; uv = m.U32(uv + HL.HksUpVal.nextOpen))
                            {
                                if (m.U32(uv + HL.HksUpVal.v) == slot)
                                    break;
                            }
                            if (uv == 0)
                            {
                                m.W8(cl + HL.HksLClosure.hasOpenUpvals, 1);
                                uv = hksM_newobject(L, 0x18, 0x12);
                                m.W32(uv + HL.HksUpVal.value + HL.HksObject.t, 0u);
                                m.W32(uv + HL.HksUpVal.value + HL.HksObject.v, 0u);
                                m.W32(uv + HL.HksUpVal.v, 0u);
                                m.W32(uv + HL.HksUpVal.nextOpen, 0u);
                                m.W32(uv + HL.HksUpVal.v, slot);
                                m.W32(uv + HL.HksUpVal.nextOpen, m.U32(L + HL.lua_State.openupval));
                                if (vm_gcMarking(m, L))
                                    m.W32(uv + HL.HksUpVal.gch, m.U32(uv + HL.HksUpVal.gch) | 1);
                                m.W32(L + HL.lua_State.openupval, uv);
                            }
                        }
                        else
                        {
                            uv = m.U32(cl + HL.HksLClosure.upvals + idx * 4);
                        }
                        if (vm_gcMarking(m, L))
                            hksC_barrier(ncl, vm_get(m, m.U32(uv + HL.HksUpVal.v)));
                        m.W32(ncl + HL.HksLClosure.upvals + i * 4, uv);
                    }
                    continue;
                }

                // ---- VARARG R(A..A+B-2) = varargs -------------------------------- 0x43
                case 0x43:
                {
                    uint nvar = (uint)(int)m.I16(m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.nvarargs);
                    uint b = ins >> 17 & 0xff;
                    uint n = b - 1;
                    if (nvar < n)
                        n = nvar;
                    {
                        int need = (int)((n * 8 - m.U32(L + HL.lua_State.top) + ra) >> 3);
                        if (need > 0 && m.U32(L + HL.lua_State.stack_last) < m.U32(L + HL.lua_State.top) + (uint)need * 8)
                        {
                            hksD_growstack(L, need);
                            @base = m.U32(L + HL.lua_State.@base);
                            ra = @base + (ins & 0xff) * 8;
                        }
                    }
                    uint src = @base - nvar * 8 - 8;
                    uint i;
                    for (i = 0; i < n; ++i)
                        vm_set(m, ra + i * 8, vm_get(m, src + i * 8));
                    for (; (int)i < (int)b; ++i)
                        m.W32(ra + i * 8, HKS_TNIL);
                    if (b == 0)
                        m.W32(L + HL.lua_State.top, ra + n * 8);
                    continue;
                }

                // ---- struct extension / intrinsics: not used by the menu corpus --
                default:
                    // DATA (0x4c) and every unexecuted opcode fall through like retail's `default: goto next` (the
                    // opcode histogram in tools/lui/golden/opcodes.txt is the coverage gate; the struct opcodes
                    // 0x4b..0x5a never appear). Retail's jump table (00b6b23c) sends 0x1f..0x24 (INTRINSIC_*),
                    // 0x4b..0x57, 0x59, 0x5a and everything above 0x5b straight back to the fetch at 00b69041.
                    continue;
            }
        }
    }

    // FORPREP's operand coercion: a number, or a string that converts (hks_str2number 00697ce0).
    static bool vm_fornum(HksMemory m, uint o, out float value)
    {
        value = 0.0f;
        uint tag = m.U32(o) & 0xf;
        if (tag == HKS_TNUMBER)
        {
            value = m.F32(o + HL.HksObject.v);
            return true;
        }
        if (tag != HKS_TSTRING)
            return false;
        uint s = m.U32(o + HL.HksObject.v);
        return hks_str2number(m.Bytes(s + HL.HksString.data, (int)(m.U32(s + HL.HksString.lenflags) & 0x3fffffffu)), out value);
    }

    // TFORLOOP compares the C closure's function with the retail addresses as immediates, as 00b69000 does
    // (the libraries register those addresses: HksLib*.cs).
}
