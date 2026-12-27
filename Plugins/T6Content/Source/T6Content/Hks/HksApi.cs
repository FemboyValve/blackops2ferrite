namespace T6.Content.Hks;

// ============================================================================
// The Lua 5.1-shaped C API surface LUI and the libraries use: the C# transcription of the BlackOps2 reconstruction's
// hks_pc/hks_api.cpp (t6mp.exe addresses in every banner). The names are the reference's (descriptive: the API is
// structurally Lua 5.1, pseudo-indices -10000 registry / -10001 environ / -10002 globals, luaL_Reg, luaL_newmetatable).
//
// Port shapes (HksState.cs conventions): L and every HksObject * are addresses in the current VM's memory; a
// `const HksObject *` the callee only reads is an HksObject by value; a `const char *` the C code holds as a literal is
// a byte span (no NUL), one that lives in VM memory is its address; function pointers are t6mp addresses.
// ============================================================================

/// <summary>luaL_Reg as t6mp's hksI_openlib walks it (hks_types.h hks_luaL_Reg): the name and the C function's t6mp
/// address. A C# array replaces the {0, 0}-terminated C table.</summary>
internal readonly record struct hks_luaL_Reg(byte[] name, uint func);

internal static partial class Hks
{
    // =============================================================================================================
    // index2adr
    // =============================================================================================================

    // ---------------------------------------------------------------------------
    // index2adr as inlined in every API body (005d2c70 / 0044a9a0 shape). Positive: base + idx - 1; non-positive:
    // top + idx; pseudo-indices: registry (g+0x120), globals (L+0x38), environ (L+0x40 rewritten to the running
    // closure's env), upvalues (closure + 0x18 + 8*(i-1) below func).
    // ---------------------------------------------------------------------------
    public static uint hks_index2adr(uint L, int idx)
    {
        var m = M;
        if (idx < -9999)
        {
            if (idx == HKS_REGISTRYINDEX)
                return L_G(L) + HL.global_State.registry;
            if (idx == HKS_GLOBALSINDEX)
                return L + HL.lua_State.gt;
            uint fn = m.U32(m.U32(L + HL.lua_State.@base) - 8 + 4);
            if (idx == HKS_ENVIRONINDEX)
            {
                m.W32(L + HL.lua_State.env + 4, m.U32(fn + HL.HksCClosure.env));
                m.W32(L + HL.lua_State.env, HKS_TTABLE);
                return L + HL.lua_State.env;
            }
            return unchecked(fn - (uint)(idx * 8 + 80000));   // closure + 0x18 + (i-1)*8
        }
        if (idx < 1)
            return unchecked(L_top(L) + (uint)(idx * 8));
        return unchecked(m.U32(L + HL.lua_State.@base) + (uint)((idx - 1) * 8));
    }

    // Bounds-checked variant used by the type queries (0 when the index is empty; e.g. 00660940, 00695e10).
    public static uint hks_index2adr_checked(uint L, int idx)
    {
        if (idx < -9999)
            return hks_index2adr(L, idx);
        uint @base = M.U32(L + HL.lua_State.@base);
        if (idx < 1)
        {
            if (idx < 0)
            {
                uint o = unchecked(L_top(L) + (uint)(idx * 8));
                if (o >= @base)
                    return o;
            }
            return 0;
        }
        uint p = unchecked(@base + (uint)((idx - 1) * 8));
        if (p < L_top(L))
            return p;
        return 0;
    }

    public static int hks_gettop(uint L) => (int)(L_top(L) - M.U32(L + HL.lua_State.@base)) >> 3;

    public static int hks_lua_type(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return -1;
        return (int)(M.U32(o) & 0xf);
    }

    // =============================================================================================================
    // Stack manipulation
    // =============================================================================================================

    // t6mp 0044a9a0: pushvalue.
    public static void hks_pushvalue(uint L, int idx)
    {
        uint o = hks_index2adr(L, idx);
        L_push(L, getobj(o));
    }

    // ---------------------------------------------------------------------------
    // t6mp 005e87c0: lua_insert (desc). RECOVERY FIX (reference): retail counts the shift in a separate register
    // (ESI = n - 1, 005e87f1..005e8804) and stores the saved top at top - n with the ORIGINAL n (005e880b..005e8816).
    // ---------------------------------------------------------------------------
    public static void hks_insert(uint L, int idx)
    {
        uint top = L_top(L);
        HksObject v = getobj(top - 8);
        int n;
        if (idx < 1)
            n = -idx;
        else
            n = ((int)(top - M.U32(L + HL.lua_State.@base)) >> 3) - idx + 1;
        uint p = top;
        for (int k = n - 1; k > 0; --k, p -= 8)
            setobj(p - 8, getobj(p - 16));
        setobj(unchecked(top - (uint)(n * 8)), v);
        L_settop(L, top);
    }

    // The remove sequence of 005822c0 (shift everything above idx down one slot).
    public static void hks_remove(uint L, int idx)
    {
        uint o = hks_index2adr(L, idx);
        for (; o + 8 < L_top(L); o += 8)
            setobj(o, getobj(o + 8));
        L_settop(L, L_top(L) - 8);
    }

    public static void hks_settop(uint L, int idx)
    {
        var m = M;
        if (idx >= 0)
        {
            uint nt = m.U32(L + HL.lua_State.@base) + (uint)idx * 8;
            for (uint p = L_top(L); p < nt; p += 8)
                m.W32(p, HKS_TNIL);
            L_settop(L, nt);
        }
        else
        {
            L_settop(L, unchecked(L_top(L) + (uint)((idx + 1) * 8)));
        }
    }

    public static void hks_pushnil(uint L)
    {
        uint top = L_top(L);
        M.W32(top, HKS_TNIL);
        L_settop(L, top + 8);
    }

    public static void hks_pushnumber(uint L, float n)
    {
        var m = M;
        uint top = L_top(L);
        m.WF32(top + 4, n);
        m.W32(top, HKS_TNUMBER);
        L_settop(L, top + 8);
    }

    public static void hks_pushboolean(uint L, int b)
    {
        var m = M;
        uint top = L_top(L);
        m.W32(top + 4, b != 0 ? 1u : 0u);
        m.W32(top, HKS_TBOOLEAN);
        L_settop(L, top + 8);
    }

    // t6mp 00702310: lua_createtable.
    public static void hks_createtable(uint L, int narr, int nrec)
    {
        uint t = hksH_new(L, narr, nrec);
        L_push(L, HksObject.Of(HKS_TTABLE, t));
    }

    // t6mp 005d2c70: settable on index (key at top-2, value at top-1).
    public static void hks_settable_idx(uint L, int idx)
    {
        uint t = hks_index2adr(L, idx);
        uint top = L_top(L);
        hks_settable(L, getobj(t), getobj(top - 16), getobj(top - 8));
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00401ee0: lua_setfield: t[k] = top. Pushes the key, swaps it under the value, settable. A relative index
    // is adjusted for the pushed key.
    // ---------------------------------------------------------------------------
    public static void hks_setfield(uint L, int idx, ReadOnlySpan<byte> k)
    {
        if (M.U32(L + HL.lua_State.stack_last) < L_top(L) + 2 * 8)
            hksD_growstack(L, 2);
        hks_pushstring(L, k);
        uint top = L_top(L);
        HksObject tmp = getobj(top - 8);
        setobj(top - 8, getobj(top - 16));
        setobj(top - 16, tmp);
        L_settop(L, top);
        hks_settable_idx(L, idx - ((uint)(idx + 9999) < 9999u ? 1 : 0));
    }

    // The pushlstring + hks_gettable sequence (e.g. 004406d0, 00961230).
    public static void hks_getfield(uint L, int idx, ReadOnlySpan<byte> k)
    {
        HksObject tv = getobj(hks_index2adr(L, idx));
        hks_pushstring(L, k);
        HksObject key = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, tv.t, tv.v, key.t, key.v);
        L_settop(L, L_top(L) - 8);
        L_push(L, r);
    }

    // =============================================================================================================
    // Queries
    // =============================================================================================================

    // t6mp 005b03a0: lua_toboolean.
    public static int hks_toboolean(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return 0;
        var m = M;
        uint tag = m.U32(o) & 0xf;
        bool isFalse = tag == HKS_TNIL || (tag == HKS_TBOOLEAN && m.I32(o + 4) == 0);   // hks_isfalse
        return isFalse ? 0 : 1;
    }

    // t6mp 00421fe0: lua_topointer.
    public static uint hks_topointer(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return 0;
        var m = M;
        switch (m.U32(o) & 0xf)
        {
            case HKS_TUSERDATA:
                return m.U32(o + 4) + 0x10;
            case HKS_TLIGHTUSERDATA:
            case HKS_TTABLE:
            case HKS_TTHREAD:
            case HKS_TIFUNCTION:
            case HKS_TCFUNCTION:
                return m.U32(o + 4);
        }
        return 0;
    }

    // t6mp 0044e400: lua_objlen.
    public static uint hks_objlen(uint L, HksObject o)
    {
        switch (o.t & 0xf)
        {
            case HKS_TNUMBER:
            {
                Span<byte> buf = stackalloc byte[0x100];
                int n = hks_vsnprintf(buf, "%0.8g"u8, [(double)o.n]);
                return n < 0 ? 0x100u : (uint)n;
            }
            case HKS_TSTRING:
                return hks_strlen(o.v);
            case HKS_TTABLE:
                return hksH_getn(o.v);
            case HKS_TUSERDATA:
                return (M.U32(o.v + HL.HksUserData.gch) >> 10) - 0x10;
        }
        return 0;
    }

    // t6mp 005e1230: lua_rawget core.
    public static void hks_rawget(uint L, HksObject t, HksObject key, out HksObject result)
    {
        if ((key.t & 0xf) == HKS_TSTRING)
        {
            result = hksH_getstr(t.v, key.t, key.v);
            return;
        }
        if ((key.t & 0xf) == HKS_TNUMBER)
        {
            result = hksH_getnum(t.v, key.n);
            return;
        }
        uint n = hksH_get_node(t.v, key);
        if (n != 0)
        {
            result = getobj(n + HL.HksNode.val);
            return;
        }
        result = new HksObject(0, 0);
    }

    // t6mp 00606690: the metatable of any object, written to `result` as an HksObject (0 when none).
    public static int hks_getmetatable(uint L, HksObject o, uint result)
    {
        uint mt = hks_getmetatable_of(L, o.t & 0xf, o.v);
        if (mt == 0)
            return 0;
        var m = M;
        m.W32(result + 4, mt);
        m.W32(result, HKS_TTABLE);
        return 1;
    }

    // t6mp 004692b0: lua_getmetatable (pushes it, returns 1) or 0.
    public static int hks_getmetatable_idx(uint L, int idx)
    {
        uint o;
        if (idx > -10000)
        {
            o = hks_index2adr_checked(L, idx);
            if (o == 0)
                return 0;
        }
        else
        {
            o = hks_index2adr(L, idx);
        }
        if (hks_getmetatable(L, getobj(o), L_top(L)) != 0)
        {
            L_settop(L, L_top(L) + 8);
            return 1;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0068a4f0: lua_setmetatable core: tables/userdata get +8, other types have their metatable stored in the
    // registry under the type name.
    // ---------------------------------------------------------------------------
    public static void hks_setmetatable(uint L, HksObject o, HksObject mt)
    {
        var m = M;
        uint tag = o.t & 0xf;
        uint g = L_G(L);
        if (tag != HKS_TTABLE && tag != HKS_TUSERDATA)
        {
            hksH_set(m.U32(g + HL.global_State.registry + 4), L, getobj(g + HL.global_State.typeName + (tag + 1) * 8), mt);
            return;
        }
        m.W32(o.v + HL.HksTable.metatable, (mt.t & 0xf) == 0 ? 0u : mt.v);
        if (GcPropagating(L))
            hksC_barrier(o.v, mt);
    }

    /// <summary>hks_setmetatable on two stack slots (the <c>hks_setmetatable(L, top - 2, top - 1)</c> shape).</summary>
    public static void hks_setmetatable(uint L, uint o, uint mt) => hks_setmetatable(L, getobj(o), getobj(mt));

    // t6mp 00456960: luaL_newmetatable.
    public static int hks_luaL_newmetatable(uint L, ReadOnlySpan<byte> tname)
    {
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        hks_pushstring(L, tname);
        HksObject key = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, reg.t, reg.v, key.t, key.v);
        L_settop(L, L_top(L) - 8);
        L_push(L, r);
        if (L_top(L) - 8 >= M.U32(L + HL.lua_State.@base) && (r.t & 0xf) == 0)
        {
            L_settop(L, L_top(L) - 8);
            hks_createtable(L, 0, 0);
            L_push(L, getobj(L_top(L) - 8));
            hks_setfield(L, HKS_REGISTRYINDEX, tname);
            return 1;
        }
        return 0;
    }

    // t6mp 0059f0e0: luaL_getmetafield.
    public static int hks_luaL_getmetafield(uint L, int idx, ReadOnlySpan<byte> field)
    {
        if (hks_getmetatable_idx(L, idx) == 0)
            return 0;
        hks_pushstring(L, field);
        uint top = L_top(L);
        hks_rawget(L, getobj(top - 16), getobj(top - 8), out HksObject r);
        if ((r.t & 0xf) != 0)
        {
            setobj(L_top(L) - 16, r);
            L_settop(L, L_top(L) - 8);
            return 1;
        }
        L_settop(L, L_top(L) - 16);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006d59f0: luaL_findtable. Returns the offset in `fname` of the path component that names a non-table
    // (retail returns that pointer into fname), or -1 for NULL (the path now names a table, left on the stack).
    // ---------------------------------------------------------------------------
    public static int hks_luaL_findtable(uint L, int idx, ReadOnlySpan<byte> fname, int szhint)
    {
        int f = 0;
        hks_pushvalue(L, idx);
        for (; ; )
        {
            var rest = fname[f..];
            int dot = rest.IndexOf((byte)'.');
            int e = dot < 0 ? fname.Length : f + dot;   // strchr, else fname + strlen(fname)
            bool eIsDot = dot >= 0;
            var part = fname[f..e];
            hks_pushlstring(L, part);
            uint top = L_top(L);
            hks_rawget(L, getobj(top - 16), getobj(top - 8), out HksObject r);
            setobj(L_top(L) - 8, r);
            if ((r.t & 0xf) == 0)
            {
                L_settop(L, L_top(L) - 8);
                hks_createtable(L, 0, eIsDot ? 1 : szhint);
                hks_pushlstring(L, part);
                hks_pushvalue(L, -2);
                top = L_top(L);
                hks_settable(L, getobj(top - 32), getobj(top - 16), getobj(top - 8));
                L_settop(L, L_top(L) - 16);
            }
            else if ((r.t & 0xf) != HKS_TTABLE)
            {
                L_settop(L, L_top(L) - 16);
                return f;
            }
            setobj(L_top(L) - 16, getobj(L_top(L) - 8));
            L_settop(L, L_top(L) - 8);
            if (!eIsDot)
                return -1;
            f = e + 1;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00966710: hksI_openlib(libname, l, nup, isLib). With a libname, finds or creates package.loaded[libname] /
    // the global, then registers every function as a C closure (with `nup` upvalues copied from the stack) named
    // "<lib>.<fn>" for its debug name, and finally drops the upvalues. `libname` null = the C NULL.
    // ---------------------------------------------------------------------------
    public static void hksI_openlib(uint L, byte[]? libname, ReadOnlySpan<hks_luaL_Reg> l, int nup, int isLib)
    {
        if (libname != null)
        {
            hks_luaL_findtable(L, HKS_REGISTRYINDEX, "_LOADED"u8, 1);
            hks_getfield(L, -1, libname);
            HksObject r = getobj(L_top(L) - 8);
            if (L_top(L) - 8 < M.U32(L + HL.lua_State.@base) || (r.t & 0xf) != HKS_TTABLE)
            {
                L_settop(L, L_top(L) - 8);
                int size = l.Length;
                if (hks_luaL_findtable(L, HKS_GLOBALSINDEX, libname, size) != -1)
                    hks_luaL_error(L, "name conflict for module '%s'"u8, HksPrintfArg.Str(libname));
                hks_pushvalue(L, -1);
                hks_setfield(L, -3, libname);
            }
            hks_remove(L, -2);
            hks_insert(L, -(nup + 1));
        }
        Span<byte> buf = stackalloc byte[0x200];
        foreach (var reg in l)
        {
            for (int i = 0; i < nup; ++i)
                hks_pushvalue(L, -nup);
            scoped ReadOnlySpan<byte> dbgname = reg.name;
            if (libname != null)
            {
                int n = hks_vsnprintf(buf, "%s.%s"u8, [HksPrintfArg.Str(libname), HksPrintfArg.Str(reg.name)]);
                buf[0x1ff] = 0;
                dbgname = buf[..(n < 0 ? 0x1ff : n)];
            }
            uint cl = hksF_newCclosure(L, reg.func, nup, isLib, 0);
            uint slot = unchecked(L_top(L) - (uint)nup * 8);
            M.W32(slot + 4, cl);
            M.W32(slot, HKS_TCFUNCTION);
            L_settop(L, slot + 8);
            hks_setdebugname(L, dbgname);
            hks_setfield(L, -(nup + 2), reg.name);
        }
        L_settop(L, unchecked(L_top(L) - (uint)nup * 8));
    }

    // t6mp 0046d310: luaL_register.
    public static void hks_luaL_register(uint L, byte[]? libname, ReadOnlySpan<hks_luaL_Reg> l) =>
        hksI_openlib(L, libname, l, 0, 0);

    // t6mp 00595510: lua_isnone.
    public static int hks_isnone(uint L, int idx)
    {
        if (idx < -9999)
        {
            if (idx == HKS_ENVIRONINDEX)
                hks_index2adr(L, idx);
            return 0;
        }
        uint @base = M.U32(L + HL.lua_State.@base);
        if (idx > 0)
            return L_top(L) <= @base + (uint)(idx - 1) * 8 ? 1 : 0;
        if (idx < 0)
            return unchecked(L_top(L) + (uint)(idx * 8)) < @base ? 1 : 0;
        return 1;
    }

    // t6mp 005bb770: lua_isnil.
    public static int hks_isnil(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return 0;
        return (M.U32(o) & 0xf) == 0 ? 1 : 0;
    }

    // t6mp 00646640: lua_typename of an index ("no value" when empty; both closure tags print "function").
    public static byte[] hks_typename_idx(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return s_noValue;
        uint tag = M.U32(o) & 0xf;
        if (tag == HKS_TIFUNCTION || tag == HKS_TCFUNCTION)
            tag = 6;
        return hks_typenames[tag];
    }

    static readonly byte[] s_noValue = "no value"u8.ToArray();

    // The tolstring + typeerror sequence (006790e0 shape). Returns the string's data address and its length.
    public static uint hks_luaL_checklstring(uint L, int narg, out uint len)
    {
        uint o = hks_index2adr_checked(L, narg);
        len = 0;
        uint s = o == 0 ? 0 : hks_tolstring(L, o, out len);
        if (s == 0)
            hks_luaL_typeerror(L, narg, "string"u8);
        return s;
    }

    // t6mp 00438890: lua_tonumber on an object (0 when not convertible).
    public static float hks_tonumber_obj(uint L, HksObject o)
    {
        if ((o.t & 0xf) == HKS_TNUMBER)
            return o.n;
        if ((o.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(o.v), out float f))
            return f;
        return 0.0f;
    }

    /// <summary>hks_tonumber_obj of a stack slot (the <c>hks_tonumber_obj(L, hks_index2adr(L, i))</c> shape).</summary>
    public static float hks_tonumber_obj(uint L, uint o) => hks_tonumber_obj(L, getobj(o));

    // t6mp 005190a0 / 00434d30: lua_isnumber.
    public static int hks_isnumber_idx(uint L, int idx)
    {
        uint o = idx < -9999 ? hks_index2adr(L, idx) : hks_index2adr_checked(L, idx);
        if (o == 0)
            return 0;
        HksObject v = getobj(o);
        if ((v.t & 0xf) == HKS_TNUMBER)
            return 1;
        return (v.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out _) ? 1 : 0;
    }

    // t6mp 00500640: luaL_checknumber.
    public static float hks_luaL_checknumber(uint L, int narg)
    {
        uint o = narg < -9999 ? hks_index2adr(L, narg) : hks_index2adr_checked(L, narg);
        float f = o == 0 ? 0.0f : hks_tonumber_obj(L, getobj(o));
        if (f == 0.0f && hks_isnumber_idx(L, narg) == 0)
            hks_luaL_typeerror(L, narg, "number"u8);
        return f;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004146f0: luaL_checkinteger (lua_tointeger = _ftol of tonumber). RECOVERY FIX (reference): 004146f0 calls
    // lua_tointeger (00660940), which tail-jumps to _ftol2_sse (00a74ee0): truncation toward zero.
    // ---------------------------------------------------------------------------
    public static int hks_luaL_checkinteger(uint L, int narg)
    {
        uint o = narg < -9999 ? hks_index2adr(L, narg) : hks_index2adr_checked(L, narg);
        int i = o == 0 ? 0 : hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o)));
        if (i == 0 && hks_isnumber_idx(L, narg) == 0)
            hks_luaL_typeerror(L, narg, "integer"u8);
        return i;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006d54e0: luaL_checkoption. `def` null = the C NULL; `lst` replaces the NULL-terminated array.
    // ---------------------------------------------------------------------------
    public static int hks_luaL_checkoption(uint L, int narg, byte[]? def, ReadOnlySpan<byte[]> lst)
    {
        byte[]? name;
        if (hks_isnone(L, narg) != 0 || hks_isnil(L, narg) != 0)
        {
            name = null;
        }
        else
        {
            uint o = hks_index2adr_checked(L, narg);
            uint s = o == 0 ? 0 : hks_tolstring(L, o, out _);
            if (s == 0)
                hks_luaL_typeerror(L, narg, "string"u8);
            name = M.CString(s).ToArray();
        }
        if (name == null)
        {
            if (def == null)
            {
                hks_luaL_typeerror(L, narg, "string"u8);
                return 0;
            }
            name = def;
        }
        int i;
        for (i = 0; i < lst.Length; ++i)
        {
            if (lst[i].AsSpan().SequenceEqual(name))   // strcmp(lst[i], name) == 0
                break;
        }
        if (i == lst.Length)
        {
            Span<byte> buf = stackalloc byte[0x40];
            int n = hks_vsnprintf(buf, "invalid option '%s'"u8, [HksPrintfArg.Str(name)]);
            buf[0x3f] = 0;
            hksi_luaL_argerror(L, narg, buf[..(n < 0 ? 0x3f : n)]);
            return 0;
        }
        return i;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004e9e60: luaL_openlibs over the table 00c8cb68 (name, luaopen_* t6mp address).
    // ---------------------------------------------------------------------------
    public static readonly hks_luaL_Reg[] hks_lualibs =
    [
        new(""u8.ToArray(), 0x0060a840),            // luaopen_base
        new("io"u8.ToArray(), 0x00592980),          // luaopen_io
        new("package"u8.ToArray(), 0x00405830),     // luaopen_package
        new("string"u8.ToArray(), 0x006ddad0),      // luaopen_string
        new("table"u8.ToArray(), 0x0051b880),       // luaopen_table
        new("math"u8.ToArray(), 0x00480e20),        // luaopen_math
        new("debug"u8.ToArray(), 0x005912d0),       // luaopen_debug
        new("serialize"u8.ToArray(), 0x00464fe0),   // luaopen_serialize
        new("profile"u8.ToArray(), 0x004deb70),     // luaopen_profile
        new("os"u8.ToArray(), 0x0063ac80),          // luaopen_os
        new("havokscript"u8.ToArray(), 0x005b0250), // luaopen_hks
    ];

    public static void hks_luaL_openlibs(uint L)
    {
        foreach (var lib in hks_lualibs)
        {
            uint cl = hksF_newCclosure(L, lib.func, 0, 0, 0);
            L_push(L, HksObject.Of(HKS_TCFUNCTION, cl));
            hks_setdebugname(L, lib.name);
            vm_call_internal(L, 0, 0, 0);
        }
    }
}
