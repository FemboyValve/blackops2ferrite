using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_element_table.cpp: t6mp 00c8dba0, the UIElement luaL_Reg table (131 entries + terminator), verified
// entry by entry (name string and function address) against the retail image by the reference. Unit
// S7-ELEMENT-CORE owns the table; its own bodies live in LuiElementMethods.cs.
//
// Every entry is (name, t6mp address); the call goes through HksNatives. Bodies:
//   * S7-ELEMENT-CORE (this unit, LuiElementMethods.cs): registered by LUI_RegisterNatives below;
//   * 00968300 LUI_LuaCall_Print ("return 0", the VM's hks_lib_misc) for setRoot, setOwnerControllerIndex,
//     setupCredit, setupWristWatch, setupWiiUReticlePreview, setupHudElems, setupCinematicSubtitles;
//   * the front-end custom elements of lui_element_frontend_extra.cpp (setupBitchinFX, setupTiles,
//     setTileHorizontally, setTileVertically, setupRTSPOIBar, setupDashes, setupPlayerEmblemServer, setupLoadingBar,
//     setupLoadingStatusText, setupSafeAreaBoundary): LUI part 2 (LuiElementFrontendExtra*.cs) registers them;
//   * the in-game HUD / compass / talker / voip / ammo / EKG / game-message setups: not ported (T6FrontEndScope: the
//     front end does not draw the HUD). Nothing registers them, so a call is the loud HksNatives trap naming the t6mp
//     address (HksTrapException, not a swallowed Lua error). The reference's fallback for them was a Lua error
//     "UIElement:<name> is not transcribed yet (t6mp <addr>)" (lui_element_table.cpp LUI_ELEMENT_METHOD_TRAP).
// Two pairs share a retail body (005fbc30: setTileHorizontally and setEntityContainerScale; 00590f20:
// setTileVertically and setEntityContainerScaleClamp), so each pair holds one address, as the retail table does.
// ============================================================================

internal static partial class Lui
{
    static hks_luaL_Reg R(string name, uint func) => new(System.Text.Encoding.ASCII.GetBytes(name), func);

    /// <summary>t6mp 00c8dba0: the 131 UIElement methods in retail order (LUI_InitLuaStructures 0096d880 registers it
    /// with luaL_register(L, NULL, ...) on LUI.UIElement's metatable __index).</summary>
    public static readonly hks_luaL_Reg[] LUI_UIElementMethods =
    [
        R("registerAnimationState", 0x0096b960),              //   0 S7-ELEMENT-CORE
        R("setRoot", T6_LUI_LuaCall_Print),                     //   1 00968300 ("return 0")
        R("addElementToC", 0x0096bab0),                         //   2
        R("addElementBeforeInC", 0x0096bb80),                   //   3
        R("addElementAfterInC", 0x0096bc00),                    //   4
        R("removeElement", 0x0096bc80),                         //   5
        R("removeAllChildren", 0x0096bcb0),                     //   6
        R("isInFocus", 0x0096bcd0),                             //   7
        R("setFocus", 0x0096bd20),                              //   8
        R("getParent", 0x0096bd70),                             //   9
        R("getFirstChild", 0x0096bda0),                         //  10
        R("getLastChild", 0x0096bdd0),                          //  11
        R("getNextSibling", 0x0096be00),                        //  12
        R("getPreviousSibling", 0x0096be30),                    //  13
        R("getNumChildren", 0x0096be60),                        //  14
        R("getPriority", 0x0096beb0),                           //  15
        R("setPriority", 0x0096bef0),                           //  16
        R("setLayoutCached", 0x0096bf50),                       //  17
        R("setTextInC", 0x0096c010),                            //  18
        R("setImage", 0x0096bfa0),                              //  19
        R("setRGB", 0x0096c080),                                //  20
        R("setAlpha", 0x0096c130),                              //  21
        R("setFont", 0x0096c1b0),                               //  22
        R("setSpacing", 0x0096c230),                            //  23
        R("setAlignment", 0x0096c290),                          //  24
        R("setZoom", 0x0096c310),                               //  25
        R("setXRot", 0x0096c390),                               //  26
        R("setYRot", 0x0096c410),                               //  27
        R("setZRot", 0x0096c490),                               //  28
        R("setScale", 0x0096c510),                              //  29
        R("setShaderVector", 0x0096c620),                       //  30
        R("setUI3DWindow", 0x0096c5a0),                         //  31
        R("getLocalRect", 0x0096cb50),                          //  32
        R("getRect", 0x0096cbc0),                               //  33
        R("setLeftRight", 0x0096cc80),                          //  34
        R("setTopBottom", 0x0096cd80),                          //  35
        R("getAnimationFraction", 0x0096ce90),                  //  36
        R("getUseStencil", 0x0096cee0),                         //  37
        R("setUseStencil", 0x0096cf20),                         //  38
        R("setUseGameTime", 0x0096cf70),                        //  39
        R("animateToState", 0x0096dcd0),                        //  40
        R("beginAnimation", 0x0096df20),                        //  41
        R("completeAnimation", 0x0096e0d0),                     //  42
        R("getHeight", 0x0096d010),                             //  43
        R("applyElementTransform", 0x0096d050),                 //  44
        R("undoElementTransform", 0x0096d070),                  //  45
        R("RootPixelsToUnits", 0x0096d090),                     //  46
        R("setBlur", 0x0096d160),                               //  47
        R("getShaderVector2", 0x0096d200),                      //  48
        R("setOwnerControllerIndex", T6_LUI_LuaCall_Print),     //  49 00968300 ("return 0")
        R("setupUIElement", 0x004f84f0),                        //  50
        R("setupUIImage", 0x006445d0),                          //  51
        R("setupBitchinFX", 0x004b85a0),                        //  52 frontend_extra (LUI part 2)
        R("setupUIStreamedImage", 0x0050cdf0),                  //  53
        R("setupUIText", 0x005b79b0),                           //  54
        R("setupUITightText", 0x004ea5c0),                      //  55
        R("setupUITextUncached", 0x006d5660),                   //  56
        R("setupUIHorizontalList", 0x004eb6a0),                 //  57
        R("setupUIVerticalList", 0x00550c40),                   //  58
        R("setupHorizontalCompass", 0x0063c650),                //  59 HUD (not ported)
        R("setupPitchMeter", 0x0046fc30),                       //  60 HUD
        R("setupCrosshairDistance", 0x0064c2d0),                //  61 HUD
        R("setupADSContainer", 0x00627170),                     //  62 HUD
        R("setupSunFlare", 0x006c67a0),                         //  63 HUD
        R("setupGlobe", 0x004f2cd0),                            //  64 HUD
        R("setupTiles", 0x006e4770),                            //  65 frontend_extra
        R("setTileHorizontally", 0x005fbc30),                   //  66 frontend_extra
        R("setTileVertically", 0x00590f20),                     //  67 frontend_extra
        R("setupVoipImage", 0x0046e1a0),                        //  68 voip (not ported)
        R("setupIngameTalkers", 0x00466de0),                    //  69 talkers (not ported)
        R("setupEntityContainer", 0x00581b90),                  //  70 entity container (LuiElementEntityContainer.cs)
        R("setEntityContainerClamp", 0x005d60d0),               //  71 entity container (LuiElementEntityContainer.cs)
        R("setEntityContainerFadeWhenTargeted", 0x006c47c0),    //  72 entity container (LuiElementEntityContainer.cs)
        R("setEntityContainerStopUpdating", 0x005d5420),        //  73 entity container (LuiElementEntityContainer.cs)
        R("setEntityContainerScale", 0x005fbc30),               //  74 same body as setTileHorizontally
        R("setEntityContainerScaleClamp", 0x00590f20),          //  75 same body as setTileVertically
        R("setupEntityScanning", 0x0056db90),                   //  76 HUD
        R("setupVisorImage", 0x00529380),                       //  77 HUD
        R("setupRTSPOIBar", 0x00503fe0),                        //  78 frontend_extra
        R("setupHUDShaker", 0x005ea5b0),                        //  79 HUD
        R("setupRollLevel", 0x00491280),                        //  80 HUD
        R("setupPitchLevel", 0x006ced60),                       //  81 HUD
        R("setupAltitudeValue", 0x0041abd0),                    //  82 HUD
        R("setupDistanceIndicator", 0x00419830),                //  83 HUD
        R("setupAmmoTicks", 0x006b8b70),                        //  84 ammo ticks (not ported)
        R("setupMovingCrosshair", 0x0065ecb0),                  //  85 HUD
        R("setupCompassUnderlay", 0x0050b220),                  //  86 compass (not ported)
        R("setupCompassItems", 0x004c5ae0),                     //  87 compass
        R("setupCompassOverlay", 0x004108e0),                   //  88 compass
        R("setupDashes", 0x00440610),                           //  89 frontend_extra
        R("setupGameTimer", 0x005e6cc0),                        //  90 HUD
        R("setupGameTimerZombie", 0x005bfc10),                  //  91 not transcribed in the reference
        R("setupBombTimer", 0x004d2e40),                        //  92 HUD
        R("setupDemoControls", 0x00480630),                     //  93 not transcribed in the reference
        R("setupHighlightReelInformationDisplay", 0x00677620),  //  94 not transcribed in the reference
        R("setupCredit", T6_LUI_LuaCall_Print),                 //  95 00968300 ("return 0")
        R("setupEliteLegal", 0x00536a70),                       //  96 not transcribed in the reference
        R("setupLiveStreamLegal", 0x006cc120),                  //  97 not transcribed in the reference
        R("setupObjectiveProgress", 0x00578c00),                //  98 objective progress (LuiElementObjectiveProgress.cs)
        R("setupGameMessages", 0x0048fc50),                     //  99 game messages (LuiCodElementGameMessages.cs)
        R("setupEmblem", 0x004c8f20),                           // 100 not transcribed in the reference
        R("setupEmblemSelector", 0x0059f300),                   // 101 not transcribed in the reference
        R("setupEmblemCopyWidget", 0x006439f0),                 // 102 not transcribed in the reference
        R("setupLayerXPosition", 0x004a6d50),                   // 103 not transcribed in the reference
        R("setupLayerYPosition", 0x00664d70),                   // 104 not transcribed in the reference
        R("setupLayerXScale", 0x00456a30),                      // 105 not transcribed in the reference
        R("setupLayerYScale", 0x00626080),                      // 106 not transcribed in the reference
        R("setupLayerRotation", 0x0056b770),                    // 107 not transcribed in the reference
        R("setupEdgePointer", 0x00422910),                      // 108 HUD
        R("setupWristWatch", T6_LUI_LuaCall_Print),             // 109 00968300 ("return 0")
        R("setupColorSwatch", 0x006e9640),                      // 110 not transcribed in the reference
        R("setupRecentEmblemColors", 0x0045c8e0),               // 111 not transcribed in the reference
        R("setupPlayerHealthEKG", 0x006c2920),                  // 112 EKG (not ported)
        R("setupEmblemIcons", 0x004e8470),                      // 113 not transcribed in the reference
        R("setupVoiceMeter", 0x005002b0),                       // 114 not transcribed in the reference
        R("setupPlayerEmblemServer", 0x006d05a0),               // 115 frontend_extra
        R("setupPlayerEmblemByXUID", 0x006c9c50),               // 116 not transcribed in the reference
        R("setupLeagueEmblem", 0x004c97f0),                     // 117 not transcribed in the reference
        R("setupWiiUReticlePreview", T6_LUI_LuaCall_Print),     // 118 00968300 ("return 0")
        R("setupImageViewer", 0x006aa510),                      // 119 not transcribed in the reference
        R("setupHudElems", T6_LUI_LuaCall_Print),               // 120 00968300 ("return 0")
        R("setupLoadingStatusText", 0x00413260),                // 121 frontend_extra
        R("setupLoadingBar", 0x006b3ff0),                       // 122 frontend_extra
        R("setupEmblemBackgrounds", 0x006c6c50),                // 123 not transcribed in the reference
        R("setupMiniIdentity", 0x0050dab0),                     // 124 not transcribed in the reference
        R("setupDrawEmblemById", 0x0044c2b0),                   // 125 not transcribed in the reference
        R("setupDrawBackgroundById", 0x006ace60),               // 126 not transcribed in the reference
        R("setupCinematicSubtitles", T6_LUI_LuaCall_Print),     // 127 00968300 ("return 0")
        R("setupSafeAreaBoundary", 0x00480520),                 // 128 frontend_extra
        R("setupEmblemHiddenLayer", 0x004ad730),                // 129 not transcribed in the reference
        R("setupStaffPieces", 0x0060de50),                      // 130 HUD (zombies)
    ];

    /// <summary>t6mp 00c8dfc0: the UIElement userdata metatable's C functions (ConstructLUIElement 0096a1b0).</summary>
    static readonly hks_luaL_Reg[] s_elementMetaMethods =
    [
        R("__gc", T6_LUI_LuaCall_LUIElement_GC),
    ];

    static int nativesRegistered_;

    /// <summary>
    /// Registers the bodies of LUI core's C functions (lui_globals.cpp, lui_element_methods.cpp) under their t6mp
    /// addresses (HksNatives). Idempotent; LUI_Init calls it. LUI_EmergencyGCFailure is registered as the state's
    /// out-of-memory handler (Hks.RegisterOutOfMemory).
    /// </summary>
    public static void LUI_RegisterNatives()
    {
        if (Interlocked.Exchange(ref nativesRegistered_, 1) != 0)
            return;
        (uint Address, HksCFunction Body, string Name)[] bodies =
        [
            // lui_globals.cpp / lui_init.cpp
            (T6_LUI_LuaCall_ConstructLUIElement, LUI_LuaCall_ConstructLUIElement, "LUI_LuaCall_ConstructLUIElement"),
            (T6_LUI_LuaCall_Rotate, LUI_LuaCall_Rotate, "LUI_LuaCall_Rotate"),
            (T6_LUI_LuaCall_Zoom, LUI_LuaCall_Zoom, "LUI_LuaCall_Zoom"),
            (T6_LUI_LuaCall_UndoLastTransformation, LUI_LuaCall_UndoLastTransformation, "LUI_LuaCall_UndoLastTransformation"),
            (T6_LUI_LuaCall_RegisterMaterial, LUI_LuaCall_RegisterMaterial, "LUI_LuaCall_RegisterMaterial"),
            (T6_LUI_LuaCall_RegisterFont, LUI_LuaCall_RegisterFont, "LUI_LuaCall_RegisterFont"),
            (T6_LUI_LuaCall_RegisterOpenedMenu, LUI_LuaCall_RegisterOpenedMenu, "LUI_LuaCall_RegisterOpenedMenu"),
            (T6_LUI_LuaCall_UnregisterOpenedMenu, LUI_LuaCall_UnregisterOpenedMenu, "LUI_LuaCall_UnregisterOpenedMenu"),
            (T6_LUI_LuaCall_ProjectRootCoordinate, LUI_LuaCall_ProjectRootCoordinate, "LUI_LuaCall_ProjectRootCoordinate"),
            (T6_LUI_LuaCall_GetTextDimensions, LUI_LuaCall_GetTextDimensions, "LUI_LuaCall_GetTextDimensions"),
            (T6_LUI_LuaCall_DrawRectangle, LUI_LuaCall_DrawRectangle, "LUI_LuaCall_DrawRectangle"),
            (T6_LUI_LuaCall_DrawText, LUI_LuaCall_DrawText, "LUI_LuaCall_DrawText"),
            (T6_LUI_LuaCall_UseStencil, LUI_LuaCall_UseStencil, "LUI_LuaCall_UseStencil"),
            (T6_LUI_LuaCall_LUIElement_GC, LUI_LuaCall_LUIElement_GC, "LUI_LuaCall_LUIElement_GC"),
            (T6_LUI_LuaCall_AnimationState_GC, LUI_LuaCall_AnimationState_GC, "LUI_LuaCall_AnimationState_GC"),
            (T6_LUI_Panic, LUI_Panic, "LUI_Panic"),
            // lui_element_methods.cpp (00c8dba0 entries of S7-ELEMENT-CORE)
            (0x0096b960, LUI_LuaCall_LUIElement_RegisterAnimationState, "LUI_LuaCall_LUIElement_RegisterAnimationState"),
            (0x0096bab0, LUI_LuaCall_LUIElement_AddElement, "LUI_LuaCall_LUIElement_AddElement"),
            (0x0096bb80, LUI_LuaCall_LUIElement_AddElementBefore, "LUI_LuaCall_LUIElement_AddElementBefore"),
            (0x0096bc00, LUI_LuaCall_LUIElement_AddElementAfter, "LUI_LuaCall_LUIElement_AddElementAfter"),
            (0x0096bc80, LUI_LuaCall_LUIElement_RemoveElement, "LUI_LuaCall_LUIElement_RemoveElement"),
            (0x0096bcb0, LUI_LuaCall_LUIElement_RemoveAllChildren, "LUI_LuaCall_LUIElement_RemoveAllChildren"),
            (0x0096bcd0, LUI_LuaCall_LUIElement_IsInFocus, "LUI_LuaCall_LUIElement_IsInFocus"),
            (0x0096bd20, LUI_LuaCall_LUIElement_SetFocus, "LUI_LuaCall_LUIElement_SetFocus"),
            (0x0096bd70, LUI_LuaCall_LUIElement_GetParent, "LUI_LuaCall_LUIElement_GetParent"),
            (0x0096bda0, LUI_LuaCall_LUIElement_GetFirstChild, "LUI_LuaCall_LUIElement_GetFirstChild"),
            (0x0096bdd0, LUI_LuaCall_LUIElement_GetLastChild, "LUI_LuaCall_LUIElement_GetLastChild"),
            (0x0096be00, LUI_LuaCall_LUIElement_GetNextSibling, "LUI_LuaCall_LUIElement_GetNextSibling"),
            (0x0096be30, LUI_LuaCall_LUIElement_GetPreviousSibling, "LUI_LuaCall_LUIElement_GetPreviousSibling"),
            (0x0096be60, LUI_LuaCall_LUIElement_GetNumChildren, "LUI_LuaCall_LUIElement_GetNumChildren"),
            (0x0096beb0, LUI_LuaCall_LUIElement_GetPriority, "LUI_LuaCall_LUIElement_GetPriority"),
            (0x0096bef0, LUI_LuaCall_LUIElement_SetPriority, "LUI_LuaCall_LUIElement_SetPriority"),
            (0x0096bf50, LUI_LuaCall_LUIElement_SetLayoutCached, "LUI_LuaCall_LUIElement_SetLayoutCached"),
            (0x0096c010, LUI_LuaCall_LUIElement_SetText, "LUI_LuaCall_LUIElement_SetText"),
            (0x0096bfa0, LUI_LuaCall_LUIElement_SetImage, "LUI_LuaCall_LUIElement_SetImage"),
            (0x0096c080, LUI_LuaCall_LUIElement_SetRGB, "LUI_LuaCall_LUIElement_SetRGB"),
            (0x0096c130, LUI_LuaCall_LUIElement_SetAlpha, "LUI_LuaCall_LUIElement_SetAlpha"),
            (0x0096c1b0, LUI_LuaCall_LUIElement_SetFont, "LUI_LuaCall_LUIElement_SetFont"),
            (0x0096c230, LUI_LuaCall_LUIElement_SetSpacing, "LUI_LuaCall_LUIElement_SetSpacing"),
            (0x0096c290, LUI_LuaCall_LUIElement_SetAlignment, "LUI_LuaCall_LUIElement_SetAlignment"),
            (0x0096c310, LUI_LuaCall_LUIElement_SetZoom, "LUI_LuaCall_LUIElement_SetZoom"),
            (0x0096c390, LUI_LuaCall_LUIElement_SetXRot, "LUI_LuaCall_LUIElement_SetXRot"),
            (0x0096c410, LUI_LuaCall_LUIElement_SetYRot, "LUI_LuaCall_LUIElement_SetYRot"),
            (0x0096c490, LUI_LuaCall_LUIElement_SetZRot, "LUI_LuaCall_LUIElement_SetZRot"),
            (0x0096c510, LUI_LuaCall_LUIElement_SetScale, "LUI_LuaCall_LUIElement_SetScale"),
            (0x0096c620, LUI_LuaCall_LUIElement_SetShaderVector, "LUI_LuaCall_LUIElement_SetShaderVector"),
            (0x0096c5a0, LUI_LuaCall_LUIElement_SetUI3dWindow, "LUI_LuaCall_LUIElement_SetUI3dWindow"),
            (0x0096cb50, LUI_LuaCall_LUIElement_GetLocalRect, "LUI_LuaCall_LUIElement_GetLocalRect"),
            (0x0096cbc0, LUI_LuaCall_LUIElement_GetRect, "LUI_LuaCall_LUIElement_GetRect"),
            (0x0096cc80, LUI_LuaCall_LUIElement_SetLeftRight, "LUI_LuaCall_LUIElement_SetLeftRight"),
            (0x0096cd80, LUI_LuaCall_LUIElement_SetTopBottom, "LUI_LuaCall_LUIElement_SetTopBottom"),
            (0x0096ce90, LUI_LuaCall_LUIElement_GetAnimationFraction, "LUI_LuaCall_LUIElement_GetAnimationFraction"),
            (0x0096cee0, LUI_LuaCall_LUIElement_GetUseStencil, "LUI_LuaCall_LUIElement_GetUseStencil"),
            (0x0096cf20, LUI_LuaCall_LUIElement_SetUseStencil, "LUI_LuaCall_LUIElement_SetUseStencil"),
            (0x0096cf70, LUI_LuaCall_LUIElement_SetUseGameTime, "LUI_LuaCall_LUIElement_SetUseGameTime"),
            (0x0096dcd0, LUI_LuaCall_LUIElement_AnimateToState, "LUI_LuaCall_LUIElement_AnimateToState"),
            (0x0096df20, LUI_LuaCall_LUIElement_BeginAnimation, "LUI_LuaCall_LUIElement_BeginAnimation"),
            (0x0096e0d0, LUI_LuaCall_LUIElement_CompleteAnimation, "LUI_LuaCall_LUIElement_CompleteAnimation"),
            (0x0096d010, LUI_LuaCall_LUIElement_GetHeight, "LUI_LuaCall_LUIElement_GetHeight"),
            (0x0096d050, LUI_LuaCall_LUIElement_ApplyTransform, "LUI_LuaCall_LUIElement_ApplyTransform"),
            (0x0096d070, LUI_LuaCall_LUIElement_UndoTransform, "LUI_LuaCall_LUIElement_UndoTransform"),
            (0x0096d090, LUI_LuaCall_RootPixelsToUnits, "LUI_LuaCall_RootPixelsToUnits"),
            (0x0096d160, LUI_LuaCall_SetBlur, "LUI_LuaCall_SetBlur"),
            (0x0096d200, LUI_LuaCall_LUIElement_GetShaderVector2, "LUI_LuaCall_LUIElement_GetShaderVector2"),
            (0x004f84f0, LUI_LuaCall_LUIElement_SetupUIElement, "LUI_LuaCall_LUIElement_SetupUIElement"),
            (0x006445d0, LUI_LuaCall_LUIElement_SetupUIImage, "LUI_LuaCall_LUIElement_SetupUIImage"),
            (0x0050cdf0, LUI_LuaCall_LUIElement_SetupUIStreamedImage, "LUI_LuaCall_LUIElement_SetupUIStreamedImage"),
            (0x005b79b0, LUI_LuaCall_LUIElement_SetupUIText, "LUI_LuaCall_LUIElement_SetupUIText"),
            (0x004ea5c0, LUI_LuaCall_LUIElement_SetupUITightText, "LUI_LuaCall_LUIElement_SetupUITightText"),
            (0x006d5660, LUI_LuaCall_LUIElement_SetupUITextUncached_desc, "LUI_LuaCall_LUIElement_SetupUITextUncached_desc"),
            (0x004eb6a0, LUI_LuaCall_LUIElement_SetupUIHorizontalList, "LUI_LuaCall_LUIElement_SetupUIHorizontalList"),
            (0x00550c40, LUI_LuaCall_LUIElement_SetupUIVerticalList, "LUI_LuaCall_LUIElement_SetupUIVerticalList"),
        ];
        foreach (var (address, body, name) in bodies)
            HksNatives.Register(address, body, name);
        RegisterOutOfMemory(T6_LUI_EmergencyGCFailure, LUI_EmergencyGCFailure);
    }
}
