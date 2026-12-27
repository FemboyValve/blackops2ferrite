using System.Diagnostics.CodeAnalysis;

namespace T6.Content.Hks;

// ============================================================================
// Call machinery, protected calls, errors, loading, debug introspection: the C# transcription of the BlackOps2
// reconstruction's hks_pc/hks_do.cpp (t6mp.exe addresses in every banner). Where t6mp disagrees with the reference
// C++, t6mp wins and the banner says so ("RETAIL FIX"; the disassembly offsets are cited).
//
// setjmp/longjmp (T6HksPortContract.md, "Errors"): hksD_rawrunprotected links a 0x44-byte HksJmp (a 0x40-byte
// _setjmp3 area + the previous link) on the emulated C stack into L->errorJmp exactly as 0051c520 does, and runs its
// body inside a try whose filter accepts only an HksThrow aimed at THAT HksJmp; hksD_throw (0050b760) records the
// target (the thrower's L->errorJmp) and throws. That is longjmp's semantics even when protected calls on different
// lua_States nest. A thrower with no handler panics, as retail.
//
// lua_Debug records are emulated-C-stack memory (HksState.cs conventions). Their string fields point at retail .rdata
// literals, which this file maps into the VM's address space at their t6mp addresses (hks_rdata) the first time one
// is stored.
// ============================================================================

/// <summary>The body a protected call runs, <c>void (*)(lua_State *, void *, void *, void *)</c> (0051c520's f).
/// The three words are the retail arguments (addresses or integers).</summary>
internal delegate void HksProtectedFunction(uint L, uint a, uint b, uint c);

internal static partial class Hks
{
    // =============================================================================================================
    // Retail .rdata literals the debug records point at
    // =============================================================================================================

    // (t6mp address, text) of every literal hks_Debug fields are set to (addresses read from the instructions that
    // store them: 00448852, 0044adae.., 0095ac9a.., 0095b181.., 00962bf5.., 00590... see each use).
    const uint T6_str_empty = 0x00c18f98;          // ""
    const uint T6_str_stripped = 0x00c55338;       // "(*stripped)"
    const uint T6_str_anonymous = 0x00bfeb54;      // "(anonymous)"
    const uint T6_str_main = 0x00c55074;           // "main"
    const uint T6_str_Lua = 0x00c62894;            // "Lua"
    const uint T6_str_eqC = 0x00be8480;            // "=[C]"
    const uint T6_str_C = 0x00c2c124;              // "C"
    const uint T6_str_tail = 0x00bdff20;           // "tail"
    const uint T6_str_eqTailCall = 0x00c39218;     // "=(tail call)"
    const uint T6_str_question = 0x00c1c694;       // "?"
    const uint T6_str_local = 0x00c01a6c;          // "local"
    const uint T6_str_upvalue = 0x00c2eca0;        // "upvalue"
    const uint T6_str_global = 0x00bd0b34;         // "global"
    const uint T6_str_method = 0x00c5045c;         // "method"
    const uint T6_str_field = 0x00c34f4c;          // "field"
    const uint T6_str_metamethod = 0x00bea5ac;     // "metamethod"
    const uint T6_str___index = 0x00c26730;        // "__index"
    const uint T6_str___newindex = 0x00c63704;     // "__newindex"
    const uint T6_str___eq = 0x00c0e2e4;           // "__eq"
    const uint T6_str___add = 0x00bd1818;          // "__add"
    const uint T6_str___sub = 0x00bd3dc4;          // "__sub"
    const uint T6_str___mul = 0x00bf7258;          // "__mul"
    const uint T6_str___div = 0x00c17f40;          // "__div"
    const uint T6_str___mod = 0x00c686c0;          // "__mod"
    const uint T6_str___pow = 0x00bd16d0;          // "__pow"
    const uint T6_str___unm = 0x00c26270;          // "__unm"

    static readonly Dictionary<uint, byte[]> s_rdataLiterals = new()
    {
        [T6_str_empty] = ""u8.ToArray(),
        [T6_str_stripped] = "(*stripped)"u8.ToArray(),
        [T6_str_anonymous] = "(anonymous)"u8.ToArray(),
        [T6_str_main] = "main"u8.ToArray(),
        [T6_str_Lua] = "Lua"u8.ToArray(),
        [T6_str_eqC] = "=[C]"u8.ToArray(),
        [T6_str_C] = "C"u8.ToArray(),
        [T6_str_tail] = "tail"u8.ToArray(),
        [T6_str_eqTailCall] = "=(tail call)"u8.ToArray(),
        [T6_str_question] = "?"u8.ToArray(),
        [T6_str_local] = "local"u8.ToArray(),
        [T6_str_upvalue] = "upvalue"u8.ToArray(),
        [T6_str_global] = "global"u8.ToArray(),
        [T6_str_method] = "method"u8.ToArray(),
        [T6_str_field] = "field"u8.ToArray(),
        [T6_str_metamethod] = "metamethod"u8.ToArray(),
        [T6_str___index] = "__index"u8.ToArray(),
        [T6_str___newindex] = "__newindex"u8.ToArray(),
        [T6_str___eq] = "__eq"u8.ToArray(),
        [T6_str___add] = "__add"u8.ToArray(),
        [T6_str___sub] = "__sub"u8.ToArray(),
        [T6_str___mul] = "__mul"u8.ToArray(),
        [T6_str___div] = "__div"u8.ToArray(),
        [T6_str___mod] = "__mod"u8.ToArray(),
        [T6_str___pow] = "__pow"u8.ToArray(),
        [T6_str___unm] = "__unm"u8.ToArray(),
    };

    /// <summary>The address of the retail literal at <paramref name="address"/>, mapped (text + NUL) into the current
    /// VM's memory on first use.</summary>
    static uint hks_rdata(uint address)
    {
        var m = M;
        var text = s_rdataLiterals[address];
        if (!m.IsMapped(address, text.Length + 1))
        {
            m.Map(address, (uint)text.Length + 1, $"t6mp .rdata {address:x8} \"{System.Text.Encoding.Latin1.GetString(text)}\"");
            m.Write(address, text);
        }
        return address;
    }

    // strncpy_s(dst, size, src, _TRUNCATE) into VM memory: copies min(strlen(src), size - 1) bytes and terminates.
    static void hks_strncpy_trunc(uint dst, uint size, ReadOnlySpan<byte> src)
    {
        int n = (int)Math.Min((uint)src.Length, size - 1);
        var m = M;
        m.Write(dst, src[..n]);
        m.W8(dst + (uint)n, 0);
    }

    // =============================================================================================================
    // Stack and CallInfo growth
    // =============================================================================================================

    // ---------------------------------------------------------------------------
    // t6mp 005406e0: growstack (hks::CallStack::growApiStack). New size = (old size in slots) * 2 + n + 5 slots
    // (retail computes (stack_last - stack)/8 * 2 + n + 5), copies, fixes every CallInfo base and open upvalue, frees
    // the old stack. When the current stack still fits (the caller raced) the fresh block is freed instead.
    // ---------------------------------------------------------------------------
    public static void hksD_growstack(uint L, int n)
    {
        var m = M;
        uint stack = m.U32(L + HL.lua_State.stack);
        uint stackLast = m.U32(L + HL.lua_State.stack_last);
        int slots = n + 5 + ((int)(stackLast - stack) >> 3) * 2;
        int bytes = slots * 8;
        uint ns = hksM_alloc(L, (uint)bytes, 0xf);
        uint oldtop = L_top(L);
        if (m.U32(L + HL.lua_State.stack_last) < unchecked(oldtop + (uint)(n * 8)))
        {
            uint old = m.U32(L + HL.lua_State.stack);
            uint oldbase = m.U32(L + HL.lua_State.@base);
            int oldbytes = old == 0 ? 0 : (int)(m.U32(L + HL.lua_State.stack_last) - old) + 0x28;
            m.Copy(ns, old, oldbytes);
            m.Fill(ns + (uint)oldbytes, 0, bytes - oldbytes);
            uint baseCi = m.U32(L + HL.lua_State.base_ci);
            // for (ci = L->ci; ci >= L->base_ci; --ci): ci is base_ci - 1 before the first call.
            for (int i = (int)(m.U32(L + HL.lua_State.ci) - baseCi) >> 4; i >= 0; --i)
            {
                uint ci = baseCi + (uint)i * HL.HksCallInfo.Size;
                m.W32(ci + HL.HksCallInfo.@base, ns + (m.U32(ci + HL.HksCallInfo.@base) - old));
            }
            for (uint uv = m.U32(L + HL.lua_State.openupval); uv != 0; uv = m.U32(uv + HL.HksUpVal.nextOpen))
                m.W32(uv + HL.HksUpVal.v, ns + (m.U32(uv + HL.HksUpVal.v) - old));
            m.W32(L + HL.lua_State.stack_last, ns - 0x28 + (uint)slots * 8);
            m.W32(L + HL.lua_State.stack, ns);
            m.W32(L + HL.lua_State.@base, ns + (oldbase - old));
            L_settop(L, ns + (oldtop - old));
            hksM_free(L, old, (uint)oldbytes, 0xf);
            return;
        }
        hksM_free(L, ns, (uint)bytes, 0xf);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006a77b0: growCI (hks::CallStack::grow): doubles the CallInfo array (0x10 each). `this` = &L->base_ci; the
    // entry count is (ci - base_ci) + 1 ([esi+8] - [esi]), equal to end_ci - base_ci at the only call site state
    // (ci + 1 == end_ci).
    // ---------------------------------------------------------------------------
    public static void hksD_growCI(uint L)
    {
        var m = M;
        uint old = m.U32(L + HL.lua_State.base_ci);
        int count = ((int)(m.U32(L + HL.lua_State.ci) - old) >> 4) + 1;
        int oldbytes = old == 0 ? 0 : (int)(m.U32(L + HL.lua_State.end_ci) - old) & ~0xf;
        int newbytes = count * 0x20;
        int ciIndex = (int)(m.U32(L + HL.lua_State.ci) - old) >> 4;
        m.W32(L + HL.lua_State.end_ci, old);
        uint nc = hksM_alloc(L, (uint)newbytes, 0x10);
        m.Copy(nc, old, count * 0x10);
        m.W32(L + HL.lua_State.base_ci, nc);
        m.W32(L + HL.lua_State.end_ci, nc + (uint)newbytes);
        m.W32(L + HL.lua_State.ci, nc + (uint)ciIndex * 0x10);
        hksM_free(L, old, (uint)oldbytes, 0x10);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00523330: tryfuncTM (desc): shift the arguments up one slot and put the __call handler in the function
    // slot. Returns the new top.
    // ---------------------------------------------------------------------------
    public static uint hksD_tryfuncTM(uint L, uint func, uint top)
    {
        var m = M;
        if (m.U32(L + HL.lua_State.stack_last) < top + 8)
        {
            uint old = m.U32(L + HL.lua_State.stack);
            hksD_growstack(L, 1);
            uint ns = m.U32(L + HL.lua_State.stack);
            top = ns + (top - old);
            func = ns + (func - old);
        }
        uint q = top;
        for (uint p = top - 8; func <= p; p -= 8)
        {
            setobj(q, getobj(p));
            q -= 8;
        }
        uint tag = m.U32(func) & 0xf;
        uint mt;
        if (tag == HKS_TTABLE || tag == HKS_TUSERDATA)
        {
            mt = m.U32(m.U32(func + 4) + HL.HksTable.metatable);
        }
        else
        {
            uint g = L_G(L);
            HksObject o = hksH_getstr(m.U32(g + HL.global_State.registry + 4), HKS_TSTRING,
                                      m.U32(g + HL.global_State.typeName + (tag + 1) * 8 + 4));
            mt = (o.t & 0xf) != 0 ? o.v : 0;
        }
        if (mt != 0)
        {
            HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_CALL));
            if ((tm.t & 0xf) != 0)
                setobj(func, tm);
        }
        return top + 8;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00413980: Hks_PushCallInfo (the C-function precall): new CallInfo {base = the CALLER's base, savedpc = pc,
    // tailcalls = 0, nresults}, base/top set, and at least 20 free slots for the C function.
    // ---------------------------------------------------------------------------
    public static uint Hks_PushCallInfo(uint L, int nresults, uint func, uint top, uint pc)
    {
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.Size;
        if (ci == m.U32(L + HL.lua_State.end_ci))
        {
            hksD_growCI(L);
            ci = m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.Size;
        }
        m.W32(L + HL.lua_State.ci, ci);
        m.W16(ci + HL.HksCallInfo.tailcalls, 0);
        m.W16(ci + HL.HksCallInfo.nvarargs, 0);
        m.W32(ci + HL.HksCallInfo.@base, m.U32(L + HL.lua_State.@base));   // the CALLER's base
        m.W32(ci + HL.HksCallInfo.nresults, nresults);
        m.W32(ci + HL.HksCallInfo.savedpc, pc);
        uint @base = func + 8;
        m.W32(L + HL.lua_State.@base, @base);
        L_settop(L, top);
        if ((int)(m.U32(L + HL.lua_State.stack_last) - top) < 0xa0)
        {
            hksD_growstack(L, 0x14);
            @base = m.U32(L + HL.lua_State.@base);
        }
        return @base;
    }

    // t6mp 004ccb20: reverse n objects in place.
    public static void hks_reverse(uint a, int n)
    {
        int i = n / 2;
        uint b = unchecked(a + (uint)((n - 1) * 8));
        for (; i > 0; --i, a += 8, b -= 8)
        {
            HksObject t = getobj(a);
            setobj(a, getobj(b));
            setobj(b, t);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 004e5b10: the Lua-function precall (hks::CallStack::functionCall<0>). Pushes the CallInfo, grows the stack
    // for maxstacksize + 1 slots above top, handles varargs by rotating the extra arguments below the fixed ones (three
    // reversals, nvarargs recorded in the CallInfo), nil-fills missing parameters, and returns the new base.
    // ---------------------------------------------------------------------------
    public static uint hksD_precallLua(uint L, int nresults, uint func, uint top, uint pc)
    {
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.Size;
        if (ci == m.U32(L + HL.lua_State.end_ci))
        {
            hksD_growCI(L);
            ci = m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.Size;
        }
        m.W32(L + HL.lua_State.ci, ci);
        m.W16(ci + HL.HksCallInfo.tailcalls, 0);
        m.W16(ci + HL.HksCallInfo.nvarargs, 0);
        m.W32(ci + HL.HksCallInfo.@base, m.U32(L + HL.lua_State.@base));   // the CALLER's base
        m.W32(ci + HL.HksCallInfo.nresults, nresults);
        m.W32(ci + HL.HksCallInfo.savedpc, pc);
        uint cl = m.U32(func + 4);
        uint nparams = m.U8(cl + HL.HksLClosure.numparams);
        uint maxstack = m.U16(cl + HL.HksLClosure.maxstacksize);
        int nargs = (int)(top - func) >> 3;   // retail iVar8 counts the function slot too
        if (m.U32(L + HL.lua_State.stack_last) < top + maxstack * 8 + 8)
        {
            uint old = m.U32(L + HL.lua_State.stack);
            hksD_growstack(L, (int)(top + maxstack * 8 + 8 - L_top(L)) >> 3);
            uint ns = m.U32(L + HL.lua_State.stack);
            func = ns + (func - old);
            top = ns + (top - old);
        }
        uint @base = func + 8;
        if ((m.U8(cl + HL.HksLClosure.is_vararg) & 2) != 0)
        {
            int extra = ((int)(top - @base) >> 3) - (int)nparams;
            if (extra < 1)
                extra = 0;
            if (extra != 0)
            {
                int @fixed = nargs - extra;
                m.W16(m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.nvarargs, (ushort)(short)extra);
                hks_reverse(func, @fixed);
                hks_reverse(func + (uint)@fixed * 8, extra);
                hks_reverse(func, nargs);
                @base += (uint)extra * 8;
            }
        }
        m.W32(L + HL.lua_State.@base, @base);
        for (uint p = top; p < @base + nparams * 8; p += 8)
            m.W32(p, HKS_TNIL);
        L_settop(L, @base + maxstack * 8);
        return @base;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004928c0: poscall after a C function called from vm_call_internal (hks::CallStack::cFunctionReturn<0>):
    // move nres results to the function slot (base - 1), nil-fill up to nresults, pop the CallInfo.
    // ---------------------------------------------------------------------------
    public static void hksD_poscallC(uint L, uint nres)
    {
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci);
        uint wanted = m.U32(ci + HL.HksCallInfo.nresults);
        uint n = nres;
        uint res = m.U32(L + HL.lua_State.@base) - 8;
        if (wanted <= nres)
            n = wanted;
        uint src = L_top(L) - nres * 8;
        for (uint i = 0; i < n; ++i)
            setobj(res + i * 8, getobj(src + i * 8));
        uint newtop;
        if (wanted == 0xffffffff)
        {
            newtop = res + n * 8;
        }
        else
        {
            newtop = res + wanted * 8;
            for (uint p = res + n * 8; p < newtop; p += 8)
                m.W32(p, HKS_TNIL);
        }
        L_settop(L, newtop);
        m.W32(L + HL.lua_State.@base, m.U32(ci + HL.HksCallInfo.@base));
        m.W32(L + HL.lua_State.ci, ci - HL.HksCallInfo.Size);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00673db0: poscall after a C function called from execute<0>: like 004928c0 but the frame top is restored
    // to base + maxstacksize of the calling Lua closure when a fixed number of results was wanted. Returns the new
    // base.
    // ---------------------------------------------------------------------------
    public static uint hksD_poscallC_vm(uint L, uint nres)
    {
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci);
        uint wanted = m.U32(ci + HL.HksCallInfo.nresults);
        uint n = nres;
        uint res = m.U32(L + HL.lua_State.@base) - 8;
        if (wanted <= nres)
            n = wanted;
        uint src = L_top(L) - nres * 8;
        for (uint i = 0; i < n; ++i)
            setobj(res + i * 8, getobj(src + i * 8));
        uint @base = m.U32(ci + HL.HksCallInfo.@base);
        uint newtop;
        if (wanted == 0xffffffff)
        {
            newtop = res + n * 8;
        }
        else
        {
            newtop = @base + (uint)m.U16(m.U32(@base - 8 + 4) + HL.HksLClosure.maxstacksize) * 8;
            for (uint p = res + n * 8; p < newtop; p += 8)
                m.W32(p, HKS_TNIL);
        }
        L_settop(L, newtop);
        m.W32(L + HL.lua_State.@base, @base);
        m.W32(L + HL.lua_State.ci, ci - HL.HksCallInfo.Size);
        return @base;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005ae3d0: tailcall of a Lua closure: reuse the CallInfo (tailcalls++), drop the previous frame's varargs,
    // move [func..top) down to base-1, then the same vararg rotation / nil fill / top as precall.
    // ---------------------------------------------------------------------------
    public static void hksD_tailcall(uint L, uint func, uint top)
    {
        var m = M;
        uint ci = m.U32(L + HL.lua_State.ci);
        uint cl = m.U32(func + 4);
        m.W16(ci + HL.HksCallInfo.tailcalls, (ushort)(m.U16(ci + HL.HksCallInfo.tailcalls) + 1));
        uint newfunc = unchecked(m.U32(L + HL.lua_State.@base) - (uint)(m.I16(ci + HL.HksCallInfo.nvarargs) * 8) - 8);
        m.W16(ci + HL.HksCallInfo.nvarargs, 0);
        uint dst = newfunc;
        for (uint p = func; p != top; p += 8, dst += 8)
            setobj(dst, getobj(p));
        m.W32(L + HL.lua_State.@base, newfunc + 8);
        uint nparams = m.U8(cl + HL.HksLClosure.numparams);
        uint maxstack = m.U16(cl + HL.HksLClosure.maxstacksize);
        int nargs = ((int)(dst - newfunc) >> 3) - 1;
        if (m.U32(L + HL.lua_State.stack_last) < dst + maxstack * 8 + 8)
        {
            uint old = m.U32(L + HL.lua_State.stack);
            hksD_growstack(L, (int)(dst + maxstack * 8 + 8 - L_top(L)) >> 3);
            uint ns = m.U32(L + HL.lua_State.stack);
            dst = ns + (dst - old);
            newfunc = ns + (newfunc - old);
        }
        uint @base = newfunc + 8;
        if ((m.U8(cl + HL.HksLClosure.is_vararg) & 2) != 0)
        {
            int extra = ((int)(dst - @base) >> 3) - (int)nparams;
            if (extra < 1)
                extra = 0;
            if (extra != 0)
            {
                int @fixed = nargs - extra;
                m.W16(m.U32(L + HL.lua_State.ci) + HL.HksCallInfo.nvarargs, (ushort)(short)extra);
                hks_reverse(newfunc, @fixed);
                hks_reverse(newfunc + (uint)@fixed * 8, extra);
                hks_reverse(newfunc, nargs);
                @base += (uint)extra * 8;
            }
        }
        m.W32(L + HL.lua_State.@base, @base);
        for (uint p = dst; p < @base + nparams * 8; p += 8)
            m.W32(p, HKS_TNIL);
        L_settop(L, @base + maxstack * 8);
    }

    // ---------------------------------------------------------------------------
    // t6mp 005538a0: vm_call_internal(L, nargs, nresults, pc). Calls the value at top-nargs-1 with nargs arguments:
    // C functions through Hks_PushCallInfo with the "C stack overflow" guard at 0x80; Lua functions through the
    // precall and the interpreter selected by g->executeMode (0 for LUI: hks::execute<0>), then the bounded result
    // copy / nil fill / frame pop of a Lua return.
    // ---------------------------------------------------------------------------
    public static void vm_call_internal(uint L, int nargs, int nresults, uint pc)
    {
        var m = M;
        uint oldstack = m.U32(L + HL.lua_State.stack);
        if (nresults > 0 && m.U32(L + HL.lua_State.stack_last) < L_top(L) + (uint)nresults * 8)
            hksD_growstack(L, nresults);
        uint func = unchecked(L_top(L) - (uint)((nargs + 1) * 8));
        uint tag = m.U32(func) & 0xf;
        if (tag != HKS_TIFUNCTION)
        {
            if (tag != HKS_TCFUNCTION)
            {
                L_settop(L, hksD_tryfuncTM(L, func, L_top(L)));
                func = m.U32(L + HL.lua_State.stack) + (func - oldstack);
                tag = m.U32(func) & 0xf;
                if (tag != HKS_TIFUNCTION)
                {
                    if (tag != HKS_TCFUNCTION)
                    {
                        hks_luaL_error(L, "Attempt to call a %s value"u8, hks_typenameArg(tag));
                        return;
                    }
                    vm_call_internal_C(L, nresults, func, pc);
                    return;
                }
            }
            else
            {
                vm_call_internal_C(L, nresults, func, pc);
                return;
            }
        }
        m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) + 1);
        if (m.I32(L + HL.lua_State.nCcalls) > 0x80)
            hks_luaL_error(L, "C stack overflow: too many (%d) nested C function calls.\n"u8, 0x80);
        uint cl = m.U32(func + 4);
        uint nres = 0;
        hksD_precallLua(L, nresults, func, L_top(L), pc);
        int mode = m.I32(L_G(L) + HL.global_State.executeMode);
        if (mode == 0)
            nres = hks_execute0(L, m.U32(cl + HL.HksLClosure.code), 0);
        else if (mode == 1 || mode == 2)
            // hks::execute<1> 00b6b390 / execute<2> 00b6d320 are the debug-hook and referenced-bytecode variants;
            // LUI's state runs mode 0 (005539cb..005539f2).
            throw new HksTrapException(mode == 1 ? 0x00b6b390u : 0x00b6d320u, $"hks::execute<{mode}> is not transcribed");
        // any other mode: no interpreter runs and nres stays 0 (005539c9 / 005539fa)
        uint ci = m.U32(L + HL.lua_State.ci);
        uint wanted = m.U32(ci + HL.HksCallInfo.nresults);
        uint src = L_top(L) - nres * 8;
        uint avail = (L_top(L) - src) >> 3;
        if (avail < nres)
            nres = avail;
        if (wanted <= nres)
            nres = wanted;
        uint res = unchecked(m.U32(L + HL.lua_State.@base) - (uint)((m.I16(ci + HL.HksCallInfo.nvarargs) + 1) * 8));
        for (uint i = 0; i < nres; ++i)
            setobj(res + i * 8, getobj(src + i * 8));
        uint newtop;
        if (wanted == 0xffffffff)
        {
            newtop = res + nres * 8;
        }
        else
        {
            newtop = res + wanted * 8;
            for (uint p = res + nres * 8; p < newtop; p += 8)
                m.W32(p, HKS_TNIL);
        }
        m.W32(L + HL.lua_State.@base, m.U32(ci + HL.HksCallInfo.@base));
        L_settop(L, newtop);
        m.W32(L + HL.lua_State.ci, ci - HL.HksCallInfo.Size);
        m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) - 1);
    }

    // The callC block of 005538a0.
    static void vm_call_internal_C(uint L, int nresults, uint func, uint pc)
    {
        var m = M;
        uint cl = m.U32(func + 4);
        Hks_PushCallInfo(L, nresults, func, L_top(L), pc);
        uint fn = m.U32(cl + HL.HksCClosure.fn);
        m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) + 1);
        if (m.I32(L + HL.lua_State.nCcalls) > 0x80)
            hks_luaL_error(L, "C stack overflow: too many (%d) nested C function calls.\n"u8, 0x80);
        int n = HksNatives.Call(fn, L);
        m.W32(L + HL.lua_State.nCcalls, m.I32(L + HL.lua_State.nCcalls) - 1);
        hksD_poscallC(L, (uint)n);
    }

    // =============================================================================================================
    // Protected calls and errors
    // =============================================================================================================

    const uint HksJmpSize = 0x44;        // 0x40-byte _setjmp3 area + the previous link
    const uint HksJmpPrev = 0x40;

    // The HksJmp hksD_throw is unwinding to (the thrower's L->errorJmp), read by the catch filters.
    [ThreadStatic] static uint t_hksThrowTarget;

    // ---------------------------------------------------------------------------
    // t6mp 0051c520: rawrunprotected (desc): links a jmp_buf into L->errorJmp (the previous one is saved in the
    // buffer's last slot), runs f, unlinks.
    // ---------------------------------------------------------------------------
    public static int hksD_rawrunprotected(uint L, HksProtectedFunction f, uint a, uint b)
    {
        var m = M;
        uint mark = CStackMark();
        uint j = CStackAlloc(HksJmpSize);
        m.W32(j + HksJmpPrev, m.U32(L + HL.lua_State.errorJmp));
        m.W32(L + HL.lua_State.errorJmp, j);
        try
        {
            f(L, a, b, 0);
        }
        catch (HksThrow e) when (t_hksThrowTarget == j)
        {
            t_hksThrowTarget = 0;
            m.W32(L + HL.lua_State.errorStatus, 0);
            m.W32(L + HL.lua_State.errorJmp, m.U32(m.U32(L + HL.lua_State.errorJmp) + HksJmpPrev));
            CStackRelease(mark);
            return e.Status;
        }
        m.W32(L + HL.lua_State.errorJmp, m.U32(m.U32(L + HL.lua_State.errorJmp) + HksJmpPrev));
        CStackRelease(mark);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0050b760: luaD_throw (desc): clears the GC's pinned key (g+0xb0), records -500 in L->errorStatus and
    // longjmps; without a handler it calls the panic function and hksDefaultPanic.
    // ---------------------------------------------------------------------------
    [DoesNotReturn]
    public static void hksD_throw(uint L, int status)
    {
        var m = M;
        uint g = L_G(L);
        uint jmp = m.U32(L + HL.lua_State.errorJmp);
        m.W32(g + HL.global_State.gc + HL.HksGarbageCollector.pinnedValue, 0u);
        m.W32(L + HL.lua_State.errorStatus, HKS_THREADSTATUS_ERROR);
        if (jmp != 0)
        {
            t_hksThrowTarget = jmp;
            throw new HksThrow(status);
        }
        uint panic = m.U32(g + HL.global_State.panic);
        if (panic != 0)
            HksNatives.Call(panic, L);
        hksDefaultPanic(L);
        throw new HksTrapException(T6_hksDefaultPanic, "hksDefaultPanic returned");
    }

    // The shared restore sequence of 00579660 / 006d70b0 after a caught error: close upvalues down to the saved top,
    // reset nCcalls and ci, move the error object to the saved top, restore base, and clear the thread status words
    // when the thread was not already flagged.
    static void hksD_restoreAfterError(uint L, uint oldnCcalls, int ciIndex, int baseIndex, int topIndex, int errIndex,
                                       byte oldFlag)
    {
        var m = M;
        m.W32(L + HL.lua_State.nCcalls, oldnCcalls);
        uint stack = m.U32(L + HL.lua_State.stack);
        hksF_close(L, unchecked(stack + (uint)(topIndex * 8)));
        stack = m.U32(L + HL.lua_State.stack);
        m.W32(L + HL.lua_State.ci, unchecked(m.U32(L + HL.lua_State.base_ci) + (uint)(ciIndex & ~0xf)));
        uint err = L_top(L) - 8;
        uint oldtop = unchecked(stack + (uint)(errIndex * 8));
        L_settop(L, oldtop);
        m.W32(L + HL.lua_State.@base, unchecked(stack + (uint)(baseIndex * 8)));
        setobj(oldtop, getobj(err));
        L_settop(L, oldtop + 8);
        if (m.U8(L + HL.lua_State.flag78) != 0 && oldFlag == 0)
        {
            m.W32(L + HL.lua_State.w1c, 0u);
            m.W32(L + HL.lua_State.w20, -2);
            m.W8(L + HL.lua_State.flag78, 0);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00579660: luaD_pcall (desc) used by the loader: runs f protected and, on success, moves `nresults` values
    // (arg b) down to the saved top.
    // ---------------------------------------------------------------------------
    public static int hksD_pcall(uint L, HksProtectedFunction f, uint a, uint b)
    {
        var m = M;
        byte oldFlag = m.U8(L + HL.lua_State.flag78);
        int ciIndex = (int)(m.U32(L + HL.lua_State.ci) - m.U32(L + HL.lua_State.base_ci));
        uint oldnCcalls = m.U32(L + HL.lua_State.nCcalls);
        uint stack = m.U32(L + HL.lua_State.stack);
        int baseIndex = (int)(m.U32(L + HL.lua_State.@base) - stack) >> 3;
        int topIndex = (int)(L_top(L) - stack) >> 3;
        int nresults = (int)b;
        int status = hksD_rawrunprotected(L, f, a, b);
        if (status == 0)
        {
            stack = m.U32(L + HL.lua_State.stack);
            uint dst = stack + (uint)topIndex * 8;
            if (nresults > 0)
            {
                uint src = L_top(L) - (uint)nresults * 8;
                for (int i = 0; i < nresults; ++i)
                    setobj(dst + (uint)i * 8, getobj(src + (uint)i * 8));
            }
            m.W32(L + HL.lua_State.@base, stack + (uint)baseIndex * 8);
            L_settop(L, stack + (uint)(topIndex + nresults) * 8);
            return 0;
        }
        hksD_restoreAfterError(L, oldnCcalls, ciIndex, baseIndex, topIndex, topIndex, oldFlag);
        return status;
    }

    static void hks_pcall_body(uint L, uint nargs, uint nresults, uint unused) =>
        vm_call_internal(L, (int)nargs, (int)nresults, 0);

    static readonly HksProtectedFunction s_hks_pcall_body = hks_pcall_body;

    // ---------------------------------------------------------------------------
    // t6mp 006d70b0: hksi_lua_pcall(L, nargs, nresults, errfunc). RECOVERY FIX (reference): retail closes upvalues at
    // stack + (top - nargs) (006d7184..006d719c) but writes the error object one slot lower, over the called function
    // (006d71b6: LEA ECX,[ECX + EBP*1 - 8]).
    // ---------------------------------------------------------------------------
    public static int hksi_lua_pcall(uint L, int nargs, int nresults, int errfunc)
    {
        var m = M;
        byte oldFlag = m.U8(L + HL.lua_State.flag78);
        int ciIndex = (int)(m.U32(L + HL.lua_State.ci) - m.U32(L + HL.lua_State.base_ci));
        uint oldnCcalls = m.U32(L + HL.lua_State.nCcalls);
        uint stack = m.U32(L + HL.lua_State.stack);
        int baseIndex = (int)(m.U32(L + HL.lua_State.@base) - stack) >> 3;
        int topIndex = (int)(L_top(L) - stack) >> 3;
        int status = hksD_rawrunprotected(L, s_hks_pcall_body, (uint)nargs, (uint)nresults);
        if (status == 0)
            return 0;
        if (errfunc != 0)
        {
            int idx = topIndex;
            if (errfunc > -1)
                idx = baseIndex - 1;
            uint h = unchecked(m.U32(L + HL.lua_State.stack) + (uint)((idx + errfunc) * 8));
            uint htag = m.U32(h) & 0xf;
            bool handled = false;
            if (htag == HKS_TCFUNCTION || htag == HKS_TIFUNCTION)
            {
                uint top = L_top(L);
                setobj(top, getobj(h));
                L_settop(L, top + 8);
                HksObject tmp = getobj(top);
                setobj(top, getobj(top - 8));
                setobj(top - 8, tmp);
                L_settop(L, top + 8);
                if (hksD_rawrunprotected(L, s_hks_pcall_body, 1, 1) == 0)
                    handled = true;
            }
            if (!handled)
                status = HKS_ERRERR;
        }
        hksD_restoreAfterError(L, oldnCcalls, ciIndex, baseIndex, topIndex - nargs, topIndex - nargs - 1, oldFlag);
        return status;
    }

    // =============================================================================================================
    // Loading
    // =============================================================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00967580: readBytecode adapter (b = the 2-word {reader, name} block 00967a20 builds at ESP+0x20). A false
    // result throws ERRRUN with the message the reader pushed; on success it pushes a Lua closure over the root
    // prototype (env = globals) whose upvalues are fresh closed nil UpVals (0x18 bytes, category 0x12, v pointing at
    // their own value slot).
    // ---------------------------------------------------------------------------
    static void hks_readBytecode_protected(uint L, uint argsp, uint unused1, uint unused2)
    {
        var m = M;
        uint reader = m.U32(argsp);
        uint name = m.U32(argsp + 4);
        if (!hks_BytecodeReader_readBytecode(reader, name))
            hksD_throw(L, HKS_ERRRUN);
        if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 8)
            hksD_growstack(L, 1);
        L_push(L, new HksObject(HKS_TNIL, 0));
        uint cl = hksF_newLclosure(L, m.U32(reader + HL.HksBytecodeReader.root), m.U32(L + HL.lua_State.gt + 4));
        setobj(L_top(L) - 8, HksObject.Of(HKS_TIFUNCTION, cl));
        uint p = m.U32(cl + HL.HksLClosure.p);
        for (uint i = 0; i < m.U16(p + HL.HksProto.nups); ++i)
        {
            uint uv = hksM_newobject(L, 0x18, 0x12);
            m.W32(uv + HL.HksUpVal.value, HKS_TNIL);
            m.W32(uv + HL.HksUpVal.value + 4, 0u);
            m.W32(uv + HL.HksUpVal.v, 0u);
            m.W32(uv + HL.HksUpVal.nextOpen, 0u);
            if (GcPropagating(L))
                m.W32(uv, m.U32(uv) | 1);
            m.W32(cl + HL.HksLClosure.upvals + i * 4, uv);
            m.W32(uv + HL.HksUpVal.v, uv + HL.HksUpVal.value);
        }
    }

    static readonly HksProtectedFunction s_hks_readBytecode_protected = hks_readBytecode_protected;

    // ---------------------------------------------------------------------------
    // t6mp 00967a20: f_parser (desc), `a` = the HksLoadArgs block. The bytecode branch: construct the BytecodeReader
    // (004ab200) on the C stack, read under protection (00579660 with 00967580, nresults 1), destroy it (00638210) and
    // rethrow a failure. The bytecode branch returns straight after the dtor (JZ 00967d22 = epilogue): the
    // specialisation pass 00967530 runs only on the compile path. The source-code branch (0x77c0-byte compiler state,
    // hks::Parser) is not transcribed (LUI only loads compiled RawFiles): a loud trap.
    // ---------------------------------------------------------------------------
    static void hks_f_parser(uint L, uint argsp, uint unused1, uint unused2)
    {
        var m = M;
        uint compilerSettings = m.U32(argsp + HL.HksLoadArgs.compilerSettings);
        uint readfn = m.U32(argsp + HL.HksLoadArgs.reader);
        uint data = m.U32(argsp + HL.HksLoadArgs.data);
        uint chunk = HksReaders.Get(readfn)(L, data, out uint size);
        if (chunk != 0 && size != 0 && m.U8(chunk) == 0x1b)
        {
            uint g = L_G(L);
            int mode = m.I32(g + HL.global_State.executeMode);
            int sharing = m.I32(compilerSettings + 8);
            ReadOnlySpan<byte> msg = default;
            bool fail = false;
            if (mode == 0)
            {
                if (sharing != 0)
                {
                    msg = "Attempting to load bytecode in shared mode into non-shared lua_State."u8;
                    fail = true;
                }
            }
            else if (mode == 2 && sharing != 1 && sharing != 2)
            {
                msg = "Only inplace/referenced bytecode may be loaded into non-shared lua_State."u8;
                fail = true;
            }
            if (fail)
            {
                hks_pushstring(L, msg);
                hksD_throw(L, HKS_ERRSECURE);
            }
            uint mark = CStackMark();
            try
            {
                // 004ab200: BytecodeReader ctor (the block is zeroed by CStackAlloc, as the reference's memset)
                uint r = CStackAlloc(HL.HksBytecodeReader.Size);
                m.W32(r + HL.HksBytecodeReader.L, L);
                uint code = r + HL.HksBytecodeReader.code;
                m.W32(code + HL.HksReader.owner, r);
                m.W32(code + HL.HksReader.L, L);
                m.W32(code + HL.HksReader.readfn, readfn);
                m.W32(code + HL.HksReader.data, data);
                m.W32(code + HL.HksReader.p, chunk);
                m.W32(code + HL.HksReader.avail, size);
                uint debug = r + HL.HksBytecodeReader.debug;
                m.W32(debug + HL.HksReader.owner, r);
                m.W32(debug + HL.HksReader.L, L);
                m.W32(debug + HL.HksReader.readfn, m.U32(argsp + HL.HksLoadArgs.debugReader));
                m.W32(debug + HL.HksReader.data, m.U32(argsp + HL.HksLoadArgs.debugData));
                m.W32(r + HL.HksBytecodeReader.compilerSettings, compilerSettings);
                // 004ab200 links the reader at g+0xd0 (= gc.readers, which the collector's increment walks to mark
                // the protos being built). RECOVERY FIX (S6-GC, reference).
                uint readers = g + HL.global_State.gc + HL.HksGarbageCollector.readers;
                m.W32(r + HL.HksBytecodeReader.nextState, m.U32(readers));
                m.W32(readers, r);
                uint ra = CStackAlloc(8);
                m.W32(ra, r);
                m.W32(ra + 4, m.U32(argsp + HL.HksLoadArgs.chunkname));
                int status = hksD_pcall(L, s_hks_readBytecode_protected, ra, 1);
                // 00638210: dtor (unlink, free the string buffers)
                m.W32(readers, m.U32(r + HL.HksBytecodeReader.nextState));
                uint dbuf = m.U32(debug + HL.HksReader.strbuf);
                if (dbuf != 0)
                    hksM_free(L, dbuf, m.U32(debug + HL.HksReader.strbufSize), 0xc);
                uint cbuf = m.U32(code + HL.HksReader.strbuf);
                if (cbuf != 0)
                    hksM_free(L, cbuf, m.U32(code + HL.HksReader.strbufSize), 0xc);
                if (status != 0)
                    hksD_throw(L, status);
            }
            finally
            {
                CStackRelease(mark);
            }
            return;
        }
        if (m.I32(L_G(L) + HL.global_State.executeMode) == 2)
        {
            hks_pushlstring(L, "Attempt to load source code into a secure state."u8);
            hksD_throw(L, HKS_ERRSECURE);
        }
        throw new HksTrapException(0x00967a20, "f_parser: source chunks need the HavokScript compiler (hks::Parser), which is not transcribed");
    }

    static readonly HksProtectedFunction s_hks_f_parser = hks_f_parser;

    // ---------------------------------------------------------------------------
    // t6mp 00688860: hksi_lua_load. Allocates the 0x94-byte load state (the fixed-string page chain the bytecode
    // reader pins its strings in, 00452760), parses in protected mode, releases the pages (00687080), frees and
    // unlinks it. The six arguments are the
    // HksLoadArgs block 00967a20 reads (built on the emulated C stack): `compilerSettings` is the address of the
    // settings words (&g->compilerSettings), `reader` / `dbgReader` hks_Reader t6mp addresses, `chunkname` the
    // address of the chunk name in VM memory.
    // ---------------------------------------------------------------------------
    public static int hksi_lua_load(uint L, uint compilerSettings, uint reader, uint data, uint dbgReader, uint dbgData,
                                    uint chunkname)
    {
        var m = M;
        uint g = L_G(L);
        uint mark = CStackMark();
        try
        {
            uint args = CStackAlloc(HL.HksLoadArgs.Size);
            m.W32(args + HL.HksLoadArgs.reader, reader);
            m.W32(args + HL.HksLoadArgs.data, data);
            m.W32(args + HL.HksLoadArgs.debugReader, dbgReader);
            m.W32(args + HL.HksLoadArgs.debugData, dbgData);
            m.W32(args + HL.HksLoadArgs.chunkname, chunkname);
            m.W32(args + HL.HksLoadArgs.compilerSettings, compilerSettings);
            uint st = hksM_alloc(L, 0x94, 0x1e);
            if (st == 0)
            {
                L_push(L, getobj(g + HL.global_State.fixedStrings + 2 * 8));
                return HKS_ERRMEM;
            }
            m.W32(st + 4, m.U32(g + HL.global_State.loadStateList));
            m.W32(st, L);
            m.W32(st + 0x23 * 4, 0u);
            m.W32(st + 0x24 * 4, st + 12);
            m.W32(st + 8, st + 12);
            m.W32(g + HL.global_State.loadStateList, st);
            int status = hksD_pcall(L, s_hks_f_parser, args, 1);
            uint cur = m.U32(g + HL.global_State.loadStateList);
            uint prev = m.U32(cur + 4);
            // RETAIL FIX: 006888ef..00688900 release the load state's fixed-string pages (00687080, this = the
            // current load state) on every path, then free the block, then unlink it (0068893c).
            hks_loadStateRelease(cur);
            hksM_free(L, m.U32(g + HL.global_State.loadStateList), 0x94, 0x1e);
            m.W32(g + HL.global_State.loadStateList, prev);
            return status;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // =============================================================================================================
    // Debug introspection
    // =============================================================================================================

    // ---------------------------------------------------------------------------
    // t6mp 00448840: lua_getstack (desc): walks CallInfos down, counting tail calls (+1 each), fills ar->i_ci /
    // i_tailcall and resets the other fields. `ar` is an hks_Debug in VM memory.
    // ---------------------------------------------------------------------------
    public static int hks_lua_getstack(uint L, int level, uint ar)
    {
        var m = M;
        m.W32(ar + HL.hks_Debug.name, 0u);
        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_empty));
        m.W32(ar + HL.hks_Debug.what, 0u);
        m.W32(ar + HL.hks_Debug.source, 0u);
        m.W32(ar + HL.hks_Debug.currentline, -1);
        m.W32(ar + HL.hks_Debug.nups, 0);
        m.W32(ar + HL.hks_Debug.nparams, 0);
        m.W32(ar + HL.hks_Debug.linedefined, -1);
        m.W32(ar + HL.hks_Debug.lastlinedefined, -1);
        m.W8(ar + HL.hks_Debug.short_src, 0);
        m.W32(ar + HL.hks_Debug.i_ci, -1);
        m.W32(ar + HL.hks_Debug.i_tailcall, -1);
        if (level < 0)
            return 0;
        uint baseCi = m.U32(L + HL.lua_State.base_ci);
        int ciIndex = (int)(m.U32(L + HL.lua_State.ci) - baseCi) >> 4;
        for (; ciIndex >= 0; --ciIndex)
        {
            uint ci = baseCi + (uint)ciIndex * 16;
            int tailcalls = m.U16(ci + HL.HksCallInfo.tailcalls);
            if (level < tailcalls + 1)
            {
                m.W32(ar + HL.hks_Debug.i_ci, ciIndex);
                m.W32(ar + HL.hks_Debug.i_tailcall, level > 0 ? 1 : 0);
                return 1;
            }
            level -= tailcalls + 1;
        }
        return 0;
    }

    // The function slot's base of a CallInfo index (0063d860 / 004f37e0 / 0069ec30 / 0044ae2f shape): the current
    // frame's is L->base, an older one's is the next CallInfo's saved base.
    static uint hks_ci_base(uint L, int ciIndex)
    {
        var m = M;
        uint baseCi = m.U32(L + HL.lua_State.base_ci);
        if (ciIndex == (int)(m.U32(L + HL.lua_State.ci) - baseCi) >> 4)
            return m.U32(L + HL.lua_State.@base);
        return m.U32(unchecked(baseCi + (uint)((ciIndex + 1) * 16)) + HL.HksCallInfo.@base);
    }

    // The function object of a CallInfo index (0063d860 shape).
    static uint hks_ci_func(uint L, int ciIndex) => hks_ci_base(L, ciIndex) - 8;

    // t6mp 004f37e0 (this = &L->base_ci): the function at CallInfo index `ci` is a Lua closure.
    static bool hks_ci_isLua(uint L, int ci) => (M.U32(hks_ci_base(L, ci) - 8) & 0xf) == HKS_TIFUNCTION;

    // t6mp 0069ec30 (this = &L->base_ci): the closure at CallInfo index `ci`.
    static uint hks_ci_closure(uint L, int ci) => M.U32(hks_ci_base(L, ci) - 4);

    // ---------------------------------------------------------------------------
    // t6mp 0063d860 (this = &L->base_ci, args (L, ci)): the current instruction of CallInfo index `ci`, 0 when it is
    // not a Lua frame. The pair (L+0x1c, L+0x20) caches the pc of one frame (w1c = pc, w20 = its index; -2 = none);
    // the running frame's pc is L->savedpc; an older frame's is the pc its callee's CallInfo saved, stepped back to
    // the call instruction unless it is the first instruction.
    // ---------------------------------------------------------------------------
    static uint hks_currentpc(uint L, int ci)
    {
        var m = M;
        uint baseCi = m.U32(L + HL.lua_State.base_ci);
        int cur = (int)(m.U32(L + HL.lua_State.ci) - baseCi) >> 4;
        if ((m.U32(hks_ci_base(L, ci) - 8) & 0xf) != HKS_TIFUNCTION || ci == -1)
            return 0;
        if (ci == m.I32(L + HL.lua_State.w20))
            return m.U32(L + HL.lua_State.w1c);
        if (ci == cur)
            return m.U32(L + HL.lua_State.savedpc);
        uint pc = m.U32(unchecked(baseCi + (uint)((ci + 1) * 16)) + HL.HksCallInfo.savedpc);
        if (pc == 0)
            return 0;
        uint cl = hks_ci_closure(L, ci);
        if (pc == m.U32(m.U32(cl + HL.HksLClosure.p) + HL.HksProto.code))
            return pc;
        return pc - 4;
    }

    // t6mp 0095abc0 (eax = ar, ecx = L): the current pc of a lua_Debug frame, 0 for a tail call.
    static uint hks_currentpc_ar(uint L, uint ar)
    {
        var m = M;
        if (m.I32(ar + HL.hks_Debug.i_tailcall) != 0)
            return 0;
        return hks_currentpc(L, m.I32(ar + HL.hks_Debug.i_ci));
    }

    // ---------------------------------------------------------------------------
    // t6mp 00959950 (eax = pc address, edx = proto, arg n): the name of the n-th local variable active at pc, 0 when
    // there is none (luaF_getlocalname shape over the 12-byte {name, startpc, endpc} records).
    // ---------------------------------------------------------------------------
    static uint hks_getlocalname(uint pc, uint p, int n)
    {
        var m = M;
        if (pc == 0)
            return 0;
        uint dbg = m.U32(p + HL.HksProto.debug);
        if (dbg == 0)
            return 0;
        int nloc = m.I32(dbg + HL.HksProtoDebug.sizelocvars);
        if (n > nloc)
            return 0;
        int pcidx = (int)(pc - m.U32(p + HL.HksProto.code)) >> 2;
        uint locvars = m.U32(dbg + HL.HksProtoDebug.locvars);
        for (int i = 0; i < nloc; ++i)
        {
            if (n <= 0)
                return 0;
            uint rec = locvars + (uint)i * 12;
            if (m.I32(rec + 4) <= pcidx && m.I32(rec + 8) >= pcidx)
                n--;
            if (n == 0)
                return m.U32(rec) + HL.HksString.data;
        }
        return 0;
    }

    static uint hks_op(uint ins) => (ins >> 25) & 0x7f;

    // ---------------------------------------------------------------------------
    // t6mp 0095ac90: getFunctionName (retail symbol; edi = ar, arg L). RETAIL FIX: the reference does not have it
    // (its 'n' option only named stripped protos); t6mp calls it for both closure kinds from the 'n' option (00962bd0,
    // 0095b167). It names the function of frame ar->i_ci from the instruction that called it in the caller's frame:
    // the metamethod events (their opcode groups are the jump table at 0095b010/0095b040), or, for the call-like
    // opcodes, a backward scan of the caller's code for the last instruction that wrote the called register (jump
    // table 0095b09c/0095b0bc): local / upvalue / global / method / field. ar->name / ar->namewhat point at retail
    // literals or at constant strings' data.
    // ---------------------------------------------------------------------------
    static void getFunctionName(uint L, uint ar)
    {
        var m = M;
        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_empty));
        m.W32(ar + HL.hks_Debug.name, 0u);
        int level = m.I32(ar + HL.hks_Debug.i_ci);
        if (level < 1 || m.I32(ar + HL.hks_Debug.i_tailcall) != 0)
            return;
        int prev = level - 1;
        uint pc = hks_currentpc(L, prev);
        uint baseCi = m.U32(L + HL.lua_State.base_ci);
        if (m.U16(baseCi + (uint)level * 16 + HL.HksCallInfo.tailcalls) != 0)
            return;
        if (!hks_ci_isLua(L, prev) || pc == 0)
            return;
        uint cl = hks_ci_closure(L, prev);
        uint p = m.U32(cl + HL.HksLClosure.p);
        uint k = m.U32(p + HL.HksProto.k);
        uint ins = m.U32(pc);
        if (hks_op(ins) == 0x4c)   // DATA: step back to the instruction the data words belong to
        {
            uint code0 = m.U32(p + HL.HksProto.code);
            while (pc > code0)
            {
                ins = m.U32(pc - 4);
                pc -= 4;
                if (hks_op(ins) != 0x4c)
                    break;
            }
        }
        void Metamethod(uint name)
        {
            m.W32(ar + HL.hks_Debug.name, hks_rdata(name));
            m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_metamethod));
        }
        switch (hks_op(ins))
        {
            case 0x00: case 0x06: case 0x08: case 0x0a: case 0x0b: case 0x0c: case 0x49: case 0x58: case 0x5b:
                Metamethod(T6_str___index);
                return;
            case 0x0f: case 0x10: case 0x11: case 0x12: case 0x13: case 0x14: case 0x15: case 0x1b: case 0x4a:
                Metamethod(T6_str___newindex);
                return;
            case 0x04: case 0x05:
                Metamethod(T6_str___eq);
                return;
            case 0x28: case 0x29:
                Metamethod(T6_str___add);
                return;
            case 0x2a: case 0x2b:
                Metamethod(T6_str___sub);
                return;
            case 0x2c: case 0x2d:
                Metamethod(T6_str___mul);
                return;
            case 0x2e: case 0x2f:
                Metamethod(T6_str___div);
                return;
            case 0x30: case 0x31:
                Metamethod(T6_str___mod);
                return;
            case 0x32: case 0x33:
                Metamethod(T6_str___pow);
                return;
            case 0x35:
                Metamethod(T6_str___unm);
                return;
            case 0x02: case 0x03: case 0x16: case 0x17: case 0x18: case 0x1d: case 0x1e: case 0x25: case 0x44: case 0x45:
                break;   // call-like: name the called register (0095ad6a)
            default:
                return;
        }
        uint code = m.U32(p + HL.HksProto.code);
        uint reg = ins & 0xff;
        pc -= 4;
        if (pc < code)
            return;
        uint end = code + (uint)m.I32(p + HL.HksProto.sizecode) * 4;
        while (pc < end)
        {
            ins = m.U32(pc);
            uint op = hks_op(ins);
            pc -= 4;
            if (op != 0x4c && (ins & 0xff) == reg && op <= 0x5b)
            {
                switch (op)
                {
                    case 0x02: case 0x03: case 0x1d: case 0x1e: case 0x45:
                        return;
                    case 0x07:   // 0095adc8
                    {
                        uint b = (ins >> 17) & 0xff;
                        if ((int)b < m.U16(p + HL.HksProto.maxstacksize))
                        {
                            // 0095ade7: "local"
                            m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_local));
                            uint dbg = m.U32(p + HL.HksProto.debug);
                            if (dbg != 0 && m.I32(dbg + HL.HksProtoDebug.sizelocvars) != 0)
                                m.W32(ar + HL.hks_Debug.name, hks_getlocalname(pc + 8, p, (int)b + 1));
                            else
                                m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_stripped));
                            return;
                        }
                        reg = b;
                        break;
                    }
                    case 0x26:   // 0095ae12: "upvalue"
                    {
                        uint dbg = m.U32(p + HL.HksProto.debug);
                        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_upvalue));
                        if (dbg == 0)
                        {
                            m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_stripped));
                            return;
                        }
                        int b = (int)((ins >> 17) & 0xff);
                        if (b >= m.I32(dbg + HL.HksProtoDebug.sizeupvalnames))
                            return;
                        m.W32(ar + HL.hks_Debug.name,
                              m.U32(m.U32(dbg + HL.HksProtoDebug.upvalnames) + (uint)b * 4) + HL.HksString.data);
                        return;
                    }
                    case 0x06: case 0x5b:   // 0095ae54: "global"
                    {
                        uint kv = k + ((ins >> 8) & 0x1ffff) * 8;
                        if ((m.U32(kv) & 0xf) != HKS_TSTRING)
                            return;
                        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_global));
                        m.W32(ar + HL.hks_Debug.name, m.U32(kv + 4) + HL.HksString.data);
                        return;
                    }
                    case 0x08:   // 0095ae89: "method"
                    {
                        uint c = (ins >> 8) & 0x1ff;
                        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_method));
                        if (c < 0x100)
                            return;
                        m.W32(ar + HL.hks_Debug.name, m.U32(k + (c & 0xff) * 8 + 4) + HL.HksString.data);
                        return;
                    }
                    case 0x0a: case 0x0c:   // 0095aebd: "field", RK(C)
                    {
                        uint c = (ins >> 8) & 0x1ff;
                        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_field));
                        if (c < 0x100)
                            return;
                        uint kv = k + (c & 0xff) * 8;
                        m.W32(ar + HL.hks_Debug.name, (m.U32(kv) & 0xf) == HKS_TSTRING
                            ? m.U32(kv + 4) + HL.HksString.data : hks_rdata(T6_str_question));
                        return;
                    }
                    case 0x00: case 0x49:   // 0095aefe: "field", K(C)
                    {
                        uint kv = k + ((ins >> 8) & 0xff) * 8;
                        m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_field));
                        m.W32(ar + HL.hks_Debug.name, (m.U32(kv) & 0xf) == HKS_TSTRING
                            ? m.U32(kv + 4) + HL.HksString.data : hks_rdata(T6_str_question));
                        return;
                    }
                    default:
                        break;
                }
            }
            if (pc < code)   // 0095addc: cmp esi, ebp; jae (unsigned)
                return;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00635310: luaO_chunkid (desc), into `out` (VM memory, buflen bytes). Every copy is strncpy_s(..., _TRUNCATE)
    // (00a7d8eb) or its wrapper 0053bcd0 (strncpy_s + dst[size-1] = 0). `source` null = the C NULL.
    // ---------------------------------------------------------------------------
    static void hks_chunkid(uint @out, uint buflen, ReadOnlySpan<byte> source, bool sourceIsNull)
    {
        var m = M;
        if (sourceIsNull)
        {
            Span<byte> buf = stackalloc byte[(int)buflen];
            int n = hks_vsnprintf(buf, "%s?%s"u8, [HksPrintfArg.Str("[string \""u8), HksPrintfArg.Str("\"]"u8)]);
            m.Write(@out, buf[..(n < 0 ? (int)buflen : n + 1)]);
            return;
        }
        if (source.Length > 0 && source[0] == (byte)'@')
        {
            uint l = (uint)source.Length;   // strlen(source), the '@' included (00635346..0063535b)
            if (l > buflen - 7)
            {
                hks_strncpy_trunc(@out, 4, "..."u8);
                uint from = unchecked(l - buflen + 8);   // source + (l - buflen) + 8
                m.W8(@out + 3, 0);
                hks_strncpy_trunc(@out + 3, buflen - 3, source[(int)from..]);
                m.W8(@out + 3 + (buflen - 3) - 1, 0);
                return;
            }
            hks_strncpy_trunc(@out, buflen, source[1..]);
            m.W8(@out + buflen - 1, 0);
            return;
        }
        if (source.Length > 0 && source[0] == (byte)'=')
        {
            uint size = Math.Min((uint)source.Length, buflen);   // strlen(source), the '=' included
            hks_strncpy_trunc(@out, size, source[1..]);
            m.W8(@out + size - 1, 0);
            return;
        }
        hks_strncpy_trunc(@out, 10, "[string \""u8);
        m.W8(@out + 9, 0);
        int nl = source.IndexOfAny((byte)'\n', (byte)'\r');
        uint l2 = nl < 0 ? (uint)source.Length : (uint)nl;   // strcspn(source, "\n\r")
        if (l2 > buflen - 0x11)
        {
            l2 = buflen - 0xe;
            hks_strncpy_trunc(@out + 9, l2 + 1, source);
            m.W8(@out + l2 + 1 + 8, 0);
            hks_strncpy_trunc(@out + l2 + 6, 4, "..."u8);
            m.W8(@out + l2 + 6 + 3, 0);
        }
        else if (l2 < (uint)source.Length)
        {
            hks_strncpy_trunc(@out + 9, l2 + 1, source);
            m.W8(@out + 9 + l2, 0);
            hks_strncpy_trunc(@out + l2 + 9, 4, "..."u8);
            m.W8(@out + l2 + 9 + 3, 0);
            l2 += 3;
        }
        else
        {
            hks_strncpy_trunc(@out + 9, l2 + 1, source);
            m.W8(@out + 9 + l2, 0);
        }
        hks_strncpy_trunc(@out + l2 + 9, 3, "\"]"u8);
        m.W8(@out + l2 + 9 + 2, 0);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00962b80: lua_getinfo_ifunction (the Lua-closure branch of getinfo; eax = ar). Options S l n u f L.
    // RETAIL FIXes against the reference:
    //   'S' of a stripped proto with a T6 hash: short_src is _snprintf(short_src, 0x200, "%u", hash) (the format at
    //       00bf6098 is "%u", 00962cf7), not "?%08x".
    //   'l': a proto without line info but with a hash reports the INSTRUCTION INDEX of the current pc (00962c5e..
    //       00962c8f: (pc - code) >> 2, 0 when there is no pc); with line info the pc comes from currentpc 0095abc0
    //       (which also covers tail calls and the L+0x1c cache), not from the CallInfo alone.
    //   'n': getFunctionName 0095ac90 first; a proto with debug info then takes debug->name when it has one and
    //       "(anonymous)" when nothing named it; a stripped proto is always "(*stripped)" (00962bcf..00962c08).
    //   'L': the lines are stored straight into the array part when they fit, else hks::HashTable::insert
    //       (00962e00..00962e8a), with the write barrier.
    // ---------------------------------------------------------------------------
    static int hks_getinfo_ifunction(uint L, uint cl, ReadOnlySpan<byte> what, uint ar)
    {
        var m = M;
        uint p = m.U32(cl + HL.HksLClosure.p);
        bool wantF = false, wantL = false;
        foreach (byte c in what)
        {
            switch (c)
            {
                case (byte)'L':
                    wantL = true;
                    break;
                case (byte)'S':
                {
                    uint dbg = m.U32(p + HL.HksProto.debug);
                    if (dbg == 0)
                    {
                        uint hash = m.U32(p + HL.HksProto.hash);
                        if (hash == 0)
                        {
                            m.W32(ar + HL.hks_Debug.what, hks_rdata(T6_str_stripped));
                            m.W32(ar + HL.hks_Debug.source, hks_rdata(T6_str_stripped));
                            hks_chunkid(ar + HL.hks_Debug.short_src, 0x200, "(*stripped)"u8, false);
                        }
                        else
                        {
                            m.W32(ar + HL.hks_Debug.what, hks_rdata(T6_str_stripped));
                            Span<byte> buf = stackalloc byte[0x200];
                            int n = hks_vsnprintf(buf, "%u"u8, [hash]);
                            m.Write(ar + HL.hks_Debug.short_src, buf[..(n < 0 ? 0x200 : n + 1)]);
                            m.W32(ar + HL.hks_Debug.source, ar + HL.hks_Debug.short_src);
                        }
                        m.W32(ar + HL.hks_Debug.linedefined, -1);
                        m.W32(ar + HL.hks_Debug.lastlinedefined, -1);
                    }
                    else
                    {
                        m.W32(ar + HL.hks_Debug.what,
                              hks_rdata(m.I32(dbg + HL.HksProtoDebug.linedefined) != 0 ? T6_str_Lua : T6_str_main));
                        uint source = m.U32(dbg + HL.HksProtoDebug.source) + HL.HksString.data;
                        m.W32(ar + HL.hks_Debug.source, source);
                        hks_chunkid(ar + HL.hks_Debug.short_src, 0x200, m.CString(source).ToArray(), false);
                        m.W32(ar + HL.hks_Debug.linedefined, m.I32(dbg + HL.HksProtoDebug.linedefined));
                        m.W32(ar + HL.hks_Debug.lastlinedefined, m.I32(dbg + HL.HksProtoDebug.lastlinedefined));
                    }
                    break;
                }
                case (byte)'f':
                    wantF = true;
                    break;
                case (byte)'l':
                {
                    m.W32(ar + HL.hks_Debug.currentline, -1);
                    uint dbg = m.U32(p + HL.HksProto.debug);
                    if (dbg != 0 && m.I32(dbg + HL.HksProtoDebug.sizelineinfo) != 0 && m.I32(ar + HL.hks_Debug.i_ci) != -1)
                    {
                        uint pc = hks_currentpc_ar(L, ar);
                        uint lineinfo = m.U32(dbg + HL.HksProtoDebug.lineinfo);
                        m.W32(ar + HL.hks_Debug.currentline, pc != 0
                            ? m.I32(unchecked(lineinfo + (uint)(((int)(pc - m.U32(p + HL.HksProto.code)) >> 2) * 4)))
                            : m.I32(lineinfo));
                    }
                    else if (m.U32(p + HL.HksProto.hash) != 0 && m.I32(ar + HL.hks_Debug.i_ci) != -1)
                    {
                        uint pc = hks_currentpc_ar(L, ar);
                        m.W32(ar + HL.hks_Debug.currentline, pc != 0 ? (int)(pc - m.U32(p + HL.HksProto.code)) >> 2 : 0);
                    }
                    break;
                }
                case (byte)'n':
                {
                    getFunctionName(L, ar);
                    uint dbg = m.U32(p + HL.HksProto.debug);
                    if (dbg == 0)
                    {
                        m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_stripped));
                    }
                    else
                    {
                        uint name = m.U32(dbg + HL.HksProtoDebug.name);
                        if (name != 0)
                            m.W32(ar + HL.hks_Debug.name, name + HL.HksString.data);
                        if (m.U32(ar + HL.hks_Debug.name) == 0)
                            m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_anonymous));
                    }
                    break;
                }
                case (byte)'u':
                    m.W32(ar + HL.hks_Debug.nups, (int)m.U16(p + HL.HksProto.nups));
                    m.W32(ar + HL.hks_Debug.nparams, (int)m.U8(p + HL.HksProto.numparams));
                    m.W32(ar + HL.hks_Debug.isvararg, 0);
                    break;
                default:
                    return 0;
            }
        }
        if (wantF)
            L_push(L, HksObject.Of(HKS_TIFUNCTION, cl));
        if (wantL)
        {
            if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 3 * 8)
                hksD_growstack(L, 3);
            uint t = hksH_new(L, 1, 1);
            L_push(L, HksObject.Of(HKS_TTABLE, t));
            uint dbg = m.U32(p + HL.HksProto.debug);
            if (dbg != 0)
            {
                uint n = m.U32(dbg + HL.HksProtoDebug.sizelineinfo);
                for (uint i = 0; i < n; ++i)
                {
                    uint top = L_top(L);
                    setobj(top, new HksObject(HKS_TBOOLEAN, 1));
                    L_settop(L, top + 8);
                    int line = m.I32(m.U32(dbg + HL.HksProtoDebug.lineinfo) + i * 4);
                    uint tbl = m.U32(top - 8 + 4);
                    uint idx = unchecked((uint)line - 1);
                    if (idx < m.U32(tbl + HL.HksTable.sizearray))
                        setobj(m.U32(tbl + HL.HksTable.array) + idx * 8, getobj(top));
                    else
                        hksH_insert(tbl, L, HksObject.Number(line), getobj(top));
                    if (GcPropagating(L))
                        hksC_barrier(tbl, getobj(top));
                    L_settop(L, L_top(L) - 8);
                }
            }
        }
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095b120: the C-closure branch of getinfo (eax = ar). RETAIL FIX: 'n' runs getFunctionName 0095ac90 first
    // (so namewhat is the caller's view), then the closure's debug name, else "(anonymous)".
    // ---------------------------------------------------------------------------
    static int hks_getinfo_cfunction(uint L, uint cl, ReadOnlySpan<byte> what, uint ar)
    {
        var m = M;
        bool wantF = false, wantL = false;
        foreach (byte c in what)
        {
            switch (c)
            {
                case (byte)'L':
                    wantL = true;
                    break;
                case (byte)'S':
                    m.W32(ar + HL.hks_Debug.source, hks_rdata(T6_str_eqC));
                    m.W32(ar + HL.hks_Debug.what, hks_rdata(T6_str_C));
                    m.W32(ar + HL.hks_Debug.linedefined, -1);
                    m.W32(ar + HL.hks_Debug.lastlinedefined, -1);
                    hks_strncpy_trunc(ar + HL.hks_Debug.short_src, 0x200, "[C]"u8);
                    m.W8(ar + HL.hks_Debug.short_src + 0x1ff, 0);
                    break;
                case (byte)'f':
                    wantF = true;
                    break;
                case (byte)'l':
                    m.W32(ar + HL.hks_Debug.currentline, -1);
                    break;
                case (byte)'n':
                {
                    getFunctionName(L, ar);
                    uint dn = m.U32(cl + HL.HksCClosure.debugName);
                    if (dn != 0)
                        m.W32(ar + HL.hks_Debug.name, dn + HL.HksString.data);
                    if (m.U32(ar + HL.hks_Debug.name) == 0)
                        m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_anonymous));
                    break;
                }
                case (byte)'u':
                    m.W32(ar + HL.hks_Debug.nparams, 0);
                    m.W32(ar + HL.hks_Debug.nups, (int)m.I16(cl + HL.HksCClosure.nupvalues));
                    m.W32(ar + HL.hks_Debug.isvararg, m.I16(cl + HL.HksCClosure.flags) & 1);
                    break;
                default:
                    return 0;
            }
        }
        if (wantF)
            L_push(L, HksObject.Of(HKS_TCFUNCTION, cl));
        if (wantL)
        {
            uint top = L_top(L);
            m.W32(top, HKS_TNIL);
            L_settop(L, top + 8);
        }
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0044ad40: hksi_lua_getinfo. `ar` is an hks_Debug in VM memory.
    // ---------------------------------------------------------------------------
    public static int hksi_lua_getinfo(uint L, ReadOnlySpan<byte> what, uint ar)
    {
        var m = M;
        HksObject f;
        if (what.Length > 0 && what[0] == (byte)'>')
        {
            if (((int)(L_top(L) - m.U32(L + HL.lua_State.@base)) & ~7) < 8)
                return 0;
            f = getobj(L_top(L) - 8);
            what = what[1..];
            L_settop(L, L_top(L) - 8);
            m.W32(ar + HL.hks_Debug.i_tailcall, 0);
            m.W32(ar + HL.hks_Debug.i_ci, -1);
        }
        else
        {
            if (m.I32(ar + HL.hks_Debug.i_tailcall) != 0)
            {
                bool wantF = false, wantL = false;
                m.W32(ar + HL.hks_Debug.what, hks_rdata(T6_str_tail));
                m.W32(ar + HL.hks_Debug.source, hks_rdata(T6_str_eqTailCall));
                hks_strncpy_trunc(ar + HL.hks_Debug.short_src, 0x200, "(tail call)"u8);
                m.W8(ar + HL.hks_Debug.short_src + 0x1ff, 0);
                m.W32(ar + HL.hks_Debug.namewhat, hks_rdata(T6_str_empty));
                m.W32(ar + HL.hks_Debug.name, hks_rdata(T6_str_empty));
                foreach (byte c in what)
                {
                    if (c == (byte)'f')
                        wantF = true;
                    else if (c == (byte)'L')
                        wantL = true;
                }
                if (wantF)
                    hks_pushnil(L);
                if (wantL)
                    hks_pushnil(L);
                return 1;
            }
            f = getobj(hks_ci_func(L, m.I32(ar + HL.hks_Debug.i_ci)));
        }
        if ((f.t & 0xf) == HKS_TIFUNCTION)
            return hks_getinfo_ifunction(L, f.v, what, ar);
        if ((f.t & 0xf) == HKS_TCFUNCTION)
            return hks_getinfo_cfunction(L, f.v, what, ar);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00547740: luaL_where (desc): "%s:%d: " of `level`, or "".
    // ---------------------------------------------------------------------------
    public static void hks_luaL_where(uint L, int level)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc(HL.hks_Debug.Size);
            if (hks_lua_getstack(L, level, ar) != 0)
            {
                hksi_lua_getinfo(L, "Sl"u8, ar);
                int line = m.I32(ar + HL.hks_Debug.currentline);
                if (line > 0)
                {
                    hks_pushfstring(L, "%s:%d: "u8, HksPrintfArg.CStr(ar + HL.hks_Debug.short_src), line);
                    return;
                }
            }
            hks_pushlstring(L, ""u8);
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00617860: traceback appended to the top string. RETAIL FIXes against the reference: the thread status
    // gate (L1->status 3 -> -2, 4 -> L1->errorStatus, else 0; anything but -2 / 0 / -100, or a negative level, pushes
    // just "stack traceback:\n"), the options "nSl" (0061791b), and the frame name is ar.name (0061795b reads
    // [esp+0x14] = ar+4), not ar.namewhat.
    // ---------------------------------------------------------------------------
    public static void hks_traceback(uint L, uint L1, int level, int maxlevel)
    {
        var m = M;
        int s = m.I32(L1 + HL.lua_State.status) switch
        {
            3 => -2,
            4 => m.I32(L1 + HL.lua_State.errorStatus),
            _ => 0,
        };
        if (level < 0 || (s != -2 && s != 0 && s != -100))
        {
            hks_pushlstring(L, "stack traceback:\n"u8);
            return;
        }
        int start = (int)(L_top(L) - m.U32(L + HL.lua_State.@base)) >> 3;
        if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 4 * 8)
            hksD_growstack(L, 4);
        hks_pushlstring(L, "stack traceback:"u8);
        if (level >= maxlevel)
            return;
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc(HL.hks_Debug.Size);
            do
            {
                if (hks_lua_getstack(L1, level, ar) == 0 || hksi_lua_getinfo(L1, "nSl"u8, ar) == 0)
                    return;
                hks_pushfstring(L, "\n\t%s:"u8, HksPrintfArg.CStr(ar + HL.hks_Debug.short_src));
                int line = m.I32(ar + HL.hks_Debug.currentline);
                if (line > 0)
                    hks_pushfstring(L, "%d:"u8, line);
                uint name = m.U32(ar + HL.hks_Debug.name);
                if (name != 0 && m.U8(name) != 0)
                {
                    hks_pushfstring(L, " in function '%s'"u8, HksPrintfArg.CStr(name));
                }
                else
                {
                    byte c = m.U8(m.U32(ar + HL.hks_Debug.what));
                    if (c == (byte)'C' || c == (byte)'t')
                        hks_pushlstring(L, " ?"u8);
                    else if (c == (byte)'m')
                        hks_pushlstring(L, " in main chunk"u8);
                    else
                        hks_pushfstring(L, " in function <%s:%d>"u8, HksPrintfArg.CStr(ar + HL.hks_Debug.short_src),
                                        m.I32(ar + HL.hks_Debug.linedefined));
                }
                hks_concat(L, ((int)(L_top(L) - m.U32(L + HL.lua_State.@base)) >> 3) - start);
                level++;
            } while (level < maxlevel);
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    /// <summary>Port diagnostic (the reference's BO2_NOT_RETAIL block in luaL_error): when set, every luaL_error
    /// raised inside a Lua frame logs the proto hash and pc to the VM's <see cref="HksVm.LogSink"/>. Retail has no
    /// such output (its log callback is empty); off by default.</summary>
    public static bool hks_logErrorSites;

    // ---------------------------------------------------------------------------
    // t6mp 004d2db0: luaL_error(L, fmt, ...): where(0) + message + "\n" + traceback(level 0, max 10), concatenated
    // (4 pieces), then throw -100.
    // ---------------------------------------------------------------------------
    [DoesNotReturn]
    public static void hks_luaL_error(uint L, ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        if (hks_logErrorSites)
            hks_logErrorSite(L);
        hks_luaL_where(L, 0);
        hks_pushvfstring(L, fmt, args);
        hks_pushlstring(L, "\n"u8);
        hks_traceback(L, L, 0, 10);
        hks_concat(L, 4);
        hksD_throw(L, HKS_ERRRUN);
    }

    // NOT RETAIL (hks_logErrorSites): name the faulting instruction (retail chunks carry no line info).
    static void hks_logErrorSite(uint L)
    {
        var m = M;
        var sink = HksVm.Current.LogSink;
        uint @base = m.U32(L + HL.lua_State.@base);
        uint savedpc = m.U32(L + HL.lua_State.savedpc);
        if (sink == null || @base <= m.U32(L + HL.lua_State.stack) || (m.U32(@base - 8) & 0xf) != HKS_TIFUNCTION ||
            savedpc == 0)
            return;
        uint cl = m.U32(@base - 4);
        uint p = m.U32(cl + HL.HksLClosure.p);
        uint code = m.U32(cl + HL.HksLClosure.code);
        sink($"[hks] error at proto hash={(p != 0 ? m.U32(p + HL.HksProto.hash) : 0):x8} pc={(int)(savedpc - code) >> 2}\n");
    }

    // ---------------------------------------------------------------------------
    // t6mp 00590040: hksi_luaL_argerror. RETAIL FIX: t6mp uses ar.name throughout (00590099 loads [esp+0x18] =
    // ar+4): "?" when there is none, the "method" comparison (strcmp(name, "method") == 0 -> narg--) and the printed
    // name; the reference used ar.namewhat.
    // ---------------------------------------------------------------------------
    [DoesNotReturn]
    public static void hksi_luaL_argerror(uint L, int narg, ReadOnlySpan<byte> extramsg)
    {
        var m = M;
        var extra = HksPrintfArg.Str(extramsg);
        uint mark = CStackMark();
        uint ar = CStackAlloc(HL.hks_Debug.Size);
        if (hks_lua_getstack(L, 0, ar) == 0)
        {
            CStackRelease(mark);
            hks_luaL_error(L, "bad argument #%d (%s)"u8, narg, extra);
        }
        hksi_lua_getinfo(L, "n"u8, ar);
        uint name = m.U32(ar + HL.hks_Debug.name);
        byte[] nameBytes;
        if (name == 0)
        {
            name = hks_rdata(T6_str_question);
            m.W32(ar + HL.hks_Debug.name, name);
            nameBytes = "?"u8.ToArray();
        }
        else
        {
            nameBytes = m.CString(name).ToArray();
            if (nameBytes.AsSpan().SequenceEqual("method"u8))
                narg--;
        }
        CStackRelease(mark);
        hks_luaL_error(L, "bad argument #%d to '%s' (%s)"u8, narg, HksPrintfArg.Str(nameBytes), extra);
    }

    /// <summary>hksi_luaL_argerror with the message given as a C string in VM memory (e.g. a pushfstring result).</summary>
    [DoesNotReturn]
    public static void hksi_luaL_argerror(uint L, int narg, uint extramsg) =>
        hksi_luaL_argerror(L, narg, M.CString(extramsg).ToArray());

    // The "%s expected, got %s" + argerror sequence inlined in every library body (006d5526.., 00500681.., 00414721..).
    [DoesNotReturn]
    public static void hks_luaL_typeerror(uint L, int narg, ReadOnlySpan<byte> tname)
    {
        uint msg = hks_pushfstring(L, "%s expected, got %s"u8, HksPrintfArg.Str(tname),
                                   HksPrintfArg.Str(hks_typename_idx(L, narg)));
        hksi_luaL_argerror(L, narg, msg);
    }
}
