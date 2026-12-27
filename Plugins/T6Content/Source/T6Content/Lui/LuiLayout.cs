using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// LUI layout pass (retail t6mp LUI.obj / LUI_CustomElements.obj): LUI::LUI_Layout and the per-element walk it
// drives. C# transcription of the BlackOps2 reconstruction's modules/lui_pc/lui_layout.cpp (unit S7-ELEMENT-CORE;
// t6mp addresses in every banner).
//
// Coordinates: an element's left/top/right/bottom (+0x14..+0x20) are offsets from anchor points of its parent;
// LUIElement_CalculateGlobalRectangle turns them into the global rectangle (+0x24..+0x30) in a 720-unit-high root
// space; LUIElement_SetDimensions scales that to the root's pixel rectangle (+0x110..+0x11c) and measures the
// element's text.
//
// Element layout / render callbacks (+0xdc / +0xe0) hold the t6mp address of the retail callback, as retail's
// function pointers; the walk resolves them through the callback registry below (an address with no body is a loud
// trap, like HksNatives).
// ============================================================================

/// <summary>LUIElementLayoutFn (lui.h): (lcn, element, root, gameDeltaMs, realDeltaMs, L).</summary>
internal delegate void LUIElementLayoutFn(int localClientNum, uint element, uint root, int gameDeltaMs, int realDeltaMs,
                                          uint L);

internal static partial class Lui
{
    // =========================================================================================================
    // Layout callback registry (LUIElement +0xdc holds the t6mp address)
    // =========================================================================================================

    public const uint T6_LUIElement_DefaultLayout = 0x00630bd0;
    public const uint T6_LUIElement_UITightTextLayout = 0x009848c0;
    public const uint T6_LUIElement_UIImageStreamedLayout = 0x00984750;
    public const uint T6_LUIElement_UIHorizontalListLayout = 0x00984b50;
    public const uint T6_LUIElement_UIVerticalListLayout = 0x00984ea0;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (LUIElementLayoutFn Fn, string Name)> s_layoutCallbacks = new(
        new KeyValuePair<uint, (LUIElementLayoutFn Fn, string Name)>[]
        {
            new(T6_LUIElement_DefaultLayout, (LUIElement_DefaultLayout, nameof(LUIElement_DefaultLayout))),
            new(T6_LUIElement_UITightTextLayout, (LUIElement_UITightTextLayout, nameof(LUIElement_UITightTextLayout))),
            new(T6_LUIElement_UIImageStreamedLayout, (LUIElement_UIImageStreamedLayout, nameof(LUIElement_UIImageStreamedLayout))),
            new(T6_LUIElement_UIHorizontalListLayout, (LUIElement_UIHorizontalListLayout, nameof(LUIElement_UIHorizontalListLayout))),
            new(T6_LUIElement_UIVerticalListLayout, (LUIElement_UIVerticalListLayout, nameof(LUIElement_UIVerticalListLayout))),
            new(T6_LUIElement_SquareTilesLayout, (LUIElement_SquareTilesLayout, nameof(LUIElement_SquareTilesLayout))),
            new(T6_LUIElement_RTSPOIBarLayout, (LUIElement_RTSPOIBarLayout, nameof(LUIElement_RTSPOIBarLayout))),
            new(T6_LUIElement_LoadingStatusTextLayout_desc, (LUIElement_LoadingStatusTextLayout_desc, nameof(LUIElement_LoadingStatusTextLayout_desc))),
            new(T6_LUIElement_GlobeLayout_desc, (LUIElement_GlobeLayout_desc, nameof(LUIElement_GlobeLayout_desc))),
        });

    /// <summary>Registers the body of the layout callback at t6mp <paramref name="address"/> (HUD element files
    /// add theirs); re-registering the same body is a no-op.</summary>
    public static void LUI_RegisterLayoutCallback(uint address, LUIElementLayoutFn fn, string name)
    {
        if (s_layoutCallbacks.TryAdd(address, (fn, name)))
            return;
        if (s_layoutCallbacks.TryGetValue(address, out var existing) && existing.Fn != fn)
            throw new InvalidOperationException($"layout callback t6mp {address:x8} is already {existing.Name}");
    }

    static LUIElementLayoutFn LUI_GetLayoutCallback(uint address) =>
        s_layoutCallbacks.TryGetValue(address, out var e)
            ? e.Fn
            : throw new HksTrapException(address, "LUIElement layout callback with no transcribed body");

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004cac10: LUI::LUI_Interface_MarkCacheDirty (when the element has a quad cache (+0xf4), set its dirty
    // byte (+0x12)).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_Interface_MarkCacheDirty(uint element, uint L)
    {
        uint cache = QuadCache(element);
        if (cache != 0)
            SetU8(cache, HL.LUI_UIQuadCache.dirty, 1);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006c3b10: LUI::LUIElement_CalculateGlobalRectangle (anchors bit 0 left, bit 2 right, bit 1 top, bit 3
    // bottom; a side anchored to the parent's matching edge, both unanchored = offsets from the parent's centre).
    // Writes the global rectangle of `state` from its offsets and element's parent; nothing without a parent. The
    // addition order is the listing's.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CalculateGlobalRectangle(uint element, uint state)
    {
        const int gl = HL.LUIAnimationState.globalLeft, gt = HL.LUIAnimationState.globalTop;
        const int gr = HL.LUIAnimationState.globalRight, gb = HL.LUIAnimationState.globalBottom;
        uint p = Parent(element);
        if (p == 0)
            return;
        uint flags = U(state, HL.LUIAnimationState.flags);
        if ((flags & LUI_ANIM_LEFT_RIGHT) != 0)
        {
            uint a = U(state, HL.LUIAnimationState.anchors);
            float left = F(state, HL.LUIAnimationState.left);
            float right = F(state, HL.LUIAnimationState.right);
            if ((a & 1) != 0)
            {
                SetF(state, gl, F(p, gl) + left);
                if ((a & 4) != 0)
                    SetF(state, gr, F(Parent(element), gr) + F(state, HL.LUIAnimationState.right));
                else
                    SetF(state, gr, F(state, HL.LUIAnimationState.right) + F(Parent(element), gl));
            }
            else if ((a & 4) != 0)
            {
                SetF(state, gr, F(p, gr) + right);
                SetF(state, gl, F(Parent(element), gr) + F(state, HL.LUIAnimationState.left));
            }
            else
            {
                float c = (F(p, gr) - F(p, gl)) * 0.5f + F(p, gl);
                SetF(state, gl, left + c);
                SetF(state, gr, right + c);
            }
        }
        if ((flags & LUI_ANIM_TOP_BOTTOM) != 0)
        {
            uint a = U(state, HL.LUIAnimationState.anchors);
            if ((a & 2) != 0)
            {
                SetF(state, gt, F(Parent(element), gt) + F(state, HL.LUIAnimationState.top));
                if ((a & 8) != 0)
                    SetF(state, gb, F(Parent(element), gb) + F(state, HL.LUIAnimationState.bottom));
                else
                    SetF(state, gb, F(state, HL.LUIAnimationState.bottom) + F(Parent(element), gt));
            }
            else if ((a & 8) != 0)
            {
                SetF(state, gb, F(Parent(element), gb) + F(state, HL.LUIAnimationState.bottom));
                SetF(state, gt, F(Parent(element), gb) + F(state, HL.LUIAnimationState.top));
            }
            else
            {
                float c = 0.0f;
                if (Parent(element) != 0)
                {
                    p = Parent(element);
                    c = (F(p, gb) - F(p, gt)) * 0.5f + F(p, gt);
                }
                SetF(state, gt, F(state, HL.LUIAnimationState.top) + c);
                SetF(state, gb, F(state, HL.LUIAnimationState.bottom) + c);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00527320: LUI::LUIElement_SetDimensions. The root: global rectangle = (0, 0, aspect * 720, 720) with
    // aspect = (right - left) / (bottom - top) of its own bounds. Otherwise pixel = global * s + root origin with
    // s = root height / 720 (00c627f4 = 0.0013888889); an element with text (+0xfc != LUA_NOREF) measures it
    // (0043f5f0: height = global height, max width = global width when alignment is set, else -1) and places the
    // text origin. Last, LUI_Interface_MarkCacheDirty.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_SetDimensions(int localClientNum, uint element, uint root, uint L)
    {
        const int E_gl = HL.LUIElement.globalLeft, E_gt = HL.LUIElement.globalTop;
        const int E_gr = HL.LUIElement.globalRight, E_gb = HL.LUIElement.globalBottom;
        const int E_pl = HL.LUIElement.pixelLeft, E_pt = HL.LUIElement.pixelTop;
        const int E_pr = HL.LUIElement.pixelRight, E_pb = HL.LUIElement.pixelBottom;
        if (element == root)
        {
            float aspect = (F(root, HL.LUIElement.right) - F(root, HL.LUIElement.left)) /
                           (F(root, HL.LUIElement.bottom) - F(root, HL.LUIElement.top));
            SetF(element, E_gl, 0.0f);
            SetF(element, E_gt, 0.0f);
            SetF(element, E_gr, aspect * 720.0f);
            SetF(element, E_gb, 720.0f);
            LUI_Interface_MarkCacheDirty(element, L);
            return;
        }
        float s = (F(root, HL.LUIElement.bottom) - F(root, HL.LUIElement.top)) * 0.0013888889f;
        float rootLeft = F(root, HL.LUIElement.left);
        float rootTop = F(root, HL.LUIElement.top);
        SetF(element, E_pl, F(element, E_gl) * s + rootLeft);
        SetF(element, E_pt, s * F(element, E_gt) + rootTop);
        SetF(element, E_pr, F(element, E_gr) * s + rootLeft);
        SetF(element, E_pb, F(element, E_gb) * s + rootTop);
        if (TextRef(element) != -2)
        {
            uint top = LUI_PushRegistryRef(L, TextRef(element));
            uint text = top >= L_stackBase(L) ? hks_tolstring(L, top, out _) : 0;
            if (text == 0)
            {
                // Diagnostic (O6): an element whose text is nil / not a string: name the element by its box and its ancestors' boxes so the Lua property can be found.
                string Box(uint el) => $"[{F(el, HL.LUIElement.left):0.#},{F(el, HL.LUIElement.top):0.#} {F(el, HL.LUIElement.right):0.#},{F(el, HL.LUIElement.bottom):0.#}]";
                string chain = Box(element);
                uint par = U(element, HL.LUIElement.parent);
                for (int depth = 0; par != 0 && depth < 6; ++depth, par = U(par, HL.LUIElement.parent))
                    chain += " < " + Box(par);
                throw new HksTrapException(0x00733360, $"LUIElement text is nil (setText(nil)): element box {chain}, font {U(element, HL.LUIElement.font):x8}, textRef {TextRef(element)}; the calls before its setText(nil): {(T6.Content.LuiCod.LuiCodCallReport.NilTextOrigins.TryGetValue(element, out string? origin) ? origin : "(unrecorded)")}");
            }
            float maxWidth = I(element, HL.LUIElement.alignment) == 0
                ? -1.0f
                : F(element, E_gr) - F(element, E_gl);
            LUI_GetTextDimensions_desc(localClientNum, CStr(text), U(element, HL.LUIElement.font), F(element, E_gb) - F(element, E_gt),
                                       out float tl, out float tt, out float tr, out float tb, maxWidth);
            SetF(element, HL.LUIElement.textLeft, tl);
            SetF(element, HL.LUIElement.textTop, tt);
            SetF(element, HL.LUIElement.textRight, tr);
            SetF(element, HL.LUIElement.textBottom, tb);
            L_settop(L, L_top(L) - 8);
            uint flags = Flags(element);
            if ((flags & LUI_ANIM_LEFT_RIGHT) != 0)
            {
                uint l = Anchors(element) & 1;
                uint r = (Anchors(element) >> 2) & 1;
                float x;
                if (l == r)
                    x = (F(element, E_pr) + F(element, E_pl)) * 0.5f -
                        (F(element, HL.LUIElement.textRight) - F(element, HL.LUIElement.textLeft)) * s * 0.5f;
                else if (l != 0)
                    x = F(element, E_pl) - s * F(element, HL.LUIElement.textLeft);
                else
                    x = F(element, E_pr) - F(element, HL.LUIElement.textRight) * s;
                SetF(element, HL.LUIElement.textX, x);
            }
            if ((flags & LUI_ANIM_TOP_BOTTOM) != 0)
            {
                uint t = (Anchors(element) >> 1) & 1;
                uint b = (Anchors(element) >> 3) & 1;
                float y;
                if (t == b)
                    y = (F(element, E_pb) + F(element, E_pt)) * 0.5f -
                        (F(element, HL.LUIElement.textBottom) - F(element, HL.LUIElement.textTop)) * s * 0.5f;
                else if (t != 0)
                    y = F(element, HL.LUIElement.textTop) * s + F(element, E_pt);
                else
                    y = F(element, E_pb);
                SetF(element, HL.LUIElement.textY, y);
            }
        }
        LUI_Interface_MarkCacheDirty(element, L);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005b9360: LUI::LUIElement_UpdateLayout (an element whose parent is not layout-cached loses its own cache
    // flag; with an animation running (both states set) compute both states' global rectangles, advance the
    // animation, set dimensions and return false; otherwise, unless cached, compute its own rectangle and
    // dimensions, and return true).
    // ---------------------------------------------------------------------------------------------------------
    public static bool LUIElement_UpdateLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                               int realDeltaMs, uint L)
    {
        uint p = Parent(element);
        if (p != 0 && (Flags(p) & LUI_FLAG_LAYOUT_CACHED) == 0)
            SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
        if (PrevState(element) != 0 && CurState(element) != 0)
        {
            LUIElement_CalculateGlobalRectangle(element, PrevState(element));
            LUIElement_CalculateGlobalRectangle(element, CurState(element));
            LUIElement_CalculateCurrentAnimationState(element, gameDeltaMs, realDeltaMs, L);
            LUIElement_SetDimensions(localClientNum, element, root, L);
            return false;
        }
        if ((Flags(element) & LUI_FLAG_LAYOUT_CACHED) == 0)
        {
            LUIElement_CalculateGlobalRectangle(element, element);
            LUIElement_SetDimensions(localClientNum, element, root, L);
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00630bd0: LUI::LUIElement_DefaultLayout (update, lay the children out, then, unless the element was
    // cached before and lost the flag meanwhile, cache it iff the update was static).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_DefaultLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                int realDeltaMs, uint L)
    {
        uint wasCached = (Flags(element) >> 1) & 1;
        bool isStatic = LUIElement_UpdateLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        LUIElement_Layout(localClientNum, FirstChild(element), root, gameDeltaMs, realDeltaMs, L);
        if (wasCached == 0 || (Flags(element) & LUI_FLAG_LAYOUT_CACHED) != 0)
        {
            if (isStatic)
                SetFlags(element, Flags(element) | LUI_FLAG_LAYOUT_CACHED);
            else
                SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // The +0xe4 call of 004ce840 (descriptive): cb(lcn, element, root, (float)((dword 011d0764 * 720) * view[4]) *
    // 0.0015625, (float)(view[5] * 720) * 0.0020833334, L) with view = 00476cf0(lcn). The reference leaves the two
    // engine values unidentified and fails loudly; so does the port. No frontend element sets +0xe4.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_CallPostLayout_desc(int localClientNum, uint element, uint root, uint L) =>
        throw new HksTrapException(0x004ce8a0, "LUIElement +0xe4 post-layout call is not transcribed yet");

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004ce840: LUI::LUIElement_Layout (for each sibling from `first`: flags |= 1, its layout callback (+0xdc)
    // or LUIElement_DefaultLayout; the +0xe4 call when the local client's mode (0067bc30) is 1 or 2).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_Layout(int localClientNum, uint first, uint root, int gameDeltaMs, int realDeltaMs,
                                         uint L)
    {
        for (uint e = first; e != 0; e = NextSibling(e))
        {
            uint cb = U(e, HL.LUIElement.layoutCallback);
            SetFlags(e, Flags(e) | LUI_FLAG_LAYOUT_VISITED);
            if (cb != 0)
                LUI_GetLayoutCallback(cb)(localClientNum, e, root, gameDeltaMs, realDeltaMs, L);
            else
                LUIElement_DefaultLayout(localClientNum, e, root, gameDeltaMs, realDeltaMs, L);
            int mode = LUI_CoD_GetLocalClientMode_desc(localClientNum);
            if (U(e, HL.LUIElement.postLayoutCallback_desc) != 0 && (mode == 1 || mode == 2))
                LUIElement_CallPostLayout_desc(localClientNum, e, root, L);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006c8c70: LUI::LUI_Layout (the root element (0096dbf0), a scratch table {root = <root userdata>} built
    // with createtable + the pre-hashed "root" string (006b0fd0, hash 0x1d679996) + rawset (0063f5f0), then
    // LUIElement_Layout(lcn, root, root, ...) and the table popped).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_Layout(int localClientNum, ReadOnlySpan<byte> rootName, int gameDeltaMs, int realDeltaMs,
                                  uint L)
    {
        uint root = LUI_GetRootElement(L, rootName);
        LUI_PushRootScratchTable(root, L);
        LUIElement_Layout(localClientNum, root, root, gameDeltaMs, realDeltaMs, L);
        L_settop(L, L_top(L) - 8);
    }

    // createtable(0, 0); push the pre-hashed "root" (006b0fd0, 493328790 = 0x1d679996); push the root element's
    // userdata (006c4730); rawset(top-3, top-2, top-1) (0063f5f0 -> 005977e0); pop the key and value. The shared
    // head of LUI_Layout (006c8c70) and LUI_Render (0054bf10).
    static void LUI_PushRootScratchTable(uint root, uint L)
    {
        hks_createtable(L, 0, 0);
        L_push(L, hksi_obj_newlstringhashed_desc(L, "root"u8, 0x1d679996u));
        LUI_PutElementOnTopOfStack(root, L);
        uint top = L_top(L);
        hksH_set(getobj(top - 24).v, L, getobj(top - 16), getobj(top - 8));
        L_settop(L, L_top(L) - 16);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009848c0: LUI::LUIElement_UITightTextLayout (update; unless cached or without text, fit the free
    // horizontal side to the measured text width (+0x128): left-anchored only -> right = left + textRight;
    // right-anchored only -> left = right - textRight; a change clears the static result; then the children, and
    // the cache flag = the (possibly cleared) static result).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_UITightTextLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                    int realDeltaMs, uint L)
    {
        bool isStatic = LUIElement_UpdateLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        if ((Flags(element) & LUI_FLAG_LAYOUT_CACHED) == 0 && TextRef(element) != -2)
        {
            uint a = Anchors(element);
            bool fitLeft;
            if ((a & 1) != 0)
            {
                if ((a & 4) == 0)
                {
                    float r = F(element, HL.LUIElement.textRight) + F(element, HL.LUIElement.left);
                    if (r != F(element, HL.LUIElement.right))
                    {
                        SetF(element, HL.LUIElement.right, r);
                        isStatic = false;
                    }
                    fitLeft = false;
                }
                else
                {
                    fitLeft = true;
                }
            }
            else
            {
                fitLeft = (a & 4) != 0;
            }
            if (fitLeft && (Anchors(element) & 1) == 0)
            {
                float l = F(element, HL.LUIElement.right) - F(element, HL.LUIElement.textRight);
                if (l != F(element, HL.LUIElement.left))
                {
                    SetF(element, HL.LUIElement.left, l);
                    isStatic = false;
                }
            }
        }
        LUIElement_Layout(localClientNum, FirstChild(element), root, gameDeltaMs, realDeltaMs, L);
        if (isStatic)
            SetFlags(element, Flags(element) | LUI_FLAG_LAYOUT_CACHED);
        else
            SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00984750: LUI::LUIElement_UIImageStreamedLayout (the default layout, then once (word +0xb8 bit 0x8000)
    // the "streamed_image_ready" element event).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_UIImageStreamedLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                        int realDeltaMs, uint L)
    {
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        ushort state = U16(element, HL.LUIElement.streamedImageState);
        if ((state & 0x8000) == 0)
        {
            SetU16(element, HL.LUIElement.streamedImageState, (ushort)(state | 0x8000));
            if (LUI_BeginEventWithElement(element, "streamed_image_ready"u8, L))
                LUI_EndEventWithElement(L);
        }
    }

    // Shared head of the two list layouts (00984b50 / 00984ea0): update the list itself, lay the children out once,
    // and report whether positioning is skipped: no children, or the list and all its children were cached before
    // and still are after the first layout.
    static bool LUI_ListLayoutHead(int localClientNum, uint list, uint root, int gameDeltaMs, int realDeltaMs, uint L,
                                   out bool isStatic)
    {
        isStatic = LUIElement_UpdateLayout(localClientNum, list, root, gameDeltaMs, realDeltaMs, L);
        uint first = FirstChild(list);
        if (first == 0)
            return true;
        bool allCached = false;
        if ((Flags(list) & LUI_FLAG_LAYOUT_CACHED) != 0)
        {
            allCached = true;
            for (uint c = first; c != 0; c = NextSibling(c))
            {
                if ((Flags(c) & LUI_FLAG_LAYOUT_CACHED) == 0)
                {
                    allCached = false;
                    break;
                }
            }
        }
        LUIElement_Layout(localClientNum, first, root, gameDeltaMs, realDeltaMs, L);
        if (allCached)
        {
            uint c = FirstChild(list);
            if (c == 0)
                return true;
            for (; c != 0; c = NextSibling(c))
                if ((Flags(c) & LUI_FLAG_LAYOUT_CACHED) == 0)
                    return false;
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00984ab0: LUI::LUIElement_UIHorizontalList_UpdateChildAnimationState (a state that animates left/right
    // gets its width from its own global rectangle (computed first unless the state is the element itself), else
    // the width argument; then the child's placement).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_UIHorizontalList_UpdateChildAnimationState(uint element, uint state, int alignment,
                                                                      float pos, float width)
    {
        float w;
        if ((U(state, HL.LUIAnimationState.flags) & LUI_ANIM_LEFT_RIGHT) != 0)
        {
            if (state != element)
                LUIElement_CalculateGlobalRectangle(element, state);
            w = F(state, HL.LUIAnimationState.globalRight) - F(state, HL.LUIAnimationState.globalLeft);
        }
        else
        {
            w = width;
        }
        if (alignment == 3)
        {
            float p = -pos;
            uint a = (U(state, HL.LUIAnimationState.anchors) & 0xfffffffe) | 4;
            SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_LEFT_RIGHT);
            SetF(state, HL.LUIAnimationState.left, p - w);
            SetF(state, HL.LUIAnimationState.right, p);
            SetU(state, HL.LUIAnimationState.anchors, a);
            return;
        }
        SetF(state, HL.LUIAnimationState.left, pos);
        SetF(state, HL.LUIAnimationState.right, w + pos);
        if (alignment == 2)
        {
            SetU(state, HL.LUIAnimationState.anchors, U(state, HL.LUIAnimationState.anchors) & 0xfffffffa);
            SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_LEFT_RIGHT);
            return;
        }
        SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_LEFT_RIGHT);
        SetU(state, HL.LUIAnimationState.anchors, (U(state, HL.LUIAnimationState.anchors) & 0xfffffffb) | 1);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00984b50: LUI::LUIElement_UIHorizontalListLayout. Children are placed left to right at pos, then pos =
    // (width + spacing) + pos (spacing = +0xb8 when the list carries flag 0x10000). Alignment (+0xbc) 2 = centred
    // (start at -(sum - spacing) / 2, both anchors cleared), 3 = right to left (right-anchored at -pos), anything
    // else left-anchored from 0. A child without flag 0x40 counts as width 0. The running animation's two states
    // are placed the same way (00984ab0). A moved child loses its cache flag. Then the children are laid out again
    // with zero deltas.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_UIHorizontalListLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                         int realDeltaMs, uint L)
    {
        if (!LUI_ListLayoutHead(localClientNum, element, root, gameDeltaMs, realDeltaMs, L, out bool isStatic))
        {
            float spacing = 0.0f;
            if ((Flags(element) & LUI_ANIM_SPACING) != 0)
                spacing = F(element, HL.LUIElement.spacing);
            float pos = 0.0f;
            if (I(element, HL.LUIElement.alignment) == 2)
            {
                for (uint c = FirstChild(element); c != 0; c = NextSibling(c))
                    pos = pos + ((F(c, HL.LUIElement.globalRight) - F(c, HL.LUIElement.globalLeft)) + spacing);
                pos = (pos - spacing) * -0.5f;
            }
            for (uint c = FirstChild(element); c != 0; c = NextSibling(c))
            {
                uint flags = Flags(c);
                int alignment = I(element, HL.LUIElement.alignment);
                float oldLeft = F(c, HL.LUIElement.left);
                float width = 0.0f;
                float right;
                if ((flags & LUI_ANIM_LEFT_RIGHT) != 0)
                    width = F(c, HL.LUIElement.globalRight) - F(c, HL.LUIElement.globalLeft);
                if (alignment == 3)
                {
                    right = -pos;
                    SetF(c, HL.LUIElement.left, right - width);
                    SetAnchors(c, (Anchors(c) & 0xfffffffe) | 4);
                }
                else
                {
                    SetF(c, HL.LUIElement.left, pos);
                    right = width + pos;
                    if (alignment == 2)
                        SetAnchors(c, Anchors(c) & 0xfffffffa);
                    else
                        SetAnchors(c, (Anchors(c) & 0xfffffffb) | 1);
                }
                SetF(c, HL.LUIElement.right, right);
                SetFlags(c, flags | LUI_ANIM_LEFT_RIGHT);
                if (PrevState(c) != 0)
                    LUIElement_UIHorizontalList_UpdateChildAnimationState(c, PrevState(c), I(element, HL.LUIElement.alignment), pos, width);
                if (CurState(c) != 0)
                    LUIElement_UIHorizontalList_UpdateChildAnimationState(c, CurState(c), I(element, HL.LUIElement.alignment), pos, width);
                if (oldLeft != F(c, HL.LUIElement.left))
                    SetFlags(c, Flags(c) & ~LUI_FLAG_LAYOUT_CACHED);
                pos = (width + spacing) + pos;
            }
            LUIElement_Layout(localClientNum, FirstChild(element), root, 0, 0, L);
        }
        if (isStatic)
            SetFlags(element, Flags(element) | LUI_FLAG_LAYOUT_CACHED);
        else
            SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // t6mp 00984600: the "element or a descendant has focus" test of the vertical list (descriptive; recursive).
    static bool LUIElement_HasFocusRecursive_desc(uint element)
    {
        if ((Flags(element) & LUI_FLAG_IN_FOCUS) != 0)
            return true;
        for (uint c = FirstChild(element); c != 0; c = NextSibling(c))
            if (LUIElement_HasFocusRecursive_desc(c))
                return true;
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00984e00: LUI::LUIElement_UIVerticalList_UpdateChildAnimationState (the vertical twin of 00984ab0 on
    // top/bottom, flag 0x80, alignment 6 = bottom up, 5 = centred).
    // ---------------------------------------------------------------------------------------------------------
    static void LUIElement_UIVerticalList_UpdateChildAnimationState(uint element, uint state, int alignment, float pos,
                                                                    float height)
    {
        float h;
        if ((U(state, HL.LUIAnimationState.flags) & LUI_ANIM_TOP_BOTTOM) != 0)
        {
            if (state != element)
                LUIElement_CalculateGlobalRectangle(element, state);
            h = F(state, HL.LUIAnimationState.globalBottom) - F(state, HL.LUIAnimationState.globalTop);
        }
        else
        {
            h = height;
        }
        if (alignment == 6)
        {
            float p = -pos;
            uint a = (U(state, HL.LUIAnimationState.anchors) & 0xfffffffd) | 8;
            SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_TOP_BOTTOM);
            SetF(state, HL.LUIAnimationState.top, p - h);
            SetF(state, HL.LUIAnimationState.bottom, p);
            SetU(state, HL.LUIAnimationState.anchors, a);
            return;
        }
        SetF(state, HL.LUIAnimationState.top, pos);
        SetF(state, HL.LUIAnimationState.bottom, h + pos);
        if (alignment == 5)
        {
            SetU(state, HL.LUIAnimationState.anchors, U(state, HL.LUIAnimationState.anchors) & 0xfffffff5);
            SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_TOP_BOTTOM);
            return;
        }
        SetU(state, HL.LUIAnimationState.flags, U(state, HL.LUIAnimationState.flags) | LUI_ANIM_TOP_BOTTOM);
        SetU(state, HL.LUIAnimationState.anchors, (U(state, HL.LUIAnimationState.anchors) & 0xfffffff7) | 2);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00984ea0: LUI::LUIElement_UIVerticalListLayout. Children stack top to bottom; a child with no height
    // adds no spacing. Alignment (+0xbc):
    //   0 or 4: a scrolling list. pos starts at the first child's top offset; the first child that has focus
    //     (itself or a descendant, 00984600) scrolls to the list's centre, unless the local client's mode
    //     (0067bc30) is 1 and the setup byte (+0xb8) is 0. pos is then clamped: 0 when everything fits or pos > 0,
    //     h - total when pos < 0 and h - total > pos. The scroll handle (size = h * h / total capped at h;
    //     position = (h - size) * pos / (h - total), 0 when h == total) is kept in +0x130 / +0x134 and, when it
    //     changes, the ROOT element gets a "list_scroll" event with list, scrollHandlePosition, scrollHandleSize,
    //     noScroll (size == h) and immediate = true (fields through LUI_luaVM, the event through L, as retail).
    //   5: centred; 6: bottom up; anything else top-anchored from 0.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_UIVerticalListLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                       int realDeltaMs, uint L)
    {
        if (!LUI_ListLayoutHead(localClientNum, element, root, gameDeltaMs, realDeltaMs, L, out bool isStatic))
        {
            float pos = 0.0f;
            float spacing = 0.0f;
            if ((Flags(element) & LUI_ANIM_SPACING) != 0)
                spacing = F(element, HL.LUIElement.spacing);
            int alignment = I(element, HL.LUIElement.alignment);
            if (alignment == 4 || alignment == 0)
            {
                float h = F(element, HL.LUIElement.globalBottom) - F(element, HL.LUIElement.globalTop);
                float total = 0.0f;
                uint found = 0;
                uint c = FirstChild(element);
                if (c != 0)
                {
                    pos = F(c, HL.LUIElement.top);
                    for (;;)
                    {
                        if (found == 0)
                        {
                            bool focused = (Flags(c) & LUI_FLAG_IN_FOCUS) != 0;
                            if (!focused)
                            {
                                for (uint g = FirstChild(c); g != 0; g = NextSibling(g))
                                {
                                    if (LUIElement_HasFocusRecursive_desc(g))
                                    {
                                        focused = true;
                                        break;
                                    }
                                }
                            }
                            if (focused)
                            {
                                byte keep = U8(element, HL.LUIElement.verticalListFlag);
                                if (!(LUI_CoD_GetLocalClientMode_desc(localClientNum) == 1 && keep == 0))
                                    pos = h * 0.5f - ((F(c, HL.LUIElement.globalBottom) - F(c, HL.LUIElement.globalTop)) * 0.5f + total);
                                found = c;
                            }
                        }
                        float ch = F(c, HL.LUIElement.globalBottom) - F(c, HL.LUIElement.globalTop);
                        c = NextSibling(c);
                        total = ch + total;
                        if (c == 0)
                            break;
                        if (ch > 0.0f)
                            total = total + spacing;
                    }
                }
                float d = h - total;
                if (h >= total || pos > 0.0f)
                    pos = 0.0f;
                else if (0.0f > pos && d > pos)
                    pos = d;
                float size = h * h / total;
                if (size - h >= 0.0f)
                    size = h;
                float scroll = d == 0.0f ? 0.0f : (h - size) * pos / d;
                if (scroll != F(element, HL.LUIElement.textX) || size != F(element, HL.LUIElement.textY))
                {
                    SetF(element, HL.LUIElement.textX, scroll);
                    SetF(element, HL.LUIElement.textY, size);
                    if (LUI_BeginEventWithElement(root, "list_scroll"u8, L))
                    {
                        LUI_SetTableElement("list"u8, element, LUI_luaVM);
                        LUI_SetTableNumber("scrollHandlePosition"u8, scroll, LUI_luaVM);
                        LUI_SetTableNumber("scrollHandleSize"u8, size, LUI_luaVM);
                        if (size == h)
                            LUI_SetTableBool("noScroll"u8, true, LUI_luaVM);
                        LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
                        LUI_EndEventWithElement(L);
                    }
                }
            }
            else if (alignment == 5)
            {
                for (uint c = FirstChild(element); c != 0; c = NextSibling(c))
                    pos = pos + ((F(c, HL.LUIElement.globalBottom) - F(c, HL.LUIElement.globalTop)) + spacing);
                pos = (pos - spacing) * -0.5f;
            }
            for (uint c = FirstChild(element); c != 0; c = NextSibling(c))
            {
                uint flags = Flags(c);
                int align = I(element, HL.LUIElement.alignment);
                float oldTop = F(c, HL.LUIElement.top);
                float ch = 0.0f;
                float bottom;
                if ((flags & LUI_ANIM_TOP_BOTTOM) != 0)
                    ch = F(c, HL.LUIElement.globalBottom) - F(c, HL.LUIElement.globalTop);
                if (align == 6)
                {
                    bottom = -pos;
                    SetF(c, HL.LUIElement.top, bottom - ch);
                    SetAnchors(c, (Anchors(c) & 0xfffffffd) | 8);
                }
                else
                {
                    SetF(c, HL.LUIElement.top, pos);
                    bottom = ch + pos;
                    if (align == 5)
                        SetAnchors(c, Anchors(c) & 0xfffffff5);
                    else
                        SetAnchors(c, (Anchors(c) & 0xfffffff7) | 2);
                }
                SetF(c, HL.LUIElement.bottom, bottom);
                SetFlags(c, flags | LUI_ANIM_TOP_BOTTOM);
                if (PrevState(c) != 0)
                    LUIElement_UIVerticalList_UpdateChildAnimationState(c, PrevState(c), I(element, HL.LUIElement.alignment), pos, ch);
                if (CurState(c) != 0)
                    LUIElement_UIVerticalList_UpdateChildAnimationState(c, CurState(c), I(element, HL.LUIElement.alignment), pos, ch);
                if (oldTop != F(c, HL.LUIElement.top))
                    SetFlags(c, Flags(c) & ~LUI_FLAG_LAYOUT_CACHED);
                if (ch > 0.0f)
                    pos = (ch + spacing) + pos;
            }
            LUIElement_Layout(localClientNum, FirstChild(element), root, 0, 0, L);
        }
        if (isStatic)
            SetFlags(element, Flags(element) | LUI_FLAG_LAYOUT_CACHED);
        else
            SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
    }

    // =========================================================================================================
    // VM helpers shared by the layout / render transcriptions
    // =========================================================================================================

    /// <summary>The registry table (L-&gt;l_G-&gt;registry.v.tbl).</summary>
    static uint LUI_RegistryTable(uint L) => HksVm.Current.Memory.U32(L_G(L) + HL.global_State.registry + HL.HksObject.v);

    /// <summary>
    /// `top[0] = hksH_getint(L->l_G->registry.v.tbl, ref); L->top = top + 1` (005a3f50 on the registry): pushes
    /// registry[ref] and returns the slot's address (the caller tests it against base and pops it).
    /// </summary>
    static uint LUI_PushRegistryRef(uint L, int reference)
    {
        uint top = L_top(L);
        setobj(top, hksH_getint(LUI_RegistryTable(L), (uint)reference));
        L_settop(L, top + 8);
        return top;
    }
}
