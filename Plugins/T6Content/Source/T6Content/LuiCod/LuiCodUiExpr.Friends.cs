using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// The menu expressions of the friends list rows (ui/t6/menus/friendpopup.lua, unifiedfriends.lua, codbase.lua canInviteToGame / canJoinSession),
// over the platform friends (Party.FriendsList.cs). Recomp bodies [recomp-unproven]: IsFriendFromXuid (source_part75.cpp:527, 006e9?),
// IsPlayerInvitable (006e9590), IsPlayerJoinable (006e9350), GetRankByXUID (006ea2d0), GetPrestigeByXUID (006ea370).
//
// NOT RETAIL: GetRankByXUID / GetPrestigeByXUID read the rank and prestige of a PARTY MEMBER with that xuid in retail (0 otherwise); the port answers 0
// (a friend's profile is a Demonware read the port does not have). HasFriends / FriendsOnline have no recomp body: the count of the platform friends
// / of those online.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    static ulong FriendOperandXuid(LUI_CoD_OperandStack stack)
    {
        GetOperand(stack, out var op, out _, wantAddress: false);
        return (ulong)CRuntime.Atoi64(GetSourceString(op).Bytes);
    }

    // IsFriendFromXuid: Friends_GetByID(controller, xuid) -> INT 0 / 1.
    static void IsFriendFromXUID(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodParty.PlayerList_IsFriend(FriendOperandXuid(stack)) ? 1 : 0);

    // IsPlayerInvitable: not ourselves, not already in the session, our party not closed.
    static void IsPlayerInvitable(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        ulong xuid = FriendOperandXuid(stack);
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        ulong self = Live_IsUserSignedIn_desc(controller) ? LuiCodParty.Live_UserGetXuid_desc(controller) : 0;
        lui_t0_expr_push(stack, VAL_INT, LuiCodParty.PlayerList_IsInvitable(xuid, self) ? 1 : 0);
    }

    // IsPlayerJoinable: the friend is in this title (status bit 1) and not ourselves.
    static void IsPlayerJoinableExpr(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        ulong xuid = FriendOperandXuid(stack);
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        ulong self = Live_IsUserSignedIn_desc(controller) ? LuiCodParty.Live_UserGetXuid_desc(controller) : 0;
        bool joinable = xuid != 0 && xuid != self && LuiCodParty.PartyPrivate_IsPlayerJoinable(xuid);
        lui_t0_expr_push(stack, VAL_INT, joinable ? 1 : 0);
    }

    static void RankOfXuidZero(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        _ = FriendOperandXuid(stack);
        lui_t0_expr_push(stack, VAL_INT, 0);
    }

    static void HasFriends(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodParty.PlayerList_Friends().Count > 0 ? 1 : 0);

    static void FriendsOnline(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodParty.PlayerList_Friends().Count(r => (r.Status & 4) != 0));

    internal static readonly LUI_CoD_ExpressionFunction s_IsFriendFromXUID = IsFriendFromXUID;
    internal static readonly LUI_CoD_ExpressionFunction s_IsPlayerInvitable = IsPlayerInvitable;
    internal static readonly LUI_CoD_ExpressionFunction s_IsPlayerJoinableExpr = IsPlayerJoinableExpr;
    internal static readonly LUI_CoD_ExpressionFunction s_RankOfXuidZero = RankOfXuidZero;
    internal static readonly LUI_CoD_ExpressionFunction s_HasFriends = HasFriends;
    internal static readonly LUI_CoD_ExpressionFunction s_FriendsOnline = FriendsOnline;
}
