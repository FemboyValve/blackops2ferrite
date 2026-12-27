namespace T6.Content.Hks;

// ============================================================================
// The io / serialize / profile / havokscript libraries, LUI_LuaCall_Print and the registration of every library C
// function: the C# transcription of the BlackOps2 reconstruction's hks_pc/hks_lib_misc.cpp and hks_lib_trap.h,
// corrected against t6mp where the reference registered stand-ins:
//   * luaopen_io (00592980) is transcribed from the t6mp disassembly (the reference only created an io table): the
//     "FILE*" metatable with __index and the 00c8c4c8 methods, the 3-slot environment table holding stdin / stdout /
//     stderr userdata (hks_io_newfile_desc 00965590 over 0xc-byte handles allocated through g->alloc), the environment
//     installed on the running closure (the inline lua_replace(LUA_ENVIRONINDEX)), the io functions of 00c8c468
//     registered under it and io.stdout / io.stdin / io.stderr. Its allocations shape the LUI heap, so they are retail's.
//   * profile (004deb70) registers the nine 00c8c6d8 entries (tick, stats, memorystats, graphheap and five
//     user-event functions that are all 00968300 "return 0"), not an empty table.
//   * Every io function and FILE* method has its own t6mp address (read from 00c8c468 / 00c8c4c8).
// Library bodies that are not transcribed are loud traps (HksTrapException naming the t6mp address) registered at
// their retail addresses, so identities and table shapes stay retail's and a call is never silent.
// ============================================================================

internal static partial class Hks
{
    // The library natives are registered once per process, before any HavokScript state can call them (the luaopen_*
    // functions hks_luaL_openlibs calls through closures included).
    static Hks() => hks_registerLibNatives();

    static void hks_registerLibNatives()
    {
        hks_registerBaseLib();
        hks_registerPackageLib();
        hks_registerStringLib();
        hks_registerTableLib();
        hks_registerMathLib();
        hks_registerDebugOsLib();
        hks_registerMiscLib();
    }

    /// <summary>The HKS_TRAP body: a library function whose retail body (at <paramref name="address"/>) is not
    /// transcribed. Throws a loud trap, never a Lua error.</summary>
    static int hks_libTrap(uint L, ReadOnlySpan<byte> luaname, uint address) =>
        throw new HksTrapException(address, $"{System.Text.Encoding.Latin1.GetString(luaname)} is not transcribed");

    static void hks_registerTrap(uint address, string luaname) =>
        HksNatives.Register(address, _ => throw new HksTrapException(address, $"{luaname} is not transcribed"), $"trap {luaname}");

    // t6mp 00968300: LUI_LuaCall_Print ("return 0"): the global `print` / `DebugPrint` LUI_Init installs, the hpairs
    // iterator sentinel, the profile user-event functions, and (identical COMDAT folding) the fixed heap's no-grow
    // callback.
    public static int LUI_LuaCall_Print(uint L) => 0;

    // =============================================================================================================
    // io
    // =============================================================================================================

    public const uint T6_luaopen_io = 0x00592980;
    public const uint T6_iob = 0x010528f0;          // _iob (sub_A786A2 = __iob_func): stdin, stdout +0x20, stderr +0x40

    static readonly hks_luaL_Reg[] hks_io_funcs =  // 00c8c468
    [
        new("write"u8.ToArray(), 0x00960420), new("read"u8.ToArray(), 0x009608d0), new("close"u8.ToArray(), 0x00960600),
        new("flush"u8.ToArray(), 0x0095b760), new("lines"u8.ToArray(), 0x00965850), new("input"u8.ToArray(), 0x00965be0),
        new("output"u8.ToArray(), 0x00965c00), new("type"u8.ToArray(), 0x0095c170), new("open"u8.ToArray(), 0x00965d00),
        new("tmpfile"u8.ToArray(), 0x00965c20), new("popen"u8.ToArray(), 0x00965e70),
    ];

    static readonly hks_luaL_Reg[] hks_io_methods = // 00c8c4c8 (the FILE* metatable)
    [
        new("__tostring"u8.ToArray(), 0x0095d010), new("__gc"u8.ToArray(), 0x00960650), new("close"u8.ToArray(), 0x009604a0),
        new("flush"u8.ToArray(), 0x0095cfd0), new("lines"u8.ToArray(), 0x00965770), new("read"u8.ToArray(), 0x009606a0),
        new("seek"u8.ToArray(), 0x00960ad0), new("setvbuf"u8.ToArray(), 0x00960c20), new("write"u8.ToArray(), 0x009603f0),
    ];

    // ---------------------------------------------------------------------------
    // t6mp 00965590 (desc hks_io_newfile; L in ESI, (handle, flags) on the stack): a 0x18-byte userdata
    // (hksi_luaM_malloc 00413f10, category 0x1b: header word written by the allocator), metatable 0, env = the current
    // env, linked at g->udataList, pushed, the white bit cleared while sweeping; payload {handle, flags}; then the
    // "FILE*" metatable from the registry set on it (when the userdata slot is at or above base).
    // ---------------------------------------------------------------------------
    static void hks_io_newfile_desc(uint L, uint handle, uint flags)
    {
        var m = M;
        uint payload = hks_pushudata_desc(L, 8);
        m.W32(payload, handle);
        m.W32(payload + 4, flags);
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        hks_pushlstring(L, "FILE*"u8);
        HksObject k = getobj(L_top(L) - 8);
        setobj(L_top(L) - 8, hks_gettable(L, reg.t, reg.v, k.t, k.v));
        uint ud = L_top(L) - 16;
        if (ud >= L_base(L))
        {
            hks_setmetatable(L, ud, L_top(L) - 8);
            L_settop(L, L_top(L) - 8);
        }
    }

    // The 0xc-byte handle luaopen_io builds for each standard stream: {FILE *, allocator, ud}, allocated directly
    // through g->alloc (hks_defaultAllocator when the state has none; no totalbytes accounting).
    static uint hks_io_allocHandle(uint L, uint file)
    {
        var m = M;
        uint g = L_G(L);
        uint alloc = m.U32(g + HL.global_State.alloc);
        uint ud = m.U32(g + HL.global_State.ud);
        uint fn = alloc != 0 ? alloc : T6_hks_defaultAllocator;
        uint p = 0;
        if (fn != 0)
        {
            p = HksNatives.GetAlloc(fn)(m, ud, 0, 0, 0xc);
            if (p != 0)
            {
                m.W32(p + 4, fn);
                m.W32(p + 8, ud);
            }
        }
        if (p == 0)
            throw new HksTrapException(T6_luaopen_io, "luaopen_io: a failed 0xc-byte handle allocation writes through NULL in retail");
        m.W32(p, file);
        return p;
    }

    // The inline lua_rawseti(L, -2, n) of the handle userdata into the environment table (array slot n-1 when it is
    // inside sizearray, else HashTable::insert with the number key), the barrier, pop.
    static void hks_io_rawsetEnv(uint L, int n)
    {
        var m = M;
        uint top = L_top(L);
        uint t = m.U32(top - 16 + 4);
        HksObject v = getobj(top - 8);
        if ((uint)(n - 1) < m.U32(t + HL.HksTable.sizearray))
            setobj(m.U32(t + HL.HksTable.array) + (uint)(n - 1) * 8, v);
        else
            hksH_insert(t, L, HksObject.Number((float)n), v);
        if (GcPropagating(L))
            hksC_barrier(t, v);
        L_settop(L, L_top(L) - 8);
    }

    // index2adr(LUA_ENVIRONINDEX) as luaopen_io inlines it: L->env = {table, running closure's env}.
    static uint hks_io_environ(uint L)
    {
        var m = M;
        uint closure = m.U32(L_base(L) - 8 + 4);
        uint env = m.U32(closure + HL.HksCClosure.env);
        m.W32(L + HL.lua_State.env + 4, env);
        m.W32(L + HL.lua_State.env, HKS_TTABLE);
        return env;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00592980: luaopen_io (see the file header).
    // ---------------------------------------------------------------------------
    public static int luaopen_io(uint L)
    {
        var m = M;
        hks_luaL_newmetatable(L, "FILE*"u8);
        L_push(L, HksObject.Of(HKS_TSTRING, hksS_intern(L, 0, "__index"u8, 0xf6fa1f49u)));
        L_push(L, getobj(L_top(L) - 16));
        {
            uint top = L_top(L);
            HksObject t = getobj(top - 24);
            if ((t.t & 0xf) == HKS_TTABLE && m.U32(t.v + HL.HksTable.metatable) == 0)
                hksH_set(t.v, L, getobj(top - 16), getobj(top - 8));
            else
                hks_settable_event_outofline(L, t.t, t.v, getobj(top - 16), getobj(top - 8), 0, 0x20);
            L_settop(L, top - 16);
        }
        hksI_openlib(L, null, hks_io_methods, 0, 1);
        L_settop(L, L_top(L) - 8);
        L_push(L, HksObject.Of(HKS_TTABLE, hksH_new(L, 3, 0)));
        hks_io_newfile_desc(L, hks_io_allocHandle(L, T6_iob + 0x20), 2);   // stdout
        hks_io_rawsetEnv(L, 2);
        hks_io_newfile_desc(L, hks_io_allocHandle(L, T6_iob), 2);          // stdin
        hks_io_rawsetEnv(L, 1);
        hks_io_newfile_desc(L, hks_io_allocHandle(L, T6_iob + 0x40), 2);   // stderr
        hks_io_rawsetEnv(L, 3);
        // lua_replace(L, LUA_ENVIRONINDEX): `test (ci - base_ci), 0xfffffff0; jge` - no running function when ci is
        // below base_ci
        if ((int)((m.U32(L + HL.lua_State.ci) - m.U32(L + HL.lua_State.base_ci)) & 0xfffffff0u) < 0)
        {
            hks_pushlstring(L, "no calling environment"u8);
            hksD_throw(L, HKS_ERRRUN);
        }
        {
            hks_io_environ(L);
            uint src = L_top(L) - 8;
            setobj(L + HL.lua_State.env, getobj(src));
            uint closure = m.U32(L_base(L) - 8 + 4);
            m.W32(closure + HL.HksCClosure.env, m.U32(src + 4));
            if (GcPropagating(L))
                hksC_barrier(closure, getobj(src));
            L_settop(L, src);
        }
        hksI_openlib(L, "io"u8.ToArray(), hks_io_funcs, 0, 1);
        (int Index, byte[] Name)[] std = [(2, "stdout"u8.ToArray()), (1, "stdin"u8.ToArray()), (3, "stderr"u8.ToArray())];
        foreach (var (index, name) in std)
        {
            uint env = hks_io_environ(L);
            L_push(L, hksH_getint(env, (uint)index));
            hks_setfield(L, -2, name);
        }
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005729f0: luaL_checkudata. lua_getmetatable(L, ud) (004692b0); then luaL_getmetatable(L, tname) (006e7b40:
    // push the name, registry[name] replacing it); the inline lua_rawequal(L, -1, -2) (a slot below base is "none" and
    // never equal; same tag, then by tag: nil 1, boolean / light userdata the word, number the float, else the
    // pointer); pop 2; equal -> lua_touserdata(L, ud) (0044d700). No metatable, or a different one: luaL_typerror(L,
    // ud, tname) ("%s expected, got %s", 00646640 / 004b6c50 / 00590040), which does not return.
    // ---------------------------------------------------------------------------
    static uint hks_luaL_checkudata(uint L, int ud, ReadOnlySpan<byte> tname)
    {
        if (hks_getmetatable_idx(L, ud) != 0)
        {
            HksObject reg = getobj(L_G(L) + HL.global_State.registry);
            hks_pushlstring(L, tname);
            HksObject k = getobj(L_top(L) - 8);
            setobj(L_top(L) - 8, hks_gettable(L, reg.t, reg.v, k.t, k.v));
            uint top = L_top(L);
            uint a = top - 8, b = top - 16;
            bool equal = false;
            uint @base = M.U32(L + HL.lua_State.@base);
            if (a >= @base && b >= @base)
            {
                HksObject oa = getobj(a), ob = getobj(b);
                equal = (oa.t & 0xf) == (ob.t & 0xf) && hks_rawequalObj(oa, ob);
            }
            L_settop(L, top - 16);
            if (equal)
            {
                uint o = hks_index2adr_checked(L, ud);
                return o == 0 ? 0 : hks_touserdata_obj(getobj(o));
            }
        }
        hks_luaL_typeerror(L, ud, tname);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00960650: io_gc (the FILE* metatable's __gc). p = luaL_checkudata(L, 1, "FILE*"); a closed file (handle 0)
    // does nothing. A standard stream (flags == 2: the 0xc-byte {FILE *, alloc, ud} handle luaopen_io built) frees the
    // handle through its own allocator, alloc(ud, handle, 0xc, 0), and never closes the CRT stream; any other file
    // goes through FILE*:close (009604a0, a trap: no io function that opens a file is transcribed). Returns 0.
    // ---------------------------------------------------------------------------
    public static int hks_io_gc(uint L)
    {
        var m = M;
        uint p = hks_luaL_checkudata(L, 1, "FILE*"u8);
        uint handle = m.U32(p);
        if (handle == 0)
            return 0;
        if (m.U32(p + 4) == 2)
        {
            HksNatives.GetAlloc(m.U32(handle + 4))(m, m.U32(handle + 8), handle, 0xc, 0);
            return 0;
        }
        HksNatives.Call(0x009604a0, L);
        return 0;
    }

    // =============================================================================================================
    // serialize / profile / havokscript
    // =============================================================================================================

    public const uint T6_luaopen_serialize = 0x00464fe0;
    public const uint T6_luaopen_profile = 0x004deb70;
    public const uint T6_luaopen_hks = 0x005b0250;

    static readonly hks_luaL_Reg[] hks_serialize_funcs =   // 00c8c728
        [new("persist"u8.ToArray(), 0x00967810), new("unpersist"u8.ToArray(), 0x00968170)];

    static readonly hks_luaL_Reg[] hks_profile_funcs =     // 00c8c6d8
    [
        new("tick"u8.ToArray(), 0x00961810), new("stats"u8.ToArray(), 0x0095b7e0),
        new("memorystats"u8.ToArray(), 0x0095db10), new("graphheap"u8.ToArray(), 0x009626b0),
        new("createuserevent"u8.ToArray(), 0x00968300), new("lookupusereventid"u8.ToArray(), 0x00968300),
        new("fireuserevent"u8.ToArray(), 0x00968300), new("beginuserevent"u8.ToArray(), 0x00968300),
        new("enduserevent"u8.ToArray(), 0x00968300),
    ];

    static readonly hks_luaL_Reg[] hks_hks_funcs =         // 00c8c448
    [
        new("compilerSettings"u8.ToArray(), 0x0095fde0), new("setgcweights"u8.ToArray(), 0x0095fea0),
        new("getgcweights"u8.ToArray(), 0x0095be60),
    ];

    // t6mp 00464fe0: luaopen_serialize.
    public static int luaopen_serialize(uint L)
    {
        hksI_openlib(L, "serialize"u8.ToArray(), hks_serialize_funcs, 0, 1);
        return 1;
    }

    // t6mp 004deb70: luaopen_profile.
    public static int luaopen_profile(uint L)
    {
        hksI_openlib(L, "profile"u8.ToArray(), hks_profile_funcs, 0, 1);
        return 1;
    }

    // t6mp 005b0250: luaopen_hks.
    public static int luaopen_hks(uint L)
    {
        hksI_openlib(L, "havokscript"u8.ToArray(), hks_hks_funcs, 0, 1);
        return 1;
    }

    static void hks_registerMiscLib()
    {
        HksNatives.Register(T6_luaopen_io, luaopen_io, "luaopen_io");
        HksNatives.Register(T6_luaopen_serialize, luaopen_serialize, "luaopen_serialize");
        HksNatives.Register(T6_luaopen_profile, luaopen_profile, "luaopen_profile");
        HksNatives.Register(T6_luaopen_hks, luaopen_hks, "luaopen_hks");
        if (!HksNatives.IsRegistered(T6_LUI_LuaCall_Print))
            HksNatives.Register(T6_LUI_LuaCall_Print, LUI_LuaCall_Print, "LUI_LuaCall_Print");
        string[] ioNames = ["io.write", "io.read", "io.close", "io.flush", "io.lines", "io.input", "io.output", "io.type",
            "io.open", "io.tmpfile", "io.popen"];
        for (int i = 0; i < hks_io_funcs.Length; ++i)
            hks_registerTrap(hks_io_funcs[i].func, ioNames[i]);
        string[] methodNames = ["FILE*:__tostring", "FILE*:__gc", "FILE*:close", "FILE*:flush", "FILE*:lines",
            "FILE*:read", "FILE*:seek", "FILE*:setvbuf", "FILE*:write"];
        for (int i = 0; i < hks_io_methods.Length; ++i)
        {
            if (hks_io_methods[i].func == 0x00960650)
                HksNatives.Register(0x00960650, hks_io_gc, "hks::io_gc");
            else
                hks_registerTrap(hks_io_methods[i].func, methodNames[i]);
        }
        hks_registerTrap(0x00967810, "serialize.persist");
        hks_registerTrap(0x00968170, "serialize.unpersist");
        hks_registerTrap(0x00961810, "profile.tick");
        hks_registerTrap(0x0095b7e0, "profile.stats");
        hks_registerTrap(0x0095db10, "profile.memorystats");
        hks_registerTrap(0x009626b0, "profile.graphheap");
        hks_registerTrap(0x0095fde0, "havokscript.compilerSettings");
        hks_registerTrap(0x0095fea0, "havokscript.setgcweights");
        hks_registerTrap(0x0095be60, "havokscript.getgcweights");
    }
}
