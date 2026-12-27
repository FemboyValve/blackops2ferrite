using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The gamer profile (gamerprofile.obj / gamerprofile_pc.obj as t6mp compiles them): per controller an exe-settings
// buffer laid out by ddl_mp/profile_mp.ddl and a common-settings buffer laid out by ddl/profile_common.ddl (1000 bytes
// each), the 108 PROFILE_* setting names (s_codeCachedProfileKeys, t6mp 00d51eb8: settings below 0x34 live in the
// common buffer, the rest in the exe buffer), the reset defaults, the setting callbacks that push values into dvars and
// key configs, the save path and the front end's accessors (Engine.SetProfileVar / GetProfileVarInt /
// CommitProfileChanges, UIExpression.Profile*). Transcribed from the decrypted t6mp image (an address banner above
// every function); the engine's recovered gamerprofile.obj (Game/Client/Modules, a different build: its addresses are
// not t6mp's and it prints warnings t6mp does not) was read for the names only.
//
// Globals (t6mp .bss, s_gpGlob 024dbfc8; PC has one controller, 0x7d3 bytes per controller):
//   exeSettings 024dbfc8 (1000), commonSettings 024dc3b0 (1000), isInitialized 024dc798, isLoggedIn 024dc799,
//   errorOnRead 024dc79a, commonProfileDef 024dc79c, commonProfileRootState 024dc7a0, exeProfileDef 024dc7b4,
//   exeProfileRootState 024dc7b8, exeProfileCACState 024dc7cc, isMatureContentEnabled 024dc7e0, showBlood 024dc7e1,
//   quickLaunchMode 024dc7e4, exeSettingsSize 024dc7e8, commonSettingsSize 024dc7ec, the start-in-3D flag 024dc7f0;
//   s_profileStringHash 024dbe18; s_commonWriteBuffer 024dc830 / s_exeWriteBuffer 024dcc18 (1000 each).
//
// Retail indexes s_gpGlob.profiles[controller] without a bounds check; every controller other than 0 (including
// INVALID_CONTROLLER_PORT -1) reads outside the PC's one profile: a loud trap here.
//
// Hidden bodies: 0058f640 (GamerProfile_WriteSettings(controller, profile) in GamerProfile_SaveChanges) and 006d6470
// (the same (controller, exeSettings) call in the local sign-in 004cd1e0: the profile read) are anti-tamper guard stubs
// in the decrypted image: each zeroes a local and calls a one-off integrity routine (0043e740 / 00511c70: code-range
// hashing, "P4O"). The write is the reference's gamerprofile_pc.obj body, corroborated by t6mp (its key strings and
// writers 0086b560 / 0086b5d0 exist with no visible caller) and by the retail players/*.cgp files (see
// GamerProfile_WriteSettings). The read has no reference body: a loud trap (OPEN ITEM).
//
// GamerProfile_SetupInitialClasses (0086af10), run at the tail of every exe reset, execs mp/reset_classes_offline.cfg,
// whose equipdefaultclasstoprofile lines need the unlockables tables: BG_UnlockableItemsInit (00481f60 / 00482550,
// BgUnlockables.cs) registers that command and must have run first (retail: Live_Init -> LiveStorage_Init ->
// LiveStats_Init in Com_Init, before this system's 006d8e50).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>The gamer profile state (s_gpGlob, t6mp 024dbfc8..024dcfff).</summary>
    public readonly LuiCodGamerProfile GamerProfile = new();

    /// <summary>The renderer's gamma (t6mp 0360ceb0) and its changed flag (0360ceae) that R_SetGamma (007347c0) keeps;
    /// .bss zero until the renderer (not part of this plugin) or the profile's r_gamma callback sets them.</summary>
    public float rendererGamma;
    public bool rendererGammaModified;
}

internal sealed class LuiCodGamerProfile
{
    // ---- s_gpGlob.profiles[0] (0x7d3 bytes) ------------------------------------------------------------------------

    public readonly byte[] exeSettings = new byte[1000];      // 024dbfc8
    public readonly byte[] commonSettings = new byte[1000];   // 024dc3b0
    public bool isInitialized;                                // 024dc798
    public bool isLoggedIn;                                   // 024dc799
    public bool errorOnRead;                                  // 024dc79a

    // ---- s_gpGlob --------------------------------------------------------------------------------------------------

    public uint commonProfileDef;                             // 024dc79c
    public LuiCodDdlState commonProfileRootState;             // 024dc7a0
    public uint exeProfileDef;                                // 024dc7b4
    public LuiCodDdlState exeProfileRootState;                // 024dc7b8
    public LuiCodDdlState exeProfileCACState;                 // 024dc7cc
    public bool isMatureContentEnabled;                       // 024dc7e0
    public bool showBlood;                                    // 024dc7e1
    public int quickLaunchMode;                               // 024dc7e4
    public int exeSettingsSize;                               // 024dc7e8
    public int commonSettingsSize;                            // 024dc7ec
    public bool startIn3D_desc;                               // 024dc7f0 (the start_in_3d callback's flag)

    public readonly int[] s_profileStringHash = new int[0x6c];    // 024dbe18
    public readonly byte[] s_commonWriteBuffer = new byte[1000];  // 024dc830
    public readonly byte[] s_exeWriteBuffer = new byte[1000];     // 024dcc18

    /// <summary>SEH_SafeTranslateString's result buffer (t6mp 0293c048, 0x400 bytes).</summary>
    readonly byte[] s_sehTranslateBuffer = new byte[0x400];

    /// <summary>t6mp .data 00d6560c: 1, never written; the default of the dvar cg_allow_mature (00612675) and the
    /// cg_mature reset's condition.</summary>
    const bool s_allowMatureDefault_desc = true;

    // ---- the setting names ----------------------------------------------------------------------------------------

    public const int PROFILE_SETTING_INVALID = -1;
    public const int PROFILE_EXE_SETTINGS_START = 0x34;

    /// <summary>s_codeCachedProfileKeys (t6mp 00d51eb8, 0x6c entries; profile_setting order).</summary>
    public static readonly byte[][] s_codeCachedProfileKeys =
    [
        "quick_launch_mode"u8.ToArray(), "gpad_rumble"u8.ToArray(), "session_rejoin"u8.ToArray(), "input_invertpitch"u8.ToArray(),
        "input_viewSensitivity"u8.ToArray(), "input_autoAim"u8.ToArray(), "team_indicator"u8.ToArray(), "ui_menuCamoUnlocks"u8.ToArray(),
        "ui_menuAttachUnlocks"u8.ToArray(), "cg_mature"u8.ToArray(), "cg_blood"u8.ToArray(), "gpad_buttonsConfig"u8.ToArray(),
        "gpad_sticksConfig"u8.ToArray(), "gpad_button_lstick_deflect_max"u8.ToArray(), "gpad_button_rstick_deflect_max"u8.ToArray(), "r_gamma"u8.ToArray(),
        "snd_menu_voice"u8.ToArray(), "snd_menu_music"u8.ToArray(), "snd_menu_sfx"u8.ToArray(), "snd_menu_master"u8.ToArray(),
        "snd_menu_cinematic"u8.ToArray(), "snd_menu_hearing_impaired"u8.ToArray(), "snd_menu_presets"u8.ToArray(), "snd_menu_speaker_setup"u8.ToArray(),
        "speaker_left_front"u8.ToArray(), "speaker_left"u8.ToArray(), "speaker_center"u8.ToArray(), "speaker_right_front"u8.ToArray(),
        "speaker_right"u8.ToArray(), "speaker_left_surround"u8.ToArray(), "speaker_left_surround_back"u8.ToArray(), "speaker_right_surround"u8.ToArray(),
        "speaker_right_surround_back"u8.ToArray(), "speaker_lfe"u8.ToArray(), "party_privacyStatus"u8.ToArray(), "geographicalMatchmaking"u8.ToArray(),
        "safeAreaTweakable_horizontal"u8.ToArray(), "safeAreaTweakable_vertical"u8.ToArray(), "demo_controllerConfig"u8.ToArray(), "cg_drawCrosshair3D"u8.ToArray(),
        "start_in_3d"u8.ToArray(), "mouseSensitivity"u8.ToArray(), "r_texFilterAnisoMin"u8.ToArray(), "flipped_control_config"u8.ToArray(),
        "commonInitialized"u8.ToArray(), "snd_shoutcast_voip"u8.ToArray(), "snd_shoutcast_game"u8.ToArray(), "colorblind_assist"u8.ToArray(),
        "inviteXuidDecimal"u8.ToArray(), "snd_voicechat_volume"u8.ToArray(), "snd_voicechat_record_level"u8.ToArray(), "ver43defaults"u8.ToArray(),
        "com_first_time"u8.ToArray(), "cg_playerState"u8.ToArray(), "email_address"u8.ToArray(), "cg_subtitles"u8.ToArray(),
        "sv_lastSaveGame"u8.ToArray(), "g_gameskill"u8.ToArray(), "missionHighestDifficulty"u8.ToArray(), "missions_unlocked"u8.ToArray(),
        "takeCoverWarnings"u8.ToArray(), "bg_collectibles"u8.ToArray(), "skillSet"u8.ToArray(), "missionGlobals"u8.ToArray(),
        "input_targetAssist"u8.ToArray(), "cg_spectateThirdPerson"u8.ToArray(), "motd"u8.ToArray(), "playlist_leaguematch"u8.ToArray(),
        "playlist_wagermatch"u8.ToArray(), "playlist_playermatch"u8.ToArray(), "playlist_solomatch"u8.ToArray(), "cacLoadouts"u8.ToArray(),
        "lastLoadoutSystemlink"u8.ToArray(), "lastLoadoutOnline"u8.ToArray(), "lastLoadoutLeague"u8.ToArray(), "exeInitialized"u8.ToArray(),
        "loadoutInitialized"u8.ToArray(), "party_maxplayers"u8.ToArray(), "map"u8.ToArray(), "gametype"u8.ToArray(),
        "map_zm"u8.ToArray(), "gametype_zm"u8.ToArray(), "unlock_crumbs_zm"u8.ToArray(), "emblem"u8.ToArray(),
        "com_first_time_mission_select"u8.ToArray(), "shoutcaster_scorepanel"u8.ToArray(), "shoutcaster_nameplate"u8.ToArray(), "shoutcaster_perks"u8.ToArray(),
        "shoutcaster_inventory"u8.ToArray(), "shoutcaster_scorestreaks"u8.ToArray(), "shoutcaster_scorestreaksnotification"u8.ToArray(), "shoutcaster_minimap"u8.ToArray(),
        "shoutcaster_killfeed"u8.ToArray(), "shoutcaster_calloutcards"u8.ToArray(), "shoutcaster_teamscore"u8.ToArray(), "shoutcaster_playernotifications"u8.ToArray(),
        "shoutcaster_voipdock"u8.ToArray(), "shoutcaster_map_icon_colors"u8.ToArray(), "com_first_time_privategame_host_zm"u8.ToArray(), "eliteEmblemUploadRequested"u8.ToArray(),
        "eliteWelcomePopupShown"u8.ToArray(), "demo_shoutcaster_nameplate"u8.ToArray(), "elitePostMatchRecordLastUploadTime"u8.ToArray(), "eliteRegistrationPopupLastShownTime"u8.ToArray(),
        "eliteRegistrationPopupTimesShown"u8.ToArray(), "eliteRegistratonSigninCounter"u8.ToArray(), "shoutcaster_map_in_player_column"u8.ToArray(), "PreferredPing"u8.ToArray(),
    ];

    /// <summary>The int-callback settings (t6mp 00d52068): gpad_buttonsConfig, flipped_control_config,
    /// gpad_sticksConfig, cg_mature, cg_blood, start_in_3d.</summary>
    static readonly int[] s_intCallbackSettings = [0x0b, 0x2b, 0x0c, 0x09, 0x0a, 0x28];

    /// <summary>The float-callback settings (t6mp 00d52080): r_gamma, safeAreaTweakable_horizontal / _vertical,
    /// snd_shoutcast_voip / _game, snd_voicechat_volume / _record_level.</summary>
    static readonly int[] s_floatCallbackSettings = [0x0f, 0x24, 0x25, 0x2d, 0x2e, 0x31, 0x32];

    /// <summary>The gamepad button configs by gpad_buttonsConfig (t6mp 00d520ac, 9 entries).</summary>
    static readonly byte[][] s_buttonConfigs =
    [
        "buttons_default"u8.ToArray(), "buttons_experimental"u8.ToArray(), "buttons_lefty"u8.ToArray(), "buttons_nomad"u8.ToArray(),
        "buttons_charlie"u8.ToArray(), "buttons_default_alt"u8.ToArray(), "buttons_experimental_alt"u8.ToArray(), "buttons_lefty_alt"u8.ToArray(),
        "buttons_nomad_alt"u8.ToArray(),
    ];

    /// <summary>The thumbstick configs by gpad_sticksConfig (t6mp 00d5209c, 4 entries).</summary>
    static readonly byte[][] s_stickConfigs =
    [
        "thumbstick_default"u8.ToArray(), "thumbstick_southpaw"u8.ToArray(), "thumbstick_legacy"u8.ToArray(), "thumbstick_legacysouthpaw"u8.ToArray(),
    ];

    static LuiCodEngine E => LuiCodEngine.Current;

    // =============================================================================================================
    // Init
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005216b0: GamerProfile_InitOnce (Com_Init 0088d654, after Cbuf_Init 00637b50 and Cmd_Init 0049a870):
    // isMatureContentEnabled = showBlood = 1 (one word store), quickLaunchMode = 0, then Cmd_AddCommand of "setprofile"
    // (00409020), "updategamerprofile" (0086b3b0) and "setprofilelocclass" (006e9e60). The port's command list is
    // built whole (LuiCodCmd: every retail name, the bodies in LuiCodCmdClient.Bodies), so the registration is not
    // repeated here.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_InitOnce()
    {
        isMatureContentEnabled = true;
        showBlood = true;
        quickLaunchMode = 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006f1000: GamerProfile_InitAllProfiles: memset(profiles[0], 0, 0x7d3); s_profileStringHash[i] = the name
    // hashed as 0x1505, hash * 33 + tolower(c) (00a73d5d, signed char; 0 for a NULL name); exeProfileDef =
    // DDL_LoadAsset("ddl_mp/profile_mp.ddl"), commonProfileDef = DDL_LoadAsset("ddl/profile_common.ddl"); the sizes
    // (DDL_GetBufferSize); with an exe definition: the root state and DDL_ResetBuffer(exeSettings, 1000); the CAC state
    // = DDL_MoveToName(exe root, "CacLoadouts"); with a common definition: its root state and
    // DDL_ResetBuffer(commonSettings, 1000); tail call 00909e90 (an empty function).
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_InitAllProfiles()
    {
        Array.Clear(exeSettings);
        Array.Clear(commonSettings);
        isInitialized = false;
        isLoggedIn = false;
        errorOnRead = false;
        for (int i = 0; i < 0x6c; ++i)
        {
            int hash = 0x1505;
            foreach (byte c in s_codeCachedProfileKeys[i])
                hash = unchecked(CrtToLower((sbyte)c) + hash * 33);
            s_profileStringHash[i] = hash;
        }
        exeProfileDef = DDL_LoadAsset("ddl_mp/profile_mp.ddl");
        commonProfileDef = DDL_LoadAsset("ddl/profile_common.ddl");
        exeSettingsSize = DDL_GetBufferSize(exeProfileDef);
        commonSettingsSize = DDL_GetBufferSize(commonProfileDef);
        if (exeProfileDef != 0)
        {
            DDL_GetRootState(ref exeProfileRootState, exeProfileDef);
            DDL_ResetBuffer(exeSettings, 1000, exeProfileDef);
        }
        DDL_MoveToName(exeProfileRootState, "CacLoadouts"u8, ref exeProfileCACState);
        if (commonProfileDef != 0)
        {
            DDL_GetRootState(ref commonProfileRootState, commonProfileDef);
            DDL_ResetBuffer(commonSettings, 1000, commonProfileDef);
        }
    }

    // t6mp 00a73d5d: tolower ("C" locale: 'A'..'Z'; the argument is the sign-extended char, returned unchanged
    // otherwise).
    static int CrtToLower(int c) => c >= 'A' && c <= 'Z' ? c + 0x20 : c;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00420e10: Com_ResetControllerFlags(controller): the controller's isInitialized = 1, isLoggedIn = 0,
    // errorOnRead = 0; GamerProfile_ResetExeVarsToDefault (0047ee10) and GamerProfile_ResetCommonVarsToDefault
    // (00495d20); Com_ControllerIndex_GetLocalClientNum (0042efe0) handed with the controller to 00909e90 (an empty
    // function); GamerProfile_RunCallbacks (0086b3c0, controller in EDI).
    // ---------------------------------------------------------------------------------------------------------------
    public void Com_ResetControllerFlags(int controllerIndex)
    {
        CheckController(controllerIndex, 0x00420e20);
        isInitialized = true;
        isLoggedIn = false;
        errorOnRead = false;
        GamerProfile_ResetExeVarsToDefault(controllerIndex);
        GamerProfile_ResetCommonVarsToDefault(controllerIndex);
        _ = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        GamerProfile_RunCallbacks(controllerIndex);
    }

    /// <summary>t6mp 004239f0: Com_GetControllerFlag(controller): the controller's isInitialized.</summary>
    public bool Com_GetControllerFlag(int controllerIndex)
    {
        CheckController(controllerIndex, 0x004239f4);
        return isInitialized;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Retail PC profile load (cl_ui_client.cpp CL_UI_LoadGamerProfileFromDisk): reads players/user_mp.cgp (or
    // user_zm.cgp) and players/user_common.cgp from PlayersFiles, 3DES-decrypts each 1000-byte file, validates
    // against its DDL definition, copies into exeSettings / commonSettings, clears the dirty bit, and runs
    // GamerProfile_RunCallbacks when either file loaded.
    // ---------------------------------------------------------------------------------------------------------------
    public bool GamerProfile_LoadFromPlayersFiles(int controllerIndex)
    {
        CheckController(controllerIndex, 0x004cd1e5);
        bool loadedExe = LoadProfileFile(E.ModeProfile.ExeProfileFile, exeSettings, exeProfileDef, "ddl_mp/profile_mp.ddl"u8);
        bool loadedCommon = LoadProfileFile("user_common.cgp", commonSettings, commonProfileDef, "ddl/profile_common.ddl"u8);
        if (loadedExe || loadedCommon)
            GamerProfile_RunCallbacks(controllerIndex);
        return loadedExe || loadedCommon;
    }

    static bool LoadProfileFile(string filename, byte[] destBuffer, uint ddl, ReadOnlySpan<byte> ddlName)
    {
        if (ddl == 0)
            return false;
        byte[]? encrypted = E.PlayersFiles.Read(filename);
        if (encrypted is not { Length: 1000 })
            return false;
        byte[] decrypted = new byte[1000];
        bdCryptoUtils_decrypt(s_profileKey, s_profileIV, encrypted, decrypted, 1000);
        if (!DDL_ValidateBuffer(decrypted, 1000, ddl, ddlName, ""u8))
            return false;
        Buffer.BlockCopy(decrypted, 0, destBuffer, 0, 1000);
        destBuffer[8] &= 0xfe;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004cd1e0 (descriptive; the profile half of the local sign-in: 005e07c0 -> 00924610 calls it while the Live
    // user record's signInState is still 0): the controller's isInitialized = 1, isLoggedIn = 1, errorOnRead = 0;
    // 006d6470(controller, exeSettings) -- an anti-tamper guard stub in the decrypted image with the profile write's
    // shape (see the file header): not recoverable, a loud trap; then GetLocalClientNum + 00909e90 (empty),
    // GamerProfile_RunCallbacks (0086b3c0) and GamerProfile_SetupInitialClasses (0086af10, tail call).
    // ---------------------------------------------------------------------------------------------------------------
    public void Live_ProfileSignedInLocally_desc(int controllerIndex)
    {
        CheckController(controllerIndex, 0x004cd1e5);
        isInitialized = true;
        isLoggedIn = true;
        errorOnRead = false;
        throw new HksTrapException(0x006d6470,
            "004cd1e0: 006d6470(controller, exeSettings) is an anti-tamper guard stub (00511c70) in the decrypted image: the profile read it stands for is not recoverable");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0043b6d0: G_ExitAfterConnectPaths: Dvar_GetInt(g_connectpaths) (02366aa4; 00441060) >= 2.
    // ---------------------------------------------------------------------------------------------------------------
    internal static bool G_ExitAfterConnectPaths() => Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("g_connectpaths"u8)) >= 2;

    // =============================================================================================================
    // Lookup
    // =============================================================================================================

    static void CheckController(int controllerIndex, uint address)
    {
        if (controllerIndex != 0)
            throw new HksTrapException(address,
                $"s_gpGlob.profiles[{controllerIndex}]: PC has the one profile (retail indexes 0x7d3 * controller past it)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004855a0: GamerProfile_GetSettingByName(name): NULL or "" -> -1; else h = Com_HashString(name, 0) (005baac0)
    // and the first setting whose s_profileStringHash equals h and whose name I_stricmp-equals (005b9a00) the name;
    // -1 when none.
    // ---------------------------------------------------------------------------------------------------------------
    public int GamerProfile_GetSettingByName(LuiCStr settingName)
    {
        if (settingName.IsNull || settingName[0] == 0)
            return PROFILE_SETTING_INVALID;
        var name = settingName.Bytes;
        int hash = Ui.T6UiAssets.ComHashString(name);
        for (int i = 0; i < 0x6c; ++i)
        {
            if (s_profileStringHash[i] == hash && LuiCodSeam.I_stricmp(s_codeCachedProfileKeys[i], name) == 0)
                return i;
        }
        return PROFILE_SETTING_INVALID;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086ab70: GamerProfile_LookupKey (setting in ECX, controller in EAX): a setting <= -1 -> 0. Below 0x34 the
    // common root state and the controller's commonSettings, else the exe root state and its exeSettings;
    // DDL_MoveToName(root, s_codeCachedProfileKeys[setting], state); found: the buffer out, 1; else 0. (t6mp prints
    // nothing, unlike the engine's build.)
    // ---------------------------------------------------------------------------------------------------------------
    public bool GamerProfile_LookupKey(int setting, int controllerIndex, ref LuiCodDdlState state, out byte[] buffer)
    {
        buffer = null!;
        if (setting <= -1)
            return false;
        CheckController(controllerIndex, 0x0086ab7c);
        byte[] b;
        LuiCodDdlState root;
        if (setting < PROFILE_EXE_SETTINGS_START)
        {
            b = commonSettings;
            root = commonProfileRootState;
        }
        else
        {
            b = exeSettings;
            root = exeProfileRootState;
        }
        if (!DDL_MoveToName(root, s_codeCachedProfileKeys[setting], ref state))
            return false;
        buffer = b;
        return true;
    }

    // =============================================================================================================
    // Get
    // =============================================================================================================

    // t6mp 00521080: GamerProfile_GetInt(setting, controller): LookupKey inlined; found: DDL_GetUInt, else 0.
    public int GamerProfile_GetInt(int setting, int controllerIndex)
    {
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            return 0;
        return (int)DDL_GetUInt(ref st, buffer);
    }

    // t6mp 006f5320: GamerProfile_GetFloat(setting, controller): 00521080's bits as a float (fld of the stored eax).
    public float GamerProfile_GetFloat(int setting, int controllerIndex) =>
        BitConverter.Int32BitsToSingle(GamerProfile_GetInt(setting, controllerIndex));

    // t6mp 0052f600: GamerProfile_GetString(setting, controller): LookupKey inlined; found: DDL_GetString, else ""
    // (00c18f98).
    public LuiCStr GamerProfile_GetString(int setting, int controllerIndex)
    {
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            return s_empty;
        return DDL_GetString(ref st, buffer);
    }

    static readonly LuiCStr s_empty = LuiCStr.Copy(""u8);

    // t6mp 0054cb60: GamerProfile_GetInt(name, controller): GetSettingByName, then 00521080's body.
    public int GamerProfile_GetIntByName(LuiCStr settingName, int controllerIndex) =>
        GamerProfile_GetInt(GamerProfile_GetSettingByName(settingName), controllerIndex);

    // t6mp 00517960: GamerProfile_GetFloat(name, controller): 0054cb60's value as a float.
    public float GamerProfile_GetFloatByName(LuiCStr settingName, int controllerIndex) =>
        BitConverter.Int32BitsToSingle(GamerProfile_GetIntByName(settingName, controllerIndex));

    // t6mp 00628c00: GamerProfile_GetString(name, controller): GetSettingByName, then 0052f600's body.
    public LuiCStr GamerProfile_GetStringByName(LuiCStr settingName, int controllerIndex) =>
        GamerProfile_GetString(GamerProfile_GetSettingByName(settingName), controllerIndex);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0058bf40: GamerProfile_GetArrayString(name, controller, index): GetSettingByName and LookupKey inlined;
    // DDL_MoveToIndex(state, index, state, 1) (00653580, no bounds check); DDL_GetString; "" on any failure.
    // ---------------------------------------------------------------------------------------------------------------
    public LuiCStr GamerProfile_GetArrayString(LuiCStr settingName, int controllerIndex, int index)
    {
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(GamerProfile_GetSettingByName(settingName), controllerIndex, ref st, out byte[] buffer))
            return s_empty;
        if (!DDL_MoveToIndex(st, index, ref st, true))
            return s_empty;
        return DDL_GetString(ref st, buffer);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006dc0a0: GamerProfile_GetVariableAsString(name, controller): NULL unless the controller's isInitialized;
    // GetSettingByName + LookupKey (0086ab70), NULL when not found. A FLOAT member: va("%f", (double)(the DDL_GetUInt
    // bits as a float)). Otherwise DDL_GetValue (0054e470) into a local ddlValue_t; a STRING member: DDL_GetString
    // (a second read of the string); any other: va("%i", the value's first dword).
    // ---------------------------------------------------------------------------------------------------------------
    public LuiCStr GamerProfile_GetVariableAsString(LuiCStr settingName, int controllerIndex)
    {
        CheckController(controllerIndex, 0x006dc0aa);
        if (!isInitialized)
            return LuiCStr.Null;
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(GamerProfile_GetSettingByName(settingName), controllerIndex, ref st, out byte[] buffer))
            return LuiCStr.Null;
        if (MemberType(st.member) == DDL_FLOAT_TYPE)
            return LuiCodSeam.va("%f"u8, (double)BitConverter.UInt32BitsToSingle(DDL_GetUInt(ref st, buffer)));
        var value = new LuiCodDdlValue();
        bool read = DDL_GetValue(ref st, ref value, buffer);
        if (MemberType(st.member) == DDL_STRING_TYPE)
            return DDL_GetString(ref st, buffer);
        if (!read)
            throw new HksTrapException(0x006dc159,
                $"GamerProfile_GetVariableAsString(\"{settingName.Text}\"): DDL_GetValue failed (a struct / enum member) and retail formats the uninitialised ddlValue_t with %i");
        return LuiCodSeam.va("%i"u8, value.intValue);
    }

    // =============================================================================================================
    // Set
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00580b40 (004ecd20 passes a byte value zero-extended): GamerProfile_SetInt(setting, controller, value): a
    // setting above -1: the common root and settings below 0x34, else the exe ones; DDL_MoveToName to
    // s_codeCachedProfileKeys[setting] (004b3940); found: GamerProfile_SetInt_Internal (0086b230). No print.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_SetInt_desc(int setting, int controllerIndex, int value)
    {
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            return;
        GamerProfile_SetInt_Internal(controllerIndex, ref st, value, buffer);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086b230: GamerProfile_SetInt_Internal(controller, state, value; buffer in EAX): DDL_GetUInt == value ->
    // 1. Else DDL_SetInt (0043b230) (a failure -> 0); then for each int-callback setting (00d52068) whose name
    // I_stricmp-equals the member's name: GamerProfile_ExecuteIntCallback (0086b050: setting in EAX, value in ECX,
    // controller pushed) for the first match; 1.
    // ---------------------------------------------------------------------------------------------------------------
    public bool GamerProfile_SetInt_Internal(int controllerIndex, ref LuiCodDdlState state, int value, byte[] buffer)
    {
        if ((int)DDL_GetUInt(ref state, buffer) == value)
            return true;
        if (!DDL_SetInt(ref state, value, buffer))
            return false;
        foreach (int setting in s_intCallbackSettings)
        {
            if (LuiCodSeam.I_stricmp(s_codeCachedProfileKeys[setting], MemberName(state.member)) == 0)
            {
                GamerProfile_ExecuteIntCallback(setting, value, controllerIndex);
                return true;
            }
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086ae30: GamerProfile_SetFloat_Internal(controller, state, value; buffer in EAX): DDL_GetUInt == the
    // value's bits -> 1. Else DDL_SetInt(state, the bits) (0043b230: the bits are stored as an int, not through
    // DDL_SetFloat) (a failure -> 0); then the float-callback settings (00d52080): GamerProfile_ExecuteFloatCallback
    // (0086ac50: setting in EAX, controller in ECX, value pushed) for the first name match; 1.
    // ---------------------------------------------------------------------------------------------------------------
    public bool GamerProfile_SetFloat_Internal(int controllerIndex, ref LuiCodDdlState state, float value, byte[] buffer)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        if ((int)DDL_GetUInt(ref state, buffer) == bits)
            return true;
        if (!DDL_SetInt(ref state, bits, buffer))
            return false;
        foreach (int setting in s_floatCallbackSettings)
        {
            if (LuiCodSeam.I_stricmp(s_codeCachedProfileKeys[setting], MemberName(state.member)) == 0)
            {
                GamerProfile_ExecuteFloatCallback(setting, controllerIndex, value);
                return true;
            }
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086aed0: GamerProfile_SetString_Internal(state; value in EDI, buffer in ESI): strcmp(DDL_GetString, value)
    // (00555a80) == 0 -> 1; else DDL_SetString(state, value, buffer) != 0. A NULL value is read by strcmp in retail: a
    // loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool GamerProfile_SetString_Internal(ref LuiCodDdlState state, LuiCStr value, byte[] buffer)
    {
        if (value.IsNull)
            throw new HksTrapException(0x0086aee1, "GamerProfile_SetString_Internal: strcmp of a NULL value");
        if (DDL_GetString(ref state, buffer).Bytes.SequenceEqual(value.Bytes))
            return true;
        return DDL_SetString(ref state, value.Bytes, buffer);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086b2b0: GamerProfile_SetVariableFromString_Internal(name, controller (ECX), index, value (EAX)): 0 unless
    // the controller's isInitialized; GetSettingByName + LookupKey (0 when not found); an index other than -1:
    // DDL_MoveToIndex(state, index, state, 1) (0 on failure). By the member's type: FLOAT -> SetFloat_Internal(
    // (float)atof(value)) (00a749b5); STRING -> SetString_Internal(value); any other -> SetInt_Internal(atoi(value))
    // (00a7300a). The setter's result. A NULL value is read by atof / atoi / strcmp in retail: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public bool GamerProfile_SetVariableFromString_Internal(LuiCStr settingName, int controllerIndex, int index, LuiCStr value)
    {
        CheckController(controllerIndex, 0x0086b2be);
        if (!isInitialized)
            return false;
        var st = new LuiCodDdlState();
        if (!GamerProfile_LookupKey(GamerProfile_GetSettingByName(settingName), controllerIndex, ref st, out byte[] buffer))
            return false;
        if (index != -1 && !DDL_MoveToIndex(st, index, ref st, true))
            return false;
        int type = MemberType(st.member);
        if (value.IsNull)
            throw new HksTrapException(0x0086b31e, "GamerProfile_SetVariableFromString_Internal: a NULL value (atof / atoi / strcmp of NULL in retail)");
        if (type == DDL_FLOAT_TYPE)
            return GamerProfile_SetFloat_Internal(controllerIndex, ref st, (float)HksCrt.strtod(value.Bytes, out _), buffer);
        if (type == DDL_STRING_TYPE)
            return GamerProfile_SetString_Internal(ref st, value, buffer);
        return GamerProfile_SetInt_Internal(controllerIndex, ref st, LuiCodSeam.atoi(value), buffer);
    }

    // The by-setting writes the reset functions inline (0047ee10 / 00495d20): LookupKey's root / buffer choice, then the
    // setter when the member is found; nothing is printed on a failure.
    void ResetInt(int setting, int controllerIndex, int value)
    {
        var st = new LuiCodDdlState();
        if (GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            GamerProfile_SetInt_Internal(controllerIndex, ref st, value, buffer);
    }

    void ResetFloat(int setting, int controllerIndex, float value)
    {
        var st = new LuiCodDdlState();
        if (GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            GamerProfile_SetFloat_Internal(controllerIndex, ref st, value, buffer);
    }

    // The inlined string reset: DDL_GetString, strcmp (00555a80), DDL_SetString when different (0086aed0's body).
    void ResetString(int setting, int controllerIndex, LuiCStr value)
    {
        var st = new LuiCodDdlState();
        if (GamerProfile_LookupKey(setting, controllerIndex, ref st, out byte[] buffer))
            GamerProfile_SetString_Internal(ref st, value, buffer);
    }

    static readonly LuiCStr s_zero = LuiCStr.Copy("0"u8);   // 00c1bbc8

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0047ee10: GamerProfile_ResetExeVarsToDefault(controller): com_first_time 1, party_maxplayers 0x12,
    // com_first_time_privategame_host_zm 1, input_targetAssist 1, eliteEmblemUploadRequested 0,
    // eliteRegistrationPopupLastShownTime 0, eliteRegistrationPopupTimesShown 0, eliteRegistratonSigninCounter 0,
    // PreferredPing = Dvar_GetInt(goodPing) (012a6a88; 00441060, read before the lookup), motd =
    // SEH_SafeTranslateString("PLATFORM_NOMOTD") (00550ad0, translated before the lookup; written when different);
    // then GamerProfile_SetupInitialClasses (0086af10, tail call with the controller in EAX).
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_ResetExeVarsToDefault(int controllerIndex)
    {
        ResetInt(0x34, controllerIndex, 1);
        ResetInt(0x4d, controllerIndex, 0x12);
        ResetInt(0x62, controllerIndex, 1);
        ResetInt(0x40, controllerIndex, 1);
        ResetInt(0x63, controllerIndex, 0);
        ResetInt(0x67, controllerIndex, 0);
        ResetInt(0x68, controllerIndex, 0);
        ResetInt(0x69, controllerIndex, 0);
        int preferredPing = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("goodPing"u8));
        ResetInt(0x6b, controllerIndex, preferredPing);
        LuiCStr motd = SEH_SafeTranslateString(LuiCStr.Copy("PLATFORM_NOMOTD"u8));
        ResetString(0x42, controllerIndex, motd);
        // Shared GamerProfile_ResetExeVarsToDefault (006301a0, tail 006305a5)
        // runs offline class initialization/version writes only with the Zombies
        // session bit clear. Paired t6zm 00543ef0..00544174 returns after the
        // MOTD write with no class initialization (zm_profile_tail_audit.txt).
        if (!E.ModeProfile.IsZombies)
            GamerProfile_SetupInitialClasses(controllerIndex);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00495d20: GamerProfile_ResetCommonVarsToDefault(controller), in retail order: gpad_rumble 1,
    // input_viewSensitivity 1.0, input_autoAim 1, cg_mature 1 (only with 00d6560c set), ui_menuCamoUnlocks "0",
    // ui_menuAttachUnlocks "0", cg_blood 1, the stick deflects 1.0, r_gamma 0.9 (00c134ac), the five menu volumes 1.0,
    // snd_menu_hearing_impaired / presets / speaker_setup 0, the ten speakers 1.0, snd_shoutcast_voip 1.0,
    // snd_shoutcast_game 0.25, colorblind_assist 0, inviteXuidDecimal "0", the voice chat volume / record level 1.0,
    // ver43defaults 1, the shoutcaster settings, party_privacyStatus 3, the safe area 1.0 x 1.0, demo_controllerConfig
    // 0, mouseSensitivity 5.0, r_texFilterAnisoMin 1, map "", gametype "", session_rejoin 0.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_ResetCommonVarsToDefault(int controllerIndex)
    {
        int c = controllerIndex;
        ResetInt(0x01, c, 1);
        ResetFloat(0x04, c, 1.0f);
        ResetInt(0x05, c, 1);
        if (s_allowMatureDefault_desc)
            ResetInt(0x09, c, 1);
        ResetString(0x07, c, s_zero);
        ResetString(0x08, c, s_zero);
        ResetInt(0x0a, c, 1);
        ResetFloat(0x0d, c, 1.0f);
        ResetFloat(0x0e, c, 1.0f);
        ResetFloat(0x0f, c, 0.9f);
        ResetFloat(0x10, c, 1.0f);
        ResetFloat(0x11, c, 1.0f);
        ResetFloat(0x12, c, 1.0f);
        ResetFloat(0x13, c, 1.0f);
        ResetFloat(0x14, c, 1.0f);
        ResetInt(0x15, c, 0);
        ResetInt(0x16, c, 0);
        ResetInt(0x17, c, 0);
        for (int speaker = 0x18; speaker <= 0x21; ++speaker)
            ResetFloat(speaker, c, 1.0f);
        ResetFloat(0x2d, c, 1.0f);
        ResetFloat(0x2e, c, 0.25f);
        ResetInt(0x2f, c, 0);
        ResetString(0x30, c, s_zero);
        ResetFloat(0x31, c, 1.0f);
        ResetFloat(0x32, c, 1.0f);
        ResetInt(0x33, c, 1);
        ResetInt(0x55, c, 1);
        ResetInt(0x56, c, 1);
        ResetInt(0x57, c, 1);
        ResetInt(0x58, c, 1);
        ResetInt(0x59, c, 1);
        ResetInt(0x5a, c, 0);
        ResetInt(0x5b, c, 1);
        ResetInt(0x5c, c, 1);
        ResetInt(0x5d, c, 1);
        ResetInt(0x5e, c, 0);
        ResetInt(0x5f, c, 0);
        ResetInt(0x60, c, 0);
        ResetInt(0x61, c, 0);
        ResetInt(0x65, c, 0);
        ResetInt(0x6a, c, 1);
        ResetInt(0x22, c, 3);
        ResetFloat(0x24, c, 1.0f);
        ResetFloat(0x25, c, 1.0f);
        ResetInt(0x26, c, 0);
        ResetFloat(0x29, c, 5.0f);
        ResetInt(0x2a, c, 1);
        ResetString(0x4e, c, s_empty);
        ResetString(0x4f, c, s_empty);
        ResetInt(0x02, c, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086af10: GamerProfile_SetupInitialClasses (controller in EAX): unless the exe root's loadoutInitialized
    // (setting 0x4c) reads non-zero: Cmd_ExecuteSingleCommand(lcn, controller, "exec mp/reset_classes_offline.cfg", 0)
    // (0064b3b0 -> 008889c0). Then DDL_MoveTo(exeProfileCACState, "loadoutVersion") (005f3ae0) set (DDL_SetInt) to
    // Dvar_GetInt(classVersionNumber) (02f61534; 00441060) in the controller's exeSettings.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_SetupInitialClasses(int controllerIndex)
    {
        CheckController(controllerIndex, 0x0086af1a);
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(exeProfileRootState, s_codeCachedProfileKeys[0x4c], ref st) || DDL_GetUInt(ref st, exeSettings) == 0)
        {
            int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
            E.Cmd.Cmd_ExecuteSingleCommandInternal(lcn, controllerIndex, 0, "exec mp/reset_classes_offline.cfg"u8.ToArray(), false);
        }
        if (DDL_MoveTo(exeProfileCACState, ref st, "loadoutVersion"u8.ToArray()))
            DDL_SetInt(ref st, Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("classVersionNumber"u8)), exeSettings);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00550ad0: SEH_SafeTranslateString(text): for a text of two or more characters not starting with '^', the
    // LocalizeEntry's value (008975e0: DB_FindXAssetHeader(0x18, text)), else the text itself. Found: that. Not found:
    // with loc_warnings (0293c034) on, "^1UNLOCALIZED(^7" + text + "^1)^7" (I_strncat 005bbeb0) in 0293c048, first
    // printing Com_Printf(7, "Could not translate exe string \"%s\"") when loc_warningsAsErrors (0293c030) is also on;
    // with it off, I_strncpyz(0293c048, text, 0x400). Returns 0293c048.
    // ---------------------------------------------------------------------------------------------------------------
    LuiCStr SEH_SafeTranslateString(LuiCStr text)
    {
        var t = text.Bytes;
        LuiCStr result = text;
        if (t.Length != 0 && t.Length != 1 && t[0] != '^')
            result = LuiCStr.CopyOrNull(E.Assets!.SeGetStringFastFile(System.Text.Encoding.Latin1.GetString(t)));
        if (!result.IsNull)
            return result;
        byte[] buffer = s_sehTranslateBuffer;
        var dvars = Dvars.Current;
        if (!Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warnings"u8)))
        {
            LuiCodSeam.I_strncpyz(buffer, text, 0x400);
            return LuiCStr.At(buffer);
        }
        if (Dvars.Dvar_GetBool(dvars.Dvar_FindVar("loc_warningsAsErrors"u8)))
            LuiCodSeam.Print($"Could not translate exe string \"{text.Text}\"");
        Array.Clear(buffer, 0, 0x11);
        "^1UNLOCALIZED(^7"u8.CopyTo(buffer);
        StrNCat(buffer, 0x400, t);
        StrNCat(buffer, 0x400, "^1)^7"u8);
        return LuiCStr.At(buffer);
    }

    // t6mp 005bbeb0: I_strncat(dest, size, src): appended within size, always terminated.
    static void StrNCat(byte[] dest, int size, ReadOnlySpan<byte> src)
    {
        int n = Array.IndexOf(dest, (byte)0);
        int i = 0;
        while (n < size - 1 && i < src.Length)
            dest[n++] = src[i++];
        dest[n] = 0;
    }

    // =============================================================================================================
    // Callbacks
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086b3c0: GamerProfile_RunCallbacks (controller in EDI): nothing with G_ExitAfterConnectPaths (0043b6d0).
    // Else each int-callback setting's value (LookupKey inlined: DDL_GetUInt, 0 when not found) through
    // GamerProfile_ExecuteIntCallback, then each float-callback setting's bits as a float through
    // GamerProfile_ExecuteFloatCallback.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_RunCallbacks(int controllerIndex)
    {
        if (G_ExitAfterConnectPaths())
            return;
        foreach (int setting in s_intCallbackSettings)
            GamerProfile_ExecuteIntCallback(setting, GamerProfile_GetInt(setting, controllerIndex), controllerIndex);
        foreach (int setting in s_floatCallbackSettings)
            GamerProfile_ExecuteFloatCallback(setting, controllerIndex, GamerProfile_GetFloat(setting, controllerIndex));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086b050: GamerProfile_ExecuteIntCallback(setting (EAX), value (ECX), controller) (jump table 0086b1ec by
    // setting - 9, byte map 0086b208):
    //   cg_mature (9) / cg_blood (10): isMatureContentEnabled / showBlood = 1; with profile 0 initialised, 0 when the
    //     setting is not found in the common root or profile 0's commonSettings holds 0 (controller 0's buffer,
    //     whatever the controller).
    //   gpad_buttonsConfig (11): GamerProfile_UpdateButtonConfig(value) (0086abd0).
    //   gpad_sticksConfig (12): GamerProfile_UpdateStickConfig(value) (0086ac10).
    //   start_in_3d (40): for the primary controller (00576cc0) only: the start-in-3D flag = the controller's
    //     start_in_3d != 0 (0 when not found).
    //   flipped_control_config (43): GamerProfile_UpdateButtonConfig(the controller's gpad_buttonsConfig, 0 when not
    //     found).
    // ---------------------------------------------------------------------------------------------------------------
    void GamerProfile_ExecuteIntCallback(int setting, int value, int controllerIndex)
    {
        var st = new LuiCodDdlState();
        switch (setting)
        {
            case 0x09:
            case 0x0a:
                {
                    bool enabled = true;
                    if (isInitialized)
                        enabled = DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[setting], ref st) && DDL_GetUInt(ref st, commonSettings) != 0;
                    if (setting == 0x09)
                        isMatureContentEnabled = enabled;
                    else
                        showBlood = enabled;
                    return;
                }
            case 0x0b:
                GamerProfile_UpdateButtonConfig(controllerIndex, value);
                return;
            case 0x0c:
                GamerProfile_UpdateStickConfig(controllerIndex, value);
                return;
            case 0x28:
                if (controllerIndex != LuiCodSeam.Com_ControllerIndexes_GetPrimary())
                    return;
                CheckController(controllerIndex, 0x0086b165);
                startIn3D_desc = DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[0x28], ref st) && DDL_GetUInt(ref st, commonSettings) != 0;
                return;
            case 0x2b:
                {
                    CheckController(controllerIndex, 0x0086b09d);
                    int config = DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[0x0b], ref st) ? (int)DDL_GetUInt(ref st, commonSettings) : 0;
                    GamerProfile_UpdateButtonConfig(controllerIndex, config);
                    return;
                }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086abd0: GamerProfile_UpdateButtonConfig (controller in EDI, config pushed): lcn =
    // Com_ControllerIndex_GetLocalClientNum; unless -1: Cmd_ExecuteSingleCommand(lcn, controller,
    // va("exec %s\n", s_buttonConfigs[config]), 0) (0064b3b0). 0086ac10 GamerProfile_UpdateStickConfig: the same with
    // s_stickConfigs. The config index is not range-checked in retail: an index past the table is a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    // Paired PC MP 004af030 -> 006d8940 / ZM 005ed3e0 -> 00418620:
    // execcontrollerbindings always selects controller 0. Reapply the profile's
    // button config, then stick config, then the current client's vehicle bindings.
    public void GamerProfile_ExecControllerBindings(int controllerIndex, Action<int> updateVehicleBindings)
    {
        GamerProfile_UpdateButtonConfig(controllerIndex, GamerProfile_GetInt(0x0b, controllerIndex));
        GamerProfile_UpdateStickConfig(controllerIndex, GamerProfile_GetInt(0x0c, controllerIndex));
        updateVehicleBindings(LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex));
    }

    void GamerProfile_UpdateButtonConfig(int controllerIndex, int config) =>
        ExecConfig(controllerIndex, config, s_buttonConfigs, 0x0086abe5);

    void GamerProfile_UpdateStickConfig(int controllerIndex, int config) =>
        ExecConfig(controllerIndex, config, s_stickConfigs, 0x0086ac25);

    void ExecConfig(int controllerIndex, int config, byte[][] table, uint address)
    {
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
        if (lcn == -1)
            return;
        if ((uint)config >= (uint)table.Length)
            throw new HksTrapException(address, $"GamerProfile config {config}: past the {table.Length}-entry table (retail reads the next .rdata word)");
        LuiCStr text = LuiCodSeam.va("exec %s\n"u8, HksPrintfArg.Str(table[config]));
        E.Cmd.Cmd_ExecuteSingleCommandInternal(lcn, controllerIndex, 0, text.Bytes.ToArray(), false);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0086ac50: GamerProfile_ExecuteFloatCallback(setting (EAX), controller (ECX), value) (jump table 0086ade8
    // by setting - 0xf, byte map 0086ae04):
    //   r_gamma (15): for the primary controller only, R_SetGamma(value) (007347c0).
    //   safeAreaTweakable_horizontal / _vertical (36 / 37): when the controller has a local client whose
    //     clientUIActives flags bit 5 (in game) is set: 005f03b0 and 0041ce80 (the in-game ScrPlace views: not
    //     transcribed, a loud trap; the front end is never in game).
    //   snd_shoutcast_voip (45): Dvar_SetFloat(webm_vol_headset (02b47134), value) (00508300).
    //   snd_shoutcast_game (46): Dvar_SetFloat(webm_vol_game (02b47190), value).
    //   snd_voicechat_volume (49): Dvar_SetInt(winvoice_voice_level (02b6eaf0), cvttss2si(the controller's
    //     snd_voicechat_volume bits as a float (0 when not found) * 255.0 (00c26de8))) (004100c0).
    //   snd_voicechat_record_level (50): Dvar_SetInt(winvoice_mic_reclevel (02b6eaf4), the same * 65535.0 (00c2c5b0)).
    // ---------------------------------------------------------------------------------------------------------------
    void GamerProfile_ExecuteFloatCallback(int setting, int controllerIndex, float value)
    {
        var dvars = Dvars.Current;
        switch (setting)
        {
            case 0x0f:
                if (controllerIndex == LuiCodSeam.Com_ControllerIndexes_GetPrimary())
                    R_SetGamma(value);
                return;
            case 0x24:
            case 0x25:
                {
                    int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controllerIndex);
                    if (lcn == -1 || (E.clientUIActiveFlags >> 5 & 1) == 0)
                        return;
                    throw new HksTrapException(0x005f03b0, "GamerProfile safe-area callback in game: 005f03b0 / 0041ce80 (the in-game ScrPlace views) are not transcribed");
                }
            case 0x2d:
                dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("webm_vol_headset"u8), value, DvarSetSource.Internal);
                return;
            case 0x2e:
                dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("webm_vol_game"u8), value, DvarSetSource.Internal);
                return;
            case 0x31:
            case 0x32:
                {
                    CheckController(controllerIndex, 0x0086ad2a);
                    var st = new LuiCodDdlState();
                    uint bits = DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[setting], ref st) ? DDL_GetUInt(ref st, commonSettings) : 0;
                    float scaled = BitConverter.UInt32BitsToSingle(bits) * (setting == 0x31 ? 255.0f : 65535.0f);
                    dvars.Dvar_SetIntFromSource(dvars.Dvar_FindVar(setting == 0x31 ? "winvoice_voice_level"u8 : "winvoice_mic_reclevel"u8),
                        Cvttss2si(scaled), DvarSetSource.Internal);
                    return;
                }
        }
    }

    // cvttss2si: truncation; NaN and out-of-range values give 0x80000000.
    static int Cvttss2si(float f) =>
        float.IsNaN(f) || f >= 2147483648.0f || f < -2147483648.0f ? int.MinValue : (int)f;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007347c0: R_SetGamma(value): unless value == the renderer's gamma (0360ceb0; ucomiss, a NaN counts as
    // different): Dvar_SetFloat(r_brightness (034557a4), value) (00508300), the gamma = value, the changed flag
    // (0360ceae) = 1.
    // ---------------------------------------------------------------------------------------------------------------
    static void R_SetGamma(float value)
    {
        var e = E;
        if (e.rendererGamma == value)
            return;
        var dvars = Dvars.Current;
        dvars.Dvar_SetFloatFromSource(dvars.Dvar_FindVar("r_brightness"u8), value, DvarSetSource.Internal);
        e.rendererGamma = value;
        e.rendererGammaModified = true;
    }

    // =============================================================================================================
    // Save
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00502ea0: GamerProfile_SaveChanges(controller): nothing unless the controller's isLoggedIn is set and its
    // errorOnRead clear. dirty = exeSettings or commonSettings has the header's modified bit (+8 & 1). A new profile:
    // the Live user record's sign-in state (005cbd30: s_winUserData[controller].signInState, 1 for controller 0 in
    // state 0) is non-zero and 0086afc0 (commonInitialized and exeInitialized both non-zero) is false. With either:
    // commonInitialized = 1 and exeInitialized = 1 (SetInt_Internal), GamerProfile_WriteSettings(controller,
    // exeSettings) (0058f640), then both modified bits cleared.
    // ---------------------------------------------------------------------------------------------------------------
    public void GamerProfile_SaveChanges(int controllerIndex)
    {
        CheckController(controllerIndex, 0x00502eab);
        if (!isLoggedIn || errorOnRead)
            return;
        bool dirty = (exeSettings[8] & 1) != 0 || (commonSettings[8] & 1) != 0;
        bool newProfile = Live_GetSignInState_desc(controllerIndex) != 0 && !GamerProfile_IsInitialized_desc(controllerIndex);
        if (!newProfile && !dirty)
            return;
        var st = new LuiCodDdlState();
        if (DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[0x2c], ref st))
            GamerProfile_SetInt_Internal(controllerIndex, ref st, 1, commonSettings);
        if (DDL_MoveToName(exeProfileRootState, s_codeCachedProfileKeys[0x4b], ref st))
            GamerProfile_SetInt_Internal(controllerIndex, ref st, 1, exeSettings);
        GamerProfile_WriteSettings(controllerIndex);
        exeSettings[8] &= 0xfe;
        commonSettings[8] &= 0xfe;
        E.OnAudioSettingsApplied?.Invoke();
    }

    // t6mp 005cbd30 (descriptive): the Live user record's signInState (s_winUserData, 03050c68 + controller * 0x1070);
    // controller 0 in state 0 answers 1.
    static int Live_GetSignInState_desc(int controllerIndex)
    {
        int state = E.liveSignInState;
        return controllerIndex == 0 && state == 0 ? 1 : state;
    }

    // t6mp 0086afc0 (descriptive): commonInitialized (common root, setting 0x2c) and exeInitialized (exe root, 0x4b)
    // both read non-zero; 0 when either is not found.
    bool GamerProfile_IsInitialized_desc(int controllerIndex)
    {
        CheckController(controllerIndex, 0x0086afe5);
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(commonProfileRootState, s_codeCachedProfileKeys[0x2c], ref st) || DDL_GetUInt(ref st, commonSettings) == 0)
            return false;
        return DDL_MoveToName(exeProfileRootState, s_codeCachedProfileKeys[0x4b], ref st) && DDL_GetUInt(ref st, exeSettings) != 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // GamerProfile_WriteSettings(controller, profile) (t6mp 0058f640, an anti-tamper guard stub over the hidden body;
    // see the file header). The body is the reference's (gamerprofile_pc.obj, engine 00630e60), each step backed by
    // t6mp: for controller 0 only, bdCryptoUtils::encrypt(key "Md8ea20lPcftYwsl496q63x9" (00be8880), IV
    // "0Peyx825J4S2ndpr54rW312z" (00c44f18), exeSettings -> s_exeWriteBuffer, 1000) and the same for commonSettings ->
    // s_commonWriteBuffer (both key strings are in t6mp with no visible reference: the hidden body's), then
    // GamerProfile_WriteExeProfile (0086b560) and GamerProfile_WriteCommonProfile (0086b5d0), whose only caller is the
    // hidden body. The retail players/user_mp.cgp / user_common.cgp decrypt with that key and IV into buffers with
    // valid DDL headers (profile_mp version 0x31, profile_common 0x2b). The engine body's Com_Printf / Com_PrintError
    // lines ("Writing to profile for controller %i", "Profile for controller %i unavailable for %s...") are not
    // reproduced: t6mp does not contain those strings.
    // ---------------------------------------------------------------------------------------------------------------
    void GamerProfile_WriteSettings(int controllerIndex)
    {
        if (controllerIndex != 0)
            return;
        bdCryptoUtils_encrypt(s_profileKey, s_profileIV, exeSettings, s_exeWriteBuffer, 1000);
        bdCryptoUtils_encrypt(s_profileKey, s_profileIV, commonSettings, s_commonWriteBuffer, 1000);
        GamerProfile_WriteExeProfile();
        GamerProfile_WriteCommonProfile();
    }

    static readonly byte[] s_profileKey = "Md8ea20lPcftYwsl496q63x9"u8.ToArray();   // 00be8880
    static readonly byte[] s_profileIV = "0Peyx825J4S2ndpr54rW312z"u8.ToArray();    // 00c44f18

    // t6mp 0086b560: GamerProfile_WriteExeProfile: FS_FOpenFileWriteToDir("user_mp.cgp", "players",
    // Dvar_GetString(fs_homepath)) (00451910; 006f53a0); a failed open returns GetLastError; FS_Write(s_exeWriteBuffer,
    // 1000) (00597ac0; a failed write takes GetLastError), FS_FCloseFile (006d0800). The players directory is the host's
    // (LuiCodEngine.PlayersFiles, which has no failure path): 0.
    int GamerProfile_WriteExeProfile()
    {
        // ZM 0086a1f0 writes user_zm.cgp despite sharing profile_mp.ddl.
        E.PlayersFiles.Write(E.ModeProfile.ExeProfileFile, s_exeWriteBuffer);
        return 0;
    }

    // t6mp 0086b5d0: GamerProfile_WriteCommonProfile: the same for "user_common.cgp" and s_commonWriteBuffer.
    int GamerProfile_WriteCommonProfile()
    {
        E.PlayersFiles.Write("user_common.cgp", s_commonWriteBuffer);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // bdCryptoUtils::encrypt(key, iv, in, out, size) (Demonware bdCore; engine 00927610): bdCypher3Des::init(key, 24)
    // (libtomcrypt des3, cbc_start) and bdCypher3Des::encrypt (engine 00928960: cbc_setiv(iv, 8), cbc_encrypt): 3DES
    // EDE in CBC mode with the IV's first 8 bytes, no padding (size is a multiple of 8). bdCryptoUtils::decrypt
    // (engine 009276c0) is the inverse.
    // ---------------------------------------------------------------------------------------------------------------
    public static void bdCryptoUtils_encrypt(byte[] key, byte[] iv, byte[] input, byte[] output, int size)
    {
        using var des = System.Security.Cryptography.TripleDES.Create();
        des.Key = key;
        byte[] result = des.EncryptCbc(input.AsSpan(0, size), iv.AsSpan(0, 8), System.Security.Cryptography.PaddingMode.None);
        result.CopyTo(output, 0);
    }

    public static void bdCryptoUtils_decrypt(byte[] key, byte[] iv, byte[] input, byte[] output, int size)
    {
        using var des = System.Security.Cryptography.TripleDES.Create();
        des.Key = key;
        byte[] result = des.DecryptCbc(input.AsSpan(0, size), iv.AsSpan(0, 8), System.Security.Cryptography.PaddingMode.None);
        result.CopyTo(output, 0);
    }

    /// <summary>The profile files' key and IV (for tools that read the retail players/*.cgp files).</summary>
    public static (byte[] Key, byte[] IV) ProfileCipher => (s_profileKey, s_profileIV);

    // =============================================================================================================
    // Commands
    // =============================================================================================================

    // t6mp 00409020: GamerProfile_Set_f ("setprofile <name> ... <value>"): name = argv[1] when argc > 1, else "";
    // value = argv[argc - 1]; SetVariableFromString_Internal(name, controller 0, -1, value).
    public static void GamerProfile_Set_f(LuiCodCmd cmd)
    {
        int argc = cmd.Cmd_Argc();
        LuiCStr name = argc > 1 ? LuiCStr.Copy(cmd.Cmd_Argv(1)) : s_empty;
        LuiCStr value = LuiCStr.Copy(cmd.Cmd_Argv(argc - 1));
        LuiCodEngine.Current.GamerProfile.GamerProfile_SetVariableFromString_Internal(name, 0, -1, value);
    }

    // t6mp 0086b3b0: GamerProfile_SaveChangesCmd ("updategamerprofile"): GamerProfile_SaveChanges(0).
    public static void GamerProfile_SaveChangesCmd(LuiCodCmd cmd) =>
        LuiCodEngine.Current.GamerProfile.GamerProfile_SaveChanges(0);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006e9e60: GamerProfile_SetLocClassCmd ("setprofilelocclass <class> <text>"): classIndex = atoi(argv[1] or
    // ""); text = UI_SafeTranslateString(argv[2] or "") (005e8830); the exe root's cacLoadouts (setting 0x47), then
    // DDL_MoveTo(state, "customClassName", va("%d", classIndex)); the string written (profile 0's exeSettings) when
    // strcmp says it differs.
    // ---------------------------------------------------------------------------------------------------------------
    public static void GamerProfile_SetLocClassCmd(LuiCodCmd cmd)
    {
        var profile = LuiCodEngine.Current.GamerProfile;
        int argc = cmd.Cmd_Argc();
        int classIndex = LuiCodSeam.atoi(argc > 1 ? LuiCStr.Copy(cmd.Cmd_Argv(1)) : s_empty);
        LuiCStr text = LuiCodSeam.UI_SafeTranslateString(argc > 2 ? LuiCStr.Copy(cmd.Cmd_Argv(2)) : s_empty);
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(profile.exeProfileRootState, s_codeCachedProfileKeys[0x47], ref st))
            return;
        byte[] index = LuiCodSeam.va("%d"u8, classIndex).Bytes.ToArray();
        if (!DDL_MoveTo(st, ref st, "customClassName"u8.ToArray(), index))
            return;
        if (!DDL_GetString(ref st, profile.exeSettings).Bytes.SequenceEqual(text.Bytes))
            DDL_SetString(ref st, text.Bytes, profile.exeSettings);
    }
}

internal static partial class LuiCodFunctions
{
    static LuiCodGamerProfile GamerProfile => LuiCodEngine.Current.GamerProfile;

    // ===========================================================================================================
    // t6mp 00971060: LUI_CoD_LuaCall_SetProfileVar: controller = Com_ControllerIndexes_GetPrimary (00576cc0), or
    // _ftol2(tonumber(arg 1)) when arg 1 is a number (00434d30); name = tolstring(arg 2) or NULL; value =
    // tolstring(arg 3) or NULL; 0056dff0 -> GamerProfile_SetVariableFromString_Internal(name, controller, -1, value)
    // (0086b2b0). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971060)]
    public static int LUI_CoD_LuaCall_SetProfileVar(uint L)
    {
        int controller = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
            controller = lui_t0_tointeger(L, 1);
        LuiCStr name = lui_t0_tostring(L, 2);
        LuiCStr value = lui_t0_tostring(L, 3);
        GamerProfile.GamerProfile_SetVariableFromString_Internal(name, controller, -1, value);
        return 0;
    }

    // ===========================================================================================================
    // t6mp 00971100: LUI_CoD_LuaCall_GetProfileVarInt: controller = _ftol2(tonumber(arg 1)) or 0; name =
    // tolstring(arg 2) or NULL; push (float)GamerProfile_GetInt(name, controller) (0054cb60; cvtsi2ss). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x00971100)]
    public static int LUI_CoD_LuaCall_GetProfileVarInt(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LuiCStr name = lui_t0_tostring(L, 2);
        lui_t0_pushnumber(L, GamerProfile.GamerProfile_GetIntByName(name, controller));
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00971170: LUI_CoD_LuaCall_CommitProfileChanges: controller = the primary, or _ftol2(tonumber(arg 1)) when
    // arg 1 is a number; GamerProfile_SaveChanges(controller) (00502ea0). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00971170)]
    public static int LUI_CoD_LuaCall_CommitProfileChanges(uint L)
    {
        int controller = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        if (L_base(L) < L_top(L) && lui_cod_isnumber_obj(L, L_base(L)))
            controller = lui_t0_tointeger(L, 1);
        GamerProfile.GamerProfile_SaveChanges(controller);
        return 0;
    }
}
