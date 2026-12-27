using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The main menu's ONLINE sign-in ("xsigninlive", ui_mp/t6/mainmenu.lua main/20) and the error-message path it reports
// through, transcribed from the decrypted t6mp image (an address banner above every function): Live_SignIn_desc
// (00614bc0), SEH_LocalizeTextMessage (0047a240) with SEH_GetLocalizedTokenReference (00897600), Com_ErrorIsNotice
// (0088ace0), Com_SetLocalizedErrorMessage (006e3930) and the error-message setter 004a9080.
//
// Without a logged-on Steam user (IT6SteamUser / LuiCodEngine.steamUserLoggedOn) retail reports
// "PLATFORM_STEAM_OFFLINE" in the error popup. With one it opens "popup_connectingdw" and waits for the Demonware net:
// the port's net is the LAN one (IDwNetLayer, dwNetStatus 4), which ends the wait at once; the sign-in that follows
// (the Live user pump's connection states) runs on the engine's online services, NOT RETAIL (LiveOnline.cs).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>t6mp 025e2ce0: the last Com_Error code (errorcode; ERR_SERVERDISCONNECT 3). Com_Error's cleanup
    /// (0088d200) is not transcribed: nothing in the port sets it, retail .bss 0.</summary>
    public int com_errorCode_desc;

    /// <summary>t6mp 025e2ce8: com_errorMessage (0x1000).</summary>
    public readonly byte[] com_errorMessage = new byte[0x1000];

    /// <summary>t6mp 0304f604: the Live per-controller flags (bit 3: the last Demonware sign-in did not connect).</summary>
    public readonly int[] liveControllerFlags_desc = new int[1];

    /// <summary>t6mp 03051c78 / 03051c7c: s_winUserData[0] +0x1018 / +0x101c (cleared by the sign-in).</summary>
    public int liveUserData1018_desc, liveUserData101c_desc;

    /// <summary>t6mp 02f08de0: the Demonware disconnect reason (written by the Demonware connection, not ported: 0).</summary>
    public int dwDisconnectReason_desc;

    /// <summary>t6mp 03607014: R_PushRemoteScreenUpdate's count (00712050).</summary>
    public int r_remoteScreenUpdateNesting_desc;

    /// <summary>t6mp 03607000: the renderer's remote-screen-update support (the render thread draws while the main
    /// thread blocks). The port's front end draws through the Ferrite host, which has no such render thread: 0, so
    /// R_BeginRemoteScreenUpdate / R_EndRemoteScreenUpdate (00712070 / 007120c0) return at their gate.</summary>
    public bool r_remoteScreenUpdateEnabled_desc;

    /// <summary>t6mp 02f07840 / 02f07830: the match record's end state and its time (Party_StopParty of a game lobby in
    /// party writes 1 / now; PartyHost_StartParty 2 / now at 02f07824). Their reader is the Demonware match recorder.</summary>
    public int matchRecordEndState_desc, matchRecordEndTime_desc;

    /// <summary>SEH_LocalizeTextMessage's ten rotating 0x400-byte results (0293c448, index 0293ec48).</summary>
    public readonly byte[][] sehLocalizeStrings_desc = [.. Enumerable.Range(0, 10).Select(_ => new byte[0x400])];
    public int sehLocalizeCurrent_desc;
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007e8010: "xsigninlive": Live_SignIn_desc(0, 1, 1) (00614bc0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_Live_SignInLive_f(LuiCodCmd cmd) => Live_SignIn_desc(0, true);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00614bc0: Live_SignIn_desc(controller, clearNotConnected, unused): 006358d0 (the Demonware disconnect
    // report); no logged-on Steam user (004aef10): 004a9080("PLATFORM_STEAM_OFFLINE") and UI_OpenErrorPopup(the
    // primary local client) (00695540), done. Not VAC-banned (0063c090) -> "popup_connectingdw" for the controller's
    // local client (0042efe0, 00540880); R_PushRemoteScreenUpdate(1) (00712050); R_BeginRemoteScreenUpdate (00712070);
    // up to 500 rounds while dwNetStatus (00d4ba90) is neither 4 nor 6: dwNetPump (0067c450), Sleep(10) (00653830);
    // R_EndRemoteScreenUpdate (007120c0); R_PushRemoteScreenUpdate(0); s_winUserData.connectionState 0xc -> 1;
    // +0x1018 / +0x101c = 0; unless connected (10): the controller's Live flags bit 3 cleared (clearNotConnected) or
    // set.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Live_SignIn_desc(int controller, bool clearNotConnected)
    {
        Live_ReportDemonwareDisconnect_desc();
        E.steamUserLoggedOn = E.SteamUser.LoggedOn;   // 004aef10 asks the Steam client now (the port cached it at construction)
        if (!E.steamUserLoggedOn)
        {
            LuiCodSeam.Print("T6 Live: the platform user is not signed in (" + E.SteamUser.Describe() + ")\n");
            Com_SetErrorMessage_desc(LuiCStr.Copy("PLATFORM_STEAM_OFFLINE"u8));
            Client.UI_OpenErrorPopup(LuiCodSeam.Com_LocalClients_GetPrimary());
            return;
        }
        if (!LiveSteam_IsNotVacBanned_desc())
            return;
        if (controller != 0)
            throw new HksTrapException(0x00614c9b, $"s_winUserData[{controller}]: PC has one Live user record");
        UI_OpenPopup_desc(LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller), "popup_connectingdw"u8);
        R_PushRemoteScreenUpdate_desc(true);
        R_BeginRemoteScreenUpdate_desc();
        int rounds = 500;
        while (M.I32(g_dwNetStatus) != 4 && M.I32(g_dwNetStatus) != 6 && rounds > 0)
        {
            dwNetPump();
            --rounds;
            (Lui.Lui.Engine ?? throw new InvalidOperationException("Lui.Engine is not set")).Sys_Sleep(10);
        }
        R_EndRemoteScreenUpdate_desc();
        R_PushRemoteScreenUpdate_desc(false);
        var e = E;
        if (e.liveConnectionState == 0xc)
            e.liveConnectionState = 1;
        e.liveUserData1018_desc = 0;
        e.liveUserData101c_desc = 0;
        if (e.liveConnectionState == 10)
            return;
        if (clearNotConnected)
            e.liveControllerFlags_desc[controller] &= ~8;
        else
            e.liveControllerFlags_desc[controller] |= 8;
    }

    // t6mp 0063c090: SteamAPI initialised (02f62554) -> !SteamApps()->BIsVACBanned(); else false.
    internal static bool LiveSteam_IsNotVacBanned_desc() =>
        E.steamApiInitialized_desc && !E.SteamApps_BIsVACBanned_desc();

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006358d0: a Demonware disconnect reason (02f08de0) set: 00464330 (the Live teardown), then a reason of 100
    // or more other than 1000 prints "PLATFORM_BANNED", else the reason is cleared and "PLATFORM_DEMONWARE_DISCONNECT"
    // printed (Com_Printf channel 1). Nothing without one.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_ReportDemonwareDisconnect_desc()
    {
        if (E.dwDisconnectReason_desc == 0)
            return;
        // 00464330: the Live teardown (the client's LiveAntiCheat_BanDisconnect, recomp Engine/src/Online/live_anticheat.cpp 007d0740's
        // callee): the online session-mode bit (4) cleared. NOT RETAIL: the rest of it (stats-fetched flags of controller 0, the
        // met-players table reset) has no port state to clear -- the port's stats live in LiveStatsLocal / LiveOnline.
        E.sessionModeState &= ~4;
        // Recomp LiveAntiCheat_BanDoConnected (007d0740, the dedicated server's twin of 006358d0): reason >= 100 and not 1000 ->
        // Com_Error(ERR_DROP, "PLATFORM_BANNED") with the reason kept; else the reason cleared and
        // Com_Error(ERR_DROP, "PLATFORM_DEMONWARE_DISCONNECT"). The earlier banner read 006358d0's pushes as Com_Printf channel 1; the
        // recomp's call has the same shape with ERR_DROP = 1 and unwinds, so it is ported as Com_Error (unverified against the t6mp asm).
        if (E.dwDisconnectReason_desc >= 100 && E.dwDisconnectReason_desc != 1000)
            Lui.Lui.Com_Error(1, "PLATFORM_BANNED");
        E.dwDisconnectReason_desc = 0;
        Lui.Lui.Com_Error(1, "PLATFORM_DEMONWARE_DISCONNECT");
    }

    // t6mp 00712050: R_PushRemoteScreenUpdate(push): the count (03607014) up or down.
    static void R_PushRemoteScreenUpdate_desc(bool push)
    {
        if (push)
            E.r_remoteScreenUpdateNesting_desc++;
        else
            E.r_remoteScreenUpdateNesting_desc--;
    }

    // t6mp 00712070: R_BeginRemoteScreenUpdate: only on the main thread (006c0f10) with remote updates supported
    // (03607000): the render thread is released to draw (00712090..007120ad). Unsupported in the port (see the field).
    static void R_BeginRemoteScreenUpdate_desc()
    {
        if (!E.r_remoteScreenUpdateEnabled_desc)
            return;
        throw new HksTrapException(0x00712082, "R_BeginRemoteScreenUpdate with a render thread");
    }

    // t6mp 007120c0: R_EndRemoteScreenUpdate: the same gate as 00712070.
    static void R_EndRemoteScreenUpdate_desc()
    {
        if (!E.r_remoteScreenUpdateEnabled_desc)
            return;
        throw new HksTrapException(0x007120da, "R_EndRemoteScreenUpdate with a render thread");
    }

    // =================================================================================================================
    // The error message
    // =================================================================================================================

    static readonly byte[][] s_noticeMessages =
    [
        "EXE_SERVER_DISCONNECTED"u8.ToArray(), "EXE_DISCONNECTED"u8.ToArray(), "EXE_SERVERISFULL"u8.ToArray(),
        "XBOXLIVE_SIGNEDOUTOFLIVE"u8.ToArray(), "XBOXLIVE_CANTJOINSESSION"u8.ToArray(), "XBOXLIVE_MPNOTALLOWED"u8.ToArray(),
        "XBOXLIVE_MUSTLOGIN"u8.ToArray(), "MENU_RESETCUSTOMCLASSES"u8.ToArray(), "MENU_STATS_RESET"u8.ToArray(),
        "MP_BETACLOSED"u8.ToArray(), "XBOXLIVE_SIGNINCHANGED"u8.ToArray(), "XBOXLIVE_SIGNEDOUT"u8.ToArray(),
        "XBOXLIVE_SIGNEDOUT_SPLITSCREEN"u8.ToArray(), "XBOXLIVE_SIGNEDOUTOFLIVE_STORE"u8.ToArray(),
        "XBOXLIVE_NETCONNECTION_STORE"u8.ToArray(), "MPUI_PLAYLIST_LOCKED_FOR_LEVEL"u8.ToArray(),
        "XBOXLIVE_NETCONNECTION"u8.ToArray(),
    ];

    // t6mp 0088ace0: Com_ErrorIsNotice(message): I_stricmp (005b9a00) equal to one of the notice tokens (00d52cf0,
    // up to its "" end).
    static bool Com_ErrorIsNotice(LuiCStr message)
    {
        foreach (byte[] token in s_noticeMessages)
        {
            if (CRuntime.StrnICmp(token, message.Bytes, 0x7fffffff) == 0)
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004a9080: Com_SetErrorMessage_desc(message): title "MENU_NOTICE" for errorcode 3 (025e2ce0) or a notice
    // (0088ace0), else "MENU_ERROR"; text = SEH_LocalizeTextMessage(message, "error message", 1) (0047a240), the
    // message itself when NULL; Com_SetLocalizedErrorMessage(text, title) (006e3930).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_SetErrorMessage_desc(LuiCStr message)
    {
        ReadOnlySpan<byte> title = E.com_errorCode_desc == 3 || Com_ErrorIsNotice(message) ? "MENU_NOTICE"u8 : "MENU_ERROR"u8;
        LuiCStr text = SEH_LocalizeTextMessage(message, "error message"u8, 1);
        if (text.IsNull)
            text = message;
        Com_SetLocalizedErrorMessage(text, title);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006e3930: Com_SetLocalizedErrorMessage(message, title): ui_errorTitle (025e2bf4) = SEH_LocalizeTextMessage(
    // title, "error message", 1), "" when NULL; ui_errorMessage (025e45e0) = message (Dvar_SetString 0047f0a0);
    // com_errorMessage (025e2ce8) = message (I_strncpyz 0x1000).
    // ---------------------------------------------------------------------------------------------------------------
    static void Com_SetLocalizedErrorMessage(LuiCStr message, ReadOnlySpan<byte> title)
    {
        LuiCStr localizedTitle = SEH_LocalizeTextMessage(LuiCStr.Copy(title), "error message"u8, 1);
        SetString("ui_errorTitle"u8, localizedTitle.IsNull ? ""u8 : localizedTitle.Bytes);
        SetString("ui_errorMessage"u8, message.Bytes);
        LuiCodSeam.I_strncpyz(E.com_errorMessage, message, 0x1000);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0047a240: SEH_LocalizeTextMessage(text, location, errType). The next of ten 0x400-byte results (0293c448,
    // index 0293ec48 advanced mod 10), zeroed. loc_warnings (0293c034) / loc_warningsAsErrors (0293c030) read once.
    // The text is cut at 0x14 (localise what follows), 0x15 (take it literally) and 0x16 (the "&&n" conversions of
    // what follows fill earlier ones); each non-empty segment is copied (I_strncpyz 0049b6a0, length + 1) and, when
    // localised, replaced by its reference (00897600: a failure returns NULL). A result reaching 0x400 with both
    // warnings on and errType != 1 prints "%s too long when translated: \"%s\"" (channel 1). In the segment each
    // "&&<digit>" is counted as a pending conversion, or after a 0x16 marked 0x16 (turned into '%' at the end). With
    // conversions pending and some result, the first "&&<next number>" of the result (below its length - 2) is cut
    // there, the segment and the result's tail after it (00434.. local) appended, the length - 3; else the segment is
    // appended.
    // ---------------------------------------------------------------------------------------------------------------
    public static LuiCStr SEH_LocalizeTextMessage(LuiCStr text, ReadOnlySpan<byte> location, int errType)
    {
        var e = E;
        e.sehLocalizeCurrent_desc = (e.sehLocalizeCurrent_desc + 1) % 10;
        byte[] output = e.sehLocalizeStrings_desc[e.sehLocalizeCurrent_desc];
        Array.Clear(output);
        var dvars = Dvars.Current;
        bool warnings = Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warnings"u8));
        bool warningsAsErrors = Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warningsAsErrors"u8));
        byte[] msg = new byte[text.Length + 1];
        text.Bytes.CopyTo(msg);
        if (msg[0] == 0)
            return LuiCStr.At(output);
        byte[] segment = new byte[0x400];
        byte[] tail = new byte[0x400];
        bool tailSet = false;
        int total = 0, pending = 0, nextConversion = 1;
        bool localize = true, countConversions = true, markedPercent = false;
        int start = 0, scan = 0;
        do
        {
            byte c = msg[scan];
            if (c != 0 && c != 0x14 && c != 0x15 && c != 0x16)
            {
                ++scan;
                continue;
            }
            if (scan > start)
            {
                int len = scan - start;
                LuiCodSeam.I_strncpyz(segment, LuiCStr.Copy(msg.AsSpan(start, len)), len + 1);
                if (localize)
                {
                    if (!SEH_GetLocalizedTokenReference(segment, location, errType))
                        return LuiCStr.Null;
                    len = Array.IndexOf(segment, (byte)0);
                }
                if (len + total >= 0x400 && warnings && warningsAsErrors && errType != 1)
                    LuiCodSeam.Print($"{System.Text.Encoding.Latin1.GetString(location)} too long when translated: \"{text.Text}\"");
                for (int i = 0; i < len - 2; ++i)
                {
                    if (segment[i] == '&' && segment[i + 1] == '&' && IsDigit(segment[i + 2]))
                    {
                        if (countConversions)
                        {
                            ++pending;
                        }
                        else
                        {
                            segment[i] = 0x16;
                            markedPercent = true;
                        }
                    }
                }
                if (pending > 0 && total > 0)
                {
                    int limit = total - 2;
                    int at = 0;
                    bool found = false;
                    for (; at < limit; ++at)
                    {
                        if (output[at] == '&' && output[at + 1] == '&' && IsDigit(output[at + 2]) &&
                            output[at + 2] - '0' == nextConversion)
                        {
                            found = true;
                            break;
                        }
                    }
                    if (found)
                    {
                        StrCpy(tail, 0, output, at + 3);
                        tailSet = true;
                        ++nextConversion;
                        output[at] = 0;
                    }
                    else if (!tailSet)
                    {
                        throw new HksTrapException(0x0047a462, "SEH_LocalizeTextMessage: no \"&&n\" for a pending conversion appends an uninitialised stack buffer");
                    }
                    StrCpy(output, at, segment, 0);
                    StrCpy(output, at + len, tail, 0);
                    total -= 3;
                    --pending;
                }
                else
                {
                    StrCpy(output, total, segment, 0);
                }
                total += len;
            }
            countConversions = true;
            if (msg[scan] == 0x14)
            {
                localize = true;
                ++scan;
            }
            else if (msg[scan] == 0x15)
            {
                localize = false;
                ++scan;
            }
            if (msg[scan] == 0x16)
            {
                ++scan;
                countConversions = false;
            }
            start = scan;
        } while (msg[start] != 0);
        if (markedPercent)
        {
            for (int i = 0; i < total; ++i)
            {
                if (output[i] == 0x16)
                    output[i] = (byte)'%';
            }
        }
        return LuiCStr.At(output);
    }

    // isdigit (00a77197) in the "C" locale.
    static bool IsDigit(byte c) => c >= '0' && c <= '9';

    // strcpy(dest + at, src + from), the NUL included.
    static void StrCpy(byte[] dest, int at, byte[] src, int from)
    {
        int i = 0;
        byte c;
        do
        {
            c = src[from + i];
            dest[at + i] = c;
            ++i;
        } while (c != 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00897600: SEH_GetLocalizedTokenReference(token (ESI, also the output), location, errType (EDI)): a token of
    // two or more characters not starting with '^' is looked up (008975e0: DB_FindXAssetHeader(0x18) -> the
    // LocalizeEntry's value), any other is itself. Not found: with loc_warnings, first (loc_warningsAsErrors and
    // errType != 1) Com_Printf(7, "Could not translate part of %s: \"%s\"", location, token), then
    // va("^1UNLOCALIZED(^7%s^1)^7", token); else va("%s", token); errType 1 returns 0 there. Else I_strncpyz(token,
    // the value, 0x400) and 1.
    // ---------------------------------------------------------------------------------------------------------------
    static bool SEH_GetLocalizedTokenReference(byte[] token, ReadOnlySpan<byte> location, int errType)
    {
        LuiCStr tokenText = LuiCStr.At(token);
        LuiCStr value;
        if (token[0] != 0 && token[1] != 0 && token[0] != '^')
            value = LuiCStr.CopyOrNull(E.Assets!.SeGetStringFastFile(tokenText.Text));
        else
            value = tokenText;
        if (value.IsNull)
        {
            var dvars = Dvars.Current;
            if (Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warnings"u8)))
            {
                if (Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warningsAsErrors"u8)) && errType != 1)
                    LuiCodSeam.Print($"Could not translate part of {System.Text.Encoding.Latin1.GetString(location)}: \"{tokenText.Text}\"");
                value = LuiCodSeam.va("^1UNLOCALIZED(^7%s^1)^7"u8, tokenText.Arg);
            }
            else
            {
                value = LuiCodSeam.va("%s"u8, tokenText.Arg);
            }
            if (errType == 1)
                return false;
        }
        LuiCodSeam.I_strncpyz(token, LuiCStr.Copy(value.Bytes), 0x400);
        return true;
    }

    // =================================================================================================================
    // The Demonware match recorder (the part Party_StopParty reaches)
    // =================================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005728e0 -> 009164a0(0): the match record flush: only with dwVerboseQosLogging (02f068b4, registered true),
    // game mode 0 or 6 (Com_GameMode_IsMode 005b44c0) and a started match record (02f07691, PartyHost_StartMatch):
    // then 00916410 and the Demonware upload of the record (0x1e, 005ff590), a loud trap here. Else nothing.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_MatchRecordFlush_desc()
    {
        if (!DvarBool("dwVerboseQosLogging"u8))
            return;
        if (!GameModeIsMode(0) && !GameModeIsMode(6))
            return;
        if (!E.matchRecordStarted)
            return;
        throw new HksTrapException(0x009164e9, "the Demonware match record upload (00916410 / 005ff590) is not transcribed");
    }
}
