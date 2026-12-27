// The "STEAM" online platform: implements FerriteOnlinePlatformV1 (ferrite_online_platform_abi.h) over the Steamworks flat API
// that steam_loader.cpp resolves at runtime. One instance per process (the plugin's process-scoped instance).
//
// Threading: the control plane (everything but the Connections data plane) runs on the engine main thread, as does pump().
// The data plane (con_send_batch / con_receive_any / con_release / con_flush / con_status) runs on the engine online I/O
// thread concurrently with the main thread, which is what io_threading = FREE_THREADED declares. That is sound because
// the Steam networking sockets and utils interfaces are called from both threads with no shared plugin state except the
// connection tables below, which conn_mu_ guards. The isteamnetworkingsockets.h comments confirm the library's own
// cross-thread contract for the parts the header states (status callbacks "invoked at any time from any thread", messages
// may be Release()d from any thread); the remaining calls are the documented thread-safe sockets API of the library.
#pragma once

#include "common.hpp"
#include "encrypted_app_ticket.hpp"
#include "product_selection.hpp"
#include "runtime_plugin_api.hpp"
#include "steam_loader.hpp"

#include <atomic>
#include <functional>
#include <map>
#include <mutex>
#include <set>
#include <string>
#include <unordered_map>
#include <vector>

namespace online_steam
{
constexpr uint32_t kMaxLobbyMembers = 250;            // documented Steam lobby member cap
constexpr uint32_t kMaxLobbyKeyBytes = 255;           // k_nMaxLobbyKeyLength
constexpr uint32_t kMaxLobbyValueBytes = 8192;        // k_cubChatMetadataMax
constexpr uint32_t kAttributeKeyBytes = kMaxLobbyKeyBytes - 2;   // minus the "a." / "n." / "m." prefix
constexpr uint32_t kAttributeValueBytes = kMaxLobbyValueBytes - 2; // minus the type prefix ("s:" ...)
constexpr uint32_t kMaxTicketBytes = 1024;
constexpr uint32_t kGameConnectionBlobBytes = 0x800; // the buffer InitiateGameConnection fills
constexpr uint32_t kMaxChatMessageBytes = 4096;       // lobby chat body limit ("up to 4k")
constexpr uint32_t kMaxPurposeBytes = 32;

struct ContextState
{
    FerriteOnlineContext id = 0;
    uint32_t role = 0;
    FerriteOnlineLocalUser user = 0; // the one local user (the dedicated server identity for GAME_SERVER)
    ISteamNetworkingSockets* sockets = nullptr;
    HSteamPipe pipe = 0;
    bool user_added_posted = false;
    std::unordered_map<uint32_t, HSteamNetPollGroup> poll_groups; // receive group -> poll group (conn_mu_)
};

struct EncodedAttribute
{
    std::string key;
    uint32_t type = 0;
    std::string value;        // type prefixed: "s:text", "i:123", "d:1.5", "b:1"
    bool has_numeric = false; // an INT64 in int range / BOOL also gets a plain numeric twin ("n.<key>") for numeric filters
    int32_t numeric = 0;
};

enum class CallKind { CreateLobby, JoinLobby, LobbyList, EncryptedAppTicket };
struct PendingCall
{
    CallKind kind = CallKind::CreateLobby;
    FerriteOnlineRequestId request = 0;
    FerriteOnlineContext context = 0;
    uint32_t session_kind = 0;
    uint32_t max_members = 0;
    bool join_in_progress = true;
    bool presence = false;
    std::string bucket;
    std::vector<EncodedAttribute> attributes;
    uint64_t lobby = 0;
    uint32_t max_results = 0;
    uint64_t ticket_handle = 0; // EncryptedAppTicket: the handle handed out with the ticket
};

struct LobbyState
{
    uint64_t id = 0;
    FerriteOnlineContext context = 0;
    uint32_t kind = FERRITE_ONLINE_SESSION_MATCH;
    bool join_in_progress = true;
    bool in_progress = false;
    bool leaving = false;
    uint64_t owner = 0;
    std::string game_host;                       // the "ferrite_game_host" text last seen
    std::map<std::string, std::string> attrs;    // last seen session attributes (plain key -> encoded value)
    std::set<std::string> local_member_keys;     // member attribute keys the local user published
};

struct TicketPending
{
    FerriteOnlineRequestId request = 0;
    FerriteOnlineContext context = 0;
    uint64_t handle = 0;
    uint32_t role = 0;
    std::vector<uint8_t> bytes;
};
// game_connection: an InitiateGameConnection blob (no Steam ticket handle); cancelling it terminates the game connection.
struct TicketRecord { uint32_t role = 0; HAuthTicket ticket = 0; bool game_connection = false; };
struct VerifyPending { FerriteOnlineRequestId request = 0; FerriteOnlineContext context = 0; uint64_t claimed = 0; };

struct Listener
{
    HSteamListenSocket handle = 0;
    FerriteOnlineContext context = 0;
    std::string purpose;
    uint32_t group = 0;
};

struct Connection
{
    uint64_t id = 0;
    HSteamNetConnection handle = 0;
    FerriteOnlineContext context = 0;
    HSteamListenSocket listen = 0;
    uint32_t group = 0;
    bool outbound = false;
    bool connected = false;
    FerriteOnlineRequestId request = 0; // outbound connect awaiting completion
    uint64_t remote_steam = 0;
    std::string purpose;
};

class SteamPlatform
{
public:
    SteamPlatform();

    // Runtime plugin glue (plugin_module.cpp).
    void configure(const ferrite::RuntimePluginHostV2& host);
    const FerriteOnlinePlatformV1& platform_table() const { return table_; }
    FerriteOnlinePlatformV1& mutable_table() { return table_; }

    // ---- platform table ----------------------------------------------------------------------------------------------
    uint32_t pre_init(const FerriteOnlineHostV1* host, uint32_t* out_should_exit, FerriteOnlineResult* out_result);
    uint32_t initialize(const FerriteOnlineHostV1* host, FerriteOnlineResult* out_result);
    void shutdown();
    uint32_t create_context(uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out_context,
        FerriteOnlineResult* out_result);
    void destroy_context(FerriteOnlineContext context);
    void pump(uint64_t now_us);
    void cancel(FerriteOnlineRequestId request);
    uint32_t has_capability(FerriteOnlineContext context, uint32_t capability);
    uint32_t get_limits(FerriteOnlineContext context, FerriteOnlineLimits* out);
    void on_host_completion(FerriteOnlineRequestId request, const FerriteOnlineResult* result, const uint8_t* payload, uint32_t payload_size);

    // ---- identity ----------------------------------------------------------------------------------------------------
    uint32_t id_enumerate_local_users(FerriteOnlineContext context, FerriteOnlineLocalUser* out, uint32_t capacity);
    FerriteOnlineLocalUser id_primary_local_user(FerriteOnlineContext context);
    uint32_t id_sign_in_state(FerriteOnlineLocalUser user);
    uint32_t id_user_id(FerriteOnlineLocalUser user, FerriteOnlineUserId* out);
    uint32_t id_display_name(FerriteOnlineLocalUser user, uint32_t* out_kind, char* buffer, uint32_t capacity, uint32_t* needed);
    uint32_t id_display_name_for(FerriteOnlineLocalUser viewer, const FerriteOnlineUserId* target, char* buffer, uint32_t capacity,
        uint32_t* needed);
    uint32_t id_user_id_to_text(const FerriteOnlineUserId* id, char* buffer, uint32_t capacity, uint32_t* needed);
    uint32_t id_user_id_from_text(FerriteOnlineStr text, FerriteOnlineUserId* out);
    uint32_t id_login(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
        const FerriteOnlineCredentials* credentials);

    // ---- auth --------------------------------------------------------------------------------------------------------
    uint32_t auth_request_ticket(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlineAudience* audience);
    uint32_t request_game_connection_blob(ContextState& ctx, FerriteOnlineRequestId request, const FerriteOnlineAudience* audience);
    void auth_cancel_ticket(FerriteOnlineTicketHandle ticket);
    uint32_t request_encrypted_app_ticket(ContextState& ctx, FerriteOnlineRequestId request, FerriteOnlineLocalUser user,
        const FerriteOnlineAudience* audience);
    uint32_t auth_begin_verify(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineBlob ticket,
        const FerriteOnlineUserId* claimed, const FerriteOnlineAudience* audience);
    void auth_end_verify(FerriteOnlineContext context, const FerriteOnlineUserId* user);

    // ---- privileges / moderation -------------------------------------------------------------------------------------
    uint32_t priv_check(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, uint32_t privilege, uint32_t flags);
    uint32_t mod_can_communicate(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlineUserId* targets,
        uint32_t count);
    uint32_t mod_query_block_list(FerriteOnlineRequestId request, FerriteOnlineLocalUser user);
    uint32_t mod_is_blocked(FerriteOnlineLocalUser user, const FerriteOnlineUserId* target);

    // ---- sessions ----------------------------------------------------------------------------------------------------
    uint32_t ses_create(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
        const FerriteOnlineSessionSettings* settings);
    uint32_t ses_join(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
        const FerriteOnlineSessionId* session);
    uint32_t ses_leave(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session);
    uint32_t ses_find(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
        const FerriteOnlineSessionQuery* query);
    uint32_t ses_set_attributes(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        const FerriteOnlineAttribute* attributes, uint32_t count);
    uint32_t ses_set_member_attributes(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        const FerriteOnlineAttribute* attributes, uint32_t count);
    uint32_t ses_set_visibility(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        FerriteOnlineSessionVisibility visibility);
    uint32_t ses_set_in_progress(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session, uint32_t in_progress);
    uint32_t ses_set_game_host(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        const FerriteOnlineEndpoint* host);
    uint32_t ses_transfer_owner(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        const FerriteOnlineUserId* member);
    uint32_t ses_send_message(const FerriteOnlineSessionId* session, FerriteOnlineBlob bytes);
    uint32_t ses_register_players(FerriteOnlineRequestId request, const FerriteOnlineSessionId* session,
        const FerriteOnlineUserId* players, uint32_t count, uint32_t registered);
    uint32_t ses_get_owner(const FerriteOnlineSessionId* session, FerriteOnlineUserId* out);
    uint32_t ses_get_members(const FerriteOnlineSessionId* session, FerriteOnlineUserId* out, uint32_t capacity);
    uint32_t ses_get_attributes(const FerriteOnlineSessionId* session, const FerriteOnlineUserId* member, uint8_t* buffer,
        uint32_t capacity, uint32_t* needed, uint32_t* out_count);
    uint32_t ses_get_game_host(const FerriteOnlineSessionId* session, FerriteOnlineEndpoint* out);

    // ---- connections -------------------------------------------------------------------------------------------------
    uint32_t con_listen(FerriteOnlineContext context, FerriteOnlineStr purpose, uint32_t receive_group);
    uint32_t con_stop_listening(FerriteOnlineContext context, FerriteOnlineStr purpose);
    uint32_t con_connect(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
        const FerriteOnlineEndpoint* remote, uint32_t receive_group);
    uint32_t con_accept(FerriteOnlineConnection connection);
    uint32_t con_reject(FerriteOnlineConnection connection, uint32_t reason);
    void con_close(FerriteOnlineConnection connection, uint32_t reason, FerriteOnlineStr text);
    uint32_t con_configure_lanes(FerriteOnlineConnection connection, uint32_t lane_count, const int32_t* priorities,
        const uint16_t* weights);
    uint32_t con_remote_identity(FerriteOnlineConnection connection, FerriteOnlineUserId* out);
    uint32_t con_local_location(FerriteOnlineContext context, uint8_t* buffer, uint32_t capacity, uint32_t* needed);
    uint32_t con_estimate_ping(FerriteOnlineContext context, FerriteOnlineBlob remote_location, uint32_t* out_ping_ms);
    void con_send_batch(FerriteOnlineContext context, const FerriteOnlineOutgoingMessage* messages, uint32_t count,
        uint32_t* out_results);
    uint32_t con_receive_any(FerriteOnlineContext context, uint32_t receive_group, FerriteOnlineIncomingMessage* out,
        uint32_t capacity);
    void con_release(const FerriteOnlineIncomingMessage* messages, uint32_t count);
    void con_flush(FerriteOnlineConnection connection);
    uint32_t con_status(FerriteOnlineConnection connection, FerriteOnlineConnectionStatus* out);

    // ---- presence / social -------------------------------------------------------------------------------------------
    uint32_t pres_set_presence(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlinePresenceUpdate* update);
    uint32_t pres_set_join_info(FerriteOnlineLocalUser user, FerriteOnlineStr connect);
    uint32_t pres_clear(FerriteOnlineLocalUser user);
    uint32_t soc_query_friends(FerriteOnlineRequestId request, FerriteOnlineLocalUser user);
    uint32_t soc_show_invite_ui(FerriteOnlineLocalUser user, const FerriteOnlineSessionId* session);
    uint32_t soc_send_invite(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlineSessionId* session,
        const FerriteOnlineUserId* target);
    uint32_t soc_show_profile_ui(FerriteOnlineLocalUser user, const FerriteOnlineUserId* target);
    uint32_t soc_show_store_ui(FerriteOnlineLocalUser user, FerriteOnlineStr product);
    uint32_t soc_register_recent_players(FerriteOnlineLocalUser user, const FerriteOnlineUserId* players, uint32_t count);

    // Steam networking debug output (relay, connection and listen failures) into the engine log.
    void log_networking(uint32_t level, const char* message) { log(level, std::string("Steam networking: ") + message); }

private:
    friend struct PlatformAccess;

    const SteamApi& S() const { return lib_.api(); }
    uint64_t next_handle() { return ++handle_counter_; }

    // events
    void post(uint32_t kind, uint64_t request, uint64_t context, const FerriteOnlineResult& result, const PayloadBuilder* payload);
    void post_event(uint32_t kind, uint64_t context, const PayloadBuilder* payload);
    void complete(FerriteOnlineRequestId request, uint64_t context, const FerriteOnlineResult& result, const PayloadBuilder* payload = nullptr);
    void defer(std::function<void()> work) { deferred_.push_back(std::move(work)); }
    void log(uint32_t level, const std::string& text, uint32_t pii = 0);
    FerriteOnlineUserId user_id_for(uint64_t steam_id) const { return make_user_id(platform_index_, steam_id); }

    // contexts
    ContextState* context_by_id(uint64_t id);
    ContextState* context_for_role(uint32_t role);
    ContextState* context_for_user(uint64_t user);
    uint64_t local_steam_id(const ContextState& ctx);
    bool logged_on(const ContextState& ctx);
    bool init_client(const std::string& settings, FerriteOnlineResult* out_result);
    bool init_server(const std::string& settings, FerriteOnlineResult* out_result);
    void set_app_environment(int64_t app_id);
    void teardown_context(ContextState& ctx);

    // dispatch (platform_core.cpp)
    void pump_pipe(HSteamPipe pipe, uint32_t role);
    void handle_callback(uint32_t role, int callback_id, const uint8_t* data, int size);
    void handle_call_result(uint64_t call, int callback_id, bool failed, const std::vector<uint8_t>& data);
    void post_launch_intents();
    void post_local_user_added();
    void post_local_user_state(ContextState& ctx, uint32_t kind);

    // sessions (platform_sessions.cpp)
    void on_lobby_created(const PendingCall& call, bool failed, const uint8_t* data, size_t size);
    void on_lobby_entered(const PendingCall& call, bool failed, const uint8_t* data, size_t size);
    void on_lobby_list(const PendingCall& call, bool failed, const uint8_t* data, size_t size);
    void on_encrypted_app_ticket(const PendingCall& call, bool failed, const uint8_t* data, size_t size);
    void on_lobby_chat_update(const uint8_t* data, int size);
    void on_lobby_data_update(const uint8_t* data, int size);
    void on_lobby_chat_msg(const uint8_t* data, int size);
    void on_lobby_game_created(const uint8_t* data, int size);
    void on_lobby_kicked(const uint8_t* data, int size);
    void on_lobby_invite(const uint8_t* data, int size);
    void on_game_lobby_join_requested(const uint8_t* data, int size);
    bool encode_attribute(const FerriteOnlineAttribute& in, EncodedAttribute& out, std::string& error) const;
    bool write_attribute(uint64_t lobby, const EncodedAttribute& attribute, bool member);
    void read_session_attributes(uint64_t lobby, std::map<std::string, std::string>& out);
    void read_member_attributes(uint64_t lobby, uint64_t member, std::map<std::string, std::string>& out);
    void fill_session_result(PayloadBuilder& pb, uint32_t struct_offset, uint64_t lobby, bool joined);
    uint32_t add_attributes_to_payload(PayloadBuilder& pb, const std::map<std::string, std::string>& attrs, uint32_t* count);
    LobbyState* lobby_by_id(uint64_t id);
    void refresh_lobby(LobbyState& lobby);
    std::string lobby_data(uint64_t lobby, const char* key);
    bool resolve_lobby(const FerriteOnlineSessionId* session, uint64_t& lobby) const;
    bool is_lobby_owner(uint64_t lobby);
    void post_session_member_event(uint32_t kind, const LobbyState& lobby, uint64_t member, uint32_t reason,
        const std::map<std::string, std::string>* attrs, const std::string* message, const FerriteOnlineEndpoint* host);
    void leave_all_lobbies(FerriteOnlineContext context);

    // connections (platform_connections.cpp)
    void on_connection_status(uint32_t role, const uint8_t* data, int size);
    void post_connection_event(uint32_t kind, const ContextState& ctx, const Connection& conn, uint32_t close_reason,
        const std::string& close_text);
    FerriteOnlineEndpoint endpoint_for(const Connection& conn) const;
    HSteamNetPollGroup poll_group_locked(ContextState& ctx, uint32_t group);
    void close_all_connections(FerriteOnlineContext context);
    void cancel_pending_connection(FerriteOnlineRequestId request);
    static int virtual_port_for_purpose(const std::string& purpose);

    // social
    void on_persona_state_change(const uint8_t* data, int size);

    // ---- state ---------------------------------------------------------------------------------------------------------
    FerriteOnlinePlatformV1 table_;
    SteamLibrary lib_;
    std::string plugin_directory_;
    std::string plugin_settings_json_;
    std::string library_error_;
    const FerriteOnlineHostV1* host_ = nullptr;
    std::atomic<bool> shut_down_{false};
    uint16_t platform_index_ = 0;
    std::atomic<uint64_t> handle_counter_{0};

    bool client_inited_ = false;   // SteamAPI_InitFlat succeeded (once per process)
    bool server_inited_ = false;   // SteamGameServer init succeeded (once per process)
    bool manual_dispatch_ = false;
    int64_t app_id_ = 480;
    ProductSelection product_;       // which app id this process runs as (product_selection.hpp)
    bool product_resolved_ = false;
    bool disabled_ = false;          // "AppIds" is configured and no (known) product was launched: Steam is never initialised
    void resolve_product();
    std::string client_settings_;

    ContextState client_;
    ContextState server_;
    ISteamUser* user_if_ = nullptr;
    ISteamFriends* friends_if_ = nullptr;
    ISteamMatchmaking* matchmaking_if_ = nullptr;
    ISteamNetworkingUtils* utils_if_ = nullptr;
    ISteamGameServer* server_if_ = nullptr;
    ISteamNetworkingSockets* client_sockets_ = nullptr;
    ISteamNetworkingSockets* server_sockets_ = nullptr;

    std::vector<std::function<void()>> deferred_;
    std::unordered_map<uint64_t, PendingCall> calls_;
    std::unordered_map<HAuthTicket, TicketPending> tickets_pending_;
    std::unordered_map<uint64_t, TicketRecord> tickets_;
    std::map<std::pair<uint32_t, uint64_t>, VerifyPending> verifies_;
    std::unordered_map<uint64_t, LobbyState> lobbies_;
    FerriteOnlineRequestId find_in_flight_ = 0;
    FerriteOnlineRequestId encrypted_ticket_request_ = 0; // the one RequestEncryptedAppTicket in flight (Steam allows one)
    uint64_t encrypted_ticket_started_us_ = 0;

    mutable std::mutex conn_mu_; // guards connections_, by_handle_, listeners_ and the contexts' poll_groups
    std::unordered_map<uint64_t, Connection> connections_;
    std::vector<Listener> listeners_;

    std::string launch_connect_;
    uint64_t launch_lobby_ = 0;
    bool launch_intents_posted_ = false;
    bool friends_dirty_ = false;
    uint64_t last_friends_post_us_ = 0;
    uint64_t now_us_ = 0;
    bool restart_if_not_launched_by_steam_ = false;
    bool relay_network_access_ = true;
    int64_t game_port_ = 27015;
    int64_t query_port_ = 27016;
};

// Maps a Steam EResult to the contract's result code.
uint32_t code_from_eresult(int result);

// Used by the table trampolines (platform_tables.cpp) and plugin_module.cpp.
void build_platform_table(SteamPlatform& platform, FerriteOnlinePlatformV1& table);
} // namespace online_steam
