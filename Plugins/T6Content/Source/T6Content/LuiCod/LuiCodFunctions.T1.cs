using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// Unit S8-T1: the Engine bindings golden/tiers.json T1 adds to T0 (the first draw of MainMenu) and the ones
// LUI.createMenu.main (ui_mp/t6/main.lua) reaches when the "main" menu is added (Engine.LockInput, SetUIActive,
// PlayMenuMusic), transcribed from the reference's lui_cod_functions_t1.cpp (t6mp.exe banners). The UIExpression half
// of that file (IsSignedIn, AnySignedInToLive, GetMaxControllerCount) is in LuiCodUiExpr.cs.
//
// Engine.PIXBeginEvent / PIXEndEvent: PC's LUI_CoD_RegisterFunctions (005f0710) registers neither, and ui/t6/
// codbase.lua gives Engine a metatable whose __index returns CoD.NullFunction, so both are Lua no-ops on PC
// (lui_cod_functions_t1.cpp:20-35): there is no body to port.
// Dvar.developer:get is DvarMetatable.get (S8-T0) on "developer" (Dvar_RegisterInt default 0, min 0, max 2).
// ============================================================================
internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 0097dbe0: LUI_CoD_LuaCall_CheckNetConnection: push boolean (00684540(1) != 0); 00684540 is `mov al, 1; ret`
    // on PC, so true. Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097dbe0)]
    public static int LUI_CoD_LuaCall_CheckNetConnection(uint L)
    {
        lui_t0_pushboolean(L, LUI_CoD_T1Seam_CheckNetConnection(1) != 0 ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097d0d0: LUI_CoD_LuaCall_EventProcessed: 00700c30 = `mov byte [034263dc], 0`, the LUI_CollectGarbage
    // worker byte LUI_CoD_RunFrame (004f58c0) passes to the worker and sets to 1 after queueing it (an event processed
    // since the last frame skips one incremental GC step). Returns 0.
    // ===========================================================================================================
    static void LUI_CoD_ClearCollectGarbageFlag_desc() => M.W8(LuiCod.T6_LUI_CoD_block_034263b8 + 0x24, 0);   // t6mp 00700c30

    [LuiCodFunction(0x0097d0d0)]
    public static int LUI_CoD_LuaCall_EventProcessed(uint L)
    {
        LUI_CoD_ClearCollectGarbageFlag_desc();
        return 0;
    }

    // ===========================================================================================================
    // t6mp 009722e0: LUI_CoD_LuaCall_GetAspectRatio: push the float at 011d0764, cls.vidConfig.aspectRatioWindow.
    // Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x009722e0)]
    public static int LUI_CoD_LuaCall_GetAspectRatio(uint L)
    {
        L_push(L, HksObject.Number(LUI_CoD_T1Seam_AspectRatioWindow()));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00972020: LUI_CoD_LuaCall_GetUserSafeArea: the full safe-area width and height in the 720-unit LUI space
    // for the primary controller's profile values: push (720 * h) * aspect, 720 * v. Returns 2.
    // ===========================================================================================================
    [LuiCodFunction(0x00972020)]
    public static int LUI_CoD_LuaCall_GetUserSafeArea(uint L)
    {
        int primary = LUI_CoD_Seam_GetPrimaryControllerIndex();
        float h = LUI_CoD_T1Seam_GamerProfileGetFloat(PROFILE_SAFE_AREA_HORIZONTAL, primary);
        float v = LUI_CoD_T1Seam_GamerProfileGetFloat(PROFILE_SAFE_AREA_VERTICAL, primary);
        uint top = L_top(L);
        setobj(top, HksObject.Number(720.0f * h * LUI_CoD_T1Seam_AspectRatioWindow()));
        setobj(top + 8, HksObject.Number(720.0f * v));
        L_settop(L, top + 16);
        return 2;
    }

    // ===========================================================================================================
    // t6mp 00972080: LUI_CoD_LuaCall_GetUserSafeAreaForController (SSE single precision throughout):
    //   controller = arg 1 ? _ftol2(tonumber) : 0; Com_ControllerIndex_GetLocalClientNum(controller) (result dropped).
    //   h / v = the PRIMARY controller's PROFILE_SAFE_AREA_HORIZONTAL (0x24) / VERTICAL (0x25) (006f5320 -> 00521080).
    //   When r_dualPlayEnable is off and cgsArray exists, the safe rectangle is clipped to the scene viewport
    //   (x, y, w, h) and returned in 720-unit root coordinates:
    //     left = max(0.5 - h/2, x)  right = min(0.5 + h/2, x + w)  top = max(0.5 - v/2, y)  bottom = min(0.5 + v/2, y + h)
    //     S = aspect * 720 * w * (1 / h)
    //     push S * ((left - x) * (1 / w)) - S * 0.5, ((top - y) / h) * 720 - 360,
    //          S * ((right - x) * (1 / w)) - S * 0.5, ((bottom - y) * (1 / h)) * 720 - 360
    //   (top divides by h, bottom multiplies by the reciprocal: DIVSS vs MULSS, kept). Otherwise:
    //     push (aspect * 720 * h) * -0.5, (v * 720) * -0.5, (aspect * 720 * h) * 0.5, (v * 720) * 0.5.
    //   The comparisons are COMISS forms: `a - b >= 0 ? a : b`. Returns 4.
    // ===========================================================================================================
    [LuiCodFunction(0x00972080)]
    public static int LUI_CoD_LuaCall_GetUserSafeAreaForController(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controller);
        float[]? vp = LUI_CoD_T1Seam_SceneViewport();
        int primary = LUI_CoD_Seam_GetPrimaryControllerIndex();
        float h = LUI_CoD_T1Seam_GamerProfileGetFloat(PROFILE_SAFE_AREA_HORIZONTAL, primary);
        float v = LUI_CoD_T1Seam_GamerProfileGetFloat(PROFILE_SAFE_AREA_VERTICAL, primary);
        float r0, r1, r2, r3;
        if (LUI_CoD_T1Seam_DualPlayEnabled() == 0 && vp is not null)
        {
            float x = vp[0];
            float y = vp[1];
            float w = vp[2];
            float hh = vp[3];
            float halfH = h * 0.5f;
            float halfV = v * 0.5f;
            float left = 0.5f - halfH;
            float invW = 1.0f / w;
            float topv = 0.5f - halfV;
            float rr = halfH + 0.5f;
            if (x - left >= 0.0f)
                left = x;
            float nl = (left - x) * invW;
            if (y - topv >= 0.0f)
                topv = y;
            float right = w + x;
            if (!(rr - right >= 0.0f))   // COMISS; JC (below or unordered)
                right = rr;
            topv = (topv - y) / hh;
            float bottom = hh + y;
            if (!((halfV + 0.5f) - bottom >= 0.0f))
                bottom = halfV + 0.5f;
            float invH = 1.0f / hh;
            float S = LUI_CoD_T1Seam_AspectRatioWindow() * 720.0f;
            S = S * w;
            S = S * invH;
            r0 = S * nl - S * 0.5f;
            r1 = topv * 720.0f - 360.0f;
            r2 = S * ((right - x) * invW) - S * 0.5f;
            r3 = ((bottom - y) * invH) * 720.0f - 360.0f;
        }
        else
        {
            float sx = LUI_CoD_T1Seam_AspectRatioWindow() * 720.0f * h;
            float sy = v * 720.0f;
            r0 = sx * -0.5f;
            r1 = sy * -0.5f;
            r2 = sx * 0.5f;
            r3 = sy * 0.5f;
        }
        uint top = L_top(L);
        setobj(top, HksObject.Number(r0));
        setobj(top + 8, HksObject.Number(r1));
        setobj(top + 16, HksObject.Number(r2));
        setobj(top + 24, HksObject.Number(r3));
        L_settop(L, top + 32);
        return 4;
    }

    // ===========================================================================================================
    // t6mp 00981400: LUI_CoD_LuaCall_GetKeyBindingLocalizedString:
    //   lcn = Com_ControllerIndex_GetLocalClientNum(arg 1 ? _ftol2(tonumber) : 0)
    //   command = arg 2 ? tolstring : NULL; bindNum = arg 3 ? _ftol2(tonumber) : 0
    //   six flags, each "the slot is below top and is neither nil nor false", read only when the call has at least
    //   that many arguments, else a default: a4 = arg 4 (0), a5 = arg 5 (0), a6 = arg 6 (0), a7 = arg 7 (1),
    //   a8 = arg 8 (0), a9 = arg 8 AGAIN when there are 9 or more arguments (retail reads base + 0x38 for both;
    //   default 1) -- kept.
    //   UI_GetKeyBindingLocalizedString (00497250, 10-argument form) into a 256-byte buffer, then pushlstring. Returns 1.
    // ===========================================================================================================
    static int lui_t1_flag(uint L, int nargs, int need, int slot, int dflt)
    {
        if (nargs < need)
            return dflt;
        uint o = unchecked(L_base(L) + (uint)((slot - 1) * 8));
        return lui_t1_truthy(o, L_top(L)) ? 1 : 0;
    }

    [LuiCodFunction(0x00981400)]
    public static int LUI_CoD_LuaCall_GetKeyBindingLocalizedString(uint L)
    {
        byte[] keys = new byte[256];
        int lcn = LUI_CoD_Seam_ControllerIndexGetLocalClientNum(lui_t0_tointeger(L, 1));
        LuiCStr command = lui_t0_tostring(L, 2);
        int bindNum = lui_t0_tointeger(L, 3);
        int nargs = L_nargs(L);
        int a4 = lui_t1_flag(L, nargs, 4, 4, 0);
        int a5 = lui_t1_flag(L, nargs, 5, 5, 0);
        int a6 = lui_t1_flag(L, nargs, 6, 6, 0);
        int a7 = lui_t1_flag(L, nargs, 7, 7, 1);
        int a8 = lui_t1_flag(L, nargs, 8, 8, 0);
        int a9 = lui_t1_flag(L, nargs, 9, 8, 1);
        LUI_CoD_T1Seam_GetKeyBindingLocalizedString(lcn, command, keys, bindNum, a4, a5, a6, a7, a8, a9);
        hks_pushlstring(L, LuiCStr.At(keys).Bytes);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00981680: LUI_CoD_LuaCall_GetGestureBindingLocalizedString: PC has no gesture bindings: pushlstring(L, "",
    // 0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00981680)]
    public static int LUI_CoD_LuaCall_GetGestureBindingLocalizedString(uint L)
    {
        hks_pushlstring(L, ""u8);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970d50: LUI_CoD_LuaCall_LastInput_Gamepad: push boolean 00423bd0(Com_LocalClients_GetPrimary()), where
    // 00423bd0 is `Com_LocalClient_LastInput_Get(lcn) == 0` (LAST_INPUT_GAMEPAD). The record is .bss zero at boot until
    // keyboard / mouse input arrives, so the first frame reports true. Returns 1.
    // ===========================================================================================================
    static bool Com_LocalClient_LastInput_IsGamepad_desc(int localClientNum) =>   // t6mp 00423bd0
        LUI_CoD_T1Seam_LastInputGet(localClientNum) == 0;

    [LuiCodFunction(0x00970d50)]
    public static int LUI_CoD_LuaCall_LastInput_Gamepad(uint L)
    {
        lui_t0_pushboolean(L, Com_LocalClient_LastInput_IsGamepad_desc(LUI_CoD_T1Seam_LocalClientsGetPrimary()) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00970e20: LUI_CoD_LuaCall_PlaySound: lcn = Com_LocalClients_GetPrimary; with no argument 004b5800(lcn,
    // NULL), else 004b5800(lcn, tolstring(arg 1)) (UI_PlaySound). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00970e20)]
    public static int LUI_CoD_LuaCall_PlaySound(uint L)
    {
        int lcn = LUI_CoD_T1Seam_LocalClientsGetPrimary();
        if (L_top(L) <= L_base(L))
        {
            LUI_CoD_T1Seam_UIPlaySound(lcn, LuiCStr.Null);
            return 0;
        }
        LUI_CoD_T1Seam_UIPlaySound(lcn, LuiCStr.Vm(hks_tolstring(L, L_base(L), out _)));
        return 0;
    }

    // ===========================================================================================================
    // t6mp 0097d590: LUI_CoD_LuaCall_SetMouseCursor. Only with an argument that is a userdata (tag 7: the payload at
    // +0x10) or a light userdata (tag 2): a Material * (RegisterMaterial's result; its first field is the name). NULL
    // does nothing. Otherwise the name is compared (inlined strcmp) with "ui_cursor" -> type 0, "mouse_grab_open" ->
    // 1, "mouse_grab_close" -> 2, "mouse_grab_open_zm" -> 3, "mouse_grab_close_zm" -> 4 and the type written to
    // 02986340; an unknown name leaves it. Then the material is stored in 0295936c (sharedUiInfo.assets.cursor) and
    // PostMessageA(hWnd, WM_SETCURSOR, hWnd, 1). Returns 0.
    //
    // A Material * is a zone asset header address (Lui.cs "Port conventions"): a light userdata's value, or a full
    // userdata's payload (VM memory) read as the struct, whose first field is the zone name pointer.
    // ===========================================================================================================
    [LuiCodFunction(0x0097d590)]
    public static int LUI_CoD_LuaCall_SetMouseCursor(uint L)
    {
        uint o = L_base(L);
        if (!(o < L_top(L)))
            return 0;
        HksObject v = getobj(o);
        uint material;
        ReadOnlySpan<byte> name;
        var assets = T6.Content.Lui.Lui.Assets ?? throw new HksTrapException(0x0097d590, "Engine.SetMouseCursor: Lui.Assets is not attached");
        if ((v.t & 0xf) == HKS_TUSERDATA)
        {
            material = v.v + (uint)HL.HksUserData.Size;
            name = assets.ZoneCString(M.U32(material));
        }
        else if ((v.t & 0xf) == HKS_TLIGHTUSERDATA)
        {
            material = v.v;
            if (material == 0)
                return 0;
            name = assets.ZoneCString(assets.ZoneU32(material));
        }
        else
        {
            return 0;
        }
        if (StrEq(name, "ui_cursor"u8))
            LUI_CoD_T1Seam_SetCursorType(0);
        else if (StrEq(name, "mouse_grab_open"u8))
            LUI_CoD_T1Seam_SetCursorType(1);
        else if (StrEq(name, "mouse_grab_close"u8))
            LUI_CoD_T1Seam_SetCursorType(2);
        else if (StrEq(name, "mouse_grab_open_zm"u8))
            LUI_CoD_T1Seam_SetCursorType(3);
        else if (StrEq(name, "mouse_grab_close_zm"u8))
            LUI_CoD_T1Seam_SetCursorType(4);
        LUI_CoD_T1Seam_SetCursorMaterial(material);
        LUI_CoD_T1Seam_PostSetCursor();
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00976e40: LUI_CoD_LuaCall_SetViewport. Only while local client 0 is UI-active (004c9850; its 0/1 result is
    // also the active-client count passed on):
    //   lcn = Com_ControllerIndex_GetLocalClientNum(arg 1 ? _ftol2(tonumber) : 0)
    //   index = CL_CountActiveLocalClientsBeforeIndex(lcn) (00422ca0)
    //   exactly one argument -> 00611210(lcn, index, active, NULL) (the default split-screen viewport)
    //   else x, y, scale = args 2, 3, 4 (tonumber, 0 when absent) and, from the viewport-table row t (006e0750), the
    //     viewport {t[0] + x, t[1] + y, t[2] * scale, t[3] * scale, t[4]} -> 00611210(lcn, index, active, &viewport)
    //   and in both cases cls.forceFullscreen (011d0ad0) is cleared. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00976e40)]
    public static int LUI_CoD_LuaCall_SetViewport(uint L)
    {
        int active = LUI_CoD_T1Seam_UIActiveLocalClient_desc();
        if (active == 0)
            return 0;
        int lcn = LUI_CoD_Seam_ControllerIndexGetLocalClientNum(lui_t0_tointeger(L, 1));
        int index = LUI_CoD_T1Seam_CountActiveLocalClientsBeforeIndex(lcn);
        if (L_argbytes(L) == 8)
        {
            LUI_CoD_T1Seam_SetView(lcn, index, active, null);
            LUI_CoD_T1Seam_ClearForceFullscreen();
            return 0;
        }
        float x = lui_t0_tonumber(L, 2);
        float y = lui_t0_tonumber(L, 3);
        float scale = lui_t0_tonumber(L, 4);
        float[] t = LUI_CoD_T1Seam_GetViewportTable_desc(lcn);
        float[] viewport = [t[0] + x, t[1] + y, t[2] * scale, t[3] * scale, t[4]];
        LUI_CoD_T1Seam_SetView(lcn, index, active, viewport);
        LUI_CoD_T1Seam_ClearForceFullscreen();
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971e20: LUI_CoD_LuaCall_LockInput. controller = arg 1 ? _ftol2(tonumber) : 0; lock = arg 2 below top and
    // neither nil nor false; then 0066def0(controller, lock), inlined as retail's body reads:
    //   lcn = Com_ControllerIndex_GetLocalClientNum(controller)
    //   lock  -> CL_ClearKeys(lcn) (005788f0)
    //   stick-events byte 034263b8[controller * 0x24] = lock
    //   lock  -> keyCatchers |= 0x10 (00573c70, when lcn != -1)
    //   else, not on the frontend -> keyCatchers &= ~0x10 and the 0x40 flag clear (00499410).
    // Returns 0.
    // ===========================================================================================================
    static void LUI_CoD_LockInput_desc(int controllerIndex, bool locked)   // t6mp 0066def0
    {
        int lcn = LUI_CoD_Seam_ControllerIndexGetLocalClientNum(controllerIndex);
        if (locked)
            LUI_CoD_T1Seam_ClearKeys(lcn);
        M.W8(unchecked(LuiCod.T6_LUI_CoD_block_034263b8 + (uint)(controllerIndex * 0x24)), locked ? (byte)1 : (byte)0);
        if (locked)
        {
            LUI_CoD_T1Seam_AddKeyCatchers(lcn, 0x10);
            return;
        }
        if (!LuiCod.LUI_CoD_isFrontend_desc)
            LUI_CoD_T1Seam_ClearKeyCatchers(lcn, 0xffffffefu);
    }

    [LuiCodFunction(0x00971e20)]
    public static int LUI_CoD_LuaCall_LockInput(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        bool locked = lui_t1_truthy(L_base(L) + 8, L_top(L));
        LUI_CoD_LockInput_desc(controller, locked);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971ed0: LUI_CoD_LuaCall_SetUIActive. controller = arg 1 ? _ftol2(tonumber) : 0; active = arg 2 neither
    // nil nor false; 00423e90(controller, active) = the byte 034263b9 + controller * 0x24. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971ed0)]
    public static int LUI_CoD_LuaCall_SetUIActive(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        bool active = lui_t1_truthy(L_base(L) + 8, L_top(L));
        M.W8(unchecked(LuiCod.T6_LUI_CoD_block_034263b8 + (uint)(controller * 0x24 + 1)), active ? (byte)1 : (byte)0);   // 00423e90
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971f40 (helper 00591240): LUI_CoD_LuaCall_BlurWorld: argument 1 truncated to a controller index,
    // argument 2 as a float (0 when absent), stored at +4 in the controller's 0x24-byte LUI state. Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971f40)]
    public static int LUI_CoD_LuaCall_BlurWorld(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        float blur = lui_t0_tonumber(L, 2);
        M.WF32(unchecked(LuiCod.T6_LUI_CoD_block_034263b8 + (uint)(controller * 0x24 + 4)), blur);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00970e60: LUI_CoD_LuaCall_PlayMenuMusic. Only when arg 1 is below top and is a string (tag 4) or a number
    // (tag 3): SND_SetFrontendMusic(tolstring(arg 1)) (00461d80). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00970e60)]
    public static int LUI_CoD_LuaCall_PlayMenuMusic(uint L)
    {
        uint o = L_base(L);
        if (o < L_top(L))
        {
            uint tag = M.U32(o) & 0xf;
            if (tag == HKS_TSTRING || tag == HKS_TNUMBER)
                LUI_CoD_T1Seam_SNDSetFrontendMusic(LuiCStr.Vm(hks_tolstring(L, o, out _)));
        }
        return 0;
    }
}
