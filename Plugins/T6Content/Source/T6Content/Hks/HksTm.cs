namespace T6.Content.Hks;

// ============================================================================
// Metamethod dispatch: gettable/settable event paths, arithmetic fallbacks, comparison and concat handlers,
// tostring. The C# transcription of the BlackOps2 reconstruction's hks_pc/hks_tm.cpp (t6mp.exe addresses in every
// banner). Where t6mp disagrees with the reference C++, t6mp wins and the banner says so ("RETAIL FIX").
//
// Calling shape kept from retail: the "outofline" families take the object as two words (tag, value) because the
// interpreter passes register halves, the key either as an HksObject (generic), a string pointer (_string) or a float
// (_number), the current instruction pointer (for error reporting) and a loop budget of 0x20 ("loop in
// gettable/settable"). A `const HksObject *` the callee only reads is an HksObject passed by value (HksState.cs port
// conventions); every one of them is read before anything can move or overwrite its slot, as in t6mp (the reference's
// RECOVERY FIX in hks_gettable_obj_tail is what the by-value copy guarantees everywhere).
// ============================================================================

internal static partial class Hks
{
    // t6mp 0104f29c: the 13 type-name pointers indexed by tag (nil, boolean, userdata, number, string, table,
    // function, userdata, thread, function, function, ui64, struct).
    public static readonly byte[][] hks_typenames =
    [
        "nil"u8.ToArray(), "boolean"u8.ToArray(), "userdata"u8.ToArray(), "number"u8.ToArray(),
        "string"u8.ToArray(), "table"u8.ToArray(), "function"u8.ToArray(), "userdata"u8.ToArray(),
        "thread"u8.ToArray(), "function"u8.ToArray(), "function"u8.ToArray(), "ui64"u8.ToArray(),
        "struct"u8.ToArray(),
    ];

    /// <summary>hks_typenames[tag] as a printf argument.</summary>
    static HksPrintfArg hks_typenameArg(uint tag) => HksPrintfArg.Str(hks_typenames[tag & 0xf]);

    // t6mp 006276e0: fasttm (desc): raw lookup of g->tmname[event] in a metatable.
    public static HksObject hks_fasttm(uint L, uint mt, int @event) =>
        hksH_getstr(mt, HKS_TSTRING, M.U32(L_G(L) + HL.global_State.tmname + (uint)@event * 4));

    // The metatable of an arbitrary object: tables and userdata carry their own (+8); other types use the per-type
    // metatable stored in the registry under the type-name string (g+0x1c0 + tag*8 is the value half of
    // typeName[tag+1]). Inlined in 0042b1d0 / 0095b300 / 00606690 / 00404810 / ...
    static uint hks_getmetatable_of(uint L, uint tag, uint value)
    {
        var m = M;
        if (tag == HKS_TTABLE || tag == HKS_TUSERDATA)
            return m.U32(value + HL.HksTable.metatable);   // +8 in both layouts
        uint g = L_G(L);
        HksObject o = hksH_getstr(m.U32(g + HL.global_State.registry + 4), HKS_TSTRING,
                                  m.U32(g + HL.global_State.typeName + (tag + 1) * 8 + 4));
        if ((o.t & 0xf) != 0)
            return o.v;
        return 0;
    }

    // g->tmname[event] (the interned metamethod-name string).
    static uint hks_tmname(uint L, int @event) => M.U32(L_G(L) + HL.global_State.tmname + (uint)@event * 4);

    // t6mp 0095b300: gettm (desc): the metamethod `event` of object o (nil if none).
    public static HksObject hks_gettm(uint L, HksObject o, int @event)
    {
        uint mt = hks_getmetatable_of(L, o.t & 0xf, o.v);
        if (mt == 0)
            return new HksObject(0, 0);
        return hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, @event));
    }

    // Pushes {fn, a, b} and calls with one result (the callBinaryHandler / comparison shape); returns the result and
    // pops it.
    static HksObject hks_call_tm2(uint L, HksObject tm, HksObject a, HksObject b, uint pc)
    {
        var m = M;
        if (m.U32(L + HL.lua_State.stack_last) < L_top(L) + 3 * 8)
            hksD_growstack(L, 3);
        uint top = L_top(L);
        setobj(top, tm);
        setobj(top + 8, a);
        setobj(top + 16, b);
        L_settop(L, top + 24);
        vm_call_internal(L, 2, 1, pc);
        HksObject r = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return r;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00699370: gettable_event_outofline_tail. `tm` is the __index handler already looked up: a function is
    // called with (t, key); a table recurses with a budget.
    // ---------------------------------------------------------------------------
    public static HksObject hks_gettable_event_tail(uint L, uint t, uint tv, uint kt, uint kv, uint pc, HksObject tm,
                                                    int loop)
    {
        uint tag = tm.t & 0xf;
        var key = new HksObject(kt, kv);
        if (tag != HKS_TCFUNCTION && tag != HKS_TIFUNCTION)
        {
            if (loop == 0)
                hks_luaL_error(L, "loop in gettable"u8);
            if (tag == HKS_TTABLE)
            {
                HksObject r = hksH_getstr(tm.v, kt, kv);
                if ((r.t & 0xf) == 0)
                    return Hks_GettableEventOutofline(L, tm.t, tm.v, kt, kv, pc, loop - 1);
                return r;
            }
            return hks_gettable_event(L, tm.t, tm.v, kt, kv, pc, loop - 1);
        }
        return hks_call_tm2(L, tm, new HksObject(t, tv), key, pc);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0040e5e0: Hks_GettableEventOutofline: the table-with-metatable branch of a string-key get (raw lookup
    // already failed).
    // ---------------------------------------------------------------------------
    public static HksObject Hks_GettableEventOutofline(uint L, uint t, uint tbl, uint kt, uint kv, uint pc, int loop)
    {
        uint mt = M.U32(tbl + HL.HksTable.metatable);
        if (mt == 0)
            return new HksObject(0, 0);
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
        {
            // RECOVERY FIX (S6-SPEC, reference): retail returns an explicit {0, 0} here (0040e610 / 006d7320 /
            // 00574e60: `xor eax,eax; xor edx,edx`), not the nil handler word pair.
            return new HksObject(0, 0);
        }
        return hks_gettable_event_tail(L, t, tbl, kt, kv, pc, tm, loop);
    }

    // t6mp 0042b1d0: gettable_event (desc) for a non-table object (string key).
    public static HksObject hks_gettable_event(uint L, uint t, uint tv, uint kt, uint kv, uint pc, int loop)
    {
        uint tag = t & 0xf;
        uint mt = hks_getmetatable_of(L, tag, tv);
        if (mt == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        return hks_gettable_event_tail(L, t, tv, kt, kv, pc, tm, loop);
    }

    // t6mp 006eef90: the number-key tail.
    public static HksObject hks_gettable_num_tail(uint L, uint t, uint tv, float key, uint pc, HksObject tm, int loop)
    {
        uint tag = tm.t & 0xf;
        if (tag != HKS_TCFUNCTION && tag != HKS_TIFUNCTION)
        {
            if (loop == 0)
                hks_luaL_error(L, "loop in gettable"u8);
            if (tag == HKS_TTABLE)
            {
                HksObject r = hksH_getnum(tm.v, key);
                if ((r.t & 0xf) == 0)
                    return hks_gettable_num_table(L, tm.t, tm.v, key, pc, loop - 1);
                return r;
            }
            return hks_gettable_num_event(L, tm.t, tm.v, key, pc, loop - 1);
        }
        return hks_call_tm2(L, tm, new HksObject(t, tv), HksObject.Number(key), pc);
    }

    // t6mp 006d72f0: the number-key table-with-metatable branch.
    public static HksObject hks_gettable_num_table(uint L, uint t, uint tbl, float key, uint pc, int loop)
    {
        uint mt = M.U32(tbl + HL.HksTable.metatable);
        if (mt == 0)
            return new HksObject(0, 0);
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
            return new HksObject(0, 0);   // RECOVERY FIX (S6-SPEC): explicit {0, 0} (006d7320)
        return hks_gettable_num_tail(L, t, tbl, key, pc, tm, loop);
    }

    // t6mp 00552710: the number-key non-table branch.
    public static HksObject hks_gettable_num_event(uint L, uint t, uint tv, float key, uint pc, int loop)
    {
        uint tag = t & 0xf;
        uint mt = hks_getmetatable_of(L, tag, tv);
        if (mt == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        return hks_gettable_num_tail(L, t, tv, key, pc, tm, loop);
    }

    // t6mp 006956a0: the generic-key tail. `key` is copied on entry: 00695734 copies *key into registers BEFORE the
    // growApiStack check at 00695740 (the reference's RECOVERY FIX, S6-SPEC).
    public static HksObject hks_gettable_obj_tail(uint L, uint t, uint tv, HksObject key, uint pc, HksObject tm,
                                                  int loop)
    {
        uint tag = tm.t & 0xf;
        if (tag == HKS_TCFUNCTION || tag == HKS_TIFUNCTION)
            return hks_call_tm2(L, tm, new HksObject(t, tv), key, pc);
        if (loop == 0)
            hks_luaL_error(L, "loop in gettable"u8);
        if (tag != HKS_TTABLE)
            return hks_gettable_obj_event(L, tm.t, tm.v, key, pc, loop - 1);
        HksObject r = hksH_get(tm.v, key);
        if ((r.t & 0xf) == 0)
            return hks_gettable_obj_table(L, tm.t, tm.v, key, pc, loop - 1);
        return r;
    }

    // t6mp 00574e30: the generic-key table-with-metatable branch.
    public static HksObject hks_gettable_obj_table(uint L, uint t, uint tbl, HksObject key, uint pc, int loop)
    {
        uint mt = M.U32(tbl + HL.HksTable.metatable);
        if (mt == 0)
            return new HksObject(0, 0);
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
            return new HksObject(0, 0);   // RECOVERY FIX (S6-SPEC): explicit {0, 0} (00574e60)
        return hks_gettable_obj_tail(L, t, tbl, key, pc, tm, loop);
    }

    // t6mp 00478b80: the generic-key non-table branch.
    public static HksObject hks_gettable_obj_event(uint L, uint t, uint tv, HksObject key, uint pc, int loop)
    {
        uint tag = t & 0xf;
        uint mt = hks_getmetatable_of(L, tag, tv);
        if (mt == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        HksObject tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_INDEX));
        if ((tm.t & 0xf) == 0)
            hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
        return hks_gettable_obj_tail(L, t, tv, key, pc, tm, loop);
    }

    // Pushes {fn, t, key, val} and calls with no result (the settable shape). key/val are copied before the stack
    // check (they may live in the stack being reallocated).
    static void hks_call_tm3(uint L, HksObject tm, uint t, uint tv, HksObject key, HksObject val, uint pc)
    {
        if (M.U32(L + HL.lua_State.stack_last) < L_top(L) + 4 * 8)
            hksD_growstack(L, 4);
        uint top = L_top(L);
        setobj(top, tm);
        setobj(top + 8, new HksObject(t, tv));
        setobj(top + 16, key);
        setobj(top + 24, val);
        L_settop(L, top + 32);
        vm_call_internal(L, 3, 0, pc);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00404810: hks::settable_event_outofline (generic key). RECOVERY FIX (S6-SPEC, reference): no
    // `metatable == 0` test on the table branch; retail (004048bb / 0047ca83 / 0062d927) reads the metatable
    // unguarded. Every caller (execute<0>, hks_settable) only comes here for a table that has one, and the loop below
    // rawsets a metatable-less handler table itself.
    // ---------------------------------------------------------------------------
    public static void hks_settable_event_outofline(uint L, uint t, uint tv, HksObject key, HksObject val, uint pc,
                                                    int loop)
    {
        for (; ; )
        {
            uint tag = t & 0xf;
            HksObject tm;
            if (tag == HKS_TTABLE)
            {
                uint tbl = tv;
                HksObject cur = hksH_get(tbl, key);
                if ((cur.t & 0xf) != 0)
                {
                    hksH_set(tbl, L, key, val);
                    return;
                }
                tm = hksH_getstr(M.U32(tbl + HL.HksTable.metatable), HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                {
                    hksH_set(tbl, L, key, val);
                    return;
                }
            }
            else
            {
                uint mt = hks_getmetatable_of(L, tag, tv);
                if (mt == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
                tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
            }
            if ((tm.t & 0xf) == HKS_TCFUNCTION || (tm.t & 0xf) == HKS_TIFUNCTION)
            {
                hks_call_tm3(L, tm, t, tv, key, val, pc);
                return;
            }
            if (loop == 0)
                hks_luaL_error(L, "loop in settable"u8);
            if ((tm.t & 0xf) == HKS_TTABLE && M.U32(tm.v + HL.HksTable.metatable) == 0)
            {
                hksH_set(tm.v, L, key, val);
                return;
            }
            loop--;
            t = tm.t;
            tv = tm.v;
        }
    }

    // t6mp 0047ca40: settable_event_outofline_string (same RECOVERY FIX as 00404810).
    public static void hks_settable_event_outofline_string(uint L, uint t, uint tv, uint key, HksObject val, uint pc,
                                                           int loop)
    {
        for (; ; )
        {
            uint tag = t & 0xf;
            HksObject tm;
            if (tag == HKS_TTABLE)
            {
                uint tbl = tv;
                HksObject cur = hksH_getstr(tbl, HKS_TSTRING, key);
                if ((cur.t & 0xf) != 0)
                {
                    hksH_setstr(tbl, L, key, val);
                    return;
                }
                tm = hksH_getstr(M.U32(tbl + HL.HksTable.metatable), HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                {
                    hksH_setstr(tbl, L, key, val);
                    return;
                }
            }
            else
            {
                uint mt = hks_getmetatable_of(L, tag, tv);
                if (mt == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
                tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
            }
            if ((tm.t & 0xf) == HKS_TCFUNCTION || (tm.t & 0xf) == HKS_TIFUNCTION)
            {
                hks_call_tm3(L, tm, t, tv, HksObject.Of(HKS_TSTRING, key), val, pc);
                return;
            }
            if (loop == 0)
                hks_luaL_error(L, "loop in settable"u8);
            if ((tm.t & 0xf) == HKS_TTABLE && M.U32(tm.v + HL.HksTable.metatable) == 0)
            {
                hksH_setstr(tm.v, L, key, val);
                return;
            }
            loop--;
            t = tm.t;
            tv = tm.v;
        }
    }

    // t6mp 0062d8e0: settable_event_outofline_number (same RECOVERY FIX as 00404810).
    public static void hks_settable_event_outofline_number(uint L, uint t, uint tv, float key, HksObject val, uint pc,
                                                           int loop)
    {
        for (; ; )
        {
            uint tag = t & 0xf;
            HksObject tm;
            if (tag == HKS_TTABLE)
            {
                uint tbl = tv;
                HksObject cur = hksH_getnum(tbl, key);
                if ((cur.t & 0xf) != 0)
                {
                    hksH_setnum(tbl, L, key, val);
                    return;
                }
                tm = hksH_getstr(M.U32(tbl + HL.HksTable.metatable), HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                {
                    hksH_setnum(tbl, L, key, val);
                    return;
                }
            }
            else
            {
                uint mt = hks_getmetatable_of(L, tag, tv);
                if (mt == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
                tm = hksH_getstr(mt, HKS_TSTRING, hks_tmname(L, HKS_TM_NEWINDEX));
                if ((tm.t & 0xf) == 0)
                    hks_luaL_error(L, "attempt to index a %s value"u8, hks_typenameArg(tag));
            }
            if ((tm.t & 0xf) == HKS_TCFUNCTION || (tm.t & 0xf) == HKS_TIFUNCTION)
            {
                hks_call_tm3(L, tm, t, tv, HksObject.Number(key), val, pc);
                return;
            }
            if (loop == 0)
                hks_luaL_error(L, "loop in settable"u8);
            if ((tm.t & 0xf) == HKS_TTABLE && M.U32(tm.v + HL.HksTable.metatable) == 0)
            {
                hksH_setnum(tm.v, L, key, val);
                return;
            }
            loop--;
            t = tm.t;
            tv = tm.v;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 006191f0: hks_gettable (the API gettable: raw string-key lookup on a table, else the event paths; no pc).
    // ---------------------------------------------------------------------------
    public static HksObject hks_gettable(uint L, uint t, uint tv, uint kt, uint kv)
    {
        if ((t & 0xf) == HKS_TTABLE)
        {
            HksObject r = hksH_getstr(tv, kt, kv);
            if ((r.t & 0xf) == 0)
                return Hks_GettableEventOutofline(L, t, tv, kt, kv, 0, 0x20);
            return r;
        }
        return hks_gettable_event(L, t, tv, kt, kv, 0, 0x20);
    }

    // t6mp 0045f060: the API settable: rawset when a table has no metatable.
    public static void hks_settable(uint L, HksObject t, HksObject key, HksObject val)
    {
        if ((t.t & 0xf) == HKS_TTABLE && M.U32(t.v + HL.HksTable.metatable) == 0)
        {
            hksH_set(t.v, L, key, val);
            return;
        }
        hks_settable_event_outofline(L, t.t, t.v, key, val, 0, 0x20);
    }

    /// <summary>hks_settable on three stack slots (the <c>hks_settable(L, top - 3, top - 2, top - 1)</c> shape every
    /// binding uses): the objects are read at entry, as 0045f060 reads them before anything can move the stack.</summary>
    public static void hks_settable(uint L, uint t, uint key, uint val) =>
        hks_settable(L, getobj(t), getobj(key), getobj(val));

    // ---------------------------------------------------------------------------
    // t6mp 00406ea0: callBinaryHandler. Handler from a, else from b; the error message differs for the unary events
    // (10 __len, 11 __unm). The caller has made room for the three pushed slots (00406f47.. pushes unchecked).
    // `a` / `b` are addresses (retail reads *a / *b after the handler lookup, 00406f47..00406f52); the HksObject
    // overload below is the same body for operands the caller holds in locals.
    // ---------------------------------------------------------------------------
    public static void callBinaryHandler(uint L, uint a, uint b, int @event, ReadOnlySpan<byte> opname, uint pc) =>
        callBinaryHandler(L, getobj(a), getobj(b), @event, opname, pc);

    public static void callBinaryHandler(uint L, HksObject a, HksObject b, int @event, ReadOnlySpan<byte> opname,
                                         uint pc)
    {
        HksObject tm = hks_gettm(L, a, @event);
        if ((tm.t & 0xf) == 0)
        {
            tm = hks_gettm(L, b, @event);
            if ((tm.t & 0xf) == 0)
            {
                if (@event == HKS_TM_UNM || @event == HKS_TM_LEN)
                    hks_luaL_error(L, "operator %s is not supported for %s %s"u8, HksPrintfArg.Str(opname),
                                   HksPrintfArg.Str(opname), hks_typenameArg(a.t));
                else
                    hks_luaL_error(L, "operator %s is not supported for %s %s %s"u8, HksPrintfArg.Str(opname),
                                   hks_typenameArg(a.t), HksPrintfArg.Str(opname), hks_typenameArg(b.t));
            }
        }
        uint top = L_top(L);
        setobj(top, tm);
        setobj(top + 8, a);
        setobj(top + 16, b);
        L_settop(L, top + 24);
        vm_call_internal(L, 2, 1, pc);
    }

    // t6mp 005e2f60: get_compTM (desc): both operands the same type and the same handler for `event`, else nil.
    public static HksObject hks_equal_tm(uint L, HksObject a, HksObject b, int @event)
    {
        if (((a.t ^ b.t) & 0xf) != 0)
            return new HksObject(0, 0);
        HksObject ta = hks_gettm(L, a, @event);
        if ((ta.t & 0xf) != 0)
        {
            HksObject tb = hks_gettm(L, b, @event);
            if ((tb.t & 0xf) != 0 && ta.t == tb.t && ta.v == tb.v)
                return ta;
        }
        return new HksObject(0, 0);
    }

    // t6mp 00411ab0: Hks_ArithOpChecked: the comparison handler lookup that errors when there is none.
    public static HksObject Hks_ArithOpChecked(uint L, HksObject a, HksObject b, int @event, ReadOnlySpan<byte> opname)
    {
        HksObject tm = hks_equal_tm(L, a, b, @event);
        if ((tm.t & 0xf) == 0)
            hks_luaL_error(L, "operator %s is not supported for %s %s %s"u8, HksPrintfArg.Str(opname),
                           hks_typenameArg(a.t), HksPrintfArg.Str(opname), hks_typenameArg(b.t));
        return tm;
    }

    // ---------------------------------------------------------------------------
    // The SSE float modulo as compiled in execute<0> MOD and 00480fe0: f = a / b; fl = floor(f) via the 2^23
    // magic-number trick; a - fl * b. RECOVERY FIX (S6-SPEC, reference): 00b69797 / 004810c1 are
    // `cmpnless (r - q), sign`, i.e. NOT(r - q <= sign), which is also true when unordered.
    // ---------------------------------------------------------------------------
    public static float hks_fmod_retail(float a, float b)
    {
        float q = a / b;
        uint qbits = BitConverter.SingleToUInt32Bits(q);
        uint signbits = qbits & 0x80000000u;
        float sign = BitConverter.UInt32BitsToSingle(signbits);
        uint absbits = qbits ^ signbits;
        float absq = BitConverter.UInt32BitsToSingle(absbits);
        uint magicbits = (absq < 8388608.0f ? 0x4b000000u : 0u) | signbits;
        float magic = BitConverter.UInt32BitsToSingle(magicbits);
        float r = (q + magic) - magic;
        uint onebits = !(r - q <= sign) ? 0x3f800000u : 0u;
        float one = BitConverter.UInt32BitsToSingle(onebits);
        float fl = r - one;
        return a - fl * b;
    }

    // Number coercion shared by the arith fallbacks: a number, or a string that converts (00697ce0).
    static bool hks_tonum(HksObject o, out float result)
    {
        if ((o.t & 0xf) == HKS_TNUMBER)
        {
            result = o.n;
            return true;
        }
        if ((o.t & 0xf) == HKS_TSTRING)
            return hks_str2number(hks_strbytes(o.v), out result);
        result = 0;
        return false;
    }

    static HksObject hks_arith_generic(uint L, uint at, uint av, uint bt, uint bv, uint pc, int @event,
                                       ReadOnlySpan<byte> opname)
    {
        var a = new HksObject(at, av);
        var b = new HksObject(bt, bv);
        if (hks_tonum(a, out float fa) && hks_tonum(b, out float fb))
        {
            float r = @event switch
            {
                // addss / mulss with retail's operand order (b's value first): only a NaN result depends on it, and
                // RyuJIT may commute a plain + / *, so the interpreter's helpers resolve it (a NaN b wins).
                HKS_TM_ADD => vm_addss(fb, fa),
                HKS_TM_SUB => fa - fb,
                HKS_TM_MUL => vm_mulss(fb, fa),
                HKS_TM_DIV => fa / fb,
                HKS_TM_MOD => hks_fmod_retail(fa, fb),
                _ => MathF.Pow(fa, fb),   // __libm_sse2_powf (open item: last-ulp agreement with the CRT's powf)
            };
            return HksObject.Number(r);
        }
        if (M.U32(L + HL.lua_State.stack_last) < L_top(L) + 3 * 8)
            hksD_growstack(L, 3);
        callBinaryHandler(L, a, b, @event, opname, pc);
        HksObject res = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return res;
    }

    // t6mp 005a5b60
    public static HksObject hks_arith_add(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_ADD, "+"u8);

    // t6mp 005380f0
    public static HksObject hks_arith_sub(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_SUB, "-"u8);

    // t6mp 005df1d0
    public static HksObject hks_arith_mul(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_MUL, "*"u8);

    // t6mp 004d8ec0
    public static HksObject hks_arith_div(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_DIV, "/"u8);

    // t6mp 00480fe0
    public static HksObject hks_arith_mod(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_MOD, "%"u8);

    // t6mp 0063d340
    public static HksObject hks_arith_pow(uint L, uint at, uint av, uint bt, uint bv, uint pc) =>
        hks_arith_generic(L, at, av, bt, bv, pc, HKS_TM_POW, "^"u8);

    // t6mp 005212d0: unary minus fallback (both operands are the same object).
    public static HksObject hks_arith_unm(uint L, uint at, uint av, uint bt, uint bv, uint pc)
    {
        var a = new HksObject(at, av);
        var b = new HksObject(bt, bv);
        if (hks_tonum(a, out float fa) && hks_tonum(b, out _))
            return new HksObject(HKS_TNUMBER, BitConverter.SingleToUInt32Bits(fa) ^ 0x80000000u);
        if (M.U32(L + HL.lua_State.stack_last) < L_top(L) + 3 * 8)
            hksD_growstack(L, 3);
        HksObject tm = hks_gettm(L, a, HKS_TM_UNM);
        if ((tm.t & 0xf) == 0)
        {
            tm = hks_gettm(L, b, HKS_TM_UNM);
            if ((tm.t & 0xf) == 0)
                hks_luaL_error(L, "operator %s is not supported for %s %s"u8, HksPrintfArg.Str("-"u8),
                               HksPrintfArg.Str("-"u8), hks_typenameArg(at));
        }
        uint top = L_top(L);
        setobj(top, tm);
        setobj(top + 8, a);
        setobj(top + 16, b);
        L_settop(L, top + 24);
        vm_call_internal(L, 2, 1, pc);
        HksObject r = getobj(L_top(L) - 8);
        L_settop(L, L_top(L) - 8);
        return r;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00695e10: luaL_tolstring-like conversion of stack index idx, pushed. RECOVERY FIX (reference): 00695e10
    // inlines the RANGE-CHECKED index lookup: a stack index at or past top (00695e2d JNC), below base, or 0 sets
    // EDI = -1 (00695e6f) and takes the "none" case.
    // ---------------------------------------------------------------------------
    public static void hks_tostring_index(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        uint tag;
        if (o == 0)
        {
            tag = 0xffffffff;
        }
        else
        {
            tag = M.U32(o) & 0xf;
            if (tag == HKS_TIFUNCTION || tag == HKS_TCFUNCTION)
                tag = 6;
        }
        switch (tag)
        {
            case HKS_TNIL:
                hks_pushlstring(L, "nil"u8);
                return;
            case HKS_TBOOLEAN:
                hks_pushstring(L, hks_toboolean(L, idx) != 0 ? "true"u8 : "false"u8);
                return;
            case HKS_TNUMBER:
                hks_pushvalue(L, idx);
                if (L_top(L) - 8 >= M.U32(L + HL.lua_State.@base))
                    hks_tolstring(L, L_top(L) - 8, out _);
                return;
            case HKS_TSTRING:
                hks_pushvalue(L, idx);
                return;
            case HKS_TUI64:
                hks_pushfstring(L, "0x%8.8x%8.8x"u8, 0, 0);
                return;
            case 0xffffffff:
                hks_pushlstring(L, "none"u8);
                return;
            default:
                hks_pushfstring(L, "%s: %p"u8, hks_typenameArg(tag), hks_topointer(L, idx));
                return;
        }
    }
}
