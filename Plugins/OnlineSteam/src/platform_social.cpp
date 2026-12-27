// Presence and Social of the STEAM platform (rich presence, friends, overlay dialogs, played-with marks).
#include "steam_platform.hpp"

#include <cstdlib>

namespace online_steam
{
namespace
{
constexpr uint32_t kMaxRichPresenceKeyBytes = 64 - 1;    // k_cchMaxRichPresenceKeyLength includes the terminator
constexpr uint32_t kMaxRichPresenceValueBytes = 256 - 1; // k_cchMaxRichPresenceValueLength includes the terminator
constexpr uint32_t kMaxRichPresenceKeys = 30;            // k_cchMaxRichPresenceKeys; "status", "steam_display" and "connect" count
constexpr uint32_t kReservedRichPresenceKeys = 3;
} // namespace

uint32_t SteamPlatform::pres_set_presence(FerriteOnlineRequestId, FerriteOnlineLocalUser user, const FerriteOnlinePresenceUpdate* update)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (update == nullptr || update->struct_size < sizeof(FerriteOnlinePresenceUpdate)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (update->status_token.size > kMaxRichPresenceValueBytes) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (update->key_value_count > kMaxRichPresenceKeys - kReservedRichPresenceKeys) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (update->key_value_count != 0 && (update->keys == nullptr || update->values == nullptr)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (update->token_arg_count != 0) return FERRITE_ONLINE_NOT_SUPPORTED; // localized token arguments need a Steam loc file (no LOCALIZED_PRESENCE)
    for (uint32_t i = 0; i < update->key_value_count; ++i)
        if (update->keys[i].size == 0 || update->keys[i].size > kMaxRichPresenceKeyBytes || update->values[i].size > kMaxRichPresenceValueBytes)
            return FERRITE_ONLINE_INVALID_ARGUMENT;

    const std::string status = to_string(update->status_token);
    if (!status.empty())
    {
        S().SteamAPI_ISteamFriends_SetRichPresence(friends_if_, "status", status.c_str());
        if (status[0] == '#') S().SteamAPI_ISteamFriends_SetRichPresence(friends_if_, "steam_display", status.c_str());
    }
    for (uint32_t i = 0; i < update->key_value_count; ++i)
    {
        const std::string key = to_string(update->keys[i]);
        const std::string value = to_string(update->values[i]);
        S().SteamAPI_ISteamFriends_SetRichPresence(friends_if_, key.c_str(), value.empty() ? nullptr : value.c_str());
    }
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::pres_set_join_info(FerriteOnlineLocalUser user, FerriteOnlineStr connect)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (connect.size > kMaxRichPresenceValueBytes) return FERRITE_ONLINE_INVALID_ARGUMENT;
    // Steam hands this string to a joining friend's game as "+connect <string>" (so it should not contain spaces) and as
    // GameRichPresenceJoinRequested_t when that game is already running. An empty string removes the key.
    const std::string value = to_string(connect);
    S().SteamAPI_ISteamFriends_SetRichPresence(friends_if_, "connect", value.empty() ? nullptr : value.c_str());
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::pres_clear(FerriteOnlineLocalUser user)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    S().SteamAPI_ISteamFriends_ClearRichPresence(friends_if_);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::soc_query_friends(FerriteOnlineRequestId request, FerriteOnlineLocalUser user)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    struct Entry { uint64_t id; std::string name; bool online; bool playing; std::string status; std::string join; };
    std::vector<Entry> entries;
    const int flags = k_EFriendFlagImmediate;
    const int count = S().SteamAPI_ISteamFriends_GetFriendCount(friends_if_, flags);
    for (int i = 0; i < count; ++i)
    {
        const uint64_t steam = S().SteamAPI_ISteamFriends_GetFriendByIndex(friends_if_, i, flags);
        if (steam == 0) continue;
        Entry entry;
        entry.id = steam;
        const char* name = S().SteamAPI_ISteamFriends_GetFriendPersonaName(friends_if_, steam);
        entry.name = name != nullptr ? name : "";
        entry.online = S().SteamAPI_ISteamFriends_GetFriendPersonaState(friends_if_, steam) != k_EPersonaStateOffline;
        FriendGameInfo_t game;
        std::memset(&game, 0, sizeof(game));
        entry.playing = S().SteamAPI_ISteamFriends_GetFriendGamePlayed(friends_if_, steam, &game) &&
            static_cast<int64_t>(game.m_gameID.ToUint64() & 0xFFFFFFull) == app_id_;
        // The friend's rich presence of this title: "status" (display text) and "connect" (the join token set_join_info published).
        if (entry.playing)
        {
            const char* status = S().SteamAPI_ISteamFriends_GetFriendRichPresence(friends_if_, steam, "status");
            const char* connect = S().SteamAPI_ISteamFriends_GetFriendRichPresence(friends_if_, steam, "connect");
            entry.status = status != nullptr ? status : "";
            entry.join = connect != nullptr ? connect : "";
        }
        entries.push_back(std::move(entry));
    }
    const FerriteOnlineContext context_id = ctx->id;
    defer([this, request, context_id, entries = std::move(entries)]() {
        PayloadBuilder pb;
        const uint32_t head = pb.reserve_struct<FerriteOnlineFriendsPayload>();
        const uint32_t n = static_cast<uint32_t>(entries.size());
        const uint32_t array_at = pb.reserve_array<FerriteOnlineFriend>(n);
        const uint32_t details_at = pb.reserve_array<FerriteOnlineFriendDetail>(n);
        for (uint32_t i = 0; i < n; ++i)
        {
            FerriteOnlineFriend f;
            std::memset(&f, 0, sizeof(f));
            const FerriteOnlineUserId id = user_id_for(entries[i].id);
            f.id = pb.add_struct(&id, sizeof(id));
            f.display_name = pb.add_string(entries[i].name);
            f.online = entries[i].online ? 1u : 0u;
            f.playing_this_game = entries[i].playing ? 1u : 0u;
            pb.write_element(array_at, i, f);
            FerriteOnlineFriendDetail detail;
            std::memset(&detail, 0, sizeof(detail));
            detail.status = pb.add_string(entries[i].status);
            detail.join_info = pb.add_string(entries[i].join);
            pb.write_element(details_at, i, detail);
        }
        FerriteOnlineFriendsPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.friends = n != 0 ? FerriteOnlineSpan{array_at, static_cast<uint32_t>(n * sizeof(FerriteOnlineFriend))} : FerriteOnlineSpan{0, 0};
        payload.details = n != 0 ? FerriteOnlineSpan{details_at, static_cast<uint32_t>(n * sizeof(FerriteOnlineFriendDetail))} : FerriteOnlineSpan{0, 0};
        pb.write(head, payload);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}

uint32_t SteamPlatform::soc_show_invite_ui(FerriteOnlineLocalUser user, const FerriteOnlineSessionId* session)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_FOUND;
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobby_by_id(lobby) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    S().SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(friends_if_, lobby);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::soc_send_invite(FerriteOnlineRequestId, FerriteOnlineLocalUser user, const FerriteOnlineSessionId* session, const FerriteOnlineUserId* target)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_FOUND;
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby) || target == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobby_by_id(lobby) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const uint64_t steam = steam_id_of(*target);
    if (steam == 0 || target->platform != platform_index_) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return S().SteamAPI_ISteamMatchmaking_InviteUserToLobby(matchmaking_if_, lobby, steam) ? FERRITE_ONLINE_OK : FERRITE_ONLINE_NETWORK_ERROR;
}

uint32_t SteamPlatform::soc_show_profile_ui(FerriteOnlineLocalUser user, const FerriteOnlineUserId* target)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_FOUND;
    if (target == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const uint64_t steam = steam_id_of(*target);
    if (steam == 0 || target->platform != platform_index_) return FERRITE_ONLINE_INVALID_ARGUMENT;
    S().SteamAPI_ISteamFriends_ActivateGameOverlayToUser(friends_if_, "steamid", steam);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::soc_show_store_ui(FerriteOnlineLocalUser user, FerriteOnlineStr product)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_FOUND;
    // product: a Steam app id in decimal; empty means this game's own store page.
    int64_t app = app_id_;
    const std::string text = to_string(product);
    if (!text.empty())
    {
        for (const char c : text)
            if (c < '0' || c > '9') return FERRITE_ONLINE_INVALID_ARGUMENT;
        app = static_cast<int64_t>(std::strtoll(text.c_str(), nullptr, 10));
    }
    if (app <= 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    S().SteamAPI_ISteamFriends_ActivateGameOverlayToStore(friends_if_, static_cast<AppId_t>(app), k_EOverlayToStoreFlag_None);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::soc_register_recent_players(FerriteOnlineLocalUser user, const FerriteOnlineUserId* players, uint32_t count)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_FOUND;
    if (players == nullptr && count != 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < count; ++i)
    {
        const uint64_t steam = steam_id_of(players[i]);
        if (steam != 0) S().SteamAPI_ISteamFriends_SetPlayedWith(friends_if_, steam);
    }
    return FERRITE_ONLINE_OK;
}

void SteamPlatform::on_persona_state_change(const uint8_t* data, int)
{
    PersonaStateChange_t change;
    std::memcpy(&change, data, sizeof(change));
    if (client_.id == 0) return;
    if (change.m_ulSteamID == local_steam_id(client_))
    {
        if (change.m_nChangeFlags & k_EPersonaChangeName) post_local_user_state(client_, FERRITE_ONLINE_EVENT_DISPLAY_NAME_CHANGED);
        return;
    }
    if (change.m_nChangeFlags & k_EPersonaChangeRelationshipChanged) post_local_user_state(client_, FERRITE_ONLINE_EVENT_BLOCK_LIST_CHANGED);
    const int relevant = k_EPersonaChangeName | k_EPersonaChangeStatus | k_EPersonaChangeComeOnline | k_EPersonaChangeGoneOffline |
        k_EPersonaChangeGamePlayed | k_EPersonaChangeRelationshipChanged;
    if (change.m_nChangeFlags & relevant) friends_dirty_ = true; // posted at most once a second by pump
}
} // namespace online_steam
