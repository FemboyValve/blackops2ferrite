using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_element.cpp: the LUI element tree (retail t6mp.exe LUI.obj): the strong-reference table m_references,
// parent / sibling / child links, the per-element transform, the root lookup and the event entry points. Unit
// S7-ELEMENT-CORE.
//
// Names: the Xbox 360 prototype's LUI.obj map symbols (LUI::...), each adopted only after the t6mp body was matched
// (calls, strings, constants, branches; see each banner). Where the prototype and t6mp differ, t6mp's shape is
// transcribed and the difference is noted. Register arguments of t6mp's usercall helpers are given in the banner.
//
// Element layout (t6mp; the prototype's is 4 bytes lower from +0xc4 on): +0xc8 parent, +0xcc prev, +0xd0 next, +0xd4
// first child, +0xd8 last child, +0x10c the ref of the element in its parent's m_references table (HL.LUIElement).
// ============================================================================

internal static partial class Lui
{
    // ---------------------------------------------------------------------------
    // t6mp 006c4730: LUI::LUI_PutElementOnTopOfStack (prototype 82905db8; t6mp matched: registry[LUI_weakRefTable]
    // through rawgeti 005a3f50, key = lightuserdata(element), gettable 00702ca0, then the inline remove(-2) that copies
    // the slot above top down). cdecl (element, L). Pushes the element's userdata (or nil).
    // ---------------------------------------------------------------------------
    public static void LUI_PutElementOnTopOfStack(uint element, uint L)
    {
        uint top = L_top(L);
        uint registry = M.U32(L_G(L) + HL.global_State.registry + 4);
        setobj(top, hksH_getint(registry, (uint)LUI_weakRefTable));
        setobj(top + 8, HksObject.Of(HKS_TLIGHTUSERDATA, element));
        L_settop(L, top + 16);
        var weak = getobj(top);
        setobj(L_top(L) - 8, LUI_GetTableObjKey(L, weak.t, weak.v, getobj(top + 8)));
        uint t = L_top(L);
        setobj(t - 16, getobj(t - 8));
        setobj(t - 8, getobj(t));
        L_settop(L, t - 8);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969e30: LUI::LUI_LUIElement_AddStrongReference (prototype 82908878: push parent, getfield "m_references",
    // push child, luaL_ref(-2); t6mp matched, minus the prototype's asserts). parent in EAX, child in EDI, L in ESI.
    // The gettable result replaces the key slot (top unchanged), so the stack is [parent, m_references] when the child
    // is pushed; luaL_ref pops the child, the two remaining slots are dropped at the end.
    // ---------------------------------------------------------------------------
    public static void LUI_LUIElement_AddStrongReference(uint parent, uint child, uint L)
    {
        LUI_PutElementOnTopOfStack(parent, L);
        HksObject t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "m_references"u8);
        LUI_GetTableReplaceKey(L, t);
        LUI_PutElementOnTopOfStack(child, L);
        int @ref = hksi_luaL_ref(L, -2);
        M.W32(child + HL.LUIElement.parentReference, @ref);
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969e90: LUI::LUI_LUIElement_RemoveStrongReference (prototype 82908a18; matched: parent, "m_references",
    // luaL_unref(-1, child+0x10c), child+0x10c = LUA_NOREF). Registers as 00969e30.
    // ---------------------------------------------------------------------------
    public static void LUI_LUIElement_RemoveStrongReference(uint parent, uint child, uint L)
    {
        LUI_PutElementOnTopOfStack(parent, L);
        HksObject t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "m_references"u8);
        LUI_GetTableReplaceKey(L, t);
        hksi_luaL_unref(L, -1, M.I32(child + HL.LUIElement.parentReference));
        M.W32(child + HL.LUIElement.parentReference, LUA_NOREF);
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00968310: LUI::LUIElement_InheritParentFlags (prototype 82903fe0; matched: unless the element chose its own
    // clock (flags 0x10000000), copy the parent's "use game time" bit, then recurse over the children). The
    // prototype's bit is 0x8000000 of +0xc0; t6mp's is bit 4 of +0xc0.
    // ---------------------------------------------------------------------------
    public static void LUIElement_InheritParentFlags(uint element, uint parent)
    {
        var m = M;
        if ((m.U32(element + HL.LUIElement.flags) & LUI_FLAG_OWN_GAME_TIME) == 0)
        {
            uint anchors = m.U32(element + HL.LUIElement.anchors);
            m.W32(element + HL.LUIElement.anchors, anchors ^ ((anchors ^ m.U32(parent + HL.LUIElement.anchors)) & 0x10));
        }
        for (uint child = m.U32(element + HL.LUIElement.firstChild); child != 0; child = m.U32(child + HL.LUIElement.nextSibling))
            LUIElement_InheritParentFlags(child, element);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969f00: LUI::LUI_LUIElement_RemoveElement (prototype 829091f8; matched: drop the strong reference, unlink,
    // clear the three links, and invalidate the parent's cached layout). child in EAX, L in ESI, parent on the stack.
    // ---------------------------------------------------------------------------
    public static void LUI_LUIElement_RemoveElement(uint parent, uint child, uint L)
    {
        var m = M;
        if (m.I32(child + HL.LUIElement.parentReference) != LUA_NOREF)
            LUI_LUIElement_RemoveStrongReference(parent, child, L);
        m = M;
        uint prev = m.U32(child + HL.LUIElement.prevSibling);
        uint next = m.U32(child + HL.LUIElement.nextSibling);
        if (prev != 0)
            m.W32(prev + HL.LUIElement.nextSibling, next);
        else
            m.W32(parent + HL.LUIElement.firstChild, next);
        next = m.U32(child + HL.LUIElement.nextSibling);
        if (next != 0)
            m.W32(next + HL.LUIElement.prevSibling, m.U32(child + HL.LUIElement.prevSibling));
        else
            m.W32(parent + HL.LUIElement.lastChild, m.U32(child + HL.LUIElement.prevSibling));
        m.W32(child + HL.LUIElement.parent, 0u);
        m.W32(child + HL.LUIElement.prevSibling, 0u);
        m.W32(child + HL.LUIElement.nextSibling, 0u);
        m.W32(parent + HL.LUIElement.flags, m.U32(parent + HL.LUIElement.flags) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969f80: LUI::LUI_LUIElement_RemoveAllChildren (prototype 829092f8; matched: walk the children, clear their
    // links, drop each strong reference with the inline PutElementOnTopOfStack(element) + "m_references" +
    // luaL_unref(-1, ref) sequence, then clear first/last child). L in ESI. Unlike RemoveElement it does not touch the
    // element's layout-cached flag.
    // ---------------------------------------------------------------------------
    public static void LUI_LUIElement_RemoveAllChildren(uint element, uint L)
    {
        var m = M;
        uint child = m.U32(element + HL.LUIElement.firstChild);
        while (child != 0)
        {
            bool noRef = m.I32(child + HL.LUIElement.parentReference) == LUA_NOREF;
            uint next = m.U32(child + HL.LUIElement.nextSibling);
            m.W32(child + HL.LUIElement.parent, 0u);
            m.W32(child + HL.LUIElement.prevSibling, 0u);
            m.W32(child + HL.LUIElement.nextSibling, 0u);
            if (!noRef)
            {
                LUI_PutElementOnTopOfStack(element, L);
                HksObject t = getobj(L_top(L) - 8);
                hks_pushlstring(L, "m_references"u8);
                LUI_GetTableReplaceKey(L, t);
                hksi_luaL_unref(L, -1, M.I32(child + HL.LUIElement.parentReference));
                M.W32(child + HL.LUIElement.parentReference, LUA_NOREF);
                L_settop(L, L_top(L) - 16);
            }
            child = next;
        }
        m = M;
        m.W32(element + HL.LUIElement.lastChild, 0u);
        m.W32(element + HL.LUIElement.firstChild, 0u);
    }

    // ---------------------------------------------------------------------------
    // t6mp 0096dbf0: LUI::LUI_GetRootElement (prototype 8290ea10; matched: _G.LUI.roots[rootName], LUI_ToElement(-1),
    // pop the three slots). L in ESI. Each gettable replaces its key slot, so the stack holds [LUI, roots, root].
    // ---------------------------------------------------------------------------
    public static uint LUI_GetRootElement(uint L, ReadOnlySpan<byte> rootName)
    {
        HksObject t = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "roots"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        LUI_PushStringOrNil(L, rootName);
        LUI_GetTableReplaceKey(L, t);
        uint root = LUI_ToElement(L, -1);
        L_settop(L, L_top(L) - 24);
        return root;
    }

    // ---------------------------------------------------------------------------
    // t6mp 004d0cd0: LUI::LUI_BeginEvent (prototype 82910450; matched: enter CRITSECT_LUI (0x28),
    // _G.LUI.roots[rootName].processEvent, push the root again, createtable(0, 0), LUI_SetTableString("name",
    // eventName); returns false only for a null L). Leaves [LUI, roots, root, processEvent, root, event] for
    // LUI_EndEvent (0059ace0: pcall(2, 0), pop 3, leave the section).
    // ---------------------------------------------------------------------------
    /// <summary>NOT RETAIL diagnostic: told the name of every event the engine begins (the scripted session's watch verb).</summary>
    public static Action<string>? EventTap;

    public static int LUI_BeginEvent(ReadOnlySpan<byte> rootName, ReadOnlySpan<byte> eventName, uint L)
    {
        if (L == 0)
            return 0;
        EventTap?.Invoke(System.Text.Encoding.Latin1.GetString(eventName));
        Sys_EnterCriticalSection(CRITSECT_LUI);
        HksObject t = getobj(L + HL.lua_State.gt);
        hks_pushlstring(L, "LUI"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "roots"u8);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        LUI_PushStringOrNil(L, rootName);
        LUI_GetTableReplaceKey(L, t);
        t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "processEvent"u8);
        LUI_GetTableReplaceKey(L, t);
        uint top = L_top(L);
        setobj(top, getobj(top - 16));
        L_settop(L, top + 8);
        hks_createtable(L, 0, 0);
        LUI_SetTableString("name"u8, eventName, L);
        return 1;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005178d0: LUI::LUI_BeginEventWithElement (prototype 82910618; matched: CRITSECT_LUI, push the element,
    // element.processEvent, push the element again, createtable, "name"). Leaves [element, processEvent, element,
    // event].
    // ---------------------------------------------------------------------------
    public static bool LUI_BeginEventWithElement(uint element, ReadOnlySpan<byte> eventName, uint L)
    {
        if (L == 0)
            return false;
        Sys_EnterCriticalSection(CRITSECT_LUI);
        LUI_PutElementOnTopOfStack(element, L);
        HksObject t = getobj(L_top(L) - 8);
        hks_pushlstring(L, "processEvent"u8);
        LUI_GetTableReplaceKey(L, t);
        uint top = L_top(L);
        setobj(top, getobj(top - 16));
        L_settop(L, top + 8);
        hks_createtable(L, 0, 0);
        LUI_SetTableString("name"u8, eventName, L);
        return true;
    }

    // ---------------------------------------------------------------------------
    // t6mp 005bb1b0: LUI::LUI_EndEventWithElement (prototype 82907ef8; t6mp inlines LUI_EndEvent(1, L): pcall(2, 0, 0),
    // LUI_Error("Error processing event"), pop 1, count the event, leave CRITSECT_LUI).
    // ---------------------------------------------------------------------------
    public static void LUI_EndEventWithElement(uint L)
    {
        if (hksi_lua_pcall(L, 2, 0, 0) != 0)
            LUI_Error("Error processing event"u8, L);
        L_settop(L, L_top(L) - 8);
        LUI_eventCount = LUI_eventCount + 1;
        Sys_LeaveCriticalSection(CRITSECT_LUI);
    }

    // ---------------------------------------------------------------------------
    // t6mp 00968880: LUI::LUI_Scale (prototype 82904760: LUI_Scale(float, float, float, L); t6mp matched: the depth check
    // with "Maximum transformation depth exceeded!", push a copy, then M = M * T(pivot) * S(s, s, 1) * T(-pivot)).
    // ---------------------------------------------------------------------------
    public static void LUI_Scale(float scale, float pivotX, float pivotY, uint L)
    {
        Span<float> a = stackalloc float[16];    // ESP+0x10
        Span<float> b = stackalloc float[16];    // ESP+0x50
        int depth = LUI_matrixDepth;
        if (depth >= 0x1f)
        {
            hks_luaL_error(L, "Maximum transformation depth exceeded!"u8);
            return;
        }
        LUI_matrixDepth = depth + 1;
        LUI_Matrix_Copy(Mat(LUI_matrixStack(depth)), Mat(LUI_matrixStack(depth + 1)));
        LUI_Matrix_BuildTranslationMatrix(pivotX, pivotY, 0.0f, a);
        LUI_Matrix_Multiply(Mat(LUI_matrixStack(LUI_matrixDepth)), a, b);
        LUI_Matrix_BuildScaleMatrix(scale, scale, 1.0f, a);
        LUI_Matrix_Multiply(b, a, Mat(LUI_matrixStack(LUI_matrixDepth)));
        LUI_Matrix_BuildTranslationMatrix(-pivotX, -pivotY, 0.0f, a);
        LUI_Matrix_Multiply(Mat(LUI_matrixStack(LUI_matrixDepth)), a, b);
        LUI_Matrix_Copy(b, Mat(LUI_matrixStack(LUI_matrixDepth)));
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969a00: LUI::LUIElement_ApplyTransform (prototype 82907bb8; t6mp matched: zoom, scale, yRot, xRot, zRot in
    // that order, each only when its value is non-zero (ucomiss/lahf/test ah,44h/jnp: NaN counts as non-zero, as C#'s
    // != does), pivoting on the centre of the element's pixel rectangle (+0x110..+0x11c)). L in EDI, element in ESI.
    // Axis arguments per the pushes: yRot (0, 1, 0), xRot (1, 0, 0), zRot (0, 0, 1) with the angle negated (xorps
    // 0x80000000).
    // ---------------------------------------------------------------------------
    public static void LUIElement_ApplyTransform(uint element, uint L)
    {
        var m = M;
        float zoom = m.F32(element + HL.LUIElement.zoom);
        if (zoom != 0.0f)
            LUI_Zoom(zoom, L);
        float v = M.F32(element + HL.LUIElement.scale);
        if (v != 0.0f)
        {
            LUIElement_PixelCentre(element, out float cx, out float cy);
            LUI_Scale(v + 1.0f, cx, cy, L);
        }
        v = M.F32(element + HL.LUIElement.yRot);
        if (v != 0.0f)
        {
            LUIElement_PixelCentre(element, out float cx, out float cy);
            LUI_Rotate(v, 0.0f, 1.0f, 0.0f, cx, cy, L);
        }
        v = M.F32(element + HL.LUIElement.xRot);
        if (v != 0.0f)
        {
            LUIElement_PixelCentre(element, out float cx, out float cy);
            LUI_Rotate(v, 1.0f, 0.0f, 0.0f, cx, cy, L);
        }
        v = M.F32(element + HL.LUIElement.zRot);
        if (v != 0.0f)
        {
            LUIElement_PixelCentre(element, out float cx, out float cy);
            LUI_Rotate(-v, 0.0f, 0.0f, 1.0f, cx, cy, L);
        }
    }

    // cy = (pixelBottom - pixelTop) * 0.5 + pixelTop; cx = (pixelRight - pixelLeft) * 0.5 + pixelLeft (00969a00).
    static void LUIElement_PixelCentre(uint element, out float cx, out float cy)
    {
        var m = M;
        float pl = m.F32(element + HL.LUIElement.pixelLeft), pt = m.F32(element + HL.LUIElement.pixelTop);
        float pr = m.F32(element + HL.LUIElement.pixelRight), pb = m.F32(element + HL.LUIElement.pixelBottom);
        cy = (pb - pt) * 0.5f + pt;
        cx = (pr - pl) * 0.5f + pl;
    }

    // ---------------------------------------------------------------------------
    // t6mp 00969c40: LUI::LUIElement_UndoTransform (prototype 82907d28; t6mp matched: pop one matrix level per non-zero
    // value in the reverse order zRot, xRot, yRot, scale, zoom; luaL_error "No transformations to undo!" when the depth
    // is already 0). element in EDX, L in ESI. The depth is kept in a register and stored after each decrement, as
    // retail does.
    // ---------------------------------------------------------------------------
    public static void LUIElement_UndoTransform(uint element, uint L)
    {
        var m = M;
        int depth = LUI_matrixDepth;
        ReadOnlySpan<int> fields = [HL.LUIElement.zRot, HL.LUIElement.xRot, HL.LUIElement.yRot, HL.LUIElement.scale, HL.LUIElement.zoom];
        foreach (int field in fields)
        {
            if (m.F32(element + (uint)field) != 0.0f)
            {
                if (depth <= 0)
                {
                    hks_luaL_error(L, "No transformations to undo!"u8);
                    return;
                }
                LUI_matrixDepth = --depth;
            }
        }
    }

    // ---------------------------------------------------------------------------
    // t6mp 004778d0 / 006faa20 / 00461410: LUI::LUI_SetTableElement / LUI_SetTableNumber / LUI_SetTableBool (prototype
    // 8290e7a0 / 8290e678 / 8290e5e8; matched: push the element's userdata (006c4730), the number (tag 3) or the
    // boolean (tag 1, value != 0), then setfield(-2, key)).
    // ---------------------------------------------------------------------------
    public static void LUI_SetTableElement(ReadOnlySpan<byte> key, uint element, uint L)
    {
        LUI_PutElementOnTopOfStack(element, L);
        hks_setfield(L, -2, key);
    }

    public static void LUI_SetTableNumber(ReadOnlySpan<byte> key, float value, uint L)
    {
        LUI_PushNumber(L, value);
        hks_setfield(L, -2, key);
    }

    public static void LUI_SetTableBool(ReadOnlySpan<byte> key, bool value, uint L)
    {
        LUI_PushBoolean(L, value);
        hks_setfield(L, -2, key);
    }
}
