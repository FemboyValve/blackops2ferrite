// Sessions of the STEAM platform: a Party and a Match are both Steam lobbies.
//
// Lobby data layout (all keys <= 255 bytes, values <= 8192 bytes; the whole lobby metadata shares one 8192 byte budget):
//   ferrite_kind        "party" | "match"
//   ferrite_bucket      the session bucket (searched with a string filter)
//   ferrite_inprogress  "1" | "0"
//   ferrite_game_host   "<P|S|I>|<steam id or ipv4>|<port>|<purpose>"   (P platform peer, S platform server, I ip:port)
//   a.<key>             a session attribute, type-prefixed value: "s:text" "i:123" "d:1.5" "b:1"
//   n.<key>             plain decimal twin of an INT64 (in int range) or BOOL attribute, for numeric lobby list filters
// Member data (SetLobbyMemberData): m.<key> as above and ferrite_mkeys = comma separated list of the member's keys.
//
// Visibility mapping (the semantics isteammatchmaking.h documents for ELobbyType):
//   invite_only                          -> Private
//   advertised_in_search + friends       -> Public
//   friends only                         -> FriendsOnly
//   advertised in search, not to friends -> Invisible (found by search, not shown to friends)
//   nothing                              -> Private
#include "steam_platform.hpp"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <limits>

namespace online_steam
{
namespace
{
ELobbyType lobby_type_for(const FerriteOnlineSessionVisibility& v)
{
    if (v.invite_only) return k_ELobbyTypePrivate;
    if (v.advertised_in_search && v.visible_to_friends) return k_ELobbyTypePublic;
    if (v.visible_to_friends) return k_ELobbyTypeFriendsOnly;
    if (v.advertised_in_search) return k_ELobbyTypeInvisible;
    return k_ELobbyTypePrivate;
}

bool decode_value(const std::string& encoded, uint32_t& type, std::string& text, int64_t& integer, double& real)
{
    if (encoded.size() < 2 || encoded[1] != ':') return false;
    const std::string body = encoded.substr(2);
    switch (encoded[0])
    {
    case 's': type = FERRITE_ONLINE_ATTRIBUTE_STRING; text = body; return true;
    case 'i': type = FERRITE_ONLINE_ATTRIBUTE_INT64; integer = std::strtoll(body.c_str(), nullptr, 10); return true;
    case 'd': type = FERRITE_ONLINE_ATTRIBUTE_DOUBLE; real = std::strtod(body.c_str(), nullptr); return true;
    case 'b': type = FERRITE_ONLINE_ATTRIBUTE_BOOL; integer = (body == "1") ? 1 : 0; return true;
    default: return false;
    }
}

// "<P|S|I>|<id or ip>|<port>|<purpose>"; empty when the endpoint cannot be stored in a lobby.
std::string encode_game_host(const FerriteOnlineEndpoint& e, uint16_t platform, bool& unsupported)
{
    unsupported = false;
    switch (e.kind)
    {
    case FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER:
    case FERRITE_ONLINE_ENDPOINT_PLATFORM_SERVER:
    {
        const uint64_t steam = steam_id_of(e.id);
        if (steam == 0 || e.id.platform != platform) { unsupported = true; return std::string(); }
        char purpose[34];
        std::memcpy(purpose, e.purpose, 33);
        purpose[33] = '\0';
        return std::string(e.kind == FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER ? "P|" : "S|") + std::to_string(steam) + "|0|" + purpose;
    }
    case FERRITE_ONLINE_ENDPOINT_IP_PORT:
    {
        if (e.ip_family != 4) { unsupported = true; return std::string(); } // lobbies carry an IPv4 game server address only
        char ip[32];
        std::snprintf(ip, sizeof(ip), "%u.%u.%u.%u", e.ip[0], e.ip[1], e.ip[2], e.ip[3]);
        return std::string("I|") + ip + "|" + std::to_string(e.port) + "|";
    }
    default:
        return std::string();
    }
}

bool decode_game_host(const std::string& text, uint16_t platform, FerriteOnlineEndpoint& out)
{
    std::memset(&out, 0, sizeof(out));
    out.struct_size = sizeof(out);
    if (text.size() < 4 || text[1] != '|') return false;
    const size_t second = text.find('|', 2);
    if (second == std::string::npos) return false;
    const size_t third = text.find('|', second + 1);
    if (third == std::string::npos) return false;
    const std::string field = text.substr(2, second - 2);
    const std::string port = text.substr(second + 1, third - second - 1);
    const std::string purpose = text.substr(third + 1);
    if (text[0] == 'P' || text[0] == 'S')
    {
        const uint64_t steam = std::strtoull(field.c_str(), nullptr, 10);
        if (steam == 0) return false;
        out.kind = text[0] == 'P' ? FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER : FERRITE_ONLINE_ENDPOINT_PLATFORM_SERVER;
        out.id = make_user_id(platform, steam);
        std::strncpy(out.purpose, purpose.c_str(), 32);
        return true;
    }
    if (text[0] == 'I')
    {
        unsigned a = 0, b = 0, c = 0, d = 0;
        if (std::sscanf(field.c_str(), "%u.%u.%u.%u", &a, &b, &c, &d) != 4) return false;
        out.kind = FERRITE_ONLINE_ENDPOINT_IP_PORT;
        out.ip[0] = static_cast<uint8_t>(a);
        out.ip[1] = static_cast<uint8_t>(b);
        out.ip[2] = static_cast<uint8_t>(c);
        out.ip[3] = static_cast<uint8_t>(d);
        out.ip_family = 4;
        out.port = static_cast<uint16_t>(std::strtoul(port.c_str(), nullptr, 10));
        return true;
    }
    return false;
}

ELobbyComparison comparison_for(uint32_t compare, bool& ok)
{
    ok = true;
    switch (compare)
    {
    case FERRITE_ONLINE_COMPARE_EQ: return k_ELobbyComparisonEqual;
    case FERRITE_ONLINE_COMPARE_NE: return k_ELobbyComparisonNotEqual;
    case FERRITE_ONLINE_COMPARE_LT: return k_ELobbyComparisonLessThan;
    case FERRITE_ONLINE_COMPARE_LE: return k_ELobbyComparisonEqualToOrLessThan;
    case FERRITE_ONLINE_COMPARE_GT: return k_ELobbyComparisonGreaterThan;
    case FERRITE_ONLINE_COMPARE_GE: return k_ELobbyComparisonEqualToOrGreaterThan;
    default: ok = false; return k_ELobbyComparisonEqual;
    }
}

struct FilterOp
{
    enum Kind { String, Number, Near } kind = String;
    std::string key;
    std::string text;
    int32_t number = 0;
    ELobbyComparison comparison = k_ELobbyComparisonEqual;
};

uint32_t join_failure_code(uint32_t response)
{
    switch (response)
    {
    case k_EChatRoomEnterResponseDoesntExist: return FERRITE_ONLINE_NOT_FOUND;
    case k_EChatRoomEnterResponseFull: return FERRITE_ONLINE_FULL;
    case k_EChatRoomEnterResponseBanned: return FERRITE_ONLINE_BANNED;
    case k_EChatRoomEnterResponseNotAllowed:
    case k_EChatRoomEnterResponseLimited:
    case k_EChatRoomEnterResponseClanDisabled:
    case k_EChatRoomEnterResponseCommunityBan:
    case k_EChatRoomEnterResponseMemberBlockedYou:
    case k_EChatRoomEnterResponseYouBlockedMember: return FERRITE_ONLINE_ACCESS_DENIED;
    default: return FERRITE_ONLINE_PLATFORM_ERROR;
    }
}
} // namespace

// ---- helpers ------------------------------------------------------------------------------------------------------------
LobbyState* SteamPlatform::lobby_by_id(uint64_t id)
{
    auto it = lobbies_.find(id);
    return it == lobbies_.end() ? nullptr : &it->second;
}

bool SteamPlatform::resolve_lobby(const FerriteOnlineSessionId* session, uint64_t& lobby) const
{
    if (session == nullptr || session->platform != platform_index_) return false;
    lobby = lobby_id_of(*session);
    return lobby != 0;
}

std::string SteamPlatform::lobby_data(uint64_t lobby, const char* key)
{
    const char* value = S().SteamAPI_ISteamMatchmaking_GetLobbyData(matchmaking_if_, lobby, key);
    return value != nullptr ? std::string(value) : std::string();
}

bool SteamPlatform::is_lobby_owner(uint64_t lobby)
{
    return client_.id != 0 && S().SteamAPI_ISteamMatchmaking_GetLobbyOwner(matchmaking_if_, lobby) == local_steam_id(client_);
}

bool SteamPlatform::encode_attribute(const FerriteOnlineAttribute& in, EncodedAttribute& out, std::string& error) const
{
    if (in.key.data == nullptr || in.key.size == 0 || in.key.size > kAttributeKeyBytes) { error = "attribute key is empty or too long"; return false; }
    out = EncodedAttribute();
    out.key = to_string(in.key);
    if (out.key.find(',') != std::string::npos) { error = "attribute key contains ','"; return false; }
    out.type = in.type;
    char number[40];
    switch (in.type)
    {
    case FERRITE_ONLINE_ATTRIBUTE_STRING:
        if (in.string_value.size > kAttributeValueBytes) { error = "attribute value is too long"; return false; }
        out.value = "s:" + to_string(in.string_value);
        break;
    case FERRITE_ONLINE_ATTRIBUTE_INT64:
        out.value = "i:" + std::to_string(in.int_value);
        if (in.int_value >= std::numeric_limits<int32_t>::min() && in.int_value <= std::numeric_limits<int32_t>::max())
        {
            out.has_numeric = true;
            out.numeric = static_cast<int32_t>(in.int_value);
        }
        break;
    case FERRITE_ONLINE_ATTRIBUTE_DOUBLE:
        std::snprintf(number, sizeof(number), "%.17g", in.double_value);
        out.value = std::string("d:") + number;
        break;
    case FERRITE_ONLINE_ATTRIBUTE_BOOL:
        out.value = in.int_value != 0 ? "b:1" : "b:0";
        out.has_numeric = true;
        out.numeric = in.int_value != 0 ? 1 : 0;
        break;
    default:
        error = "unknown attribute type";
        return false;
    }
    return true;
}

bool SteamPlatform::write_attribute(uint64_t lobby, const EncodedAttribute& attribute, bool member)
{
    if (member)
    {
        S().SteamAPI_ISteamMatchmaking_SetLobbyMemberData(matchmaking_if_, lobby, ("m." + attribute.key).c_str(), attribute.value.c_str());
        return true;
    }
    bool ok = S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, lobby, ("a." + attribute.key).c_str(), attribute.value.c_str());
    if (attribute.has_numeric)
        ok = S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, lobby, ("n." + attribute.key).c_str(), std::to_string(attribute.numeric).c_str()) && ok;
    return ok;
}

void SteamPlatform::read_session_attributes(uint64_t lobby, std::map<std::string, std::string>& out)
{
    out.clear();
    const int count = S().SteamAPI_ISteamMatchmaking_GetLobbyDataCount(matchmaking_if_, lobby);
    char key[kMaxLobbyKeyBytes + 1];
    std::vector<char> value(kMaxLobbyValueBytes + 1);
    for (int i = 0; i < count; ++i)
    {
        key[0] = '\0';
        value[0] = '\0';
        if (!S().SteamAPI_ISteamMatchmaking_GetLobbyDataByIndex(matchmaking_if_, lobby, i, key, static_cast<int>(sizeof(key)), value.data(), static_cast<int>(value.size())))
            continue;
        if (key[0] == 'a' && key[1] == '.' && key[2] != '\0') out[std::string(key + 2)] = value.data();
    }
}

void SteamPlatform::read_member_attributes(uint64_t lobby, uint64_t member, std::map<std::string, std::string>& out)
{
    out.clear();
    const char* keys = S().SteamAPI_ISteamMatchmaking_GetLobbyMemberData(matchmaking_if_, lobby, member, "ferrite_mkeys");
    if (keys == nullptr || *keys == '\0') return;
    const std::string list(keys);
    size_t start = 0;
    while (start <= list.size())
    {
        size_t end = list.find(',', start);
        if (end == std::string::npos) end = list.size();
        const std::string key = list.substr(start, end - start);
        if (!key.empty())
        {
            const char* value = S().SteamAPI_ISteamMatchmaking_GetLobbyMemberData(matchmaking_if_, lobby, member, ("m." + key).c_str());
            if (value != nullptr && *value != '\0') out[key] = value;
        }
        start = end + 1;
    }
}

uint32_t SteamPlatform::add_attributes_to_payload(PayloadBuilder& pb, const std::map<std::string, std::string>& attrs, uint32_t* count)
{
    const uint32_t n = static_cast<uint32_t>(attrs.size());
    if (count != nullptr) *count = n;
    if (n == 0) return 0;
    const uint32_t at = pb.reserve_array<FerriteOnlinePayloadAttribute>(n);
    uint32_t i = 0;
    for (const auto& item : attrs)
    {
        FerriteOnlinePayloadAttribute a;
        std::memset(&a, 0, sizeof(a));
        std::string text;
        uint32_t type = 0;
        int64_t integer = 0;
        double real = 0;
        if (!decode_value(item.second, type, text, integer, real))
        {
            type = FERRITE_ONLINE_ATTRIBUTE_STRING;
            text = item.second;
        }
        a.key = pb.add_string(item.first);
        a.type = type;
        a.string_value = pb.add_string(text);
        a.int_value = integer;
        a.double_value = real;
        pb.write_element(at, i++, a);
    }
    return at;
}

void SteamPlatform::fill_session_result(PayloadBuilder& pb, uint32_t struct_offset, uint64_t lobby, bool joined)
{
    FerriteOnlineSessionResult r;
    std::memset(&r, 0, sizeof(r));
    const FerriteOnlineSessionId session = make_session_id(platform_index_, lobby);
    r.session_id = pb.add_struct(&session, sizeof(session));
    std::map<std::string, std::string> attrs;
    read_session_attributes(lobby, attrs);
    uint32_t count = 0;
    const uint32_t at = add_attributes_to_payload(pb, attrs, &count);
    if (count != 0) r.attributes = FerriteOnlineSpan{at, static_cast<uint32_t>(count * sizeof(FerriteOnlinePayloadAttribute))};
    r.kind = lobby_data(lobby, "ferrite_kind") == "party" ? FERRITE_ONLINE_SESSION_PARTY : FERRITE_ONLINE_SESSION_MATCH;
    r.host_kind = FERRITE_ONLINE_HOST_PEER;
    const int members = S().SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(matchmaking_if_, lobby);
    const int limit = S().SteamAPI_ISteamMatchmaking_GetLobbyMemberLimit(matchmaking_if_, lobby);
    r.member_count = members > 0 ? static_cast<uint32_t>(members) : 0;
    r.max_members = limit > 0 ? static_cast<uint32_t>(limit) : 0;
    r.ping_estimate_ms = std::numeric_limits<uint32_t>::max(); // unknown: the engine estimates from the published ping location
    r.in_progress = lobby_data(lobby, "ferrite_inprogress") == "1" ? 1 : 0;
    if (joined)
    {
        // The owner is only known to members of the lobby.
        const uint64_t owner = S().SteamAPI_ISteamMatchmaking_GetLobbyOwner(matchmaking_if_, lobby);
        if (owner != 0)
        {
            const FerriteOnlineUserId id = user_id_for(owner);
            r.owner_id = pb.add_struct(&id, sizeof(id));
            r.owner_known = 1;
        }
    }
    FerriteOnlineEndpoint host;
    if (decode_game_host(lobby_data(lobby, "ferrite_game_host"), platform_index_, host)) r.game_host = pb.add_struct(&host, sizeof(host));
    pb.write(struct_offset, r);
}

void SteamPlatform::post_session_member_event(uint32_t kind, const LobbyState& lobby, uint64_t member, uint32_t reason,
    const std::map<std::string, std::string>* attrs, const std::string* message, const FerriteOnlineEndpoint* host)
{
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineSessionMemberPayload>();
    FerriteOnlineSessionMemberPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    const FerriteOnlineSessionId session = make_session_id(platform_index_, lobby.id);
    payload.session_id = pb.add_struct(&session, sizeof(session));
    if (member != 0)
    {
        const FerriteOnlineUserId id = user_id_for(member);
        payload.member_id = pb.add_struct(&id, sizeof(id));
    }
    payload.reason = reason;
    if (attrs != nullptr)
    {
        uint32_t count = 0;
        const uint32_t at = add_attributes_to_payload(pb, *attrs, &count);
        if (count != 0) payload.attributes = FerriteOnlineSpan{at, static_cast<uint32_t>(count * sizeof(FerriteOnlinePayloadAttribute))};
    }
    if (message != nullptr) payload.message = pb.add_bytes(message->data(), static_cast<uint32_t>(message->size()));
    if (host != nullptr) payload.game_host = pb.add_struct(host, sizeof(*host));
    pb.write(head, payload);
    post_event(kind, lobby.context, &pb);
}

void SteamPlatform::leave_all_lobbies(FerriteOnlineContext context)
{
    for (auto it = lobbies_.begin(); it != lobbies_.end();)
    {
        if (it->second.context == context)
        {
            if (matchmaking_if_ != nullptr) S().SteamAPI_ISteamMatchmaking_LeaveLobby(matchmaking_if_, it->first);
            it = lobbies_.erase(it);
        }
        else ++it;
    }
}

// Compares the live lobby with the cached view and posts what changed (owner, attributes, game host, in progress).
void SteamPlatform::refresh_lobby(LobbyState& lobby)
{
    const uint64_t owner = S().SteamAPI_ISteamMatchmaking_GetLobbyOwner(matchmaking_if_, lobby.id);
    if (owner != 0 && owner != lobby.owner)
    {
        lobby.owner = owner;
        post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_OWNER_CHANGED, lobby, owner, 0, nullptr, nullptr, nullptr);
    }
    std::map<std::string, std::string> attrs;
    read_session_attributes(lobby.id, attrs);
    std::map<std::string, std::string> changed;
    for (const auto& item : attrs)
    {
        auto old = lobby.attrs.find(item.first);
        if (old == lobby.attrs.end() || old->second != item.second) changed[item.first] = item.second;
    }
    lobby.attrs = attrs;
    if (!changed.empty()) post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_ATTRIBUTES_CHANGED, lobby, 0, 0, &changed, nullptr, nullptr);
    const std::string host_text = lobby_data(lobby.id, "ferrite_game_host");
    if (host_text != lobby.game_host)
    {
        lobby.game_host = host_text;
        FerriteOnlineEndpoint host;
        const bool have = decode_game_host(host_text, platform_index_, host);
        post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_GAME_HOST_CHANGED, lobby, 0, 0, nullptr, nullptr, have ? &host : nullptr);
    }
    lobby.in_progress = lobby_data(lobby.id, "ferrite_inprogress") == "1";
}

// ---- table functions ----------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::ses_create(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineSessionSettings* settings)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED; // no dedicated server listing
    if (user != ctx->user) return FERRITE_ONLINE_NOT_FOUND;
    if (settings == nullptr || settings->struct_size < sizeof(FerriteOnlineSessionSettings)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (settings->kind != FERRITE_ONLINE_SESSION_PARTY && settings->kind != FERRITE_ONLINE_SESSION_MATCH) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (settings->max_members == 0 || settings->max_members > kMaxLobbyMembers) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (settings->bucket.size > kAttributeValueBytes || settings->attribute_count > 64) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (settings->attribute_count != 0 && settings->attributes == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (!logged_on(*ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;

    PendingCall pending;
    pending.kind = CallKind::CreateLobby;
    pending.request = request;
    pending.context = ctx->id;
    pending.session_kind = settings->kind;
    pending.max_members = settings->max_members;
    pending.join_in_progress = settings->join_in_progress != 0;
    pending.presence = settings->presence_enabled != 0;
    pending.bucket = to_string(settings->bucket);
    for (uint32_t i = 0; i < settings->attribute_count; ++i)
    {
        EncodedAttribute attribute;
        std::string error;
        if (!encode_attribute(settings->attributes[i], attribute, error)) return FERRITE_ONLINE_INVALID_ARGUMENT;
        pending.attributes.push_back(std::move(attribute));
    }
    const SteamAPICall_t call = S().SteamAPI_ISteamMatchmaking_CreateLobby(matchmaking_if_, lobby_type_for(settings->visibility),
        static_cast<int>(settings->max_members));
    if (call == 0) return FERRITE_ONLINE_NETWORK_ERROR;
    calls_[call] = std::move(pending);
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::on_lobby_created(const PendingCall& call, bool failed, const uint8_t* data, size_t size)
{
    if (failed || size < sizeof(LobbyCreated_t))
    {
        complete(call.request, call.context, make_result(FERRITE_ONLINE_NETWORK_ERROR, "Steam did not answer the lobby creation.", 0, true));
        return;
    }
    LobbyCreated_t created;
    std::memcpy(&created, data, sizeof(created));
    if (created.m_eResult != k_EResultOK)
    {
        complete(call.request, call.context, make_result(code_from_eresult(created.m_eResult), "Steam refused to create the lobby.", created.m_eResult, true));
        return;
    }
    const uint64_t id = created.m_ulSteamIDLobby;
    LobbyState state;
    state.id = id;
    state.context = call.context;
    state.kind = call.session_kind;
    state.join_in_progress = call.join_in_progress;
    state.owner = local_steam_id(client_);
    bool ok = S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, id, "ferrite_kind", call.session_kind == FERRITE_ONLINE_SESSION_PARTY ? "party" : "match");
    ok = S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, id, "ferrite_inprogress", "0") && ok;
    if (!call.bucket.empty()) ok = S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, id, "ferrite_bucket", call.bucket.c_str()) && ok;
    for (const EncodedAttribute& attribute : call.attributes)
    {
        ok = write_attribute(id, attribute, false) && ok;
        state.attrs[attribute.key] = attribute.value;
    }
    if (!ok)
    {
        S().SteamAPI_ISteamMatchmaking_LeaveLobby(matchmaking_if_, id);
        complete(call.request, call.context, make_result(FERRITE_ONLINE_PLATFORM_ERROR, "The lobby data could not be published (size budget?)."));
        return;
    }
    lobbies_[id] = state;
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineSessionResult>();
    fill_session_result(pb, head, id, true);
    complete(call.request, call.context, make_result(FERRITE_ONLINE_OK), &pb);
}

uint32_t SteamPlatform::ses_join(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineSessionId* session)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (user != ctx->user) return FERRITE_ONLINE_NOT_FOUND;
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobbies_.find(lobby) != lobbies_.end()) return FERRITE_ONLINE_ALREADY_EXISTS;
    if (!logged_on(*ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;
    PendingCall pending;
    pending.kind = CallKind::JoinLobby;
    pending.request = request;
    pending.context = ctx->id;
    pending.lobby = lobby;
    const SteamAPICall_t call = S().SteamAPI_ISteamMatchmaking_JoinLobby(matchmaking_if_, lobby);
    if (call == 0) return FERRITE_ONLINE_NETWORK_ERROR;
    calls_[call] = std::move(pending);
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::on_lobby_entered(const PendingCall& call, bool failed, const uint8_t* data, size_t size)
{
    if (failed || size < sizeof(LobbyEnter_t))
    {
        complete(call.request, call.context, make_result(FERRITE_ONLINE_NETWORK_ERROR, "Steam did not answer the lobby join.", 0, true));
        return;
    }
    LobbyEnter_t entered;
    std::memcpy(&entered, data, sizeof(entered));
    if (entered.m_EChatRoomEnterResponse != k_EChatRoomEnterResponseSuccess)
    {
        complete(call.request, call.context,
            make_result(join_failure_code(entered.m_EChatRoomEnterResponse), "Steam refused the lobby join.", entered.m_EChatRoomEnterResponse));
        return;
    }
    const uint64_t id = entered.m_ulSteamIDLobby != 0 ? entered.m_ulSteamIDLobby : call.lobby;
    LobbyState state;
    state.id = id;
    state.context = call.context;
    state.kind = lobby_data(id, "ferrite_kind") == "party" ? FERRITE_ONLINE_SESSION_PARTY : FERRITE_ONLINE_SESSION_MATCH;
    state.owner = S().SteamAPI_ISteamMatchmaking_GetLobbyOwner(matchmaking_if_, id);
    state.in_progress = lobby_data(id, "ferrite_inprogress") == "1";
    state.game_host = lobby_data(id, "ferrite_game_host");
    read_session_attributes(id, state.attrs);
    lobbies_[id] = state;
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineSessionResult>();
    fill_session_result(pb, head, id, true);
    complete(call.request, call.context, make_result(FERRITE_ONLINE_OK), &pb);
}

uint32_t SteamPlatform::ses_leave(FerriteOnlineRequestId, const FerriteOnlineSessionId* session)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    LobbyState* state = lobby_by_id(lobby);
    if (state == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    state->leaving = true;
    S().SteamAPI_ISteamMatchmaking_LeaveLobby(matchmaking_if_, lobby);
    lobbies_.erase(lobby);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_find(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineSessionQuery* query)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (user != ctx->user) return FERRITE_ONLINE_NOT_FOUND;
    if (query == nullptr || query->struct_size < sizeof(FerriteOnlineSessionQuery)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (query->bucket.size == 0 || query->bucket.size > kAttributeValueBytes) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (query->filter_count != 0 && query->filters == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (!logged_on(*ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (find_in_flight_ != 0) return FERRITE_ONLINE_BUSY; // Steam keeps one lobby list request at a time

    // Validate every filter before touching the request state ("must understand": no silent drops).
    std::vector<FilterOp> ops;
    for (uint32_t i = 0; i < query->filter_count; ++i)
    {
        const FerriteOnlineFilter& filter = query->filters[i];
        EncodedAttribute attribute;
        std::string error;
        if (!encode_attribute(filter.value, attribute, error)) return FERRITE_ONLINE_INVALID_ARGUMENT;
        FilterOp op;
        op.key = attribute.key;
        if (filter.value.type == FERRITE_ONLINE_ATTRIBUTE_STRING)
        {
            if (filter.compare != FERRITE_ONLINE_COMPARE_EQ && filter.compare != FERRITE_ONLINE_COMPARE_NE) return FERRITE_ONLINE_NOT_SUPPORTED;
            op.kind = FilterOp::String;
            op.key = "a." + attribute.key;
            op.text = attribute.value;
            op.comparison = filter.compare == FERRITE_ONLINE_COMPARE_EQ ? k_ELobbyComparisonEqual : k_ELobbyComparisonNotEqual;
        }
        else if (attribute.has_numeric)
        {
            op.key = "n." + attribute.key;
            op.number = attribute.numeric;
            if (filter.compare == FERRITE_ONLINE_COMPARE_NEAR) op.kind = FilterOp::Near;
            else
            {
                bool ok = false;
                op.kind = FilterOp::Number;
                op.comparison = comparison_for(filter.compare, ok);
                if (!ok) return FERRITE_ONLINE_NOT_SUPPORTED;
            }
        }
        else if (filter.value.type == FERRITE_ONLINE_ATTRIBUTE_INT64 &&
                 (filter.compare == FERRITE_ONLINE_COMPARE_EQ || filter.compare == FERRITE_ONLINE_COMPARE_NE))
        {
            // An INT64 outside the 32 bit range Steam's numerical filters take: equality is exact on the "a." text every attribute is
            // written with (write_attribute), so it filters as a string. Ordering and NEAR need a number and stay unsupported.
            op.kind = FilterOp::String;
            op.key = "a." + attribute.key;
            op.text = attribute.value;
            op.comparison = filter.compare == FERRITE_ONLINE_COMPARE_EQ ? k_ELobbyComparisonEqual : k_ELobbyComparisonNotEqual;
        }
        else return FERRITE_ONLINE_NOT_SUPPORTED; // DOUBLE, or an ordered / NEAR compare of an INT64 outside the 32 bit range
    }
    uint32_t max_results = query->max_results == 0 ? 50u : std::min<uint32_t>(query->max_results, 50u);
    const bool dedicated_only = query->host_kind == FERRITE_ONLINE_HOST_DEDICATED;

    PendingCall pending;
    pending.kind = CallKind::LobbyList;
    pending.request = request;
    pending.context = ctx->id;
    pending.max_results = max_results;

    if (dedicated_only)
    {
        // Lobbies are peer hosted: a dedicated-only search has no results (no server listing in this platform).
        const FerriteOnlineContext context_id = ctx->id;
        defer([this, request, context_id]() {
            PayloadBuilder pb;
            pb.reserve_struct<FerriteOnlineSearchPayload>();
            complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
        });
        return FERRITE_ONLINE_PENDING;
    }

    S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter(matchmaking_if_, "ferrite_bucket", to_string(query->bucket).c_str(), k_ELobbyComparisonEqual);
    S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter(matchmaking_if_, "ferrite_kind", "match", k_ELobbyComparisonEqual);
    for (const FilterOp& op : ops)
    {
        if (op.kind == FilterOp::String)
            S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter(matchmaking_if_, op.key.c_str(), op.text.c_str(), op.comparison);
        else if (op.kind == FilterOp::Number)
            S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListNumericalFilter(matchmaking_if_, op.key.c_str(), op.number, op.comparison);
        else
            S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListNearValueFilter(matchmaking_if_, op.key.c_str(), op.number);
    }
    if (query->min_open_slots > 0)
        S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListFilterSlotsAvailable(matchmaking_if_, static_cast<int>(query->min_open_slots));
    ELobbyDistanceFilter distance = k_ELobbyDistanceFilterDefault;
    switch (query->distance)
    {
    case FERRITE_ONLINE_DISTANCE_NEAR: distance = k_ELobbyDistanceFilterClose; break;
    case FERRITE_ONLINE_DISTANCE_FAR: distance = k_ELobbyDistanceFilterFar; break;
    case FERRITE_ONLINE_DISTANCE_WORLDWIDE: distance = k_ELobbyDistanceFilterWorldwide; break;
    default: break;
    }
    S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter(matchmaking_if_, distance);
    S().SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter(matchmaking_if_, static_cast<int>(max_results));
    const SteamAPICall_t call = S().SteamAPI_ISteamMatchmaking_RequestLobbyList(matchmaking_if_);
    if (call == 0) return FERRITE_ONLINE_NETWORK_ERROR;
    calls_[call] = std::move(pending);
    find_in_flight_ = request;
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::on_lobby_list(const PendingCall& call, bool failed, const uint8_t* data, size_t size)
{
    if (failed || size < sizeof(LobbyMatchList_t))
    {
        complete(call.request, call.context, make_result(FERRITE_ONLINE_NETWORK_ERROR, "Steam did not answer the lobby search.", 0, true));
        return;
    }
    LobbyMatchList_t list;
    std::memcpy(&list, data, sizeof(list));
    const uint32_t count = std::min<uint32_t>(list.m_nLobbiesMatching, call.max_results);
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineSearchPayload>();
    FerriteOnlineSearchPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    if (count != 0)
    {
        const uint32_t array_at = pb.reserve_array<FerriteOnlineSessionResult>(count);
        for (uint32_t i = 0; i < count; ++i)
        {
            const uint64_t lobby = S().SteamAPI_ISteamMatchmaking_GetLobbyByIndex(matchmaking_if_, static_cast<int>(i));
            fill_session_result(pb, array_at + i * static_cast<uint32_t>(sizeof(FerriteOnlineSessionResult)), lobby, lobbies_.find(lobby) != lobbies_.end());
        }
        payload.results = FerriteOnlineSpan{array_at, count * static_cast<uint32_t>(sizeof(FerriteOnlineSessionResult))};
    }
    pb.write(head, payload);
    complete(call.request, call.context, make_result(FERRITE_ONLINE_OK), &pb);
}

uint32_t SteamPlatform::ses_set_attributes(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, const FerriteOnlineAttribute* attributes, uint32_t count)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    LobbyState* state = lobby_by_id(lobby);
    if (state == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if ((count != 0 && attributes == nullptr) || count > 64) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::vector<EncodedAttribute> encoded;
    for (uint32_t i = 0; i < count; ++i)
    {
        EncodedAttribute attribute;
        std::string error;
        if (!encode_attribute(attributes[i], attribute, error)) return FERRITE_ONLINE_INVALID_ARGUMENT;
        encoded.push_back(std::move(attribute));
    }
    if (!is_lobby_owner(lobby)) return FERRITE_ONLINE_ACCESS_DENIED; // only the lobby owner writes lobby data
    for (const EncodedAttribute& attribute : encoded)
    {
        if (!write_attribute(lobby, attribute, false)) return FERRITE_ONLINE_PLATFORM_ERROR;
        state->attrs[attribute.key] = attribute.value; // cached now so the echo callback posts no duplicate change
    }
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_set_member_attributes(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, const FerriteOnlineAttribute* attributes, uint32_t count)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    LobbyState* state = lobby_by_id(lobby);
    if (state == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if ((count != 0 && attributes == nullptr) || count > 16) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::vector<EncodedAttribute> encoded;
    for (uint32_t i = 0; i < count; ++i)
    {
        EncodedAttribute attribute;
        std::string error;
        if (!encode_attribute(attributes[i], attribute, error)) return FERRITE_ONLINE_INVALID_ARGUMENT;
        encoded.push_back(std::move(attribute));
    }
    for (const EncodedAttribute& attribute : encoded)
    {
        write_attribute(lobby, attribute, true);
        state->local_member_keys.insert(attribute.key);
    }
    if (state->local_member_keys.size() > 16) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::string keys;
    for (const std::string& key : state->local_member_keys)
    {
        if (!keys.empty()) keys += ',';
        keys += key;
    }
    S().SteamAPI_ISteamMatchmaking_SetLobbyMemberData(matchmaking_if_, lobby, "ferrite_mkeys", keys.c_str());
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_set_visibility(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, FerriteOnlineSessionVisibility visibility)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobby_by_id(lobby) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (!is_lobby_owner(lobby)) return FERRITE_ONLINE_ACCESS_DENIED;
    return S().SteamAPI_ISteamMatchmaking_SetLobbyType(matchmaking_if_, lobby, lobby_type_for(visibility)) ? FERRITE_ONLINE_OK : FERRITE_ONLINE_PLATFORM_ERROR;
}

uint32_t SteamPlatform::ses_set_in_progress(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, uint32_t in_progress)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    LobbyState* state = lobby_by_id(lobby);
    if (state == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (!is_lobby_owner(lobby)) return FERRITE_ONLINE_ACCESS_DENIED;
    if (!S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, lobby, "ferrite_inprogress", in_progress ? "1" : "0")) return FERRITE_ONLINE_PLATFORM_ERROR;
    state->in_progress = in_progress != 0;
    if (!state->join_in_progress) S().SteamAPI_ISteamMatchmaking_SetLobbyJoinable(matchmaking_if_, lobby, in_progress == 0);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_set_game_host(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, const FerriteOnlineEndpoint* host)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby) || host == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    LobbyState* state = lobby_by_id(lobby);
    if (state == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (!is_lobby_owner(lobby)) return FERRITE_ONLINE_ACCESS_DENIED;
    bool unsupported = false;
    const std::string text = encode_game_host(*host, platform_index_, unsupported);
    if (unsupported) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (!S().SteamAPI_ISteamMatchmaking_SetLobbyData(matchmaking_if_, lobby, "ferrite_game_host", text.c_str())) return FERRITE_ONLINE_PLATFORM_ERROR;
    state->game_host = text; // cached so the echo posts no duplicate change
    // The native game server fields make Steam post LobbyGameCreated_t to every member as well.
    if (host->kind == FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER || host->kind == FERRITE_ONLINE_ENDPOINT_PLATFORM_SERVER)
        S().SteamAPI_ISteamMatchmaking_SetLobbyGameServer(matchmaking_if_, lobby, 0, 0, steam_id_of(host->id));
    else if (host->kind == FERRITE_ONLINE_ENDPOINT_IP_PORT)
    {
        const uint32_t ip = (static_cast<uint32_t>(host->ip[0]) << 24) | (static_cast<uint32_t>(host->ip[1]) << 16) |
            (static_cast<uint32_t>(host->ip[2]) << 8) | static_cast<uint32_t>(host->ip[3]);
        S().SteamAPI_ISteamMatchmaking_SetLobbyGameServer(matchmaking_if_, lobby, ip, host->port, 0);
    }
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_transfer_owner(FerriteOnlineRequestId, const FerriteOnlineSessionId* session, const FerriteOnlineUserId* member)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby) || member == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobby_by_id(lobby) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const uint64_t target = steam_id_of(*member);
    if (target == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (!is_lobby_owner(lobby)) return FERRITE_ONLINE_ACCESS_DENIED;
    return S().SteamAPI_ISteamMatchmaking_SetLobbyOwner(matchmaking_if_, lobby, target) ? FERRITE_ONLINE_OK : FERRITE_ONLINE_NOT_FOUND;
}

uint32_t SteamPlatform::ses_send_message(const FerriteOnlineSessionId* session, FerriteOnlineBlob bytes)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (lobby_by_id(lobby) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (bytes.data == nullptr || bytes.size == 0 || bytes.size > kMaxChatMessageBytes) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return S().SteamAPI_ISteamMatchmaking_SendLobbyChatMsg(matchmaking_if_, lobby, bytes.data, static_cast<int>(bytes.size)) ? FERRITE_ONLINE_OK : FERRITE_ONLINE_NETWORK_ERROR;
}

uint32_t SteamPlatform::ses_register_players(FerriteOnlineRequestId, const FerriteOnlineSessionId*, const FerriteOnlineUserId* players, uint32_t count, uint32_t registered)
{
    if (client_.id == 0) return FERRITE_ONLINE_NOT_FOUND;
    if (players == nullptr && count != 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (registered == 0) return FERRITE_ONLINE_OK; // Steam has no "unregister": the played-with mark just ages
    for (uint32_t i = 0; i < count; ++i)
    {
        const uint64_t steam = steam_id_of(players[i]);
        if (steam != 0) S().SteamAPI_ISteamFriends_SetPlayedWith(friends_if_, steam);
    }
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_get_owner(const FerriteOnlineSessionId* session, FerriteOnlineUserId* out)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby) || out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const uint64_t owner = S().SteamAPI_ISteamMatchmaking_GetLobbyOwner(matchmaking_if_, lobby);
    if (owner == 0) return FERRITE_ONLINE_NOT_FOUND; // unknown unless the local user is a member
    *out = user_id_for(owner);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_get_members(const FerriteOnlineSessionId* session, FerriteOnlineUserId* out, uint32_t capacity)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return 0;
    const int total = S().SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(matchmaking_if_, lobby);
    if (total <= 0) return 0;
    if (out != nullptr && lobby_by_id(lobby) != nullptr) // member ids are only readable for joined lobbies
    {
        for (int i = 0; i < total && static_cast<uint32_t>(i) < capacity; ++i)
            out[i] = user_id_for(S().SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(matchmaking_if_, lobby, i));
    }
    return static_cast<uint32_t>(total);
}

uint32_t SteamPlatform::ses_get_attributes(const FerriteOnlineSessionId* session, const FerriteOnlineUserId* member, uint8_t* buffer,
    uint32_t capacity, uint32_t* needed, uint32_t* out_count)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::map<std::string, std::string> attrs;
    if (member == nullptr) read_session_attributes(lobby, attrs);
    else
    {
        const uint64_t steam = steam_id_of(*member);
        if (steam == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
        read_member_attributes(lobby, steam, attrs);
    }
    PayloadBuilder pb;
    uint32_t count = 0;
    add_attributes_to_payload(pb, attrs, &count); // the array is reserved first, so it sits at offset 0 of the buffer
    if (out_count != nullptr) *out_count = count;
    if (needed != nullptr) *needed = pb.size();
    if (count == 0) return FERRITE_ONLINE_OK;
    if (buffer == nullptr || capacity < pb.size()) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memcpy(buffer, pb.data(), pb.size());
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::ses_get_game_host(const FerriteOnlineSessionId* session, FerriteOnlineEndpoint* out)
{
    uint64_t lobby = 0;
    if (!resolve_lobby(session, lobby) || out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return decode_game_host(lobby_data(lobby, "ferrite_game_host"), platform_index_, *out) ? FERRITE_ONLINE_OK : FERRITE_ONLINE_NOT_FOUND;
}

// ---- callbacks ----------------------------------------------------------------------------------------------------------
void SteamPlatform::on_lobby_chat_update(const uint8_t* data, int)
{
    LobbyChatUpdate_t update;
    std::memcpy(&update, data, sizeof(update));
    LobbyState* lobby = lobby_by_id(update.m_ulSteamIDLobby);
    if (lobby == nullptr) return;
    const uint64_t local = local_steam_id(client_);
    const uint32_t flags = update.m_rgfChatMemberStateChange;
    if (flags & k_EChatMemberStateChangeEntered)
    {
        if (update.m_ulSteamIDUserChanged != local)
            post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_MEMBER_JOINED, *lobby, update.m_ulSteamIDUserChanged, 0, nullptr, nullptr, nullptr);
        return;
    }
    if (!BChatMemberStateChangeRemoved(flags)) return;
    if (update.m_ulSteamIDUserChanged == local)
    {
        if (!lobby->leaving)
        {
            const LobbyState lost = *lobby;
            lobbies_.erase(lost.id);
            post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_LOST, lost, 0, flags, nullptr, nullptr, nullptr);
        }
        return;
    }
    uint32_t reason = 1; // left
    if (flags & (k_EChatMemberStateChangeKicked | k_EChatMemberStateChangeBanned)) reason = 2;
    else if (flags & k_EChatMemberStateChangeDisconnected) reason = 3;
    post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_MEMBER_LEFT, *lobby, update.m_ulSteamIDUserChanged, reason, nullptr, nullptr, nullptr);
    refresh_lobby(*lobby); // the owner may have changed with the departure
}

void SteamPlatform::on_lobby_data_update(const uint8_t* data, int)
{
    LobbyDataUpdate_t update;
    std::memcpy(&update, data, sizeof(update));
    LobbyState* lobby = lobby_by_id(update.m_ulSteamIDLobby);
    if (lobby == nullptr || !update.m_bSuccess) return;
    if (update.m_ulSteamIDMember == update.m_ulSteamIDLobby)
    {
        refresh_lobby(*lobby);
        return;
    }
    if (update.m_ulSteamIDMember == local_steam_id(client_)) return; // the local user's own writes
    std::map<std::string, std::string> attrs;
    read_member_attributes(lobby->id, update.m_ulSteamIDMember, attrs);
    post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_MEMBER_ATTRIBUTES_CHANGED, *lobby, update.m_ulSteamIDMember, 0, &attrs, nullptr, nullptr);
}

void SteamPlatform::on_lobby_chat_msg(const uint8_t* data, int)
{
    LobbyChatMsg_t message;
    std::memcpy(&message, data, sizeof(message));
    LobbyState* lobby = lobby_by_id(message.m_ulSteamIDLobby);
    if (lobby == nullptr || message.m_ulSteamIDUser == local_steam_id(client_)) return; // a member's own message is not echoed
    std::vector<uint8_t> body(kMaxChatMessageBytes);
    CSteamID sender;
    EChatEntryType type = k_EChatEntryTypeInvalid;
    const int length = S().SteamAPI_ISteamMatchmaking_GetLobbyChatEntry(matchmaking_if_, lobby->id, static_cast<int>(message.m_iChatID), &sender,
        body.data(), static_cast<int>(body.size()), &type);
    if (length <= 0) return;
    const std::string text(reinterpret_cast<const char*>(body.data()), static_cast<size_t>(length));
    post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_MESSAGE_RECEIVED, *lobby, message.m_ulSteamIDUser, 0, nullptr, &text, nullptr);
}

void SteamPlatform::on_lobby_game_created(const uint8_t* data, int)
{
    LobbyGameCreated_t created;
    std::memcpy(&created, data, sizeof(created));
    LobbyState* lobby = lobby_by_id(created.m_ulSteamIDLobby);
    if (lobby == nullptr) return;
    refresh_lobby(*lobby);
    if (lobby->game_host.empty() && created.m_ulSteamIDGameServer != 0)
    {
        // Set through the native call by someone who does not publish the key: a platform peer host.
        FerriteOnlineEndpoint host;
        std::memset(&host, 0, sizeof(host));
        host.struct_size = sizeof(host);
        host.kind = FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER;
        host.id = user_id_for(created.m_ulSteamIDGameServer);
        post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_GAME_HOST_CHANGED, *lobby, 0, 0, nullptr, nullptr, &host);
    }
}

void SteamPlatform::on_lobby_kicked(const uint8_t* data, int)
{
    LobbyKicked_t kicked;
    std::memcpy(&kicked, data, sizeof(kicked));
    LobbyState* lobby = lobby_by_id(kicked.m_ulSteamIDLobby);
    if (lobby == nullptr) return;
    const LobbyState lost = *lobby;
    lobbies_.erase(lost.id);
    post_session_member_event(FERRITE_ONLINE_EVENT_SESSION_LOST, lost, 0, kicked.m_bKickedDueToDisconnect ? 3u : 2u, nullptr, nullptr, nullptr);
}

void SteamPlatform::on_lobby_invite(const uint8_t* data, int)
{
    LobbyInvite_t invite;
    std::memcpy(&invite, data, sizeof(invite));
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineIntentPayload>();
    FerriteOnlineIntentPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.user = client_.user;
    const FerriteOnlineUserId from = user_id_for(invite.m_ulSteamIDUser);
    payload.from_user = pb.add_struct(&from, sizeof(from));
    const FerriteOnlineSessionId session = make_session_id(platform_index_, invite.m_ulSteamIDLobby);
    payload.session_id = pb.add_struct(&session, sizeof(session));
    pb.write(head, payload);
    post_event(FERRITE_ONLINE_EVENT_INVITE_RECEIVED, client_.id, &pb);
}

void SteamPlatform::on_game_lobby_join_requested(const uint8_t* data, int)
{
    GameLobbyJoinRequested_t request;
    std::memcpy(&request, data, sizeof(request));
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineIntentPayload>();
    FerriteOnlineIntentPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.user = client_.user;
    if (request.m_steamIDFriend.IsValid())
    {
        const FerriteOnlineUserId from = user_id_for(request.m_steamIDFriend.ConvertToUint64());
        payload.from_user = pb.add_struct(&from, sizeof(from));
    }
    const FerriteOnlineSessionId session = make_session_id(platform_index_, request.m_steamIDLobby.ConvertToUint64());
    payload.session_id = pb.add_struct(&session, sizeof(session));
    pb.write(head, payload);
    post_event(FERRITE_ONLINE_EVENT_INVITE_ACCEPTED, client_.id, &pb);
}
} // namespace online_steam
