using T6.Content.Hks;
using T6.Content.Lui;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.LuiCod;

// ============================================================================
// The VoIP image element (UIElement method 68 "setupVoipImage", ui/t6/voipimage.lua: one per lobby player-list row),
// transcribed from the t6mp disassembly in each banner (the reference's lui_element_voip_s12.cpp was read against it).
// It lives in the LuiCod layer because its layout reads the party (g_lobbyData / g_partyData, Party.*.cs); the setup
// method and the layout callback are registered with LUI core at their t6mp addresses (LUI_CoD_RegisterNatives).
//
// The element reuses +0xb8 as an int: the row's party member index ("clientNum").
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>sharedUiInfo.talkingIcons (t6mp 0296ee48 "nottalkingicon", 0296ee4c "talkingicon", 0296ee50
    /// "voice_off"), registered by UI_InitOnceForAllClients (00501136..0050116c) after UI_LoadMaps.</summary>
    public readonly uint[] uiTalkingIcons = new uint[3];

    /// <summary>The platform blocked-player list CL_IsPlayerMuted reads first (t6mp count 0304f7f0, xuids 0304f7f8;
    /// filled from the Steam friends' blocked list, which the port has no source for: empty).</summary>
    public readonly List<ulong> blockedPlayerXuids = [];

    /// <summary>The party mute list (t6mp head 012a6edc, count 012a6ed8: nodes {xuid, muted byte +8, next +0xc}),
    /// written by the in-lobby mute actions (not part of the port: empty).</summary>
    public readonly List<(ulong Xuid, byte Muted)> partyMutePlayerList = [];
}

internal static partial class LuiCod
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupVoipImage_desc = 0x0046e1a0;   // entry 68
    public const uint T6_LUIElement_VoipImageLayout_desc = 0x00985b60;

    /// <summary>Registers the VoIP image's method and layout callback (with the LuiCod natives).</summary>
    static void LUI_CoD_RegisterVoipImageNatives()
    {
        if (!HksNatives.IsRegistered(T6_LUI_LuaCall_LUIElement_SetupVoipImage_desc))
            HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupVoipImage_desc, LUI_LuaCall_LUIElement_SetupVoipImage_desc,
                                nameof(LUI_LuaCall_LUIElement_SetupVoipImage_desc));
        Lui.Lui.LUI_RegisterLayoutCallback(T6_LUIElement_VoipImageLayout_desc, LUIElement_VoipImageLayout_desc,
                                           nameof(LUIElement_VoipImageLayout_desc));
    }

    /// <summary>UI_InitOnceForAllClients' three talking icons (00501136..0050116c: Material_RegisterHandle 00734000).</summary>
    public static void UI_RegisterTalkingIcons_desc()
    {
        var e = LuiCodEngine.Current;
        e.uiTalkingIcons[0] = Lui.Lui.LUI_Material_RegisterHandle_desc("nottalkingicon"u8);
        e.uiTalkingIcons[1] = Lui.Lui.LUI_Material_RegisterHandle_desc("talkingicon"u8);
        e.uiTalkingIcons[2] = Lui.Lui.LUI_Material_RegisterHandle_desc("voice_off"u8);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0046e1a0: UIElement:setupVoipImage(clientNum): element = LUI_ToElement(L, 1) (006aa7c0); layout callback
    // (+0xdc) = 00985b60, render callback (+0xe0) = LUIElement_UIImageRender (009846d0); +0xb8 = _ftol2(tonumber(
    // argument 2)) (00438890, 00a74ee0), 0 without one. Returns 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupVoipImage_desc(uint L)
    {
        uint e = Lui.Lui.LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_VoipImageLayout_desc);
        SetU(e, HL.LUIElement.renderCallback, Lui.Lui.T6_LUIElement_UIImageRender);
        uint o = Lui.Lui.LUI_ArgObj(L, 2);
        SetU(e, 0xb8, o != 0 ? (uint)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(o))) : 0u);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00985b60 (descriptive LUIElement_VoipImageLayout): with every local client disconnected (005c09c0, the front
    // end): material = 00985b00(lcn, clientNum); alpha 1 when clientNum != -1, a running party we are in exists
    // (00548cf0) and 0053b7d0(party, primary controller (00576cc0), clientNum): 00684540 (1 on PC) and the member's
    // headsetPresent (+0x25); else 0. In a game use the registered server-session mute/talker material (005d5d40).
    // The client image uses 02f5d830 for this session, the mapped g_lobbySession address. Then clear the cached bit,
    // store alpha (+0x54), and run the default
    // layout (00630bd0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUIElement_VoipImageLayout_desc(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                       int realDeltaMs, uint L)
    {
        int clientNum = (int)U(element, 0xb8);
        float alpha = 0.0f;
        if (!lui_cod_CL_AllLocalClientsDisconnected())
        {
            uint material = CG_IsInGamePlayerListPlayerTalking_desc(localClientNum, clientNum);
            SetU(element, HL.LUIElement.material, material != 0 ? material : LUI_CoD_whiteMaterial_desc);
            if (material != 0) alpha = 1.0f;
        }
        else
        {
            SetU(element, HL.LUIElement.material, LUI_VoipImageMaterial_desc(localClientNum, clientNum));
            if (clientNum != -1)
            {
                uint party = LuiCodParty.Party_GetRunningInParty_desc();
                if (party != 0)
                {
                    _ = LuiCodSeam.Com_ControllerIndexes_GetPrimary();
                    if (Hks.HksVm.Current.Memory.U8(LuiCodParty.Member(party, clientNum) + 0x25) != 0)
                        alpha = 1.0f;
                }
            }
        }
        SetFlags(element, Flags(element) & ~Lui.Lui.LUI_FLAG_LAYOUT_CACHED);
        SetF(element, HL.LUIElement.alpha, alpha);
        Lui.Lui.LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
    }

    // Unchanged t6mp 005d5d40 calls session mute 00414ef0, PC voice-platform 0042e800
    // (false), and CL_IsPlayerTalking 004c9870. Session_GetXuid 0045c710 returns zero
    // for an unregistered user before the shared blocked/party mute-list query.
    internal static uint CG_IsInGamePlayerListPlayerTalking_desc(int localClientNum, int clientNum)
    {
        uint session = LuiCodParty.g_lobbySession;
        ulong xuid = LuiCodParty.Session_IsUserRegistered(session, clientNum)
            ? M.U32(session + 0x68 + (uint)clientNum * 0x48) |
              ((ulong)M.U32(session + 0x6c + (uint)clientNum * 0x48) << 32)
            : 0;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (CL_IsPlayerMuted_desc(controller, xuid) != 0)
            return Lui.Lui.LUI_Material_RegisterHandle_desc("voice_off"u8);
        return CL_IsPlayerTalking_desc(session, localClientNum, clientNum)
            ? Lui.Lui.LUI_Material_RegisterHandle_desc("voice_on"u8) : 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00985b00 (EAX = localClientNum, ESI = clientNum): controller = Com_LocalClient_GetControllerIndex(lcn)
    // (00534d70); clientNum -1 or no running party (00548cf0): talkingIcons[0]; 00444480(party, controller, clientNum)
    // (00684540 and CL_IsPlayerMuted(controller, member.player) 004fc950 != 0): talkingIcons[2]; else
    // talkingIcons[00405db0(party, controller, clientNum)] = talkingIcons[Voice_IsXuidTalking(party->session,
    // controller, member.player) (006be160)].
    // ---------------------------------------------------------------------------------------------------------------
    static uint LUI_VoipImageMaterial_desc(int localClientNum, int clientNum)
    {
        var e = LuiCodEngine.Current;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (clientNum == -1)
            return e.uiTalkingIcons[0];
        uint party = LuiCodParty.Party_GetRunningInParty_desc();
        if (party == 0)
            return e.uiTalkingIcons[0];
        var m = Hks.HksVm.Current.Memory;
        uint member = LuiCodParty.Member(party, clientNum);
        ulong xuid = m.U32(member + 0x38) | (ulong)m.U32(member + 0x3c) << 32;
        if (CL_IsPlayerMuted_desc(controller, xuid) != 0)
            return e.uiTalkingIcons[2];
        return e.uiTalkingIcons[Voice_IsXuidTalking_desc(m.U32(party), controller, xuid) ? 1 : 0];
    }

    // t6mp 004fc950: CL_IsPlayerMuted(controller, xuid): the blocked list (00402130: 0304f7f0 entries at 0304f7f8)
    // holds it -> 1; else the party mute list (00549370: the node with that xuid, its muted byte) set -> 4; else 0.
    internal static int CL_IsPlayerMuted_desc(int controller, ulong xuid)
    {
        _ = controller;
        var e = LuiCodEngine.Current;
        if (e.blockedPlayerXuids.Contains(xuid))
            return 1;
        foreach (var (x, muted) in e.partyMutePlayerList)
        {
            if (x == xuid)
                return muted != 0 ? 4 : 0;
        }
        return 0;
    }

    // Voice_MuteMemberByXuid 007f35e0 / Voice_UnmuteMemberByXuid 007f3660;
    // Party_AddXuidIntoMutePlayerList 004ef4e0. Existing nodes update in place;
    // absent nodes prepend, recycling the tail when all 64 source entries are used.
    internal static void Voice_SetMemberMuted(ulong xuid, bool muted)
    {
        var list = LuiCodEngine.Current.partyMutePlayerList;
        int index = list.FindIndex(entry => entry.Xuid == xuid);
        if (index >= 0)
            list[index] = (xuid, muted ? (byte)1 : (byte)0);
        else
        {
            if (list.Count >= 64) list.RemoveAt(list.Count - 1);
            list.Insert(0, (xuid, muted ? (byte)1 : (byte)0));
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006be160: Voice_IsXuidTalking(session, controller, xuid): not signed in (005913f0: signInState <= 0) ->
    // false. A local player's xuid (005d0f40): both voice-init words (02b6ed64 / 02b6ed60: the voice capture, which
    // the port does not start) and Voice_IsAvailable (0041a360: the never-written byte 011549e0) -> false. Otherwise
    // the registered session user (0060b420) below 18 talks when Sys_Milliseconds() - s_clientTalkTime[n] < 300: the
    // remote voice packets are the network layer's (a loud trap: no remote session member exists offline).
    // ---------------------------------------------------------------------------------------------------------------
    static bool Voice_IsXuidTalking_desc(uint session, int controller, ulong xuid)
    {
        var e = LuiCodEngine.Current;
        if (controller != 0)
            throw new HksTrapException(0x006be160, $"s_winUserData[{controller}]: PC has one Live user record");
        if (e.liveSignInState <= 0)
            return false;
        if (xuid == e.liveXuid)
            return false;
        int n = LuiCodParty.Session_FindRegisteredUser(session, xuid);
        if ((uint)n < 0x12)
            return false;   // NOT RETAIL: the voice packets' talk times (s_clientTalkTime) do not exist: the port has no voice, so a remote session member never talks
        return false;
    }
}
