namespace T6.Content.Hks;

// ============================================================================
// The base library (t6mp luaopen_base 0060a840, luaL_Reg table 00c8c2b0) and the coroutine table (00c8c380): the C#
// transcription of the BlackOps2 reconstruction's hks_pc/hks_lib_base.cpp (t6mp address in every banner; the
// registration addresses read from the t6mp tables). Bodies LUI reaches are transcribed; dofile, load, loadfile,
// loadstring, setfenv, getfenv, newproxy and coroutine.* stay loud traps at their t6mp addresses.
// ============================================================================

internal static partial class Hks
{
    /// <summary>Where the CRT's stdout (printf in <c>print</c>) goes; retail's is a GUI process's absent console, so
    /// the default is to drop the text.</summary>
    public static Action<byte[]>? hks_stdoutSink;

    static void hks_crtPrintf(ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        byte[] text = HksCrt._output(fmt, args, secure: false);
        hks_stdoutSink?.Invoke(text);
    }

    // The "value expected" argument check inlined in every base function.
    static void hks_checkany(uint L, int narg)
    {
        if (hks_isnone(L, narg) != 0)
            hksi_luaL_argerror(L, narg, "value expected"u8);
    }

    static void hks_checktable(uint L, int narg)
    {
        if (hks_lua_type(L, narg) != HKS_TTABLE)
            hks_luaL_typeerror(L, narg, "table"u8);
    }

    static uint L_base(uint L) => M.U32(L + HL.lua_State.@base);

    // t6mp 0095b4b0: type(v) pushes the type-name object (g+0x1bc + tag*8).
    static int hks_base_type(uint L)
    {
        uint tag = M.U32(L_base(L)) & 0xf;
        if (L_top(L) <= L_base(L))
            hksi_luaL_argerror(L, 1, "value expected"u8);
        L_push(L, getobj(L_G(L) + HL.global_State.typeName + (tag + 1) * 8));
        return 1;
    }

    // t6mp 0095b500: istable(v).
    static int hks_base_istable(uint L)
    {
        hks_pushboolean(L, hks_lua_type(L, 1) == HKS_TTABLE ? 1 : 0);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00445590: the `next` C function (also TFORLOOP's fast-path marker). With the key exhausted, retail returns
    // the two slots above base+2 (base[3] nil-tagged, base[4] as it is).
    // ---------------------------------------------------------------------------
    public static int hks_base_next_aux(uint L)
    {
        var m = M;
        hks_checktable(L, 1);
        uint @base = L_base(L);
        hks_settop(L, 2);
        uint mark = CStackMark();
        HksObject val;
        try
        {
            uint pv = CStackAlloc(8);
            if (!hksH_next(m.U32(@base + 4), @base + 8, pv))
            {
                m.W32(@base + 8, HKS_TNIL);
                val = HksObject.Nil;
            }
            else
            {
                val = getobj(pv);
            }
        }
        finally
        {
            CStackRelease(mark);
        }
        setobj(@base + 16, val);
        L_settop(L, @base + 24);
        if ((m.U32(@base + 8) & 0xf) == 0)
        {
            L_settop(L, L_top(L) - 16);
            uint top = L_top(L);
            m.W32(top, HKS_TNIL);
            m.W32(top + 16, HKS_TNIL);
            L_settop(L, top + 32);
        }
        return 2;
    }

    // t6mp 0095c330: next(t, k) = the argument-checked wrapper of 00445590.
    static int hks_base_next(uint L)
    {
        hks_checktable(L, 1);
        return hks_base_next_aux(L);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0064faf0: vm_intern_inext, the ipairs iterator (also TFORLOOP's fast-path marker). Retail writes the index
    // number one slot past the value, copies it into the slot below the value, and drops top back to value + 1.
    // ---------------------------------------------------------------------------
    public static int hks_base_ipairs_aux(uint L)
    {
        var m = M;
        uint @base = L_base(L);
        int i = 0;
        if (@base + 8 < L_top(L))
            i = hks_ftoi_trunc(hks_tonumber_obj(L, getobj(@base + 8)));
        if (i == 0 && hks_isnumber_idx(L, 2) == 0)
            hks_luaL_typeerror(L, 2, "integer"u8);
        uint v = L_top(L);
        setobj(v, hksH_getint(m.U32(L_base(L) + 4), (uint)(i + 1)));
        L_settop(L, v + 8);
        if (L_base(L) <= v && (m.U32(v) & 0xf) == 0)
            return 1;
        m.W32(v + 8, HKS_TNUMBER);
        m.WF32(v + 12, (float)(i + 1));
        L_settop(L, v + 16);
        setobj(v - 8, getobj(v + 8));
        L_settop(L, v + 8);
        return 2;
    }

    // t6mp 0095c3a0 / 0095c4f0 / 0095c440: pairs / ipairs / hpairs. Each pushes its iterator (the upvalue), the table,
    // and nil (pairs: the tag only; ipairs: the number 0; hpairs: nil with a zero value word).
    static int hks_base_pairs(uint L)
    {
        var m = M;
        hks_checktable(L, 1);
        uint self = m.U32(L_base(L) - 8 + 4);
        uint top = L_top(L);
        setobj(top, getobj(self + HL.HksCClosure.upvalue));
        setobj(top + 8, getobj(L_base(L)));
        m.W32(top + 16, HKS_TNIL);
        L_settop(L, top + 24);
        return 3;
    }

    static int hks_base_ipairs(uint L)
    {
        var m = M;
        hks_checktable(L, 1);
        uint self = m.U32(L_base(L) - 8 + 4);
        uint top = L_top(L);
        setobj(top, getobj(self + HL.HksCClosure.upvalue));
        setobj(top + 8, getobj(L_base(L)));
        m.W32(top + 16, HKS_TNUMBER);
        m.W32(top + 20, 0u);
        L_settop(L, top + 24);
        return 3;
    }

    static int hks_base_hpairs(uint L)
    {
        var m = M;
        hks_checktable(L, 1);
        uint self = m.U32(L_base(L) - 8 + 4);
        uint top = L_top(L);
        setobj(top, getobj(self + HL.HksCClosure.upvalue));
        setobj(top + 8, getobj(L_base(L)));
        m.W32(top + 16, HKS_TNIL);
        m.W32(top + 20, 0u);
        L_settop(L, top + 24);
        return 3;
    }

    // t6mp 009652e0: register a global `name` = closure(fn) with one upvalue, the closure(iter) named `helperName`.
    static void hks_register_iterator(uint L, ReadOnlySpan<byte> name, uint fn, uint iter, ReadOnlySpan<byte> helperName)
    {
        hks_pushstring(L, name);
        uint cl = hksF_newCclosure(L, iter, 0, 1, 0);
        L_push(L, HksObject.Of(HKS_TCFUNCTION, cl));
        hks_setdebugname(L, helperName);
        cl = hksF_newCclosure(L, fn, 1, 1, 0);
        setobj(L_top(L) - 8, HksObject.Of(HKS_TCFUNCTION, cl));
        hks_setdebugname(L, name);
        hks_settable(L, L + HL.lua_State.gt, L_top(L) - 16, L_top(L) - 8);
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095f850: unpack(t [, i [, j]]): args 2/3 only when present and not nil, j defaults to objlen(t), i > j
    // returns 0 before the count test, the count wraps in 32 bits ("too many results to unpack" when <= 0), the stack
    // grows through 005406e0, rawgeti i..j.
    // ---------------------------------------------------------------------------
    static int hks_base_unpack(uint L)
    {
        var m = M;
        int i = 1;
        hks_checktable(L, 1);
        if (hks_isnone(L, 2) == 0 && hks_isnil(L, 2) == 0)
            i = hks_luaL_checkinteger(L, 2);
        int e = L_base(L) < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L))) : 0;
        if (hks_isnone(L, 3) == 0 && hks_isnil(L, 3) == 0)
            e = hks_luaL_checkinteger(L, 3);
        if (i > e)
            return 0;
        int n = (int)unchecked((uint)e - (uint)i + 1u);
        if (n < 1)
        {
            hks_luaL_error(L, "too many results to unpack"u8);
            return 0;
        }
        if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + (uint)n * 8)
            hksD_growstack(L, n);
        for (; i <= e; ++i)
        {
            L_push(L, hksH_getint(m.U32(L_base(L) + 4), (uint)i));
            if (i == int.MaxValue)
                break;
        }
        return n;
    }

    // t6mp 0095c5a0: tonumber(v [, base]).
    static int hks_base_tonumber(uint L)
    {
        var m = M;
        int @base = 10;
        hks_checkany(L, 1);
        if (hks_isnone(L, 2) == 0 && hks_isnil(L, 2) == 0)
            @base = hks_luaL_checkinteger(L, 2);
        hks_settop(L, 1);
        if (@base != 10)
        {
            uint s = hks_luaL_checklstring(L, 1, out _);
            if ((uint)(@base - 2) > 0x22)
                hksi_luaL_argerror(L, 2, "base out of range"u8);
            var subject = m.CString(s);
            uint v = HksCrt.strtoul(subject, out int end, @base);
            if (end != 0)
            {
                while (end < subject.Length && HksCrt.isspace(subject[end]))
                    end++;
                if (end >= subject.Length)
                {
                    // FILD (int32) + FADD 2^32 (flt_C0D670) when negative + FSTP dword: one float rounding of the
                    // exact unsigned value (0095c7ba..0095c7c8)
                    float f = (int)v < 0 ? (float)((double)(int)v + 4294967296.0) : (float)(int)v;
                    hks_pushnumber(L, f);
                    return 1;
                }
            }
            hks_pushnil(L);
            return 1;
        }
        if (L_base(L) < L_top(L))
        {
            HksObject o = getobj(L_base(L));
            if ((o.t & 0xf) == HKS_TNUMBER)
                return 1;
            float f = 0.0f;
            if ((o.t & 0xf) == HKS_TSTRING && !hks_str2number(hks_strbytes(o.v), out f))
                f = 0.0f;
            if (f != 0.0f)
            {
                hks_pushnumber(L, f);
                return 1;
            }
        }
        if (L_base(L) < L_top(L) && hks_isnumber_idx(L, 1) != 0)
        {
            hks_pushnumber(L, hks_tonumber_obj(L, getobj(L_base(L))));
            return 1;
        }
        hks_pushnil(L);
        return 1;
    }

    // t6mp 0095ea70: hks::base_tostring: "value expected", settop(1), luaL_getmetafield "__tostring" + call(1, 1), else
    // 00695e10.
    static int hks_base_tostring(uint L)
    {
        hks_checkany(L, 1);
        hks_settop(L, 1);
        if (hks_luaL_getmetafield(L, 1, "__tostring"u8) != 0)
        {
            hks_pushvalue(L, 1);
            vm_call_internal(L, 1, 1, 0);
            return 1;
        }
        hks_tostring_index(L, 1);
        return 1;
    }

    // t6mp 0095b590: rawequal(a, b).
    static int hks_base_rawequal(uint L)
    {
        int eq = 0;
        hks_checkany(L, 1);
        hks_checkany(L, 2);
        uint a = L_base(L);
        uint b = a + 8;
        if (a < L_top(L) && b < L_top(L))
        {
            HksObject oa = getobj(a);
            HksObject ob = getobj(b);
            if ((oa.t & 0xf) == (ob.t & 0xf))
            {
                uint tag = oa.t & 0xf;
                if (tag == HKS_TNIL)
                    eq = 1;
                else if (tag == HKS_TBOOLEAN || tag != HKS_TNUMBER)
                    eq = oa.v == ob.v ? 1 : 0;
                else
                    eq = oa.n == ob.n ? 1 : 0;
            }
        }
        hks_pushboolean(L, eq);
        return 1;
    }

    // t6mp 0095c800: rawget(t, k).
    static int hks_base_rawget(uint L)
    {
        hks_checktable(L, 1);
        hks_checkany(L, 2);
        hks_settop(L, 2);
        hks_rawget(L, getobj(L_base(L)), getobj(L_base(L) + 8), out HksObject r);
        setobj(L_base(L) + 8, r);
        return 1;
    }

    // t6mp 0095c8d0: rawset(t, k, v).
    static int hks_base_rawset(uint L)
    {
        hks_checktable(L, 1);
        hks_checkany(L, 2);
        hks_checkany(L, 3);
        hks_settop(L, 3);
        uint @base = L_base(L);
        hksH_set(M.U32(@base + 4), L, getobj(@base + 8), getobj(@base + 16));
        L_settop(L, L_top(L) - 16);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095fa70: select(n, ...): the count is taken before the "value expected" check; ANY non-number first
    // argument returns nargs - 1; the index is truncated; a negative index adds nargs; 0 or still negative raises
    // "index out of bound"; the result count is max(nargs - i, 0).
    // ---------------------------------------------------------------------------
    static int hks_base_select(uint L)
    {
        int n = hks_gettop(L);
        hks_checkany(L, 1);
        if (L_top(L) <= L_base(L) || hks_isnumber_idx(L, 1) == 0)
        {
            hks_pushnumber(L, (float)(n - 1));
            return 1;
        }
        int i = hks_ftoi_trunc(hks_tonumber_obj(L, getobj(L_base(L))));
        bool neg = false;
        if (i < 0)
        {
            i += n;
            neg = i < 0;
        }
        if (i != 0 && !neg)
        {
            int r = n - i;
            return r < 1 ? 0 : r;
        }
        hks_luaL_error(L, "index out of bound"u8);
        return 0;
    }

    // t6mp 00965140: pcall(f, ...).
    static int hks_base_pcall(uint L)
    {
        hks_checkany(L, 1);
        int status = hksi_lua_pcall(L, hks_gettop(L) - 1, -1, 0);
        hks_pushboolean(L, status == 0 ? 1 : 0);
        hks_insert(L, 1);
        return hks_gettop(L);
    }

    // t6mp 0095e940: error(msg [, level]).
    static int hks_base_error(uint L)
    {
        int level = 1;
        if (hks_isnone(L, 2) == 0 && hks_isnil(L, 2) == 0)
            level = hks_luaL_checkinteger(L, 2);
        hks_settop(L, 1);
        uint tag = M.U32(L_base(L)) & 0xf;
        if (level > 0 && L_base(L) < L_top(L) && (tag == HKS_TSTRING || tag == HKS_TNUMBER))
        {
            hks_luaL_where(L, level);
            hks_insert(L, 1);
            hks_pushlstring(L, "\n"u8);
            hks_traceback(L, L, level - 1, 10);
            hks_concat(L, 4);
        }
        hksD_throw(L, HKS_ERRRUN);
        return 0;
    }

    // t6mp 0095f980: assert(v [, msg]).
    static int hks_base_assert(uint L)
    {
        hks_checkany(L, 1);
        int ok = hks_toboolean(L, 1);
        uint msg = 0;
        if (hks_isnone(L, 2) == 0 && hks_isnil(L, 2) == 0)
            msg = hks_luaL_checklstring(L, 2, out _);
        if (ok != 0)
            return hks_gettop(L);
        // luaL_error(L, msg): the message itself is the format (a '%' conversion in it reads missing arguments, UB in
        // retail, a trap here)
        hks_luaL_error(L, msg == 0 ? "assertion failed"u8 : M.CString(msg).ToArray());
        return 0;
    }

    // t6mp 00967440: collectgarbage(opt [, arg]) over the option table 00c8db40.
    static readonly byte[][] hks_gc_opts =
    [
        "stop"u8.ToArray(), "restart"u8.ToArray(), "collect"u8.ToArray(), "count"u8.ToArray(),
        "setstepmul"u8.ToArray(), "setpause"u8.ToArray(), "step"u8.ToArray(),
    ];
    static readonly int[] hks_gc_optnum = [0, 1, 2, 3, 7, 6, 5];

    static int hks_base_collectgarbage(uint L)
    {
        int o = hks_luaL_checkoption(L, 1, "collect"u8.ToArray(), hks_gc_opts);
        int arg = -1;
        if (hks_isnone(L, 2) == 0 && hks_isnil(L, 2) == 0)
            arg = hks_luaL_checkinteger(L, 2);
        int res = hks_lua_gc(L, hks_gc_optnum[o], arg);
        if (hks_gc_optnum[o] == 3)
        {
            uint b = M.U32(L_G(L) + HL.global_State.totalbytes) & 0x800003ffu;
            if ((int)b < 0)
                b = unchecked((b - 1 | 0xfffffc00u) + 1);
            hks_pushnumber(L, (float)(int)b * 0.0009765625f + (float)res);
            return 1;
        }
        if (hks_gc_optnum[o] == 5)
        {
            hks_pushboolean(L, res != 0 ? 1 : 0);
            return 1;
        }
        hks_pushnumber(L, (float)res);
        return 1;
    }

    // t6mp 0095bce0: getmetatable(v).
    static int hks_base_getmetatable(uint L)
    {
        hks_checkany(L, 1);
        if (hks_getmetatable_idx(L, 1) == 0)
        {
            hks_pushnil(L);
            return 1;
        }
        hks_getfield(L, -1, "__metatable"u8);
        if (hks_isnil(L, -1) != 0)
            L_settop(L, L_top(L) - 8);
        return 1;
    }

    // t6mp 00965040: setmetatable(t, mt).
    static int hks_base_setmetatable(uint L)
    {
        hks_checktable(L, 1);
        int t2 = hks_lua_type(L, 2);
        if (t2 != HKS_TTABLE && t2 != HKS_TNIL)
            hksi_luaL_argerror(L, 2, "nil or table expected"u8);
        if (hks_luaL_getmetafield(L, 1, "__metatable"u8) != 0)
        {
            hks_luaL_error(L, "cannot change the metatable"u8);
            return 0;
        }
        hks_settop(L, 2);
        if (L_base(L) < L_top(L))
        {
            hks_setmetatable(L, L_base(L), L_base(L) + 8);
            L_settop(L, L_top(L) - 8);
        }
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006e3eb0: print(...). For i = 1..n: the global "tostring" (L->gt read before the key push, then
    // hks_gettable), pushvalue(i), call(1, 1), tolstring of top-1 (0 when top-1 < base), printf("%s"), "\t" between
    // arguments, "\n" at the end. Retail quirks kept: the tostring results are never popped, a non-string result
    // prints the CRT's "(null)", no "'tostring' must return a string" error. LUI_Init later replaces the global with
    // LUI_LuaCall_Print (00968300).
    // ---------------------------------------------------------------------------
    static int hks_base_print(uint L)
    {
        int n = hks_gettop(L);
        int i = 1;
        if (n < 1)
        {
            hks_crtPrintf("\n"u8);
            return 0;
        }
        do
        {
            HksObject gt = getobj(L + HL.lua_State.gt);
            hks_pushlstring(L, "tostring"u8);
            HksObject k = getobj(L_top(L) - 8);
            HksObject r = hks_gettable(L, gt.t, gt.v, k.t, k.v);
            uint top = L_top(L);
            setobj(top - 8, r);
            L_settop(L, top);
            hks_pushvalue(L, i);
            vm_call_internal(L, 1, 1, 0);
            uint s = L_top(L) - 8 < L_base(L) ? 0 : hks_tolstring(L, L_top(L) - 8, out _);
            hks_crtPrintf("%s"u8, HksPrintfArg.CStr(s));
            if (i < n)
                hks_crtPrintf("\t"u8);
            ++i;
        } while (i <= n);
        hks_crtPrintf("\n"u8);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00965200: xpcall(f, err): "value expected" on argument 2, settop(2), the handler rotated below f,
    // hksi_lua_pcall(L, 0, LUA_MULTRET, 1), the status boolean replaces the handler slot.
    // ---------------------------------------------------------------------------
    static int hks_base_xpcall(uint L)
    {
        if (L_base(L) + 8 >= L_top(L))
            hksi_luaL_argerror(L, 2, "value expected"u8);
        uint nt = L_base(L) + 16;
        for (uint p = L_top(L); p < nt; p += 8)
            M.W32(p, HKS_TNIL);
        L_settop(L, nt);
        int n = (int)((nt - L_base(L)) >> 3);
        uint q = nt - 8;
        HksObject last = getobj(q);
        for (; n > 1; --n, q -= 8)
            setobj(q, getobj(q - 8));
        setobj(L_base(L), last);
        L_settop(L, nt);
        int status = hksi_lua_pcall(L, 0, -1, 1);
        uint top = L_top(L);
        M.W32(top, HKS_TBOOLEAN);
        M.W32(top + 4, status == 0 ? 1u : 0u);
        L_settop(L, top + 8);
        setobj(L_base(L), getobj(top));
        L_settop(L, top);
        return hks_gettop(L);
    }

    // ---- t6mp addresses ------------------------------------------------------------------------------------------
    public const uint T6_luaopen_base = 0x0060a840;
    public const uint T6_hks_base_next_aux = 0x00445590;
    public const uint T6_hks_base_ipairs_aux = 0x0064faf0;
    public const uint T6_LUI_LuaCall_Print = 0x00968300;    // hks_lib_misc: LUI_LuaCall_Print ("return 0")

    // t6mp 00c8c2b0.
    static readonly hks_luaL_Reg[] hks_base_funcs =
    [
        new("print"u8.ToArray(), 0x006e3eb0), new("next"u8.ToArray(), 0x0095c330), new("type"u8.ToArray(), 0x0095b4b0),
        new("istable"u8.ToArray(), 0x0095b500), new("unpack"u8.ToArray(), 0x0095f850), new("tonumber"u8.ToArray(), 0x0095c5a0),
        new("tostring"u8.ToArray(), 0x0095ea70), new("rawequal"u8.ToArray(), 0x0095b590), new("rawget"u8.ToArray(), 0x0095c800),
        new("rawset"u8.ToArray(), 0x0095c8d0), new("select"u8.ToArray(), 0x0095fa70), new("pcall"u8.ToArray(), 0x00965140),
        new("xpcall"u8.ToArray(), 0x00965200), new("dofile"u8.ToArray(), 0x00425e90), new("load"u8.ToArray(), 0x00967d30),
        new("loadfile"u8.ToArray(), 0x004f38e0), new("error"u8.ToArray(), 0x0095e940), new("assert"u8.ToArray(), 0x0095f980),
        new("collectgarbage"u8.ToArray(), 0x00967440), new("getmetatable"u8.ToArray(), 0x0095bce0),
        new("setmetatable"u8.ToArray(), 0x00965040), new("setfenv"u8.ToArray(), 0x00964610),
        new("getfenv"u8.ToArray(), 0x00962f00), new("newproxy"u8.ToArray(), 0x00964e30),
        new("loadstring"u8.ToArray(), 0x005b4130),
    ];

    // t6mp 00c8c380.
    static readonly hks_luaL_Reg[] hks_co_funcs =
    [
        new("create"u8.ToArray(), 0x0095b7f0), new("resume"u8.ToArray(), 0x0095fcc0), new("running"u8.ToArray(), 0x00959bb0),
        new("status"u8.ToArray(), 0x0095c9d0), new("wrap"u8.ToArray(), 0x00965440), new("yield"u8.ToArray(), 0x0095fdc0),
        new("getname"u8.ToArray(), 0x0095bda0), new("setname"u8.ToArray(), 0x00964840),
    ];

    static void hks_registerBaseLib()
    {
        HksNatives.Register(0x006e3eb0, hks_base_print, "hks_base_print");
        HksNatives.Register(0x0095c330, hks_base_next, "hks_base_next");
        HksNatives.Register(0x0095b4b0, hks_base_type, "hks_base_type");
        HksNatives.Register(0x0095b500, hks_base_istable, "hks_base_istable");
        HksNatives.Register(0x0095f850, hks_base_unpack, "hks_base_unpack");
        HksNatives.Register(0x0095c5a0, hks_base_tonumber, "hks_base_tonumber");
        HksNatives.Register(0x0095ea70, hks_base_tostring, "hks::base_tostring");
        HksNatives.Register(0x0095b590, hks_base_rawequal, "hks_base_rawequal");
        HksNatives.Register(0x0095c800, hks_base_rawget, "hks_base_rawget");
        HksNatives.Register(0x0095c8d0, hks_base_rawset, "hks_base_rawset");
        HksNatives.Register(0x0095fa70, hks_base_select, "hks_base_select");
        HksNatives.Register(0x00965140, hks_base_pcall, "hks::base_pcall");
        HksNatives.Register(0x00965200, hks_base_xpcall, "hks_base_xpcall");
        HksNatives.Register(0x0095e940, hks_base_error, "hks_base_error");
        HksNatives.Register(0x0095f980, hks_base_assert, "hks_base_assert");
        HksNatives.Register(0x00967440, hks_base_collectgarbage, "hks::base_collectgarbage");
        HksNatives.Register(0x0095bce0, hks_base_getmetatable, "hks::base_getmetatable");
        HksNatives.Register(0x00965040, hks_base_setmetatable, "hks::base_setmetatable");
        HksNatives.Register(T6_hks_base_next_aux, hks_base_next_aux, "hks_base_next_aux");
        HksNatives.Register(T6_hks_base_ipairs_aux, hks_base_ipairs_aux, "vm_intern_inext");
        HksNatives.Register(0x0095c3a0, hks_base_pairs, "hks_base_pairs");
        HksNatives.Register(0x0095c4f0, hks_base_ipairs, "hks_base_ipairs");
        HksNatives.Register(0x0095c440, hks_base_hpairs, "hks_base_hpairs");
        hks_registerTrap(0x00425e90, "dofile");
        hks_registerTrap(0x00967d30, "load");
        hks_registerTrap(0x004f38e0, "loadfile");
        hks_registerTrap(0x00964610, "setfenv");
        hks_registerTrap(0x00962f00, "getfenv");
        hks_registerTrap(0x00964e30, "newproxy");
        hks_registerTrap(0x005b4130, "loadstring");
        hks_registerTrap(0x0095b7f0, "coroutine.create");
        hks_registerTrap(0x0095fcc0, "coroutine.resume");
        hks_registerTrap(0x00959bb0, "coroutine.running");
        hks_registerTrap(0x0095c9d0, "coroutine.status");
        hks_registerTrap(0x00965440, "coroutine.wrap");
        hks_registerTrap(0x0095fdc0, "coroutine.yield");
        hks_registerTrap(0x0095bda0, "coroutine.getname");
        hks_registerTrap(0x00964840, "coroutine.setname");
        HksNatives.Register(T6_luaopen_base, luaopen_base, "luaopen_base");
    }

    // ---------------------------------------------------------------------------
    // t6mp 0060a840: luaopen_base: the globals table as the library table, the base functions, the pairs / ipairs /
    // hpairs iterators ("pairs helper" 0095c3a0 over next 00445590, "ipairs helper" 0095c4f0 over 0064faf0, "next
    // helper" 0095c440 over the 00968300 sentinel), _G, _VERSION "2011.3.1 r10778", then coroutine. Returns 2.
    // ---------------------------------------------------------------------------
    public static int luaopen_base(uint L)
    {
        L_push(L, getobj(L + HL.lua_State.gt));
        hksI_openlib(L, null, hks_base_funcs, 0, 1);
        hks_register_iterator(L, "pairs"u8, 0x0095c3a0, T6_hks_base_next_aux, "pairs helper"u8);
        hks_register_iterator(L, "ipairs"u8, 0x0095c4f0, T6_hks_base_ipairs_aux, "ipairs helper"u8);
        hks_register_iterator(L, "hpairs"u8, 0x0095c440, T6_LUI_LuaCall_Print, "next helper"u8);
        HksObject key = HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "_G"u8, 0x29090168u));
        hks_settable(L, getobj(L + HL.lua_State.gt), key, getobj(L + HL.lua_State.gt));
        key = HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "_VERSION"u8, 0x6a79c2f4u));
        HksObject val = HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "2011.3.1 r10778"u8, 0x19244958u));
        hks_settable(L, getobj(L + HL.lua_State.gt), key, val);
        hksI_openlib(L, "coroutine"u8.ToArray(), hks_co_funcs, 0, 1);
        return 2;
    }
}
