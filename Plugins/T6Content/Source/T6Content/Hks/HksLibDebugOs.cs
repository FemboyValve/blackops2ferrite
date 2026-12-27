namespace T6.Content.Hks;

// ============================================================================
// The debug and os libraries (t6mp luaL_Reg tables: debug 00c8c3c8, os 00c8c600; luaopen_debug 005912d0,
// luaopen_os 0063ac80): the C# transcription of the BlackOps2 reconstruction's hks_pc/hks_lib_debug_os.cpp (t6mp
// address in every banner). Transcribed: debug.getinfo (00963250), debug.traceback (0095eb10), os.time (00960f10)
// with hks::gettimetablefield (00960db0). Everything else is a loud trap at its t6mp address (the corpus reads only
// `debug` as a table and calls only os.time).
// ============================================================================

internal static partial class Hks
{
    // t6mp 004385d0: lua_tothread (desc): the thread pointer, or 0.
    static uint hks_dbg_tothread(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0 || (M.U32(o) & 0xf) != HKS_TTHREAD)
            return 0;
        return M.U32(o + 4);
    }

    // t6mp 00434d30: lua_isnumber on an object (a number, or a string str2number accepts).
    static bool hks_dbg_isnumber_obj(HksObject o)
    {
        if ((o.t & 0xf) == HKS_TNUMBER)
            return true;
        return (o.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(o.v), out _);
    }

    // The inlined "push a C string or nil" sequence of 00963250 (strlen + pushlstring, or a tag-0 push for NULL).
    static void hks_dbg_pushstring_or_nil(uint L, uint s)
    {
        if (s == 0)
        {
            uint top = L_top(L);
            M.W32(top, HKS_TNIL);
            L_settop(L, top + 8);
            return;
        }
        hks_pushlstring(L, M.CString(s));
    }

    // The inlined "push (float)int" sequence (CVTDQ2PS, tag 3).
    static void hks_dbg_pushint(uint L, int v) => L_push(L, HksObject.Number((float)v));

    // ---------------------------------------------------------------------------
    // t6mp 00963250: debug.getinfo([thread,] f|level [, what]) (see the reference banner): a thread first argument
    // selects L1; `what` absent/nil -> "nSluf", else lua_tolstring (argerror "%s expected, got %s"); settop(arg); the
    // L1 stack height taken before the function is moved; a number is a level (getstack failure pushes nil), else a
    // function (tags 9/10) or argerror "function or level expected", pushed and moved to L1; the options formatted
    // "%s" / ">%s" into 16 bytes with _snprintf_s(_TRUNCATE); each option after an optional '>' must be one of
    // L S f l n u (argerror(arg + 2, "invalid option")); lua_getinfo (0 -> "couldn't get debug info"); the values
    // getinfo left on L1 are moved to L; a new table filled per option from the START of the buffer.
    // ---------------------------------------------------------------------------
    static int hks_debug_getinfo(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc(HL.hks_Debug.Size);
            uint L1 = L;
            int arg = 1;
            if (L_base(L) < L_top(L) && (m.U32(L_base(L)) & 0xf) == HKS_TTHREAD)
            {
                L1 = hks_dbg_tothread(L, 1);
                arg = 2;
            }
            HksPrintfArg what;
            if (hks_isnone(L, arg + 1) == 0 && hks_isnil(L, arg + 1) == 0)
            {
                uint w = hks_tolstring_idx_desc(L, arg + 1, out _);
                if (w == 0)
                {
                    uint msg = hks_pushfstring(L, "%s expected, got %s"u8, HksPrintfArg.Str("string"u8),
                                               HksPrintfArg.Str(hks_typename_idx(L, arg + 1)));
                    hksi_luaL_argerror(L, arg + 1, msg);
                }
                what = HksPrintfArg.CStr(w);
            }
            else
            {
                what = HksPrintfArg.Str("nSluf"u8);
            }
            uint nt = L_base(L) + (uint)arg * 8;
            for (uint q = L_top(L); q < nt; q += 8)
                m.W32(q, HKS_TNIL);
            L_settop(L, nt);
            int baseline = (int)(L_top(L1) - L_base(L1)) >> 3;
            ReadOnlySpan<byte> fmt;
            if (hks_isnumber_idx(L, arg) != 0)
            {
                if (hks_lua_getstack(L1, hks_tointeger_idx_desc(L, arg), ar) == 0)
                {
                    L_push(L, HksObject.Nil);
                    return 1;
                }
                fmt = "%s"u8;
            }
            else
            {
                uint o = hks_index2adr_checked(L, arg);
                uint tag = o == 0 ? 0 : m.U32(o) & 0xf;
                if (o == 0 || (tag != HKS_TCFUNCTION && tag != HKS_TIFUNCTION))
                {
                    hksi_luaL_argerror(L, arg, "function or level expected"u8);
                    return 0;
                }
                hks_pushvalue(L, arg);
                if (L != L1)
                {
                    L_push(L1, getobj(L_top(L) - 8));
                    L_settop(L, L_top(L) - 8);
                }
                fmt = ">%s"u8;
            }
            Span<byte> options = stackalloc byte[16];
            HksCrt._vsnprintf_s(options, fmt, [what]);
            int optLen = options.IndexOf((byte)0);
            var opts = options[..optLen];
            int p = 0;
            if (p < opts.Length && opts[p] == '>')
                p++;
            for (; p < opts.Length; ++p)
            {
                switch ((char)opts[p])
                {
                    case 'L':
                    case 'S':
                    case 'f':
                    case 'l':
                    case 'n':
                    case 'u':
                        break;
                    default:
                        hksi_luaL_argerror(L, arg + 2, "invalid option"u8);
                        return 0;
                }
            }
            if (hksi_lua_getinfo(L1, opts, ar) == 0)
            {
                hks_luaL_error(L, "couldn't get debug info"u8);
                return 0;
            }
            int count = ((int)(L_top(L1) - L_base(L1)) >> 3) - baseline;
            if (L1 != L)
            {
                uint src = unchecked(L_top(L1) - (uint)count * 8);
                uint dst = L_top(L);
                for (int k = count; k != 0; --k, src += 8, dst += 8)
                    setobj(dst, getobj(src));
                L_settop(L, L_top(L) + (uint)count * 8);
                L_settop(L1, unchecked(L_top(L1) - (uint)count * 8));
            }
            uint t = hksH_new(L, 0, 0);
            L_push(L, HksObject.Of(HKS_TTABLE, t));
            foreach (byte c in opts)
            {
                switch ((char)c)
                {
                    case 'L':
                        L_push(L, getobj(L_top(L) - 16));
                        hks_setfield(L, -2, "activelines"u8);
                        break;
                    case 'S':
                        hks_dbg_pushstring_or_nil(L, m.U32(ar + HL.hks_Debug.source));
                        hks_setfield(L, -2, "source"u8);
                        hks_pushlstring(L, m.CString(ar + HL.hks_Debug.short_src));
                        hks_setfield(L, -2, "short_src"u8);
                        hks_dbg_pushint(L, m.I32(ar + HL.hks_Debug.linedefined));
                        hks_setfield(L, -2, "linedefined"u8);
                        hks_dbg_pushint(L, m.I32(ar + HL.hks_Debug.lastlinedefined));
                        hks_setfield(L, -2, "lastlinedefined"u8);
                        hks_dbg_pushstring_or_nil(L, m.U32(ar + HL.hks_Debug.what));
                        hks_setfield(L, -2, "what"u8);
                        break;
                    case 'f':
                        hks_pushvalue(L, -1 - count);
                        hks_setfield(L, -2, "func"u8);
                        break;
                    case 'l':
                        hks_dbg_pushint(L, m.I32(ar + HL.hks_Debug.currentline));
                        hks_setfield(L, -2, "currentline"u8);
                        break;
                    case 'n':
                        hks_dbg_pushstring_or_nil(L, m.U32(ar + HL.hks_Debug.name));
                        hks_setfield(L, -2, "name"u8);
                        hks_dbg_pushstring_or_nil(L, m.U32(ar + HL.hks_Debug.namewhat));
                        hks_setfield(L, -2, "namewhat"u8);
                        break;
                    case 'u':
                        hks_dbg_pushint(L, m.I32(ar + HL.hks_Debug.nups));
                        hks_setfield(L, -2, "nups"u8);
                        break;
                    default:
                        break;
                }
            }
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095eb10: debug.traceback([thread,] [msg [, level]]): a thread first argument becomes L1 and is removed
    // with a memmove of top - base slots from base + 1 (it also reads the slot at top), top--; a function first
    // argument is returned unchanged (settop(1)); level = checkinteger(2) when present and not nil, else (L == L1);
    // a string/number first argument: settop(1), push "\n" (interned, hash 0x6b36abba), traceback(L, L1, level, 10),
    // concat(3); anything else: traceback alone. Returns 1.
    // ---------------------------------------------------------------------------
    static int hks_debug_traceback(uint L)
    {
        var m = M;
        uint L1 = L;
        uint @base = L_base(L);
        uint top = L_top(L);
        if (@base < top && (m.U32(@base) & 0xf) == HKS_TTHREAD)
        {
            L1 = m.U32(@base + 4);
            int n = (int)(top - @base) >> 3;
            if (-n < 0)
            {
                uint d = unchecked(top - (uint)n * 8);
                for (int k = 0; k < (n & 0x1fffffff); ++k)
                    setobj(d + (uint)k * 8, getobj(d + (uint)k * 8 + 8));
            }
            L_settop(L, top - 8);
        }
        @base = L_base(L);
        top = L_top(L);
        if (@base < top && ((m.U32(@base) & 0xf) == HKS_TCFUNCTION || (m.U32(@base) & 0xf) == HKS_TIFUNCTION))
        {
            uint nt = @base + 8;
            for (uint q = top; q < nt; q += 8)
                m.W32(q, HKS_TNIL);
            L_settop(L, nt);
            return 1;
        }
        int level;
        if (@base + 8 < top && (m.U32(@base + 8) & 0xf) != 0)
            level = hks_luaL_checkinteger(L, 2);
        else
            level = L == L1 ? 1 : 0;
        @base = L_base(L);
        top = L_top(L);
        if (@base < top && ((m.U32(@base) & 0xf) == HKS_TSTRING || (m.U32(@base) & 0xf) == HKS_TNUMBER))
        {
            uint nt = @base + 8;
            for (uint q = top; q < nt; q += 8)
                m.W32(q, HKS_TNIL);
            L_settop(L, nt);
            uint nl = hksS_intern(L, 0, "\n"u8, 0x6b36abbau);
            L_push(L, HksObject.Of(HKS_TSTRING, nl));
            hks_traceback(L, L1, level, 10);
            hks_concat(L, 3);
            return 1;
        }
        hks_traceback(L, L1, level, 10);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00960db0: hks::gettimetablefield(L, key, optional, def) (L in ESI): key push (nil for a NULL key),
    // gettable of base[0] (read before the push), "%s must be in the table" when required and the field is nil or
    // not a number, the default when nil or not a number, else the number or str2number value truncated
    // (CVTTSS2SI; a failed str2number truncates 0.0).
    // ---------------------------------------------------------------------------
    static int hks_gettimetablefield(uint L, byte[] key, int optional, int def)
    {
        HksObject t = getobj(L_base(L));
        hks_pushlstring(L, key);
        HksObject k = getobj(L_top(L) - 8);
        HksObject r = hks_gettable(L, t.t, t.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
        uint o = L_top(L) - 8;
        if (optional == 0)
        {
            if (o < L_base(L) || (M.U32(o) & 0xf) == 0 || !hks_dbg_isnumber_obj(getobj(o)))
            {
                hks_luaL_error(L, "%s must be in the table"u8, HksPrintfArg.Str(key));
                return 0;
            }
        }
        if (o < L_base(L) || (M.U32(o) & 0xf) == 0 || !hks_dbg_isnumber_obj(getobj(o)))
        {
            L_settop(L, L_top(L) - 8);
            return def;
        }
        HksObject v = getobj(o);
        L_settop(L, L_top(L) - 8);
        if ((v.t & 0xf) == HKS_TNUMBER)
            return hks_ftoi_trunc(v.n);
        if ((v.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out float s))
            return hks_ftoi_trunc(s);
        return hks_ftoi_trunc(0.0f);
    }

    // ---- the CRT's _mktime64 (mktime.c _make__time64_t(tb, ultflag = 1)) --------------------------------------------
    static readonly int[] s_crtDays = [-1, 30, 58, 89, 119, 150, 180, 211, 242, 272, 303, 333, 364];

    static long crt_elapsedLeapYears(long y) => (y - 1) / 4 - (y - 1) / 100 + (y + 299) / 400 - 17;
    static bool crt_isLeapYear(long y) => (y % 4 == 0 && y % 100 != 0) || (y + 1900) % 400 == 0;

    // _localtime64_s range check and tm_isdst of the host zone (the CRT's __tzset reads the OS time zone).
    static bool crt_localtimeIsDst(long t, out bool ok)
    {
        ok = t >= 0 && t <= 32535215999L;
        if (!ok)
            return false;
        var utc = DateTimeOffset.FromUnixTimeSeconds(t);
        return TimeZoneInfo.Local.IsDaylightSavingTime(utc);
    }

    static long crt_mktime64(int year, int mon, int mday, int hour, int min, int sec, int isdst)
    {
        long tmptm1 = year;
        if (tmptm1 < 70 - 1 || tmptm1 > 1100 + 1)
            return -1;
        if (mon < 0 || mon > 11)
        {
            tmptm1 += mon / 12;
            if ((mon %= 12) < 0)
            {
                mon += 12;
                tmptm1--;
            }
            if (tmptm1 < 70 - 1 || tmptm1 > 1100 + 1)
                return -1;
        }
        long tmptm2 = s_crtDays[mon];
        if (crt_isLeapYear(tmptm1) && mon > 1)
            tmptm2++;
        long tmptm3 = (tmptm1 - 70) * 365 + crt_elapsedLeapYears(tmptm1) + tmptm2;
        tmptm1 = tmptm3 + mday;
        tmptm1 = tmptm1 * 24 + hour;
        tmptm1 = tmptm1 * 60 + min;
        tmptm1 = tmptm1 * 60 + sec;
        var zone = TimeZoneInfo.Local;
        long timezone = -(long)zone.BaseUtcOffset.TotalSeconds;
        long dstbias = -3600;
        tmptm1 += timezone;
        bool zoneDst = crt_localtimeIsDst(tmptm1, out bool ok);
        if (!ok)
            return -1;
        if (isdst > 0 || (isdst < 0 && zoneDst))
        {
            tmptm1 += dstbias;
            crt_localtimeIsDst(tmptm1, out ok);
            if (!ok)
                return -1;
        }
        return tmptm1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00960f10: hks::os_time([t]): no argument at all ((top - base) & ~7 == 0, not nil): _time64(NULL);
    // otherwise argument 1 must be a table; struct tm from year - 1900, month - 1, day (required), hour, min, sec
    // (optional, default 0); isdst: nil -> -1, false -> 0, anything else -> 1; _mktime64; -1 raises "error in getting
    // time for ..."; pushes (float) of the LOW 32 bits of the __time64_t (CVTSI2SS EAX).
    // ---------------------------------------------------------------------------
    static int hks_os_time(uint L)
    {
        var m = M;
        long t;
        if (((L_top(L) - L_base(L)) & ~7u) == 0)
        {
            t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        else
        {
            if (!(L_base(L) < L_top(L) && (m.U32(L_base(L)) & 0xf) == HKS_TTABLE))
                hks_luaL_typeerror(L, 1, "table"u8);
            int year = hks_gettimetablefield(L, "year"u8.ToArray(), 0, 0) - 0x76c;
            int mon = hks_gettimetablefield(L, "month"u8.ToArray(), 0, 0) - 1;
            int mday = hks_gettimetablefield(L, "day"u8.ToArray(), 0, 0);
            int hour = hks_gettimetablefield(L, "hour"u8.ToArray(), 1, 0);
            int min = hks_gettimetablefield(L, "min"u8.ToArray(), 1, 0);
            int sec = hks_gettimetablefield(L, "sec"u8.ToArray(), 1, 0);
            HksObject tbl = getobj(L_base(L));
            hks_pushlstring(L, "isdst"u8);
            HksObject k = getobj(L_top(L) - 8);
            HksObject r = hks_gettable(L, tbl.t, tbl.v, k.t, k.v);
            uint top = L_top(L) - 8;
            setobj(top, r);
            int isdst;
            if (top < L_base(L))
                isdst = 0;
            else if ((r.t & 0xf) == 0)
                isdst = -1;
            else if ((r.t & 0xf) == HKS_TBOOLEAN && r.v == 0)
                isdst = 0;
            else
                isdst = 1;
            L_settop(L, top);
            t = crt_mktime64(year, mon, mday, hour, min, sec, isdst);
            if (t == -1)
            {
                hks_luaL_error(L,
                    "error in getting time for year(%d), month(%d), day(%d), hours(%d), minute(%d), and second(%d)"u8,
                    year, mon, mday, hour, min, sec);
                return 0;
            }
        }
        L_push(L, HksObject.Number((float)(int)(uint)(t & 0xffffffffL)));
        return 1;
    }

    public const uint T6_luaopen_debug = 0x005912d0;
    public const uint T6_luaopen_os = 0x0063ac80;

    // t6mp 00c8c3c8.
    static readonly hks_luaL_Reg[] hks_debug_funcs =
    [
        new("getfenv"u8.ToArray(), 0x0095b2a0), new("getinfo"u8.ToArray(), 0x00963250), new("getlocal"u8.ToArray(), 0x0095cae0),
        new("getmetatable"u8.ToArray(), 0x0095b690), new("getregistry"u8.ToArray(), 0x00959c40),
        new("getupvalue"u8.ToArray(), 0x0095cc80), new("setfenv"u8.ToArray(), 0x00964920), new("setlocal"u8.ToArray(), 0x0095ce20),
        new("setfname"u8.ToArray(), 0x009649e0), new("setmetatable"u8.ToArray(), 0x009654d0),
        new("setupvalue"u8.ToArray(), 0x00964430), new("traceback"u8.ToArray(), 0x0095eb10),
        new("c_breakpoint"u8.ToArray(), 0x00959c30), new("print"u8.ToArray(), 0x00959c00), new("inspect"u8.ToArray(), 0x009669c0),
    ];

    // t6mp 00c8c600.
    static readonly hks_luaL_Reg[] hks_os_funcs =
    [
        new("clock"u8.ToArray(), 0x0055fdc0), new("exit"u8.ToArray(), 0x006d3980), new("remove"u8.ToArray(), 0x006d91a0),
        new("rename"u8.ToArray(), 0x004f6c50), new("date"u8.ToArray(), 0x0095d5a0), new("time"u8.ToArray(), 0x00960f10),
        new("difftime"u8.ToArray(), 0x0095d930), new("setlocale"u8.ToArray(), 0x0095e2f0),
        new("rawclock"u8.ToArray(), 0x00959d00), new("clockpersecond"u8.ToArray(), 0x00959cd0),
        new("tmpname"u8.ToArray(), 0x00960d50), new("sleep"u8.ToArray(), 0x0095d4c0), new("execute"u8.ToArray(), 0x0063dc00),
        new("getenv"u8.ToArray(), 0x004621f0),
    ];

    static void hks_registerDebugOsLib()
    {
        HksNatives.Register(0x00963250, hks_debug_getinfo, "hks_debug_getinfo");
        HksNatives.Register(0x0095eb10, hks_debug_traceback, "hks_debug_traceback");
        HksNatives.Register(0x00960f10, hks_os_time, "hks::os_time");
        foreach (var r in hks_debug_funcs)
        {
            if (r.func != 0x00963250 && r.func != 0x0095eb10)
                hks_registerTrap(r.func, "debug." + System.Text.Encoding.Latin1.GetString(r.name));
        }
        foreach (var r in hks_os_funcs)
        {
            if (r.func != 0x00960f10)
                hks_registerTrap(r.func, "os." + System.Text.Encoding.Latin1.GetString(r.name));
        }
        HksNatives.Register(T6_luaopen_debug, luaopen_debug, "luaopen_debug");
        HksNatives.Register(T6_luaopen_os, luaopen_os, "luaopen_os");
    }

    // t6mp 005912d0: luaopen_debug.
    public static int luaopen_debug(uint L)
    {
        hksI_openlib(L, "debug"u8.ToArray(), hks_debug_funcs, 0, 1);
        return 1;
    }

    // t6mp 0063ac80: luaopen_os.
    public static int luaopen_os(uint L)
    {
        hksI_openlib(L, "os"u8.ToArray(), hks_os_funcs, 0, 1);
        return 1;
    }
}
