using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;
using static T6.Content.LuiCod.LuiCodParty;

namespace T6.Content.LuiCod;

// ============================================================================
// The in-game voice talkers element (UIElement:setupIngameTalkers, entry 69; the HUD's IngameVoipDock): its setup,
// render (00985e80), the talker selector (00985c10) and the talker enumerator UI_GetTalkerClientNum (0062a4d0) with
// CL_IsPlayerTalking (004c9870). C# transcription of the reference's lui_element_ingame_talkers.cpp, checked against
// the t6mp disassembly in each banner (the enumerator follows t6mp, not the reference: see its banner). The sessions
// are the party state at their retail addresses (Party.Globals.cs); the voice system (02b6ed60 / 02b6ed64) does not run
// in the port.
// ============================================================================
internal static partial class LuiCod
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupIngameTalkers_desc = 0x00466de0;   // entry 69
    public const uint T6_LUIElement_InGameTalkersRender_desc = 0x00985e80;

    static void LUI_CoD_RegisterIngameTalkersNatives()
    {
        if (!HksNatives.IsRegistered(T6_LUI_LuaCall_LUIElement_SetupIngameTalkers_desc))
            HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupIngameTalkers_desc, LUI_LuaCall_LUIElement_SetupIngameTalkers_desc,
                                nameof(LUI_LuaCall_LUIElement_SetupIngameTalkers_desc));
        Lui.Lui.LUI_RegisterRenderCallback(T6_LUIElement_InGameTalkersRender_desc, LUIElement_InGameTalkersRender_desc,
                                           nameof(LUIElement_InGameTalkersRender_desc));
    }

    // t6mp 00466de0: setupIngameTalkers: LUI_ToElement(L, 1); render (+0xe0) = 00985e80. Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupIngameTalkers_desc(uint L)
    {
        SetU(Lui.Lui.LUI_ToElement(L, 1), HL.LUIElement.renderCallback, T6_LUIElement_InGameTalkersRender_desc);
        return 0;
    }

    // t6mp 004823f0: the voice session: the game lobby's (012a7000 -> +0) when it runs in party (0048fad0), else the
    // party's (012b2308) when it does, else the game lobby session 02f5d830.
    static uint CL_GetVoiceSession_desc()
    {
        if (Party_IsRunningInParty(g_lobbyData))
            return M.U32(g_lobbyData);
        if (Party_IsRunningInParty(g_partyData))
            return M.U32(g_partyData);
        return g_lobbySession;
    }

    // t6mp 005c02a0: the local microphone is transmitting: the voice system's globals 02b6ed64 and 02b6ed60 set and
    // 0041a360 (the byte 011549e0). The port runs no voice system (both globals stay 0): false.
    static bool CL_IsLocalClientTalking_desc(int localClientNum) => false;

    // t6mp 005ae6f0: clientNum is a local client's: a local client (< cl_maxLocalClients 011c7d6c) whose connection
    // state (011c7848) is above 8 and whose cg->clientNum (005d0ea0) is clientNum.
    static bool CL_IsLocalClientNum_desc(int clientNum)
    {
        var engine = LuiCodEngine.Current;
        var host = Lui.Lui.RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
        if (host.ClientConnectionState <= 8)
            return false;
        var cg = engine.cgArray ?? throw new HksTrapException(0x005d0ea0, "cgArray is NULL (retail dereferences it)");
        return cg.clientNum == clientNum;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004c9870: CL_IsPlayerTalking(session, lcn, clientNum): false unless the session's member clientNum is active
    // (006181a0: +0x60 + clientNum * 0x48); the local member (Session_FindRegisteredUser 005f8040 of Live_UserGetXuid
    // (controller) 0054fbd0) -> 005c02a0; any other -> Voice_IsXuidTalking(session, controller, member xuid 006a5b00).
    // ---------------------------------------------------------------------------------------------------------------
    static bool CL_IsPlayerTalking_desc(uint session, int localClientNum, int clientNum)
    {
        if (M.U8(session + 0x60 + (uint)clientNum * 0x48) == 0)
            return false;
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (Session_FindRegisteredUser(session, Live_UserGetXuid_desc(controller)) == clientNum)
            return CL_IsLocalClientTalking_desc(localClientNum);
        ulong xuid = M.U32(session + 0x68 + (uint)clientNum * 0x48) | ((ulong)M.U32(session + 0x6c + (uint)clientNum * 0x48) << 32);
        return Voice_IsXuidTalking_desc(session, controller, xuid);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0062a4d0: UI_GetTalkerClientNum(lcn, uiContext, talkerIndex): session = 004823f0; the local member's slot
    // (005f8040); 0042e800 (PC: false) twice, so the local slot is the first talker only when 005c02a0 says the local
    // microphone transmits (talkerIndex 0 returns it; otherwise the count starts at 1). Then every client below
    // com_maxclients that is not a local client's (005ae6f0) and talks (004c9870): the talkerIndex'th is returned.
    // -1 when none.
    // ---------------------------------------------------------------------------------------------------------------
    static int UI_GetTalkerClientNum_desc(int localClientNum, int talkerIndex)
    {
        uint session = CL_GetVoiceSession_desc();
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        int localSlot = Session_FindRegisteredUser(session, Live_UserGetXuid_desc(controller));
        int found = 0;
        if (CL_IsLocalClientTalking_desc(localClientNum))
        {
            if (talkerIndex == 0)
                return localSlot;
            found = 1;
        }
        int maxClients = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8)
                                           ?? throw new InvalidOperationException("com_maxclients is not registered"));
        for (int clientNum = 0; clientNum < maxClients; ++clientNum)
        {
            if (CL_IsLocalClientNum_desc(clientNum))
                continue;
            if (!CL_IsPlayerTalking_desc(session, localClientNum, clientNum))
                continue;
            if (found == talkerIndex)
                return clientNum;
            ++found;
        }
        return -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00985c10 (EAX = textColor, ECX = element, ...): cg_drawTalk (01142398) 0 or a movie render (00584a10): false.
    // Both colours = the element RGB. The theater's demo arm (game mode 5 and a playing demo) is not transcribed (the
    // port plays no demo). Otherwise the talker (0062a4d0) and its clientinfo; a found talker's name / icon / enemy
    // colour selection is not transcribed yet (unreachable: the port's sessions have no remote talkers).
    // ---------------------------------------------------------------------------------------------------------------
    static bool LUIElement_InGameTalkers_Selected_desc(int localClientNum, int talkerIndex)
    {
        int drawTalk = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("cg_drawTalk"u8)
                                         ?? throw new InvalidOperationException("cg_drawTalk is not registered"));
        if (drawTalk == 0)
            return false;
        if (LuiCodEngine.Current.demoPlaying)
            throw new HksTrapException(0x00584a1a, "Demo_IsRenderingMovie / the theater's talkers: demo playback is not transcribed");
        int clientNum = UI_GetTalkerClientNum_desc(localClientNum, talkerIndex);
        if (clientNum < 0)
            return false;
        throw new HksTrapException(0x00985d7b, $"the in-game talker row of client {clientNum} (name, icon, enemy colour) is not transcribed");
    }

    // t6mp 00985e80: up to four talker rows (the gap grows by 3 per row until 12); each selected talker draws its
    // icon and name (not reachable yet: see 00985c10).
    public static void LUIElement_InGameTalkersRender_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        for (int talkerIndex = 0, gap = 0; gap < 12; ++talkerIndex, gap += 3)
        {
            if (!LUIElement_InGameTalkers_Selected_desc(localClientNum, talkerIndex))
                continue;
        }
    }
}
