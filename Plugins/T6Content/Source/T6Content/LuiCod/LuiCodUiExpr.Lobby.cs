using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp rpnFunctions bodies (menu expressions, table 00d621e8; slot = 00d621e8 + (name index + 0x18) * 4) that the
// system-link lobby's menus reach (PrivateLocalGameLobby, the lobby member list, the map / gametype pickers),
// transcribed from the decrypted t6mp image. The party reads go to g_lobbyData (012a7000) / g_partyData (012b2308) at
// their retail addresses (LuiCodParty, Party.Globals.cs).
//
// Every body ends with t6mp's push sequence (LuiCodUiExpr.lui_t0_expr_push): stack[numOperandLists] gets
// operands[0] = {type, value}, operandCount (+0x50) = 1, operands[1].dataType (+8) = VAL_INT, numOperandLists++.
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>
    /// The first byte of gamepad 0's record (t6mp 02b68898, 0x7c per pad; read by 005d5320): the XInputGetState(0) poll
    /// (008d7ef0) succeeded for an enabled pad. Polled each frame from <see cref="Ferrite.Managed.Engine.Gamepads"/> in
    /// the live front-end host (stays false in headless/unit-test hosts without a pad).
    /// </summary>
    public bool gpadConnected0;

    /// <summary>The WebM livestream capture-active byte (t6mp 02b47379).</summary>
    public bool webmCaptureActive;
}

internal static partial class LuiCodUiExpr
{
    // ===== t6mp 008b6bc0: rpnFunctions[193 + 0x18] "GetCurrentMapTableName" (slot 00d6254c): STRING 006b0bf0()
    // ("mp/mapsTable.csv" 00bdcbcc), "" (00c18f98) for NULL. =====
    static readonly LuiCStr s_mpMapsTable = LuiCStr.Copy("mp/mapsTable.csv"u8);

    static void GetCurrentMapTableName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push_string(stack, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(LuiCodEngine.Current.ModeProfile.MapsTable)));

    // ===== t6mp 008b48f0: rpnFunctions[73 + 0x18] "IsSplitscreenHost" and [243 + 0x18] "IsPrimaryLocalClient": INT
    // 00404f00(localClientNum) (lcn != -1 and primaryLocalClient 00d52b40 == lcn). =====
    static void IsPrimaryLocalClient(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, localClientNum != -1 && Com_LocalClients_GetPrimary() == localClientNum ? 1 : 0);

    // ===== rpnFunctions[69 + 0x18] "AcceptingInvite" (slot 00d6235c = 00d621e8 + 93 * 4): INT g_acceptingInvite (recomp 006e4410 AreWeAcceptingInvite:
    // a one byte global zero-extended, then the usual push). The port's byte is the invite-pending byte t6mp keeps at 02b6dcb1 (set by Com_CheckForInvites_f,
    // LuiCodCmd.Client.cs, and by the Steam invite join, Party.Frame.cs); the engine has no other writer of it here. The menus evaluate it every frame
    // (the lobby / friends buttons), so an untranscribed slot aborted every client frame once such a menu was up. =====
    static void AcceptingInvite(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int accepting = LuiCodEngine.Current.invitePending || LuiCodEngine.Current.inviteJoinPending ? 1 : 0;
        LuiCodParty.OnlineTrace("UIExpression.AcceptingInvite", accepting.ToString(System.Globalization.CultureInfo.InvariantCulture));
        lui_t0_expr_push(stack, VAL_INT, accepting);
    }

    // ===== t6mp 008b4710: rpnFunctions[70 + 0x18] "GameHost": INT g_lobbyData.areWeHost (012b0584). =====
    static void GameHost(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, HksVm.Current.Memory.I32(LuiCodParty.g_lobbyData + 0x9584));

    // ===== t6mp 008b8a90: rpnFunctions[391 + 0x18] "GetNonUsedControllerCount": INT 1 when gamepad 0 is connected
    // (005d5320(0)) and its local client (Com_ControllerIndex_GetLocalClientNum(0) 0042efe0) is not in use
    // (Com_LocalClient_IsBeingUsed 00598260), else 0. =====
    static void GetNonUsedControllerCount(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int count = 0;
        if (LuiCodEngine.Current.gpadConnected0 && !Com_LocalClient_IsBeingUsed(Com_ControllerIndex_GetLocalClientNum(0)))
            ++count;
        lui_t0_expr_push(stack, VAL_INT, count);
    }

    // ===== t6mp 008b74b0: rpnFunctions[113 + 0x18] "GetXUID": the controller (Com_LocalClient_GetControllerIndex
    // 00534d70); signed in (005913f0): Com_sprintf(GetTempString(), 0x100, "%lld", Live_UserGetXuid (0054fbd0));
    // otherwise the temp string gets "0" (00c1bbc8, an inlined strncpyz of 0x100). STRING. =====
    static void GetXUID(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        byte[] buffer = GetTempString();
        if (Live_IsUserSignedIn_desc(controller))
        {
            Com_sprintf(buffer, 0x100, "%lld"u8, (long)LuiCodParty.Live_UserGetXuid_desc(controller));
        }
        else
        {
            buffer[0] = (byte)'0';
            buffer[1] = 0;
        }
        lui_t0_expr_push_string(stack, LuiCStr.At(buffer));
    }

    // ===== t6mp 008ba9e0: rpnFunctions[358 + 0x18] "AloneInPartyIgnoreSplitscreen": the operand (GetOperand 004782b0;
    // FLOAT truncated, INT as is, else atoi); count = Party_CountMembersEvenIfInactive(g_partyData) (0056b180), local =
    // the members with a local Live xuid (0067f340). Operand 0: INT (count <= 1); otherwise INT (count == local). =====
    static void AloneInPartyIgnoreSplitscreen(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int ignoreSplitscreen = lui_t0_operand_int(op);
        int count = LuiCodParty.Party_CountMembersEvenIfInactive(LuiCodParty.g_partyData);
        int local = LuiCodParty.Party_CountLocalMembers_desc(LuiCodParty.g_partyData);
        int value = ignoreSplitscreen == 0 ? (count <= 1 ? 1 : 0) : (count == local ? 1 : 0);
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // ===== t6mp 008bbaa0: rpnFunctions[367 + 0x18] "GetSystemInfo": the info type operand (GetOperand; FLOAT truncated,
    // INT as is, else atoi), a zeroed 0x800-byte buffer, Live_GetSystemInfo(controller, type, buffer, 0x800) (00658be0);
    // when it returns 1 the buffer is copied into a temp string (008b3630, an inlined strncpyz of 0x100). STRING (""
    // otherwise). =====
    static void GetSystemInfo(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int type = lui_t0_operand_int(op);
        byte[] info = new byte[0x800];
        LuiCStr value = s_empty;
        if (Live_GetSystemInfo_desc(Com_LocalClient_GetControllerIndex(localClientNum), type, info))
        {
            byte[] temp = GetTempString();
            int i = 0;
            for (; i < 0xff && info[i] != 0; ++i)
                temp[i] = info[i];
            temp[i] = 0;
            value = LuiCStr.At(temp);
        }
        lui_t0_expr_push_string(stack, value);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00658be0 (descriptive Live_GetSystemInfo(controller, type, buffer, size)). Types 8, 9, 11 and anything above
    // 12 return true with the buffer untouched. The others pick a header (MENU_SYSINFO_VERSION_NUMBER (0),
    // _CONNECTIVITY_INFO (1), _NAT_TYPE (2), _CUSTOMER_SUPPORT (3), _BANDWIDTH (4), _IP_ADDRESS (5),
    // _GEOGRAPHICAL_REGION (6), _Q (7), _NAT_TYPE_LOBBY (10), PLATFORM_SYSINFO_XUID (12)) and a value:
    //   2 / 10: the NAT type (0056fd00) 1 / 2 / 3 -> MENU_SYSINFO_NAT_TYPE_OPEN / _MODERATE / _STRICT (the _LOBBY forms
    //     for 10), translated (UI_SafeTranslateString 005e8830); other -> not available;
    //   3: UI_SafeTranslateString("MENU_SYSINFO_CUSTOMER_SUPPORT_LINK"); 7: not available;
    //   12: va("%lld", Live_UserGetXuid(controller)) (0054fbd0);
    //   0 (build number), 1 (connectivity bits 005834d0), 4 (the measured bandwidth 0064b250), 5 (the Demonware
    //     internal / external address 00442aa0), 6 (the geo-location 02f08779): loud traps (build / Demonware state).
    // A NULL value becomes UI_SafeTranslateString("MENU_SYSINFO_NOT_AVAILABLE"). The buffer gets I_strncpyz (0049b6a0)
    // of UI_ReplaceConversionString(UI_SafeTranslateString(header), value) (00619530 -> 0066df80). Returns true.
    // ---------------------------------------------------------------------------------------------------------------
    static bool Live_GetSystemInfo_desc(int controller, int type, byte[] buffer)
    {
        ReadOnlySpan<byte> header;
        switch (type)
        {
            case 0: header = "MENU_SYSINFO_VERSION_NUMBER"u8; break;
            case 1: header = "MENU_SYSINFO_CONNECTIVITY_INFO"u8; break;
            case 2: header = "MENU_SYSINFO_NAT_TYPE"u8; break;
            case 3: header = "MENU_SYSINFO_CUSTOMER_SUPPORT"u8; break;
            case 4: header = "MENU_SYSINFO_BANDWIDTH"u8; break;
            case 5: header = "MENU_SYSINFO_IP_ADDRESS"u8; break;
            case 6: header = "MENU_SYSINFO_GEOGRAPHICAL_REGION"u8; break;
            case 7: header = "MENU_SYSINFO_Q"u8; break;
            case 10: header = "MENU_SYSINFO_NAT_TYPE_LOBBY"u8; break;
            case 12: header = "PLATFORM_SYSINFO_XUID"u8; break;
            default: return true;
        }
        LuiCStr value = LuiCStr.Null;
        switch (type)
        {
            case 2:
            case 10:
            {
                bool lobby = type == 10;
                value = LuiCodParty.dwGetNATType_desc() switch
                {
                    1 => UI_SafeTranslateString(LuiCStr.Copy(lobby ? "MENU_SYSINFO_NAT_TYPE_OPEN_LOBBY"u8 : "MENU_SYSINFO_NAT_TYPE_OPEN"u8)),
                    2 => UI_SafeTranslateString(LuiCStr.Copy(lobby ? "MENU_SYSINFO_NAT_TYPE_MODERATE_LOBBY"u8 : "MENU_SYSINFO_NAT_TYPE_MODERATE"u8)),
                    3 => UI_SafeTranslateString(LuiCStr.Copy(lobby ? "MENU_SYSINFO_NAT_TYPE_STRICT_LOBBY"u8 : "MENU_SYSINFO_NAT_TYPE_STRICT"u8)),
                    _ => LuiCStr.Null,
                };
                break;
            }
            case 3:
                value = UI_SafeTranslateString(LuiCStr.Copy("MENU_SYSINFO_CUSTOMER_SUPPORT_LINK"u8));
                break;
            case 7:
                break;
            case 12:
                value = va("%lld"u8, (long)LuiCodParty.Live_UserGetXuid_desc(controller));
                break;
            default:
                break;      // 00658be0: build / connectivity / Demonware address state. NOT RETAIL: not available (the caller shows MENU_SYSINFO_NOT_AVAILABLE)
        }
        if (value.IsNull)
            value = UI_SafeTranslateString(LuiCStr.Copy("MENU_SYSINFO_NOT_AVAILABLE"u8));
        LuiCStr text = UI_ReplaceConversionString_desc(UI_SafeTranslateString(LuiCStr.Copy(header)), value);
        int n = 0;
        for (; n < buffer.Length - 1 && text[n] != 0; ++n)
            buffer[n] = text[n];
        buffer[n] = 0;
        return true;
    }

    // t6mp 00619530 -> 0066df80 (descriptive UI_ReplaceConversionString(text, s)): s is argument 1 of the "&&n"
    // replacement (UI_ReplaceConversions into a 0x400-byte buffer), returned through va("%s").
    internal static LuiCStr UI_ReplaceConversionString_desc(LuiCStr text, LuiCStr s)
    {
        var args = new LUI_CoD_ConversionArguments { argCount = 1 };
        args.args[0] = s;
        byte[] output = new byte[0x400];
        LUI_CoD_T0Seam_UI_ReplaceConversions(text, args, output, 0x400);
        return va("%s"u8, HksPrintfArg.Str(LuiCStr.At(output).Bytes));
    }

    // ===== t6mp 008bac20: rpnFunctions[91 + 0x18] "IsItemLocked": the item operand (GetOperand; FLOAT truncated, INT
    // as is, else atoi); INT BG_UnlockablesIsItemLocked(Com_LocalClient_GetControllerIndex(lcn), item) (00707a60). =====
    static void IsItemLocked(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        lui_t0_expr_push(stack, VAL_INT, BG_UnlockablesIsItemLocked_desc(Com_LocalClient_GetControllerIndex(localClientNum), item) ? 1 : 0);
    }

    // ===== t6mp 008bacd0: rpnFunctions[361 + 0x18] "IsItemLockedForAll": the item operand as above; 1 unless a local
    // client in use (Com_LocalClient_IsBeingUsed, lcn 0 .. 0) has it unlocked (00707a60 false): then 0. INT. =====
    static void IsItemLockedForAll(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int item = lui_t0_operand_int(op);
        int value = 1;
        for (int lcn = 0; lcn < 1; ++lcn)
        {
            if (Com_LocalClient_IsBeingUsed(lcn) && !BG_UnlockablesIsItemLocked_desc(Com_LocalClient_GetControllerIndex(lcn), item))
            {
                value = 0;
                break;
            }
        }
        lui_t0_expr_push(stack, VAL_INT, value);
    }

    // t6mp 00707a60: BG_UnlockablesIsItemLocked(controller, item): a controller other than 0 -> false. The item not
    // available (0041bcb0) -> true. Stats not fetched (LiveStorage_DoWeHaveAllStats 004b9f10) -> false; with stats the
    // stats buffer's unlock test (0056e750 / 006096c0): a loud trap (the Demonware stats buffer).
    internal static bool BG_UnlockablesIsItemLocked_desc(int controller, int item)
    {
        if (controller != 0)
            return false;
        if (!BG_UnlockablesIsItemAvailable_desc(controller, item))
            return true;
        if (LuiCodEngine.Current.liveStorageHaveAllStats)
            return LuiCodParty.BG_UnlockablesIsItemLockedFromBuffer_NotRetail(LuiCodEngine.Current.liveStatsBuffer_notRetail, item);   // 00707a8e: the local stats file (LiveStatsLocal.cs)
        return false;
    }

    // t6mp 0041bcb0 (descriptive BG_UnlockablesIsItemAvailable(controller, item)): an item index outside 0..0xff (or -1),
    // an item without flag 4 (+0xb), or without a content-pack index (+0xe) -> true. Otherwise, with
    // tu_allowDLCWeaponsByOwnership (029862c4) and the DLC-ownership check done (00515050: 0301e424), the controller's
    // ownership of the pack (00517f50 over 025eabf4) decides first; then (knownContentPackData[index].pack (00671690) |
    // 0x8000) & the available packs (006be230) != 0. The ownership-check state is the Steam DLC verification (the SKID
    // state machine 009229b0, not part of the port): a loud trap when it would be read. The available packs: 006be230
    // over the content-pack registry.
    internal static bool BG_UnlockablesIsItemAvailable_desc(int controller, int item)
    {
        if (item >= 0x100 || item == -1)
            return true;
        byte[] items = LuiCodEngine.Current.Unlockables.s_unlockableItems;
        int offset = BgUnlockables.ItemOffset(item);
        if ((items[offset + 0xb] & 4) == 0)
            return true;
        int content = items[offset + 0xe];
        if (content == 0)
            return true;
        uint allow = LUI_CoD_Seam_DvarFindVar(LuiCStr.Copy("tu_allowDLCWeaponsByOwnership"u8));
        if (allow != 0 && LUI_CoD_T0Seam_DvarGetBool(allow) != 0 && LuiCodParty.Live_DlcOwnershipCheckDone_NotRetail()
            && !LuiCodContent.Content_IsIndexedContentPackEnabled(LuiCodEngine.Current, content))
            return false;   // 00517f50 over 025eabf4: the pack is not owned (the ownership decides first)
        int mask = LuiCodParty.s_knownContentPackData[content].Pack | 0x8000;
        return (Content_GetAvailablePackFlags_desc() & mask) != 0;
    }

    // t6mp 006be230: the packs we have among the known packs (the content-pack registry, ContentPacks.cs).
    internal static int Content_GetAvailablePackFlags_desc() => LuiCodContent.Content_GetAvailablePackFlags();

    static readonly LUI_CoD_ExpressionFunction s_IsItemLocked = IsItemLocked;
    static readonly LUI_CoD_ExpressionFunction s_IsItemLockedForAll = IsItemLockedForAll;

    static readonly LUI_CoD_ExpressionFunction s_GetCurrentMapTableName = GetCurrentMapTableName;
    static readonly LUI_CoD_ExpressionFunction s_IsPrimaryLocalClient = IsPrimaryLocalClient;
    static readonly LUI_CoD_ExpressionFunction s_GameHost = GameHost;
    static readonly LUI_CoD_ExpressionFunction s_AcceptingInvite = AcceptingInvite;
    static readonly LUI_CoD_ExpressionFunction s_GetNonUsedControllerCount = GetNonUsedControllerCount;
    static readonly LUI_CoD_ExpressionFunction s_GetXUID = GetXUID;
    static readonly LUI_CoD_ExpressionFunction s_AloneInPartyIgnoreSplitscreen = AloneInPartyIgnoreSplitscreen;
    static readonly LUI_CoD_ExpressionFunction s_GetSystemInfo = GetSystemInfo;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_Lobby_ExpressionFunction(int index) => index switch
    {
        69 + 0x18 => s_AcceptingInvite,                            // AcceptingInvite               (recomp 006e4410)
        70 + 0x18 => s_GameHost,                                   // GameHost                      008b4710
        73 + 0x18 => s_IsPrimaryLocalClient,                       // IsSplitscreenHost             008b48f0
        161 + 0x18 => LuiCodUiExpr.s_GetPlaylistMaxPartySize,       // GetPlaylistMaxPartySize (LuiCodFunctions.Playlists.cs)
        333 + 0x18 => LuiCodUiExpr.s_GetPlaylistName,                // GetPlaylistName
        368 + 0x18 => LuiCodUiExpr.s_GetPlaylistCategoryName,        // GetPlaylistCategoryName
        91 + 0x18 => s_IsItemLocked,                               // IsItemLocked                  008bac20
        113 + 0x18 => s_GetXUID,                                   // GetXUID                       008b74b0
        193 + 0x18 => s_GetCurrentMapTableName,                    // GetCurrentMapTableName        008b6bc0
        243 + 0x18 => s_IsPrimaryLocalClient,                      // IsPrimaryLocalClient          008b48f0
        358 + 0x18 => s_AloneInPartyIgnoreSplitscreen,             // AloneInPartyIgnoreSplitscreen 008ba9e0
        378 + 0x18 => s_FormatNumberWithCommas,                    // FormatNumberWithCommas        006e71d0 (.FormatNumber.cs)
        379 + 0x18 => LuiCodUiExpr.s_GetTotalPlayersOnlineString,   // GetTotalPlayersOnlineString 006e7280 (LuiCodUiExpr.LiveGroups.cs)
        314 + 0x18 => LuiCodUiExpr.s_GetLiveGroupCount,            // GetLiveGroupCount            006e8bc0 (LuiCodUiExpr.LiveGroups.cs)
        332 + 0x18 => s_ToUpper,                                   // ToUpper                       008bd900 (.ToUpper.cs)
        247 + 0x18 => LuiCodUiExpr.s_IsFriendFromXUID,             // IsFriendFromXUID (LuiCodUiExpr.Friends.cs)
        211 + 0x18 => LuiCodUiExpr.s_IsPlayerInvitable,            // IsPlayerInvitable            006e9590
        209 + 0x18 => LuiCodUiExpr.s_IsPlayerJoinableExpr,         // IsPlayerJoinable             006e9350
        115 + 0x18 or 116 + 0x18 => LuiCodUiExpr.s_RankOfXuidZero, // GetRankByXUID / GetPrestigeByXUID (006ea2d0 / 006ea370)
        83 + 0x18 => LuiCodUiExpr.s_HasFriends,                    // HasFriends
        63 + 0x18 => LuiCodUiExpr.s_FriendsOnline,                 // FriendsOnline
        361 + 0x18 => s_IsItemLockedForAll,                        // IsItemLockedForAll            008bacd0
        367 + 0x18 => s_GetSystemInfo,                             // GetSystemInfo                 008bbaa0
        391 + 0x18 => s_GetNonUsedControllerCount,                 // GetNonUsedControllerCount     008b8a90
        // The multiplayer executable's shared "push INT 0" body 008b7d60 (SessionMode_IsZombiesGame, LuiCodUiExpr.cs)
        // sits in these slots too:
        31 + 0x18 or 37 + 0x18 or 75 + 0x18 or 84 + 0x18 or 85 + 0x18 or 123 + 0x18 or 127 + 0x18
            or 141 + 0x18 or 142 + 0x18 or 147 + 0x18 or 195 + 0x18 or 196 + 0x18 or 220 + 0x18 or 221 + 0x18
            or 239 + 0x18 or 245 + 0x18 or 250 + 0x18 or 251 + 0x18 or 322 + 0x18 or 325 + 0x18 or 336 + 0x18
            or 337 + 0x18 or 338 + 0x18 or 340 + 0x18 or 341 + 0x18 or 344 + 0x18 or 354 + 0x18 or 364 + 0x18
            or 377 + 0x18 or 380 + 0x18 or 383 + 0x18 or 385 + 0x18 or 406 + 0x18 or 408 + 0x18 or 409 + 0x18
            or 410 + 0x18 or 411 + 0x18 or 425 + 0x18 or 432 + 0x18 or 433 + 0x18 or 435 + 0x18
            => s_ConstantFalse,
        _ => null,
    };
}
