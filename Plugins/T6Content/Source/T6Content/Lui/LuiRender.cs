using System.Numerics;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// LUI rendering (retail t6mp LUI.obj / LUI_CoD.obj): the element render walk, the stencil path, the rectangle draw
// body and the element render callbacks. C# transcription of the BlackOps2 reconstruction's
// modules/lui_pc/lui_render.cpp (unit S7-RENDER; t6mp addresses in every banner). The text half of that file is in
// LuiRenderText.cs.
//
// Renderer calls go through LuiRenderCmds.cs (the r_rendercmds_lui transcription) into Lui.RenderSink.
// ============================================================================

/// <summary>LUIElementRenderFn (lui.h): (lcn, element, root ELEMENT, alpha, L).</summary>
internal delegate void LUIElementRenderFn(int localClientNum, uint element, uint root, float alpha, uint L);

internal static partial class Lui
{
    // =========================================================================================================
    // LUI_CoD.obj data
    // =========================================================================================================

    /// <summary>t6mp 0342655c: the stencil reference the UI quads are drawn with (LUI_Interface_UseStencil).</summary>
    public static int LUI_CoD_stencilValue_desc;

    // =========================================================================================================
    // Render callback registry (LUIElement +0xe0 holds the t6mp address)
    // =========================================================================================================

    public const uint T6_LUIElement_UIImageRender = 0x009846d0;
    public const uint T6_LUIElement_UITextRender = 0x009847c0;
    public const uint T6_LUIElement_UITextUncachedRender_desc = 0x00984990;

    static readonly Dictionary<uint, (LUIElementRenderFn Fn, string Name)> s_renderCallbacks = new()
    {
        [T6_LUIElement_UIImageRender] = (LUIElement_UIImageRender, nameof(LUIElement_UIImageRender)),
        [T6_LUIElement_UITextRender] = (LUIElement_UITextRender, nameof(LUIElement_UITextRender)),
        [T6_LUIElement_UITextUncachedRender_desc] = (LUIElement_UITextUncachedRender_desc, nameof(LUIElement_UITextUncachedRender_desc)),
        [T6_LUIElement_DashesRender] = (LUIElement_DashesRender, nameof(LUIElement_DashesRender)),
        [T6_LUIElement_BitchinFXRender_desc] = (LUIElement_BitchinFXRender_desc, nameof(LUIElement_BitchinFXRender_desc)),
        [T6_LUIElement_LoadingBarRender_desc] = (LUIElement_LoadingBarRender_desc, nameof(LUIElement_LoadingBarRender_desc)),
        [T6_LUIElement_SafeAreaBoundaryRender_desc] = (LUIElement_SafeAreaBoundaryRender_desc, nameof(LUIElement_SafeAreaBoundaryRender_desc)),
        [T6_LUIElement_PlayerEmblemServerRender_desc] = (LUIElement_PlayerEmblemServerRender_desc, nameof(LUIElement_PlayerEmblemServerRender_desc)),
        [T6_LUIElement_GlobeRender_desc] = (LUIElement_GlobeRender_desc, nameof(LUIElement_GlobeRender_desc)),
    };

    /// <summary>Registers the body of the render callback at t6mp <paramref name="address"/> (HUD element files add
    /// theirs); re-registering the same body is a no-op.</summary>
    public static void LUI_RegisterRenderCallback(uint address, LUIElementRenderFn fn, string name)
    {
        lock (s_renderCallbacks)
        {
            if (s_renderCallbacks.TryGetValue(address, out var existing))
            {
                if (existing.Fn != fn)
                    throw new InvalidOperationException($"render callback t6mp {address:x8} is already {existing.Name}");
                return;
            }
            s_renderCallbacks[address] = (fn, name);
        }
    }

    static LUIElementRenderFn LUI_GetRenderCallback(uint address)
    {
        lock (s_renderCallbacks)
            return s_renderCallbacks.TryGetValue(address, out var e)
                ? e.Fn
                : throw new HksTrapException(address, "LUIElement render callback with no transcribed body");
    }

    // =========================================================================================================
    // Small LUI.obj accessors
    // =========================================================================================================

    // t6mp 006bd580: LUI::LUI_IsRenderingImmediately (the byte 03271536).
    public static bool LUI_IsRenderingImmediately() => LUI_renderImmediately != 0;

    // t6mp 004864b0: LUI::LUI_SetRenderImmediately (writes 03271536).
    public static void LUI_SetRenderImmediately(bool renderImmediately) =>
        LUI_renderImmediately = renderImmediately ? (byte)1 : (byte)0;

    // t6mp 006fc1b0: LUI::LUI_IsStencilEnabled (the byte 03271535).
    public static bool LUI_IsStencilEnabled() => LUI_stencilEnabled != 0;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0066dd50: LUI::LUI_GetStencilDepth (the serial of stencil level depth + offset, offset clamped to <= 0;
    // 0 below level 0).
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_GetStencilDepth(int offset)
    {
        if (offset > 0)
            offset = 0;
        if (offset + LUI_stencilDepth < 0)
            return 0;
        return I(LUI_stencilRect(offset + LUI_stencilDepth), HL.LUIStencilRect.serial);
    }

    // t6mp 00480260: LUI::LUI_GetCurrentMenuTransform (the matrix of the current transform level, 0 at level 0).
    public static uint LUI_GetCurrentMenuTransform() => LUI_matrixDepth != 0 ? LUI_matrixStack(LUI_matrixDepth) : 0;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006058a0: LUI::LUI_ApplyTransformsToPoint (p' = M * (p, 1) with the current transform, rows 0..2, summed
    // in retail's SSE order ((m1*y + m0*x) + m2*z) + m3).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_ApplyTransformsToPoint(ref float x, ref float y, ref float z)
    {
        uint m = LUI_GetCurrentMenuTransform();
        if (m == 0)
            return;
        float px = x, py = y, pz = z;
        float rx = F(m, 4) * py + F(m, 0) * px;
        rx = rx + F(m, 8) * pz;
        rx = rx + F(m, 12);
        float ry = F(m, 20) * py + F(m, 16) * px;
        ry = ry + F(m, 24) * pz;
        ry = ry + F(m, 28);
        float rz = F(m, 36) * py + F(m, 32) * px;
        rz = rz + F(m, 40) * pz;
        rz = rz + F(m, 44);
        x = rx;
        y = ry;
        z = rz;
    }

    // The `v = &xyz[1]; for (i = 4; i; --i) { LUI_ApplyTransformsToPoint(v - 1, v, v + 1); v += 3; }` loop.
    static void LUI_TransformQuad(Span<float> xyz)
    {
        for (int i = 0; i < 12; i += 3)
            LUI_ApplyTransformsToPoint(ref xyz[i], ref xyz[i + 1], ref xyz[i + 2]);
    }

    // The unit-square st every rectangle uses: (0,0) (1,0) (0,1) (1,1).
    static void LUI_UnitSt(Span<float> st)
    {
        st[0] = 0.0f; st[1] = 0.0f; st[2] = 1.0f; st[3] = 0.0f;
        st[4] = 0.0f; st[5] = 1.0f; st[6] = 1.0f; st[7] = 1.0f;
    }

    // The corner layout (x0,y0) (x1,y0) (x0,y1) (x1,y1), z = 0.
    static void LUI_QuadCorners(Span<float> xyz, float x0, float y0, float x1, float y1)
    {
        xyz[0] = x0; xyz[1] = y0; xyz[2] = 0.0f;
        xyz[3] = x1; xyz[4] = y0; xyz[5] = 0.0f;
        xyz[6] = x0; xyz[7] = y1; xyz[8] = 0.0f;
        xyz[9] = x1; xyz[10] = y1; xyz[11] = 0.0f;
    }

    // =========================================================================================================
    // Stencil and scissor
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00450fb0: LUI::LUI_Interface_UseStencil (bool). Outside a UI3D window only: enabling uses the serial of the
    // current level; disabling uses the serial two levels down while stencilling stays enabled, else 0.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_SetLUIStencil_desc(bool enable)
    {
        if ((uint)R_UI3DStack_Top() > 5)
        {
            if (enable)
            {
                LUI_CoD_stencilValue_desc = LUI_GetStencilDepth(0);
                return;
            }
            if (LUI_IsStencilEnabled())
            {
                LUI_CoD_stencilValue_desc = LUI_GetStencilDepth(-2);
                return;
            }
            LUI_CoD_stencilValue_desc = 0;
        }
    }

    // t6mp 0051a6f0 (descriptive): scissoring is used instead of stencil masks inside a UI3D window (top 0..5).
    public static bool R_LUIScissorAvailable_desc() => (uint)R_UI3DStack_Top() < 6;

    // The bracketed R_AddCmdSetScissorValues (00711710) call of LUI::LUI_UseStencil (00968cb0), which passes the
    // level's x0, y0, x1, y1 as they are.
    public static void R_AddLUIScissorCmd_desc(bool enable, int x0, int y0, int x1, int y1) =>
        R_AddCmdSetScissorValues(enable, x0, y0, x1, y1);

    // =========================================================================================================
    // Rectangles
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0042dd00: LUI::LUI_Interface_DrawRectangle (LUIElement *, 8 floats, Material *, lua_State *). A
    // premultiplied-alpha material (gameFlags & 0x1000) gets its colour scaled by alpha. Outside immediate
    // rendering, an element whose cache is valid replays it; otherwise the quad (0,0)-(1,1) st over (x0,y0)-(x1,y1)
    // is transformed by the current menu transform and either drawn now (immediate) or stored as the element's
    // one-quad cache, which is then replayed.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_DrawRectangle_desc(uint element, float x0, float y0, float x1, float y1, float r, float g,
                                              float b, float a, uint material, uint L)
    {
        if ((LUI_Material_GameFlags(material) & 0x1000) != 0)
        {
            r = r * a;
            g = g * a;
            b = b * a;
        }
        uint packed = R_ConvertColorToBytes(r, g, b, a);
        uint cache;
        if (LUI_IsRenderingImmediately())
        {
            cache = 0;
        }
        else
        {
            cache = QuadCache(element);
            if (cache != 0 && QcDirty(cache) == 0)
            {
                LUI_CoD_DrawFromCache(L, cache);
                return;
            }
        }
        Span<float> st = stackalloc float[8];
        Span<float> xyz = stackalloc float[12];
        LUI_UnitSt(st);
        LUI_QuadCorners(xyz, x0, y0, x1, y1);
        LUI_TransformQuad(xyz);
        ReadOnlySpan<uint> color = [packed];
        if (LUI_IsRenderingImmediately())
        {
            R_AddCmdDrawUIQuads(material, 1, xyz, st, color, LUI_CoD_stencilValue_desc);
            return;
        }
        cache = LUI_CoD_CacheQuads(element, L, 1, xyz, st, color, material, 0, cache);
        LUI_CoD_DrawFromCache(L, cache);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 004e4330: LUI::LUI_Interface_DrawStencilRectangle: a white rectangle drawn with the negated serial of the
    // current level (a stencil-writing quad), restoring the stencil value after.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_Interface_DrawStencilRectangle(uint element, float x0, float y0, float x1, float y1, uint L)
    {
        int saved = LUI_CoD_stencilValue_desc;
        LUI_CoD_stencilValue_desc = -LUI_GetStencilDepth(0);
        LUI_DrawRectangle_desc(element, x0, y0, x1, y1, 1.0f, 1.0f, 1.0f, 1.0f, LUI_CoD_whiteMaterial_desc, L);
        LUI_CoD_stencilValue_desc = saved;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096a410: LUI::LUI_DrawStencilRectangle (root element in ESI). Inside a UI3D window the rectangle is mapped
    // from the root's 720-unit global rectangle into the window's viewport. When the current level is not
    // transformed it is clipped to the level below; it becomes the current level's rectangle, and a non-empty one is
    // applied as a scissor (UI3D, as x, y, w, h) or drawn as a stencil mask.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_DrawStencilRectangle(uint element, uint root, float x0, float y0, float x1, float y1, uint L)
    {
        if (R_LUIScissorAvailable_desc())
        {
            int window = R_UI3DStack_Top();
            if ((uint)window <= 5)
            {
                float s = (F(root, HL.LUIElement.bottom) - F(root, HL.LUIElement.top)) * 0.0013888889f;
                float rootLeft = F(root, HL.LUIElement.left), rootTop = F(root, HL.LUIElement.top);
                float gx0 = F(root, HL.LUIElement.globalLeft) * s + rootLeft;
                float gy0 = F(root, HL.LUIElement.globalTop) * s + rootTop;
                float gx1 = F(root, HL.LUIElement.globalRight) * s + rootLeft;
                float gy1 = F(root, HL.LUIElement.globalBottom) * s + rootTop;
                var vp = R_UI3D_ViewportFromTextureWindow(window);
                float sx = (float)vp.Width / (gx1 - gx0);
                float sy = (float)vp.Height / (gy1 - gy0);
                x0 = sx * x0 + (float)vp.X;
                x1 = sx * x1 + (float)vp.X;
                y0 = sy * y0 + (float)vp.Y;
                y1 = sy * y1 + (float)vp.Y;
            }
        }
        if (LUI_stencilDepth > 0 && U8(LUI_stencilRect(LUI_stencilDepth), HL.LUIStencilRect.transformed) == 0)
        {
            uint prev = LUI_stencilRect(LUI_stencilDepth - 1);
            if (F(prev, HL.LUIStencilRect.x0) > x0) x0 = F(prev, HL.LUIStencilRect.x0);
            if (F(prev, HL.LUIStencilRect.y0) > y0) y0 = F(prev, HL.LUIStencilRect.y0);
            if (x1 > F(prev, HL.LUIStencilRect.x1)) x1 = F(prev, HL.LUIStencilRect.x1);
            if (y1 > F(prev, HL.LUIStencilRect.y1)) y1 = F(prev, HL.LUIStencilRect.y1);
        }
        uint cur = LUI_stencilRect(LUI_stencilDepth);
        SetF(cur, HL.LUIStencilRect.x0, x0);
        SetF(cur, HL.LUIStencilRect.y0, y0);
        SetF(cur, HL.LUIStencilRect.x1, x1);
        SetF(cur, HL.LUIStencilRect.y1, y1);
        if (x1 > x0 && y1 > y0)
        {
            if (R_LUIScissorAvailable_desc())
            {
                R_AddCmdSetScissorValues(true, LUI_Cvttss2si(x0), LUI_Cvttss2si(y0), LUI_Cvttss2si(x1 - x0),
                                         LUI_Cvttss2si(y1 - y0));
                return;
            }
            LUI_Interface_DrawStencilRectangle(element, x0, y0, x1, y1, L);
        }
    }

    /// <summary>cvttss2si: truncation; NaN and out-of-range give 0x80000000 (the C (int) cast of retail).</summary>
    public static int LUI_Cvttss2si(float f)
    {
        if (float.IsNaN(f) || f >= 2147483648.0f || f <= -2147483649.0f)
            return int.MinValue;
        return (int)f;
    }

    // =========================================================================================================
    // The render walk
    // =========================================================================================================

    static readonly string[] s_scriptVectorNames =
        ["scriptVector0", "scriptVector1", "scriptVector2", "scriptVector3", "scriptVector4", "scriptVector5"];

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0096b4c0: LUI::LUIElement_Render (LocalClientNum_t, LUIElement *, LUIElement *root, RootUserData *,
    // lua_State *, float). Walks `element` and its next siblings:
    //   * the walk stops (returns) at the first element without flag 1;
    //   * alpha = element alpha * parent alpha; at or below 0.0001 the element and its subtree are skipped;
    //   * the element that is the root's UI3D target (RootUserData +0x9c) pops the UI3D stack; an element with a
    //     UI3D window (+0x10 >= 0) pushes it for its subtree;
    //   * flags 0x20000 << n: scriptVectorN (element +0x58 + 0x10 n) into a shader constant set, sent once;
    //   * the element transform (00969a00), then with flag 4 its stencil rectangle and a new stencil level;
    //   * without a render callback, or when the element's quad cache replayed, the children are walked;
    //     otherwise only the callback runs (and immediate rendering is switched off after it);
    //   * the stencil level is popped, and the transforms undone in retail's inline order zRot, xRot, yRot, scale,
    //     zoom ("No transformations to undo!" when the matrix depth runs out).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_Render(int localClientNum, uint element, uint root, uint rootData, uint L, float alpha)
    {
        for (; element != 0; element = NextSibling(element))
        {
            T6.Content.T6WindowPump.Service();   // a cold first draw of the UI tree is JIT-bound: keep the window answering between elements
            if ((Flags(element) & 1) == 0)
                return;
            float elementAlpha = F(element, HL.LUIElement.alpha) * alpha;
            if (!(elementAlpha > 0.0001f))
                continue;
            int window = I(element, HL.LUIElement.raw010);
            bool hasWindow = window >= 0;
            if (U(rootData, HL.RootUserData.raw9c) == element)
                R_UI3DStack_Pop();
            if (hasWindow)
                R_UI3DStack_Push(window);
            uint flags = Flags(element);
            if ((flags & 0x7e0000) != 0)
            {
                var scs = new ShaderConstantSet();
                R_InitShaderConstantSet(scs);
                for (int n = 0; n < 6; ++n)
                {
                    if ((flags & (0x20000u << n)) != 0)
                    {
                        int idx = R_AllocShaderConstantSet(scs, s_scriptVectorNames[n]);
                        uint v = element + (uint)(HL.LUIElement.shaderVector + n * 0x10);
                        R_SetShaderConstantSetValue(scs, idx, new Vector4(F(v, 0), F(v, 4), F(v, 8), F(v, 12)));
                    }
                }
                R_AddCmdSetShaderConstantSet(scs);
            }
            LUIElement_ApplyTransform(element, L);
            if ((Flags(element) & 4) != 0)
            {
                LUI_DrawStencilRectangle(element, root, F(element, HL.LUIElement.pixelLeft), F(element, HL.LUIElement.pixelTop),
                                         F(element, HL.LUIElement.pixelRight), F(element, HL.LUIElement.pixelBottom), L);
                LUI_stencilEnabled = 1;
                R_SetLUIStencil_desc(true);
                LUI_stencilSerial = LUI_stencilSerial + 1;
                int depth = LUI_stencilDepth + 1;
                LUI_stencilDepth = depth;
                if (depth > 0x20)
                {
                    hks_luaL_error(L, "MAX_STENCIL_DEPTHS reached while rendering UI!"u8);
                }
                else
                {
                    SetI(LUI_stencilRect(depth), HL.LUIStencilRect.serial, LUI_stencilSerial);
                    SetU8(LUI_stencilRect(depth), HL.LUIStencilRect.transformed, 0);
                }
            }
            uint renderFn = U(element, HL.LUIElement.renderCallback);
            if (renderFn == 0 || LUI_Interface_RenderElementIfCached(element, L))
            {
                LUIElement_Render(localClientNum, FirstChild(element), root, rootData, L, elementAlpha);
            }
            else
            {
                LUI_GetRenderCallback(renderFn)(localClientNum, element, root, elementAlpha, L);
                LUI_renderImmediately = 0;
            }
            if ((Flags(element) & 4) != 0)
                LUI_UseStencil(L, false);
            bool undoError = false;
            int matrixDepth = LUI_matrixDepth;
            foreach (int off in s_undoOrder)
            {
                if (F(element, off) != 0.0f)
                {
                    if (matrixDepth <= 0)
                    {
                        undoError = true;
                        break;
                    }
                    matrixDepth = matrixDepth - 1;
                    LUI_matrixDepth = matrixDepth;
                }
            }
            if (undoError)
                hks_luaL_error(L, "No transformations to undo!"u8);
            if (hasWindow)
                R_UI3DStack_Pop();
        }
    }

    // The inline undo order of 0096b4c0: zRot, xRot, yRot, scale, zoom.
    static readonly int[] s_undoOrder =
        [HL.LUIElement.zRot, HL.LUIElement.xRot, HL.LUIElement.yRot, HL.LUIElement.scale, HL.LUIElement.zoom];

    // =========================================================================================================
    // Element render callbacks (LUIElement +0xe0, installed by the setupUI* methods). The walk passes the root
    // element as the third argument; no callback here reads it.
    // =========================================================================================================

    // t6mp 009846d0: LUI::LUIElement_UIImageRender: the pixel rectangle in the element's colour and material.
    public static void LUIElement_UIImageRender(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        LUI_DrawRectangle_desc(element, F(element, HL.LUIElement.pixelLeft), F(element, HL.LUIElement.pixelTop),
                               F(element, HL.LUIElement.pixelRight), F(element, HL.LUIElement.pixelBottom),
                               F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                               F(element, HL.LUIElement.blue), alpha, U(element, HL.LUIElement.material), L);
    }

    // The shared body of 009847c0 / 00984990: the element's text (registry ref +0xfc, pushed with 005a3f50 and
    // converted with lua_tolstring 006a15c0) drawn at the aligned origin (+0x130, +0x134) with the pixel height; an
    // element with alignment 0 does not wrap (max width -1), else it wraps at the pixel width. The text slot stays
    // pushed; the caller pops it.
    static void LUI_UITextRender(int localClientNum, uint element, float alpha, uint L, bool immediate)
    {
        uint top = LUI_PushRegistryRef(L, TextRef(element));
        uint text = top < L_stackBase(L) ? 0 : hks_tolstring(L, top, out _);
        float maxWidth = I(element, HL.LUIElement.alignment) == 0
            ? -1.0f
            : F(element, HL.LUIElement.pixelRight) - F(element, HL.LUIElement.pixelLeft);
        if (immediate)
            LUI_SetRenderImmediately(true);
        LUI_DrawText_desc(localClientNum, element, F(element, HL.LUIElement.textX), F(element, HL.LUIElement.textY),
                          F(element, HL.LUIElement.red), F(element, HL.LUIElement.green), F(element, HL.LUIElement.blue),
                          alpha, CStr(text), U(element, HL.LUIElement.font),
                          F(element, HL.LUIElement.pixelBottom) - F(element, HL.LUIElement.pixelTop), maxWidth,
                          I(element, HL.LUIElement.alignment), L);
        if (immediate)
            LUI_SetRenderImmediately(false);
    }

    // t6mp 009847c0: LUI::LUIElement_UITextRender.
    public static void LUIElement_UITextRender(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        if (TextRef(element) != -2)
        {
            LUI_UITextRender(localClientNum, element, alpha, L, false);
            L_settop(L, L_top(L) - 8);
        }
    }

    // t6mp 00984990 (descriptive; installed by setupUITextUncached 006d5660): the same with immediate rendering
    // switched on around the draw, so the text is never cached.
    public static void LUIElement_UITextUncachedRender_desc(int localClientNum, uint element, uint root, float alpha,
                                                            uint L)
    {
        if (TextRef(element) == -2)
            return;
        LUI_UITextRender(localClientNum, element, alpha, L, true);
        L_settop(L, L_top(L) - 8);
    }
}
