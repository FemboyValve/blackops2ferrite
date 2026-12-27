using System.Globalization;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// The frontend friends list (CoD.FriendsList / CoD.FriendsListPopup of ui/t6/unifiedfriends.lua; the "Friends" button of the MP / ZM main lobby).
//
// Retail (recomp Game/Client/src/PC/lui_cod_pc/lui_cod_player_count_client.cpp, Engine/src/Online/live_friends_pc.cpp / live_friends.cpp,
// source_part138.cpp XFriendStatus) [recomp-unproven, matches the t6mp binding 0093bc60 .. 0094bc80 notes there]:
//   * the Lua opens the list with Engine.Exec(controller, "updateInfoForInGameList") (t6mp 004b4200 -> Live_UpdateInfoForInGameList_f 007f3950 ->
//     Friends_Update 007d6db0: the Steam friends -> s_friendsGlob, then the unified list), then Engine.GetPlayerCount(controller, 0) and one
//     Engine.GetPlayerInfoByIndex(controller, i, 0) per row (list 0 = CoD.playerListType.friend);
//   * the unified list is sorted by FriendsUnified_SortList (007d6710): by status (an in-title friend, status 7, before an online one, 4, before an
//     offline one, 8: SortStatusFriendsUnifiedFunc), then case-insensitively by name inside one status (SortABCFriendsUnifiedFunc, I_strnicmp);
//   * XFriendStatus (007d6830): persona state 0 -> 8 (offline); 1..4 -> 4 (online); online and playing this title -> 4|2 (|1) = 7;
//   * the status line (0084a140 / Friend_UpdatePresenceString 007d69b0): MENU_ONLINE / MENU_OFFLINE; an in-title friend shows the record's presence text;
//   * the lists: 1 recent players, 6 pending invites, 3 Steam friends (the raw store), 4 / 8 empty, 5 elite clan and 9 league friends (no data here).
//
// NOT RETAIL: the friends come from IT6Online.QueryFriends (the engine's Social API), cached by Party.Private.cs; retail copies names into 16 byte
// buffers (15 characters), the port keeps the whole persona name; the rank / prestige / emblem of a friend come from Demonware profile reads
// (read-only is allowed, but the port has no remote profile cache): the retail cache-miss values are used (rank "0", prestige 0).
// ============================================================================
/// <summary>One row of a frontend player list.</summary>
internal readonly record struct T6PlayerListRow(ulong Xuid, string Name, int Status, string Presence, bool Joinable);

internal static partial class LuiCodParty
{
    // CoD.playerListType (ui/t6/codbase.lua): friend 0, recentPlayer 1, party 2, platform 3, facebook 4, elite 5, gameInvites 6, clan 7, friendRequest 8,
    // leagueFriend 9.
    internal const int PlayerListFriend = 0, PlayerListRecent = 1, PlayerListPlatform = 3, PlayerListInvites = 6;

    const int FriendStatusInTitle = 7, FriendStatusOnline = 4, FriendStatusOffline = 8;

    static IReadOnlyList<T6OnlineFriend>? s_sortedFor;
    static List<T6PlayerListRow> s_sorted = [];
    static int s_lastLoggedCount = -1;

    /// <summary>XFriendStatus (007d6830) of a platform friend.</summary>
    internal static int FriendStatusOf(T6OnlineFriend friend) =>
        !friend.IsOnline ? FriendStatusOffline : friend.IsPlayingThisProduct ? FriendStatusInTitle : FriendStatusOnline;

    /// <summary>The status line of a row (0084a140): the presence text of an in-title friend (Friend_UpdatePresenceString: MENU_ONLINE), MENU_ONLINE, MENU_OFFLINE.</summary>
    static string FriendStatusLine(T6OnlineFriend friend)
    {
        if (!friend.IsOnline)
            return Translate("MENU_OFFLINE");
        if (friend.IsPlayingThisProduct && friend.Presence.Length != 0)
            return friend.Presence;
        return Translate("MENU_ONLINE");
    }

    static string Translate(string reference) => System.Text.Encoding.UTF8.GetString(LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(reference))).Bytes);

    /// <summary>Retail copies a friend name into a 16 byte buffer (15 bytes of text, XFriendToFriendInfo 007d6920 / I_strncpyz): cut at 15 UTF-8 bytes on a character boundary.</summary>
    static string TruncateName(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        if (bytes.Length <= 15)
            return name;
        int end = 15;
        while (end > 0 && (bytes[end] & 0xC0) == 0x80)
            --end;
        return System.Text.Encoding.UTF8.GetString(bytes, 0, end);
    }

    static int StatusOrder(int status) => (status & 2) != 0 ? 0 : (status & 4) != 0 ? 1 : 2;

    /// <summary>The unified friends list sorted as FriendsUnified_SortList (007d6710): status, then name (case-insensitive).</summary>
    internal static IReadOnlyList<T6PlayerListRow> PlayerList_Friends()
    {
        var source = PartyPrivate_Friends();
        if (!ReferenceEquals(source, s_sortedFor))
        {
            s_sortedFor = source;
            var rows = new List<T6PlayerListRow>(source.Count);
            foreach (var friend in source)
                rows.Add(new T6PlayerListRow(T6PartyDatagram.XuidOf(friend.Id), TruncateName(friend.DisplayName), FriendStatusOf(friend), FriendStatusLine(friend), friend.IsJoinable));
            rows.Sort((a, b) =>
            {
                int byStatus = StatusOrder(a.Status).CompareTo(StatusOrder(b.Status));
                return byStatus != 0 ? byStatus : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            s_sorted = rows;
        }
        return s_sorted;
    }

    /// <summary>List 6: the invites received and not yet accepted (the 10 slots of s_InvitesGlob), newest last.</summary>
    internal static IReadOnlyList<T6PlayerListRow> PlayerList_Invites()
    {
        var rows = new List<T6PlayerListRow>();
        foreach (var invite in PP.Received)
        {
            if (invite.From is not { } from)
                continue;
            ulong xuid = T6PartyDatagram.XuidOf(from);
            T6OnlineFriend? friend = PartyPrivate_FindFriend(xuid);
            rows.Add(new T6PlayerListRow(xuid, friend?.DisplayName ?? Translate("CGAME_UNKNOWN"), FriendStatusInTitle, Translate("MENU_ONLINE"), true));
        }
        return rows;
    }

    /// <summary>The rows of a list type; null for a type this client has no data for (Engine.GetPlayerCount answers 0 for those).</summary>
    internal static IReadOnlyList<T6PlayerListRow>? PlayerList_Rows(int listType) => listType switch
    {
        PlayerListFriend or PlayerListPlatform => PlayerList_Friends(),
        PlayerListInvites => PlayerList_Invites(),
        _ => null,
    };

    /// <summary>INFO log when a friends list is read for the menu (the count changes or the menu is reopened by updateInfoForInGameList).</summary>
    internal static void PlayerList_LogCount(int listType, int count)
    {
        if (listType != PlayerListFriend || count == s_lastLoggedCount)
            return;
        s_lastLoggedCount = count;
        var friends = PartyPrivate_Friends();
        int online = friends.Count(f => f.IsOnline);
        LuiCodSeam.Print($"INFO friends list: {count} friends ({online} online, {friends.Count(f => f.IsJoinable)} joinable)\n");
    }

    /// <summary>updateInfoForInGameList (t6mp 004b4200; recomp Live_UpdateInfoForInGameList_f 007f3950 = Friends_Update(controller 0)): the friends are fetched again.</summary>
    static void PartyPrivate_UpdateInfoForInGameList()
    {
        PP.FriendsDirty = true;
        s_friendsUpdateRequested = true;
        s_sortedFor = null;
        s_lastLoggedCount = -1;
        var friends = PartyPrivate_Friends();
        LuiCodSeam.Print($"INFO friends list opened: {friends.Count} friends cached, refreshing\n");
    }

    /// <summary>The platform friend of an xuid (for the rows' xuid text lookups).</summary>
    internal static bool PlayerList_IsFriend(ulong xuid) => xuid != 0 && PartyPrivate_FindFriend(xuid) != null;

    /// <summary>UIExpression IsPlayerInvitable (006e9590): not ourselves, our party is not closed to invites.</summary>
    internal static bool PlayerList_IsInvitable(ulong xuid, ulong self)
    {
        if (xuid == 0 || xuid == self)
            return false;
        var session = PartyPrivate_CurrentSession();
        return session == null || session.Privacy != T6SessionPrivacy.Closed;
    }

    internal static void PlayerList_LogAction(string action, ulong xuid) =>
        LuiCodSeam.Print($"INFO friends list: {action} {xuid.ToString(CultureInfo.InvariantCulture)}\n");
}

internal static partial class LuiCodParty
{
    static bool s_friendsUpdateRequested;

    /// <summary>
    /// The end of Friends_Update (007d6db0 -> 0084ace0 tail): the LUI event "friends_updated" {controller = 0} on the controller's root, which the open
    /// friends list handles by rebuilding its rows (ui/t6/unifiedfriends.lua "friends_updated"). Fired when a fetch finishes after updateInfoForInGameList
    /// or when the friends changed. Retail fires it on every Friends_Update; the port's 15 s background refresh fires it only on a change (no event spam).
    /// </summary>
    static void PlayerList_FriendsRefreshed(IReadOnlyList<T6OnlineFriend> before, IReadOnlyList<T6OnlineFriend> after)
    {
        bool changed = before.Count != after.Count;
        for (int i = 0; !changed && i < after.Count; ++i)
            changed = before[i] != after[i];
        if (!changed && !s_friendsUpdateRequested)
            return;
        s_friendsUpdateRequested = false;
        uint L = Lui.Lui.LUI_luaVM;
        if (L == 0)
            return;
        if (Lui.Lui.LUI_BeginEvent(Lui.Lui.CStr(LuiCod.LUI_CoD_GetRootNameForController(0)), "friends_updated"u8, L) != 0)
        {
            Lui.Lui.LUI_SetTableInt("controller"u8, 0, L);
            Lui.Lui.LUI_EndEvent(L);
        }
        LuiCodSeam.Print($"INFO friends list: friends_updated, {after.Count} friends\n");
    }
}

internal static partial class LuiCodParty
{
    // ---- the rich presence the game publishes (what other players' friends lists show as the status) ------------------------------------------
    // Retail keeps a presence code (s_presenceData.presence, the "playlist/%d" strings, t6mp 006fc740 sets / clears the Steam rich-presence slot, recomp
    // lui_cod_party_awake_mp.cpp:776) and shows the friend's text through 0084dfc0; the recomp does not reconstruct those texts. NOT RETAIL: the port publishes
    // a plain status: "Main Menu", "In Lobby", or "Playing <gametype> on <map>" from ui_gametype / ui_mapname while a map runs. The join token is
    // published separately by T6PartySessions.RefreshPresence (joinplayersessionbyxuid reads it back through the friends list).
    static IT6Online? s_presenceOnline;
    static string s_presenceText = "";
    static int s_presenceCheckedAt = -100000;

    static string DvarText(string name)
    {
        uint dvar = LuiCodSeam.LUI_CoD_Seam_DvarFindVar(LuiCStr.Copy(System.Text.Encoding.ASCII.GetBytes(name)));
        if (dvar == 0)
            return "";
        var text = LuiCodSeam.LUI_CoD_MPSeam_DvarGetString(dvar);
        return text.IsNull ? "" : System.Text.Encoding.UTF8.GetString(text.Bytes);
    }

    /// <summary>A localized name when the reference translates, else the plain code.</summary>
    static string TryLocalize(string reference, string fallback)
    {
        string text = Translate(reference);
        return text.Length == 0 || text == reference || text.Contains("UNLOCALIZED", StringComparison.Ordinal) ? fallback : text;
    }

    static string PlayerList_PresenceText()
    {
        if ((E.clientUIActiveFlags >> 5 & 1) != 0)
        {
            string map = DvarText("ui_mapname"), mode = DvarText("ui_gametype");
            if (map.Length != 0)
            {
                string mapName = TryLocalize("MPUI_" + map.ToUpperInvariant(), map);
                string modeName = mode.Length == 0 ? "" : TryLocalize("MPUI_" + mode.ToUpperInvariant(), mode);
                return modeName.Length == 0 ? $"Playing on {mapName}" : $"Playing {modeName} on {mapName}";
            }
            return "Playing";
        }
        return Party_IsRunningInParty(g_lobbyData) || Party_GetRunningInParty_desc() != 0 ? "In Lobby" : "Main Menu";
    }

    /// <summary>Publishes the rich-presence status when it changed (checked at most every 2 s; called by the Live frame).</summary>
    internal static void PlayerList_PublishPresence(IT6Online online)
    {
        int now = PNow();
        if (ReferenceEquals(online, s_presenceOnline) && now - s_presenceCheckedAt < 2000)
            return;
        s_presenceCheckedAt = now;
        string text = PlayerList_PresenceText();
        if (ReferenceEquals(online, s_presenceOnline) && text == s_presenceText)
            return;
        s_presenceOnline = online;
        s_presenceText = text;
        online.SetPresence(text);
        LuiCodSeam.Print($"INFO rich presence: \"{text}\"\n");
    }
}
