namespace T6.Content.Hks;

// ============================================================================
// The HavokScript string library (t6mp luaL_Reg table 00c8ca30, luaopen_string 006ddad0): the C# transcription of
// the BlackOps2 reconstruction's hks_pc/hks_lib_string.cpp (t6mp address in every banner), plus the luaL_Buffer
// primitives (0095e8a0 / 006ea300 / 0064df60) the table library shares.
//
// HavokScript does NOT use Lua 5.1's recursive matcher: hks::parse_pattern (00558f00) compiles a pattern into a list
// of 0x18-byte rg_state nodes {type, arg, data, next, alt, ncap} and hks::rg_find (0044d7e0) runs it with an explicit
// {position, node} backtrack stack. The nodes live where retail puts them: the caller's 0x518-byte C-stack buffer
// (emulated C stack) or a userdata; the class sets they point at are t6mp's .rdata bytes at 00c8c760, and
// string.format's conversion-spec pattern is the literal at 00c0107c, both mapped at their retail addresses. Every
// read of a subject or pattern goes through VM memory, so reads past a Lua string's end see the bytes retail sees.
//
// Retail quirks kept (from t6mp, not stock Lua): a leading '^' anchors even with string.find's `plain`; an anchored
// pattern never matches when init > 1; `plain` is luaL_checkinteger'd unless it is a boolean; a negative init is not
// clamped; gsub keeps the match for a non-string/number replacement value and a trailing '%' in a replacement string
// is "invalid Capture index"; captures are not undone on backtracking; %b compares the opener sign-extended against
// the subject zero-extended. Unchecked retail bounds (10 open '(' in parse_pattern, 99 backtrack entries in rg_find)
// throw here where retail would corrupt its frame.
// ============================================================================

internal static partial class Hks
{
    // ---- rg_state (t6mp 00558f00 / 0044d7e0 / 00959e90) ----------------------------------------------------------
    const uint HKS_RG_ANY = 0x100, HKS_RG_SET = 0x115, HKS_RG_BALANCE = 0x116, HKS_RG_END = 0x117, HKS_RG_HEAD = 0x118,
        HKS_RG_STAR = 0x119, HKS_RG_PLUS = 0x11a, HKS_RG_MINUS = 0x11b, HKS_RG_OPT = 0x11c, HKS_RG_BACKREF = 0x11d,
        HKS_RG_OPEN = 0x11e, HKS_RG_CLOSE = 0x11f;
    const uint RG_TYPE = 0, RG_ARG = 4, RG_DATA = 8, RG_NEXT = 0xc, RG_ALT = 0x10, RG_NCAP = 0x14, RG_SIZE = 0x18;

    // t6mp 00c8cf40: the class letters; 00c8cf18: their codes (0x101..0x114) (read from the retail image).
    static readonly byte[] hks_rg_classChars = "aAcCdDlLpPsSuUwWxXzZ"u8.ToArray();
    static readonly ushort[] hks_rg_classCodes =
    [
        0x101, 0x10b, 0x102, 0x10c, 0x103, 0x10d, 0x104, 0x10e, 0x105, 0x10f,
        0x106, 0x110, 0x107, 0x111, 0x108, 0x112, 0x109, 0x113, 0x10a, 0x114,
    ];

    // t6mp 00c8c760..00c8c9df: the twenty 256-bit class sets in code order (0x101 %a .. 0x10a %z, 0x10b %A .. 0x114 %Z),
    // the retail CRT classification including the Latin-1 range (bytes read from the t6mp image).
    public const uint T6_hks_rg_classSets = 0x00c8c760;
    static readonly byte[] hks_rg_classBits = Convert.FromHexString(
        "0000000000000000feffff07feffff07085400d400042004ffff7fffffff7fff" +
        "ffffffff00000000000000000000008002a00120002000000000000000000000" +
        "000000000000ff0300000000000000000000000000000c020000000000000000" +
        "000000000000000000000000feffff07080000540004200400000080ffff7fff" +
        "00000000feff00fc010000f801000078f40afe08feffffff0000800000008000" +
        "003e000001000000000000000000000000000000010000000000000000000000" +
        "0000000000000000feffff07000000000054008000000000ffff7f7f00000000" +
        "000000000000ff03feffff07feffff07085400d400042c06ffff7fffffff7fff" +
        "000000000000ff037e0000007e00000000000000000000000000000000000000" +
        "0100000000000000000000000000000000000000000000000000000000000000" +
        "ffffffffffffffff010000f8010000f8f7abff2bfffbdffb0000800000008000" +
        "00000000ffffffffffffffffffffff7ffd5ffedfffdfffffffffffffffffffff" +
        "ffffffffffff00fcfffffffffffffffffffffffffffff3fdffffffffffffffff" +
        "ffffffffffffffffffffffff010000f8f7ffffabfffbdffbffffff7f00008000" +
        "ffffffff0100ff03feffff07feffff870bf501f701000000ffff7fffffff7fff" +
        "ffc1fffffefffffffffffffffffffffffffffffffeffffffffffffffffffffff" +
        "ffffffffffffffff010000f8ffffffffffabff7fffffffff00008080ffffffff" +
        "ffffffffffff00fc010000f8010000f8f7abff2bfffbd3f90000800000008000" +
        "ffffffffffff00fc81ffffff81ffffffffffffffffffffffffffffffffffffff" +
        "feffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff");

    // t6mp 01050744 -> 00c0107c: the conversion-spec pattern string.format's upvalue is compiled from.
    public const uint T6_hks_formatSpecPattern = 0x00c0107c;
    static readonly byte[] hks_formatSpecPattern = "[+%-#0 ]*[%d]*[.]?[%d]*[cdEefgGiouxXsc]\0"u8.ToArray();

    // Maps the .rdata pieces the pattern engine points into (once per address space).
    static void hks_mapStringLibRdata()
    {
        var m = M;
        if (!m.IsMapped(T6_hks_rg_classSets, 4))
        {
            m.Map(T6_hks_rg_classSets, (uint)hks_rg_classBits.Length, "t6mp .rdata 00c8c760 (HKS pattern class sets)");
            m.Write(T6_hks_rg_classSets, hks_rg_classBits);
        }
        if (!m.IsMapped(T6_hks_formatSpecPattern, 4))
        {
            m.Map(T6_hks_formatSpecPattern, (uint)hks_formatSpecPattern.Length, "t6mp .rdata 00c0107c (string.format spec pattern)");
            m.Write(T6_hks_formatSpecPattern, hks_formatSpecPattern);
        }
    }

    static uint hks_rg_classSet(int code) => T6_hks_rg_classSets + (uint)(code - 0x101) * 0x20;

    // =============================================================================================================
    // luaL_Buffer {char *p; int lvl; lua_State *L; char buffer[0x200];} (0x20c bytes on the caller's C stack)
    // =============================================================================================================

    const uint LUAL_BUFFERSIZE = 0x200;

    static uint B_p(uint B) => M.U32(B + HL.hks_luaL_Buffer.p);
    static int B_lvl(uint B) => M.I32(B + HL.hks_luaL_Buffer.lvl);
    static uint B_L(uint B) => M.U32(B + HL.hks_luaL_Buffer.L);
    static uint B_buffer(uint B) => B + HL.hks_luaL_Buffer.buffer;
    static uint B_end(uint B) => B + HL.hks_luaL_Buffer.buffer + LUAL_BUFFERSIZE;

    /// <summary>Reserves a luaL_Buffer on the emulated C stack (released with the caller's <see cref="CStackRelease"/>).</summary>
    static uint hks_allocBuffer() => CStackAlloc((uint)HL.hks_luaL_Buffer.Size);

    // The luaL_buffinit sequence every retail caller inlines.
    public static void hks_buffinit(uint L, uint B)
    {
        var m = M;
        m.W32(B + HL.hks_luaL_Buffer.p, B_buffer(B));
        m.W32(B + HL.hks_luaL_Buffer.lvl, 0);
        m.W32(B + HL.hks_luaL_Buffer.L, L);
    }

    // t6mp 004ec0d0: lua_objlen by index (desc), 0 for an empty slot.
    static uint hks_objlen_idx_desc(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        return o == 0 ? 0 : hks_objlen(L, getobj(o));
    }

    // ---------------------------------------------------------------------------
    // t6mp 0095e8a0: hki_bufferToStack (B in EDI). Lua 5.1's adjuststack + emptybuffer in retail order: when lvl > 1
    // concatenate the top `toget` pieces (LIMIT 10), then push the buffer contents (always), lvl++, p = buffer.
    // ---------------------------------------------------------------------------
    public static void hki_bufferToStack(uint B)
    {
        var m = M;
        if (B_lvl(B) > 1)
        {
            uint L = B_L(B);
            int toget = 1;
            uint toplen = L_top(L) - 8 < m.U32(L + HL.lua_State.@base) ? 0 : hks_objlen(L, getobj(L_top(L) - 8));
            int idx = -2;
            do
            {
                uint l = hks_objlen_idx_desc(L, idx);
                if (B_lvl(B) - toget + 1 < 10 && toplen <= l)
                    break;
                toplen += l;
                toget++;
                idx--;
            } while (toget < B_lvl(B));
            hks_concat(L, toget);
            m.W32(B + HL.hks_luaL_Buffer.lvl, B_lvl(B) + (1 - toget));
        }
        hks_pushlstring(B_L(B), m.Bytes(B_buffer(B), (int)(B_p(B) - B_buffer(B))));
        m.W32(B + HL.hks_luaL_Buffer.lvl, B_lvl(B) + 1);
        m.W32(B + HL.hks_luaL_Buffer.p, B_buffer(B));
    }

    // ---------------------------------------------------------------------------
    // t6mp 006ea300: hksi_luaL_addlstring: min(l, space) chunks, the bufferToStack sequence when the buffer is full.
    // `s` is the source address in VM memory.
    // ---------------------------------------------------------------------------
    public static void hksi_luaL_addlstring(uint B, uint s, uint l)
    {
        var m = M;
        while (l != 0)
        {
            uint n = B_end(B) - B_p(B);
            if (l < n)
                n = l;
            if (n == 0)
            {
                hki_bufferToStack(B);
                continue;
            }
            m.Copy(B_p(B), s, (int)n);
            m.W32(B + HL.hks_luaL_Buffer.p, B_p(B) + n);
            s += n;
            l -= n;
        }
    }

    /// <summary><see cref="hksi_luaL_addlstring(uint, uint, uint)"/> of bytes retail holds in a C local or literal.</summary>
    public static void hksi_luaL_addlstring(uint B, ReadOnlySpan<byte> s)
    {
        var m = M;
        while (s.Length != 0)
        {
            int n = (int)(B_end(B) - B_p(B));
            if (s.Length < n)
                n = s.Length;
            if (n == 0)
            {
                hki_bufferToStack(B);
                continue;
            }
            m.Write(B_p(B), s[..n]);
            m.W32(B + HL.hks_luaL_Buffer.p, B_p(B) + (uint)n);
            s = s[n..];
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 0064df60: hksi_luaL_addvalue: tolstring of the top value, copy what fits; otherwise insert the value under
    // the buffer pieces, bufferToStack, addlstring the rest, and remove it again (REP MOVSD down one slot).
    // Retail writes the length into its own `B` argument slot, so an empty stack would copy from NULL; every caller
    // pushes the value first.
    // ---------------------------------------------------------------------------
    public static void hksi_luaL_addvalue(uint B)
    {
        var m = M;
        uint L = B_L(B);
        uint vl = B;
        uint s;
        if (L_top(L) - 8 < m.U32(L + HL.lua_State.@base))
            s = 0;
        else
            s = hks_tolstring(L, L_top(L) - 8, out vl);
        uint n = B_end(B) - B_p(B);
        if (n > vl)
            n = vl;
        if (n != 0)
        {
            m.Copy(B_p(B), s, (int)n);
            m.W32(B + HL.hks_luaL_Buffer.p, B_p(B) + n);
            s += n;
            vl -= n;
        }
        if (vl == 0)
        {
            L_settop(B_L(B), L_top(B_L(B)) - 8);
            return;
        }
        L = B_L(B);
        int idx = (int)((L_top(L) - m.U32(L + HL.lua_State.@base)) >> 3) - B_lvl(B) - 1;
        hks_insert(L, idx);
        hki_bufferToStack(B);
        hksi_luaL_addlstring(B, s, vl);
        L = B_L(B);
        uint top = L_top(L);
        if (idx > 0)
            idx = idx - (int)((top - m.U32(L + HL.lua_State.@base)) >> 3) - 1;
        if (idx < 0)
        {
            uint d = unchecked(top + (uint)(idx * 8));
            for (int k = 0; k < -idx; ++k)
                setobj(d + (uint)k * 8, getobj(d + (uint)k * 8 + 8));
        }
        L_settop(L, top - 8);
    }

    // The luaL_addchar sequence every retail caller inlines.
    public static void hks_addchar(uint B, byte c)
    {
        var m = M;
        if (B_end(B) - B_p(B) < 1)
            hki_bufferToStack(B);
        uint p = B_p(B);
        m.W8(p, c);
        m.W32(B + HL.hks_luaL_Buffer.p, p + 1);
    }

    // The luaL_pushresult sequence every retail caller inlines: bufferToStack, then lua_concat(L, lvl) (0054ae40).
    public static void hks_pushresult(uint B)
    {
        hki_bufferToStack(B);
        hks_concat(B_L(B), B_lvl(B));
    }

    // =============================================================================================================
    // Userdata scratch for patterns and captures
    // =============================================================================================================

    // t6mp 0059e2a0: the newuserdata core: 0x10 header + payload, category 0x1b, metatable 0, env = current env,
    // linked at g->udataList; the header word written with the allocator's value.
    static uint hks_newudata_desc(uint L, uint size)
    {
        var m = M;
        uint g = L_G(L);
        uint total = size + 0x10;
        uint u = hksM_alloc(L, total, 0x1b);
        m.W32(u + HL.HksUserData.gch, ((total << 8) | 0x1b) * 4 | m.U32(g + HL.global_State.currentwhite));
        m.W32(u + HL.HksUserData.metatable, 0u);
        m.W32(u + HL.HksUserData.env, hks_curenv(L));
        m.W32(u + HL.HksUserData.next, m.U32(g + HL.global_State.udataList));
        m.W32(g + HL.global_State.udataList, u);
        return u;
    }

    // t6mp 00471000 (desc; inlined in 00558f00 and 009664d0): newuserdata, push it, clear the white bit while the
    // collector sweeps (state 3 with gc+0xd8 set, or state 4); returns the payload address.
    static uint hks_pushudata_desc(uint L, uint size)
    {
        var m = M;
        uint u = hks_newudata_desc(L, size);
        L_push(L, HksObject.Of(HKS_TUSERDATA, u));
        uint gc = L_G(L) + HL.global_State.gc;
        int state = m.I32(gc + HL.HksGarbageCollector.state);
        if ((state == 3 && m.U32(gc + HL.HksGarbageCollector.udataPrev) != 0) || state == 4)
            m.W32(u + HL.HksUserData.gch, m.U32(u + HL.HksUserData.gch) & 0xfffffffeu);
        return u + 0x10;
    }

    // lua_touserdata as retail inlines it on an upvalue (00961830, 00962770).
    static uint hks_touserdata_obj(HksObject o)
    {
        if ((o.t & 0xf) == HKS_TUSERDATA)
            return o.v + 0x10;
        if ((o.t & 0xf) == HKS_TLIGHTUSERDATA)
            return o.v;
        return 0;
    }

    // t6mp 00660940: lua_tointeger (desc): tonumber (00438890) then _ftol2 (00a74ee0), a truncation; 0 when empty.
    static int hks_tointeger_idx_desc(uint L, int idx)
    {
        uint o = hks_index2adr_checked(L, idx);
        if (o == 0)
            return 0;
        return hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o)));
    }

    // t6mp 006790e0: lua_tolstring by index (desc), 0 for an empty slot.
    static uint hks_tolstring_idx_desc(uint L, int idx, out uint len)
    {
        uint o = hks_index2adr_checked(L, idx);
        len = 0;
        if (o == 0)
            return 0;
        return hks_tolstring(L, o, out len);
    }

    // t6mp 00702ca0: gettable with an object key (desc): raw lookup by key type on a table, then 00574e30 when that is
    // nil; 00478b80 for non-tables.
    static HksObject hks_gettable_objkey_desc(uint L, uint t, uint tv, HksObject key)
    {
        if ((t & 0xf) == HKS_TTABLE)
        {
            HksObject r;
            if ((key.t & 0xf) == HKS_TSTRING)
            {
                r = hksH_getstr(tv, key.t, key.v);
            }
            else if ((key.t & 0xf) == HKS_TNUMBER)
            {
                r = hksH_getnum(tv, key.n);
            }
            else
            {
                uint n = hksH_get_node(tv, key);
                r = n == 0 ? HksObject.Nil : getobj(n + HL.HksNode.val);
            }
            if ((r.t & 0xf) == 0)
                return hks_gettable_obj_table(L, t, tv, key, 0, 0x20);
            return r;
        }
        return hks_gettable_obj_event(L, t, tv, key, 0, 0x20);
    }

    // ---------------------------------------------------------------------------
    // t6mp 006e7480: hkss_stringPrint: _vsnprintf_s(buf, size, _TRUNCATE, ...) (00a7db56); `size` when truncated.
    // `buf` is VM memory (the luaL_Buffer's own buffer) or a C local.
    // ---------------------------------------------------------------------------
    static int hkss_stringPrint(Span<byte> buf, ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        int n = HksCrt._vsnprintf_s(buf, fmt, args);
        if (n < 0)
            n = buf.Length;
        return n;
    }

    // =============================================================================================================
    // Pattern compiler
    // =============================================================================================================

    // t6mp 00959e40 (desc; ECX = program head, EDI = n): 1 when capture n was both opened and closed earlier.
    static int hks_rg_captureClosed_desc(uint s, uint n)
    {
        var m = M;
        int opened = 0;
        if (s == 0)
            return 0;
        for (; ; )
        {
            if (m.U32(s + RG_TYPE) == HKS_RG_OPEN && m.U32(s + RG_ARG) == n)
                opened = 1;
            if (m.U32(s + RG_TYPE) == HKS_RG_CLOSE && m.U32(s + RG_ARG) == n)
                return opened & 1;
            s = m.U32(s + RG_NEXT);
            if (s == 0)
                return 0;
        }
    }

    static void rg_clear(uint node, uint type)
    {
        var m = M;
        m.W32(node + RG_TYPE, type);
        m.W32(node + RG_ARG, 0u);
        m.W32(node + RG_DATA, 0u);
        m.W32(node + RG_NEXT, 0u);
        m.W32(node + RG_ALT, 0u);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00959e90: hks::create_repeat (ECX = head, EAX = the repeated item, stack = &cursor, type): predecessor
    // search, alt redirect, 0x18-byte node from the cursor.
    // ---------------------------------------------------------------------------
    static uint hks_rg_create_repeat(uint head, uint item, ref uint cur, uint type)
    {
        var m = M;
        uint pred = head;
        uint f = head;
        while (m.U32(pred + RG_NEXT) != item)
            pred = m.U32(pred + RG_NEXT);
        do
        {
            if (m.U32(f + RG_ALT) == item)
                break;
            f = m.U32(f + RG_NEXT);
        } while (f != 0);
        uint q = cur;
        cur += RG_SIZE;
        m.W32(q + RG_ARG, 0u);
        m.W32(q + RG_DATA, 0u);
        m.W32(q + RG_NEXT, 0u);
        m.W32(q + RG_ALT, 0u);
        m.W32(q + RG_TYPE, type);
        m.W32(pred + RG_NEXT, q);
        if (f != 0)
            m.W32(f + RG_ALT, q);
        return q;
    }

    // Sets bits lo..hi of a set with the rotating mask of 00558f00 (signed loop bound, unsigned word index).
    static void hks_rg_setRange(uint bits, int lo, int hi)
    {
        var m = M;
        uint mask = 1u << (lo & 0x1f);
        for (; lo <= hi; ++lo)
        {
            uint w = bits + ((uint)lo >> 5) * 4;
            m.W32(w, m.U32(w) | mask);
            mask = (mask << 1) | (mask >> 31);
        }
    }

    static void hks_rg_setBit(uint bits, int c)
    {
        var m = M;
        uint w = bits + ((uint)c >> 5) * 4;
        m.W32(w, m.U32(w) | 1u << (c & 0x1f));
    }

    // Links a new node after the previous one and into a pending '?' alternative (`link` / `pendingAlt` are the
    // addresses of the fields to write, 0 for none).
    static void hks_rg_link(uint link, uint pendingAlt, uint node)
    {
        if (link != 0)
            M.W32(link, node);
        if (pendingAlt != 0)
            M.W32(pendingAlt, node);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00558f00: hks::parse_pattern(L, p, len, plain, buf). Returns the program head, or 0 for a malformed
    // pattern. `buf` (0x518 bytes) holds the program when it fits (len*0x18 + 0x98); otherwise a userdata is pushed on
    // the stack and holds it. `p` is the pattern's address in VM memory.
    // ---------------------------------------------------------------------------
    static uint hks_parse_pattern(uint L, uint p, uint len, int plain, uint buf)
    {
        var m = M;
        uint end = p + len;
        uint need = len * 0x18 + 0x98;
        uint pendingAlt = 0;
        uint ncap = 0;
        int depth = 0;
        var open = new uint[10];
        if (buf == 0 || need > 0x518)
            buf = hks_pushudata_desc(L, need);
        uint head = buf;
        uint cur = buf + RG_SIZE;
        rg_clear(head, HKS_RG_HEAD);
        uint link = head + RG_NEXT;
        if (p != 0 && m.U8(p) == '^')
        {
            m.W32(head + RG_ARG, 1u);
            ++p;
        }
        uint last = head;
        bool quant = false;
        if (p != end)
        {
            do
            {
                byte c = plain != 0 ? (byte)'x' : m.U8(p);
                uint node;
                switch (c)
                {
                    case (byte)'$':
                        if (p + 1 != end)
                            goto literal;
                        m.W32(head + RG_ARG, m.U32(head + RG_ARG) | 2);
                        p = p + 1;
                        quant = false;
                        continue;
                    case (byte)'%':
                    {
                        ++p;
                        if (p == end)
                            return 0;
                        if (HksCrt.isdigit((sbyte)m.U8(p)))
                        {
                            uint n = (uint)((sbyte)m.U8(p) - '0');
                            if (hks_rg_captureClosed_desc(head, n) == 0)
                                return 0;
                            node = cur;
                            cur += RG_SIZE;
                            rg_clear(node, HKS_RG_BACKREF);
                            m.W32(node + RG_ARG, n);
                            goto linkItem;
                        }
                        int i;
                        for (i = 0; i < 20; ++i)
                        {
                            if (m.U8(p) == hks_rg_classChars[i])
                                break;
                        }
                        int code = i < 20 ? hks_rg_classCodes[i] : (sbyte)m.U8(p);
                        if (code > 0x100)
                        {
                            node = cur;
                            cur += RG_SIZE;
                            rg_clear(node, HKS_RG_SET);
                            m.W32(node + RG_DATA, hks_rg_classSet(code));
                            goto linkItem;
                        }
                        if (code != 'b')
                            goto literal;           // an escaped character: literal *p
                        ++p;
                        if (p == end)
                            return 0;
                        node = cur;
                        m.W32(node + RG_ARG, 0u);
                        m.W32(node + RG_NEXT, 0u);
                        m.W32(node + RG_ALT, 0u);
                        m.W32(node + RG_DATA, cur + RG_SIZE);
                        m.W32(node + RG_TYPE, HKS_RG_BALANCE);
                        cur += 0x20;
                        m.W32(m.U32(node + RG_DATA), (int)(sbyte)m.U8(p));
                        m.W32(m.U32(node + RG_DATA) + 4, (int)(sbyte)m.U8(p + 1));
                        ++p;
                        goto linkItem;
                    }
                    case (byte)'(':
                        ncap++;
                        node = cur;
                        cur += RG_SIZE;
                        rg_clear(node, HKS_RG_OPEN);
                        m.W32(node + RG_ARG, ncap);
                        last = node;
                        hks_rg_link(link, pendingAlt, node);
                        link = node + RG_NEXT;
                        pendingAlt = 0;
                        if (m.U8(p + 1) == ')')
                        {
                            p += 2;                 // position capture: no close node
                        }
                        else
                        {
                            if (depth >= open.Length)
                                throw new HksTrapException(0x00558f00, "parse_pattern: more than 10 open captures (unchecked in retail)");
                            open[depth] = node;
                            depth++;
                            p += 1;
                        }
                        quant = false;
                        continue;
                    case (byte)')':
                        if (depth == 0)
                            return 0;
                        depth--;
                        node = cur;
                        cur += RG_SIZE;
                        rg_clear(node, HKS_RG_CLOSE);
                        m.W32(node + RG_ARG, m.U32(open[depth] + RG_ARG));
                        last = node;
                        hks_rg_link(link, pendingAlt, node);
                        ++p;
                        link = node + RG_NEXT;
                        quant = false;
                        pendingAlt = 0;
                        continue;
                    case (byte)'*':
                    case (byte)'-':
                    {
                        if (!quant)
                            goto literal;
                        uint q = hks_rg_create_repeat(head, last, ref cur, c != '*' ? HKS_RG_MINUS : HKS_RG_STAR);
                        m.W32(q + RG_ALT, last);
                        m.W32(last + RG_NEXT, q);
                        link = q + RG_NEXT;
                        last = q;
                        ++p;
                        pendingAlt = 0;
                        quant = false;
                        continue;
                    }
                    case (byte)'+':
                        if (!quant)
                            goto literal;
                        node = cur;
                        cur += RG_SIZE;
                        rg_clear(node, HKS_RG_PLUS);
                        m.W32(node + RG_ALT, last);
                        hks_rg_link(link, pendingAlt, node);
                        last = node;
                        ++p;
                        link = node + RG_NEXT;
                        quant = false;
                        pendingAlt = 0;
                        continue;
                    case (byte)'?':
                    {
                        if (!quant)
                            goto literal;
                        uint q = hks_rg_create_repeat(head, last, ref cur, HKS_RG_OPT);
                        m.W32(q + RG_NEXT, last);
                        link = last + RG_NEXT;
                        pendingAlt = q + RG_ALT;
                        last = q;
                        ++p;
                        quant = false;
                        continue;
                    }
                    case (byte)'.':
                        node = cur;
                        m.W32(node + RG_TYPE, HKS_RG_ANY);
                        goto itemTail;
                    case (byte)'[':
                    {
                        int range = 0;
                        int prev = -1;
                        node = cur;
                        rg_clear(node, HKS_RG_SET);
                        hks_rg_link(link, pendingAlt, node);
                        link = node + RG_NEXT;
                        uint bits = cur + RG_SIZE;
                        m.W32(node + RG_DATA, bits);
                        m.Fill(bits, 0, 0x20);
                        cur += 0x38;
                        ++p;
                        pendingAlt = 0;
                        last = node;
                        if (m.U8(p) == '^')
                        {
                            m.W32(node + RG_ARG, 1u);
                            ++p;
                        }
                        do
                        {
                            byte ch = m.U8(p);
                            if (ch == '%')
                            {
                                ++p;
                                if (p == end)
                                    return 0;
                                int i;
                                for (i = 0; i < 20; ++i)
                                {
                                    if (m.U8(p) == hks_rg_classChars[i])
                                        break;
                                }
                                int code = i < 20 ? hks_rg_classCodes[i] : (sbyte)m.U8(p);
                                p += 1;
                                if (code < 0x100)
                                {
                                    if (range == 1)
                                    {
                                        hks_rg_setRange(bits, prev, code);
                                        range = 0;
                                        prev = -1;
                                    }
                                    else if (m.U8(p) == '-')
                                    {
                                        prev = code;
                                    }
                                    else
                                    {
                                        hks_rg_setBit(bits, code);
                                    }
                                }
                                else
                                {
                                    if (range == 1)
                                        return 0;
                                    if (code == 0x100)
                                    {
                                        m.Fill(bits, 0xff, 0x20);
                                    }
                                    else
                                    {
                                        uint cs = hks_rg_classSet(code);
                                        for (uint k = 0; k < 8; ++k)
                                            m.W32(bits + k * 4, m.U32(bits + k * 4) | m.U32(cs + k * 4));
                                    }
                                }
                            }
                            else if (ch == '-' && prev != -1)
                            {
                                range = 1;
                                ++p;
                            }
                            else if (range == 1)
                            {
                                hks_rg_setRange(bits, prev, (sbyte)ch);
                                prev = -1;
                                range = 0;
                                ++p;
                            }
                            else if (m.U8(p + 1) == '-')
                            {
                                prev = (sbyte)ch;
                                ++p;
                            }
                            else
                            {
                                hks_rg_setBit(bits, (sbyte)ch);
                                ++p;
                            }
                        } while (p != end && m.U8(p) != ']');
                        if (range == 1)
                        {
                            hks_rg_setBit(bits, prev);
                            m.W32(bits + 4, m.U32(bits + 4) | 0x2000);   // '-' (0x2d) itself
                        }
                        if (p == end)
                            return 0;
                        if (m.U32(node + RG_ARG) != 0)
                        {
                            for (uint k = 0; k < 8; ++k)                   // 00959e00: invert the 8 words
                                m.W32(bits + k * 4, ~m.U32(bits + k * 4));
                        }
                        ++p;
                        quant = true;
                        continue;
                    }
                    default:
                        goto literal;
                }
            literal:
                node = cur;
                m.W32(node + RG_TYPE, m.U8(p));
            itemTail:
                m.W32(node + RG_ALT, 0u);
                m.W32(node + RG_NEXT, 0u);
                m.W32(node + RG_DATA, 0u);
                m.W32(node + RG_ARG, 0u);
                cur += RG_SIZE;
            linkItem:
                last = node;
                hks_rg_link(link, pendingAlt, node);
                link = node + RG_NEXT;
                ++p;
                quant = true;
                pendingAlt = 0;
            } while (p != end);
            if (depth != 0)
                return 0;
        }
        uint e = cur;
        rg_clear(e, HKS_RG_END);
        hks_rg_link(link, pendingAlt, e);
        m.W32(head + RG_NCAP, ncap);
        _ = last;
        return head;
    }

    // =============================================================================================================
    // Matcher
    // =============================================================================================================

    // ---------------------------------------------------------------------------
    // t6mp 0044d7e0: hks::rg_find(prog, s, init, len, &start, &end, caps) with hks::match inlined. Tries each start
    // from `init`; on success writes the start and the (exclusive) end and returns 1. `caps` (VM memory, or 0) holds
    // {start, end} pairs, end == -1 for a position capture. `s` is the subject's address in VM memory.
    // ---------------------------------------------------------------------------
    static int hks_rg_find(uint prog, uint s, uint init, uint len, ref uint mstart, ref uint mend, uint caps)
    {
        var m = M;
        // frame[0] = '^' flag, frame[1] = '$' flag, then {pos, node} backtrack entries from frame[2]; the '-' re-entry
        // writes frame[2*depth] ([ESP+0x18], 202 dwords).
        var frame = new uint[202];
        int backtracked;
        int depth;
        uint pos;
        uint n;
        uint type;
        uint fail;
        int bt;
        frame[0] = m.U32(prog + RG_ARG) & 1;
        if (init > len)
            return 0;
        for (; ; )
        {
            depth = 0;
            if (init > 0 && frame[0] != 0)
                return 0;
            n = m.U32(prog + RG_NEXT);
            frame[1] = m.U32(prog + RG_ARG) & 2;
            backtracked = 0;
            pos = init;
        nextNode:
            type = m.U32(n + RG_TYPE);
        dispatch:
            if (type - 0x100 > 0x1f)
            {
                fail = m.U8(s + pos) != type ? 1u : 0u;
                goto test;
            }
            switch (type)
            {
                case HKS_RG_ANY:
                    goto advance;
                case HKS_RG_SET:
                {
                    uint c = m.U8(s + pos);
                    fail = ~(m.U32(m.U32(n + RG_DATA) + (c >> 5) * 4) >> (int)(c & 0x1f)) & 1;
                    goto test;
                }
                case HKS_RG_BALANCE:
                {
                    uint data = m.U32(n + RG_DATA);
                    sbyte open = (sbyte)m.I32(data);
                    sbyte close = (sbyte)m.U8(data + 4);
                    fail = 1;
                    if (m.U8(s + pos) != open)
                        goto backtrack;
                    for (; ; )
                    {
                        ++pos;
                        if (pos >= len)
                            break;
                        sbyte ch = (sbyte)m.U8(s + pos);
                        if (ch == close)
                        {
                            if (fail == 1)
                            {
                                fail = 0;
                                break;
                            }
                            fail--;
                        }
                        else if (ch == open)
                        {
                            fail++;
                        }
                    }
                    goto test;
                }
                case HKS_RG_END:
                    if (frame[1] != 0 && type == HKS_RG_END && pos != len)
                        goto backtrack;
                    while (depth != 0)
                    {
                        m.W32(frame[2 * depth + 1] + RG_ARG, 0u);
                        depth--;
                    }
                    if (pos != 0xffffffffu)
                    {
                        mstart = init;
                        mend = pos;
                        return 1;
                    }
                    goto nextInit;
                case HKS_RG_STAR:
                case HKS_RG_PLUS:
                    if (m.U32(n + RG_ARG) != 0)
                    {
                        m.W32(n + RG_ARG, m.U32(n + RG_ARG) + 1);
                        n = m.U32(n + RG_ALT);
                        goto nextNode;
                    }
                    frame[3 + 2 * depth] = n;
                    m.W32(n + RG_ARG, 1u);
                    n = m.U32(n + RG_ALT);
                    frame[2 + 2 * depth] = pos;
                    depth++;
                    goto nextNode;
                case HKS_RG_MINUS:
                    if (m.U32(n + RG_ARG) != 0)
                    {
                        n = m.U32(n + RG_NEXT);
                        frame[2 * depth] = pos;
                        backtracked = 0;
                        goto nextNode;
                    }
                    m.W32(n + RG_ARG, 1u);
                    goto case HKS_RG_OPT;   // push like '?'
                case HKS_RG_OPT:
                    frame[3 + 2 * depth] = n;
                    n = m.U32(n + RG_NEXT);
                    frame[2 + 2 * depth] = pos;
                    depth++;
                    goto nextNode;
                case HKS_RG_BACKREF:
                {
                    uint idx = m.U32(n + RG_ARG) - 1;
                    uint cs = m.U32(caps + 8 * idx);
                    uint cl = m.U32(caps + 8 * idx + 4) - cs;
                    uint e = cl + pos;
                    if (e > len)
                        goto backtrack;
                    for (uint k = 0; k < cl; ++k)
                    {
                        if (m.U8(s + cs + k) != m.U8(s + pos + k))
                            goto backtrack;
                    }
                    n = m.U32(n + RG_NEXT);
                    pos = e;
                    goto nextNode;
                }
                case HKS_RG_OPEN:
                {
                    uint idx = m.U32(n + RG_ARG) - 1;
                    m.W32(caps + 8 * idx, pos);
                    m.W32(caps + 8 * idx + 4, 0xffffffffu);
                    n = m.U32(n + RG_NEXT);
                    goto nextNode;
                }
                case HKS_RG_CLOSE:
                {
                    uint idx = m.U32(n + RG_ARG) - 1;
                    m.W32(caps + 8 * idx + 4, pos);
                    n = m.U32(n + RG_NEXT);
                    goto nextNode;
                }
                default:                    // 0x101..0x114, 0x118: compared as a literal
                    fail = m.U8(s + pos) != type ? 1u : 0u;
                    goto test;
            }
        test:
            if (fail != 0)
                goto backtrack;
        advance:
            if (pos == len)
                goto backtrack;
            n = m.U32(n + RG_NEXT);
            ++pos;
            goto nextNode;
        backtrack:
            bt = 2 * depth;                 // the top entry
            for (; ; )
            {
                if (depth == 0)
                    goto nextInit;
                uint q = frame[bt + 1];
                type = m.U32(q + RG_TYPE);
                if (type == HKS_RG_STAR || type == HKS_RG_PLUS)
                {
                    uint cnt = m.U32(q + RG_ARG);
                    n = m.U32(q + RG_NEXT);
                    type = m.U32(n + RG_TYPE);
                    pos = cnt + frame[bt] - 1;
                    if (cnt == 1)
                    {
                        m.W32(q + RG_ARG, 0u);
                        depth--;
                    }
                    else
                    {
                        m.W32(q + RG_ARG, cnt - 1);
                    }
                    goto dispatch;
                }
                if (type != HKS_RG_MINUS)
                {
                    n = m.U32(q + RG_ALT);
                    pos = frame[bt];
                    depth--;
                    goto nextNode;
                }
                if (backtracked == 0)
                {
                    n = m.U32(q + RG_ALT);
                    pos = frame[bt];
                    backtracked = 1;
                    goto nextNode;
                }
                depth--;
                backtracked = 0;
                m.W32(q + RG_ARG, 0u);
                bt -= 2;
            }
        nextInit:
            init++;
            if (init > len)
                return 0;
        }
    }

    // =============================================================================================================
    // The library
    // =============================================================================================================

    // t6mp 0095dbb0: hks::string_len.
    static int hks_string_len(uint L)
    {
        hks_luaL_checklstring(L, 1, out uint len);
        hks_pushnumber(L, (float)(int)len);
        return 1;
    }

    // t6mp 0095dc50: hks::string_sub.
    static int hks_string_sub(uint L)
    {
        var m = M;
        uint s = hks_luaL_checklstring(L, 1, out uint len);
        int i = 0;
        uint @base = m.U32(L + HL.lua_State.@base);
        if (@base + 8 < L_top(L))
            i = hks_ftoi_trunc(hks_tonumber_obj(L, getobj(@base + 8)));
        if (i == 0 && hks_isnumber_idx(L, 2) == 0)
            hks_luaL_typeerror(L, 2, "integer"u8);
        int j = (int)len;
        if (hks_isnone(L, 3) == 0 && hks_isnil(L, 3) == 0)
            j = hks_luaL_checkinteger(L, 3);
        hks_settop(L, 1);
        int l1 = (int)len + 1;
        if (i < 0)
            i += l1;
        if (j < 0)
            j += l1;
        if (i < 1)
            i = 1;
        if (l1 <= j)
            j = (int)len;
        if (j < i)
            hks_pushlstring(L, ""u8);
        else
            hks_pushlstring(L, m.Bytes(s + (uint)(i - 1), j - i + 1));
        return 1;
    }

    // t6mp 00962990: hks::string_byte.
    static int hks_string_byte(uint L)
    {
        var m = M;
        uint s = hks_luaL_checklstring(L, 1, out uint l);
        int posi;
        int pose;
        uint @base = m.U32(L + HL.lua_State.@base);
        uint o = @base + 8;
        if (o < L_top(L) && (m.U32(o) & 0xf) != 0)
            posi = hks_luaL_checkinteger(L, 2);
        else
            posi = 1;
        o = @base + 16;
        pose = posi;
        if (o < L_top(L) && (m.U32(o) & 0xf) != 0)
            pose = hks_luaL_checkinteger(L, 3);
        int l1 = (int)l + 1;
        if (posi < 0)
            posi += l1;
        if (pose < 0)
            pose += l1;
        if (posi < 1)
            posi = 1;
        if (l1 <= pose)
            pose = (int)l;
        if (pose < posi)
            return 0;
        int n = pose - posi + 1;
        if (n > 0 && m.U32(L + HL.lua_State.stack_last) < L_top(L) + (uint)n * 8)
            hksD_growstack(L, n);
        for (; posi <= pose; ++posi)
            L_push(L, HksObject.Number((float)(int)m.U8(s + (uint)(posi - 1))));
        return n;
    }

    // t6mp 0095f130: hks::string_char.
    static int hks_string_char(uint L)
    {
        uint mark = CStackMark();
        try
        {
            int n = hks_gettop(L);
            uint b = hks_allocBuffer();
            M.W32(b + HL.hks_luaL_Buffer.L, L);
            M.W32(b + HL.hks_luaL_Buffer.lvl, 0);
            M.W32(b + HL.hks_luaL_Buffer.p, B_buffer(b));
            for (int i = 1; i <= n; ++i)
            {
                int c = hks_tointeger_idx_desc(L, i);
                if (c == 0 && hks_isnumber_idx(L, i) == 0)
                    hks_luaL_typeerror(L, i, "integer"u8);
                hks_addchar(b, (byte)c);
            }
            hks_pushresult(b);
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // t6mp 0095f2c0: hks::string_rep (the count: tonumber + cvttss2si inline, then the isnumber check only when 0).
    static int hks_string_rep(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint s = hks_luaL_checklstring(L, 1, out uint l);
            int n;
            uint o = m.U32(L + HL.lua_State.@base) + 8;
            if (o < L_top(L))
            {
                float f = 0.0f;
                HksObject v = getobj(o);
                if ((v.t & 0xf) == HKS_TNUMBER)
                    f = v.n;
                else if ((v.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(v.v), out float sv))
                    f = sv;
                n = hks_ftoi_trunc(f);
                if (n != 0)
                    goto build;
            }
            else
            {
                n = 0;
            }
            o = m.U32(L + HL.lua_State.@base) + 8;
            if (o >= L_top(L) || hks_isnumber_idx(L, 2) == 0)
                hks_luaL_typeerror(L, 2, "integer"u8);
        build:
            uint b = hks_allocBuffer();
            hks_buffinit(L, b);
            for (; n > 0; --n)
                hksi_luaL_addlstring(b, s, l);
            hks_pushresult(b);
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // t6mp 0095f460: hks::stringChangeCase (L in EAX, the converter on the stack, called with the sign-extended byte).
    static int hks_stringChangeCase(uint L, Func<int, int> conv)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint s = hks_luaL_checklstring(L, 1, out uint l);
            uint b = hks_allocBuffer();
            hks_buffinit(L, b);
            for (uint i = 0; i < l; ++i)
            {
                byte c = (byte)conv((sbyte)m.U8(s + i));
                hks_addchar(b, c);
            }
            hks_pushresult(b);
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // t6mp 00959ef0 / 00959f00: hks::toUpperWrapper / hks::toLowerWrapper (jmp to the CRT toupper 00a77015 /
    // tolower 00a73d5d, C locale).
    static int hks_toUpperWrapper(int c) => HksCrt.toupper(c);
    static int hks_toLowerWrapper(int c) => HksCrt.tolower(c);

    // t6mp 0095f570: hks::string_upper.
    static int hks_string_upper(uint L) => hks_stringChangeCase(L, hks_toUpperWrapper);

    // t6mp 0095f590: hks::string_lower.
    static int hks_string_lower(uint L) => hks_stringChangeCase(L, hks_toLowerWrapper);

    // t6mp 0095f5b0: hks::string_reverse.
    static int hks_string_reverse(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint s = hks_luaL_checklstring(L, 1, out uint l);
            uint b = hks_allocBuffer();
            hks_buffinit(L, b);
            for (uint p = unchecked(s + l - 1); s <= p && p != 0xffffffffu; --p)
                hks_addchar(b, m.U8(p));
            hks_pushresult(b);
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00961e20: hks::string_find_match ("pattern parsing error" 00c4a9c4, the 0x518-byte compile buffer on the
    // stack, captures in a userdata; L in ESI, `find` on the stack).
    // ---------------------------------------------------------------------------
    static int hks_string_find_match(uint L, int find)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint s = hks_luaL_checklstring(L, 1, out uint slen);
            uint p = hks_luaL_checklstring(L, 2, out uint plen);
            int init;
            uint @base = m.U32(L + HL.lua_State.@base);
            uint o = @base + 16;
            if (o < L_top(L) && (m.U32(o) & 0xf) != 0)
            {
                init = hks_luaL_checkinteger(L, 3);
                if (init < 0)
                    init = init + (int)slen + 1;
                else if (init == 0)
                    init = 1;
            }
            else
            {
                init = 1;
            }
            int plain = 0;
            if (find != 0)
            {
                o = m.U32(L + HL.lua_State.@base) + 24;
                if (o < L_top(L))
                {
                    HksObject v = getobj(o);
                    if ((v.t & 0xf) == HKS_TBOOLEAN)
                        plain = (v.t & 0xf) != 0 && ((v.t & 0xf) != HKS_TBOOLEAN || v.v != 0) ? 1 : 0;
                    else if ((v.t & 0xf) != 0)
                        plain = hks_luaL_checkinteger(L, 4);
                }
            }
            uint buf = CStackAlloc(0x518);
            uint prog = hks_parse_pattern(L, p, plen, plain, buf);
            if (prog == 0)
            {
                hks_luaL_error(L, "pattern parsing error"u8);
                return 0;
            }
            uint caps = 0;
            uint ncap = m.U32(prog + RG_NCAP);
            if (ncap != 0)
                caps = hks_pushudata_desc(L, ncap * 8);
            uint mstart = (uint)init;
            uint mend = 0;
            if (hks_rg_find(prog, s, (uint)(init - 1), slen, ref mstart, ref mend, caps) == 0)
            {
                L_push(L, HksObject.Nil);
                return 1;
            }
            if (find != 0)
            {
                L_push(L, HksObject.Number((float)(int)(mstart + 1)));
                L_push(L, HksObject.Number((float)(int)mend));
            }
            if (caps != 0)
            {
                for (int i = 0; i < (int)ncap; ++i)
                {
                    uint cs = m.U32(caps + (uint)(8 * i));
                    uint ce = m.U32(caps + (uint)(8 * i + 4));
                    if (ce == 0xffffffffu)
                        L_push(L, HksObject.Number((float)(int)(cs + 1)));
                    else
                        hks_pushlstring(L, m.Bytes(s + cs, (int)(ce - cs)));
                }
                return (find != 0 ? 2 : 0) + (int)ncap;
            }
            if (find != 0)
                return 2;
            hks_pushlstring(L, m.Bytes(s + mstart, (int)(mend - mstart)));
            return 1;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // t6mp 00962120: hks::string_find.
    static int hks_string_find(uint L) => hks_string_find_match(L, 1);

    // t6mp 00962140: hks::string_match.
    static int hks_string_match(uint L) => hks_string_find_match(L, 0);

    // ---------------------------------------------------------------------------
    // t6mp 0095ee10: hks::addStringRepl (B in EAX). 0 means "invalid Capture index" to the caller.
    // ---------------------------------------------------------------------------
    static int hks_addStringRepl(uint L, uint s, uint B, uint caps, uint mstart, uint mend, uint prog)
    {
        var m = M;
        uint @base = m.U32(L + HL.lua_State.@base);
        if (!(@base + 16 < L_top(L)))
            return 1;
        uint r = hks_tolstring(L, @base + 16, out uint rl);
        if (rl == 0)
            return 1;
        for (uint i = 0; i < rl; ++i)
        {
            byte c = m.U8(r + i);
            if (c != '%')
            {
                hks_addchar(B, c);
                continue;
            }
            i++;
            if (i >= rl)
                return 0;
            if (!HksCrt.isdigit((sbyte)m.U8(r + i)))
            {
                hks_addchar(B, m.U8(r + i));
                continue;
            }
            int d = (sbyte)m.U8(r + i) - '0';
            if (d == 0 || caps == 0)
            {
                hksi_luaL_addlstring(B, s + mstart, mend - mstart);
                continue;
            }
            if (d > (int)m.U32(prog + RG_NCAP))
                return 0;
            uint cs = m.U32(caps + (uint)(8 * d - 8));
            uint ce = m.U32(caps + (uint)(8 * d - 4));
            if (ce == 0xffffffffu)
            {
                L_push(L, HksObject.Number((float)(int)(cs + 1)));
                hksi_luaL_addvalue(B);
            }
            else
            {
                hksi_luaL_addlstring(B, s + cs, ce - cs);
            }
        }
        return 1;
    }

    // Pushes a capture (a position number, or the captured text) as 0095ef70 / 0095f030 / 00962770 do.
    static void hks_pushcapture0(uint L, uint s, uint cap)
    {
        var m = M;
        uint cs = m.U32(cap);
        uint ce = m.U32(cap + 4);
        if (ce == 0xffffffffu)
            L_push(L, HksObject.Number((float)(int)(cs + 1)));
        else
            hks_pushlstring(L, m.Bytes(s + cs, (int)(ce - cs)));
    }

    // t6mp 0095ef70: hks::addTableRepl: key = capture 1 or the whole match, gettable with the object key 00702ca0; a
    // string/number result is added, anything else keeps the match.
    static void hks_addTableRepl(uint L, uint s, uint B, uint caps, uint mstart, uint mend)
    {
        var m = M;
        if (caps == 0)
            hks_pushlstring(L, m.Bytes(s + mstart, (int)(mend - mstart)));
        else
            hks_pushcapture0(L, s, caps);
        HksObject t = getobj(m.U32(L + HL.lua_State.@base) + 16);
        HksObject r = hks_gettable_objkey_desc(L, t.t, t.v, getobj(L_top(L) - 8));
        setobj(L_top(L) - 8, r);
        uint v = L_top(L) - 8;
        if (v >= m.U32(L + HL.lua_State.@base) && ((r.t & 0xf) == HKS_TSTRING || (r.t & 0xf) == HKS_TNUMBER))
        {
            hksi_luaL_addvalue(B);
            return;
        }
        L_settop(L, L_top(L) - 8);
        hksi_luaL_addlstring(B, s + mstart, mend - mstart);
    }

    // t6mp 0095f030: hks::addFunRepl: all captures as arguments, vm_call_internal(n, 1); a true value is added,
    // false/nil keeps the match.
    static void hks_addFunRepl(uint L, uint s, uint B, uint caps, uint mstart, uint mend, uint prog)
    {
        var m = M;
        L_push(L, getobj(m.U32(L + HL.lua_State.@base) + 16));
        int nargs;
        if (caps == 0)
        {
            hks_pushlstring(L, m.Bytes(s + mstart, (int)(mend - mstart)));
            nargs = 1;
        }
        else
        {
            int ncap = (int)m.U32(prog + RG_NCAP);
            for (int i = 0; i < ncap; ++i)
                hks_pushcapture0(L, s, caps + (uint)(8 * i));
            nargs = ncap;
        }
        vm_call_internal(L, nargs, 1, 0);
        uint v = L_top(L) - 8;
        HksObject r = getobj(v);
        if (v >= m.U32(L + HL.lua_State.@base) && (r.t & 0xf) != 0 && ((r.t & 0xf) != HKS_TBOOLEAN || r.v != 0))
        {
            hksi_luaL_addvalue(B);
            return;
        }
        L_settop(L, L_top(L) - 8);
        hksi_luaL_addlstring(B, s + mstart, mend - mstart);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00962160: hks::string_gsub ("table, string, or function expected" 00c5412c, "Pattern parsing error: %s"
    // 00c043c0, "invalid Capture index" 00be5660, max 0x7fffffff, settop(3)).
    // ---------------------------------------------------------------------------
    static int hks_string_gsub(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint src = hks_luaL_checklstring(L, 1, out uint slen);
            uint p = hks_luaL_checklstring(L, 2, out uint plen);
            int tr;
            uint o = m.U32(L + HL.lua_State.@base) + 16;
            if (o < L_top(L))
            {
                tr = (int)(m.U32(o) & 0xf);
                if (tr == HKS_TIFUNCTION || tr == HKS_TCFUNCTION)
                    tr = 6;
            }
            else
            {
                tr = -1;
            }
            int maxS;
            o = m.U32(L + HL.lua_State.@base) + 24;
            if (o < L_top(L) && (m.U32(o) & 0xf) != 0)
                maxS = hks_luaL_checkinteger(L, 4);
            else
                maxS = 0x7fffffff;
            int n = maxS;
            if (tr != HKS_TTABLE && tr != HKS_TNUMBER && tr != HKS_TSTRING && tr != 6)
                hksi_luaL_argerror(L, 3, "table, string, or function expected"u8);
            {
                uint nt = m.U32(L + HL.lua_State.@base) + 24;
                for (uint t = L_top(L); t < nt; t += 8)
                    m.W32(t, HKS_TNIL);
                L_settop(L, nt);
            }
            uint b = hks_allocBuffer();
            uint buf = CStackAlloc(0x518);
            uint prog = hks_parse_pattern(L, p, plen, 0, buf);
            if (prog == 0)
            {
                hks_luaL_error(L, "Pattern parsing error: %s"u8, HksPrintfArg.CStr(p));
                return 0;
            }
            uint ncap = m.U32(prog + RG_NCAP);
            uint caps = ncap != 0 ? hks_pushudata_desc(L, ncap * 8) : 0;
            m.W32(b + HL.hks_luaL_Buffer.L, L);
            m.W32(b + HL.hks_luaL_Buffer.lvl, 0);
            m.W32(b + HL.hks_luaL_Buffer.p, B_buffer(b));
            uint mstart = 0;
            uint mend = 0;
            uint srcpos = 0;
            if (hks_rg_find(prog, src, 0, slen, ref mstart, ref mend, caps) != 0)
            {
                do
                {
                    if (n == 0)
                        break;
                    if (srcpos < mstart)
                        hksi_luaL_addlstring(b, src + srcpos, mstart - srcpos);
                    switch (tr)
                    {
                        case (int)HKS_TNUMBER:
                        case (int)HKS_TSTRING:
                            if (tr == HKS_TNUMBER && m.U32(L + HL.lua_State.@base) + 16 < L_top(L))
                                hks_tolstring(L, m.U32(L + HL.lua_State.@base) + 16, out _);
                            if (hks_addStringRepl(L, src, b, caps, mstart, mend, prog) == 0)
                            {
                                hks_luaL_error(L, "invalid Capture index"u8);
                                return 0;
                            }
                            break;
                        case (int)HKS_TTABLE:
                            hks_addTableRepl(L, src, b, caps, mstart, mend);
                            break;
                        default:
                            hks_addFunRepl(L, src, b, caps, mstart, mend, prog);
                            break;
                    }
                    n--;
                    srcpos = mend;
                    if (mstart == mend)
                        mend = mend + 1;
                } while (hks_rg_find(prog, src, mend, slen, ref mstart, ref mend, caps) != 0);
            }
            hksi_luaL_addlstring(b, src + srcpos, slen - srcpos);
            hks_pushresult(b);
            L_push(L, HksObject.Number((float)(maxS - n)));
            return 2;
        }
        finally
        {
            CStackRelease(mark);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00962770: hks::gmatch_iterator: upvalues {program userdata, position, subject, [captures]}, the position
    // stored back through the upvalue barrier 006b8c00.
    // ---------------------------------------------------------------------------
    static int hks_gmatch_iterator(uint L)
    {
        var m = M;
        uint cl = m.U32(m.U32(L + HL.lua_State.@base) - 8 + 4);
        uint up = cl + HL.HksCClosure.upvalue;
        uint prog = hks_touserdata_obj(getobj(up));
        float f = 0.0f;
        HksObject u1 = getobj(up + 8);
        if ((u1.t & 0xf) == HKS_TNUMBER)
            f = u1.n;
        else if ((u1.t & 0xf) == HKS_TSTRING && hks_str2number(hks_strbytes(u1.v), out float v))
            f = v;
        uint init = (uint)hks_ftoi_trunc(f);
        uint s = hks_tolstring(L, up + 16, out uint slen);
        uint caps = 0;
        uint ncap = m.U32(prog + RG_NCAP);
        if (ncap != 0)
            caps = hks_touserdata_obj(getobj(up + 24));
        uint mstart = 0;
        uint mend = 0;
        if (hks_rg_find(prog, s, init, slen, ref mstart, ref mend, caps) == 0)
        {
            L_push(L, HksObject.Nil);
            return 1;
        }
        int nres = 1;
        if (caps == 0)
        {
            hks_pushlstring(L, m.Bytes(s + mstart, (int)(mend - mstart)));
        }
        else
        {
            int nc = (int)ncap;
            if (nc > 0 && m.U32(L + HL.lua_State.stack_last) < L_top(L) + (uint)nc * 8)
                hksD_growstack(L, nc);
            for (int i = 0; i < nc; ++i)
                hks_pushcapture0(L, s, caps + (uint)(8 * i));
            nres = nc;
        }
        if (mstart == mend)
            mend++;
        {
            uint t = L_top(L);
            setobj(t, HksObject.Number((float)(int)mend));
            L_settop(L, t + 8);
            uint c2 = m.U32(m.U32(L + HL.lua_State.@base) - 8 + 4);
            setobj(c2 + HL.HksCClosure.upvalue + 8, getobj(t));
            if (GcPropagating(L))
                hksC_barrier(m.U32(m.U32(L + HL.lua_State.@base) - 8 + 4), getobj(t));
            L_settop(L, t);
        }
        return nres;
    }

    // ---------------------------------------------------------------------------
    // t6mp 009664d0: hks::string_gmatch: settop(2), parse_pattern into a userdata with NO failure check (a malformed
    // pattern dereferences 0 in retail: the port traps there), 3 or 4 upvalues, debug name "gmatch_iterator".
    // ---------------------------------------------------------------------------
    static int hks_string_gmatch(uint L)
    {
        var m = M;
        {
            uint nt = m.U32(L + HL.lua_State.@base) + 16;
            for (uint t = L_top(L); t < nt; t += 8)
                m.W32(t, HKS_TNIL);
            L_settop(L, nt);
        }
        hks_luaL_checklstring(L, 1, out _);
        uint p = hks_luaL_checklstring(L, 2, out uint plen);
        uint prog = hks_parse_pattern(L, p, plen, 0, 0);
        if (prog == 0)
            throw new HksTrapException(0x009664d0, "string.gmatch of a malformed pattern (retail dereferences NULL)");
        L_push(L, HksObject.Number(0.0f));
        L_push(L, getobj(m.U32(L + HL.lua_State.@base)));
        uint ncap = m.U32(prog + RG_NCAP);
        if (ncap != 0)
            hks_pushudata_desc(L, ncap * 8);
        int nup = ncap != 0 ? 4 : 3;
        uint cl = hksF_newCclosure(L, T6_hks_gmatch_iterator, nup, 1, 0);
        uint slot = unchecked(L_top(L) - (uint)nup * 8);
        setobj(slot, HksObject.Of(HKS_TCFUNCTION, cl));
        L_settop(L, slot + 8);
        hks_setdebugname(L, "gmatch_iterator"u8);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00961830: hks::string_format: the compiled spec pattern as upvalue 1; %q with "\\" and "000"; "more
    // arguments expected in string.format"; "Illegal %%%c at the end of the format"; "string format: unknown
    // format\n"; the conversion table 00961de0 maps E,G,e,f,g to the float path, X,c,d,i,o,u,x to the integer path,
    // s to the string path.
    // ---------------------------------------------------------------------------
    static int hks_string_format(uint L)
    {
        var m = M;
        uint mark = CStackMark();
        try
        {
            int top = hks_gettop(L);
            uint fmt = hks_luaL_checklstring(L, 1, out uint fmtlen);
            int arg = 2;
            uint mstart = 0;
            uint mend = 0;
            uint prog = hks_touserdata_obj(getobj(m.U32(m.U32(L + HL.lua_State.@base) - 8 + 4) + HL.HksCClosure.upvalue));
            uint b = hks_allocBuffer();
            m.W32(b + HL.hks_luaL_Buffer.p, B_buffer(b));
            m.W32(b + HL.hks_luaL_Buffer.L, L);
            m.W32(b + HL.hks_luaL_Buffer.lvl, 0);
            Span<byte> form = stackalloc byte[0x40];
            Span<byte> buff = stackalloc byte[0x800];
            uint frag = 0;
            uint pos = 0;
            for (; ; )
            {
                if (m.U8(fmt + pos) != '%')
                {
                    do
                    {
                        if (pos >= fmtlen)
                            break;
                        ++pos;
                    } while (m.U8(fmt + pos) != '%');
                }
                if ((int)frag < (int)pos)
                    hksi_luaL_addlstring(b, fmt + frag, pos - frag);
                if (pos == fmtlen)
                    break;
                byte c = m.U8(fmt + pos + 1);
                ++pos;
                uint spec = pos;
                if (c == '%')
                {
                    frag = pos;
                    ++pos;
                }
                else if (c == 'q')
                {
                    if (arg > top)
                        hksi_luaL_argerror(L, arg, "more arguments expected in string.format"u8);
                    uint q = hks_tolstring_idx_desc(L, arg, out uint ql);
                    if (q == 0)
                        hks_luaL_typeerror(L, arg, "string"u8);
                    hks_addchar(b, (byte)'"');
                    for (uint qi = 0; qi < ql; ++qi)
                    {
                        byte ch = m.U8(q + qi);
                        if (ch == '\n' || ch == '"' || ch == '\\')
                        {
                            hksi_luaL_addlstring(b, "\\"u8);
                            hks_addchar(b, ch);
                        }
                        else if (ch == 0)
                        {
                            hksi_luaL_addlstring(b, "\\"u8);
                            hksi_luaL_addlstring(b, "000"u8);
                        }
                        else
                        {
                            hks_addchar(b, ch);
                        }
                    }
                    hks_addchar(b, (byte)'"');
                    arg += 1;
                    pos += 1;
                    frag = pos;
                }
                else
                {
                    if (hks_rg_find(prog, fmt, pos, fmtlen, ref mstart, ref mend, 0) == 0 || pos != mstart)
                    {
                        hks_luaL_error(L, "Illegal %%%c at the end of the format"u8, (int)(sbyte)m.U8(fmt + pos));
                        return 0;
                    }
                    uint flen = mend - mstart + 1;
                    if (flen >= 0x40)
                        flen = 0x3f;
                    byte conv = m.U8(fmt + mend - 1);
                    if (arg > top)
                        hksi_luaL_argerror(L, arg, "more arguments expected in string.format"u8);
                    m.Bytes(fmt + spec - 1, (int)flen).CopyTo(form);
                    form[(int)flen] = 0;
                    var formSpan = form[..((int)flen + 1)];
                    switch ((char)conv)
                    {
                        case 'E':
                        case 'G':
                        case 'e':
                        case 'f':
                        case 'g':
                        {
                            float f = hks_luaL_checknumber(L, arg);
                            if (B_p(b) != B_buffer(b))
                                hki_bufferToStack(b);
                            int w = hkss_stringPrint(m.Bytes(B_buffer(b), (int)LUAL_BUFFERSIZE), formSpan, (double)f);
                            m.W32(b + HL.hks_luaL_Buffer.p, B_p(b) + (uint)w);
                            break;
                        }
                        case 'X':
                        case 'c':
                        case 'd':
                        case 'i':
                        case 'o':
                        case 'u':
                        case 'x':
                        {
                            int v = hks_tointeger_idx_desc(L, arg);
                            if (v == 0 && hks_isnumber_idx(L, arg) == 0)
                                hks_luaL_typeerror(L, arg, "integer"u8);
                            if (B_p(b) != B_buffer(b))
                                hki_bufferToStack(b);
                            int w = hkss_stringPrint(m.Bytes(B_buffer(b), (int)LUAL_BUFFERSIZE), formSpan, v);
                            m.W32(b + HL.hks_luaL_Buffer.p, B_p(b) + (uint)w);
                            break;
                        }
                        case 's':
                            if (flen == 2)
                            {
                                hks_luaL_checklstring(L, arg, out _);
                                hks_pushvalue(L, arg);
                                hksi_luaL_addvalue(b);
                            }
                            else
                            {
                                uint sv = hks_luaL_checklstring(L, arg, out _);
                                int nw = hkss_stringPrint(buff, formSpan, HksPrintfArg.CStr(sv));
                                hksi_luaL_addlstring(b, buff[..nw]);
                            }
                            break;
                        default:
                            hks_luaL_error(L, "string format: unknown format\n"u8);
                            return 0;
                    }
                    arg += 1;
                    pos = mend;
                    frag = pos;
                }
                if (!(pos <= fmtlen))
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

    // t6mp 00962500: string.dump needs lua_dump (00440a50) and the bytecode writer; no chunk of the corpus references
    // "dump", so it stays a trap.
    static int hks_string_dump(uint L) => hks_libTrap(L, "string.dump"u8, 0x00962500);

    // ---- t6mp addresses ------------------------------------------------------------------------------------------
    public const uint T6_luaopen_string = 0x006ddad0;
    public const uint T6_hks_string_format = 0x00961830;
    public const uint T6_hks_gmatch_iterator = 0x00962770;

    // t6mp 00c8ca30 (gfind is gmatch, as in retail).
    static readonly hks_luaL_Reg[] hks_string_funcs =
    [
        new("byte"u8.ToArray(), 0x00962990), new("char"u8.ToArray(), 0x0095f130), new("rep"u8.ToArray(), 0x0095f2c0),
        new("len"u8.ToArray(), 0x0095dbb0), new("sub"u8.ToArray(), 0x0095dc50), new("upper"u8.ToArray(), 0x0095f570),
        new("lower"u8.ToArray(), 0x0095f590), new("reverse"u8.ToArray(), 0x0095f5b0), new("find"u8.ToArray(), 0x00962120),
        new("match"u8.ToArray(), 0x00962140), new("gsub"u8.ToArray(), 0x00962160), new("gmatch"u8.ToArray(), 0x009664d0),
        new("gfind"u8.ToArray(), 0x009664d0), new("format"u8.ToArray(), T6_hks_string_format),
        new("dump"u8.ToArray(), 0x00962500),
    ];

    static void hks_registerStringLib()
    {
        HksNatives.Register(0x00962990, hks_string_byte, "hks::string_byte");
        HksNatives.Register(0x0095f130, hks_string_char, "hks::string_char");
        HksNatives.Register(0x0095f2c0, hks_string_rep, "hks::string_rep");
        HksNatives.Register(0x0095dbb0, hks_string_len, "hks::string_len");
        HksNatives.Register(0x0095dc50, hks_string_sub, "hks::string_sub");
        HksNatives.Register(0x0095f570, hks_string_upper, "hks::string_upper");
        HksNatives.Register(0x0095f590, hks_string_lower, "hks::string_lower");
        HksNatives.Register(0x0095f5b0, hks_string_reverse, "hks::string_reverse");
        HksNatives.Register(0x00962120, hks_string_find, "hks::string_find");
        HksNatives.Register(0x00962140, hks_string_match, "hks::string_match");
        HksNatives.Register(0x00962160, hks_string_gsub, "hks::string_gsub");
        HksNatives.Register(0x009664d0, hks_string_gmatch, "hks::string_gmatch");
        HksNatives.Register(T6_hks_string_format, hks_string_format, "hks::string_format");
        HksNatives.Register(0x00962500, hks_string_dump, "hks::string_dump");
        HksNatives.Register(T6_hks_gmatch_iterator, hks_gmatch_iterator, "hks::gmatch_iterator");
        HksNatives.Register(T6_luaopen_string, luaopen_string, "luaopen_string");
    }

    // ---------------------------------------------------------------------------
    // t6mp 006ddad0: luaopen_string: openlib, "format" re-registered as a C closure over the compiled spec pattern,
    // debug name "string.format", then the string metatable {__index = string} set through a string value on the
    // stack.
    // ---------------------------------------------------------------------------
    public static int luaopen_string(uint L)
    {
        var m = M;
        hks_mapStringLibRdata();
        hksI_openlib(L, "string"u8.ToArray(), hks_string_funcs, 0, 1);
        hks_pushlstring(L, "format"u8);
        hks_parse_pattern(L, T6_hks_formatSpecPattern, (uint)hks_formatSpecPattern.Length - 1, 0, 0);   // pushes the userdata
        uint cl = hksF_newCclosure(L, T6_hks_string_format, 1, 1, 0);
        setobj(L_top(L) - 8, HksObject.Of(HKS_TCFUNCTION, cl));
        hks_setdebugname(L, "string.format"u8);
        uint t = L_top(L);
        HksObject lib = getobj(t - 24);
        if ((lib.t & 0xf) == HKS_TTABLE && m.U32(lib.v + HL.HksTable.metatable) == 0)
            hksH_set(lib.v, L, getobj(t - 16), getobj(t - 8));
        else
            hks_settable_event_outofline(L, lib.t, lib.v, getobj(t - 16), getobj(t - 8), 0, 0x20);
        L_settop(L, L_top(L) - 16);
        // metatable for strings: {__index = string}
        hks_pushlstring(L, "__index"u8);
        {
            uint mt = hksH_new(L, 0, 1);
            uint s = L_top(L);
            setobj(s, HksObject.Of(HKS_TTABLE, mt));
            setobj(s + 8, getobj(s - 8));      // "__index"
            setobj(s + 16, getobj(s - 16));    // the string table
            L_settop(L, s + 24);
            HksObject so = getobj(s);
            if ((so.t & 0xf) == HKS_TTABLE && m.U32(so.v + HL.HksTable.metatable) == 0)
                hksH_set(so.v, L, getobj(s + 8), getobj(s + 16));
            else
                hks_settable_event_outofline(L, so.t, so.v, getobj(s + 8), getobj(s + 16), 0, 0x20);
            L_settop(L, L_top(L) - 16);
        }
        {
            uint strobj = L_top(L) - 16;       // "__index": any string value names the type
            if (strobj >= m.U32(L + HL.lua_State.@base))
            {
                hks_setmetatable(L, getobj(strobj), getobj(L_top(L) - 8));
                L_settop(L, L_top(L) - 16);
                return 1;
            }
            L_settop(L, L_top(L) - 8);
        }
        return 1;
    }
}
