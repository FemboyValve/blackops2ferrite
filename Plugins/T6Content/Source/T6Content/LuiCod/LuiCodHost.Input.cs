using T6.Content.Hks;
using T6.Content.Loader;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The client glue that drives LUI (unit S9-WIRE), 1:1 from the BlackOps2 reconstruction's cl_keys_pc/cl_keys_client.cpp
// (CL_KeyEvent 0047d4e0, IN_UpdateControllerInputSource 00404710, CL_ToggleMenu 004d0f90), cl_input_pc/
// cl_input_client.cpp (CL_MouseEvent 005063d0), the engine's CL_CharEvent (server 004db4d0) and cl_ui_pc/
// cl_ui_client.cpp (UI_SetActiveMenu 005c2cb0 cases 0 and 1, UI_OpenErrorPopup 00695540,
// Com_LocalClient_SetBeingUsed 00548b80).
//
// Keys are BO2 keynums (keyNum_t: 1..0x1f gamepad buttons, ASCII, 0x96.. the named keys, 200..204 MOUSE1..5, 0xcd /
// 0xce MWHEELDOWN / UP; the host's platform layer maps its virtual keys as Sys_QueEvent's MapKey does). The branches
// no frontend state reaches (the console, the chat field, location selection, the legacy menuDef system, demo
// playback, the in-game scoreboard and menu toggle) are loud traps naming the retail call they would make.
// ============================================================================
internal sealed partial class LuiCodHost : ILuiCodPartyClient
{
    int ILuiCodPartyClient.UI_SetActiveMenu(int localClientNum, int menu) => UI_SetActiveMenu(localClientNum, menu);
    void ILuiCodPartyClient.UI_CloseAllMenus(int localClientNum)
    {
        Engine.CloseLegacyUiMenus();
        UI_SetActiveMenu(localClientNum, 0);
    }

    void ILuiCodPartyClient.CL_Client_LevelLoadRestart(ReadOnlySpan<byte> mapName, ReadOnlySpan<byte> gametype) =>
        CL_Client_LevelLoadRestart_desc(mapName.ToArray(), gametype.ToArray());

    void ILuiCodPartyClient.CL_Client_PartyPreloadMap(ReadOnlySpan<byte> mapName, ReadOnlySpan<byte> gametype) =>
        CL_Client_PartyPreloadMap_desc(mapName.ToArray(), gametype.ToArray());

    void ILuiCodPartyClient.Com_LocalClient_SetBeingUsed(int localClientNum, bool beingUsed) =>
        Com_LocalClient_SetBeingUsed(localClientNum, beingUsed);

    bool ILuiCodPartyClient.DB_LoadingAssets() => DB_LoadingAssets_desc();

    int ILuiCodPartyClient.ConnectionState => ConnectionState;

    // playerKeys[0] (t6mp 011bf040, PlayerKeyState): keys[256] {down, repeats, binding[2] (LuiCodEngine.keyBindings)},
    // anyKeyDown, locSelInputState.
    readonly int[] keyDown_ = new int[256];
    readonly int[] keyRepeats_ = new int[256];
    int anyKeyDown_;
    int locSelInputState_
    {
        get => Engine.locSelInputState;
        set => Engine.locSelInputState = value;
    }

    internal int LocationSelectionInputState => Engine.locSelInputState;

    internal int TakeLocationSelectionInput()
    {
        int state = Engine.locSelInputState;
        if (state is 1 or 3)
            Engine.locSelInputState = 0;
        return state;
    }

    // t6mp 00d52b50: resetTime (IN_UpdateControllerInputSource's 200 ms debounce), 0 at boot.
    int resetTime_;

    // t6mp 00d49574 (desc): the key whose release is swallowed after a LUI key-binding capture ended on its press.
    int swallowKeyUp_ = -1;

    // t6mp 011c7d69 (desc, UNRESOLVED writer; stays 0 as in the reference).
    bool clByte011c7d69_;

    uint KeyCatchers => Engine.keyCatchers;

    static int Sys_Milliseconds_() => Sys_Milliseconds();

    internal bool HasPendingInputSourceChange => resetTime_ != 0;

    /// <summary>Updates BO2's controller input source (<c>IN_UpdateControllerInputSource</c>, preserving the 200 ms
    /// debounce and LUI <c>"input_source_changed"</c> event): 0 = gamepad (<c>LAST_INPUT_GAMEPAD</c>), 1 = keyboard/mouse.</summary>
    public void UpdateControllerInputSource(int source)
    {
        using (Enter())
            IN_UpdateControllerInputSource(0, source);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00404710: IN_UpdateControllerInputSource. A changed source is adopted after 200 ms (resetTime); a change to
    // or from the gamepad rebinds the vehicle keys (CG_UpdateVehicleBindings 0063e8c0: only with a connected cgame)
    // and sends "input_source_changed" {controller, source} to the controller's root.
    // ---------------------------------------------------------------------------------------------------------------
    void IN_UpdateControllerInputSource(int localClientNum, int source)
    {
        var state = Engine.clientGameStates[localClientNum];
        if (state.lastInput == source)
        {
            resetTime_ = 0;
            return;
        }
        int now = Sys_Milliseconds_();
        if (resetTime_ == 0)
        {
            resetTime_ = now + 200;
            return;
        }
        if (resetTime_ <= now)
        {
            int previous = state.lastInput;
            resetTime_ = 0;
            state.lastInput = source;
            if (previous == 0 || source == 0)   // LAST_INPUT_GAMEPAD
            {
                CG_UpdateVehicleBindings(localClientNum);
                int controllerIndex = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
                if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controllerIndex)), "input_source_changed"u8,
                                   LUI_luaVM) != 0)
                {
                    LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
                    LUI_SetTableInt("source"u8, source, LUI_luaVM);
                    LUI_EndEvent(LUI_luaVM);
                }
            }
        }
    }

    // server 004183f0: CG_UpdateVehicleBindings: nothing unless the local client is in game (flags bit 5, CA_ACTIVE, a
    // cgame with a snapshot). On foot (or in a passenger seat), only clear stale input-source key state.
    internal void CG_UpdateVehicleBindings(int localClientNum)
    {
        var cg = Engine.cgArray;
        if ((Engine.clientUIActiveFlags >> 5 & 1) == 0 || ConnectionState != 10 || cg?.snap == null)
            return;
        // cg_camera.cpp:2872 and retail 0063e8c0: remapping is only for a valid driver entity.
        var ps = cg.nextSnap?.ps ?? cg.snap.ps;
        if ((ps.eFlags & 0x4000) != 0 && ps.vehiclePos == 0 && ps.viewlockedEntNum != 1023)
            throw new HksTrapException(0x004183f0,
                "CG_UpdateVehicleBindings driver remapping requires the vehicle definition/button mapping bridge");
        CL_ClearKeys(localClientNum);
    }

    // server 00820490: Demo_HandleInput: returns at once unless a demo is playing (demo.state != DEMO_STATE_PLAYING).
    void Demo_HandleInput(int localClientNum, int key, int down)
    {
        if (Engine.demoPlaying)
            throw new HksTrapException(0x00820490, "Demo_HandleInput during demo playback is not transcribed yet");
    }

    // The bound commands CL_ExecBinding (LuiCodHost.Kbuttons.cs) does not run itself go to the host, which owns the rest of
    // the client's command handling.
    public Action<int, int, int, float>? ExecBinding;

    /// <summary>
    /// A key event (Com_EventLoop's SE_KEY -> CL_KeyEvent, t6mp 0047d4e0, local client 0). Returns whether LUI
    /// consumed it (LUI_CoD_KeyEvent's result or the LUI input lock).
    /// </summary>
    public bool KeyEvent(int key, bool down)
    {
        using (Enter())
            return CL_KeyEvent(0, key, down ? 1 : 0);
    }

    // ===========================================================================
    // t6mp 0047d4e0: CL_KeyEvent(LocalClientNum_t, int key, int down, unsigned time) (the reference transcribed it from
    // the disassembly; the event time is not read). Returns the LUI "consumed" state for the host.
    // ===========================================================================
    bool CL_KeyEvent(int localClientNum, int key, int down)
    {
        keyDown_[key] = down;
        if (down == 0)
        {
            keyRepeats_[key] = 0;
            anyKeyDown_ = anyKeyDown_ - 1;
            if (anyKeyDown_ < 0)
                anyKeyDown_ = 0;
        }
        else
        {
            IN_UpdateControllerInputSource(localClientNum, 1);   // LAST_INPUT_KEYBOARD
            keyRepeats_[key] = keyRepeats_[key] + 1;
            bool first = false;
            if (keyRepeats_[key] == 1)
            {
                anyKeyDown_ = anyKeyDown_ + 1;
                first = keyRepeats_[key] == 1;
            }
            if (!first && 0 < keyRepeats_[key])
            {
                if ((KeyCatchers & 0x21) == 0)
                {
                    if ((KeyCatchers & 8) == 0)
                        return false;
                    switch (key)
                    {
                        case 0x9a:
                        case 0x9b:
                        case 0xa3:
                        case 0xa4:
                            break;
                        default:
                            return false;
                    }
                }
                if (key == 0x60 || key == 0x7e || key == 0x1b)
                    return false;
            }
        }
        // com_sv_running: no server runs in the LUI host.
        uint catchers = KeyCatchers;
        if (key == 0x60 || key == 0x7e)
        {
            // The console key: sv_disableClientConsole / the console toggle (con.outputVisible) -- no console.
            if (down == 0)
                return false;
            throw new HksTrapException(0x0047d4e0, "CL_KeyEvent: the console key (the console is not ported)");
        }
        if ((catchers & 4) != 0 && 0 < down)
        {
            int b0 = Engine.keyBindings[key, 0];
            int b1 = Engine.keyBindings[key, 1];
            if (key == 0x1b || b0 is 0x11 or 0x17 || b1 is 0x11 or 0x17)
            {
                locSelInputState_ = 3; // LOC_SEL_INPUT_CANCEL
            }
            else if (b0 == 1 || b1 == 1) // BIND_ATTACK1
            {
                int selType = Engine.cgArray?.predictedPlayerState.locationSelectionType ?? 0;
                locSelInputState_ = selType is 2 or 4 ? 2 : 1; // YAW if directional, else CONFIRM
            }
            return true;
        }
        if ((catchers & 4) != 0 && down == 0 && locSelInputState_ == 2)
        {
            locSelInputState_ = 1; // release from YAW -> CONFIRM
        }
        else if ((catchers & 4) == 0)
        {
            locSelInputState_ = 0;
        }
        if (down == 0 || (key != 200 && 0x7f < key) || (ConnectionState != 1 && ConnectionState != 3) || catchers != 0)
        {
            if (key != 0x1b)
                goto not_escape;
        }
        else
        {
            key = 0x1b;
        }
        if (down != 0)
        {
            if ((catchers & 0x20) != 0)
                throw new HksTrapException(0x0047d4e0, "CL_KeyEvent: Message_Key (the chat field, catcher 0x20)");
            if ((catchers & 1) == 0)
            {
                if ((catchers & 0x58) != 0)
                {
                    bool consumedEscape = false;
                    if (UiStarted)
                        consumedEscape = LuiCod.LUI_CoD_KeyEvent(localClientNum, 0x1b, down, catchers);
                    UI_KeyEvent(localClientNum, 0x1b, down);   // 0040b020 Menu_KeyEvent
                    return consumedEscape;
                }
                Demo_HandleInput(localClientNum, 0x1b, down);
                CL_ToggleMenu(localClientNum);
                return false;
            }
            throw new HksTrapException(0x00511f90, "CL_KeyEvent: Con_CancelAutoComplete (console catcher 1)");
        }
        not_escape:
        if ((Engine.clientUIActiveFlags >> 5 & 1) != 0 && IsScoreboardMenu_desc() && ConnectionState >= 10 && down != 0)
        {
            // 005f3090 / 00473980: ordinary keyboard keys are not consumed by this early
            // scoreboard handler. They still reach LUI and the +scores release binding.
            var cg = Engine.cgArray!;
            if (key == 0x14) { cg.ScoreboardPrevious(); return true; }
            if (key == 0x15) { cg.ScoreboardNext(); return true; }
            if (key == 3)
            {
                if (Engine.demoPlaying) return true;
                ulong xuid = cg.selectedGamerXuid;
                if (xuid != 0 && xuid != Engine.liveXuid)
                {
                    int state = LuiCod.CL_IsPlayerMuted_desc(0, xuid);
                    if (state == 1) UI_SetActiveMenu(localClientNum, 10);
                    else if (state is 0 or 4) LuiCod.Voice_SetMemberMuted(xuid, state == 0);
                    return true;
                }
            }
        }
        if (down != 0)
        {
            if ((catchers & 1) != 0)
                return false;
            if ((catchers & 0x20) != 0)
                throw new HksTrapException(0x0047d4e0, "CL_KeyEvent: Message_Key (the chat field, catcher 0x20)");
        }
        if ((catchers & 0x39) == 0)
            Demo_HandleInput(localClientNum, key, down);
        int controllerIndex = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        byte wasBinding = LuiCod.LUI_CoD_keyBindMode_desc(controllerIndex);
        if (down == 0 && swallowKeyUp_ == key)
        {
            swallowKeyUp_ = -1;
            return false;
        }
        bool consumed = LUIHoldsInput_desc(localClientNum);
        if (UiStarted)
        {
            if (LuiCod.LUI_CoD_KeyEvent(localClientNum, key, down, KeyCatchers))
                consumed = true;
            if (wasBinding != 0 && LuiCod.LUI_CoD_keyBindMode_desc(controllerIndex) == 0)
            {
                swallowKeyUp_ = key;
                return consumed;
            }
        }
        if (!consumed)
        {
            if (down == 0)
            {
                for (int i = 0; i < 2; ++i)
                {
                    int b = Engine.keyBindings[key, i];
                    if (b < 0x69 && (b & 1) != 0)
                        CL_ExecBinding(localClientNum, b + 1, key, 0.0f);
                }
                if ((KeyCatchers & 8) == 0)
                    return consumed;
                if (!UiStarted)
                    return consumed;
                UI_KeyEvent(localClientNum, key, 0);
                return consumed;
            }
        }
        else
        {
            int b = Engine.keyBindings[key, 0];
            if (down == 0)
            {
                if (b == 0x67)
                {
                    CL_ExecBinding(localClientNum, 0x68, key, 1.0f);
                    return consumed;
                }
            }
            else
            {
                byte[]? text = b == 0x79 ? "screenshotJpeg"u8.ToArray() : b == 0x7d ? "acceptLastGameInvite"u8.ToArray() : null;
                if (text != null)
                {
                    // 004e78c0 Cbuf_ExecuteBuffer(lcn, controller, NULL, text).
                    LuiCodSeam.LUI_CoD_T0Seam_CbufExecuteBuffer(localClientNum,
                        LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum), LuiCStr.Copy(text));
                    return consumed;
                }
            }
        }
        if ((KeyCatchers & 0x48) == 0 || Engine.currentMenuType == 8)
        {
            if (!consumed)
            {
                for (int i = 0; i < 2; ++i)
                {
                    int b = Engine.keyBindings[key, i];
                    if (b != 0)
                        CL_ExecBinding(localClientNum, b, key, 1.0f);
                    if (i == 0)
                        _ = CL_TranslateSpecialStateButton(localClientNum, key);   // 0047d96e: 0043ef00
                }
                return consumed;
            }
            if (Engine.keyBindings[key, 0] == 0x67)
                CL_ExecBinding(localClientNum, 0x67, key, 1.0f);
        }
        else if (UiStarted)
        {
            UI_KeyEvent(localClientNum, key, down);
        }
        return consumed;
    }

    // t6mp 00645a70 (desc): LUI holds the input: the controller's LUI input-lock byte (034263b8 + ctl * 0x24) or key
    // catcher 0x10.
    bool LUIHoldsInput_desc(int localClientNum)
    {
        int controllerIndex = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        return LuiCod.LUI_CoD_ControllerInputByte(controllerIndex, LuiCod.ControllerInput_stickEvents) != 0 ||
               (KeyCatchers & 0x10) != 0;
    }

    // The viewport and player-command owner must use the same source input lock as
    // CL_KeyEvent. Key_SetCatcher can replace catchers without clearing the LUI byte.
    internal bool GameplayInputOwned => LUIHoldsInput_desc(0);

    // t6mp 0067a720 (desc): the scoreboard / gamercard / mute-error menu (menu types 8, 9, 10) is current.
    bool IsScoreboardMenu_desc() => Engine.currentMenuType is 8 or 9 or 10;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0040b020: UI_KeyEvent (Menu_KeyEvent; engine UI_KeyEvent server 006b3d60), the legacy menuDef key handler
    // over uiInfo.uiDC (UiContext 02956228):
    //   Com_LocalClient_GetControllerIndex(lcn) (006678c0, result unused);
    //   if (dc.menuCount (+0x14f4 = 0295771c) == 0) return;
    //   menu = Menu_GetFocused(dc) (00683930: the top-down walk of menuStack[openMenuCount] (+0x14f8 / +0x1578) for a
    //   visible, focused menu; NULL when none is open);
    //   menu != NULL: the input-allowed test 00449650, Menu_HandleKey 00708420 / 006d6970, the catcher-0x48 path
    //   5eefd0, then Menu_GetFocused again;
    //   menu == NULL (or none focused afterwards): when Key_IsCatcherActive(lcn, 8) (006ba590) and
    //   Com_LocalClient_IsBeingUsed(lcn) (00598260): Key_ClearStates 004584b0 unless the menu type (029583f8) is 8,
    //   then 0065a300(0) (cl_paused = 0) in both cases.
    // The port runs no legacy menus: UI_LoadMenus never runs, so dc.menuCount is 0 and no menu can be open or focused
    // (retail's front end reaches the same no-op through Menu_GetFocused == NULL with catcher 8 clear, since LUI
    // holds the input with catcher 0x10). A focused legacy menu stays a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    int LegacyUiMenuCount => Engine.LegacyUiMenuCount;
    static readonly int LegacyUiOpenMenuCount = 0;  // uiInfo.uiDC.openMenuCount

    void UI_KeyEvent(int localClientNum, int key, int down)
    {
        _ = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);   // 006678c0
        if (LegacyUiMenuCount == 0)
            return;
        if (LegacyUiOpenMenuCount != 0)
            throw new HksTrapException(0x00683930, "UI_KeyEvent: a focused legacy menuDef (Menu_HandleKey) is not ported");
        // 0040b0cb..0040b109: no focused menu, catcher 8 and the local client in use: the key states are cleared
        // (Key_ClearStates 004584b0) unless the current menu is the scoreboard (type 8, whose +scores key must stay
        // down), and the client is unpaused: 0065a300(0) = Dvar_SetInt(cl_paused (02562b70), 0) (004100c0).
        if (Key_IsCatcherActive(localClientNum, 8) && LuiCodSeam.Com_LocalClient_IsBeingUsed(localClientNum))
        {
            _ = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);   // 006678c0
            if (Engine.currentMenuType != 8)
                Key_ClearStates(localClientNum);
            Dvars.Dvar_SetIntFromSource(Dvars.Dvar_FindVar("cl_paused"u8) ??
                throw new HksTrapException(0x0065a318, "UI_KeyEvent: cl_paused is not registered"), 0, DvarSetSource.Internal);
        }
    }

    // t6mp 006ba590: Key_IsCatcherActive: lcn -1 -> false, else clientUIActives[0].keyCatchers (011c7844) & mask != 0.
    bool Key_IsCatcherActive(int localClientNum, uint mask) => localClientNum != -1 && (Engine.keyCatchers & mask) != 0;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0043ef00: CL_TranslateSpecialStateButton(lcn, button) (disassembly 0043ef00..0043ef72; engine name from the
    // server's cl_input.obj 004ce7e0, the same body), called by CL_KeyEvent's key-down binding loop after binding[0]
    // (0047d96e). cgArray (0113f18c) is dereferenced unchecked. In killcam (cg->inKillCam +0x69928 != 0): button 3 runs
    // CL_ExecBinding(lcn, 0xb, 3, 1.0) and CL_ExecBinding(lcn, 0xc, 3, 0.0) (004a5a20) and returns true; any other
    // button false. Otherwise, predictedPlayerState.pm_type (+0x480ac) == 5 or its otherFlags (+0x480c0) & 2:
    // CL_SpectatorInput (007e6800, EAX = button, ESI = lcn); else false. The result is unused by CL_KeyEvent.
    // Retail allocates cgArray at Com_Init already (0088dff0 -> CL_AllocatePerLocalClientMemory 00651a50 -> 007ecc40 ->
    // 005e1730 "cgArray"), so the front end reaches here with a zeroed cg_t (false).
    // ---------------------------------------------------------------------------------------------------------------
    bool CL_TranslateSpecialStateButton(int localClientNum, int button)
    {
        var cg = Engine.cgArray ?? throw new HksTrapException(0x0043ef00,
            "CL_TranslateSpecialStateButton: cgArray is NULL (retail allocates it at Com_Init, 0088dff0 -> 00651a50)");
        if (cg.inKillCam != 0)
        {
            if (button != 3)
                return false;
            CL_ExecBinding(localClientNum, 0xb, 3, 1.0f);
            CL_ExecBinding(localClientNum, 0xc, 3, 0.0f);
            return true;
        }
        // The actual predicted owner can differ from the received next snapshot.
        LuiCodPlayerState predicted = cg.predictedPlayerState;
        if (predicted.pm_type != 5 && (predicted.otherFlags & 2) == 0)
            return false;
        // CL_SpectatorInput (source_part29.cpp:11) only handles cycle-prev, cycle-next and view-toggle keys.
        if (button != 5 && button != 200 && button != 6 && button != 201 && button != 4 && button != 202)
            return false;
        int binding = button is 5 or 200 ? 37 : button is 6 or 201 ? 35 : 39;
        CL_ExecBinding(localClientNum, binding, button, 1f);
        CL_ExecBinding(localClientNum, binding + 1, button, 0f);
        if (binding == 39)
            Engine.AnimateLegacyHudUi(localClientNum, "hud_spectator", "SpecViewToggle", "Flash", 1);
        else
        {
            Engine.AnimateLegacyHudUi(localClientNum, "hud_spectator", binding == 37 ? "CyclePrev" : "CycleNext", "Flash", 1);
            Engine.AnimateLegacyHudUi(localClientNum, "hud_spectator", "SpectatorName", "Flash", 1);
            Engine.AnimateLegacyHudUi(localClientNum, "spectatingPlayerCard", "spectatingPlayerSlide",
                binding == 37 ? "StartRight" : "StartLeft", 1);
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004d0f90: CL_ToggleMenu (the cg menu-toggle time, then in game (connectionState 10) the in-game menu toggle
    // through UI_SetActiveMenu 3 / 0). On the frontend (no cgame, not CA_ACTIVE) it does nothing.
    // ---------------------------------------------------------------------------------------------------------------
    void CL_ToggleMenu(int localClientNum)
    {
        if (Engine.cgArray is { } cg)
            cg.menuToggleTime = cg.time;
        if (ConnectionState != 10)
            return;
        if ((KeyCatchers & 8) != 0 && Engine.currentMenuType == 3)
            UI_SetActiveMenu(localClientNum, 0);
        else if (KeyCatchers == 0 &&
                 ((Engine.clientUIActiveFlags & 0x20) == 0 || Engine.demoPlaying ||
                  (Engine.cgArray!.serverVisibilityBits & 0x1000) == 0))
            UI_SetActiveMenu(localClientNum, 3);
    }

    // ===========================================================================
    // server 004db4d0: CL_CharEvent (the client links the engine's body). Chars never reach LUI: the console (catcher
    // 1 or CA_DISCONNECTED), the chat field (0x20) or the legacy menus (8, as key | 0x400).
    // ===========================================================================
    /// <summary>A character event (Com_EventLoop's SE_CHAR -> CL_CharEvent).</summary>
    public void CharEvent(int key)
    {
        using (Enter())
        {
            if (key == 0x60 || key == 0x7e)
                return;
            if ((KeyCatchers & 1) != 0)
                throw new HksTrapException(0x004db4d0, "CL_CharEvent: the console field (catcher 1) is not ported");
            if ((KeyCatchers & 0x20) != 0)
                throw new HksTrapException(0x004db4d0, "CL_CharEvent: the chat field (catcher 0x20) is not ported");
            if ((KeyCatchers & 8) != 0)
            {
                UI_KeyEvent(0, key | 0x400, 1);
                return;
            }
            if (ConnectionState == 0)
                ConsoleChar?.Invoke(key);   // CL_ConsoleCharEvent: the console's input line (the host's console)
        }
    }

    /// <summary>CL_ConsoleCharEvent's input line (the host's console); null: no console.</summary>
    public Action<int>? ConsoleChar;

    // ===========================================================================
    // t6mp 005063d0: CL_MouseEvent (the reference's client transcription): the tiled-capture projection zoom test (off:
    // r_projectionZoom is only set by the tiled screenshot path), UI_UpdateMouseScreenPosition, then for a real motion
    // the legacy menu arm (catchers 0x48, not the scoreboard) and the LUI arm (catcher 0x10: LUI_CoD_MouseMove at
    // 00506447, sample swallowed).
    // ===========================================================================
    /// <summary>A mouse motion: window position (<paramref name="x"/>, <paramref name="y"/>) and the relative delta.
    /// Returns 1 when the sample went to the game (a recenter request), 0 when the UI took it.</summary>
    public int MouseMove(int x, int y, int dx, int dy)
    {
        using (Enter())
        {
            UiMouseX = x;   // UI_UpdateMouseScreenPosition (the legacy UI cursor)
            UiMouseY = y;
            if (dx != 0 || dy != 0)
            {
                if ((KeyCatchers & 0x48) != 0 && Engine.currentMenuType != 8)
                    throw new HksTrapException(0x005063d0, "CL_MouseEvent: Display_MouseMove (the legacy menuDef system)");
                if ((KeyCatchers & 0x10) != 0)
                {
                    LuiCod.LUI_CoD_MouseMove(0, x, y);
                    return 0;
                }
            }
            MouseDx += dx;   // mouseIn (the game's mouse look)
            MouseDy += dy;
            return 1;
        }
    }

    /// <summary>The legacy UI cursor (UI_UpdateMouseScreenPosition) and the accumulated game mouse motion (mouseIn).</summary>
    public int UiMouseX, UiMouseY, MouseDx, MouseDy;

    /// <summary>A mouse button (0 = MOUSE1 .. 4 = MOUSE5): the key event 200 + button.</summary>
    public bool MouseButton(int button, bool down) => KeyEvent(200 + button, down);

    /// <summary>A wheel notch (Win32 WM_MOUSEWHEEL queues MWHEELUP 0xce / MWHEELDOWN 0xcd down then up).</summary>
    public void Wheel(int delta)
    {
        int key = delta > 0 ? 0xce : 0xcd;
        KeyEvent(key, true);
        KeyEvent(key, false);
    }

    /// <summary>The gamepad sticks as CL_GamepadAxisValue reads them (virtual axes 0 / 1 left x / y, 3 / 4 right x /
    /// y, each in [-1, 1]); LUI_CoD_UpdateStickInput sends them on the next frame.</summary>
    public void Stick(float leftX, float leftY, float rightX, float rightY)
    {
        Engine.gamepadAxisValues[0] = Math.Clamp(leftX, -1.0f, 1.0f);
        Engine.gamepadAxisValues[1] = Math.Clamp(leftY, -1.0f, 1.0f);
        Engine.gamepadAxisValues[3] = Math.Clamp(rightX, -1.0f, 1.0f);
        Engine.gamepadAxisValues[4] = Math.Clamp(rightY, -1.0f, 1.0f);
    }

    // ===========================================================================
    // t6mp 005c2cb0: UI_SetActiveMenu (the LUI variant). Cases 0 (close the legacy menus) and 1 (the main menu:
    // release local client 0 unless a party or the matchmaking object holds it, "open_menu" {menuName = "MainMenu",
    // controller}, the error popup) are transcribed; the other cases t6mp has (2, 3, 8, 0xb, 0xc, 0xd, 0xf, 0x10, 0x12,
    // 0x13, 0x14, 0x15, 0x16, 0x19: lobbies, in-game, scoreboard, theater) are loud traps; any other value returns 0.
    // ===========================================================================
    /// <summary>UI_SetActiveMenu(local client 0, <paramref name="menu"/>) (uiMenuCommand_t).</summary>
    public int SetActiveMenu(int menu)
    {
        using (Enter())
            return UI_SetActiveMenu(0, menu);
    }

    int UI_SetActiveMenu(int localClientNum, int menu)
    {
        Engine.currentMenuType = menu;
        if (menu is not (0 or 1 or 2 or 3 or 8 or 0xb or 0xc or 0xd or 0xf or 0x10 or 0x12 or 0x13 or 0x14 or 0x15 or 0x16 or 0x19))
            return 0;
        int controllerIndex = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        switch (menu)
        {
            case 0:
                // 005c30e6: the real uiDC registry controls this gate, separately
                // from cgDC's HUD lists. Closing removes only the source UI catcher.
                if (LegacyUiMenuCount < 1) return 0;
                LuiCodSeam.LUI_CoD_T1Seam_ClearKeyCatchers(localClientNum, 0xfffffff7u);
                Dvars.Dvar_SetIntFromSource(Dvars.Current.Dvar_FindVar("cl_paused"u8), 0, DvarSetSource.Internal);
                Engine.CloseLegacyUiMenus();
                return 1;
            case 1:
                // 005c2cf7: neither party running (0048c410(g_partyData), 0048c410(g_lobbyData)) and the prober
                // (*00d4a5f8) not mid-search: its mode (0063fd20) != 3, or 004b87c0(prober, 2) == 1.
                if (!LuiCodParty.Party_IsRunning(LuiCodParty.g_partyData) && !LuiCodParty.Party_IsRunning(LuiCodParty.g_lobbyData)
                    && (LuiCodParty.PartyProber_GetMode_desc() != 3 || LuiCodParty.PartyProber_GetStatus_desc(2) == 1))
                    CL_UI_ReleaseLocalClient0_desc();
                if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controllerIndex)), "open_menu"u8, LUI_luaVM) != 0)
                {
                    LUI_SetTableString("menuName"u8, "MainMenu"u8, LUI_luaVM);
                    LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
                    LUI_EndEvent(LUI_luaVM);
                }
                UI_OpenErrorPopup(localClientNum);
                return 1;
            case 2:
                // 005c2cb0 case 2, the main lobby [recomp lui_cod_ui_lobby_mp.cpp UI_SetActiveMenu_MainLobby]: UI_SetupLobby(lcn, true, "MainLobby", 9, party_maxplayers_partylobby,
                // party_maxlocalplayers_playermatch, true); Com_SessionMode_ResetModes (bits 2, 3, 1, 0 cleared); the online session mode set; UI_OpenErrorPopup. (UI_SetupLobby already
                // opened the menu and its error popup.)
                UI_SetupLobby(localClientNum, true, "MainLobby"u8, 9, LobbyDvar("party_maxplayers_partylobby"), LobbyDvar("party_maxlocalplayers_playermatch"), true);
                Engine.sessionModeState &= unchecked((int)0xfffffff0);
                Engine.sessionModeState |= 4;
                UI_OpenErrorPopup(localClientNum);
                return 1;
            case 3:
                if (Engine.demoPlaying)
                    throw new HksTrapException(0x005c2e5d, "demo in-game menu requires demo rendering/preview/pause state");
                PublishMatchMenu(localClientNum, "open_ingame_menu"u8, unpausable: true);
                return 1;
            case 8:
                PublishMatchMenu(localClientNum, "open_scoreboard_menu"u8);
                if (!LuiCod.IsSpectatingOrDemoFreeCam_desc(localClientNum))
                    Engine.keyCatchers = 8; // Key_SetCatcher; Lua can subsequently add its LUI catcher.
                Engine.CloseLegacyUiMenus();
                return 1;
            case 0x14:
                return UI_SetActiveMenu_SystemLinkLobby(localClientNum);   // 005c333c (LuiCodHost.FrontEndReturn.cs)
            // The lobby cases of t6mp 005c2cb0 [recomp cl_ui_setactivemenu_lobbies.cpp: server 006b6250 / t6mp 005c3215..005c32e4]: UI_SetupLobby(lcn, isParty, menu, gameMode, maxPlayers, maxLocal, stopDemo).
            case 0xb:
                UI_SetupLobby(localClientNum, false, "SplitscreenGameLobby"u8, 2, LobbyDvar("party_maxlocalplayers_local_splitscreen"), LobbyDvar("party_maxlocalplayers_local_splitscreen"), true);
                return 1;
            case 0xd:
                UI_SetupLobby(localClientNum, true, "PlayerMatchPartyLobby"u8, 0, LobbyDvar("party_maxplayers_partylobby"), LobbyDvar("party_maxlocalplayers_playermatch"), true);
                return 1;
            case 0xf:
                UI_SetupLobby(localClientNum, true, "LeaguePlayPartyLobby"u8, 6, LobbyDvar("party_maxplayers_partylobby"), LobbyDvar("party_maxlocalplayers_leaguematch"), true);
                return 1;
            case 0x10:
                UI_SetupLobby(localClientNum, false, "PublicGameLobby"u8, 0, null, LobbyDvar("party_maxlocalplayers_playermatch"), true);
                return 1;
            case 0x12:
                UI_SetupLobby(localClientNum, false, "PrivateOnlineGameLobby"u8, 1, LobbyDvar("party_maxplayers_privatematch"), LobbyDvar("party_maxlocalplayers_privatematch"), true);
                return 1;
            case 0x13:
                UI_SetupLobby(localClientNum, false, "LeagueGameLobby"u8, 6, null, LobbyDvar("party_maxlocalplayers_leaguematch"), true);
                return 1;
            case 0x15:
                UI_SetupLobby(localClientNum, false, "TheaterLobby"u8, 5, LobbyDvar("party_maxplayers_theater"), LobbyDvar("party_maxlocalplayers_theater"), false);
                LUI_CoD_SystemNeedsUpdate(controllerIndex, 2);
                return 1;
            default:
                throw new HksTrapException(0x005c2cb0, $"UI_SetActiveMenu case {menu} is not transcribed yet");
        }
    }

    static Dvar? LobbyDvar(string name) => Dvars.Current.Dvar_FindVar(System.Text.Encoding.ASCII.GetBytes(name));

    // t6mp 005c2e5d / 005c312e: both menus are authored Lua under the script main menu.
    void PublishMatchMenu(int localClientNum, ReadOnlySpan<byte> name, bool unpausable = false)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), name, LUI_luaVM) == 0)
            return;
        LUI_SetTableString("menuName"u8, Engine.cgArray?.scriptMainMenu ?? [], LUI_luaVM);
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        if (unpausable)
            LUI_SetTableInt("unpausable"u8, 1, LUI_luaVM);
        LUI_EndEvent(LUI_luaVM);
    }

    internal void ScoresDown(int localClientNum)
    {
        if (Engine.cgArray?.nextSnap == null)
            return;
        if (Engine.demoPlaying)
            throw new HksTrapException(0x00525100, "Demo_ShouldIgnoreScoreboardToggle needs the demo playback state");
        Engine.cgArray.showScores = 1;
        if (Engine.currentMenuType != 8)
            UI_SetActiveMenu(localClientNum, 8);
    }

    internal void ScoresUp(int localClientNum)
    {
        if (Engine.cgArray?.nextSnap == null)
            return;
        if (Engine.demoPlaying)
            throw new HksTrapException(0x00525100, "Demo_ShouldIgnoreScoreboardToggle needs the demo playback state");
        var cg = Engine.cgArray;
        if (IsScoreboardMenu_desc())
        {
            cg.showScores = 0;
            cg.scoresTop = -1;
            cg.scoreFadeTime = cg.time;
            cg.selectedGamerIndex = 0;
        }
        PublishMatchMenu(localClientNum, "close_scoreboard_menu"u8);
        if (Engine.currentMenuType == 8)
            UI_SetActiveMenu(localClientNum, 0);
    }

    internal void ToggleScores(int localClientNum)
    {
        if (Engine.cgArray?.nextSnap == null)
            return;
        bool shoutcaster = LuiCod.IsSpectatingOrDemoFreeCam_desc(localClientNum);
        if ((shoutcaster || (KeyCatchers & 8) != 0) && IsScoreboardMenu_desc())
            ScoresUp(localClientNum);
        else if (shoutcaster || KeyCatchers == 0)
            ScoresDown(localClientNum);
        Engine.cgArray.ammoFadeTime = Engine.cgArray.time;
    }

    // t6mp 00502560 (desc): local client 0 back to "not in use" on the main menu: CUI active bit cleared, the used bit
    // too unless 011c7d69 is set.
    void CL_UI_ReleaseLocalClient0_desc()
    {
        CL_SetLocalClientActive_desc(0, false);
        if (!clByte011c7d69_)
            Com_LocalClient_SetBeingUsed(0, false);
        clByte011c7d69_ = false;
    }

    // t6mp 00554840 (desc): the local client's CUI active bit (clientUIActives[lcn].flags & 1); clearing it while
    // connected (connectionState >= 4) first disconnects (004a2ee0 CL_Disconnect), then splitscreen_playerCount = 1.
    void CL_SetLocalClientActive_desc(int localClientNum, bool active)
    {
        if (((Engine.clientUIActiveFlags & 1) != 0) == active)
            return;
        if (!active)
        {
            if (ConnectionState >= 4)
                throw new HksTrapException(0x004a2ee0, "CL_Disconnect is not transcribed yet");
            Engine.clientUIActiveFlags &= ~1;
        }
        else
        {
            Engine.clientUIActiveFlags |= 1;
        }
        Dvars.Dvar_SetIntFromSource(Dvars.splitscreen_playerCount, 1, DvarSetSource.Internal);
    }

    // t6mp 00548b80: Com_LocalClient_SetBeingUsed (the client's, with the LUI event): the clientGameStates flag bit 0,
    // then "controller_used_start" / "controller_used_stop" {controller} on the controller's root.
    void Com_LocalClient_SetBeingUsed(int localClientNum, bool beingUsed)
    {
        if (localClientNum == -1)
            return;
        var state = Engine.clientGameStates[localClientNum];
        int controllerIndex = state.localClientNum == localClientNum ? state.controllerIndex : -1;
        ReadOnlySpan<byte> eventName;
        if (!beingUsed)
        {
            if ((state.flags & 1) == 0)
                return;
            state.flags &= ~1;
            eventName = "controller_used_stop"u8;
        }
        else
        {
            if ((state.flags & 1) != 0)
                return;
            state.flags |= 1;
            eventName = "controller_used_start"u8;
        }
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controllerIndex)), eventName, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // t6mp 00695540: UI_OpenErrorPopup: with ui_errorMessage non-empty and not ";", "open_error_popup" {controller} on
    // the controller's root.
    public void UI_OpenErrorPopup(int localClientNum)
    {
        var message = Dvars.Dvar_GetString(Dvars.ui_errorMessage);
        if (message.IsEmpty || CRuntime.StrnICmp(message, ";"u8, 0x7fffffff) == 0)
            return;
        int controllerIndex = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controllerIndex)), "open_error_popup"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controllerIndex, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }
}

internal sealed partial class LuiCodEngine
{
    // UI_InitUIInfos006b39a0 / UI_AddMenuList006d1a40. The frontend
    // display context has its own ordered registry; cgDC is a different owner.
    readonly SortedDictionary<uint, uint> legacyUiMenus = new();
    bool legacyIngameMenusLoaded;
    internal int LegacyUiMenuCount => legacyUiMenus.Count;

    // t6mp 0045bda0: UI_CloseFocusedMenu(lcn) over uiInfo.uiDC (02956228): Com_LocalClient_GetControllerIndex (006678c0);
    // nothing while dc.menuCount (0295771c) <= 0. With no focused menu (Menu_GetFocused 00683930 NULL): when
    // Key_IsCatcherActive(lcn, 8) (006ba590), Key_RemoveCatcher(lcn, -9) (00499410). A focused menu is closed through
    // 00476280(dc) == 0 -> 006d6970(lcn, dc), the menuDef owner the port does not run (trap).
    internal void UI_CloseFocusedMenu(int localClientNum)
    {
        _ = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (LegacyUiMenuCount <= 0)
            return;
        if (legacyMenuFocused)
            throw new HksTrapException(0x0045bde4, "UI_CloseFocusedMenu: closing a focused legacy menuDef (00476280 / 006d6970) is not ported");
        if (localClientNum != -1 && (keyCatchers & 8) != 0)
            LuiCodSeam.LUI_CoD_T1Seam_ClearKeyCatchers(localClientNum, 0xfffffff7u);
    }

    internal void ResetLegacyUiMenus()
    {
        legacyUiMenus.Clear();
        legacyIngameMenusLoaded = false;
        legacyMenuFocused = false;
    }

    internal void InitializeLegacyUiMenus()
    {
        ResetLegacyUiMenus();
        AddLegacyUiMenuList("ui_mp/code.txt");
        CloseLegacyUiMenus();
    }

    // CG_Init calls UI_LoadIngameMenus006b40f0 once per client/map.
    internal void LoadLegacyIngameUiMenus()
    {
        if (legacyIngameMenusLoaded) return;
        legacyIngameMenusLoaded = true;
        AddLegacyUiMenuList("ui_mp/ingame.txt");
        AddLegacyUiMenuList("ui_mp/patch_ingame_menus.txt");
    }

    void AddLegacyUiMenuList(string name)
    {
        if (Assets is null) return;
        var db = Assets.Database;
        var z = db.Memory;
        foreach (var list in db.AssetsOfType(XAssetType.MenuList).Where(asset => asset.Name == name))
        {
            int count = z.I32(list.Header + L.MenuList.menuCount);
            uint menus = z.U32(list.Header + L.MenuList.menus);
            for (int i = 0; i < count; ++i)
            {
                uint menu = z.U32(menus + (uint)i * 4);
                if (menu == 0 || legacyUiMenus.Values.Contains(menu)) continue;
                uint ptr = z.U32(menu + L.menuDef_t.window + L.windowDef_t.name);
                uint hash = ptr == 0 ? 0 : LegacyMenuHash(z.CString(ptr));
                // Source keeps the first name/hash and ignores duplicate lists.
                if (legacyUiMenus.ContainsKey(hash)) continue;
                if (legacyUiMenus.Count == 600)
                    throw new HksTrapException(0x006d1a40, "UI_AddMenuList exceeds the source 600-menu capacity");
                legacyUiMenus.Add(hash, menu);
                uint flags = menu + L.menuDef_t.window + L.windowDef_t.dynamicFlags;
                z.W32(flags, z.U32(flags) & 0xfffffff9u);
            }
        }
    }

    internal void CloseLegacyUiMenus()
    {
        // No legacy menu opener has been ported. Reject a captured focus rather
        // than silently omitting its close script/animation and stack transition.
        if (legacyMenuFocused)
            throw new HksTrapException(0x006bdf10, "Menus_CloseAll requires the focused legacy menu stack/close-script owner");
        if (Assets is null) return;
        var z = Assets.Database.Memory;
        // Menus_CloseAll with openMenuCount0 still clears focus/visible bits
        // for every registered menu. PC UI_CONTEXT_FRONTEND is0.
        foreach (uint menu in legacyUiMenus.Values)
        {
            uint flags = menu + L.menuDef_t.window + L.windowDef_t.dynamicFlags;
            z.W32(flags, z.U32(flags) & 0xfffffff9u);
        }
    }
}
