using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The input events LUI receives from the engine (unit S8-T1, retail t6mp LUI_CoD.obj), 1:1 from the BlackOps2
// reconstruction's lui_cod_pc/lui_cod_events.cpp: LUI::LUI_CoD_UpdateStickInput (0096ef80, called every frame by
// LUI_CoD_Layout 006fc680), LUI::LUI_CoD_HandleMouseKey (0096e850), the LUI arm of CL_MouseEvent (006f53d0),
// LUI::LUI_CoD_KeyEvent (004aac20, the key path) and their helpers.
//
// Every event this file sends that sets immediate = true is processed at once by LUI.CoDRoot.ProcessEvent; the others
// are queued for "process_events" (LUI_CoD_Layout's per-root driver). Engine state goes through LuiCodEngine (the
// seam state, LuiCodEvents.Seam.cs for the key-path members).
// ============================================================================
internal static partial class LuiCod
{
    public static byte LUI_CoD_ControllerInputByte(int controllerIndex, uint field) =>
        Mem.U8(LUI_CoD_ControllerInput(controllerIndex) + field);

    static float ControllerInputFloat(int controllerIndex, uint field) =>
        Mem.F32(LUI_CoD_ControllerInput(controllerIndex) + field);

    static void SetControllerInputFloat(int controllerIndex, uint field, float value) =>
        Mem.WF32(LUI_CoD_ControllerInput(controllerIndex) + field, value);

    // ===========================================================================
    // t6mp 0057bcc0: LUI_CoD_GetRootNameForController (prototype name ?LUI_CoD_GetRootNameForController@LUI@@; t6mp
    // body matched): the full root ("UIRootFull", 0342646c) on the frontend or when the controller's root is not
    // active, else the controller's root name (0342651c + c * 0xb0). Returns the name's address.
    // ===========================================================================
    public static uint LUI_CoD_GetRootNameForController(int controllerIndex)
    {
        if (LUI_CoD_isFrontend_desc || !LUI_CoD_rootActive(1 + controllerIndex))
            return LUI_CoD_rootName(0);
        return LUI_CoD_rootName(1 + controllerIndex);
    }

    static ReadOnlySpan<byte> RootNameForController(int controllerIndex) => CStr(LUI_CoD_GetRootNameForController(controllerIndex));

    // ===========================================================================
    // t6mp 0096ef80: LUI::LUI_CoD_UpdateStickInput (prototype 82914ec8; t6mp matched call for call; the local client
    // arrives in EDI):
    //   runs only when the controller's stick-events byte (034263b8 + c * 0x24) is set or
    //   clientUIActives[0].keyCatchers & 0x10;
    //   left stick: y = CL_GamepadAxisValue(lcn, 1), x = ...(lcn, 0); right stick: y = ...(lcn, 4), x = ...(lcn, 3);
    //   magnitude = FSQRT(y*y + x*x) stored as float, direction = (float)atan2(y, x) * 57.295776 (0x42652ee0);
    //   each pair is stored when either value differs from the stored one (UCOMISS: unordered counts as different);
    //   when either stick changed, "gamepad_sticks" goes to the controller's root with leftStickDirection,
    //   leftStickMagnitude, rightStickDirection, rightStickMagnitude (no immediate field: queued for ProcessEvents).
    // The magnitude is computed in double (retail: x87 extended); both products of two floats are exact in double,
    // so only the sum can round differently, in the last bit, before the result is rounded to float.
    // ===========================================================================
    static float LUI_CoD_StickMagnitude_desc(float y, float x) => (float)Math.Sqrt((double)y * y + (double)x * x);

    public static void LUI_CoD_UpdateStickInput(int localClientNum)
    {
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        if (LUI_CoD_ControllerInputByte(controller, ControllerInput_stickEvents) == 0 &&
            (LuiCodEngine.Current.keyCatchers & 0x10) == 0)
            return;
        controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        bool changed = false;
        float y = CL_GamepadAxisValue(localClientNum, 1);
        float x = CL_GamepadAxisValue(localClientNum, 0);
        float magnitude = LUI_CoD_StickMagnitude_desc(y, x);
        float direction = (float)Math.Atan2(y, x) * 57.295776f;
        if (direction != ControllerInputFloat(controller, ControllerInput_leftStickDirection) ||
            magnitude != ControllerInputFloat(controller, ControllerInput_leftStickMagnitude))
        {
            SetControllerInputFloat(controller, ControllerInput_leftStickDirection, direction);
            SetControllerInputFloat(controller, ControllerInput_leftStickMagnitude, magnitude);
            changed = true;
        }
        y = CL_GamepadAxisValue(localClientNum, 4);
        x = CL_GamepadAxisValue(localClientNum, 3);
        magnitude = LUI_CoD_StickMagnitude_desc(y, x);
        direction = (float)Math.Atan2(y, x) * 57.295776f;
        if (direction != ControllerInputFloat(controller, ControllerInput_rightStickDirection) ||
            magnitude != ControllerInputFloat(controller, ControllerInput_rightStickMagnitude))
        {
            SetControllerInputFloat(controller, ControllerInput_rightStickDirection, direction);
            SetControllerInputFloat(controller, ControllerInput_rightStickMagnitude, magnitude);
        }
        else if (!changed)
        {
            return;
        }
        if (LUI_BeginEvent(RootNameForController(controller), "gamepad_sticks"u8, LUI_luaVM) == 0)
            return;
        uint L = LUI_luaVM;
        LUI_SetTableNumber("leftStickDirection"u8, ControllerInputFloat(controller, ControllerInput_leftStickDirection), L);
        LUI_SetTableNumber("leftStickMagnitude"u8, ControllerInputFloat(controller, ControllerInput_leftStickMagnitude), LUI_luaVM);
        LUI_SetTableNumber("rightStickDirection"u8, ControllerInputFloat(controller, ControllerInput_rightStickDirection), LUI_luaVM);
        LUI_SetTableNumber("rightStickMagnitude"u8, ControllerInputFloat(controller, ControllerInput_rightStickMagnitude), LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    // ===========================================================================
    // t6mp 005bc5f0 (descriptive LUI_GetRootUnitBounds_desc): the root's extent in root units, centred: left =
    // -unitsX / 2, top = -unitsY / 2, right = unitsX / 2, bottom = unitsY / 2 (RootUserData +0x90 / +0x94).
    // ===========================================================================
    static void LUI_GetRootUnitBounds_desc(ReadOnlySpan<byte> rootName, out float left, out float top, out float right,
                                           out float bottom, uint L)
    {
        uint ud = LUI_GetRootUserData(L, rootName);
        float unitsX = Mem.F32(ud + (uint)HL.RootUserData.unitsX);
        float unitsY = Mem.F32(ud + (uint)HL.RootUserData.unitsY);
        left = unitsX * -0.5f;
        top = unitsY * -0.5f;
        right = unitsX * 0.5f;
        bottom = unitsY * 0.5f;
    }

    // The root LUI_CoD_HandleMouseKey / the mouse-move arm pick: the full root when 03426545 is set, on the frontend,
    // or when the controller's root is not active; else the controller's root.
    static uint LUI_CoD_MouseRootName_desc(int controller)
    {
        if (LUI_CoD_mouseOnFullRoot_desc != 0 || LUI_CoD_isFrontend_desc || !LUI_CoD_rootActive(1 + controller))
            return LUI_CoD_rootName(0);
        return LUI_CoD_rootName(1 + controller);
    }

    // ===========================================================================
    // t6mp 0096e850: LUI::LUI_CoD_HandleMouseKey (prototype 82912560; key in EAX, local client and the integer down
    // flag on the stack):
    //   key 200 (0xc8) -> "left", 201 -> "right", any other key -> return false;
    //   event "mousedown" when down != 0 else "mouseup", to the mouse root (above);
    //   fields: rootName, x = (right - left) * cursorX + left, y = (bottom - top) * cursorY + top (the root's unit
    //   bounds, 005bc5f0; the normalised cursor at 034263c4 / 034263c8 + c * 0x24), controller, button. No immediate
    //   field. Returns true for a mouse button whether or not the event began.
    // ===========================================================================
    public static bool LUI_CoD_HandleMouseKey(int localClientNum, int key, int down)
    {
        ReadOnlySpan<byte> eventName = "mousedown"u8;
        if (down == 0)
            eventName = "mouseup"u8;
        ReadOnlySpan<byte> button;
        if (key == 200)
            button = "left"u8;
        else if (key == 201)
            button = "right"u8;
        else
            return false;
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        var rootName = CStr(LUI_CoD_MouseRootName_desc(controller));
        int began = LUI_BeginEvent(rootName, eventName, LUI_luaVM);
        if (LuiCodParty.OnlineTraceEveryCallActive)
            LuiCodSeam.Print($"T6 online trace (call): LUI_CoD_HandleMouseKey {System.Text.Encoding.ASCII.GetString(eventName)} {System.Text.Encoding.ASCII.GetString(button)} root '{System.Text.Encoding.ASCII.GetString(rootName)}' controller {controller} began {began}\n");
        if (began != 0)
        {
            LUI_GetRootUnitBounds_desc(rootName, out float left, out float top, out float right, out float bottom, LUI_luaVM);
            LUI_SetTableString("rootName"u8, rootName, LUI_luaVM);
            LUI_SetTableNumber("x"u8, (right - left) * ControllerInputFloat(controller, ControllerInput_cursorX) + left, LUI_luaVM);
            LUI_SetTableNumber("y"u8, (bottom - top) * ControllerInputFloat(controller, ControllerInput_cursorY) + top, LUI_luaVM);
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_SetTableString("button"u8, button, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        return true;
    }

    // ===========================================================================
    // t6mp 006f53d0: the LUI arm of CL_MouseEvent (005063d0 calls it at 00506447 whenever key catcher 0x10 is held):
    //   the raw window-space position is normalised by cls.vidConfig.displayWidth / displayHeight (a double divide
    //   stored back to float, no clamping); the root is picked as LUI_CoD_HandleMouseKey picks it;
    //   event "mousemove" with immediate, rootName, waitingForKeyBind (03426546[c]), controller, and x / y scaled into
    //   the root's unit bounds (005bc5f0), in that field order; only then are the normalised values stored to the
    //   controller's cursorX / cursorY (034263c4 / 034263c8 + c * 0x24).
    // ===========================================================================
    public static void LUI_CoD_MouseMove(int localClientNum, int x, int y)
    {
        var e = LuiCodEngine.Current;
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        float cursorX = (float)((double)x / (double)e.displayWidth);
        float cursorY = (float)((double)y / (double)e.displayHeight);
        var rootName = CStr(LUI_CoD_MouseRootName_desc(controller));
        if (LUI_BeginEvent(rootName, "mousemove"u8, LUI_luaVM) != 0)
        {
            LUI_GetRootUnitBounds_desc(rootName, out float left, out float top, out float right, out float bottom, LUI_luaVM);
            LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
            LUI_SetTableString("rootName"u8, rootName, LUI_luaVM);
            LUI_SetTableBool("waitingForKeyBind"u8, LUI_CoD_keyBindMode_desc(controller) != 0, LUI_luaVM);
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_SetTableNumber("x"u8, (right - left) * cursorX + left, LUI_luaVM);
            LUI_SetTableNumber("y"u8, (bottom - top) * cursorY + top, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        SetControllerInputFloat(controller, ControllerInput_cursorX, cursorX);
        SetControllerInputFloat(controller, ControllerInput_cursorY, cursorY);
    }

    // ===========================================================================
    // The key path (LUI_CoD_KeyEvent and its helpers)
    // ===========================================================================

    // t6mp 00414920: Key_IsControllerButton (Ghidra name). The key as a signed char: 1..6, 0x0e..0x19 or 0x1c..0x1f.
    public static bool Key_IsControllerButton_t6(int key)
    {
        sbyte c = (sbyte)key;
        if ((c < 1 || c > 6) && (c < 0x0e || c > 0x19) && (byte)(c - 0x1c) > 3)
            return false;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0041bee0: LUI::LUI_CoD_HandleKeyBind (prototype 82912708). While a controller waits for a key to bind
    // (03426546[c]):
    //   Escape (0x1b) or a controller button: no binding change;
    //   0x60 (the console key): return at once, the wait stays armed;
    //   otherwise, under critical section 0x18: the two keys currently bound to the pending command in the pending
    //     slot (007eab50); when the key is 0x7f (unbind) or two keys were already bound, both are cleared (binding 0
    //     in that slot, 004bba30); unless the key is 0x7f it gets the command.
    //   then "key_bound" {controller, immediate = true} to the controller's root and the wait byte is cleared (also
    //   when the event could not begin).
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_HandleKeyBind(int localClientNum, int key)
    {
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        if (key != 0x1b && !Key_IsControllerButton_t6(key))
        {
            if (key == 0x60)
                return;
            Sys_EnterCriticalSection(0x18);
            try
            {
                Span<int> keys = stackalloc int[2];
                int count = GetKeysForBinding(localClientNum, LUI_CoD_keyBindCommand_desc(controller), keys,
                                              LUI_CoD_keyBindSlot_desc(controller));
                int slot = LUI_CoD_keyBindSlot_desc(controller) != 0 ? 1 : 0;
                if (key == 0x7f || count == 2)
                {
                    SetKeyBinding(localClientNum, keys[0], 0, slot);
                    SetKeyBinding(localClientNum, keys[1], 0, slot);
                }
                if (key != 0x7f)
                    SetKeyBinding(localClientNum, key, LUI_CoD_keyBindCommand_desc(controller), slot);
            }
            finally
            {
                Sys_LeaveCriticalSection(0x18);
            }
        }
        if (LUI_BeginEvent(RootNameForController(controller), "key_bound"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        Set_LUI_CoD_keyBindMode_desc(controller, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00629800 (descriptive LUI_CoD_OnScreenKeyboardKey_desc): the key goes to the PC on-screen keyboard's edit
    // field (005293b0); when that consumes it, "ui_keyboard_update" {controller, overstrike (0294e0b0), cursorPos
    // (0294e0a8), immediate = true} goes to the controller's root. Returns whether the key was consumed.
    // ---------------------------------------------------------------------------------------------------------------
    static bool LUI_CoD_OnScreenKeyboardKey_desc(int localClientNum, int key)
    {
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        if (!OnScreenKeyboardEditKey(localClientNum, key))
            return false;
        var e = LuiCodEngine.Current;
        if (LUI_BeginEvent(RootNameForController(controller), "ui_keyboard_update"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_SetTableBool("overstrike"u8, e.onScreenKeyboardOverstrike != 0, LUI_luaVM);
            LUI_SetTableInt("cursorPos"u8, e.onScreenKeyboardCursorPos, LUI_luaVM);
            LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0050cab0 (descriptive): with keyboard / mouse input last (Com_LocalClient_LastInput_Get != 0), a key bound
    // (slot 0) to the command 0x11 / 0x13 / 0x15 / 0x17 ("+actionslot 1/2/3/4") reads as dpad up (0x14) / down (0x15) /
    // left (0x16) / right (0x17) so LUI's RewardSelection HUD receives keyboard scorestreak activation (+actionslot 4).
    // ---------------------------------------------------------------------------------------------------------------
    static int LUI_CoD_MapBoundKey_desc(int localClientNum, int key)
    {
        if (LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) != 0)
        {
            switch (GetKeyBinding(localClientNum, key, 0))
            {
                case 0x11:
                    return 0x14;
                case 0x13:
                    return 0x15;
                case 0x15:
                    return 0x16;
                case 0x17:
                    return 0x17;
            }
        }
        return key;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0062f370 (descriptive): on the scoreboard with keyboard / mouse input last: arrow / wheel up (0x9a, 0xce) ->
    // 0x14, down (0x9b, 0xcd) -> 0x15, and mouse button 3 (0xca) -> 1 (primary).
    // ---------------------------------------------------------------------------------------------------------------
    static int LUI_CoD_MapScoreboardKey_desc(int localClientNum, int key)
    {
        if (LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) != 0)
        {
            switch (key)
            {
                case 0x9a:
                case 0xce:
                    return 0x14;
                case 0x9b:
                case 0xcd:
                    return 0x15;
                case 0xca:
                    return 1;
            }
        }
        return key;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004aac20: LUI::LUI_CoD_KeyEvent (prototype 829151e8; transcribed in the reference from the disassembly,
    // jump table 004ab0a8 / index bytes 004ab0fc decoded):
    //   no UI context (00476cf0) -> false; the input-blocked byte (0304f7e5, 006f8440) and down -> true;
    //   a focused legacy menu (Menu_GetFocused 00683930) that is not the scoreboard (current menu type 8) -> false;
    //   a pending key bind (03426546[c]) -> LUI_CoD_HandleKeyBind on down, false;
    //   a mouse button (LUI_CoD_HandleMouseKey) -> false;
    //   not a controller button:
    //     down, the on-screen keyboard active (004dba80) and consuming the key -> "ui_keyboard_update" (the same fields
    //       again), false;
    //     key 0xaf, spectating / demo free-cam (0065cd80), a demo playing (00510790) or catcher 0x10 ->
    //       "gamepad_button" {controller, button = "key_shortcut", key = Key_KeynumToString(key, 0), bind1 = the
    //       slot-0 binding's command name, down, immediate = true};
    //     then no catchers -> 0050cab0, catchers on the scoreboard -> 0062f370;
    //   the switch (key -> button [qualifier]); "always" sends whatever the catchers, the others only with catcher 0x10;
    //   the event: "gamepad_button" {controller, button, down, qualifier when set, immediate = true};
    //   finally the handled byte (03426544): set -> clear it and return true.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool LUI_CoD_KeyEvent(int localClientNum, int key, int down, uint catchers)
    {
        var e = LuiCodEngine.Current;
        bool dc = UIContextForLocalClient(localClientNum);
        int controller = LuiCodSeam.LUI_CoD_T0Seam_LocalClientGetControllerIndex(localClientNum);
        if (!dc)
            return false;
        if (e.inputBlocked != 0 && down != 0)
            return true;
        bool always = false;
        bool onScoreboard = CurrentMenuType(localClientNum) == 8;
        if (MenuGetFocused() && !onScoreboard)
            return false;
        if (LUI_CoD_keyBindMode_desc(controller) != 0)
        {
            if (down != 0)
                LUI_CoD_HandleKeyBind(localClientNum, key);
            return false;
        }
        if (LUI_CoD_HandleMouseKey(localClientNum, key, down))
            return false;
        bool controllerButton = Key_IsControllerButton_t6(key);
        bool spectating = IsSpectatingOrDemoFreeCam_desc(localClientNum);
        bool demoPlaying = DemoIsPlaying();
        if (!controllerButton)
        {
            if (down != 0 && e.onScreenKeyboardActive != 0 && LUI_CoD_OnScreenKeyboardKey_desc(localClientNum, key))
            {
                if (LUI_BeginEvent(RootNameForController(controller), "ui_keyboard_update"u8, LUI_luaVM) == 0)
                    return false;
                LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
                LUI_SetTableBool("overstrike"u8, e.onScreenKeyboardOverstrike != 0, LUI_luaVM);
                LUI_SetTableInt("cursorPos"u8, e.onScreenKeyboardCursorPos, LUI_luaVM);
                LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
                LUI_EndEvent(LUI_luaVM);
                return false;
            }
            if (key == 0xaf || spectating || demoPlaying || (catchers & 0x10) != 0)
            {
                if (LUI_BeginEvent(RootNameForController(controller), "gamepad_button"u8, LUI_luaVM) != 0)
                {
                    LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
                    LUI_SetTableString("button"u8, "key_shortcut"u8, LUI_luaVM);
                    LUI_SetTableString("key"u8, Key_KeynumToString_t6(localClientNum, key, 0), LUI_luaVM);
                    LUI_SetTableString("bind1"u8, BindCommandName(GetKeyBinding(localClientNum, key, 0)), LUI_luaVM);
                    LUI_SetTableBool("down"u8, down != 0, LUI_luaVM);
                    LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
                    LUI_EndEvent(LUI_luaVM);
                }
            }
            if (catchers == 0)
                key = LUI_CoD_MapBoundKey_desc(localClientNum, key);
            else if (onScoreboard)
                key = LUI_CoD_MapScoreboardKey_desc(localClientNum, key);
        }
        ReadOnlySpan<byte> button = default;
        ReadOnlySpan<byte> qualifier = default;
        switch (key)
        {
            case 0x01:
            case 0x0d:
            case 0xbf:
                button = "primary"u8;
                always = true;
                break;
            case 0x02:
            case 0x1b:
                button = "secondary"u8;
                always = true;
                break;
            case 0x03:
                button = "alt1"u8;
                always = true;
                break;
            case 0x04:
                button = "alt2"u8;
                always = true;
                break;
            case 0x0f:
                button = "select"u8;
                always = true;
                break;
            case 0x14:
                qualifier = "dpad"u8;
                button = "up"u8;
                always = true;
                break;
            case 0x15:
                qualifier = "dpad"u8;
                button = "down"u8;
                always = true;
                break;
            case 0x16:
                qualifier = "dpad"u8;
                button = "left"u8;
                always = true;
                break;
            case 0x17:
                qualifier = "dpad"u8;
                button = "right"u8;
                always = true;
                break;
            case 0x11:
                button = "right_stick_pressed"u8;
                always = down != 0;
                break;
            case 0x13:
                button = "right_trigger"u8;
                always = down != 0;
                break;
            case 0x05:
            case 0x41:
            case 0x61:
                button = "shoulderl"u8;
                break;
            case 0x06:
            case 0x44:
            case 0x64:
                button = "shoulderr"u8;
                break;
            case 0x0e:
                button = "start"u8;
                break;
            case 0x1c:
            case 0x9a:
                button = "up"u8;
                break;
            case 0x1d:
            case 0x9b:
                button = "down"u8;
                break;
            case 0x1e:
            case 0x9c:
                button = "left"u8;
                break;
            case 0x1f:
            case 0x9d:
                button = "right"u8;
                break;
            case 0xcd:
                qualifier = "mwheel"u8;
                button = "down"u8;
                break;
            case 0xce:
                qualifier = "mwheel"u8;
                button = "up"u8;
                break;
        }
        if (!always && (catchers & 0x10) == 0)
            return false;
        if (!IsNull(button) && LUI_BeginEvent(RootNameForController(controller), "gamepad_button"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_SetTableString("button"u8, button, LUI_luaVM);
            LUI_SetTableBool("down"u8, down != 0, LUI_luaVM);
            if (!IsNull(qualifier))
                LUI_SetTableString("qualifier"u8, qualifier, LUI_luaVM);
            LUI_SetTableBool("immediate"u8, true, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
        if (LUI_CoD_keyEventHandled_desc == 0)
            return false;
        LUI_CoD_keyEventHandled_desc = 0;
        return true;
    }
}
