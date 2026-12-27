namespace T6.Content.Hks;

// ============================================================================
// The table library (t6mp luaopen_table 0051b880, luaL_Reg table 00c8cab0): the C# transcription of the BlackOps2
// reconstruction's hks_pc/hks_lib_table.cpp (t6mp address in every banner). The luaL_Buffer bodies (0095e8a0 /
// 006ea300 / 0064df60) are the string library's (HksLibString.cs), the same retail functions; lua_insert (005e87c0) is
// the API's hks_insert.
// ============================================================================

internal static partial class Hks
{
    // The "%s expected, got %s" + argerror sequence every body inlines for argument 1.
    static void hks_table_checktable(uint L)
    {
        uint o = L_base(L);
        if (o < L_top(L) && (M.U32(o) & 0xf) == HKS_TTABLE)
            return;
        hks_luaL_typeerror(L, 1, "table"u8);
    }

    // The inline lua_rawgeti push: *top = hksH_getint(base[0].tbl, n); ++top (0054b8f0; no stack check).
    static void hks_table_pushgeti(uint L, int n) =>
        L_push(L, hksH_getint(M.U32(L_base(L) + 4), (uint)n));

    // The inline lua_rawseti(L, 1, n) body without the pop: array slot when n - 1 < sizearray (unsigned), else
    // hksH_insert (005dcf20) with the number key (float)n; the write barrier 006b8c00 while propagating.
    static void hks_table_rawseti(uint L, uint t, int n, uint v)
    {
        var m = M;
        HksObject val = getobj(v);
        if ((uint)(n - 1) < m.U32(t + HL.HksTable.sizearray))
            setobj(m.U32(t + HL.HksTable.array) + (uint)(n - 1) * 8, val);
        else
            hksH_insert(t, L, HksObject.Number((float)n), val);
        if (GcPropagating(L))
            hksC_barrier(t, val);
    }

    // The inline lua_tointeger + luaL_checkinteger sequence of table_create (and math_ldexp / math_randomseed):
    // CVTTSS2SI of the slot's number (a string through 00697ce0), "integer" type error when 0 and not a number.
    static int hks_table_checkinteger_inline(uint L, int narg)
    {
        uint o = L_base(L) + (uint)(narg - 1) * 8;
        int i = 0;
        if (o < L_top(L))
        {
            float f = 0.0f;
            HksObject v = getobj(o);
            uint tag = v.t & 0xf;
            if (tag == HKS_TNUMBER)
                f = v.n;
            else if (tag == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out float s))
                f = s;
            i = hks_ftoi_trunc(f);
            if (i != 0 || hks_isnumber_idx(L, narg) != 0)
                return i;
        }
        hks_luaL_typeerror(L, narg, "integer"u8);
        return i;
    }

    // t6mp 0058dc60: luaL_optlstring (desc): none/nil -> def (its strlen as the length); otherwise checklstring.
    // Returns the string's address, 0 for the default (whose bytes the caller holds).
    static uint hks_table_optlstring(uint L, int narg, out uint len, out bool isDefault)
    {
        if (hks_isnone(L, narg) != 0 || hks_isnil(L, narg) != 0)
        {
            len = 0;
            isDefault = true;
            return 0;
        }
        isDefault = false;
        return hks_luaL_checklstring(L, narg, out len);
    }

    // t6mp 004fd270: callTMres (desc): both operands copied first, grow the stack when top + 3 > stack_last, push tm,
    // a, b, vm_call_internal(2, 1), pop and return the result.
    static HksObject hks_table_callTMres(uint L, HksObject tm, HksObject a, HksObject b)
    {
        var m = M;
        if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 24)
            hksD_growstack(L, 3);
        uint top = L_top(L);
        setobj(top, tm);
        setobj(top + 8, a);
        setobj(top + 16, b);
        L_settop(L, top + 24);
        vm_call_internal(L, 2, 1, 0);
        HksObject r = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return r;
    }

    // t6mp 00451570: lessthan on two objects (desc). Different tags or nil: 0 (no error); numbers: r > l (COMISS; JA);
    // strings: l_strcmp (0059c140) < 0; otherwise the "__lt" handler (Hks_ArithOpChecked, event 0xe, "<") called
    // through callTMres and its result tested for truth.
    static int hks_table_lessthan(uint L, HksObject l, HksObject r)
    {
        uint tl = l.t & 0xf;
        uint tr = r.t & 0xf;
        if (tl != tr || tl == HKS_TNIL)
            return 0;
        if (tl == HKS_TNUMBER)
            return r.n > l.n ? 1 : 0;
        if (tl == HKS_TSTRING)
            return hks_strcmp(l.v, r.v) < 0 ? 1 : 0;
        HksObject res = hks_table_callTMres(L, Hks_ArithOpChecked(L, l, r, HKS_TM_LT, "<"u8), l, r);
        tl = res.t & 0xf;
        if (tl == HKS_TNIL)
            return 0;
        if (tl == HKS_TBOOLEAN && res.v == 0)
            return 0;
        return 1;
    }

    // t6mp 006cbf60: lua_lessthan (desc): 0 when either index is invalid.
    static int hks_table_lessthan_idx(uint L, int a, int b)
    {
        uint oa = hks_index2adr_checked(L, a);
        uint ob = hks_index2adr_checked(L, b);
        if (oa == 0 || ob == 0)
            return 0;
        return hks_table_lessthan(L, getobj(oa), getobj(ob));
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095e570: hks::table_foreach. Argument 2 a function (tags 6/9/10); settop(2) + pushnil; next (00455730)
    // walks the table; f(key, value) with one result; a non-nil result (or a result slot below base) is returned.
    // ---------------------------------------------------------------------------
    static int hks_table_foreach(uint L)
    {
        var m = M;
        hks_table_checktable(L);
        uint f = L_base(L) + 8;
        uint ft = m.U32(f) & 0xf;
        if (!(f < L_top(L) && (ft == HKS_TIFUNCTION || ft == HKS_TCFUNCTION || ft == 6)))
            hks_luaL_typeerror(L, 2, hks_typenames[6]);
        hks_settop(L, 2);
        hks_pushnil(L);
        for (; ; )
        {
            uint top = L_top(L);
            uint key = top - 8;
            bool more = hksH_next(m.U32(L_base(L) + 4), key, top);
            if (!more)
                setobj(top, HksObject.Nil);
            if ((m.U32(top) & 0xf) == HKS_TNIL)
                m.W32(key, HKS_TNIL);
            L_settop(L, top + 8);
            if ((m.U32(key) & 0xf) == HKS_TNIL)
            {
                L_settop(L, L_top(L) - 16);
                return 0;
            }
            top = L_top(L);
            setobj(top, getobj(L_base(L) + 8));
            setobj(top + 8, getobj(top - 16));
            setobj(top + 16, getobj(top - 8));
            L_settop(L, top + 24);
            vm_call_internal(L, 2, 1, 0);
            uint r = L_top(L) - 8;
            if (r < L_base(L) || (m.U32(r) & 0xf) != HKS_TNIL)
                return 1;
            L_settop(L, L_top(L) - 16);
        }
    }

    // t6mp 0095e710: hks::table_foreachi: n = objlen(1); for i = 1..n f(i, t[i]) with one result; a non-nil result
    // (or a result slot below base) is returned.
    static int hks_table_foreachi(uint L)
    {
        var m = M;
        hks_table_checktable(L);
        uint f = L_base(L) + 8;
        uint ft = m.U32(f) & 0xf;
        if (!(f < L_top(L) && (ft == HKS_TIFUNCTION || ft == HKS_TCFUNCTION || ft == 6)))
            hks_luaL_typeerror(L, 2, hks_typenames[6]);
        hks_settop(L, 2);
        int n = L_base(L) < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L))) : 0;
        for (int i = 1; i <= n; ++i)
        {
            uint top = L_top(L);
            setobj(top, getobj(L_base(L) + 8));
            setobj(top + 8, HksObject.Number((float)i));
            L_settop(L, top + 16);
            hks_table_pushgeti(L, i);
            vm_call_internal(L, 2, 1, 0);
            uint r = L_top(L) - 8;
            if (r < L_base(L) || (m.U32(r) & 0xf) != HKS_TNIL)
                return 1;
            L_settop(L, L_top(L) - 8);
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095f6d0: hks::table_concat. sep = optlstring(2, ""), i = checkinteger(3) when present and non-nil else 1,
    // last = objlen(1) unless argument 4 is present and non-nil; each t[i] through addvalue (non-strings add nothing:
    // no "invalid value" error in t6mp), sep between; flush + lua_concat(lvl).
    // ---------------------------------------------------------------------------
    static int hks_table_concat(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint b = hks_allocBuffer();
            hks_table_checktable(L);
            uint sep = hks_table_optlstring(L, 2, out uint lsep, out bool sepDefault);
            int i;
            if (L_base(L) + 16 < L_top(L) && (m.U32(L_base(L) + 16) & 0xf) != HKS_TNIL)
                i = hks_luaL_checkinteger(L, 3);
            else
                i = 1;
            int last = L_base(L) < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L))) : 0;
            if (L_base(L) + 24 < L_top(L) && (m.U32(L_base(L) + 24) & 0xf) != HKS_TNIL)
                last = hks_luaL_checkinteger(L, 4);
            m.W32(b + HL.hks_luaL_Buffer.L, L);
            m.W32(b + HL.hks_luaL_Buffer.lvl, 0);
            m.W32(b + HL.hks_luaL_Buffer.p, B_buffer(b));
            for (; i <= last; ++i)
            {
                hks_table_pushgeti(L, i);
                hksi_luaL_addvalue(b);
                if (i < last)
                {
                    if (sepDefault)
                        hksi_luaL_addlstring(b, ""u8);
                    else
                        hksi_luaL_addlstring(b, sep, lsep);
                }
                if (i == int.MaxValue)
                    break;
            }
            hki_bufferToStack(b);
            hks_concat(B_L(b), B_lvl(b));
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00963850: hks::table_insert. n = top - base (taken before the check); e = objlen(1); n == 2: pos = e + 1;
    // n > 2: pos = checkinteger(2), settop(3); otherwise "inserted value must be specified". t[e..pos] shift up one,
    // then t[pos] = value.
    // ---------------------------------------------------------------------------
    static int hks_table_insert(uint L)
    {
        var m = M;
        int n = hks_gettop(L);
        hks_table_checktable(L);
        int e = L_base(L) < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L))) : 0;
        int pos;
        if (n == 2)
        {
            pos = e + 1;
        }
        else
        {
            if (n <= 2)
            {
                hks_luaL_error(L, "inserted value must be specified"u8);
                return 0;
            }
            pos = hks_luaL_checkinteger(L, 2);
            hks_settop(L, 3);
        }
        for (int i = e; i >= pos; --i)
        {
            hks_table_pushgeti(L, i);
            hks_table_rawseti(L, m.U32(L_base(L) + 4), i + 1, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
        hks_table_rawseti(L, m.U32(L_base(L) + 4), pos, L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return 0;
    }

    // t6mp 00963a60: hks::table_remove. e = objlen(1); pos = checkinteger(2) when present and non-nil, else e;
    // outside [1, e] returns 0. Push t[pos], shift t[pos+1..e] down, t[e] = nil, return the removed value.
    static int hks_table_remove(uint L)
    {
        var m = M;
        hks_table_checktable(L);
        int e = L_base(L) < L_top(L) ? (int)hks_objlen(L, getobj(L_base(L))) : 0;
        int pos;
        if (L_base(L) + 8 < L_top(L) && (m.U32(L_base(L) + 8) & 0xf) != HKS_TNIL)
            pos = hks_luaL_checkinteger(L, 2);
        else
            pos = e;
        if (pos < 1 || pos > e)
            return 0;
        hks_table_pushgeti(L, pos);
        for (; pos < e; ++pos)
        {
            hks_table_pushgeti(L, pos + 1);
            hks_table_rawseti(L, m.U32(L_base(L) + 4), pos, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
        m.W32(L_top(L), HKS_TNIL);
        L_settop(L, L_top(L) + 8);
        hks_table_rawseti(L, m.U32(L_base(L) + 4), e, L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return 1;
    }

    // t6mp 0095e080: hks::table_maxn. settop(1) + pushnil; the inline lua_next walk; every number key larger than
    // the running maximum (COMISS; JBE) replaces it; the key/value slots dropped, settop(0), the maximum pushed.
    static int hks_table_maxn(uint L)
    {
        var m = M;
        float max = 0.0f;
        hks_table_checktable(L);
        hks_settop(L, 1);
        hks_pushnil(L);
        for (; ; )
        {
            uint top = L_top(L);
            uint key = top - 8;
            if (!hksH_next(m.U32(L_base(L) + 4), key, top))
                setobj(top, HksObject.Nil);
            if ((m.U32(top) & 0xf) == HKS_TNIL)
                m.W32(key, HKS_TNIL);
            L_settop(L, top + 8);
            if ((m.U32(key) & 0xf) == HKS_TNIL)
                break;
            L_settop(L, L_top(L) - 8);
            key = L_top(L) - 8;
            if (key >= L_base(L) && (m.U32(key) & 0xf) == HKS_TNUMBER)
            {
                float f = m.F32(key + 4);
                if (f > max)
                    max = f;
            }
        }
        L_settop(L, L_top(L) - 16);
        hks_settop(L, 0);
        hks_pushnumber(L, max);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00962600: sort_comp (desc; register arguments a = EAX, b = ECX). nocmp: lua_lessthan(a, b) (006cbf60).
    // Otherwise push a, b (b - 1 when negative), the comparator base[1], rotate it under the two, vm_call_internal(2,
    // 1), and test the result (nil and false are false; a result slot below base counts as false); pop it.
    // ---------------------------------------------------------------------------
    static int hks_table_sort_comp(uint L, int a, int b, int nocmp)
    {
        if (nocmp != 0)
            return hks_table_lessthan_idx(L, a, b);
        hks_pushvalue(L, a);
        hks_pushvalue(L, b < 0 ? b - 1 : b);
        uint top = L_top(L);
        setobj(top, getobj(L_base(L) + 8));
        L_settop(L, top + 8);
        top = L_top(L);
        HksObject f = getobj(top - 8);
        setobj(top - 8, getobj(top - 16));
        setobj(top - 16, getobj(top - 24));
        setobj(top - 24, f);
        vm_call_internal(L, 2, 1, 0);
        uint r = L_top(L) - 8;
        int res = 0;
        HksObject rv = getobj(r);
        if (r >= L_base(L) && (rv.t & 0xf) != HKS_TNIL && !((rv.t & 0xf) == HKS_TBOOLEAN && rv.v == 0))
            res = 1;
        L_settop(L, L_top(L) - 8);
        return res;
    }

    // t6mp 00963c70: set2 (desc; i in ECX): t[i] = top-1, pop; t[j] = top-1, pop.
    static void hks_table_set2(uint L, int i, int j)
    {
        hks_table_rawseti(L, M.U32(L_base(L) + 4), i, L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        hks_table_rawseti(L, M.U32(L_base(L) + 4), j, L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00963d50: quicksort (the prototype's name). Not Lua 5.1's auxsort: the median-of-three uses !(a[lo] <
    // a[i]) and !(a[i] < a[up]) to decide the swaps, the pivot a[i] is not moved to up - 1, the partition runs over
    // [lo+1, up-1] with no "invalid order function" bounds check, equal meeting indices step past each other, and
    // the left part [lo, j] is always the recursive call while [ii, up] continues the loop.
    // ---------------------------------------------------------------------------
    static void hks_table_quicksort(uint L, int lo, int up, int nocmp)
    {
        while (lo < up)
        {
            hks_table_pushgeti(L, lo);
            hks_table_pushgeti(L, up);
            if (hks_table_sort_comp(L, -1, -2, nocmp) != 0)          // a[up] < a[lo]
                hks_table_set2(L, lo, up);
            else
                L_settop(L, L_top(L) - 16);
            if (up - lo == 1)
                break;
            int i = (lo + up) / 2;
            hks_table_pushgeti(L, lo);
            hks_table_pushgeti(L, i);
            if (hks_table_sort_comp(L, -2, -1, nocmp) != 0)          // a[lo] < a[i]
            {
                uint top = L_top(L);
                setobj(top - 16, getobj(top - 8));
                setobj(top - 8, getobj(top));
                L_settop(L, top - 8);
                hks_table_pushgeti(L, up);
                if (hks_table_sort_comp(L, -2, -1, nocmp) != 0)      // a[i] < a[up]
                    L_settop(L, L_top(L) - 16);
                else
                    hks_table_set2(L, i, up);
            }
            else
            {
                hks_table_set2(L, lo, i);
            }
            if (up - lo == 2)
                break;
            hks_table_pushgeti(L, i);                                // P
            int ii = lo + 1;
            int j = up - 1;
            while (ii <= j)
            {
                for (; ; )
                {
                    hks_table_pushgeti(L, ii);
                    if (hks_table_sort_comp(L, -1, -2, nocmp) == 0)  // a[ii] < P
                        break;
                    L_settop(L, L_top(L) - 8);
                    ii++;
                }
                for (; ; )
                {
                    hks_table_pushgeti(L, j);
                    if (hks_table_sort_comp(L, -3, -1, nocmp) == 0)  // P < a[j]
                        break;
                    L_settop(L, L_top(L) - 8);
                    j--;
                }
                if (ii > j)
                {
                    L_settop(L, L_top(L) - 16);
                }
                else if (ii == j)
                {
                    L_settop(L, L_top(L) - 16);
                    ii++;
                    j--;
                }
                else
                {
                    hks_table_set2(L, ii, j);
                    ii++;
                    j--;
                }
            }
            L_settop(L, L_top(L) - 8);
            hks_table_quicksort(L, lo, j, nocmp);
            lo = ii;
        }
    }

    // t6mp 00964180: hks::table_sort. objlen(1) <= 1 (unsigned) returns at once; settop(2); argument 2 must be nil or
    // a function ("function expected" through argerror); nocmp = argument 2 is nil.
    static int hks_table_sort(uint L)
    {
        var m = M;
        hks_table_checktable(L);
        if (!(L_base(L) < L_top(L)))
            return 0;
        uint n = hks_objlen(L, getobj(L_base(L)));
        if (n <= 1)
            return 0;
        hks_settop(L, 2);
        uint f = L_base(L) + 8;
        uint ft = m.U32(f) & 0xf;
        if (!(f < L_top(L) && (ft == HKS_TNIL || ft == HKS_TIFUNCTION || ft == HKS_TCFUNCTION || ft == 6)))
            hksi_luaL_argerror(L, 2, "function expected"u8);
        int nocmp = f < L_top(L) ? ((m.U32(f) & 0xf) == HKS_TNIL ? 1 : 0) : 0;
        hks_table_quicksort(L, 1, (int)n, nocmp);
        return 0;
    }

    // t6mp 0095de20: hks::table_create: hksH_new (005fb9f0) with the inline truncating checkinteger of arguments 1
    // (array size) and 2 (hash size).
    static int hks_table_create(uint L)
    {
        int narr = hks_table_checkinteger_inline(L, 1);
        int nhash = hks_table_checkinteger_inline(L, 2);
        uint t = hksH_new(L, narr, nhash);
        L_push(L, HksObject.Of(HKS_TTABLE, t));
        return 1;
    }

    // t6mp 0095dfe0: hks::table_getn: (float)(int)objlen(1).
    static int hks_table_getn(uint L)
    {
        hks_table_checktable(L);
        hks_pushnumber(L, (float)(int)(L_base(L) < L_top(L) ? hks_objlen(L, getobj(L_base(L))) : 0));
        return 1;
    }

    public const uint T6_luaopen_table = 0x0051b880;

    // t6mp 00c8cab0.
    static readonly hks_luaL_Reg[] hks_table_funcs =
    [
        new("foreach"u8.ToArray(), 0x0095e570), new("foreachi"u8.ToArray(), 0x0095e710), new("concat"u8.ToArray(), 0x0095f6d0),
        new("insert"u8.ToArray(), 0x00963850), new("remove"u8.ToArray(), 0x00963a60), new("maxn"u8.ToArray(), 0x0095e080),
        new("sort"u8.ToArray(), 0x00964180), new("create"u8.ToArray(), 0x0095de20), new("getn"u8.ToArray(), 0x0095dfe0),
    ];

    static void hks_registerTableLib()
    {
        HksNatives.Register(0x0095e570, hks_table_foreach, "hks::table_foreach");
        HksNatives.Register(0x0095e710, hks_table_foreachi, "hks::table_foreachi");
        HksNatives.Register(0x0095f6d0, hks_table_concat, "hks::table_concat");
        HksNatives.Register(0x00963850, hks_table_insert, "hks::table_insert");
        HksNatives.Register(0x00963a60, hks_table_remove, "hks::table_remove");
        HksNatives.Register(0x0095e080, hks_table_maxn, "hks::table_maxn");
        HksNatives.Register(0x00964180, hks_table_sort, "hks::table_sort");
        HksNatives.Register(0x0095de20, hks_table_create, "hks::table_create");
        HksNatives.Register(0x0095dfe0, hks_table_getn, "hks::table_getn");
        HksNatives.Register(T6_luaopen_table, luaopen_table, "luaopen_table");
    }

    // t6mp 0051b880: luaopen_table: openlib "table" over 00c8cab0.
    public static int luaopen_table(uint L)
    {
        hksI_openlib(L, "table"u8.ToArray(), hks_table_funcs, 0, 1);
        return 1;
    }
}
