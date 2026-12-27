using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The frontend custom element types of the UIElement method table (t6mp 00c8dba0; retail LUI_CustomElements.obj):
// their setup* methods and the layout / render callbacks those install. C# transcription of the BlackOps2
// reconstruction's modules/lui_pc/lui_element_frontend_extra.cpp (unit S7-ELEMENT-HUD) plus the MP globe of
// lui_element_hud.cpp (setupGlobe, entry 64, which ui_mp/t6/main.lua uses on the frontend). t6mp addresses in every
// banner.
//
// Custom elements reuse element storage the generic element does not need:
//   +0x68 / +0x6c  shaderVector[1][0..1]  (square tiles: the tile counts)
//   +0xa8          shaderVector[5][0]      (bitchin FX: the effect material)
//   +0xb8 .. +0xbb spacing / the setup arguments (bytes or words, per type)
// The setup methods are HavokScript C functions registered at their t6mp addresses (LUI_RegisterFrontendExtraNatives);
// the callbacks they store are t6mp addresses resolved by the layout / render registries.
// ============================================================================

internal static partial class Lui
{
    // ---- the callbacks (element +0xdc / +0xe0) ----------------------------------------------------------------
    public const uint T6_LUIElement_SquareTilesLayout = 0x00985a40;
    public const uint T6_LUIElement_RTSPOIBarLayout = 0x0098d920;
    public const uint T6_LUIElement_LoadingStatusTextLayout_desc = 0x00996050;
    public const uint T6_LUIElement_GlobeLayout_desc = 0x009858f0;
    public const uint T6_LUIElement_DashesRender = 0x0098c5c0;
    public const uint T6_LUIElement_BitchinFXRender_desc = 0x00984640;
    public const uint T6_LUIElement_LoadingBarRender_desc = 0x00996090;
    public const uint T6_LUIElement_SafeAreaBoundaryRender_desc = 0x009856c0;
    public const uint T6_LUIElement_PlayerEmblemServerRender_desc = 0x009866f0;
    public const uint T6_LUIElement_GlobeRender_desc = 0x009859b0;

    // ---- the UIElement methods (HavokScript C functions) --------------------------------------------------------
    public const uint T6_LUI_LuaCall_LUIElement_SetupPlayerEmblemServer_desc = 0x006d05a0;   // entry "setupPlayerEmblemServer"
    public const uint T6_LUI_LuaCall_LUIElement_SetupDashes_desc = 0x00440610;               // entry 89
    public const uint T6_LUI_LuaCall_LUIElement_SetupTiles_desc = 0x006e4770;                // entry 65
    public const uint T6_LUI_LuaCall_LUIElement_SetTileHorizontally_desc = 0x005fbc30;       // entry 66 (and 74)
    public const uint T6_LUI_LuaCall_LUIElement_SetTileVertically_desc = 0x00590f20;         // entry 67 (and 75)
    public const uint T6_LUI_LuaCall_LUIElement_SetupBitchinFX_desc = 0x004b85a0;            // entry 52
    public const uint T6_LUI_LuaCall_LUIElement_SetupRTSPOIBar_desc = 0x00503fe0;            // entry 78
    public const uint T6_LUI_LuaCall_LUIElement_SetupLoadingBar_desc = 0x006b3ff0;           // entry 122
    public const uint T6_LUI_LuaCall_LUIElement_SetupLoadingStatusText_desc = 0x00413260;    // entry 121
    public const uint T6_LUI_LuaCall_LUIElement_SetupSafeAreaBoundary_desc = 0x00480520;     // entry 128
    public const uint T6_LUI_LuaCall_LUIElement_SetupGlobe_desc = 0x004f2cd0;                // entry 64

    /// <summary>
    /// Registers the HavokScript C functions of LUI part 2 at their t6mp addresses (HksNatives): the frontend custom
    /// element setup methods of this file and "UIQuadCache".__gc (0096e2f0, which LUI_CoD_Init stores in the
    /// metatable). Idempotent; the LUI host calls it before LUI_Init.
    /// </summary>
    public static void LUI_RegisterPart2Natives()
    {
        HksNatives.Register(T6_LUI_CoD_LuaCall_QuadCache_GC, LUI_CoD_LuaCall_QuadCache_GC, nameof(LUI_CoD_LuaCall_QuadCache_GC));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupPlayerEmblemServer_desc, LUI_LuaCall_LUIElement_SetupPlayerEmblemServer_desc, nameof(LUI_LuaCall_LUIElement_SetupPlayerEmblemServer_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupDashes_desc, LUI_LuaCall_LUIElement_SetupDashes_desc, nameof(LUI_LuaCall_LUIElement_SetupDashes_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupTiles_desc, LUI_LuaCall_LUIElement_SetupTiles_desc, nameof(LUI_LuaCall_LUIElement_SetupTiles_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetTileHorizontally_desc, LUI_LuaCall_LUIElement_SetTileHorizontally_desc, nameof(LUI_LuaCall_LUIElement_SetTileHorizontally_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetTileVertically_desc, LUI_LuaCall_LUIElement_SetTileVertically_desc, nameof(LUI_LuaCall_LUIElement_SetTileVertically_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupBitchinFX_desc, LUI_LuaCall_LUIElement_SetupBitchinFX_desc, nameof(LUI_LuaCall_LUIElement_SetupBitchinFX_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupRTSPOIBar_desc, LUI_LuaCall_LUIElement_SetupRTSPOIBar_desc, nameof(LUI_LuaCall_LUIElement_SetupRTSPOIBar_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupLoadingBar_desc, LUI_LuaCall_LUIElement_SetupLoadingBar_desc, nameof(LUI_LuaCall_LUIElement_SetupLoadingBar_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupLoadingStatusText_desc, LUI_LuaCall_LUIElement_SetupLoadingStatusText_desc, nameof(LUI_LuaCall_LUIElement_SetupLoadingStatusText_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupSafeAreaBoundary_desc, LUI_LuaCall_LUIElement_SetupSafeAreaBoundary_desc, nameof(LUI_LuaCall_LUIElement_SetupSafeAreaBoundary_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupGlobe_desc, LUI_LuaCall_LUIElement_SetupGlobe_desc, nameof(LUI_LuaCall_LUIElement_SetupGlobe_desc));
        LUI_RegisterVoiceMeterNatives();
    }

    // =========================================================================================================
    // Shared helpers (LUI.obj / LUI_CustomElements.obj)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00694f40: LUI::LUI_UnitsToProjectedUnits (s = (root->bottom - root->top) * 0.0013888889, each x scaled by
    // s plus root->left, each y by s plus root->top; returns s).
    // ---------------------------------------------------------------------------------------------------------
    public static float LUI_UnitsToProjectedUnits(float x0, float y0, float x1, float y1, uint root, out float outX0,
                                                  out float outY0, out float outX1, out float outY1)
    {
        float s = (F(root, HL.LUIElement.bottom) - F(root, HL.LUIElement.top)) * 0.0013888889f;
        float left = F(root, HL.LUIElement.left), top = F(root, HL.LUIElement.top);
        outX0 = s * x0 + left;
        outY0 = s * y0 + top;
        outX1 = s * x1 + left;
        outY1 = s * y1 + top;
        return s;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009866f0 (RECOVERY FIX in the reference): the player-emblem-server render. Reads the client number from
    // element +0xb8, projects the global rectangle through the root and forwards it and the element RGBA to
    // UI_DrawPlayerEmblemServerLUI (t6mp 0048eca0).
    //
    // 0048eca0 builds the quad of the rectangle (005a78d0), then asks the emblem cache for the material of the
    // client's xuid (cg.bgs.clientinfo[client] +0x78): 00535ea0(-1, xuid, NULL). That lookup returns NULL at once for
    // an xuid of 0 (00535eb9: a bot, or a local player without a platform user), and 0048eca0 then draws nothing.
    // For a real xuid it finds or requests the player's emblem (0069d3b0, 00548050: the emblem downloaded from the
    // online file share and composited from its layers): there is no such cache or compositor here, a loud trap.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_PlayerEmblemServerRender_desc(int localClientNum, uint element, uint root, float alpha,
                                                                uint L)
    {
        LUI_UnitsToProjectedUnits(F(element, HL.LUIElement.globalLeft), F(element, HL.LUIElement.globalTop),
                                  F(element, HL.LUIElement.globalRight), F(element, HL.LUIElement.globalBottom), root,
                                  out _, out _, out _, out _);
        UI_DrawPlayerEmblemServerLUI(T6.Content.LuiCod.LuiCodEngine.Current.cgArray, I(element, 0xb8));
    }

    /// <summary>t6mp 0048eca0 after its quad: the emblem material of the client's xuid, nothing for xuid 0.</summary>
    internal static void UI_DrawPlayerEmblemServerLUI(T6.Content.LuiCod.LuiCodCgame? cgame, int client)
    {
        var cg = cgame ?? throw new HksTrapException(0x0048ecbc, "UI_DrawPlayerEmblemServerLUI: cgArray is NULL");
        if ((uint)client >= (uint)cg.clientinfo.Length)
            throw new HksTrapException(0x0048ed3b, $"UI_DrawPlayerEmblemServerLUI: client {client} (retail indexes clientinfo unchecked)");
        if (cg.clientinfo[client].xuid == 0)
            return;
        throw new HksTrapException(0x0069d3b0, $"UI_DrawPlayerEmblemServerLUI: client {client} has xuid {cg.clientinfo[client].xuid:x}: " +
            "the player emblem cache (0069d3b0), its file share request (00548050) and the emblem compositor are not ported");
    }

    // t6mp 006d05a0 (RECOVERY FIX in the reference): setupPlayerEmblemServer: (int)argument 2 (0 when absent) into
    // +0xb8, the render 009866f0.
    public static int LUI_LuaCall_LUIElement_SetupPlayerEmblemServer_desc(uint L)
    {
        uint element = LUI_ToElement(L, 1);
        uint arg = LUI_ArgObj(L, 2);
        SetI(element, 0xb8, arg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg))) : 0);
        SetU(element, HL.LUIElement.renderCallback, T6_LUIElement_PlayerEmblemServerRender_desc);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005c9a30: LUI::LUI_CustomDrawRect (a 720-unit rectangle projected through the root (00694f40), then
    // LUI_Interface_DrawRectangle (0042dd00) bracketed by LUI_SetRenderImmediately(1) / (0)).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUI_CustomDrawRect(uint element, uint root, float x0, float y0, float x1, float y1, float r,
                                          float g, float b, float a, uint material, uint L)
    {
        LUI_UnitsToProjectedUnits(x0, y0, x1, y1, root, out float px0, out float py0, out float px1, out float py1);
        LUI_SetRenderImmediately(true);
        LUI_DrawRectangle_desc(element, px0, py0, px1, py1, r, g, b, a, material, L);
        LUI_SetRenderImmediately(false);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00623160: LUI::LUI_LUIElement_SetText (unref the old text (+0xfc) unless LUA_NOREF, push the string (or
    // nil), luaL_ref it into the registry, clear the layout-cached flag, store the ref; returns 0).
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_LUIElement_SetText(uint element, ReadOnlySpan<byte> text, uint L)
    {
        if (TextRef(element) != -2)
            hksi_luaL_unref(L, HKS_REGISTRYINDEX, TextRef(element));
        LUI_PushStringOrNil(L, text);
        int reference = hksi_luaL_ref(L, HKS_REGISTRYINDEX);
        SetFlags(element, Flags(element) & ~LUI_FLAG_LAYOUT_CACHED);
        SetI(element, HL.LUIElement.textRef, reference);
        return 0;
    }

    // =========================================================================================================
    // Dashes (setupDashes, entry 89)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0098c530: LUI::LUIElement_Dashes_Getmaterial (the four Material_RegisterHandle calls in this order).
    //   delta >= 0: index < filled -> blue; index < filled + delta -> green; else outline.
    //   delta <  0: index < filled + delta -> blue; index < filled -> red; else outline.
    // ---------------------------------------------------------------------------------------------------------
    static uint LUIElement_Dashes_Getmaterial(int index, int filled, int delta)
    {
        uint outline = LUI_Material_RegisterHandle_desc("menu_mp_pip_outline"u8);
        uint blue = LUI_Material_RegisterHandle_desc("menu_mp_pip_blue"u8);
        uint green = LUI_Material_RegisterHandle_desc("menu_mp_pip_green"u8);
        uint result = LUI_Material_RegisterHandle_desc("menu_mp_pip_red"u8);
        if (delta >= 0)
        {
            if (index < filled)
                return blue;
            result = green;
            filled = filled + delta;
        }
        else if (index < filled + delta)
        {
            return blue;
        }
        if (index >= filled)
            return outline;
        return result;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0098c5c0: LUI::LUIElement_DashesRender: signed bytes +0xb8 count, +0xb9 filled, +0xba delta, +0xbb spacing.
    // Every dash is the element's full global width wide; after each, x advances by (x + width) - spacing. A dash
    // with a material is projected (00694f40) and drawn immediately with the element colour and element alpha *
    // alpha.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_DashesRender(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        int count = I8(element, 0xb8);
        int filled = I8(element, 0xb9);
        int delta = I8(element, 0xba);
        int spacingBytes = I8(element, 0xbb);
        float x = F(element, HL.LUIElement.globalLeft);
        float width = F(element, HL.LUIElement.globalRight) - x;
        float top = F(element, HL.LUIElement.globalTop);
        float height = F(element, HL.LUIElement.globalBottom) - top;
        if (count <= 0)
            return;
        float spacing = (float)spacingBytes;
        for (int i = 0; i < count; ++i)
        {
            uint material = LUIElement_Dashes_Getmaterial(i, filled, delta);
            if (material != 0)
            {
                float r = F(element, HL.LUIElement.red);
                float g = F(element, HL.LUIElement.green);
                float b = F(element, HL.LUIElement.blue);
                float a = F(element, HL.LUIElement.alpha) * alpha;
                LUI_UnitsToProjectedUnits(x, top, x + width, top + height, root, out float px0, out float py0,
                                          out float px1, out float py1);
                LUI_SetRenderImmediately(true);
                LUI_DrawRectangle_desc(element, px0, py0, px1, py1, r, g, b, a, material, L);
                LUI_SetRenderImmediately(false);
            }
            x = (x + width) - spacing;
        }
    }

    // t6mp 00440610: setupDashes (the render callback, then arguments 2..5 truncated (00a74ee0) into the bytes
    // +0xb8..+0xbb, 0 when absent).
    public static int LUI_LuaCall_LUIElement_SetupDashes_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_DashesRender);
        for (int i = 0; i < 4; ++i)
        {
            uint o = LUI_ArgObj(L, 2 + i);
            SetU8(e, 0xb8 + i, o != 0 ? (byte)(sbyte)LUI_ftol2(hks_tonumber_obj(L, getobj(o))) : (byte)0);
        }
        return 0;
    }

    // =========================================================================================================
    // Square tiles (setupTiles, entry 65; setTileHorizontally / setTileVertically, entries 66 / 67)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00985a40: LUI::LUIElement_SquareTilesLayout: the default layout, then, unless the element was cached
    // before and still is, the tile counts in shaderVector[1] (+0x68 / +0x6c): the global width (resp. height) over
    // the tile size word +0xb8 when bit 0 (resp. 1) of +0xba is set, else 1.0; flag 0x40000 set, the cached flag
    // cleared.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_SquareTilesLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                    int realDeltaMs, uint L)
    {
        uint wasCached = Flags(element) >> 1;
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        if ((wasCached & 1) != 0 && ((Flags(element) >> 1) & 1) != 0)
            return;
        float tilesY = 1.0f;
        const int sv1 = HL.LUIElement.shaderVector + 0x10;
        if ((U16(element, 0xba) & 1) != 0)
            SetF(element, sv1, (F(element, HL.LUIElement.globalRight) - F(element, HL.LUIElement.globalLeft)) /
                               (float)I16(element, 0xb8));
        else
            SetF(element, sv1, 1.0f);
        if ((U16(element, 0xba) & 2) != 0)
            tilesY = (F(element, HL.LUIElement.globalBottom) - F(element, HL.LUIElement.globalTop)) / (float)I16(element, 0xb8);
        SetF(element, sv1 + 4, tilesY);
        SetFlags(element, (Flags(element) & ~LUI_FLAG_LAYOUT_CACHED) | 0x40000);
    }

    // t6mp 006e4770: setupTiles (the square-tiles layout and the UIImage render, argument 2 as a float (0.0 when
    // absent), +0xba |= 3, then the tile size cvttss2si into the word +0xb8).
    public static int LUI_LuaCall_LUIElement_SetupTiles_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_SquareTilesLayout);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_UIImageRender);
        float size = LUI_ArgNumber(L, 2);
        SetU16(e, 0xba, (ushort)(U16(e, 0xba) | 3));
        SetU16(e, 0xb8, (ushort)(short)hks_ftoi_trunc(size));
        return 0;
    }

    // t6mp 005fbc30: setTileHorizontally, also the body of setEntityContainerScale (entry 74, folded): bit 0 of the
    // word +0xba set when argument 2 is present and truthy, else cleared.
    public static int LUI_LuaCall_LUIElement_SetTileHorizontally_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        if (LUI_ObjTruthy(LUI_ArgObj(L, 2)))
            SetU16(e, 0xba, (ushort)(U16(e, 0xba) | 1));
        else
            SetU16(e, 0xba, (ushort)(U16(e, 0xba) & 0xfffe));
        return 0;
    }

    // t6mp 00590f20: setTileVertically, also the body of setEntityContainerScaleClamp (entry 75, folded): bit 1 of
    // the word +0xba from the truthiness of argument 2.
    public static int LUI_LuaCall_LUIElement_SetTileVertically_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        if (LUI_ObjTruthy(LUI_ArgObj(L, 2)))
            SetU16(e, 0xba, (ushort)(U16(e, 0xba) | 2));
        else
            SetU16(e, 0xba, (ushort)(U16(e, 0xba) & 0xfffd));
        return 0;
    }

    // =========================================================================================================
    // Bitchin FX (setupBitchinFX, entry 52) and the RTS POI bar (setupRTSPOIBar, entry 78)
    // =========================================================================================================

    // t6mp 0098d920: LUI::LUIElement_RTSPOIBarLayout (one `jmp LUIElement_DefaultLayout`; setupBitchinFX installs it
    // too).
    public static void LUIElement_RTSPOIBarLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                  int realDeltaMs, uint L) =>
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 006fcb70 (descriptive): one quad (x0,y0)-(x1,y1) with st (0,0)-(1,1) drawn immediately with `material` and
    // `replacement`'s image. A premultiplied material (gameFlags & 0x1000) scales r, g, b by a; each corner goes
    // through LUI_ApplyTransformsToPoint; the current stencil value. No quad cache. The element is not read.
    // ---------------------------------------------------------------------------------------------------------
    static void LUI_DrawRectangleReplaceImage_desc(uint element, float x0, float y0, float x1, float y1, float r,
                                                   float g, float b, float a, uint material, uint replacement)
    {
        if ((LUI_Material_GameFlags(material) & 0x1000) != 0)
        {
            r = r * a;
            g = g * a;
            b = b * a;
        }
        uint packed = R_ConvertColorToBytes(r, g, b, a);
        Span<float> st = stackalloc float[8];
        Span<float> xyz = stackalloc float[12];
        LUI_UnitSt(st);
        LUI_QuadCorners(xyz, x0, y0, x1, y1);
        LUI_TransformQuad(xyz);
        int stencil = LUI_CoD_stencilValue_desc;
        R_AddCmdDrawUIQuadsReplaceImage(material, replacement, 1, xyz, st, [packed], stencil);
    }

    // t6mp 00984640 (descriptive): the bitchin FX render: the pixel rectangle, the element colour and the render
    // alpha as passed (NOT multiplied by the element alpha), the effect material from +0xa8 and the element material
    // as the replacement image.
    public static void LUIElement_BitchinFXRender_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        LUI_DrawRectangleReplaceImage_desc(element, F(element, HL.LUIElement.pixelLeft), F(element, HL.LUIElement.pixelTop),
                                           F(element, HL.LUIElement.pixelRight), F(element, HL.LUIElement.pixelBottom),
                                           F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                                           F(element, HL.LUIElement.blue), alpha, U(element, 0xa8),
                                           U(element, HL.LUIElement.material));
    }

    // t6mp 004b85a0: setupBitchinFX (argument 2 as a material pointer (full userdata -> payload + 0x10, light userdata
    // -> the pointer, anything else or absent -> 0) into +0xa8, the layout 0098d920 and the render 00984640).
    public static int LUI_LuaCall_LUIElement_SetupBitchinFX_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint o = LUI_ArgObj(L, 2);
        SetU(e, 0xa8, o != 0 ? LUI_ObjPointer(o) : 0);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_RTSPOIBarLayout);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_BitchinFXRender_desc);
        return 0;
    }

    // t6mp 00503fe0: setupRTSPOIBar ((int)argument 2 (00a74ee0, 0 when absent) into the dword +0xb8, the layout
    // 0098d920, the UIImage render 009846d0).
    public static int LUI_LuaCall_LUIElement_SetupRTSPOIBar_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint o = LUI_ArgObj(L, 2);
        SetI(e, 0xb8, o != 0 ? LUI_ftol2(hks_tonumber_obj(L, getobj(o))) : 0);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_RTSPOIBarLayout);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_UIImageRender);
        return 0;
    }

    // =========================================================================================================
    // Loading screen: setupLoadingBar (entry 122), setupLoadingStatusText (121)
    // =========================================================================================================

    /// <summary>t6mp 0293ed94 (descriptive): read by 00897be0 only; no writer in t6mp's static image (UNRESOLVED
    /// whether something writes it through a base pointer). 0 = the zone fraction drives the bar.</summary>
    public static float s_loadingBarDone_desc;

    /// <summary>t6mp 0293ed98 (descriptive): the smoothed fraction 00897be0 keeps.</summary>
    public static float s_loadingBarFraction_desc;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00897be0 (descriptive; 00549ae0 jumps to it): the loading bar fraction. 1.0 when 0293ed94 != 0; otherwise
    // the zone load fraction (007057b0 = DB_GetLoadedFraction) becomes the stored value, and the result is new * 0.4
    // + min(previous, new) * 0.6 on x87 (double, rounded to float on return).
    // ---------------------------------------------------------------------------------------------------------
    public static float UI_GetLoadingBarFraction_desc()
    {
        if (s_loadingBarDone_desc != 0.0f)
            return 1.0f;
        float previous = s_loadingBarFraction_desc;
        float current = RequireRenderHost().DB_GetLoadedFraction();
        s_loadingBarFraction_desc = current;
        if (previous > s_loadingBarFraction_desc)
            previous = s_loadingBarFraction_desc;
        return (float)((double)current * (double)0.4f + (double)previous * (double)0.6f);
    }

    // t6mp 00996090 (descriptive): the loading bar render: from the global left edge, frac * global width wide, full
    // height, element colour, element alpha * alpha, the element material, through LUI_CustomDrawRect (005c9a30).
    public static void LUIElement_LoadingBarRender_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        float left = F(element, HL.LUIElement.globalLeft);
        float width = F(element, HL.LUIElement.globalRight) - left;
        float fraction = UI_GetLoadingBarFraction_desc();
        LUI_CustomDrawRect(element, root, left, F(element, HL.LUIElement.globalTop), fraction * width + left,
                           F(element, HL.LUIElement.globalBottom), F(element, HL.LUIElement.red),
                           F(element, HL.LUIElement.green), F(element, HL.LUIElement.blue),
                           F(element, HL.LUIElement.alpha) * alpha, U(element, HL.LUIElement.material), L);
    }

    // t6mp 006b3ff0: setupLoadingBar (installs the render 00996090 only).
    public static int LUI_LuaCall_LUIElement_SetupLoadingBar_desc(uint L)
    {
        SetU(LUI_ToElement(L, 1), HL.LUIElement.renderCallback, T6_LUIElement_LoadingBarRender_desc);
        return 0;
    }

    // t6mp 00996050 (descriptive): the loading status text layout: the element text becomes the string of the
    // "ls_status" dvar (02959334), then the default layout.
    public static void LUIElement_LoadingStatusTextLayout_desc(int localClientNum, uint element, uint root,
                                                               int gameDeltaMs, int realDeltaMs, uint L)
    {
        LUI_LUIElement_SetText(element, Dvars.Dvar_GetString(Dvars.Current.ls_status), L);
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
    }

    // t6mp 00413260: setupLoadingStatusText (the layout 00996050 and the UIText render 009847c0).
    public static int LUI_LuaCall_LUIElement_SetupLoadingStatusText_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_LoadingStatusTextLayout_desc);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_UITextRender);
        return 0;
    }

    // =========================================================================================================
    // Safe area boundary (setupSafeAreaBoundary, entry 128)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009856c0 (descriptive): m = ((aspectRatioWindow * 720) * 0.10000002) * 0.5; when ui_safearea is set, four
    // LUI_CustomDrawRect bars in the element colour with element alpha * alpha: the left and right columns m wide
    // over the full height, and the top and bottom rows between them 36.000008 high.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_SafeAreaBoundaryRender_desc(int localClientNum, uint element, uint root, float alpha,
                                                              uint L)
    {
        float m = ((LuiCodEngine.Current.aspectRatioWindow * 720.0f) * 0.10000002384185791f) * 0.5f;
        if (!LuiDvarBool("ui_safearea"u8))
            return;
        float gl = F(element, HL.LUIElement.globalLeft), gt = F(element, HL.LUIElement.globalTop);
        float gr = F(element, HL.LUIElement.globalRight), gb = F(element, HL.LUIElement.globalBottom);
        float r = F(element, HL.LUIElement.red), g = F(element, HL.LUIElement.green), b = F(element, HL.LUIElement.blue);
        uint material = U(element, HL.LUIElement.material);
        LUI_CustomDrawRect(element, root, gl, gt, gl + m, gb, r, g, b, F(element, HL.LUIElement.alpha) * alpha, material, L);
        LUI_CustomDrawRect(element, root, gl + m, gt, gr - m, gt + 36.00000762939453f, r, g, b,
                           F(element, HL.LUIElement.alpha) * alpha, material, L);
        LUI_CustomDrawRect(element, root, gr - m, gt, gr, gb, r, g, b, F(element, HL.LUIElement.alpha) * alpha, material, L);
        LUI_CustomDrawRect(element, root, gl + m, gb - 36.00000762939453f, gr - m, gb, r, g, b,
                           F(element, HL.LUIElement.alpha) * alpha, material, L);
    }

    // t6mp 00480520: setupSafeAreaBoundary (installs the render 009856c0 only).
    public static int LUI_LuaCall_LUIElement_SetupSafeAreaBoundary_desc(uint L)
    {
        SetU(LUI_ToElement(L, 1), HL.LUIElement.renderCallback, T6_LUIElement_SafeAreaBoundaryRender_desc);
        return 0;
    }

    // =========================================================================================================
    // The globe (setupGlobe, entry 64; ui_mp/t6/main.lua's MP globe; reference lui_element_hud.cpp:787-886)
    // =========================================================================================================

    /// <summary>t6mp 0301e428: s_completedPlaylistPopulation (set to 1 only by the LivePlaylistPopulation fetch task's
    /// completion callback 00922940, which runs only while Live is connected: 0 offline).</summary>
    public static bool s_completedPlaylistPopulation;

    /// <summary>t6mp 02986818: s_PlaylistPopulationTextureReady (setupGlobe clears it; UI_GeneratePlaylistPopulationTexture
    /// sets it).</summary>
    public static bool s_PlaylistPopulationTextureReady;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009858f0 (descriptive; the globe layout): with the population data fetched, on the main thread and no
    // bandwidth test running, the population texture is (re)generated (UI_GeneratePlaylistPopulationTexture 004d63f0:
    // Live data, not transcribed: a loud trap, unreachable offline). Once it is ready: the default layout, then
    // shader vector 1 = {Sys_Milliseconds * 0.001, 1 - (UTC seconds of day) / 86400, UI_CalculateDeclination} and
    // flags |= 0xc0000. Until it is ready the layout returns at once (the subtree is not laid out).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_GlobeLayout_desc(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                   int realDeltaMs, uint L)
    {
        if (s_completedPlaylistPopulation && RequireRenderHost().Sys_IsMainThread())
            throw new HksTrapException(0x004d63f0, "UI_GeneratePlaylistPopulationTexture (Live playlist population) is not transcribed");
        bool zombie = LuiCodEngine.Current.ModeProfile.IsZombies;
        if (!zombie && !s_PlaylistPopulationTextureReady)
            return;
        // t6zm 00982830 discards the population-ready flag: its offline globe always lays out.
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        int seconds = unchecked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()); // s_UTCOffset is zero offline.
        float reciprocalDay = BitConverter.UInt32BitsToSingle(0x37422e45);
        // UI_CalculateDeclination (006b5d00): preserve the recovered constants. Native x87 cos parity
        // remains an independent numerical gate; the frontend uses this only as a shader vector.
        float declination = (float)Math.Cos(((seconds % 0x1e1853e) * reciprocalDay + 10.0f) *
            BitConverter.UInt32BitsToSingle(0x3c8cecdf)) * BitConverter.UInt32BitsToSingle(0xbed18d1c);
        const int vector = HL.LUIElement.shaderVector + 0x10;
        SetF(element, vector, RequireEngine().Sys_Milliseconds() * 0.001f);
        SetF(element, vector + 4, 1.0f - (seconds % 86400) * reciprocalDay);
        SetF(element, vector + 8, declination);
        SetU(element, HL.LUIElement.flags, U(element, HL.LUIElement.flags) | 0xc0000);

    }

    // t6mp 009859b0 (descriptive; the globe render): only once the population texture is ready, the UIImage draw.
    public static void LUIElement_GlobeRender_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        if (!LuiCodEngine.Current.ModeProfile.IsZombies && !s_PlaylistPopulationTextureReady)
            return;
        LUI_DrawRectangle_desc(element, F(element, HL.LUIElement.pixelLeft), F(element, HL.LUIElement.pixelTop),
                               F(element, HL.LUIElement.pixelRight), F(element, HL.LUIElement.pixelBottom),
                               F(element, HL.LUIElement.red), F(element, HL.LUIElement.green),
                               F(element, HL.LUIElement.blue), alpha, U(element, HL.LUIElement.material), L);
    }

    // t6mp 004f2cd0: setupGlobe (LUI_ToElement(L, 1), layout 009858f0, render 009859b0, then 00524330
    // (s_PlaylistPopulationTextureReady = 0)). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupGlobe_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_GlobeLayout_desc);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_GlobeRender_desc);
        s_PlaylistPopulationTextureReady = false;
        return 0;
    }
}
