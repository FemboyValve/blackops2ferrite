// Internal state and helpers of the DEMONWARE platform adapter (chunk C5a). Shared by src/platform_*.cpp and demonware_platform.cpp; nothing here is
// visible to the engine.
//
// What the adapter implements of the engine ABI (ferrite_online_platform_abi.h, contract 1.1), and how it maps onto the ported Demonware stack:
//  * Identity   one local user (handle 1). login() = the client's connection state machine (recomp Game/Client/src/PC/cl_party_pc/cl_live_base_client.cpp,
//               ClientOnlineConnection::pump): DNS of the auth host -> Steam ticket through the engine (host->request_external_ticket, see below) ->
//               AuthService::authorize_steam -> DNS of the lobby host -> LobbyService::connect -> signed in.
//  * Sessions   find() = the public matchmaking SEARCH (service 0x15 task 5) + QoS probes of the hosts found; join() of a MATCH session registers the
//               session's security id / key with dwNet (the "join token", see below); leave(). Hosting (create, set_*, kick ...) is NotSupported.
//  * Connections connect() / send_batch() / receive_any() / status() / close() over dwNet (the socket router: NAT traversal + DTLS + datagrams).
//
// The JOIN TOKEN (workaround for an ABI gap, listed in Docs/DemonwarePort.md section 11): the ABI has no opaque platform address, so the bytes of a
// FerriteOnlineSessionId / PLATFORM_PEER endpoint id are  [0..8) session security id | [8..24) security key | [24..61) serialized CommonAddr (37 bytes).
//
// The APP TICKET SEAM: AuthService::get_steam_request_data() yields 88 bytes (cookie key + account name) the identity platform's ENCRYPTED APP TICKET must
// be bound to. The adapter asks the platform that issued the sign-in credentials (credentials.platform_name) through host->request_external_ticket2 with the
// audience kind FERRITE_ONLINE_AUDIENCE_APP_DATA and those 88 bytes, and expects the FerriteOnlineTicketPayload bytes to be the encrypted app ticket (src/login_flow.*).
// The account id comes from the Demonware auth reply (AuthTicket::m_userID), the account name from the credentials' display name; neither is ever guessed.
#pragma once

#include "bd/core/get_host_by_name.hpp"
#include "bd/dw/dw_net.hpp"
#include "bd/dw/dw_utils.hpp"
#include "bd/dw/dw_qos.hpp"
#include "bd/lobby/match_making.hpp"
#include "demonware_platform.hpp"
#include "login_flow.hpp"
#include "platform_wire.hpp"
#include "population_reader.hpp"
#include "presence_publisher.hpp"
#include "storage_reader.hpp"

#include <array>
#include <cstdint>
#include <deque>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

namespace online_demonware
{
inline constexpr uint32_t kLocalUserHandle = 1;
inline constexpr uint32_t kJoinTokenSize = 61; // 8 + 16 + 37
inline constexpr uint32_t kPeerIdSize = 45;    // 8 + 37: security id + serialized common address, the id of a peer or a game host (the key stays in PlatformState::session_keys)
inline constexpr uint32_t kAuthTitleServiceId = 0x11;

// ---- results and payloads ---------------------------------------------------------------------------------------------------
inline FerriteOnlineResult make_result(uint32_t code, const char* message = nullptr, int64_t platform_code = 0, bool retryable = false)
{
    FerriteOnlineResult r;
    std::memset(&r, 0, sizeof(r));
    r.code = code;
    r.platform_code = platform_code;
    r.retryable = retryable ? 1 : 0;
    if (message != nullptr)
    {
        std::strncpy(r.message, message, sizeof(r.message) - 1);
        r.message[sizeof(r.message) - 1] = '\0';
    }
    return r;
}

// Flat self-relative payload builder (spans from the payload start, 8 byte aligned offsets).
class PayloadBuilder
{
public:
    uint32_t reserve(uint32_t size)
    {
        const size_t aligned = (buf_.size() + 7u) & ~static_cast<size_t>(7u);
        buf_.resize(aligned + size, 0);
        return static_cast<uint32_t>(aligned);
    }
    template <class T> uint32_t reserve_struct() { return reserve(static_cast<uint32_t>(sizeof(T))); }
    template <class T> uint32_t reserve_array(uint32_t count) { return reserve(static_cast<uint32_t>(sizeof(T)) * count); }
    FerriteOnlineSpan add_bytes(const void* data, uint32_t size)
    {
        if (data == nullptr || size == 0) return FerriteOnlineSpan{0, 0};
        const uint32_t offset = reserve(size);
        std::memcpy(buf_.data() + offset, data, size);
        return FerriteOnlineSpan{offset, size};
    }
    FerriteOnlineSpan add_string(const std::string& text) { return add_bytes(text.data(), static_cast<uint32_t>(text.size())); }
    template <class T> void write(uint32_t offset, const T& value) { std::memcpy(buf_.data() + offset, &value, sizeof(T)); }
    template <class T> void write_element(uint32_t array_offset, uint32_t index, const T& value)
    {
        std::memcpy(buf_.data() + array_offset + static_cast<size_t>(index) * sizeof(T), &value, sizeof(T));
    }
    const std::vector<uint8_t>& bytes() const { return buf_; }

private:
    std::vector<uint8_t> buf_;
};

inline std::string to_string(FerriteOnlineStr s) { return (s.data != nullptr && s.size != 0) ? std::string(s.data, s.size) : std::string(); }

// Copies text into a caller buffer: *needed = size + 1. OK when it fits, else INVALID_ARGUMENT and the buffer is untouched.
inline uint32_t write_text(const std::string& text, char* buffer, uint32_t capacity, uint32_t* needed)
{
    const uint32_t required = static_cast<uint32_t>(text.size()) + 1u;
    if (needed != nullptr) *needed = required;
    if (buffer == nullptr || capacity < required) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memcpy(buffer, text.data(), text.size());
    buffer[text.size()] = '\0';
    return FERRITE_ONLINE_OK;
}

// ---- settings (project settings JSON of the plugin; flat key lookup, the first occurrence wins) ------------------------------
bool json_find_string(const std::string& json, const char* key, std::string* out);
bool json_find_int(const std::string& json, const char* key, int64_t* out);
bool json_find_bool(const std::string& json, const char* key, bool* out); // true / false (or 1 / 0)

struct Settings
{
    // Defaults mirror the retail client's online setup (Docs/DemonwarePort.md section 11); every value is overridable by the project settings.
    uint32_t title_id = 0x47dd;
    std::string auth_host = "ops2-pc-auth.prod.demonware.net";
    std::string lobby_host = "ops2-pc-lobby.prod.demonware.net";
    uint16_t lobby_port = 0xc02;
    std::string game_install_path;
    bool zombies = false; // key / product selection of exe_keys (t6zm.exe instead of t6mp.exe)
    uint32_t search_timeout_ms = 30000;
    // The QoS step of a search: NAT traversal (stage 1: 4 tries 0.9 s apart, stage 2: 6, stage 3: 4) then up to 4 requests 0.9 s apart can take about 16 s when the host does not
    // answer the first direct probe, so the default leaves room for it; the search ends as soon as every probe answered or failed ("QosTimeoutMs").
    uint32_t probe_timeout_ms = 20000;
    // Dry run (default ON): sign in, report, log each step and the account id, then stop. Search, join and connect are refused (ACCESS_DENIED).
    // Set "DryRun": false in the plugin settings to allow them.
    bool dry_run = true;
    // Dry run that may search ('DryRunAllowSearch', default OFF): the session search (read only) runs so results and pings can be seen;
    // join and connect stay refused. Ignored when DryRun is off.
    bool dry_run_allow_search = false;
    // Transport probe ("ProbeAfterAssociation", default OFF): right after an outbound association connects, one non-connectionless 6 zero byte packet is sent over it. A dedicated
    // host answers any such packet from an unknown address with a connectionless "disconnect" (sv_main_mp.cpp:1110-1113, SV_PacketEvent): a reply proves the DTLS DATA path and
    // the Sys framing work end to end, silence proves the host drops our DATA. Nothing else is sent and nothing is uploaded.
    bool probe_after_association = false;
    // StorageV1 (read only): the largest file one read returns and how long a read or listing may take ("StorageMaxFileBytes", "StorageTimeoutMs").
    uint32_t storage_max_file_bytes = FERRITE_ONLINE_MAX_STORAGE_FILE_BYTES;
    uint32_t storage_timeout_ms = 30000;
    // "RequireInstalledGame": true makes create_context fail (ACCESS_DENIED, with the reason) unless the installed retail executable
    // validates (exe_keys structural check of the key rows). A game offering the retail setup as a choice uses it to refuse to start it.
    bool require_installed_game = false;
};

// ---- operations in flight -----------------------------------------------------------------------------------------------------
enum class LoginPhase
{
    Idle,
    DnsAuth,
    WaitingTicket,
    Authorizing,
    DnsLobby,
    Connecting,
    ReportingConsole, // retail's reportConsoleDetails (service 0x26 task 4) after the lobby connected, up to 4 submissions
    Connected,
};

struct QueuedEvent
{
    uint32_t kind = FERRITE_ONLINE_EVENT_COMPLETED;
    FerriteOnlineRequestId request = 0;
    FerriteOnlineResult result{};
    std::vector<uint8_t> payload;
};

struct FindOperation
{
    FerriteOnlineRequestId request = 0;
    bd::MatchMakingQuery query;
    std::vector<bd::RetailMatchMakingInfo> rows;
    bd::Reference<bd::RemoteTask> task;
    bool probing = false;
    uint64_t started_us = 0;
    uint64_t probe_started_us = 0;
    std::unique_ptr<bd::QoSMultiProbeListener> listener;
    std::vector<bd::Reference<bd::CommonAddr>> host_addrs; // one per row that has a valid host address (null otherwise)
    uint32_t max_results = 0;
    uint64_t qos_wait_started_us = 0; // the search found its rows while dwNet was still starting online: probes wait (retail starts them only when STARTED_ONLINE)
    bool qos_wait_logged = false;
};

enum class ConnState : uint32_t
{
    Connecting = FERRITE_ONLINE_CONNECTION_CONNECTING,
    Connected = FERRITE_ONLINE_CONNECTION_CONNECTED,
    Closed = FERRITE_ONLINE_CONNECTION_CLOSED,
    Incoming = 100, // an inbound association the engine has not accepted yet (reported to the engine as CONNECTING; datagrams wait in `pending`)
};

struct ConnectionEntry
{
    FerriteOnlineConnection handle = 0;
    FerriteOnlineRequestId request = 0; // the connect request, 0 once completed
    bd::DwNetAdr adr;
    bd::SecurityID sec_id;
    ConnState state = ConnState::Connecting;
    uint32_t receive_group = 0;
    FerriteOnlineEndpoint endpoint{};
    uint64_t started_us = 0;
    // Transport port (E3): one dwNet association (adr) carries several logical connections, one per purpose ("party", "game"), because retail has ONE socket and
    // splits by packet content (platform_wire.hpp). `incoming` entries were created by an inbound packet of an unknown (adr, purpose) pair.
    wire::Purpose purpose = wire::Purpose::Game;
    bool incoming = false;
    bool probed = false;                        // the transport probe was sent on this association
    int last_task_status = -1;                  // the last dwNet connection task status that was logged (state changes are logged once)
    int peer_netsrc = -1;                       // the sender nibble of the last packet received on this association (-1 none): the target nibble of our replies
    std::deque<std::vector<uint8_t>> pending;   // Incoming only: payloads received before accept() (at most kMaxPendingInbound)
};
inline constexpr size_t kMaxPendingInbound = 16;

struct RejectedPeer
{
    uint32_t in_addr = 0;
    wire::Purpose purpose = wire::Purpose::Game;
    uint64_t until_us = 0;
};

struct ReceivedMessage
{
    FerriteOnlineConnection connection = 0;
    uint32_t receive_group = 0;
    std::vector<uint8_t> data;
};

struct PlatformState
{
    const FerriteOnlineHostV1* host = nullptr;
    uint16_t platform_index = 0;
    Settings settings;
    std::string settings_json;
    FerriteOnlineContext context = 0;
    uint64_t now_us = 0;

    // identity
    uint32_t sign_in_state = FERRITE_ONLINE_SIGNED_OUT;
    uint64_t user_id_value = 0; // the Demonware account id of the auth reply (AuthTicket::m_userID), 0 until authenticated
    std::string account_name;   // the display name of the sign-in credentials (PII), empty until a sign-in started
    std::string ticket_issuer;  // the platform whose app ticket authenticates the account

    // login
    LoginPhase phase = LoginPhase::Idle;
    FerriteOnlineRequestId login_request = 0;
    FerriteOnlineRequestId ticket_request = 0;
    uint64_t next_internal_request = 1;
    std::unique_ptr<bd::GetHostByName> dns;
    bd::InetAddr auth_addr;
    uint64_t phase_started_us = 0;
    bool net_started = false;
    bd::Reference<bd::RemoteTask> console_report;
    uint32_t console_report_attempts = 0;

    // sessions / connections
    std::unique_ptr<FindOperation> find;
    std::vector<uint8_t> joined_token;
    // security keys of the sessions a search returned (security id bytes -> key): the endpoint ids carry no key, connect() registers it (Xenon_RegisterRemoteXenon 00712a00)
    std::unordered_map<std::string, std::array<uint8_t, 16>> session_keys;
    FerriteOnlineConnection next_connection = 1;
    std::vector<ConnectionEntry> connections;
    std::deque<ReceivedMessage> received;
    // listen(purpose, group): the purposes inbound associations may open, and the receive group of each (platform_connections.cpp)
    std::unordered_map<std::string, uint32_t> listeners;
    std::vector<RejectedPeer> rejected_peers; // refused (adr, purpose) pairs stay silent for a while
    std::unordered_map<uint64_t, std::vector<uint8_t>> outstanding; // message memory handed to the engine, freed by release()
    uint64_t next_message_handle = 1;
    std::deque<QueuedEvent> events;

    // storage (platform_storage.cpp): created on the first call
    std::unique_ptr<StorageReader> storage;
    // population counts (platform_population.cpp): created on the first call
    std::unique_ptr<PopulationReader> population;
    // presence context (platform_presence.cpp): created on the first call
    std::unique_ptr<PresencePublisher> presence;

    void queue_completion(FerriteOnlineRequestId request, const FerriteOnlineResult& result, const PayloadBuilder* payload = nullptr);
    void queue_event(uint32_t kind, const PayloadBuilder* payload = nullptr);
    void flush_events();
    void log(uint32_t level, const std::string& text) const;
    void log_pii(uint32_t level, const std::string& text) const; // dropped by the engine unless PII logging is on
};

// ---- join token ---------------------------------------------------------------------------------------------------------------
struct JoinToken
{
    bd::SecurityID id;
    bd::SecurityKey key;
    uint8_t common_addr[bd::CommonAddr::kSerializedSize] = {};
};
std::vector<uint8_t> pack_join_token(const JoinToken& token);
std::vector<uint8_t> pack_peer_id(const JoinToken& token); // kPeerIdSize bytes: security id + common address, no key
bool unpack_join_token(const uint8_t* bytes, uint32_t size, JoinToken* out);
FerriteOnlineUserId make_peer_id(uint16_t platform, const std::vector<uint8_t>& token);
FerriteOnlineSessionId make_session_id(uint16_t platform, const std::vector<uint8_t>& token);

// ---- service entry points (platform_core.cpp / platform_sessions.cpp / platform_connections.cpp), called by the tables in platform_tables.cpp ------
namespace detail
{
// core
uint32_t core_initialize(DemonwarePlatform& p, const FerriteOnlineHostV1* host, FerriteOnlineResult* out);
void core_shutdown(DemonwarePlatform& p);
uint32_t core_create_context(DemonwarePlatform& p, uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out, FerriteOnlineResult* r);
void core_destroy_context(DemonwarePlatform& p, FerriteOnlineContext context);
void core_pump(DemonwarePlatform& p, uint64_t now_us);
void core_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
uint32_t core_has_capability(DemonwarePlatform& p, FerriteOnlineContext context, uint32_t capability);
uint32_t core_get_limits(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineLimits* out);
void core_on_host_completion(DemonwarePlatform& p, FerriteOnlineRequestId request, const FerriteOnlineResult* result, const uint8_t* payload, uint32_t size);
// identity
uint32_t identity_enumerate_local_users(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineLocalUser* out, uint32_t capacity);
FerriteOnlineLocalUser identity_primary_local_user(DemonwarePlatform& p, FerriteOnlineContext context);
uint32_t identity_sign_in_state(DemonwarePlatform& p, FerriteOnlineLocalUser user);
uint32_t identity_user_id(DemonwarePlatform& p, FerriteOnlineLocalUser user, FerriteOnlineUserId* out);
uint32_t identity_display_name(DemonwarePlatform& p, FerriteOnlineLocalUser user, uint32_t* out_kind, char* buffer, uint32_t capacity, uint32_t* needed);
uint32_t identity_display_name_for(DemonwarePlatform& p, const FerriteOnlineUserId* target, char* buffer, uint32_t capacity, uint32_t* needed);
uint32_t identity_user_id_to_text(DemonwarePlatform& p, const FerriteOnlineUserId* id, char* buffer, uint32_t capacity, uint32_t* needed);
uint32_t identity_user_id_from_text(DemonwarePlatform& p, FerriteOnlineStr text, FerriteOnlineUserId* out);
uint32_t identity_login(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineCredentials* credentials);
uint32_t identity_logout(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineLocalUser user);
// sessions
uint32_t sessions_find(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineSessionQuery* query);
uint32_t sessions_join(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineSessionId* session);
uint32_t sessions_leave(DemonwarePlatform& p, FerriteOnlineRequestId request, const FerriteOnlineSessionId* session);
uint32_t sessions_get_game_host(DemonwarePlatform& p, const FerriteOnlineSessionId* session, FerriteOnlineEndpoint* out);
void sessions_pump(DemonwarePlatform& p);
void sessions_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
void sessions_shutdown(DemonwarePlatform& p);
// connections
uint32_t connections_listen(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineStr purpose, uint32_t receive_group);
uint32_t connections_stop_listening(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineStr purpose);
uint32_t connections_accept(DemonwarePlatform& p, FerriteOnlineConnection connection);
uint32_t connections_local_location(DemonwarePlatform& p, FerriteOnlineContext context, uint8_t* buffer, uint32_t capacity, uint32_t* needed);
uint32_t connections_reject(DemonwarePlatform& p, FerriteOnlineConnection connection, uint32_t reason);
uint32_t connections_connect(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineEndpoint* remote, uint32_t receive_group);
void connections_close(DemonwarePlatform& p, FerriteOnlineConnection connection, uint32_t reason, FerriteOnlineStr text);
uint32_t connections_remote_identity(DemonwarePlatform& p, FerriteOnlineConnection connection, FerriteOnlineUserId* out);
void connections_send_batch(DemonwarePlatform& p, FerriteOnlineContext context, const FerriteOnlineOutgoingMessage* messages, uint32_t count,
    uint32_t* out_results);
uint32_t connections_receive_any(DemonwarePlatform& p, FerriteOnlineContext context, uint32_t receive_group, FerriteOnlineIncomingMessage* out,
    uint32_t capacity);
void connections_release(DemonwarePlatform& p, const FerriteOnlineIncomingMessage* messages, uint32_t count);
void connections_flush(DemonwarePlatform& p, FerriteOnlineConnection connection);
uint32_t connections_status(DemonwarePlatform& p, FerriteOnlineConnection connection, FerriteOnlineConnectionStatus* out);
void connections_pump(DemonwarePlatform& p);
void connections_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
void connections_shutdown(DemonwarePlatform& p);
// storage (platform_storage.cpp): read only, over the allowlisted bdStorage read tasks
uint32_t storage_read_title_file(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineStr name);
uint32_t storage_read_user_file(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineUserId* owner, FerriteOnlineStr name);
uint32_t storage_list_title_files(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineStr prefix);
void storage_pump(DemonwarePlatform& p);
void storage_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
void storage_shutdown(DemonwarePlatform& p);
// population counts (platform_population.cpp): read only, over the allowlisted bdGroup::getGroupCounts task
uint32_t population_query_counts(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const uint32_t* ids,
    uint32_t count);
void population_pump(DemonwarePlatform& p);
void population_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
void population_shutdown(DemonwarePlatform& p);

// presence context (platform_presence.cpp): publish only, over the ONE allowlisted write task bdRichPresenceService::setInfo (owner decision 2026-12-04)
uint32_t presence_set_context(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, FerriteOnlineBlob data);
void presence_pump(DemonwarePlatform& p);
void presence_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request);
void presence_shutdown(DemonwarePlatform& p);
// tables (platform_tables.cpp)
void fill_service_tables(FerriteOnlinePlatformV1& table);
} // namespace detail
} // namespace online_demonware
