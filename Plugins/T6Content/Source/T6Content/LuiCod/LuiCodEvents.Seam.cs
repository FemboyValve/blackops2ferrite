using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The engine state and services the input path into LUI reads (LuiCodEvents.cs, LuiCodHost.Input.cs): the
// LUI_CoD_T1Seam_* event members of the BlackOps2 reconstruction's lui_cod_t1.h / lui_cod_t1_seam_client.cpp, with
// the engine data they index (playerKeys bindings, the keynames table of CL_InitKeyCommands, g_bindCommands, the
// gamepad axes). Defaults are the boot values the reference documents (lui_cod_t1_seam_standalone.cpp: gamepad axes
// 0, keyCatchers 0; lui_cod_t1_seam_client.cpp: the input-blocked byte and the on-screen keyboard .bss zero, no legacy
// menu, no demo, no cgame on the frontend).
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>t6mp 0304f7e5 (desc): the byte that makes LUI_CoD_KeyEvent swallow key presses (only writer 0068d170,
    /// not reached on the frontend): .bss zero.</summary>
    public byte inputBlocked;

    /// <summary>t6mp 0294e0a0 / 0294e0a8 / 0294e0b0 (desc): the PC on-screen keyboard's active flag, cursor position and
    /// overstrike flag. Idle (.bss zero): the Engine bindings that open it are not reached.</summary>
    public byte onScreenKeyboardActive, onScreenKeyboardOverstrike;
    public int onScreenKeyboardCursorPos;

    /// <summary>uiInfoArray[0].currentMenuType (t6mp 029583f8): UI_SetActiveMenu stores it. 0 at boot.</summary>
    public int currentMenuType;

    /// <summary>Menu_GetFocused(&amp;uiInfoArray[0].uiDC) != NULL (00683930): a legacy menuDef has focus. The frontend
    /// opens no legacy menu (LUI replaced them), so none.</summary>
    public bool legacyMenuFocused;

    /// <summary>demo.state == DEMO_STATE_PLAYING (00510790): no demo on the frontend.</summary>
    public bool demoPlaying;

    /// <summary>ZM0317a104 demo.playbackInited: fresh image BSS zero. Distinct
    /// from demo.state==PLAYING. Complete Demo_InitPlayback/Demo_End producers
    /// are not ported; consumers reject playback rather than invent jump data.</summary>
    public bool demoPlaybackInited;

    /// <summary>playerKeys[lcn].keys[key].binding[slot] (t6mp 011bf04c + lcn * 0x1128 + key * 16 + slot * 4; Bind_t,
    /// 0 = BIND_VOID). No binding at boot until the host execs a bindings file.</summary>
    public readonly int[,] keyBindings = new int[256, 2];

    /// <summary>The bindings-modified byte (t6mp 02a1a90d) Key_SetBinding raises (Com_Frame writes bindings_mp.bdg).</summary>
    public bool bindingsModified;

    /// <summary>CL_GamepadAxisValue(lcn, virtualAxis) results per virtual axis (0 LSTICK_X, 1 LSTICK_Y, 3 RSTICK_X,
    /// 4 RSTICK_Y ...): the host's gamepad after the engine's axis mapping (gaGlobs virtualAxes / axisSameStick,
    /// t6mp 00658b30, clamped to [-1, 1]). 0 at boot.</summary>
    public readonly float[] gamepadAxisValues = new float[8];
}

internal static partial class LuiCod
{
    // t6mp 00658b30: CL_GamepadAxisValue (the host supplies the mapped values, see LuiCodEngine.gamepadAxisValues).
    static float CL_GamepadAxisValue(int localClientNum, int virtualAxis)
    {
        _ = localClientNum;
        return LuiCodEngine.Current.gamepadAxisValues[virtualAxis];
    }

    // t6mp 00476cf0: the UI context of the local client (&uiInfoArray[0].uiDC): never NULL on PC.
    static bool UIContextForLocalClient(int localClientNum)
    {
        _ = localClientNum;
        return true;
    }

    // t6mp 00589ba0 (desc): uiInfoArray[0].currentMenuType.
    static int CurrentMenuType(int localClientNum)
    {
        _ = localClientNum;
        return LuiCodEngine.Current.currentMenuType;
    }

    // t6mp 00683930: Menu_GetFocused(dc) != NULL.
    static bool MenuGetFocused() => LuiCodEngine.Current.legacyMenuFocused;

    // t6mp 0065cd80 (desc): spectating or demo free-cam: with cgArray and cgArray->nextSnap, the local clientinfo's team
    // (cg->bgs.clientinfo[cg->clientNum].team, +0x69a8c) is TEAM_SPECTATOR (9) or Demo_IsShoutcastMode (005184a0);
    // otherwise false.
    internal static bool IsSpectatingOrDemoFreeCam_desc(int localClientNum)
    {
        _ = localClientNum;
        var cg = LuiCodEngine.Current.cgArray;
        if (cg == null || cg.nextSnap == null)
            return false;
        return cg.clientinfo[cg.clientNum].team == 9 || Demo_IsShoutcastMode();
    }

    // t6mp 005184a0: Demo_IsShoutcastMode: false unless a demo plays (00510790); then the playback mode byte
    // (030f4408) bit 2. The port plays no demo.
    internal static bool Demo_IsShoutcastMode()
    {
        if (!DemoIsPlaying())
            return false;
        throw new HksTrapException(0x005184aa, "Demo_IsShoutcastMode: demo playback is not transcribed");
    }

    // t6mp 00510790: demo.state == DEMO_STATE_PLAYING.
    static bool DemoIsPlaying() => LuiCodEngine.Current.demoPlaying;

    // t6mp 005293b0 (desc): the on-screen keyboard's edit-field key handler. UNRESOLVED in the reference (not
    // transcribed; reached only while the keyboard is active, which nothing on the frontend makes it): a loud trap.
    static bool OnScreenKeyboardEditKey(int localClientNum, int key) =>
        throw new HksTrapException(0x005293b0, "on-screen keyboard key is not transcribed yet");

    // t6mp 0058a7d0 (desc): playerKeys[lcn].keys[key].binding[slot].
    public static int GetKeyBinding(int localClientNum, int key, int slot)
    {
        _ = localClientNum;
        return LuiCodEngine.Current.keyBindings[key, slot];
    }

    // t6mp 004bba30 (desc): key != -1 -> the bindings-modified byte (02a1a90d) = 1 and
    // playerKeys[lcn].keys[key].binding[slot] = binding.
    public static void SetKeyBinding(int localClientNum, int key, int binding, int slot)
    {
        _ = localClientNum;
        if (key == -1)
            return;
        var e = LuiCodEngine.Current;
        e.bindingsModified = true;
        e.keyBindings[key, slot] = binding;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007eab50 -> 007eaa10 (desc): the first two keys whose binding in `slot` is `binding`, scanning 0..255; with
    // gamepad input last only controller buttons count, otherwise only the other keys. binding 0 -> 0 without touching
    // the array.
    // ---------------------------------------------------------------------------------------------------------------
    static int GetKeysForBinding(int localClientNum, int binding, Span<int> twoKeys, int slot)
    {
        if (binding == 0)
            return 0;
        int count = 0;
        twoKeys[1] = -1;
        twoKeys[0] = -1;
        for (int key = 0; key < 0x100; ++key)
        {
            bool gamepadLast = LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) == 0;   // LAST_INPUT_GAMEPAD
            bool controllerButton = Key_IsControllerButton_t6(key);
            if (gamepadLast ? controllerButton : !controllerButton)
            {
                if (GetKeyBinding(localClientNum, key, slot) == binding)
                {
                    twoKeys[count] = key;
                    count = count + 1;
                    if (count == 2)
                        return 2;
                }
            }
        }
        return count;
    }

    // t6mp 005b8190 (desc): the command name of a binding, the table 00d492a0 = the engine's g_bindCommands.
    public static byte[] BindCommandName(int binding) => g_bindCommands[binding];

    // ---------------------------------------------------------------------------------------------------------------
    // g_bindCommands (t6mp 00d492a0; the engine's table at server 00bd6ac8, read from the server image: 126 entries,
    // the "+cmd" / "-cmd" pairs then the one-shot commands). The reference's seam indexes the engine's table for
    // t6mp's (lui_cod_t1_seam_client.cpp: "the engine's g_bindCommands"); the key path's own constants agree (0x11 /
    // 0x13 / 0x15 = "+actionslot 1/2/3" in 0050cab0, 0x67 "+talk", 0x79 "screenshotJpeg", 0x7d "acceptLastGameInvite"
    // in CL_KeyEvent).
    // ---------------------------------------------------------------------------------------------------------------
    public static readonly byte[][] g_bindCommands =
    [
        ""u8.ToArray(), "+attack"u8.ToArray(), "-attack"u8.ToArray(), "+melee"u8.ToArray(), "-melee"u8.ToArray(), "+frag"u8.ToArray(),
        "-frag"u8.ToArray(), "+smoke"u8.ToArray(), "-smoke"u8.ToArray(), "+breath_sprint"u8.ToArray(), "-breath_sprint"u8.ToArray(), "+usereload"u8.ToArray(),
        "-usereload"u8.ToArray(), "+speed_throw"u8.ToArray(), "-speed_throw"u8.ToArray(), "+toggleads_throw"u8.ToArray(), "-toggleads_throw"u8.ToArray(), "+actionslot 1"u8.ToArray(),
        "-actionslot 1"u8.ToArray(), "+actionslot 2"u8.ToArray(), "-actionslot 2"u8.ToArray(), "+actionslot 3"u8.ToArray(), "-actionslot 3"u8.ToArray(), "+actionslot 4"u8.ToArray(),
        "-actionslot 4"u8.ToArray(), "+actionslot 5"u8.ToArray(), "-actionslot 5"u8.ToArray(), "+actionslot 6"u8.ToArray(), "-actionslot 6"u8.ToArray(), "+actionslot 7"u8.ToArray(),
        "-actionslot 7"u8.ToArray(), "+stance"u8.ToArray(), "-stance"u8.ToArray(), "+gostand"u8.ToArray(), "-gostand"u8.ToArray(), "+specNext"u8.ToArray(),
        "-specNext"u8.ToArray(), "+specPrev"u8.ToArray(), "-specPrev"u8.ToArray(), "+togglePrev"u8.ToArray(), "-togglePrev"u8.ToArray(), "+melee_zoom"u8.ToArray(),
        "-melee_zoom"u8.ToArray(), "+changezoom"u8.ToArray(), "-changezoom"u8.ToArray(), "+weapnext_inventory"u8.ToArray(), "-weapnext_inventory"u8.ToArray(), "+gas"u8.ToArray(),
        "-gas"u8.ToArray(), "+reverse"u8.ToArray(), "-reverse"u8.ToArray(), "+handbrake"u8.ToArray(), "-handbrake"u8.ToArray(), "+vehicleattack"u8.ToArray(),
        "-vehcileattack"u8.ToArray(), "+vehicleattacksecond"u8.ToArray(), "-vehicleattacksecond"u8.ToArray(), "+vehicleboost"u8.ToArray(), "-vehicleboost"u8.ToArray(), "+vehiclemoveup"u8.ToArray(),
        "-vehiclemoveup"u8.ToArray(), "+vehiclemovedown"u8.ToArray(), "-vehiclemovedown"u8.ToArray(), "+switchseat"u8.ToArray(), "-switchseat"u8.ToArray(), "+forward"u8.ToArray(),
        "-forward"u8.ToArray(), "+back"u8.ToArray(), "-back"u8.ToArray(), "+moveleft"u8.ToArray(), "-moveleft"u8.ToArray(), "+moveright"u8.ToArray(),
        "-moveright"u8.ToArray(), "+movedown"u8.ToArray(), "-movedown"u8.ToArray(), "+left"u8.ToArray(), "-left"u8.ToArray(), "+right"u8.ToArray(),
        "-right"u8.ToArray(), "+lookup"u8.ToArray(), "-lookup"u8.ToArray(), "+lookdown"u8.ToArray(), "-lookdown"u8.ToArray(), "+strafe"u8.ToArray(),
        "-strafe"u8.ToArray(), "+holdbreath"u8.ToArray(), "-holdbreath"u8.ToArray(), "+activate"u8.ToArray(), "-activate"u8.ToArray(), "+reload"u8.ToArray(),
        "-reload"u8.ToArray(), "+prone"u8.ToArray(), "-prone"u8.ToArray(), "+mlook"u8.ToArray(), "-mlook"u8.ToArray(), "+sprint"u8.ToArray(),
        "-sprint"u8.ToArray(), "+scores"u8.ToArray(), "-scores"u8.ToArray(), "+leanleft"u8.ToArray(), "-leanleft"u8.ToArray(), "+leanright"u8.ToArray(),
        "-leanright"u8.ToArray(), "+talk"u8.ToArray(), "-talk"u8.ToArray(), "togglemenu"u8.ToArray(), "weapnext"u8.ToArray(), "pause"u8.ToArray(),
        "chatmodepublic"u8.ToArray(), "chatmodeteam"u8.ToArray(), "inventory"u8.ToArray(), "weapprev"u8.ToArray(), "centerview"u8.ToArray(), "togglecrouch"u8.ToArray(),
        "toggleprone"u8.ToArray(), "goprone"u8.ToArray(), "gocrouch"u8.ToArray(), "toggleads"u8.ToArray(), "leaveads"u8.ToArray(), "vote yes"u8.ToArray(),
        "vote no"u8.ToArray(), "screenshotJpeg"u8.ToArray(), "togglescores"u8.ToArray(), "skip"u8.ToArray(), "chooseclass_hotkey"u8.ToArray(), "acceptLastGameInvite"u8.ToArray(),
    ];

    // ---------------------------------------------------------------------------------------------------------------
    // keynames[256] as CL_InitKeyCommands (server 004da530, cl_keys.obj) fills it.
    // ---------------------------------------------------------------------------------------------------------------
    static readonly byte[]?[] keynames = BuildKeynames();

    static byte[]?[] BuildKeynames()
    {
        var k = new byte[]?[256];
        void S(int i, string s) => k[i] = System.Text.Encoding.ASCII.GetBytes(s);
        S(9, "TAB"); S(0xd, "ENTER"); S(0x1b, "ESCAPE"); S(0x20, "SPACE"); S(0x7f, "BACKSPACE");
        S(0x9a, "UPARROW"); S(0x9b, "DOWNARROW"); S(0x9c, "LEFTARROW"); S(0x9d, "RIGHTARROW");
        S(0x9e, "ALT"); S(0x9f, "CTRL"); S(0xa0, "SHIFT"); S(0x97, "CAPSLOCK");
        S(0xa7, "F1"); S(0xa8, "F2"); S(0xa9, "F3"); S(0xaa, "F4"); S(0xab, "F5"); S(0xac, "F6");
        S(0xad, "F7"); S(0xae, "F8"); S(0xaf, "F9"); S(0xb0, "F10"); S(0xb1, "F11"); S(0xb2, "F12");
        S(0xa1, "INS"); S(0xa2, "DEL"); S(0xa3, "PGDN"); S(0xa4, "PGUP"); S(0xa5, "HOME"); S(0xa6, "END");
        S(200, "MOUSE1"); S(0xc9, "MOUSE2"); S(0xca, "MOUSE3"); S(0xcb, "MOUSE4"); S(0xcc, "MOUSE5");
        S(0xce, "MWHEELUP"); S(0xcd, "MWHEELDOWN");
        S(1, "BUTTON_A"); S(2, "BUTTON_B"); S(3, "BUTTON_X"); S(4, "BUTTON_Y"); S(5, "BUTTON_LSHLDR"); S(6, "BUTTON_RSHLDR");
        S(0xe, "BUTTON_START"); S(0xf, "BUTTON_BACK"); S(0x10, "BUTTON_LSTICK"); S(0x11, "BUTTON_RSTICK");
        S(0x13, "BUTTON_RTRIG"); S(0x12, "BUTTON_LTRIG");
        S(0x14, "DPAD_UP"); S(0x15, "DPAD_DOWN"); S(0x16, "DPAD_LEFT"); S(0x17, "DPAD_RIGHT");
        S(0x1c, "APAD_UP"); S(0x1d, "APAD_DOWN"); S(0x1e, "APAD_LEFT"); S(0x1f, "APAD_RIGHT");
        for (int i = 0; i < 16; ++i)
            S(0xcf + i, "AUX" + (i + 1));
        S(0xb6, "KP_HOME"); S(0xb7, "KP_UPARROW"); S(0xb8, "KP_PGUP"); S(0xb9, "KP_LEFTARROW"); S(0xba, "KP_5");
        S(0xbb, "KP_RIGHTARROW"); S(0xbc, "KP_END"); S(0xbd, "KP_DOWNARROW"); S(0xbe, "KP_PGDN"); S(0xbf, "KP_ENTER");
        S(0xc0, "KP_INS"); S(0xc1, "KP_DEL"); S(0xc2, "KP_SLASH"); S(0xc3, "KP_MINUS"); S(0xc4, "KP_PLUS");
        S(0xc5, "KP_NUMLOCK"); S(0xc6, "KP_STAR"); S(199, "KP_EQUALS"); S(0x99, "PAUSE"); S(0x3b, "SEMICOLON");
        S(0x96, "COMMAND");
        string[] high = ["181", "191", "223", "224", "225", "228", "229", "230", "231", "232", "233", "236", "241", "242",
                         "243", "246", "248", "249", "250", "252"];
        for (int i = 0; i < high.Length; ++i)
            S(0x80 + i, high[i]);
        return k;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0064ceb0: Key_KeynumToString (PC: an unused first argument, then key and translate). -1 ->
    // "<KEY NOT FOUND>" first; the rest is the engine's Key_KeynumToString (server 004d9aa0): out of range ->
    // "<OUT OF RANGE>"; printable 0x21..0x7e except '"' -> the upper-cased character (';' only when translating);
    // keynames[key]; else "0x" + two lower-case hex digits. Returns a fresh buffer (retail's tinystr is a static).
    // The translate != 0 arm (keyNumberToName, mouseKeyNumToName, keynames_localized) is not reached by
    // LUI_CoD_KeyEvent and stays a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public static byte[] Key_KeynumToString_t6(int localClientNum, int key, int translate)
    {
        _ = localClientNum;
        if (key == -1)
            return "<KEY NOT FOUND>"u8.ToArray();
        if ((uint)key >= 0x100)
            return "<OUT OF RANGE>"u8.ToArray();
        if (translate != 0)
            throw new HksTrapException(0x0064ceb0, "Key_KeynumToString with translate is not transcribed yet");
        if ((uint)(key - 0x21) < 0x5e && key != 0x22)
        {
            byte c = (byte)key;
            if (c >= 'a' && c <= 'z')
                c = (byte)(c - 0x20);
            if (key != 0x3b)
                return [c];
        }
        var name = keynames[key];
        if (name != null)
            return name;
        static byte Hex(int v) => (byte)(v < 10 ? '0' + v : 'W' + v);
        return [(byte)'0', (byte)'x', Hex(key >> 4), Hex(key & 0xf)];
    }
}
