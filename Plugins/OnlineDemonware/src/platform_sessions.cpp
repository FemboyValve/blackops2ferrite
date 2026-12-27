// DEMONWARE platform adapter, part 2 (chunk C5a): Sessions. find() = the public matchmaking search (bdMatchMaking::findSessions, service 0x15 task 5,
// through the allowlist RemoteTaskDispatcher) followed by QoS probes of the hosts it returned (dwStartQoSProbes); the results carry the retail
// matchmaking attributes. join() of a MATCH session registers the session's security id / key with dwNet and answers with the game host endpoint.
// Hosting (create, set_*, kick, ...) is not in the table (NotSupported): join first.
//
// Query attributes (FerriteOnlineSessionQuery.filters, matched by key; every value is optional, an absent one is "ignore" like the retail query):
//   show_in_matchmaking, netcode_version, map_packs, playlist_version, playlist_number, is_empty, team_size, skill, skill_weight,
//   geo_1 .. geo_4, geo_1_weight .. geo_4_weight.   min_open_slots of the query is the team size when no team_size filter is given.
// Result attributes: game_type, server_type, netcode_version, map_packs, playlist_version, playlist_number, is_empty, team_size_max, skill, geo_1..geo_4,
//   session_security_id (int64 of the 8 id bytes), ping_ms (when the QoS probe answered).
#include "platform_internal.hpp"

#include "bd/dw/dw_match_making.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstring>
#include <limits>

namespace online_demonware
{
namespace detail
{
namespace
{
PlatformState& st(DemonwarePlatform& p) { return p.state(); }

int64_t int_of(const FerriteOnlineAttribute& a)
{
    if (a.type == FERRITE_ONLINE_ATTRIBUTE_DOUBLE) return static_cast<int64_t>(a.double_value);
    return a.int_value;
}

float float_of(const FerriteOnlineAttribute& a)
{
    if (a.type == FERRITE_ONLINE_ATTRIBUTE_DOUBLE) return static_cast<float>(a.double_value);
    return static_cast<float>(a.int_value);
}

bd::MatchMakingQuery build_query(const FerriteOnlineSessionQuery& q)
{
    bd::MatchMakingQuery query;
    query.m_PARAM_SHOW_IN_MATCHMAKING = 1;
    if (q.min_open_slots > 0) query.m_PARAM_TEAM_SIZE = static_cast<int>(q.min_open_slots);
    for (uint32_t i = 0; i < q.filter_count && q.filters != nullptr; ++i)
    {
        const FerriteOnlineAttribute& a = q.filters[i].value;
        const std::string key = to_string(a.key);
        const auto set_int = [&](const char* name, int& field) { if (key == name) field = static_cast<int>(int_of(a)); };
        const auto set_float = [&](const char* name, float& field) { if (key == name) field = float_of(a); };
        set_int("show_in_matchmaking", query.m_PARAM_SHOW_IN_MATCHMAKING);
        set_int("netcode_version", query.m_PARAM_NETCODE_VERSION);
        set_int("map_packs", query.m_PARAM_MAP_PACKS);
        set_int("playlist_version", query.m_PARAM_PLAYLIST_VERSION);
        set_int("playlist_number", query.m_PARAM_PLAYLIST_NUMBER);
        set_int("is_empty", query.m_PARAM_IS_EMPTY);
        set_int("team_size", query.m_PARAM_TEAM_SIZE);
        set_float("skill", query.m_PARAM_SKILL);
        set_float("skill_weight", query.m_PARAM_SKILL_WEIGHT);
        set_int("geo_1", query.m_PARAM_GEO_1);
        set_int("geo_2", query.m_PARAM_GEO_2);
        set_int("geo_3", query.m_PARAM_GEO_3);
        set_int("geo_4", query.m_PARAM_GEO_4);
        set_float("geo_1_weight", query.m_PARAM_GEO_1_WEIGHT);
        set_float("geo_2_weight", query.m_PARAM_GEO_2_WEIGHT);
        set_float("geo_3_weight", query.m_PARAM_GEO_3_WEIGHT);
        set_float("geo_4_weight", query.m_PARAM_GEO_4_WEIGHT);
    }
    return query;
}

class AttributeList
{
public:
    explicit AttributeList(PayloadBuilder& builder) : builder_(builder) {}
    void add_int(const char* key, int64_t value)
    {
        FerriteOnlinePayloadAttribute a{};
        a.key = builder_.add_string(key);
        a.type = FERRITE_ONLINE_ATTRIBUTE_INT64;
        a.int_value = value;
        list_.push_back(a);
    }
    void add_string(const char* key, const std::string& value)
    {
        FerriteOnlinePayloadAttribute a{};
        a.key = builder_.add_string(key);
        a.type = FERRITE_ONLINE_ATTRIBUTE_STRING;
        a.string_value = builder_.add_string(value);
        list_.push_back(a);
    }
    void add_double(const char* key, double value)
    {
        FerriteOnlinePayloadAttribute a{};
        a.key = builder_.add_string(key);
        a.type = FERRITE_ONLINE_ATTRIBUTE_DOUBLE;
        a.double_value = value;
        list_.push_back(a);
    }
    FerriteOnlineSpan finish() { return builder_.add_bytes(list_.data(), static_cast<uint32_t>(list_.size() * sizeof(FerriteOnlinePayloadAttribute))); }

private:
    PayloadBuilder& builder_;
    std::vector<FerriteOnlinePayloadAttribute> list_;
};

// The game host of a found session: a PLATFORM_PEER whose id is the 45 byte peer id (security id + host address). The session key does NOT travel in the id (an id is logged,
// hashed and shown; connect() reads the key from PlatformState::session_keys and registers it with dwNet like Xenon_RegisterRemoteXenon 00712a00).
FerriteOnlineEndpoint make_game_host(PlatformState& s, const std::vector<uint8_t>& token)
{
    JoinToken parsed;
    FerriteOnlineEndpoint endpoint;
    std::memset(&endpoint, 0, sizeof(endpoint));
    endpoint.struct_size = sizeof(endpoint);
    endpoint.kind = FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER;
    if (unpack_join_token(token.data(), static_cast<uint32_t>(token.size()), &parsed))
    {
        std::array<uint8_t, 16> key;
        std::memcpy(key.data(), parsed.key.ab, 16);
        s.session_keys[std::string(reinterpret_cast<const char*>(parsed.id.ab), 8)] = key;
        endpoint.id = make_peer_id(s.platform_index, pack_peer_id(parsed));
    }
    std::strncpy(endpoint.purpose, "game", sizeof(endpoint.purpose) - 1);
    return endpoint;
}

// Writes one FerriteOnlineSessionResult for `token` into element `element` of the array at `array_offset` of `b`.
void write_session_result(PlatformState& s, PayloadBuilder& b, uint32_t array_offset, uint32_t element, const std::vector<uint8_t>& token, const bd::RetailMatchMakingInfo* row,
    uint32_t ping_ms, const std::string& qos_payload_hex = std::string())
{
    FerriteOnlineSessionResult result;
    std::memset(&result, 0, sizeof(result));
    const FerriteOnlineSessionId session_id = make_session_id(s.platform_index, token);
    result.session_id = b.add_bytes(&session_id, sizeof(session_id));
    const FerriteOnlineEndpoint host = make_game_host(s, token);
    result.game_host = b.add_bytes(&host, sizeof(host));
    result.kind = FERRITE_ONLINE_SESSION_MATCH;
    result.host_kind = FERRITE_ONLINE_HOST_ANY;
    result.ping_estimate_ms = ping_ms;
    result.owner_known = 0;
    if (row != nullptr)
    {
        AttributeList attributes(b);
        int64_t security_id = 0;
        std::memcpy(&security_id, &row->m_GAME_SECURITY_ID, sizeof(security_id));
        attributes.add_int("session_security_id", security_id);
        attributes.add_int("game_type", row->m_gameType);
        attributes.add_int("server_type", row->m_SERVER_TYPE);
        attributes.add_int("netcode_version", row->m_NETCODE_VERSION);
        attributes.add_int("map_packs", row->m_MAP_PACKS);
        attributes.add_int("playlist_version", row->m_PLAYLIST_VERSION);
        attributes.add_int("playlist_number", row->m_PLAYLIST_NUMBER);
        attributes.add_int("is_empty", row->m_IS_EMPTY);
        attributes.add_int("team_size_max", row->m_TEAM_SIZE_MAX);
        attributes.add_double("skill", static_cast<double>(row->m_SKILL));
        attributes.add_int("geo_1", row->m_GEO_1);
        attributes.add_int("geo_2", row->m_GEO_2);
        attributes.add_int("geo_3", row->m_GEO_3);
        attributes.add_int("geo_4", row->m_GEO_4);
        if (ping_ms != std::numeric_limits<uint32_t>::max()) attributes.add_int("ping_ms", ping_ms);
        if (!qos_payload_hex.empty()) attributes.add_string("qos_payload", qos_payload_hex); // the host's 16 QoS reply bytes (Live_ParseQoSPayload 00850f30), absent when no probe answered
        result.attributes = attributes.finish();
        result.member_count = row->m_numPlayers;
        result.max_members = row->m_maxPlayers;
    }
    b.write_element(array_offset, element, result);
}

// Per-probe diagnostics (INFO). Never logs an address: only the port, the NAT type, whether a public address is present and counters.
std::string describe_common_addr(const bd::CommonAddr& address)
{
    return "nat type " + std::to_string(static_cast<int>(address.get_nat_type())) + ", public address " +
        (address.get_public_addr().get_address().is_valid() ? "present port " + std::to_string(address.get_public_addr().get_port()) : std::string("absent")) + ", " +
        std::to_string(address.get_local_addrs().size()) + " local address(es)";
}

void log_qos_state(PlatformState& s, const char* when)
{
    bd::SocketRouter* router = bd::NetImpl::get_instance().get_socket_router();
    if (router == nullptr) { s.log(FERRITE_ONLINE_LOG_INFO, std::string("qos ") + when + ": no socket router"); return; }
    s.log(FERRITE_ONLINE_LOG_INFO, std::string("qos ") + when + ": dwNet status " + std::to_string(static_cast<int>(bd::DwNet::get_instance().get_net_status())) + ", prober status " +
        std::to_string(static_cast<int>(router->get_qos_prober()->get_status())) + ", " + std::to_string(router->get_qos_prober()->get_num_resolving()) +
        " resolving (NAT traversal), " + std::to_string(router->get_qos_prober()->get_num_probing()) + " probing (waiting for a reply)");
}

void finish_find(PlatformState& s, uint32_t code, const char* message, int64_t platform_code = 0)
{
    if (!s.find) return;
    FindOperation& f = *s.find;
    if (code != FERRITE_ONLINE_OK)
    {
        s.queue_completion(f.request, make_result(code, message, platform_code, code == FERRITE_ONLINE_TIMEOUT || code == FERRITE_ONLINE_NETWORK_ERROR));
        s.find.reset();
        return;
    }
    // The valid rows: those with a readable host address.
    std::vector<uint32_t> valid;
    for (uint32_t i = 0; i < f.host_addrs.size(); ++i)
        if (f.host_addrs[i]) valid.push_back(i);
    if (f.listener)
    {
        log_qos_state(s, "finish");
        for (bd::uint k = 0; k < f.listener->get_num_probes(); ++k)
        {
            const bd::QoSRemoteAddr& probed = f.listener->get_probe_addr(k);
            const std::string port = probed.m_addr ? std::to_string(probed.m_addr->get_public_addr().get_port()) : std::string("?");
            if (f.listener->did_probe_succeed(k))
            {
                const bd::QoSProbeInfo& hit = f.listener->get_success(k);
                s.log(FERRITE_ONLINE_LOG_INFO, "qos: probe " + std::to_string(k) + " (port " + port + ") REPLY after " + std::to_string(static_cast<int>(hit.m_latency * 1000.0f)) +
                    " ms, payload " + std::to_string(f.listener->get_full_payload_size(k)) + " bytes" + (hit.m_disabled ? ", host QoS disabled" : ""));
            }
            else
            {
                s.log(FERRITE_ONLINE_LOG_INFO, "qos: probe " + std::to_string(k) + " (port " + port + ") NO REPLY (" + (f.listener->get_num_failures() != 0 ? "traversal or retries failed" : "still running at the timeout") + ")");
            }
        }
    }
    PayloadBuilder b;
    const uint32_t head = b.reserve_struct<FerriteOnlineSearchPayload>();
    const uint32_t array = b.reserve_array<FerriteOnlineSessionResult>(static_cast<uint32_t>(valid.size()));
    for (uint32_t n = 0; n < valid.size(); ++n)
    {
        const uint32_t i = valid[n];
        const bd::RetailMatchMakingInfo& row = f.rows[i];
        JoinToken token;
        std::memcpy(token.id.ab, &row.m_GAME_SECURITY_ID, 8);
        std::memcpy(token.key.ab, row.m_GAME_SECURITY_KEY, 16);
        std::memcpy(token.common_addr, row.m_hostAddr, bd::CommonAddr::kSerializedSize);
        uint32_t ping_ms = std::numeric_limits<uint32_t>::max();
        std::string qos_payload_hex;
        if (f.listener)
            for (bd::uint k = 0; k < f.listener->get_num_probes(); ++k)
            {
                const bd::QoSRemoteAddr& probed = f.listener->get_probe_addr(k);
                if (probed.m_addr && *probed.m_addr == *f.host_addrs[i] && f.listener->did_probe_succeed(k))
                {
                    // QoSProbeInfo::m_latency is the packet's elapsed time (seconds, a float); unverified against a live reply.
                    ping_ms = static_cast<uint32_t>(std::max(0.0f, f.listener->get_success(k).m_latency * 1000.0f));
                    if (f.listener->get_full_payload_size(k) == 16) qos_payload_hex = wire::to_hex_lower(f.listener->get_full_payload(k), 16);
                    break;
                }
            }
        write_session_result(s, b, array, n, pack_join_token(token), &row, ping_ms, qos_payload_hex);
    }
    FerriteOnlineSearchPayload head_value{};
    head_value.results = FerriteOnlineSpan{array, static_cast<uint32_t>(valid.size() * sizeof(FerriteOnlineSessionResult))};
    b.write(head, head_value);
    s.queue_completion(f.request, make_result(FERRITE_ONLINE_OK), &b);
    s.find.reset();
}

void start_probes(PlatformState& s, FindOperation& f)
{
    const bd::uint count = f.task ? f.task->get_num_results() : 0;
    const bd::uint rows = std::min<bd::uint>(count, static_cast<bd::uint>(f.rows.size()));
    bd::Reference<bd::CommonAddr> local = bd::dw_get_local_common_addr();
    f.host_addrs.assign(rows, bd::Reference<bd::CommonAddr>());
    std::vector<bd::QoSHostInfo> hosts;
    for (bd::uint i = 0; i < rows; ++i)
    {
        const bd::RetailMatchMakingInfo& row = f.rows[i];
        f.host_addrs[i] = row.get_host_addr_as_common_addr(local);
        if (!f.host_addrs[i])
        {
            s.log(FERRITE_ONLINE_LOG_INFO, "qos: result " + std::to_string(i) + " has no readable host address, not probed");
            continue;
        }
        s.log(FERRITE_ONLINE_LOG_INFO, "qos: result " + std::to_string(i) + " host: " + describe_common_addr(*f.host_addrs[i]));
        bd::QoSHostInfo host;
        std::memcpy(host.sessionID.ab, &row.m_GAME_SECURITY_ID, 8);
        std::memcpy(host.keyExchangeKey.ab, row.m_GAME_SECURITY_KEY, 16);
        std::memcpy(host.hostAddress, row.m_hostAddr, bd::CommonAddr::kSerializedSize);
        hosts.push_back(host);
    }
    bd::SocketRouter* router = bd::NetImpl::get_instance().get_socket_router();
    if (hosts.empty() || router == nullptr || !local)
    {
        s.log(FERRITE_ONLINE_LOG_INFO, std::string("qos: no probe started (") + (hosts.empty() ? "no host with a readable address" : router == nullptr ? "no socket router" : "no local common address") + ")");
        finish_find(s, FERRITE_ONLINE_OK, nullptr);
        return;
    }
    f.listener = std::make_unique<bd::QoSMultiProbeListener>();
    const bd::uint started = bd::start_qos_probes(f.listener.get(), static_cast<bd::uint>(hosts.size()), hosts.data(), router->get_qos_prober(), local);
    if (started == 0)
    {
        s.log(FERRITE_ONLINE_LOG_WARNING, "qos: no probe could be started");
        finish_find(s, FERRITE_ONLINE_OK, nullptr); // no pings: the engine sees every host as "unknown ping"
        return;
    }
    s.log(FERRITE_ONLINE_LOG_INFO, "qos: " + std::to_string(started) + " of " + std::to_string(hosts.size()) + " probes started, local " + describe_common_addr(*local));
    log_qos_state(s, "start");
    f.probing = true;
    f.probe_started_us = s.now_us;
}
} // namespace

uint32_t sessions_find(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const FerriteOnlineSessionQuery* query)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0 || query == nullptr || query->struct_size < sizeof(FerriteOnlineSessionQuery)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (user != kLocalUserHandle || s.sign_in_state != FERRITE_ONLINE_SIGNED_IN || s.phase != LoginPhase::Connected) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (s.settings.dry_run && !s.settings.dry_run_allow_search) { s.log(FERRITE_ONLINE_LOG_INFO, "dry run: the session search is not started (set DryRun to false, or DryRunAllowSearch to true, to allow it)"); return FERRITE_ONLINE_ACCESS_DENIED; }
    if (s.settings.dry_run) s.log(FERRITE_ONLINE_LOG_INFO, "dry run: searching (DryRunAllowSearch); join and connect stay refused");
    if (s.find) return FERRITE_ONLINE_BUSY;
    auto operation = std::make_unique<FindOperation>();
    operation->request = request;
    operation->query = build_query(*query);
    operation->max_results = std::min<uint32_t>(query->max_results == 0 ? bd::MatchMaking::kMaxSessionResults : query->max_results, bd::MatchMaking::kMaxSessionResults);
    operation->rows.resize(operation->max_results);
    operation->started_us = s.now_us;
    // The search is the allowlisted (0x15, 5) task; an empty task means the lobby is not connected or the dispatcher refused the pair.
    operation->task = bd::dw_find_sessions(0, operation->query, operation->rows.data(), operation->max_results);
    if (!operation->task) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    s.find = std::move(operation);
    return FERRITE_ONLINE_PENDING;
}

uint32_t sessions_join(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const FerriteOnlineSessionId* session)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0 || session == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (user != kLocalUserHandle || s.sign_in_state != FERRITE_ONLINE_SIGNED_IN) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (s.settings.dry_run) { s.log(FERRITE_ONLINE_LOG_INFO, "dry run: the session join is refused (set DryRun to false to allow it)"); return FERRITE_ONLINE_ACCESS_DENIED; }
    JoinToken token;
    if (!unpack_join_token(session->bytes, session->size, &token) || session->platform != s.platform_index) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (!s.net_started) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    if (!s.joined_token.empty() && s.joined_token != pack_join_token(token)) return FERRITE_ONLINE_BUSY;
    if (!bd::DwNet::get_instance().ensure_sec_id_and_key(token.id, token.key))
    {
        s.log(FERRITE_ONLINE_LOG_WARNING, "join refused: the security id is registered with another key");
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    s.joined_token = pack_join_token(token);
    PayloadBuilder b;
    const uint32_t at = b.reserve_struct<FerriteOnlineSessionResult>();
    write_session_result(s, b, at, 0, s.joined_token, nullptr, std::numeric_limits<uint32_t>::max());
    s.queue_completion(request, make_result(FERRITE_ONLINE_OK), &b);
    return FERRITE_ONLINE_PENDING;
}

uint32_t sessions_leave(DemonwarePlatform& p, FerriteOnlineRequestId, const FerriteOnlineSessionId* session)
{
    PlatformState& s = st(p);
    JoinToken token;
    if (session == nullptr || !unpack_join_token(session->bytes, session->size, &token)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (s.joined_token != pack_join_token(token)) return FERRITE_ONLINE_NOT_FOUND;
    bd::DwNet::get_instance().unregister_sec_id_and_key(token.id);
    s.joined_token.clear();
    return FERRITE_ONLINE_OK;
}

uint32_t sessions_get_game_host(DemonwarePlatform& p, const FerriteOnlineSessionId* session, FerriteOnlineEndpoint* out)
{
    PlatformState& s = st(p);
    JoinToken token;
    if (out == nullptr || session == nullptr || !unpack_join_token(session->bytes, session->size, &token)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    *out = make_game_host(s, pack_join_token(token));
    return FERRITE_ONLINE_OK;
}

void sessions_pump(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (!s.find) return;
    FindOperation& f = *s.find;
    if (!f.probing)
    {
        const bd::TaskStatus status = f.task->get_status();
        if (status == bd::TaskStatus::Pending)
        {
            if ((s.now_us - f.started_us) / 1000ull > s.settings.search_timeout_ms) finish_find(s, FERRITE_ONLINE_TIMEOUT, "the session search timed out");
            return;
        }
        if (status == bd::TaskStatus::Done && f.task->get_error_code() == bd::LobbyErrorCode::NoError)
        {
            // Retail starts QoS probes only once dwNet is STARTED_ONLINE (Live_StartQoSProbe 007f50f0): wait for the NAT / IP discovery up to 10 s.
            if (bd::DwNet::get_instance().get_net_status() != bd::DwNetStatus::StartedOnline && !f.qos_wait_logged)
            {
                f.qos_wait_logged = true;
                f.qos_wait_started_us = s.now_us;
                s.log(FERRITE_ONLINE_LOG_INFO, "qos: waiting for dwNet to finish starting online (status " + std::to_string(static_cast<int>(bd::DwNet::get_instance().get_net_status())) + ")");
            }
            if (bd::DwNet::get_instance().get_net_status() != bd::DwNetStatus::StartedOnline && f.qos_wait_logged && (s.now_us - f.qos_wait_started_us) / 1000ull < 10000ull) return;
            start_probes(s, f);
            return;
        }
        const bd::LobbyErrorCode error = f.task->get_error_code();
        finish_find(s, status == bd::TaskStatus::TimedOut ? FERRITE_ONLINE_TIMEOUT : FERRITE_ONLINE_PLATFORM_ERROR, bd::lobby_error_code_to_string(error),
            static_cast<int64_t>(error));
        return;
    }
    if (f.listener->is_complete() || (s.now_us - f.probe_started_us) / 1000ull > s.settings.probe_timeout_ms) finish_find(s, FERRITE_ONLINE_OK, nullptr);
}

void sessions_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    if (s.find && s.find->request == request) s.find.reset(); // the engine already completed the request as Cancelled
}

void sessions_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    s.find.reset();
    s.session_keys.clear();
    if (!s.joined_token.empty())
    {
        JoinToken token;
        if (unpack_join_token(s.joined_token.data(), static_cast<uint32_t>(s.joined_token.size()), &token)) bd::DwNet::get_instance().unregister_sec_id_and_key(token.id);
        s.joined_token.clear();
    }
}
} // namespace detail
} // namespace online_demonware
