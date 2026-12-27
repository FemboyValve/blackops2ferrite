using System.Globalization;
using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// O5: the friends Lua functions (ui_mp/t6 friends / lobby screens), over the platform's friends (IT6Online.QueryFriends, cached by
// LuiCodParty.PartyPrivate_Friends). They replace the "no friends" stand-ins of LuiCodFunctions.Online.cs.
//
//   t6mp 0097fbb0 Engine.GetJoinableFriendsOfAllLocalPlayers, 0097fbd0 Engine.GetBusyFriendsOfAllLocalPlayers, 0097fbf0
//   Engine.GetTitleFriendsOfAllLocalPlayers, 0097fc10 Engine.IsPlayerJoinable(xuid)   [t6mp-data: names / addresses of the registration table]
//
// Evidence C: the t6mp bodies and the Lua scripts' reading of the rows are not read (the .text is encrypted). NOT RETAIL / [I]:
//   * the classes: joinable = online, in this product and offering a join (its published "+connect_lobby" text); busy = in this product but
//     not offering one; title = every friend online in this product;
//   * the table is an array of rows {xuid = "<decimal>", name, presence, isOnline, isJoinable}; the xuid is a string (a Lua number holds 53 bits,
//     a Steam id needs 64);
//   * "of all local players": the port has one local player.
// TODO(retail row): when the front end's Lua source for the friends list is available, match its field names (the dump of the first call shows
// which field it reads: Engine.* census proxies).
// ============================================================================
internal static partial class LuiCodFunctions
{
    static int PushFriendsTable(uint L, IEnumerable<T6OnlineFriend> friends)
    {
        hks_createtable(L, 0, 0);
        int index = 0;
        foreach (var friend in friends)
        {
            L_push(L, HksObject.Number(++index));
            hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableString("xuid"u8, Encoding.Latin1.GetBytes(T6PartyDatagram.XuidOf(friend.Id).ToString(CultureInfo.InvariantCulture)), L);
            Lui.Lui.LUI_SetTableString("name"u8, Encoding.UTF8.GetBytes(friend.DisplayName), L);
            Lui.Lui.LUI_SetTableString("presence"u8, Encoding.UTF8.GetBytes(friend.Presence), L);
            Lui.Lui.LUI_SetTableBool("isOnline"u8, friend.IsOnline, L);
            Lui.Lui.LUI_SetTableBool("isJoinable"u8, friend.IsJoinable, L);
            hks_settable_idx(L, -3);
        }
        return 1;
    }

    [LuiCodFunction(0x0097fbb0)]
    public static int LUI_CoD_LuaCall_GetJoinableFriendsOfAllLocalPlayers(uint L) =>
        PushFriendsTable(L, LuiCodParty.PartyPrivate_JoinableFriends(LuiCodParty.PartyPrivate_Friends()));

    [LuiCodFunction(0x0097fbd0)]
    public static int LUI_CoD_LuaCall_GetBusyFriendsOfAllLocalPlayers(uint L) =>
        PushFriendsTable(L, LuiCodParty.PartyPrivate_BusyFriends(LuiCodParty.PartyPrivate_Friends()));

    [LuiCodFunction(0x0097fbf0)]
    public static int LUI_CoD_LuaCall_GetTitleFriendsOfAllLocalPlayers(uint L) =>
        PushFriendsTable(L, LuiCodParty.PartyPrivate_TitleFriends(LuiCodParty.PartyPrivate_Friends()));

    // Engine.IsPlayerJoinable(controller, xuid): the retail Lua callers (joinablelist AddMemberRow, the lobby player rows, the friends
    // overview) pass (controller, xuid) and read the answer as `result.isJoinable` (a table, never a boolean: indexing a boolean raises
    // "attempt to index a boolean value"). The xuid is a string (the rows' form) or a number.
    [LuiCodFunction(0x0097fc10)]
    public static int LUI_CoD_LuaCall_IsPlayerJoinable(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 2);
        bool joinable = !text.IsNull && ulong.TryParse(text.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong xuid) &&
                        LuiCodParty.PartyPrivate_IsPlayerJoinable(xuid);
        hks_createtable(L, 0, 0);
        Lui.Lui.LUI_SetTableBool("isJoinable"u8, joinable, L);
        return 1;
    }
}
