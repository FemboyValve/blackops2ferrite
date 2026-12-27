using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The main menu's ONLINE entry bindings (ui_mp/t6/mainmenu.lua), transcribed from the t6mp disassembly in each
// banner. The anti-cheat feature bans are Demonware data (LiveAntiCheat): with no Demonware connection nothing ever
// fills them, so every feature reads as not banned, as on a retail client that never reached Demonware.
// ============================================================================

/// <summary>One LiveAntiCheat feature-ban record (0x18 bytes): the 64-bit feature at +0, the expiry (the low 32 bits
/// of a _time64) at +8.</summary>
internal struct LiveAntiCheatFeatureBan_desc
{
    public long feature;   // +0x00
    public uint expiry;    // +0x08
}

internal sealed partial class LuiCodEngine
{
    /// <summary>t6mp 02f08e60: the 14 feature-ban records (.bss, zero until Demonware delivers bans).</summary>
    public readonly LiveAntiCheatFeatureBan_desc[] liveAntiCheatFeatureBans_desc = new LiveAntiCheatFeatureBan_desc[14];

    /// <summary>t6mp 0302f5d4: a party byte flag (read by 0041a2b0 / 00704a70 / 007f1a10, cleared by 00471a40,
    /// CL_Live_StopAllParties 00547040 and 006692c0); nothing the port transcribes sets it (name unknown).</summary>
    public bool partyStopFlag0302f5d4_desc;

    /// <summary>t6mp 02f62554: SteamAPI initialised (LiveSteam_Init 005cd100 sets it after SteamAPI_Init; a failed
    /// init shows WIN_NO_STEAM and quits (Sys_Quit 006f0c80), so a running retail client always has it set).</summary>
    public bool steamApiInitialized_desc = true;

    /// <summary>SteamApps()->BIsVACBanned() (IAT 00b70654, ISteamApps vtable +0xc). The port has no Steam client:
    /// no VAC ban (the host may answer). To be folded into the Steam / platform-user seam.</summary>
    public Func<bool> SteamApps_BIsVACBanned_desc = static () => false;
}

internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 00636e10: LiveAntiCheat_IsFeatureBanned_desc(feature): the argument sign-extended to 64 bits; the outer
    // loop steps 0x150 bytes from 02f08e60 and stops at 02f08fb0 (one block of 14 records). The first record whose
    // feature equals it decides: banned when its expiry >= the low 32 bits of _time64(NULL) (00a73f3d), compared
    // unsigned; otherwise the block ends (not banned). No match: not banned. With the records all zero, feature 0
    // matches record 0 whose expiry 0 is below the time: false.
    // ===========================================================================================================
    static bool LiveAntiCheat_IsFeatureBanned_desc(int feature)
    {
        var bans = LuiCodEngine.Current.liveAntiCheatFeatureBans_desc;
        for (int i = 0; i < 14; ++i)
        {
            if (bans[i].feature != feature)
                continue;
            uint now = unchecked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return bans[i].expiry >= now;
        }
        return false;
    }

    // ===========================================================================================================
    // t6mp 0097e0f0: LUI_CoD_LuaCall_IsVacBanned (Engine.IsVacBanned): push boolean !0063c090() (LiveSteam_IsNotVacBanned_desc, LiveSignIn.cs). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097e0f0)]
    public static int LUI_CoD_LuaCall_IsVacBanned(uint L)
    {
        bool banned = !LuiCodParty.LiveSteam_IsNotVacBanned_desc();
        LuiCodParty.OnlineTrace("Engine.IsVacBanned", banned ? "true" : "false");
        lui_t0_pushboolean(L, banned ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 0097e600: LUI_CoD_LuaCall_IsFeatureBanned (Engine.IsFeatureBanned): feature = base < top ?
    // _ftol2(tonumber(arg 1)) (00438890, 00a74ee0; no type test) : 0; push boolean 00636e10(feature). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0097e600)]
    public static int LUI_CoD_LuaCall_IsFeatureBanned(uint L)
    {
        int feature = L_base(L) < L_top(L) ? hks_ftoi_trunc(hks_tonumber_obj(L, L_base(L))) : 0;
        lui_t0_pushboolean(L, LiveAntiCheat_IsFeatureBanned_desc(feature) ? 1 : 0);
        return 1;
    }

    // ===========================================================================================================
    // t6mp 00973a90: LUI_CoD_LuaCall_ClearError (Engine.ClearError; errorpopup.lua): 00544b40 (Com_ClearErrorMessage:
    // ui_errorMessage (025e45e0), ui_errorMessageDebug (02562b90) and ui_errorTitle (025e2bf4) set to "" through
    // Dvar_SetString 0047f0a0). Returns 0.
    // ===========================================================================================================
    [LuiCodFunction(0x00973a90)]
    public static int LUI_CoD_LuaCall_ClearError(uint L)
    {
        var dvars = Dvars.Current;
        dvars.Dvar_SetStringFromSource(dvars.Dvar_FindVar("ui_errorMessage"u8)!, ""u8);
        dvars.Dvar_SetStringFromSource(dvars.Dvar_FindVar("ui_errorMessageDebug"u8)!, ""u8);
        dvars.Dvar_SetStringFromSource(dvars.Dvar_FindVar("ui_errorTitle"u8)!, ""u8);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00978450: Engine.ShouldShowMOTD (ui_mp/t6 front end, evidence C: the body is not read; the recomp has no body for it). The message of
    // the day is a Demonware-delivered file ("motd"); NOT RETAIL: none is ever delivered here, so the answer is retail's "nothing to show":
    // the boolean false. Returns 1.
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x00978450)]
    public static int LUI_CoD_LuaCall_ShouldShowMOTD(uint L)
    {
        lui_t0_pushboolean(L, 0);
        return 1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00981950 Engine.GetPlayerGroupCount and 0097df50 Engine.GetPlayerGroupCountInt (recomp Game/Client/src/PC/lui_cod_pc/lui_cod_online_menu_client.cpp:192, :206;
    // t6mp bodies 0094b170 / 00947670): the Demonware group population of the path argument (LiveGroups_GetCount, LiveGroups.cs). The count is a comma-grouped string, ""
    // until the counts were fetched; the Int variant answers the number, 0 until fetched. Both mark the counts in use, which is what makes the Live frame request them
    // (LiveGroups_GetCounts, every groupDownloadInterval seconds).
    // ---------------------------------------------------------------------------------------------------------------
    [LuiCodFunction(0x00981950)]
    public static int LUI_CoD_LuaCall_GetPlayerGroupCount(uint L)
    {
        LuiCStr path = lui_t0_tostring(L, 1);
        if (LuiCodGroups.GroupCountsAvailable())
        {
            byte[] text = new byte[64];
            LuiCodUiExpr.UI_FormatStringWithCommas_desc(text, LuiCodGroups.GetCount(LuiCodGroups.PathOf(path)));
            lui_t0_pushstring(L, LuiCStr.At(text));
        }
        else
            lui_t0_pushstring(L, LuiCStr.Copy(""u8));
        return 1;
    }

    [LuiCodFunction(0x0097df50)]
    public static int LUI_CoD_LuaCall_GetPlayerGroupCountInt(uint L)
    {
        LuiCStr path = lui_t0_tostring(L, 1);
        lui_t0_pushnumber(L, LuiCodGroups.GroupCountsAvailable() ? (float)LuiCodGroups.GetCount(LuiCodGroups.PathOf(path)) : 0.0f);
        return 1;
    }
    // The friends functions (0097fbb0 / 0097fbd0 / 0097fbf0 / 0097fc10) moved to LuiCodFunctions.Friends.cs (O5).
}
