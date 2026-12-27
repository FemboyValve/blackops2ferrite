using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodCgs
{
    public readonly byte[] gametype = new byte[0x20]; // cgs_t +0x30, CG_ParseServerInfo
}

internal sealed partial class LuiCodEngine
{
    public byte demoClipPlayback; // 03114458, read by Demo_IsClipPlaying006c89a0
}

// ============================================================================
// t6mp rpnFunctions bodies (menu expressions, table 00d621e8; slot = 00d621e8 + (name index + 0x18) * 4) that the
// in-game HUD (ui_mp/t6/hud*.lua) reaches, transcribed from the decrypted t6mp image.
//
// Every body ends with t6mp's push sequence (LuiCodUiExpr.lui_t0_expr_push).
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>
    /// sharedUiInfo.visibilityBits[lcn] (t6mp 029862a0, 8 bytes per local client): recomputed every in-game client frame
    /// by 006ad2f0 (LuiCodVisibilityBits.cs); the HUD reads them through IsVisibilityBitSet.
    /// </summary>
    public readonly ulong[] visibilityBits = new ulong[4];
}

internal static partial class LuiCodUiExpr
{
    // 008b5f70 -> Demo_IsPlaying00510790 and Demo_IsClipPlaying006c89a0.
    static void IsDemoClipPlaying(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT,
            LuiCodEngine.Current.demoPlaying && LuiCodEngine.Current.demoClipPlayback != 0 ? 1 : 0);

    // PC's folded rpnFunctions entry 008b7d60 writes INT zero, including IsGuest
    // and IsSubUser. There is no controller query or session predicate here.
    static void IsSubUser(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, 0);

    // rpnFunctions[61 +0x18], 008b5720 -> CG_GetGametypeDescription 00643ab0.
    // The description is the reliable server command's objectiveText, with the
    // scoreLimit DDL member's source UINT admission and localized conversion.
    static void GametypeDescription(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        LuiCStr text = LuiCStr.Copy(""u8);
        if (engine.ClientConnectionState >= 10 &&
            engine.GametypeSettings.Com_GametypeSettings_GetMemberType("scoreLimit"u8) == 2)
        {
            var cg = engine.cgArray ?? throw new T6.Content.Hks.HksTrapException(0x0113f18c,
                "CG_GetGametypeDescription: cgArray is NULL");
            int limit = unchecked((int)engine.GametypeSettings.Com_GametypeSettings_GetUInt("scoreLimit"u8, false));
            if (limit > 0)
            {
                var args = new LUI_CoD_ConversionArguments { argCount = 1 };
                args.args[0] = LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(
                    limit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                byte[] output = new byte[0x400];
                LUI_CoD_T0Seam_UI_ReplaceConversions(UI_SafeTranslateString(LuiCStr.Copy(cg.objectiveText)),
                    args, output, output.Length);
                int end = Array.IndexOf(output, (byte)0);
                text = LuiCStr.Copy(output.AsSpan(0, end < 0 ? output.Length : end));
            }
            else
                text = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(cg.objectiveText),
                    "game objective display"u8, 0);
        }
        lui_t0_expr_push_string(stack, text);
    }

    // t6mp 008b5820, rpnFunctions[59 + 0x18]. The active client reads the server's
    // cgs.gametype, while the frontend reads ui_gametype. Public online matches
    // require the separately owned playlist entry/localization authority.
    static void GametypeName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var engine = LuiCodEngine.Current;
        bool active = engine.ClientConnectionState >= 10;
        bool online = LuiCodParty.Live_IsOnlineModeEnabled() &&
            (active || LuiCodParty.Party_IsRunningInParty(LuiCodParty.g_lobbyData));
        if (online)
            throw new T6.Content.Hks.HksTrapException(0x005e9a70,
                "GametypeName: online playlist entry/localized gametype authority is not ported");
        ReadOnlySpan<byte> gametype;
        if (active)
        {
            byte[] buffer = (engine.cgsArray ?? throw new T6.Content.Hks.HksTrapException(0x0113f168,
                "GametypeName: cgsArray is NULL")).gametype;
            int end = Array.IndexOf(buffer, (byte)0);
            gametype = buffer.AsSpan(0, end < 0 ? buffer.Length : end);
        }
        else
            gametype = Dvars.Dvar_GetString(Dvars.Current.ui_gametype);
        lui_t0_expr_push_string(stack, LuiCodParty.UI_GetGameTypeDisplayName(gametype));
    }

    // ===== t6mp 008bab60: rpnFunctions[71 + 0x18] "IsVisibilityBitSet" (slot 00d62364). GetOperand (004782b0); the bit
    // index: FLOAT (1) cvttss2si, INT (0) the value, else atoi(string) (00a7300a); mask = __allshl(1ULL, bit) (00a777f0:
    // the shift count is the index's low byte, 64 and above give 0); INT (mask & visibilityBits[lcn] (029862a0) != 0). =====
    static void IsVisibilityBitSet(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        int bit = op.dataType == VAL_FLOAT ? T6.Content.Hks.Hks.hks_ftoi_trunc(op.floatVal)
                : op.dataType == VAL_INT ? op.intVal
                : atoi(op.@string);
        int count = bit & 0xff;
        ulong mask = count >= 64 ? 0 : 1UL << count;
        var engine = LuiCodEngine.Current;
        lui_t0_expr_push(stack, VAL_INT, (engine.visibilityBits[localClientNum] & mask) != 0 ? 1 : 0);
    }

    // t6mp 008ba7f0 / 008ba5c0: Team(field) uses cg.clientNum's valid clientinfo, then the
    // server-command score array (+0x6885c), not snapshot MatchState scores.
    static void Team(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        var cg = LuiCodEngine.Current.cgArray ?? throw new T6.Content.Hks.HksTrapException(0x008ba7f0, "Team: cgArray is NULL");
        var ci = cg.clientinfo[cg.clientNum];
        int team = ci.infoValid ? ci.team : 0;
        if (op.dataType != VAL_STRING)
        {
            Print(" Must use a string as the name of a team parameter\n");
            lui_t0_expr_push_string(stack, LuiCStr.Copy(""u8));
            return;
        }
        if (I_stricmp(op.@string.Bytes, "score"u8) == 0)
            lui_t0_expr_push(stack, VAL_INT, cg.serverTeamScores[team]);
        else if (I_stricmp(op.@string.Bytes, "index"u8) == 0)
            lui_t0_expr_push(stack, VAL_INT, team);
        else if (I_stricmp(op.@string.Bytes, "name"u8) == 0)
            lui_t0_expr_push_string(stack, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(
                team switch { 0 => "TEAM_FREE", 1 => "TEAM_ALLIES", 2 => "TEAM_AXIS", 3 => "TEAM_THREE", 4 => "TEAM_FOUR",
                    5 => "TEAM_FIVE", 6 => "TEAM_SIX", 7 => "TEAM_SEVEN", 8 => "TEAM_EIGHT", 9 => "TEAM_SPECTATOR",
                    _ => throw new T6.Content.Hks.HksTrapException(0x0044dc00, "Team: invalid team name table index") })));
        else if (I_stricmp(op.@string.Bytes, "ffaname"u8) == 0)
            lui_t0_expr_push_string(stack, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(
                ci.ffaTeam switch { 0 => "TEAM_SPECTATOR", 1 => "TEAM_AXIS", 2 => "TEAM_ALLIES", 3 => "TEAM_THREE", _ => "" })));
        else if (I_stricmp(op.@string.Bytes, "hasmeat"u8) == 0)
            throw new T6.Content.Hks.HksTrapException(0x008ba6db, "Team(hasmeat): cg.teamHasMeat snapshot source is not ported");
        else
        {
            Print($"Unknown team field '{System.Text.Encoding.Latin1.GetString(op.@string.Bytes)}'\n");
            lui_t0_expr_push(stack, VAL_INT, 0);
        }
    }

    static readonly LUI_CoD_ExpressionFunction s_Team = Team;
    static readonly LUI_CoD_ExpressionFunction s_GametypeName = GametypeName;
    static readonly LUI_CoD_ExpressionFunction s_GametypeDescription = GametypeDescription;
    static readonly LUI_CoD_ExpressionFunction s_IsDemoClipPlaying = IsDemoClipPlaying;
    static readonly LUI_CoD_ExpressionFunction s_IsSubUser = IsSubUser;

    static readonly LUI_CoD_ExpressionFunction s_IsVisibilityBitSet = IsVisibilityBitSet;

    public static LUI_CoD_ExpressionFunction? LUI_CoD_Hud_ExpressionFunction(int index) => index switch
    {
        26 + 0x18 => s_Team,
        59 + 0x18 => s_GametypeName,
        61 + 0x18 => s_GametypeDescription,
        175 + 0x18 => s_IsDemoClipPlaying,
        425 + 0x18 => s_IsSubUser,
        71 + 0x18 => s_IsVisibilityBitSet,                         // IsVisibilityBitSet            008bab60
        _ => null,
    };
}
