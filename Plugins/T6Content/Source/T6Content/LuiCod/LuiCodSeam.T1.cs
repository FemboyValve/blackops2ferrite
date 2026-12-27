using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The S8-T1 seam (lui_cod_t1.h:83-148), the engine services lui_cod_functions_t1.cpp calls, ported from the
// reference's client implementation (lui_cod_t1_seam_client.cpp) and the engine bodies it names (ui_main.obj,
// ui_shared.obj, cl_keys.obj, the GetPlatformCommand / CL_GetKeyBindingInternal bodies of the server CIL modules).
// Only the entries the T1 bindings reach are here; the event-pump entries (lui_cod_events.cpp) belong to the events
// port.
// ============================================================================

/// <summary>
/// A key-binding state with nothing bound: Key_GetBindingForCmd finds no command (0) and no key is assigned. What
/// the engine reports before any bind / exec of a config; a host that has no input system attaches it explicitly.
/// </summary>
internal sealed class LuiCodNoKeyBindings : ILuiCodKeyBindings
{
    public int GetBindingForCmd(ReadOnlySpan<byte> command) => 0;
    public int GetCommandAssignment(int localClientNum, int binding, Span<int> twoKeys, int bindIndex, bool gamePadOnly) => 0;
    public byte[] KeynumToString(int keynum) => throw new InvalidOperationException("no key is bound");
}

internal sealed partial class LuiCodEngine
{
    /// <summary>errorString (server .bss, char[0x400]): UI_SafeTranslateString's result buffer.</summary>
    public readonly byte[] errorString = new byte[0x400];
}

internal static partial class LuiCodSeam
{
    /// <summary>PROFILE_SAFE_AREA_HORIZONTAL / VERTICAL ("safeAreaTweakable_horizontal" / "_vertical") and
    /// PROFILE_GPAD_BUTTONS_CONFIG (the engine's profileSettings_t, ghidra_types.h:20696-20722).</summary>
    public const int PROFILE_GPAD_BUTTONS_CONFIG = 11;
    public const int PROFILE_SAFE_AREA_HORIZONTAL = 0x24;
    public const int PROFILE_SAFE_AREA_VERTICAL = 0x25;

    /// <summary>t6mp 00684540: `mov al, 1; ret` on PC (the argument is ignored).</summary>
    public static int LUI_CoD_T1Seam_CheckNetConnection(int arg) => 1;

    /// <summary>t6mp 011d0764: cls.vidConfig.aspectRatioWindow.</summary>
    public static float LUI_CoD_T1Seam_AspectRatioWindow() => E.aspectRatioWindow;

    /// <summary>
    /// t6mp 006f5320 -> 00521080 (GamerProfile_GetFloat): the setting's bits from the profile DDL buffer read as a
    /// float, 0 for a negative setting or a failed lookup (LuiCodGamerProfile).
    /// </summary>
    public static float LUI_CoD_T1Seam_GamerProfileGetFloat(int setting, int controllerIndex) =>
        E.GamerProfile.GamerProfile_GetFloat(setting, controllerIndex);

    /// <summary>t6mp 03455b70: Dvar_GetBool(r_dualPlayEnable).</summary>
    public static int LUI_CoD_T1Seam_DualPlayEnabled() => E.dualPlayEnable ? 1 : 0;

    /// <summary>t6mp 0113f168: cgsArray's scene viewport {x, y, w, h} (+0x14..+0x20), null when cgsArray is NULL.</summary>
    public static float[]? LUI_CoD_T1Seam_SceneViewport() => E.sceneViewport;

    public static int LUI_CoD_T1Seam_LocalClientsGetPrimary() => Com_LocalClients_GetPrimary();

    public static int LUI_CoD_T1Seam_LastInputGet(int localClientNum) => Com_LocalClient_LastInput_Get(localClientNum);

    /// <summary>
    /// t6mp 004b5800: UI_PlaySound (server ui_shared 006d1c10): with the sound system up (g_snd.init), a fade-in command
    /// and SND_PlayInternal(SND_HashName(alias), ...) on the UI entity ((lcn &amp; 3) &lt;&lt; 17 | 0x80fff). The sound
    /// system is the host's; no host = g_snd.init 0 = nothing happens.
    /// </summary>
    public static void LUI_CoD_T1Seam_UIPlaySound(int localClientNum, LuiCStr alias) =>
        E.UIPlaySound?.Invoke(localClientNum, alias.IsNull ? null : alias.Bytes.ToArray());

    /// <summary>t6mp 02986340: the cursor shape.</summary>
    public static void LUI_CoD_T1Seam_SetCursorType(int type) => E.mouseCursorType = type;

    /// <summary>t6mp 0295936c: sharedUiInfo.assets.cursor.</summary>
    public static void LUI_CoD_T1Seam_SetCursorMaterial(uint material) => E.cursorMaterial = material;

    /// <summary>t6mp 0097d726: PostMessageA(g_wv.hWnd, WM_SETCURSOR, hWnd, 1) (the host's window; none = no-op).</summary>
    public static void LUI_CoD_T1Seam_PostSetCursor() => E.PostSetCursor?.Invoke();

    /// <summary>t6mp 004c9850 (CL_LocalClient0_UIActive_desc): clientUIActives[0].flags &amp; 1.</summary>
    public static int LUI_CoD_T1Seam_UIActiveLocalClient_desc() => (E.clientUIActiveFlags & 1) != 0 ? 1 : 0;

    /// <summary>
    /// t6mp 00422ca0: CL_CountActiveLocalClientsBeforeIndex: the active entries (flags &amp; 1) of clientUIActives
    /// before lcn; 0 when lcn is not met (one entry on PC).
    /// </summary>
    public static int LUI_CoD_T1Seam_CountActiveLocalClientsBeforeIndex(int localClientNum)
    {
        int count = 0;
        for (int i = 0; i < 1; ++i)
        {
            if (i == localClientNum)
                return count;
            if ((E.clientUIActiveFlags & 1) != 0)
                count++;
        }
        return 0;
    }

    /// <summary>t6mp 006e0750: the viewport-table row (active clients before lcn + the UI-active count) of the 5-float
    /// table 00d485b4.</summary>
    public static float[] LUI_CoD_T1Seam_GetViewportTable_desc(int localClientNum) =>
        E.viewportTable[LUI_CoD_T1Seam_CountActiveLocalClientsBeforeIndex(localClientNum) + LUI_CoD_T1Seam_UIActiveLocalClient_desc()];

    /// <summary>
    /// t6mp 00611210: CG_SetView with an explicit viewport. UNRESOLVED in the reference (its callees 0054f690,
    /// 004597c0, 00727330, 004c7ef0, 005e0a70, 0067e440 are not transcribed; lui_cod_t1_seam_client.cpp:302-311):
    /// the host's cgame provides it, else a loud trap.
    /// </summary>
    public static void LUI_CoD_T1Seam_SetView(int localClientNum, int activeIndex, int activeCount, float[]? viewport)
    {
        var fn = E.CgSetView ?? throw new HksTrapException(0x00611210, "CG_SetView (4-argument) is not transcribed yet");
        fn(localClientNum, activeIndex, activeCount, viewport);
    }

    /// <summary>t6mp 011d0ad0: cls.forceFullscreen = 0.</summary>
    public static void LUI_CoD_T1Seam_ClearForceFullscreen() => E.forceFullscreen = 0;

    /// <summary>
    /// t6mp 00461d80: SND_SetFrontendMusic: with the sound system up, a SND_COMMAND_SET_FRONTEND_MUSIC (0x2d) command
    /// carrying SND_HashName(name). No host sound system = g_snd.init 0 = nothing happens.
    /// </summary>
    public static void LUI_CoD_T1Seam_SNDSetFrontendMusic(LuiCStr name) => E.SndSetFrontendMusic?.Invoke(name.Bytes.ToArray());

    /// <summary>t6mp 005788f0: CL_ClearKeys (the host's key state; no input system = nothing to clear).</summary>
    public static void LUI_CoD_T1Seam_ClearKeys(int localClientNum) => E.ClearKeys?.Invoke(localClientNum);

    /// <summary>t6mp 00573c70: when lcn != -1, clientUIActives[0].keyCatchers |= mask.</summary>
    public static void LUI_CoD_T1Seam_AddKeyCatchers(int localClientNum, uint mask)
    {
        if (localClientNum != -1)
            E.keyCatchers |= mask;
    }

    /// <summary>
    /// t6mp 00499410 = Key_RemoveCatcher (server cl_keys 004db6a0): when lcn != -1, keyCatchers &amp;= mask and, when
    /// bit 3 is then clear, clientUIActives[lcn].flags &amp;= ~0x40.
    /// </summary>
    public static void LUI_CoD_T1Seam_ClearKeyCatchers(int localClientNum, uint mask)
    {
        var e = E;
        if (localClientNum != -1)
        {
            e.keyCatchers &= mask;
            if ((e.keyCatchers & 8) == 0)
                e.clientUIActiveFlags &= unchecked((int)0xffffffbf);
        }
    }

    /// <summary>t6mp 03050c68 + c * 0x1070: the Live user record's signInState (PC: one record).</summary>
    public static int LUI_CoD_T1Seam_LiveSigninState(int controllerIndex) =>
        controllerIndex == 0 ? E.liveSignInState
            : throw new HksTrapException(0x03050c68, $"s_winUserData[{controllerIndex}]: PC has one Live user record");

    /// <summary>t6mp 004aef10: SteamUser() non-NULL, its SteamID valid, BLoggedOn().</summary>
    public static int LUI_CoD_T1Seam_SteamUserLoggedOn() => E.steamUserLoggedOn ? 1 : 0;

    // =============================================================================================================
    // UI_GetKeyBindingLocalizedString (t6mp 00497250)
    // =============================================================================================================

    static readonly LuiCStr s_toggleadsThrow = LuiCStr.Copy("+toggleads_throw"u8);
    static readonly LuiCStr s_stance = LuiCStr.Copy("+stance"u8);
    static readonly LuiCStr s_gocrouch = LuiCStr.Copy("gocrouch"u8);
    static readonly LuiCStr s_scores = LuiCStr.Copy("+scores"u8);
    static readonly LuiCStr s_holdbreath = LuiCStr.Copy("+holdbreath"u8);
    static readonly LuiCStr s_usereload = LuiCStr.Copy("+usereload"u8);

    /// <summary>
    /// GetPlatformCommand (t6mp 008a5f00 = server 006cb280, source_part62.cpp:314-535): the command the current input
    /// device binds for <paramref name="command"/>. Keyboard / mouse: "+speed_throw" -> "+toggleads_throw",
    /// "gocrouch" -> "+stance", "+stance" -> "gocrouch", "togglescores" -> "+scores". Gamepad: "+activate" and
    /// "+reload" -> "+usereload", "+melee_breath" -> "+holdbreath", "gocrouch" -> "+stance", and with the
    /// PROFILE_GPAD_BUTTONS_CONFIG profile setting 3, 4 or 8, "+speed_throw" -> "+toggleads_throw". Anything else is
    /// the command itself.
    /// </summary>
    public static LuiCStr GetPlatformCommand(int localClientNum, LuiCStr command)
    {
        var c = command.Bytes;
        if (E.clientGameStates[localClientNum].lastInput != 0)
        {
            if (StrEq(c, "+speed_throw"u8))
                return s_toggleadsThrow;
            if (StrEq(c, "gocrouch"u8))
                return s_stance;
            if (StrEq(c, "+stance"u8))
                return s_gocrouch;
            if (StrEq(c, "togglescores"u8))
                return s_scores;
            return command;
        }
        if (!StrEq(c, "+activate"u8) && !StrEq(c, "+reload"u8))
        {
            if (StrEq(c, "+melee_breath"u8))
                return s_holdbreath;
            if (StrEq(c, "gocrouch"u8))
                return s_stance;
            int config = E.GamerProfile.GamerProfile_GetInt(PROFILE_GPAD_BUTTONS_CONFIG, Com_LocalClient_GetControllerIndex(localClientNum));   // 00521080
            if (config != 4 && config != 3 && config != 8)
                return command;
            return StrEq(c, "+speed_throw"u8) ? s_toggleadsThrow : command;
        }
        return s_usereload;
    }

    static ILuiCodKeyBindings KeyBindings =>
        E.KeyBindings ?? throw new HksTrapException(0x004db5e0, "the host provides no key-binding state (LuiCodEngine.KeyBindings)");

    /// <summary>
    /// CL_GetKeyBindingInternal (server 004db5e0, source_part28.cpp:1644-1673; t6mp 007eb360): keyNames[1][0] = 0;
    /// the binding of the command; its key assignment (0, 1 or 2 keys for bindIndex / gamePadOnly); none ->
    /// keyNames[0] = "KEY_UNBOUND", else the key names (Key_KeynumToStringBuf, translate 1, 128 bytes).
    /// </summary>
    public static int CL_GetKeyBindingInternal(int localClientNum, LuiCStr command, byte[][] keyNames, bool gamePadOnly, int bindIndex)
    {
        var keys = KeyBindings;
        keyNames[1][0] = 0;
        int binding = keys.GetBindingForCmd(command.Bytes);
        Span<int> twoKeys = stackalloc int[2];
        int count = keys.GetCommandAssignment(localClientNum, binding, twoKeys, bindIndex, gamePadOnly);
        if (count == 0)
        {
            "KEY_UNBOUND\0"u8.CopyTo(keyNames[0]);
        }
        else
        {
            KeynumToStringBuf(keys, twoKeys[0], keyNames[0]);
            if (count == 2)
                KeynumToStringBuf(keys, twoKeys[1], keyNames[1]);
        }
        return count;
    }

    static void KeynumToStringBuf(ILuiCodKeyBindings keys, int keynum, byte[] buffer)
    {
        byte[] name = keys.KeynumToString(keynum);
        int n = Math.Min(name.Length, 127);
        name.AsSpan(0, n).CopyTo(buffer);
        buffer[n] = 0;
    }

    /// <summary>
    /// UI_SafeTranslateString (server 006b1690, ui_main.obj:2186-2262): a reference starting with 0x15 skips that byte
    /// and goes to the warning path; otherwise (for a reference of two or more characters not starting with '^')
    /// SE_GetString_FastFile's value when found, the reference itself when shorter. When not found: with loc_warnings
    /// off (or unregistered) the result is a copy of the text in errorString; with it on, a warning (or Com_Error with
    /// loc_warningsAsErrors) and errorString = "^1UNLOCALIZED(^7" + text + "^1)^7".
    /// </summary>
    public static LuiCStr UI_SafeTranslateString(LuiCStr text)
    {
        var e = E;
        if (text[0] == 0x15)
        {
            text = text.Add(1);
        }
        else
        {
            LuiCStr translation = text;
            if (text[0] != 0 && text[1] != 0 && text[0] != '^')
                translation = LuiCStr.CopyOrNull(Assets.SeGetStringFastFile(Latin1(text.Bytes)));
            if (!translation.IsNull)
                return translation;
        }
        byte[] errorString = e.errorString;
        if (!DvarEnabled("loc_warnings"u8))
        {
            var t = text.Bytes;
            t.CopyTo(errorString);
            errorString[t.Length] = 0;
            return LuiCStr.At(errorString);
        }
        if (DvarEnabled("loc_warningsAsErrors"u8))
            throw new HksTrapException(0x006b1690, $"Com_Error(ERR_LOCALIZATION, \"Could not translate string \\\"{text.Text}\\\"\")");
        Print($"WARNING: Could not translate string \"{text.Text}\"\n");
        Array.Clear(errorString);
        "^1UNLOCALIZED(^7"u8.CopyTo(errorString);
        I_strncat(errorString, 0x400, text.Bytes);
        I_strncat(errorString, 0x400, "^1)^7"u8);
        return LuiCStr.At(errorString);
    }

    // The loc_warnings / loc_warningsAsErrors test UI_SafeTranslateString makes on its dvar_t pointers: NULL -> off;
    // a BOOL -> current.enabled; else atoi(current.string).
    static bool DvarEnabled(ReadOnlySpan<byte> name)
    {
        uint dvar = Dvars.FindVar(name);
        if (dvar == 0)
            return false;
        if (Dvars.Type(dvar) == LuiCodDvarType.BOOL)
        {
            Span<byte> current = stackalloc byte[16];
            Dvars.Current(dvar, current);
            return current[0] != 0;
        }
        return atoi(DvarCurrentString(dvar)) != 0;
    }

    /// <summary>I_strncat (q_shared.obj): append within destsize, always terminated.</summary>
    static void I_strncat(byte[] dest, int size, ReadOnlySpan<byte> src)
    {
        int n = Array.IndexOf(dest, (byte)0);
        if (n < 0 || n >= size - 1)
            return;
        int k = 0;
        while (k < src.Length && n < size - 1)
            dest[n++] = src[k++];
        dest[n] = 0;
    }

    /// <summary>
    /// t6mp 00497250: UI_GetKeyBindingLocalizedString, the client's 10-argument form (lui_cod_t1_seam_client.cpp:
    /// 150-238; only the last bool is read: it gates the keyboard branch's fall-back to the platform command). Returns
    /// the key count; <paramref name="keys"/> gets "KEY_UNBOUND" translated, the key's localized name, or
    /// "&lt;first&gt; &lt;KEY_OR&gt; &lt;second&gt;" (Com_sprintf 0x100).
    /// </summary>
    public static int UI_GetKeyBindingLocalizedString_t6(int localClientNum, LuiCStr command, byte[] keys, int bindNum,
        bool a4, bool a5, bool a6, bool a7, bool a8, bool usePlatformCommand)
    {
        byte[][] keyNames = [new byte[128], new byte[128]];
        LuiCStr platformCommand = GetPlatformCommand(localClientNum, command);
        int count;
        if (E.clientGameStates[localClientNum].lastInput == 0)
        {
            count = CL_GetKeyBindingInternal(localClientNum, platformCommand, keyNames, true, bindNum != 0 ? 1 : 0);
            if (count == 0 && bindNum == 0)
                count = CL_GetKeyBindingInternal(localClientNum, platformCommand, keyNames, true, 1);
        }
        else
        {
            count = CL_GetKeyBindingInternal(localClientNum, command, keyNames, false, bindNum != 0 ? 1 : 0);
            if (count == 0 && bindNum == 0)
                count = CL_GetKeyBindingInternal(localClientNum, command, keyNames, false, 1);
            if (count == 0 && usePlatformCommand)
            {
                count = CL_GetKeyBindingInternal(localClientNum, platformCommand, keyNames, false, bindNum != 0 ? 1 : 0);
                if (count == 0 && bindNum == 0)
                    count = CL_GetKeyBindingInternal(localClientNum, platformCommand, keyNames, false, 1);
            }
        }
        if (count == 0)
        {
            I_strncpyz(keys, UI_SafeTranslateString(LuiCStr.Copy("KEY_UNBOUND"u8)), 0x100);
            return count;
        }
        if (count == 1)
        {
            LuiCStr only = LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.At(keyNames[0]));
            if (only.IsNull)
                only = LuiCStr.At(keyNames[0]);
            I_strncpyz(keys, only, 0x100);
            return count;
        }
        LuiCStr first = LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.At(keyNames[0]));
        LuiCStr second = LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.At(keyNames[1]));
        LuiCStr orText = UI_SafeTranslateString(LuiCStr.Copy("KEY_OR"u8));
        if (second.IsNull)
            second = LuiCStr.At(keyNames[1]);
        if (first.IsNull)
            first = LuiCStr.At(keyNames[0]);
        Com_sprintf(keys, 0x100, "%s %s %s"u8, first.Arg, orText.Arg, second.Arg);
        return count;
    }

    /// <summary>t6mp 00981637: the binding's call (its result is discarded there).</summary>
    public static void LUI_CoD_T1Seam_GetKeyBindingLocalizedString(int localClientNum, LuiCStr command, byte[] keys, int bindNum,
        int a4, int a5, int a6, int a7, int a8, int a9) =>
        UI_GetKeyBindingLocalizedString_t6(localClientNum, command, keys, bindNum, a4 != 0, a5 != 0, a6 != 0, a7 != 0, a8 != 0, a9 != 0);
}
