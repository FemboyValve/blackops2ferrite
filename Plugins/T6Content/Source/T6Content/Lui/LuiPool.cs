using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_pool.cpp: LUI's object pools (unit S7-INIT): LUI::LUIPool<LUIElement, N> and
// LUIPool<LUIAnimationState, N> as t6mp instantiates them, the two extra frontend pools
// (LUI_CoD_AllocExtraFrontendMemory points LUI_extraElementPool / LUI_extraAnimationStatePool at them), and the
// userdata-handle -> object lookups.
//
// Names: the prototype's LUIPool<...>::Allocate / Free / ToData (LUI.obj 82908328 / 8290e7f0 / the ToData inlined
// into 82908860 LUI_ToElement), adopted because the t6mp bodies match them: allocate pops the u16 free list and
// pushes a 4-byte {index, generation} userdata; free pushes the slot back and memsets it; ToData checks index < N and
// the generation. t6mp's layout (next[] after data[], head and generation after next[]) is the one used (HL.LUIElementPool,
// HL.LUIAnimationStatePool, HL.LUIExtraAnimationStatePool). A pool pointer is its address in the VM's memory.
// ============================================================================

internal static partial class Lui
{
    // ---------------------------------------------------------------------------
    // t6mp 005affd0: LUIPool<LUIElement, 0xc00>::Allocate (retail name, see the file banner). thiscall pool in ECX,
    // one stack argument (L). The handle userdata is pushed on L's stack.
    //   idx = head; if (idx > 0xbff) return 0;
    //   head = next[idx]; next[idx] = generation;
    //   handle = newuserdata(L, 4) = {idx, generation};
    //   generation = (u16)(generation + 1) < 0xc01 ? 0xc01 : generation + 1;
    // ---------------------------------------------------------------------------
    public static uint LUIPool_Element_Allocate(uint pool, uint L) => LUIPool_Element_AllocateCore(pool, L, 0);

    // ---------------------------------------------------------------------------
    // t6mp 00592860: the same Allocate for the extra frontend element pool (descriptive; a second instantiation in
    // retail). Identical except that the handle's index is idx + 0xc00, which is how LUI_ToElement (006aa7c0) and
    // 00562c40 tell the two pools apart.
    // ---------------------------------------------------------------------------
    public static uint LUIPool_Element_AllocateExtra(uint pool, uint L) => LUIPool_Element_AllocateCore(pool, L, 0xc00);

    static uint LUIPool_Element_AllocateCore(uint pool, uint L, ushort handleBias)
    {
        var m = M;
        uint next = pool + HL.LUIElementPool.next;
        uint headAddr = pool + HL.LUIElementPool.freeHead;
        uint genAddr = pool + HL.LUIElementPool.generation;
        ushort idx = m.U16(headAddr);
        if (idx > 0xbff)
            return 0;
        m.W16(headAddr, m.U16(next + idx * 2u));
        m.W16(next + idx * 2u, m.U16(genAddr));
        uint handle = hksi_lua_newuserdata(L, 4);
        m = M;
        m.W16(handle, (ushort)(idx + handleBias));
        m.W16(handle + 2, m.U16(genAddr));
        ushort gen = (ushort)(m.U16(genAddr) + 1);
        m.W16(genAddr, gen < 0xc01 ? (ushort)0xc01 : gen);
        return pool + HL.LUIElementPool.data + idx * (uint)HL.LUIElement.Size;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005be720: LUIPool<LUIElement, 0xc00>::Free (retail name). thiscall, RET 4. The index is the signed element
    // difference (IMUL by 0x63e7063f, SAR 7: (p - data) / 0x148 rounded toward zero) compared UNSIGNED against 0xbff
    // (JA), so pointers outside the pool fail.
    // ---------------------------------------------------------------------------
    public static bool LUIPool_Element_Free(uint pool, uint element)
    {
        var m = M;
        int idx = (int)(element - (pool + HL.LUIElementPool.data)) / HL.LUIElement.Size;
        if ((uint)idx > 0xbff)
            return false;
        uint next = pool + HL.LUIElementPool.next;
        m.W16(next + (uint)idx * 2, m.U16(pool + HL.LUIElementPool.freeHead));
        m.W16(pool + HL.LUIElementPool.freeHead, (ushort)idx);
        m.Fill(element, 0, 0x148);
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00562c40: LUIPool<LUIElement>::ToData for the extra frontend pool (descriptive). thiscall pool in ECX;
    // (L, idx) on the stack. Handles of this pool carry index + 0xc00.
    // ---------------------------------------------------------------------------
    public static uint LUIPool_Element_ToDataExtra(uint pool, uint L, int idx)
    {
        var m = M;
        uint handle = hksi_lua_touserdata(L, idx);
        if (handle != 0 && m.U16(handle) > 0xbff)
        {
            ushort i = (ushort)(m.U16(handle) - 0xc00);
            if (i < 0xc00 && m.U16(handle + 2) == m.U16(pool + HL.LUIElementPool.next + i * 2u))
                return pool + HL.LUIElementPool.data + i * (uint)HL.LUIElement.Size;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005f37e0: LUIPool<LUIAnimationState, 0xf00>::Free (retail name; the prototype instantiates it with 3584
    // entries, t6mp with 0xf00). Signed division by 200 (IMUL 0x51eb851f, SAR 6), unsigned compare against 0xeff.
    // ---------------------------------------------------------------------------
    public static bool LUIPool_AnimationState_Free(uint pool, uint state)
    {
        var m = M;
        int idx = (int)(state - (pool + HL.LUIAnimationStatePool.data)) / HL.LUIAnimationState.Size;
        if ((uint)idx > 0xeff)
            return false;
        m.W16(pool + HL.LUIAnimationStatePool.next + (uint)idx * 2, m.U16(pool + HL.LUIAnimationStatePool.freeHead));
        m.W16(pool + HL.LUIAnimationStatePool.freeHead, (ushort)idx);
        m.Fill(state, 0, 200);
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00609420: Free for the extra frontend animation-state pool (0xe40 entries; descriptive). Same shape as
    // 005f37e0.
    // ---------------------------------------------------------------------------
    public static bool LUIPool_AnimationState_FreeExtra(uint pool, uint state)
    {
        var m = M;
        int idx = (int)(state - (pool + HL.LUIExtraAnimationStatePool.data)) / HL.LUIAnimationState.Size;
        if ((uint)idx >= 0xe40)
            return false;
        m.W16(pool + HL.LUIExtraAnimationStatePool.next + (uint)idx * 2, m.U16(pool + HL.LUIExtraAnimationStatePool.freeHead));
        m.W16(pool + HL.LUIExtraAnimationStatePool.freeHead, (ushort)idx);
        m.Fill(state, 0, 200);
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00534b60: ToData for the extra frontend animation-state pool (descriptive): handle index - 0xf00 < 0xe40
    // and the generation matches.
    // ---------------------------------------------------------------------------
    public static uint LUIPool_AnimationState_ToDataExtra(uint pool, uint L, int idx)
    {
        var m = M;
        uint handle = hksi_lua_touserdata(L, idx);
        if (handle != 0 && m.U16(handle) > 0xeff)
        {
            ushort i = (ushort)(m.U16(handle) - 0xf00);
            if (i < 0xe40 && m.U16(handle + 2) == m.U16(pool + HL.LUIExtraAnimationStatePool.next + i * 2u))
                return pool + HL.LUIExtraAnimationStatePool.data + i * (uint)HL.LUIAnimationState.Size;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096a0b0: allocate an element (descriptive; L in ESI). Main pool, then the extra frontend pool if one
    // exists; on the first failure log (through the empty LUI_Interface_HKSLog) and run three full collections
    // (lua_gc(L, LUA_GCCOLLECT = 2, 0)), on the second Com_Error(ERR_FATAL, "Failed to allocate from element pool");
    // give up after two attempts.
    // ---------------------------------------------------------------------------
    public static uint LUI_AllocElement_desc(uint L)
    {
        int attempt = 0;
        uint element;
        do
        {
            element = LUIPool_Element_Allocate(T6_LUI_elementPool, L);
            if (element != 0)
                return element;
            if (LUI_extraElementPool != 0)
            {
                element = LUIPool_Element_AllocateExtra(LUI_extraElementPool, L);
                if (element != 0)
                    return element;
            }
            if (attempt == 0)
            {
                LUI_Interface_HKSLog("%s"u8, HksPrintfArg.Str("LUI WARNING: Pool full. Collecting garbage...\n"u8));
                hks_lua_gc(L, 2, 0);
                hks_lua_gc(L, 2, 0);
                hks_lua_gc(L, 2, 0);
            }
            else
            {
                Com_Error(ERR_FATAL, "Failed to allocate from element pool");
            }
            attempt++;
        } while (attempt < 2);
        return element;
    }

    // ---------------------------------------------------------------------------
    // t6mp 006aa7c0: LUI::LUI_ToElement (retail name, prototype 82908860: pool ToData by stack index; t6mp adds the
    // extra-pool fallback). Main pool: the handle's index < 0xc00 and its generation equals next[index].
    // ---------------------------------------------------------------------------
    public static uint LUI_ToElement(uint L, int idx)
    {
        var m = M;
        uint handle = hksi_lua_touserdata(L, idx);
        uint element = 0;
        if (handle != 0)
        {
            ushort i = m.U16(handle);
            if (i < 0xc00 && m.U16(handle + 2) == m.U16(T6_LUI_elementPool + HL.LUIElementPool.next + i * 2u))
                element = T6_LUI_elementPool + HL.LUIElementPool.data + i * (uint)HL.LUIElement.Size;
        }
        if (element == 0 && LUI_extraElementPool != 0)
            element = LUIPool_Element_ToDataExtra(LUI_extraElementPool, L, idx);
        return element;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096b8a0: the animation-state counterpart of LUI_ToElement (descriptive; the prototype inlines
    // LUIPool<LUIAnimationState>::ToData into LUI_LuaCall_AnimationState_GC 8290eeb0). L in EDI, idx in ESI.
    // ---------------------------------------------------------------------------
    public static uint LUI_ToAnimationState_desc(uint L, int idx)
    {
        var m = M;
        uint handle = hksi_lua_touserdata(L, idx);
        uint state = 0;
        if (handle != 0)
        {
            ushort i = m.U16(handle);
            if (i < 0xf00 && m.U16(handle + 2) == m.U16(T6_LUI_animationStatePool + HL.LUIAnimationStatePool.next + i * 2u))
                state = T6_LUI_animationStatePool + HL.LUIAnimationStatePool.data + i * (uint)HL.LUIAnimationState.Size;
        }
        if (state == 0 && LUI_extraAnimationStatePool != 0)
            state = LUIPool_AnimationState_ToDataExtra(LUI_extraAnimationStatePool, L, idx);
        return state;
    }
}
