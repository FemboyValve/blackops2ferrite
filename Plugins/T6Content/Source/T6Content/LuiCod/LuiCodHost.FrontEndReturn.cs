using T6.Content.Hks;
using T6.Content.Loader;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's way back to the front end when a match ends, in the same process and with the same client: Com_Shutdown
// (t6mp 00623240: SV_Frame's kill-server arm 004d990f, SV_KillServer_f 00892595), the front-end menu Com_Frame then
// opens (the once-per-LUI-state UI_SetActiveMenu 00633100 with UI_GetFrontendMenu 008a70b0), and the lobby that menu is
// after a system-link match (UI_SetActiveMenu case 0x14 -> UI_SetupLobby 0089d070). The party state (g_lobbyData, the
// session modes, the game settings) is the client's memory and survives the match, as in retail: the player comes back
// to the lobby they started the match from.
//
// Read from the t6mp disassembly; the reference's client transcriptions (cl_map_client.cpp Com_ShutdownInternal /
// Com_Shutdown / CL_Map_StartHunkUsers_desc, cl_ui_client.cpp CL_UI_GetFrontendMenu_desc, lui_cod_ui_lobby_mp.cpp
// UI_SetupLobby_S8MP) name the callees.
//
// t6zm runs the same path (Z-17; capstone twin match, address operands masked, build/t6-Z-17-20261011/twin.log): Com_ShutdownInternal
// 0088b880, Com_Shutdown 005b1440 / 005ffe20, 004f91b0 = t6zm 004a5fa0, Com_Frame's tail 0088b525, 00633100 = 00454780,
// 0045be10 = 005c2900, UI_GetFrontendMenu 008a5580, UI_SetActiveMenu 006d2140 (case 0x14 at 006d27cc, "PrivateLocalGameLobby"
// 00c07bc8), UI_SetupLobby 0089b610: all instruction-identical. A Zombies system-link match also returns to its game lobby.
// The live client (T6Client / T6ContentPlugin.ProcessSessionExit) and the flow harness both take this path.
// ============================================================================
internal sealed partial class LuiCodHost
{
    // ===========================================================================
    // t6mp 0088d140: Com_ShutdownInternal(finalmsg), the statements after SV_Shutdown (00584240), then Com_Shutdown's
    // own (00623240): CL_InitRenderer (0048b220: the Ferrite renderer runs) and 005efaf0. The statements before
    // SV_Shutdown are ShutdownLocalMatch (CL_Disconnect 004a2ee0, CL_ShutdownAll 006830f0); the host runs it, retires its
    // server and world (SV_Shutdown; the level's zones go with step 0088dfb0 below) and then calls this.
    //   0088d166  Dvar_ResetDvars(8); Dvar_ResetDvars(0x100)                (006527b0)
    //   0088d177  Com_Restart (005a6170): the hunk, script and render restarts, the host's
    //   0088d17c  Com_UnloadFrontEnd(1) inlined (0066cfd0)
    //   0088d1e7  004f91b0(1): Com_UnloadFrontEnd(1) again, the per-local-client arrays freed, the client count
    //             (011c7d6c) 0, com_maxclients (025e456c) = 0x12, the allocation's count (00d49724) = 0x12
    //   005efaf0  Com_LoadCommonFastFile (0088d0b0); 0088dfb0 = the client arm of 00649f20: DB_LoadXAssets({0, 0,
    //             0x1c400}) (the level's zones go), CL_AllocatePerLocalClientMemory(0) (00651a50),
    //             LUI_CoD_AllocExtraFrontendMemory, R_UI3D_OnetimeInit / SetupTextureWindow, DB_InitFrontendXAssets(1);
    //             UI_SetMap("", "") (0069fc20); UI_SetLoadingScreenMaterial("") (004c50e0); CL_StartHunkUsers
    //             (004316a0: CL_InitUI, the front end's LUI); 005cb390(1, 1) (the matchmaking record's advertise flag,
    //             Demonware's); xblive_matchEndingSoon = 0; clientGameStates[0].controllerIndex = 0; the quit a host
    //             migration latched (025e3cec, never set offline).
    // Com_Frame's next disconnected frame opens the front-end menu (ComFrameTail).
    // ===========================================================================
    internal void CompleteLocalMatchShutdown()
    {
        using (Enter())
        {
            Dvars.Dvar_ResetDvars(8);                                               // 0088d166
            Dvars.Dvar_ResetDvars(0x100);                                           // 0088d170
            Com_UnloadFrontEnd(true);                                               // 0088d17c..0088d1dc
            CL_FreePerLocalClientMemory_desc(true);                                 // 0088d1e7 jmp 004f91b0
            db_.LoadCommonFastFile();                                               // 005efaf0 0088d0b0
            db_.LoadXAssets([new XZoneInfo(null, 0, 0x1c400)]);                     // 0088dfb0: 00649f20's client arm
            CL_AllocatePerLocalClientMemory(0);
        }
        PrepareFrontEnd();                                                          // LUIExtra, the UI3D target
        using (Enter())
        {
            db_.InitFrontendXAssets(true);
            UI_SetMap([], []);                                                      // 005efb04
            UI_SetLoadingScreenMaterial([]);                                        // 005efb0e
            CL_StartHunkUsers();                                                    // 005efb18
            Dvars.Dvar_SetBoolFromSource(Dvars.Dvar_FindVar("xblive_matchEndingSoon"u8), false, DvarSetSource.Internal);
            Engine.clientGameStates[0].controllerIndex = 0;                         // 005efb3b 00590f70
        }
    }

    // t6mp 004f91b0(reinitLui): Com_UnloadFrontEnd(reinitLui) (0066cfd0); with clients allocated (011c7d6c > 0) the
    // "PerLocalClient" memory is freed and the arrays' pointers (012283b4 / 012283b8: cgArray / cgsArray and the entity
    // arrays behind them) cleared; the count 0; com_maxclients = 0x12; 00d49724 = 0x12.
    void CL_FreePerLocalClientMemory_desc(bool reinitLui)
    {
        Com_UnloadFrontEnd(reinitLui);                                              // 004f91b5
        Engine.sceneViewport = null;
        Engine.cgsArray = null;
        Engine.cgArray = null;
        Engine.ClearLegacyHudMenus();
        Engine.ResetLegacyUiMenus();
        if (Dvars.Dvar_FindVar("com_maxclients"u8) is { } maxClients)
            Dvars.Dvar_SetIntFromSource(maxClients, 0x12, DvarSetSource.Internal);  // 004f9259
        perLocalClientMemoryFlags_ = -1;   // no allocation: the next CL_AllocatePerLocalClientMemory allocates (the count differs)
    }

    // ===========================================================================
    // t6mp 0088cdd5..0088ce06, Com_Frame's statements after CL_Frame: with the primary client CA_DISCONNECTED (0) or in
    // state 2, the guarded front-end menu (00633100 with 0045be10's menu). The host calls it after the frame's screen.
    // ===========================================================================
    public void ComFrameTail()
    {
        if (ConnectionState is not (0 or 2))
            return;
        using (Enter())
            UI_SetActiveMenuGuarded_desc(Engine.primaryLocalClient, Math.Max(UI_GetFrontendMenu_desc(), 1));   // 0045be10
    }

    // t6mp 00633100(localClientNum, menu): under the LUI critical section (try-enter 005c48f0(0x28); not entered: nothing).
    // The root record is LUI_CoD_rootData[0] on the front end (0105085c), else the controller's (034263e0 + 0xb0 * (1 +
    // controller)); its byte +0xad says the menu was set for this LUI state (LUI_CoD_Init clears the records). Not set:
    // UI_SetActiveMenu(lcn, menu) (005c2cb0); menu 0x10 then runs 005e7bf0(controller, 1); the byte is set.
    void UI_SetActiveMenuGuarded_desc(int localClientNum, int menu)
    {
        if (LUI_luaVM == 0)
            return;   // no LUI state: nothing to open a menu on (retail's wrapper runs only with the UI started)
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        uint root = LuiCod.LUI_CoD_isFrontend_desc ? LuiCod.LUI_CoD_rootData(0) : LuiCod.LUI_CoD_rootData(1 + controller);
        var m = HksVm.Current.Memory;
        if (m.U8(root + RootData_menuSet) != 0)
            return;
        UI_SetActiveMenu(localClientNum, menu);
        if (menu == 0x10)
            LUI_CoD_SystemNeedsUpdate(controller, 1);       // 005e7bf0 = LUI_CoD_SystemNeedsUpdate(controller, 1) [recomp cl_ui_setactivemenu_lobbies.cpp]
        m.W8(root + RootData_menuSet, 1);
    }

    /// <summary>RootData +0xad: the front-end menu was set for this LUI state (00633100).</summary>
    const uint RootData_menuSet = 0xad;

    // ===========================================================================
    // t6mp 008a70b0: the front-end menu of the current session (uiMenuCommand_t), -1 for none.
    // In the game lobby (g_lobbyData.inParty 012b058c): offline session mode -> 0xb; system link -> 0x14; no game mode ->
    // 1; game mode 3 -> 0x11; 6 -> 0x13; 1 -> 0x12; 5 -> 0x15; else 0x10. Otherwise: system link with a used local
    // client -> 0xc; offline session mode or game mode 2 -> 0xb; no private party (g_partyData.inParty 012bb894) -> -1;
    // no game mode -> 2; game mode 3 -> 0xe; 6 -> 0xf; else 2.
    // ===========================================================================
    /// <summary>UI_GetFrontendMenu (t6mp 008a70b0 / t6zm 008a5580) for the client's current party state (call inside Enter).</summary>
    internal int FrontendMenu => UI_GetFrontendMenu_desc();

    int UI_GetFrontendMenu_desc()
    {
        var m = HksVm.Current.Memory;
        bool Session(int mode) => (Engine.sessionModeState & (1 << mode)) != 0;
        bool Game(int mode) => (Engine.gameModeState & (1 << mode)) != 0;
        if (m.I32(LuiCodParty.g_lobbyData + 0x958c) != 0)
        {
            if (Session(0)) return 0xb;
            if (Session(1)) return 0x14;
            if (Engine.gameModeState == 0) return 1;                                // 004ebd70
            if (Game(3)) return 0x11;
            if (Game(6)) return 0x13;
            if (Game(1)) return 0x12;
            return Game(5) ? 0x15 : 0x10;
        }
        if (Session(1) && (Engine.clientGameStates[0].flags & 1) != 0)              // 00614ea0 false
            return 0xc;
        if (Session(0) || Game(2)) return 0xb;
        if (m.I32(LuiCodParty.g_partyData + 0x958c) == 0) return -1;
        if (Engine.gameModeState == 0) return 2;
        if (Game(3)) return 0xe;
        return Game(6) ? 0xf : 2;
    }

    // ===========================================================================
    // t6mp 005c333c, UI_SetActiveMenu case 0x14 (the system-link game lobby): UI_SetupLobby(lcn, false,
    // "PrivateLocalGameLobby" (00c1fac8), 1, party_maxplayers_systemlink (012a6abc), party_maxlocalplayers_systemlink
    // (012a6988), true); 005be860(0) (session-mode bit 2, online, cleared); Com_SessionMode_SetMode(0, 0);
    // Com_SessionMode_SetMode(1, 1) (00525b60). Returns 1.
    // ===========================================================================
    int UI_SetActiveMenu_SystemLinkLobby(int localClientNum)
    {
        UI_SetupLobby(localClientNum, false, "PrivateLocalGameLobby"u8, 1,
            Dvars.Dvar_FindVar("party_maxplayers_systemlink"u8), Dvars.Dvar_FindVar("party_maxlocalplayers_systemlink"u8), true);
        Engine.sessionModeState &= unchecked((int)0xfffffffb);                      // 005be860(0)
        Com_SessionMode_SetMode(0, false);
        Com_SessionMode_SetMode(1, true);
        return 1;
    }

    // ===========================================================================
    // t6mp 0089d070: UI_SetupLobby(lcn (EDI), isParty, menuName, gameMode, maxPlayersDvar, maxLocalPlayersDvar, stopDemo).
    //   SND_FadeIn (005c81f0: with the sound system up, sound command 10; the sound system's)
    //   stopDemo: a demo download buffer (005d5910) is returned (004f5220 with 005cfc30's size); g_lobbyData.demoFileId
    //     (012b05a8, 8 bytes) and demoFileSize (012b05b0) = 0; ui_demoname (0294e20c) = ""
    //   in an online (0043e970), system-link or offline session mode: isParty: Party_Sleep(&g_lobbyData) (00477b10), a
    //     created game-lobby session (session +8) is stopped (Party_StopParty(&g_lobbyData, 0) 00657160),
    //     Party_Awake(&g_partyData, controller) (005e8ce0); else Party_Sleep(&g_partyData), Party_Awake(&g_lobbyData,
    //     controller)
    //   00663a80(isParty ? &g_partyData : &g_lobbyData, gameMode, maxPlayersDvar, maxLocalPlayersDvar)
    //   menuName: 00433360(lcn, 1) (key catcher 0x10 added, 00573c70), "open_menu" {menuName, controller} on the
    //     controller's root
    //   UI_OpenErrorPopup(lcn) (00695540)
    // ===========================================================================
    void UI_SetupLobby(int localClientNum, bool isParty, ReadOnlySpan<byte> menuName, int gameMode, Dvar? maxPlayersDvar,
        Dvar? maxLocalPlayersDvar, bool stopDemo)
    {
        var m = HksVm.Current.Memory;
        if (stopDemo)
        {
            if (Engine.demoMemory != 0)                                             // 005d5910
                throw new HksTrapException(0x004f5220, "UI_SetupLobby with an allocated theater demo buffer");
            m.W32(LuiCodParty.g_lobbyData + 0x95a8, 0);
            m.W32(LuiCodParty.g_lobbyData + 0x95ac, 0);
            m.W32(LuiCodParty.g_lobbyData + 0x95b0, 0);
            Dvars.Dvar_SetStringFromSource(Dvars.Dvar_FindVar("ui_demoname"u8), ""u8);
        }
        bool online = (Engine.sessionModeState & 4) != 0;                           // 0043e970
        bool systemLink = (Engine.sessionModeState & 2) != 0, offline = (Engine.sessionModeState & 1) != 0;
        if (online || systemLink || offline)
        {
            int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
            if (isParty)
            {
                LuiCodParty.Party_Sleep(LuiCodParty.g_lobbyData);
                if (m.U8(m.U32(LuiCodParty.g_lobbyData) + 8) != 0)
                    LuiCodParty.Party_StopParty(LuiCodParty.g_lobbyData, false);
                LuiCodParty.Party_Awake(LuiCodParty.g_partyData, controller);
            }
            else
            {
                LuiCodParty.Party_Sleep(LuiCodParty.g_partyData);
                LuiCodParty.Party_Awake(LuiCodParty.g_lobbyData, controller);
            }
        }
        UI_SetupLobbyParty_desc(online, systemLink, gameMode, maxPlayersDvar, maxLocalPlayersDvar);
        if (!menuName.IsEmpty)
        {
            LuiCodSeam.LUI_CoD_T1Seam_AddKeyCatchers(localClientNum, 0x10);         // 00433360(lcn, 1)
            int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
            if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), "open_menu"u8, LUI_luaVM) != 0)
            {
                LUI_SetTableString("menuName"u8, menuName, LUI_luaVM);
                LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
                LUI_EndEvent(LUI_luaVM);
            }
        }
        UI_OpenErrorPopup(localClientNum);
    }

    // t6mp 00663a80(party, gameMode, maxPlayersDvar, maxLocalPlayersDvar) (the party argument is not read): online or
    // system link: party_maxplayers (012a69fc) = the dvar's value when one is given (005a52e0); party_maxlocalplayers
    // (012a6a7c) likewise (00677400). Com_GameMode_ResetModes (006d0510); gameMode other than 9:
    // Com_GameMode_SetMode(gameMode, 1) (00402a30). Not dedicated and online, outside game modes 0 / 6 / 5 or with the
    // game lobby not running in party: party_maxplayers = 00615aa0(primary controller).
    void UI_SetupLobbyParty_desc(bool online, bool systemLink, int gameMode, Dvar? maxPlayersDvar, Dvar? maxLocalPlayersDvar)
    {
        Dvar? partyMaxPlayers = Dvars.Dvar_FindVar("party_maxplayers"u8);
        if (online || systemLink)
        {
            if (maxPlayersDvar != null)
                Dvars.Dvar_SetIntFromSource(partyMaxPlayers, Dvars.Dvar_GetInt(maxPlayersDvar), DvarSetSource.Internal);
            if (maxLocalPlayersDvar != null)
                Dvars.Dvar_SetIntFromSource(Dvars.Dvar_FindVar("party_maxlocalplayers"u8), Dvars.Dvar_GetInt(maxLocalPlayersDvar),
                    DvarSetSource.Internal);
        }
        Engine.gameModeState = 0;                                                   // 006d0510
        if (gameMode != 9)
            Engine.gameModeState |= 1 << gameMode;                                  // 00402a30
        if (DedicatedValue() == 0 && online)
        {
            bool Game(int mode) => (Engine.gameModeState & (1 << mode)) != 0;
            if ((!Game(0) && !Game(6) && !Game(5)) || !LuiCodParty.Party_IsRunningInParty(LuiCodParty.g_lobbyData))
                LuiCodParty.Party_SetMaxPlayersFromProfile(LuiCodSeam.Com_ControllerIndexes_GetPrimary());      // party_maxplayers = 00615aa0(primary controller)
        }
    }
}
