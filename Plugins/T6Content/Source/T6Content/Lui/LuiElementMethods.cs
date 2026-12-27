using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_element_methods.cpp: the UIElement methods of the 00c8dba0 luaL_Reg table that belong to unit
// S7-ELEMENT-CORE: tree, focus, priority, text / image / colour / transform setters, rectangles, animations and the
// eight generic setupUI* element types.
//
// Names: the prototype's LUI::LUI_LuaCall_LUIElement_* (LUI.obj) and LUI_CustomElements.obj symbols, each adopted after
// the t6mp body was matched (argument reads, flags, pushes); "_desc" where the prototype has no counterpart. Argument
// reads follow retail exactly: `base + i < top` guards, tonumber (00438890) without a type test unless the banner names
// lua_isnumber (00434d30), and (int) conversions through _ftol2_sse (truncation, Hks.hks_ftoi_trunc). The prototype's
// argument-count asserts are absent in t6mp. Every method reads its element with LUI_ToElement(L, 1) and, like
// retail, does not test the result (a 0 element faults on the first field access: address 0 is unmapped).
// The animation bodies (LUI_NewAnimationState 0096abd0, LUI_GetAnimationStateFromStack 0096ac70,
// LUI_AllocAnimationState_desc 0096a130, LUI_LUIElement_BeginAnimation 0096b900, LUIElement_CompleteAnimation 0096d9a0,
// LUIElement_CalculateAnimationFraction 00968360) are lui_anim.cpp's (LUI part 2, LuiAnim*.cs).
// ============================================================================

internal static partial class Lui
{
    /// <summary>t6mp addresses of the layout (+0xdc) and render (+0xe0) callbacks the setupUI* methods store (bodies:
    /// LUI part 2, lui_layout.cpp / lui_render.cpp; the element holds the address, HksNatives-style).</summary>
    internal static class SetupCallbacks
    {
        public const uint LUIElement_UIImageRender = 0x009846d0;
        public const uint LUIElement_UITextRender = 0x009847c0;
        public const uint LUIElement_UITextUncachedRender_desc = 0x00984990;
        public const uint LUIElement_UIImageStreamedLayout = 0x00984750;
        public const uint LUIElement_UITightTextLayout = 0x009848c0;
        public const uint LUIElement_UIHorizontalListLayout = 0x00984b50;
        public const uint LUIElement_UIVerticalListLayout = 0x00984ea0;
    }

    // Shared by the new-state blocks of registerAnimationState / beginAnimation: a fresh state from the pool gets the
    // white material, the default font, ui3DWindow -1 and the AnimationState metatable (registry[typeName]).
    static void LUI_InitNewAnimationStateInline(uint L, uint state)
    {
        LUI_animationStateCount = LUI_animationStateCount + 1;
        var m = M;
        m.W32(state + HL.LUIAnimationState.material, LUI_CoD_whiteMaterial_desc);
        m.W32(state + HL.LUIAnimationState.font, LUI_CoD_defaultFont_desc);
        m.W32(state + HL.LUIAnimationState.ui3DWindow, -1);
        HksObject reg = getobj(L_G(L) + HL.global_State.registry);
        LUI_PushStringOrNil(L, LUI_animationStateTypeName_desc);
        LUI_GetTableReplaceKey(L, reg);
        if (L_stackBase(L) <= L_top(L) - 16)
        {
            hks_setmetatable(L, getobj(L_top(L) - 16), getobj(L_top(L) - 8));
            L_settop(L, L_top(L) - 8);
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096b960: LUI::LUI_LuaCall_LUIElement_RegisterAnimationState (prototype 8290ec48; matched:
    // self.m_animationStates[name] = a new AnimationState read from the table argument (0096ac70 on index 3), or a copy
    // of an AnimationState userdata argument (0096abd0)). The argument-3 test compares base + 2 against the top AFTER
    // m_animationStates and the name were pushed, as retail does; with no third argument it therefore sees the
    // m_animationStates table itself.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_RegisterAnimationState(uint L)
    {
        HksObject t = getobj(L_stackBase(L));
        hks_pushlstring(L, "m_animationStates"u8);
        LUI_GetTableReplaceKey(L, t);
        L_push(L, getobj(L_stackBase(L) + 8));
        uint arg3 = L_stackBase(L) + 16;
        if (arg3 < L_top(L))
        {
            uint tag = M.U32(arg3) & 0xf;
            if (tag == HKS_TTABLE)
            {
                uint state = LUI_AllocAnimationState_desc(L);
                if (state != 0)
                    LUI_InitNewAnimationStateInline(L, state);
                LUI_GetAnimationStateFromStack(state, 3, L);
            }
            else if (tag == HKS_TUSERDATA || tag == HKS_TLIGHTUSERDATA)
            {
                uint src = LUI_ToAnimationState_desc(L, 3);
                LUI_NewAnimationState(src, false, L);
            }
            else
            {
                L_settop(L, L_top(L) - 16);
                return 0;
            }
            uint top = L_top(L);
            hks_settable(L, getobj(top - 24), getobj(top - 16), getobj(top - 8));
            L_settop(L, L_top(L) - 16);
            L_settop(L, L_top(L) - 8);
            return 0;
        }
        L_settop(L, L_top(L) - 16);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bab0: LUI::LUI_LuaCall_LUIElement_AddElement (prototype 82908bd8; matched: set the parent, strong
    // reference, clear the child's cache flag, inherit the parent flags, then insert before the first child with a
    // greater priority (signed compare, jg), else append).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_AddElement(uint L)
    {
        uint parent = LUI_ToElement(L, 1);
        uint child = LUI_ToElement(L, 2);
        M.W32(child + HL.LUIElement.parent, parent);
        LUI_LUIElement_AddStrongReference(parent, child, L);
        var m = M;
        m.W32(child + HL.LUIElement.flags, m.U32(child + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        LUIElement_InheritParentFlags(child, parent);
        uint c = m.U32(parent + HL.LUIElement.firstChild);
        if (c == 0)
        {
            m.W32(parent + HL.LUIElement.firstChild, child);
            m.W32(parent + HL.LUIElement.lastChild, child);
            return 0;
        }
        while (m.I32(c + HL.LUIElement.priority) <= m.I32(child + HL.LUIElement.priority))
        {
            c = m.U32(c + HL.LUIElement.nextSibling);
            if (c == 0)
            {
                uint last = m.U32(parent + HL.LUIElement.lastChild);
                m.W32(child + HL.LUIElement.prevSibling, last);
                m.W32(last + HL.LUIElement.nextSibling, child);
                m.W32(parent + HL.LUIElement.lastChild, child);
                return 0;
            }
        }
        uint prev = m.U32(c + HL.LUIElement.prevSibling);
        if (prev != 0)
        {
            m.W32(child + HL.LUIElement.prevSibling, prev);
            m.W32(prev + HL.LUIElement.nextSibling, child);
        }
        else
        {
            m.W32(parent + HL.LUIElement.firstChild, child);
        }
        m.W32(child + HL.LUIElement.nextSibling, c);
        m.W32(c + HL.LUIElement.prevSibling, child);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bb80: LUI::LUI_LuaCall_LUIElement_AddElementBefore (prototype 82908e68; matched: self goes into sibling's
    // parent right before sibling (argument 2) and takes sibling's priority).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_AddElementBefore(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint sibling = LUI_ToElement(L, 2);
        uint parent = M.U32(sibling + HL.LUIElement.parent);
        M.W32(e + HL.LUIElement.parent, parent);
        LUI_LUIElement_AddStrongReference(parent, e, L);
        var m = M;
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        LUIElement_InheritParentFlags(e, parent);
        uint prev = m.U32(sibling + HL.LUIElement.prevSibling);
        if (prev != 0)
        {
            m.W32(e + HL.LUIElement.prevSibling, prev);
            m.W32(prev + HL.LUIElement.nextSibling, e);
        }
        else
        {
            m.W32(parent + HL.LUIElement.firstChild, e);
        }
        m.W32(e + HL.LUIElement.nextSibling, sibling);
        m.W32(sibling + HL.LUIElement.prevSibling, e);
        m.W32(e + HL.LUIElement.priority, m.I32(sibling + HL.LUIElement.priority));
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bc00: LUI::LUI_LuaCall_LUIElement_AddElementAfter (prototype 82909030; matched: the mirror of
    // AddElementBefore).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_AddElementAfter(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint sibling = LUI_ToElement(L, 2);
        uint parent = M.U32(sibling + HL.LUIElement.parent);
        M.W32(e + HL.LUIElement.parent, parent);
        LUI_LUIElement_AddStrongReference(parent, e, L);
        var m = M;
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        LUIElement_InheritParentFlags(e, parent);
        uint next = m.U32(sibling + HL.LUIElement.nextSibling);
        if (next != 0)
        {
            m.W32(e + HL.LUIElement.nextSibling, next);
            m.W32(next + HL.LUIElement.prevSibling, e);
        }
        else
        {
            m.W32(parent + HL.LUIElement.lastChild, e);
        }
        m.W32(e + HL.LUIElement.prevSibling, sibling);
        m.W32(sibling + HL.LUIElement.nextSibling, e);
        m.W32(e + HL.LUIElement.priority, m.I32(sibling + HL.LUIElement.priority));
        return 0;
    }

    // t6mp 0096bc80: LUI::LUI_LuaCall_LUIElement_RemoveElement (prototype 82909430; matched: parent = argument 1,
    // child = argument 2, 00969f00).
    public static int LUI_LuaCall_LUIElement_RemoveElement(uint L)
    {
        uint parent = LUI_ToElement(L, 1);
        uint child = LUI_ToElement(L, 2);
        LUI_LUIElement_RemoveElement(parent, child, L);
        return 0;
    }

    // t6mp 0096bcb0: LUI::LUI_LuaCall_LUIElement_RemoveAllChildren (prototype 82909588; matched).
    public static int LUI_LuaCall_LUIElement_RemoveAllChildren(uint L)
    {
        LUI_LUIElement_RemoveAllChildren(LUI_ToElement(L, 1), L);
        return 0;
    }

    // t6mp 0096bcd0: LUI::LUI_LuaCall_LUIElement_IsInFocus (prototype 82909668; matched: pushes the boolean flags & 8).
    public static int LUI_LuaCall_LUIElement_IsInFocus(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        LUI_PushBoolean(L, (M.U32(e + HL.LUIElement.flags) & LUI_FLAG_IN_FOCUS) != 0);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bd20: LUI::LUI_LuaCall_LUIElement_SetFocus (prototype 82909760; matched: a truthy argument sets flag 8
    // (and clears the cache flag) when not already set; otherwise clears flag 8). Returns 1 without pushing, as retail
    // does.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetFocus(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        var m = M;
        uint flags = m.U32(e + HL.LUIElement.flags);
        if (LUI_ObjTruthy(LUI_ArgObj(L, 2)))
        {
            if ((flags & LUI_FLAG_IN_FOCUS) == 0)
                m.W32(e + HL.LUIElement.flags, (flags & ~LUI_FLAG_LAYOUT_CACHED) | LUI_FLAG_IN_FOCUS);
        }
        else
        {
            m.W32(e + HL.LUIElement.flags, flags & ~LUI_FLAG_IN_FOCUS);
        }
        return 1;
    }

    // The five link getters (prototype 829098c0 .. 82909c00; t6mp matched: push the linked element's userdata with
    // 006c4730 and return 1, or return 0).
    static int LUI_PushLinkedElement(uint linked, uint L)
    {
        if (linked == 0)
            return 0;
        LUI_PutElementOnTopOfStack(linked, L);
        return 1;
    }

    // t6mp 0096bd70: LUI::LUI_LuaCall_LUIElement_GetParent.
    public static int LUI_LuaCall_LUIElement_GetParent(uint L) =>
        LUI_PushLinkedElement(M.U32(LUI_ToElement(L, 1) + HL.LUIElement.parent), L);

    // t6mp 0096bda0: LUI::LUI_LuaCall_LUIElement_GetFirstChild.
    public static int LUI_LuaCall_LUIElement_GetFirstChild(uint L) =>
        LUI_PushLinkedElement(M.U32(LUI_ToElement(L, 1) + HL.LUIElement.firstChild), L);

    // t6mp 0096bdd0: LUI::LUI_LuaCall_LUIElement_GetLastChild.
    public static int LUI_LuaCall_LUIElement_GetLastChild(uint L) =>
        LUI_PushLinkedElement(M.U32(LUI_ToElement(L, 1) + HL.LUIElement.lastChild), L);

    // t6mp 0096be00: LUI::LUI_LuaCall_LUIElement_GetNextSibling.
    public static int LUI_LuaCall_LUIElement_GetNextSibling(uint L) =>
        LUI_PushLinkedElement(M.U32(LUI_ToElement(L, 1) + HL.LUIElement.nextSibling), L);

    // t6mp 0096be30: LUI::LUI_LuaCall_LUIElement_GetPreviousSibling.
    public static int LUI_LuaCall_LUIElement_GetPreviousSibling(uint L) =>
        LUI_PushLinkedElement(M.U32(LUI_ToElement(L, 1) + HL.LUIElement.prevSibling), L);

    // t6mp 0096be60: LUI::LUI_LuaCall_LUIElement_GetNumChildren (prototype 82909cd0; matched: count the child list, push
    // (float)count).
    public static int LUI_LuaCall_LUIElement_GetNumChildren(uint L)
    {
        var m = M;
        uint c = m.U32(LUI_ToElement(L, 1) + HL.LUIElement.firstChild);
        int n;
        for (n = 0; c != 0; ++n)
            c = m.U32(c + HL.LUIElement.nextSibling);
        LUI_PushNumber(L, (float)n);
        return 1;
    }

    // t6mp 0096beb0: LUI::LUI_LuaCall_LUIElement_GetPriority (prototype 82909dd0).
    public static int LUI_LuaCall_LUIElement_GetPriority(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        LUI_PushNumber(L, (float)M.I32(e + HL.LUIElement.priority));
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bef0: LUI::LUI_LuaCall_LUIElement_SetPriority (prototype 82909ee0; matched: (int) of a number argument,
    // else 0; the child list is not re-sorted).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetPriority(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        if (LUI_ArgIsNumber(L, 2) && LUI_ArgObj(L, 2) != 0)
        {
            M.W32(e + HL.LUIElement.priority, hks_ftoi_trunc(hks_tonumber_obj(L, getobj(LUI_ArgObj(L, 2)))));
            return 0;
        }
        M.W32(e + HL.LUIElement.priority, 0);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bf50: LUI::LUI_LuaCall_LUIElement_SetLayoutCached (prototype 8290a098; matched: a boolean true argument
    // sets flag 2, anything else clears it).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetLayoutCached(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint o = LUI_ArgObj(L, 2);
        var m = M;
        if (o != 0 && (m.U32(o) & 0xf) == HKS_TBOOLEAN && LUI_ObjTruthy(o))
        {
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | LUI_FLAG_LAYOUT_CACHED);
            return 0;
        }
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c010: LUI::LUI_LuaCall_LUIElement_SetText (setTextInC; prototype 8290a420 / LUI_LUIElement_SetText
    // 82904058; t6mp matched: release the old text ref, push argument 2 as-is (no presence test) and keep a registry
    // ref to it, clear the cache flag).
    // ---------------------------------------------------------------------------
    /// <summary>Diagnostics: the Lua call stack (innermost first): "name@source:line" per level (hks_lua_getstack / getinfo "Snl").</summary>
    static string LuaStackText(uint L)
    {
        var text = new System.Text.StringBuilder();
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc((uint)HL.hks_Debug.Size);
            for (int level = 0; level < 12 && hks_lua_getstack(L, level, ar) != 0; ++level)
            {
                hksi_lua_getinfo(L, "Snl"u8, ar);
                uint name = M.U32(ar + HL.hks_Debug.name);
                var src = new List<byte>();
                for (uint p = ar + HL.hks_Debug.short_src; src.Count < 60 && M.U8(p) != 0; ++p)
                    src.Add(M.U8(p));
                var nm = new List<byte>();
                for (uint p = name; name != 0 && nm.Count < 60 && M.U8(p) != 0; ++p)
                    nm.Add(M.U8(p));
                text.Append(name == 0 ? "?" : System.Text.Encoding.Latin1.GetString(nm.ToArray()))
                    .Append('@').Append(System.Text.Encoding.Latin1.GetString(src.ToArray())).Append(':').Append(M.I32(ar + HL.hks_Debug.currentline)).Append(" < ");
            }
        }
        catch (Exception error)
        {
            text.Append("(stack walk failed: " + error.Message + ")");
        }
        finally
        {
            CStackRelease(mark);
        }
        return text.ToString();
    }

    public static int LUI_LuaCall_LUIElement_SetText(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        if (M.I32(e + HL.LUIElement.textRef) != LUA_NOREF)
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, M.I32(e + HL.LUIElement.textRef));
        L_push(L, getobj(L_stackBase(L) + 8));
        if ((getobj(L_stackBase(L) + 8).t & 0xf) == HKS_TNIL)
            T6.Content.LuiCod.LuiCodCallReport.NilTextOrigins[e] = T6.Content.LuiCod.LuiCodCallReport.Recent(8) + " || Lua stack: " + LuaStackText(L) + " || frames: " + LuaFrameDump(L, 3);      // diagnostic: setText(nil), see LUIElement_SetDimensions
        int @ref = hksi_luaL_ref(L, HKS_REGISTRYINDEX);
        var m = M;
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        m.W32(e + HL.LUIElement.textRef, @ref);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096bfa0: LUI::LUI_LuaCall_LUIElement_SetImage (prototype 8290a250; matched: a userdata / light userdata
    // argument gives the material, anything else the white material (03426370); written to the element itself (not
    // the animation target), with the cache flag cleared).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetImage(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint material = LUI_CoD_whiteMaterial_desc;
        uint o = LUI_ArgObj(L, 2);
        var m = M;
        if (o != 0 && ((m.U32(o) & 0xf) == HKS_TUSERDATA || (m.U32(o) & 0xf) == HKS_TLIGHTUSERDATA))
            material = LUI_ObjPointer(o);
        if (e != 0 && material != 0)
        {
            bool changed = m.U32(e + HL.LUIElement.material) != material;
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
            m.W32(e + HL.LUIElement.material, material);
            if (changed && m.U32(e + HL.LUIElement.layoutCallback) == SetupCallbacks.LUIElement_UIImageStreamedLayout)
                m.W16(e + HL.LUIElement.streamedImageState, (ushort)(m.U16(e + HL.LUIElement.streamedImageState) & ~0x8000));
        }
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c080: LUI::LUI_LuaCall_LUIElement_SetRGB (prototype 8290a570; matched: red, green, blue from arguments
    // 2..4 (0 when absent) into the animation target or the element; flags 0x7000 set, cache flag cleared).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetRGB(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        M.WF32(s + HL.LUIAnimationState.red, LUI_ArgNumber(L, 2));
        M.WF32(s + HL.LUIAnimationState.green, LUI_ArgNumber(L, 3));
        float blue = LUI_ArgNumber(L, 4);
        var m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xffff8ffd) | 0x7000);
        m.WF32(s + HL.LUIAnimationState.blue, blue);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c130: LUI::LUI_LuaCall_LUIElement_SetAlpha (prototype 8290a780; matched: a number argument, else 1.0;
    // flag 0x8000).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetAlpha(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        float a = LUI_ArgIsNumber(L, 2) ? LUI_ArgNumber(L, 2) : 1.0f;
        var m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xffff7ffd) | LUI_ANIM_ALPHA);
        m.WF32(s + HL.LUIAnimationState.alpha, a);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c1b0: LUI::LUI_LuaCall_LUIElement_SetFont (prototype 8290a918; matched: a userdata / light userdata
    // argument, else the default font (03426540); flag 0x1000000).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetFont(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        uint font = LUI_CoD_defaultFont_desc;
        uint o = LUI_ArgObj(L, 2);
        var m = M;
        if (o != 0 && ((m.U32(o) & 0xf) == HKS_TUSERDATA || (m.U32(o) & 0xf) == HKS_TLIGHTUSERDATA))
            font = LUI_ObjPointer(o);
        if (font != 0)
        {
            uint flags = LUI_ANIM_FONT | (m.U32(s + HL.LUIAnimationState.flags) & ~LUI_FLAG_LAYOUT_CACHED);
            m.W32(s + HL.LUIAnimationState.font, font);
            m.W32(s + HL.LUIAnimationState.flags, flags);
        }
        return 0;
    }

    // t6mp 0096c230: LUI::LUI_LuaCall_LUIElement_SetSpacing (prototype 8290aac8; matched: argument 2 or 0, flag
    // 0x10000).
    public static int LUI_LuaCall_LUIElement_SetSpacing(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        float v = LUI_ArgNumber(L, 2);
        var m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xfffefffd) | LUI_ANIM_SPACING);
        m.WF32(s + HL.LUIAnimationState.spacing, v);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c290: LUI::LUI_LuaCall_LUIElement_SetAlignment (prototype 8290ac08; matched: (int) of a number argument, 1
    // when the argument is not a number; no flag is changed).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetAlignment(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        if (LUI_ArgIsNumber(L, 2))
        {
            uint o = LUI_ArgObj(L, 2);
            M.W32(s + HL.LUIAnimationState.alignment, o != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o))) : 0);
            return 0;
        }
        M.W32(s + HL.LUIAnimationState.alignment, 1);
        return 0;
    }

    // The four "number or 0, set a flag" transform setters (prototype 8290ad90 / 8290af20 / 8290b0b0 / 8290b240; t6mp
    // matched).
    static int LUI_SetTransformField(uint L, int field, uint flag)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        float v = LUI_ArgIsNumber(L, 2) ? LUI_ArgNumber(L, 2) : 0.0f;
        var m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & ~(flag | LUI_FLAG_LAYOUT_CACHED)) | flag);
        m.WF32(s + (uint)field, v);
        return 0;
    }

    // t6mp 0096c310: LUI::LUI_LuaCall_LUIElement_SetZoom.
    public static int LUI_LuaCall_LUIElement_SetZoom(uint L) => LUI_SetTransformField(L, HL.LUIAnimationState.zoom, LUI_ANIM_ZOOM);

    // t6mp 0096c390: LUI::LUI_LuaCall_LUIElement_SetXRot.
    public static int LUI_LuaCall_LUIElement_SetXRot(uint L) => LUI_SetTransformField(L, HL.LUIAnimationState.xRot, LUI_ANIM_XROT);

    // t6mp 0096c410: LUI::LUI_LuaCall_LUIElement_SetYRot.
    public static int LUI_LuaCall_LUIElement_SetYRot(uint L) => LUI_SetTransformField(L, HL.LUIAnimationState.yRot, LUI_ANIM_YROT);

    // t6mp 0096c490: LUI::LUI_LuaCall_LUIElement_SetZRot.
    public static int LUI_LuaCall_LUIElement_SetZRot(uint L) => LUI_SetTransformField(L, HL.LUIAnimationState.zRot, LUI_ANIM_ZROT);

    // ---------------------------------------------------------------------------
    // t6mp 0096c510: setScale (descriptive; the prototype has no SetScale). A number argument is stored minus 1 (0 - 1
    // if it vanished between the two tests), anything else stores 0 (= scale 1); flag 0x8000000.
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetScale(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        float v = LUI_ArgIsNumber(L, 2) ? LUI_ArgNumber(L, 2) - 1.0f : 0.0f;
        var m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xf7fffffd) | LUI_ANIM_SCALE);
        m.WF32(s + HL.LUIAnimationState.scale, v);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c620: LUI::LUI_LuaCall_LUIElement_SetShaderVector (prototype 8290b540; matched: index = (int)argument 2
    // (0 when absent); for 0..5 the four components from arguments 3..6 (0 when absent) and flag 0x20000 << n; the
    // cache flag is cleared for every index, including invalid ones).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetShaderVector(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        int n = LUI_ArgObj(L, 2) != 0 ? hks_ftoi_trunc(LUI_ArgNumber(L, 2)) : 0;
        if (n >= 0 && n <= 5)
        {
            uint v = s + HL.LUIAnimationState.shaderVector + (uint)n * 16;
            M.WF32(v, LUI_ArgNumber(L, 3));
            M.WF32(v + 4, LUI_ArgNumber(L, 4));
            M.WF32(v + 8, LUI_ArgNumber(L, 5));
            M.WF32(v + 12, LUI_ArgNumber(L, 6));
            M.W32(s + HL.LUIAnimationState.flags, M.U32(s + HL.LUIAnimationState.flags) | (0x20000u << n));
        }
        M.W32(s + HL.LUIAnimationState.flags, M.U32(s + HL.LUIAnimationState.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096c5a0: LUI::LUI_LuaCall_LUIElement_SetUI3dWindow (prototype 8290b3d0; matched: (int) of a number
    // argument, else 0; -1 clears flag 0x4000000, anything else sets it; the cache flag is not touched).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetUI3dWindow(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        int w = LUI_ArgIsNumber(L, 2) ? hks_ftoi_trunc(LUI_ArgNumber(L, 2)) : 0;
        var m = M;
        m.W32(s + HL.LUIAnimationState.ui3DWindow, w);
        if (w == -1)
            m.W32(s + HL.LUIAnimationState.flags, m.U32(s + HL.LUIAnimationState.flags) & ~LUI_ANIM_UI3DWINDOW);
        else
            m.W32(s + HL.LUIAnimationState.flags, m.U32(s + HL.LUIAnimationState.flags) | LUI_ANIM_UI3DWINDOW);
        return 0;
    }

    // t6mp 0096cb50: LUI::LUI_LuaCall_LUIElement_GetLocalRect (prototype 8290bbf8; matched: push left, top, right, bottom
    // of the element itself).
    public static int LUI_LuaCall_LUIElement_GetLocalRect(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        var m = M;
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.left));
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.top));
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.right));
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.bottom));
        return 4;
    }

    // t6mp 0096cbc0: LUI::LUI_LuaCall_LUIElement_GetRect (prototype 8290bd08; matched: the pixel rectangle, nothing
    // while it is all zero).
    public static int LUI_LuaCall_LUIElement_GetRect(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        var m = M;
        float l = m.F32(e + HL.LUIElement.pixelLeft);
        if (l == 0.0f && m.F32(e + HL.LUIElement.pixelTop) == 0.0f && m.F32(e + HL.LUIElement.pixelRight) == 0.0f
            && m.F32(e + HL.LUIElement.pixelBottom) == 0.0f)
            return 0;
        LUI_PushNumber(L, l);
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.pixelTop));
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.pixelRight));
        LUI_PushNumber(L, m.F32(e + HL.LUIElement.pixelBottom));
        return 4;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096cc80: LUI::LUI_LuaCall_LUIElement_SetLeftRight (prototype 8290be78; matched: leftAnchor (argument 2,
    // truthy) -> anchors bit 0, rightAnchor (argument 3) -> bit 2, left / right from arguments 4 / 5 (0 when absent);
    // flag 0x40 set, cache flag cleared).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetLeftRight(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        var m = M;
        uint a = LUI_ObjTruthy(LUI_ArgObj(L, 2)) ? 1u : 0u;
        uint anchors = m.U32(s + HL.LUIAnimationState.anchors);
        m.W32(s + HL.LUIAnimationState.anchors, anchors ^ ((anchors ^ a) & 1));
        uint b = LUI_ObjTruthy(LUI_ArgObj(L, 3)) ? 1u : 0u;
        anchors = m.U32(s + HL.LUIAnimationState.anchors);
        m.W32(s + HL.LUIAnimationState.anchors, anchors ^ ((anchors ^ (b << 2)) & 4));
        M.WF32(s + HL.LUIAnimationState.left, LUI_ArgNumber(L, 4));
        float right = LUI_ArgNumber(L, 5);
        m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xffffffbd) | LUI_ANIM_LEFT_RIGHT);
        m.WF32(s + HL.LUIAnimationState.right, right);
        return 0;
    }

    // t6mp 0096cd80: LUI::LUI_LuaCall_LUIElement_SetTopBottom (prototype 8290c128; matched: topAnchor -> bit 1,
    // bottomAnchor -> bit 3, top / bottom from arguments 4 / 5; flag 0x80).
    public static int LUI_LuaCall_LUIElement_SetTopBottom(uint L)
    {
        uint s = LUI_SetterTarget(LUI_ToElement(L, 1));
        var m = M;
        uint a = LUI_ObjTruthy(LUI_ArgObj(L, 2)) ? 1u : 0u;
        uint anchors = m.U32(s + HL.LUIAnimationState.anchors);
        m.W32(s + HL.LUIAnimationState.anchors, anchors ^ ((anchors ^ (a << 1)) & 2));
        uint b = LUI_ObjTruthy(LUI_ArgObj(L, 3)) ? 1u : 0u;
        anchors = m.U32(s + HL.LUIAnimationState.anchors);
        m.W32(s + HL.LUIAnimationState.anchors, anchors ^ ((anchors ^ (b << 3)) & 8));
        M.WF32(s + HL.LUIAnimationState.top, LUI_ArgNumber(L, 4));
        float bottom = LUI_ArgNumber(L, 5);
        m = M;
        m.W32(s + HL.LUIAnimationState.flags, (m.U32(s + HL.LUIAnimationState.flags) & 0xffffff7d) | LUI_ANIM_TOP_BOTTOM);
        m.WF32(s + HL.LUIAnimationState.bottom, bottom);
        return 0;
    }

    // t6mp 0096ce90: LUI::LUI_LuaCall_LUIElement_GetAnimationFraction (prototype 8290c3d8; matched: nothing while no time
    // is left, else the fraction 00968360 with a zero delta).
    public static int LUI_LuaCall_LUIElement_GetAnimationFraction(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        if (M.I32(e + HL.LUIElement.animationTimeLeft) <= 0)
            return 0;
        float f = LUIElement_CalculateAnimationFraction(e, 0);
        LUI_PushNumber(L, f);
        return 1;
    }

    // t6mp 0096cee0: LUI::LUI_LuaCall_LUIElement_GetUseStencil (prototype 8290c4e8; matched: the boolean flags bit 2).
    public static int LUI_LuaCall_LUIElement_GetUseStencil(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        L_push(L, HksObject.Of(HKS_TBOOLEAN, (M.U32(e + HL.LUIElement.flags) >> 2) & 1));
        return 1;
    }

    // t6mp 0096cf20: LUI::LUI_LuaCall_LUIElement_SetUseStencil (prototype 8290c5e8; matched: a boolean true argument sets
    // flag 4, else clears it).
    public static int LUI_LuaCall_LUIElement_SetUseStencil(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint o = LUI_ArgObj(L, 2);
        var m = M;
        if (o != 0 && (m.U32(o) & 0xf) == HKS_TBOOLEAN && LUI_ObjTruthy(o))
        {
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | LUI_FLAG_USE_STENCIL);
            return 0;
        }
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_USE_STENCIL);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096cf70: LUI::LUI_LuaCall_LUIElement_SetUseGameTime (prototype 8290c758; t6mp matched: a boolean argument
    // pins the element's clock (flag 0x10000000) and sets anchors bit 4 from it; anything else unpins it and re-inherits
    // bit 4 from the parent (0 without a parent)).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetUseGameTime(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint o = LUI_ArgObj(L, 2);
        var m = M;
        uint anchors = m.U32(e + HL.LUIElement.anchors);
        if (o != 0 && (m.U32(o) & 0xf) == HKS_TBOOLEAN)
        {
            uint v = LUI_ObjTruthy(o) ? 1u : 0u;
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | LUI_FLAG_OWN_GAME_TIME);
            m.W32(e + HL.LUIElement.anchors, anchors ^ ((anchors ^ (v << 4)) & 0x10));
            return 0;
        }
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_OWN_GAME_TIME);
        uint parent = m.U32(e + HL.LUIElement.parent);
        if (parent != 0)
            m.W32(e + HL.LUIElement.anchors, anchors ^ ((anchors ^ m.U32(parent + HL.LUIElement.anchors)) & 0x10));
        else
            m.W32(e + HL.LUIElement.anchors, anchors & ~0x10u);
        return 0;
    }

    // The common head of animateToState / beginAnimation (0096dcd0 / 0096df20): complete any running animation
    // (interrupted), duration = (int)argument 3 when there are >= 3 arguments and it is not nil, ease-in / ease-out
    // flags from arguments 4 / 5 (truthy, with the same count test).
    static void LUI_AnimationArguments(uint L, uint e, int nargs)
    {
        while (M.U32(e + HL.LUIElement.currentAnimationState) != 0)
            LUIElement_CompleteAnimation(e, L, true);
        var m = M;
        uint o = L_stackBase(L) + 16;
        int duration = nargs >= 3 && o < L_top(L) && (m.U32(o) & 0xf) != HKS_TNIL
            ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o)))
            : 0;
        m.W32(e + HL.LUIElement.animationDuration, duration);
        m.W32(e + HL.LUIElement.animationTimeLeft, duration);
        o = L_stackBase(L) + 24;
        if (nargs >= 4 && o < L_top(L) && (m.U32(o) & 0xf) != HKS_TNIL && LUI_ObjTruthy(o))
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | LUI_FLAG_EASE_IN);
        else
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_EASE_IN);
        o = L_stackBase(L) + 32;
        if (nargs >= 5 && o < L_top(L) && (m.U32(o) & 0xf) != HKS_TNIL && LUI_ObjTruthy(o))
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) | LUI_FLAG_EASE_OUT);
        else
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_EASE_OUT);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096dcd0: LUI::LUI_LuaCall_LUIElement_AnimateToState (prototype 829106e8; t6mp matched: the common head, then
    // state = self.m_animationStates[tostring(argument 2)]; when found: keep a registry ref to the name, target = a
    // referenced copy of the found state, clear the cache flag, and begin the animation (0096b900) when the element was
    // laid out at least once (flags & 1) or the duration is non-zero, else complete it at once (not interrupted)).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_AnimateToState(uint L)
    {
        int nargs = (int)((L_top(L) - L_stackBase(L)) / 8);
        uint e = LUI_ToElement(L, 1);
        LUI_AnimationArguments(L, e, nargs);
        uint nameObj = L_stackBase(L) + 8;
        uint name = nameObj < L_top(L) ? hks_tolstring(L, nameObj, out _) : 0;
        HksObject t = getobj(L_stackBase(L));
        hks_pushlstring(L, "m_animationStates"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        LUI_PushStringOrNil(L, CStr(name));
        LUI_GetTableReplaceKey(L, t);
        uint top = L_top(L) - 8;
        if (top < L_stackBase(L) || (M.U32(top) & 0xf) != HKS_TNIL)
        {
            L_push(L, getobj(L_stackBase(L) + 8));
            if (M.I32(e + HL.LUIElement.animationNameRef) != LUA_NOREF)
                hksi_luaL_unref(L, HKS_REGISTRYINDEX, M.I32(e + HL.LUIElement.animationNameRef));
            M.W32(e + HL.LUIElement.animationNameRef, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
            uint src = LUI_ToAnimationState_desc(L, -1);
            M.W32(e + HL.LUIElement.currentAnimationState, LUI_NewAnimationState(src, true, L));
            L_settop(L, L_top(L) - 16);
            var m = M;
            m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
            if ((m.U32(e + HL.LUIElement.flags) & LUI_FLAG_LAYOUT_VISITED) != 0 || m.I32(e + HL.LUIElement.animationDuration) != 0)
            {
                LUI_LUIElement_BeginAnimation(L, e);
                return 0;
            }
            LUIElement_CompleteAnimation(e, L, false);
            return 0;
        }
        L_settop(L, L_top(L) - 16);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096df20: LUI::LUI_LuaCall_LUIElement_BeginAnimation (prototype 82910da0; t6mp matched: the common head, a
    // registry ref to argument 2, then a fresh empty target state (the new-state block of 0096abd0 inlined, referenced)
    // that the script fills through the setters, and 0096b900).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_BeginAnimation(uint L)
    {
        int nargs = (int)((L_top(L) - L_stackBase(L)) / 8);
        uint e = LUI_ToElement(L, 1);
        LUI_AnimationArguments(L, e, nargs);
        L_push(L, getobj(L_stackBase(L) + 8));
        if (M.I32(e + HL.LUIElement.animationNameRef) != LUA_NOREF)
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, M.I32(e + HL.LUIElement.animationNameRef));
        M.W32(e + HL.LUIElement.animationNameRef, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
        uint state = LUI_AllocAnimationState_desc(L);
        if (state != 0)
        {
            LUI_InitNewAnimationStateInline(L, state);
            M.W32(state + HL.LUIAnimationState.registryRef, hksi_luaL_ref(L, HKS_REGISTRYINDEX));
        }
        var m = M;
        m.W32(e + HL.LUIElement.flags, m.U32(e + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
        m.W32(e + HL.LUIElement.currentAnimationState, state);
        LUI_LUIElement_BeginAnimation(L, e);
        return 0;
    }

    // t6mp 0096e0d0: LUI::LUI_LuaCall_LUIElement_CompleteAnimation (prototype 82911280; matched: complete (interrupted)
    // until no animation runs).
    public static int LUI_LuaCall_LUIElement_CompleteAnimation(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        while (M.U32(e + HL.LUIElement.currentAnimationState) != 0)
            LUIElement_CompleteAnimation(e, L, true);
        return 0;
    }

    // t6mp 0096d010: LUI::LUI_LuaCall_LUIElement_GetHeight (prototype 8290c918; matched: globalBottom - globalTop).
    public static int LUI_LuaCall_LUIElement_GetHeight(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        LUI_PushNumber(L, M.F32(e + HL.LUIElement.globalBottom) - M.F32(e + HL.LUIElement.globalTop));
        return 1;
    }

    // t6mp 0096d050: LUI::LUI_LuaCall_LUIElement_ApplyTransform (prototype 8290ca18).
    public static int LUI_LuaCall_LUIElement_ApplyTransform(uint L)
    {
        LUIElement_ApplyTransform(LUI_ToElement(L, 1), L);
        return 0;
    }

    // t6mp 0096d070: LUI::LUI_LuaCall_LUIElement_UndoTransform (prototype 8290caf8).
    public static int LUI_LuaCall_LUIElement_UndoTransform(uint L)
    {
        LUIElement_UndoTransform(LUI_ToElement(L, 1), L);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d090: LUI::LUI_LuaCall_RootPixelsToUnits (prototype 8290cbd8; t6mp matched: argument 1 is a root element
    // whose bounds are its pixel rectangle; returns ((x - left) * k, (y - top) * k) with k = 1 / ((bottom - top) *
    // (1/720)), in the listing's operation order).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_RootPixelsToUnits(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        float x = LUI_ArgNumber(L, 2);
        float y = LUI_ArgNumber(L, 3);
        var m = M;
        float h = (m.F32(e + HL.LUIElement.bottom) - m.F32(e + HL.LUIElement.top)) * 0.0013888889f;
        x = x - m.F32(e + HL.LUIElement.left);
        y = y - m.F32(e + HL.LUIElement.top);
        float k = 1.0f / h;
        LUI_PushNumber(L, x * k);
        LUI_PushNumber(L, y * k);
        return 2;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096d160: LUI::LUI_LuaCall_SetBlur (prototype 8290cd20; t6mp matched: on the "UIRootFull" root user data
    // (00969ce0), a truthy argument makes this element the blur element, stamping the start time (Sys_Milliseconds)
    // when none was set; otherwise clears it, stamping the time when one was set).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_SetBlur(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        bool on = LUI_ObjTruthy(LUI_ArgObj(L, 2));
        uint root = LUI_GetRootUserData(L, "UIRootFull"u8);
        var m = M;
        if (on)
        {
            if (m.U32(root + HL.RootUserData.blurElement) == 0)
                m.W32(root + HL.RootUserData.blurStartTime, Sys_Milliseconds());
            m.W32(root + HL.RootUserData.blurElement, e);
            return 0;
        }
        if (m.U32(root + HL.RootUserData.blurElement) != 0)
            m.W32(root + HL.RootUserData.blurStartTime, Sys_Milliseconds());
        m.W32(root + HL.RootUserData.blurElement, 0u);
        return 0;
    }

    // t6mp 0096d200: LUI::LUI_LuaCall_LUIElement_GetShaderVector2 (prototype 8290cf28; matched: the four components when
    // flag 0x80000 is set).
    public static int LUI_LuaCall_LUIElement_GetShaderVector2(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        var m = M;
        if ((m.U32(e + HL.LUIElement.flags) & 0x80000) == 0)
            return 0;
        uint v = e + HL.LUIElement.shaderVector + 2 * 16;
        LUI_PushNumber(L, m.F32(v));
        LUI_PushNumber(L, m.F32(v + 4));
        LUI_PushNumber(L, m.F32(v + 8));
        LUI_PushNumber(L, m.F32(v + 12));
        return 4;
    }

    // ===========================================================================
    // The generic element types (LUI_CustomElements.obj; t6mp matched: each only installs its render (+0xe0) and / or
    // layout (+0xdc) callback, as the callback's t6mp address).
    // ===========================================================================

    // t6mp 004f84f0: LUI::LUI_LuaCall_LUIElement_SetupUIElement (prototype 82932bd0).
    public static int LUI_LuaCall_LUIElement_SetupUIElement(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        M.W32(e + HL.LUIElement.renderCallback, 0u);
        M.W32(e + HL.LUIElement.layoutCallback, 0u);
        return 0;
    }

    // t6mp 006445d0: LUI::LUI_LuaCall_LUIElement_SetupUIImage (prototype 829330f8).
    public static int LUI_LuaCall_LUIElement_SetupUIImage(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        M.W32(e + HL.LUIElement.renderCallback, SetupCallbacks.LUIElement_UIImageRender);
        M.W32(e + HL.LUIElement.layoutCallback, 0u);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 0050cdf0: LUI::LUI_LuaCall_LUIElement_SetupUIStreamedImage (prototype 82933340; t6mp matched: the image index
    // max(0, (int)argument 2) as a word at +0xba, the UIImage render callback (009846d0; t6mp has no separate streamed
    // render), the streamed layout, the state word cleared).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupUIStreamedImage(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        int index = hks_ftoi_trunc(LUI_ArgNumber(L, 2));
        if (index < 0)
            index = 0;
        var m = M;
        m.W16(e + HL.LUIElement.streamedImageIndex, (ushort)index);
        m.W32(e + HL.LUIElement.renderCallback, SetupCallbacks.LUIElement_UIImageRender);
        m.W32(e + HL.LUIElement.layoutCallback, SetupCallbacks.LUIElement_UIImageStreamedLayout);
        m.W16(e + HL.LUIElement.streamedImageState, 0);
        return 0;
    }

    // t6mp 005b79b0: LUI::LUI_LuaCall_LUIElement_SetupUIText (prototype 82933658).
    public static int LUI_LuaCall_LUIElement_SetupUIText(uint L)
    {
        M.W32(LUI_ToElement(L, 1) + HL.LUIElement.renderCallback, SetupCallbacks.LUIElement_UITextRender);
        return 0;
    }

    // t6mp 004ea5c0: LUI::LUI_LuaCall_LUIElement_SetupUITightText (prototype 82933848; t6mp sets only the layout
    // callback).
    public static int LUI_LuaCall_LUIElement_SetupUITightText(uint L)
    {
        M.W32(LUI_ToElement(L, 1) + HL.LUIElement.layoutCallback, SetupCallbacks.LUIElement_UITightTextLayout);
        return 0;
    }

    // t6mp 006d5660: setupUITextUncached (descriptive; no prototype counterpart): the uncached text render callback
    // 00984990.
    public static int LUI_LuaCall_LUIElement_SetupUITextUncached_desc(uint L)
    {
        M.W32(LUI_ToElement(L, 1) + HL.LUIElement.renderCallback, SetupCallbacks.LUIElement_UITextUncachedRender_desc);
        return 0;
    }

    // t6mp 004eb6a0: LUI::LUI_LuaCall_LUIElement_SetupUIHorizontalList (prototype 82933c48).
    public static int LUI_LuaCall_LUIElement_SetupUIHorizontalList(uint L)
    {
        M.W32(LUI_ToElement(L, 1) + HL.LUIElement.layoutCallback, SetupCallbacks.LUIElement_UIHorizontalListLayout);
        return 0;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00550c40: LUI::LUI_LuaCall_LUIElement_SetupUIVerticalList (prototype 82934218; t6mp matched: the layout
    // callback, byte +0xb8 = 0, then = (int)argument 2 when it is a number).
    // ---------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupUIVerticalList(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        var m = M;
        m.W32(e + HL.LUIElement.layoutCallback, SetupCallbacks.LUIElement_UIVerticalListLayout);
        m.W8(e + HL.LUIElement.verticalListFlag, 0);
        if (LUI_ArgIsNumber(L, 2))
        {
            uint o = LUI_ArgObj(L, 2);
            if (o == 0)
            {
                m.W8(e + HL.LUIElement.verticalListFlag, 0);
                return 0;
            }
            m.W8(e + HL.LUIElement.verticalListFlag, (byte)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o))));
        }
        return 0;
    }
}
