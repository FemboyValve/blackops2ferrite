namespace T6.Content.Hks;

// ============================================================================
// Closures, prototypes, upvalues: C# transcription of hks_pc/hks_func.cpp, t6mp.exe addresses in every banner. A C
// function is stored as its t6mp address (HksNatives).
// ============================================================================
internal static partial class Hks
{
    // The environment for a new closure, inlined in every closure creator (00442b90, 0051e450, 004e9e60, 00405830,
    // ...): the running closure's env (+0xc in both closure layouts) when there is an active CallInfo, else the globals
    // table.
    public static uint hks_curenv(uint L)
    {
        var m = M;
        if ((int)(m.U32(L + HL.lua_State.ci) - m.U32(L + HL.lua_State.base_ci)) < 0)
            return m.U32(L + HL.lua_State.gt + 4);
        uint func = m.U32(L + HL.lua_State.@base) - 8;
        return m.U32(m.U32(func + 4) + HL.HksLClosure.env);
    }

    // t6mp 00442b90: newCclosure (desc). 0x18 + 8*nup bytes, category 3; copies the upvalues from the stack top.
    public static uint hksF_newCclosure(uint L, uint fn, int nup, int isLib, int flag4)
    {
        var m = M;
        uint cl = hksM_newobject(L, (uint)nup * 8 + 0x18, 3);
        m.W32(cl + HL.HksCClosure.fn, fn);
        m.W32(cl + HL.HksCClosure.env, hks_curenv(L));
        m.W16(cl + HL.HksCClosure.nupvalues, (ushort)nup);
        m.W16(cl + HL.HksCClosure.flags, 0);
        if (isLib != 0)
            m.W16(cl + HL.HksCClosure.flags, 1);
        if (flag4 != 0)
            m.W16(cl + HL.HksCClosure.flags, (ushort)(m.U16(cl + HL.HksCClosure.flags) | 4));
        uint src = L_top(L) - (uint)nup * 8;
        for (int i = 0; i < nup; ++i)
            setobj(cl + HL.HksCClosure.upvalue + (uint)i * 8, getobj(src + (uint)i * 8));
        m.W32(cl + HL.HksCClosure.debugName, 0u);
        return cl;
    }

    // t6mp 0051e450: newLclosure (desc, hks::createHksClosure). 0x20 + 4*nup, category 4; caches the proto's fields at
    // the packed offsets.
    public static uint hksF_newLclosure(uint L, uint p, uint env)
    {
        var m = M;
        uint nup = m.U16(p + HL.HksProto.nups);
        uint cl = hksM_newobject(L, nup * 4 + 0x20, 4);
        m.W32(cl + HL.HksLClosure.p, p);
        m.W8(cl + HL.HksLClosure.hasOpenUpvals, 0);
        m.W32(cl + HL.HksLClosure.env, env);
        m.W16(cl + HL.HksLClosure.maxstacksize, m.U16(p + HL.HksProto.maxstacksize));
        m.W8(cl + HL.HksLClosure.is_vararg, m.U8(p + HL.HksProto.is_vararg));
        m.W8(cl + HL.HksLClosure.numparams, m.U8(p + HL.HksProto.numparams));
        m.W32(cl + HL.HksLClosure.k, m.U32(p + HL.HksProto.k));
        m.W32(cl + HL.HksLClosure.code, m.U32(p + HL.HksProto.code));
        for (uint i = 0; i < nup; ++i)
            m.W32(cl + HL.HksLClosure.upvals + i * 4, 0u);
        return cl;
    }

    // Inlined at 00460080 / 006c9d90: a zeroed 0x30-byte proto, category 5.
    public static uint hksF_newproto(uint L)
    {
        uint p = hksM_newobject(L, 0x30, 5);
        M.Fill(p + 8, 0, 0x28);
        return p;
    }

    // t6mp 0059fdd0: hks::closePendingUpvalues: close every open upvalue at or above `level`: copy the value into the
    // upvalue, repoint v, unlink, and (GC propagate phase) mark it.
    public static void hksF_close(uint L, uint level)
    {
        var m = M;
        uint prev = m.U32(L + HL.lua_State.openupval);
        for (uint uv = m.U32(L + HL.lua_State.openupval); uv != 0; uv = m.U32(uv + HL.HksUpVal.nextOpen))
        {
            uint cur = uv;
            if (level <= m.U32(uv + HL.HksUpVal.v))
            {
                uint slot = m.U32(uv + HL.HksUpVal.v);
                uint tag = m.U32(slot);
                var value = getobj(slot);
                setobj(uv + HL.HksUpVal.value, value);
                m.W32(uv + HL.HksUpVal.v, uv + HL.HksUpVal.value);
                if (GcPropagating(L) && (tag & 0xf) - 4 < 7 && (m.U32(uv) & 1) != 0 &&
                    ((tag & 0xf) != HKS_TSTRING || (m.U32(value.v + HL.HksString.lenflags) & HKS_STR_FIXED) == 0))
                    hksC_barrier(uv, value);
                if (cur == m.U32(L + HL.lua_State.openupval))
                {
                    uint next = m.U32(m.U32(L + HL.lua_State.openupval) + HL.HksUpVal.nextOpen);
                    m.W32(L + HL.lua_State.openupval, next);
                    prev = next;
                }
                else
                    m.W32(prev + HL.HksUpVal.nextOpen, m.U32(cur + HL.HksUpVal.nextOpen));
                continue;
            }
            prev = cur;
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 00461fb0: attach a debug name to the C closure below the top of the stack (pushes the name, stores it at
    // closure+0x14, pops). For a non-C closure retail records the name through g+0x2c (00683420); LUI only names C
    // closures, so that branch is a loud trap here. `name` null pushes nil (the reference's NULL).
    // ---------------------------------------------------------------------------
    public static void hks_setdebugname(uint L, ReadOnlySpan<byte> name, bool isNull = false)
    {
        var m = M;
        if (isNull)
            L_push(L, HksObject.Nil);
        else
            hks_pushlstring(L, name);
        uint nameSlot = L_top(L) - 8;
        uint fnSlot = L_top(L) - 16;
        if (fnSlot >= m.U32(L + HL.lua_State.@base) && (m.U32(fnSlot) & 0xf) == HKS_TCFUNCTION)
        {
            uint cl = m.U32(fnSlot + 4);
            m.W32(cl + HL.HksCClosure.debugName, m.U32(nameSlot + 4));
            if (GcPropagating(L))
                hksC_barrier(cl, getobj(nameSlot));
            L_settop(L, L_top(L) - 8);
            return;
        }
        throw new HksTrapException(0x00683420, "debug name for a non-C closure (00461fb0's g+0x2c branch is not transcribed)");
    }

    // t6mp 005b5ed0: hksi_lua_pushcclosure(L, fn, nup, debugName, flag). `debugName` null = no name.
    public static void hks_pushcclosure(uint L, uint fn, int nup, byte[]? debugName, int flag)
    {
        uint cl = hksF_newCclosure(L, fn, nup, 0, flag);
        uint slot = L_top(L) - (uint)nup * 8;
        setobj(slot, HksObject.Of(HKS_TCFUNCTION, cl));
        L_settop(L, slot + 8);
        if (debugName != null)
            hks_setdebugname(L, debugName);
    }
}
