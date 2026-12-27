// The C ABI of the STEAM platform: every table slot is a captureless lambda that forwards to SteamPlatform and converts any
// exception into PLATFORM_ERROR (no exception crosses the boundary). A slot left null means NotSupported.
#include "steam_platform.hpp"

namespace online_steam
{
namespace
{
#define SP(c) static_cast<SteamPlatform*>(c)
#define GUARD_U32(expr) try { return static_cast<uint32_t>(expr); } catch (...) { return static_cast<uint32_t>(FERRITE_ONLINE_PLATFORM_ERROR); }
#define GUARD_VOID(expr) try { expr; } catch (...) {}

FerriteOnlineIdentityV1 g_identity;
FerriteOnlineAuthV1 g_auth;
FerriteOnlinePrivilegesV1 g_privileges;
FerriteOnlineModerationV1 g_moderation;
FerriteOnlineSessionsV1 g_sessions;
FerriteOnlineConnectionsV1 g_connections;
FerriteOnlinePresenceV1 g_presence;
FerriteOnlineSocialV1 g_social;

template <class T> void init_service(T& table)
{
    std::memset(&table, 0, sizeof(table));
    table.struct_size = sizeof(table);
    table.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    table.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
}

void build_identity()
{
    init_service(g_identity);
    g_identity.enumerate_local_users = [](void* c, FerriteOnlineContext x, FerriteOnlineLocalUser* out, uint32_t n) -> uint32_t { GUARD_U32(SP(c)->id_enumerate_local_users(x, out, n)) };
    g_identity.primary_local_user = [](void* c, FerriteOnlineContext x) -> FerriteOnlineLocalUser { try { return SP(c)->id_primary_local_user(x); } catch (...) { return 0; } };
    g_identity.sign_in_state = [](void* c, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(SP(c)->id_sign_in_state(u)) };
    g_identity.user_id = [](void* c, FerriteOnlineLocalUser u, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(SP(c)->id_user_id(u, out)) };
    g_identity.display_name = [](void* c, FerriteOnlineLocalUser u, uint32_t* kind, char* b, uint32_t cap, uint32_t* need) -> uint32_t { GUARD_U32(SP(c)->id_display_name(u, kind, b, cap, need)) };
    g_identity.display_name_for = [](void* c, FerriteOnlineLocalUser v, const FerriteOnlineUserId* t, char* b, uint32_t cap, uint32_t* need) -> uint32_t { GUARD_U32(SP(c)->id_display_name_for(v, t, b, cap, need)) };
    g_identity.user_id_to_text = [](void* c, const FerriteOnlineUserId* id, char* b, uint32_t cap, uint32_t* need) -> uint32_t { GUARD_U32(SP(c)->id_user_id_to_text(id, b, cap, need)) };
    g_identity.user_id_from_text = [](void* c, FerriteOnlineStr text, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(SP(c)->id_user_id_from_text(text, out)) };
    g_identity.login = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineCredentials* cred) -> uint32_t { GUARD_U32(SP(c)->id_login(r, x, u, cred)) };
    // login_continue, logout, show_sign_in_ui, query_linked_accounts: null (Steam signs the user in; no linked accounts)
}

void build_auth()
{
    init_service(g_auth);
    g_auth.request_ticket = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u, const FerriteOnlineAudience* a) -> uint32_t { GUARD_U32(SP(c)->auth_request_ticket(r, u, a)) };
    g_auth.cancel_ticket = [](void* c, FerriteOnlineTicketHandle t) { GUARD_VOID(SP(c)->auth_cancel_ticket(t)) };
    g_auth.begin_verify = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineBlob t, const FerriteOnlineUserId* claimed, const FerriteOnlineAudience* a) -> uint32_t { GUARD_U32(SP(c)->auth_begin_verify(r, x, t, claimed, a)) };
    g_auth.end_verify = [](void* c, FerriteOnlineContext x, const FerriteOnlineUserId* u) { GUARD_VOID(SP(c)->auth_end_verify(x, u)) };
}

void build_privileges_and_moderation()
{
    init_service(g_privileges);
    g_privileges.check_privilege = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u, uint32_t p, uint32_t f) -> uint32_t { GUARD_U32(SP(c)->priv_check(r, u, p, f)) };

    init_service(g_moderation);
    g_moderation.can_communicate_with = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u, const FerriteOnlineUserId* t, uint32_t n) -> uint32_t { GUARD_U32(SP(c)->mod_can_communicate(r, u, t, n)) };
    g_moderation.query_block_list = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(SP(c)->mod_query_block_list(r, u)) };
    g_moderation.is_blocked = [](void* c, FerriteOnlineLocalUser u, const FerriteOnlineUserId* t) -> uint32_t { GUARD_U32(SP(c)->mod_is_blocked(u, t)) };
    // filter_text: null (Steam has no text filter service here)
}

void build_sessions()
{
    init_service(g_sessions);
    g_sessions.create = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineSessionSettings* s) -> uint32_t { GUARD_U32(SP(c)->ses_create(r, x, u, s)) };
    g_sessions.join = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineSessionId* s) -> uint32_t { GUARD_U32(SP(c)->ses_join(r, x, u, s)) };
    g_sessions.leave = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s) -> uint32_t { GUARD_U32(SP(c)->ses_leave(r, s)) };
    g_sessions.find = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineSessionQuery* q) -> uint32_t { GUARD_U32(SP(c)->ses_find(r, x, u, q)) };
    g_sessions.set_attributes = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, const FerriteOnlineAttribute* a, uint32_t n) -> uint32_t { GUARD_U32(SP(c)->ses_set_attributes(r, s, a, n)) };
    g_sessions.set_member_attributes = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, const FerriteOnlineAttribute* a, uint32_t n) -> uint32_t { GUARD_U32(SP(c)->ses_set_member_attributes(r, s, a, n)) };
    g_sessions.set_visibility = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, FerriteOnlineSessionVisibility v) -> uint32_t { GUARD_U32(SP(c)->ses_set_visibility(r, s, v)) };
    g_sessions.set_in_progress = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, uint32_t p) -> uint32_t { GUARD_U32(SP(c)->ses_set_in_progress(r, s, p)) };
    g_sessions.set_game_host = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, const FerriteOnlineEndpoint* h) -> uint32_t { GUARD_U32(SP(c)->ses_set_game_host(r, s, h)) };
    // kick: null (Steam lobbies cannot enforce a kick; the engine falls back to its own admission control)
    g_sessions.transfer_owner = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, const FerriteOnlineUserId* m) -> uint32_t { GUARD_U32(SP(c)->ses_transfer_owner(r, s, m)) };
    g_sessions.send_message = [](void* c, const FerriteOnlineSessionId* s, FerriteOnlineBlob b) -> uint32_t { GUARD_U32(SP(c)->ses_send_message(s, b)) };
    g_sessions.register_players = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s, const FerriteOnlineUserId* p, uint32_t n, uint32_t reg) -> uint32_t { GUARD_U32(SP(c)->ses_register_players(r, s, p, n, reg)) };
    g_sessions.get_owner = [](void* c, const FerriteOnlineSessionId* s, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(SP(c)->ses_get_owner(s, out)) };
    g_sessions.get_members = [](void* c, const FerriteOnlineSessionId* s, FerriteOnlineUserId* out, uint32_t cap) -> uint32_t { GUARD_U32(SP(c)->ses_get_members(s, out, cap)) };
    g_sessions.get_attributes = [](void* c, const FerriteOnlineSessionId* s, const FerriteOnlineUserId* m, uint8_t* b, uint32_t cap, uint32_t* need, uint32_t* count) -> uint32_t { GUARD_U32(SP(c)->ses_get_attributes(s, m, b, cap, need, count)) };
    g_sessions.get_game_host = [](void* c, const FerriteOnlineSessionId* s, FerriteOnlineEndpoint* out) -> uint32_t { GUARD_U32(SP(c)->ses_get_game_host(s, out)) };
}

void build_connections()
{
    init_service(g_connections);
    g_connections.listen = [](void* c, FerriteOnlineContext x, FerriteOnlineStr purpose, uint32_t group) -> uint32_t { GUARD_U32(SP(c)->con_listen(x, purpose, group)) };
    g_connections.stop_listening = [](void* c, FerriteOnlineContext x, FerriteOnlineStr purpose) -> uint32_t { GUARD_U32(SP(c)->con_stop_listening(x, purpose)) };
    g_connections.connect = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineEndpoint* remote, uint32_t group) -> uint32_t { GUARD_U32(SP(c)->con_connect(r, x, u, remote, group)) };
    g_connections.accept = [](void* c, FerriteOnlineConnection k) -> uint32_t { GUARD_U32(SP(c)->con_accept(k)) };
    g_connections.reject = [](void* c, FerriteOnlineConnection k, uint32_t reason) -> uint32_t { GUARD_U32(SP(c)->con_reject(k, reason)) };
    g_connections.close = [](void* c, FerriteOnlineConnection k, uint32_t reason, FerriteOnlineStr text) { GUARD_VOID(SP(c)->con_close(k, reason, text)) };
    g_connections.configure_lanes = [](void* c, FerriteOnlineConnection k, uint32_t n, const int32_t* p, const uint16_t* w) -> uint32_t { GUARD_U32(SP(c)->con_configure_lanes(k, n, p, w)) };
    g_connections.remote_identity = [](void* c, FerriteOnlineConnection k, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(SP(c)->con_remote_identity(k, out)) };
    g_connections.local_location = [](void* c, FerriteOnlineContext x, uint8_t* b, uint32_t cap, uint32_t* need) -> uint32_t { GUARD_U32(SP(c)->con_local_location(x, b, cap, need)) };
    g_connections.estimate_ping = [](void* c, FerriteOnlineContext x, FerriteOnlineBlob loc, uint32_t* ping) -> uint32_t { GUARD_U32(SP(c)->con_estimate_ping(x, loc, ping)) };
    g_connections.send_batch = [](void* c, FerriteOnlineContext x, const FerriteOnlineOutgoingMessage* m, uint32_t n, uint32_t* out) { GUARD_VOID(SP(c)->con_send_batch(x, m, n, out)) };
    g_connections.receive_any = [](void* c, FerriteOnlineContext x, uint32_t group, FerriteOnlineIncomingMessage* out, uint32_t cap) -> uint32_t { try { return SP(c)->con_receive_any(x, group, out, cap); } catch (...) { return 0u; } };
    g_connections.release = [](void* c, const FerriteOnlineIncomingMessage* m, uint32_t n) { GUARD_VOID(SP(c)->con_release(m, n)) };
    g_connections.flush = [](void* c, FerriteOnlineConnection k) { GUARD_VOID(SP(c)->con_flush(k)) };
    g_connections.status = [](void* c, FerriteOnlineConnection k, FerriteOnlineConnectionStatus* out) -> uint32_t { GUARD_U32(SP(c)->con_status(k, out)) };
}

void build_presence_and_social()
{
    init_service(g_presence);
    g_presence.set_presence = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u, const FerriteOnlinePresenceUpdate* up) -> uint32_t { GUARD_U32(SP(c)->pres_set_presence(r, u, up)) };
    g_presence.set_join_info = [](void* c, FerriteOnlineLocalUser u, FerriteOnlineStr connect) -> uint32_t { GUARD_U32(SP(c)->pres_set_join_info(u, connect)) };
    g_presence.clear = [](void* c, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(SP(c)->pres_clear(u)) };

    init_service(g_social);
    g_social.query_friends = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(SP(c)->soc_query_friends(r, u)) };
    g_social.show_invite_ui = [](void* c, FerriteOnlineLocalUser u, const FerriteOnlineSessionId* s) -> uint32_t { GUARD_U32(SP(c)->soc_show_invite_ui(u, s)) };
    g_social.send_invite = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u, const FerriteOnlineSessionId* s, const FerriteOnlineUserId* t) -> uint32_t { GUARD_U32(SP(c)->soc_send_invite(r, u, s, t)) };
    g_social.show_profile_ui = [](void* c, FerriteOnlineLocalUser u, const FerriteOnlineUserId* t) -> uint32_t { GUARD_U32(SP(c)->soc_show_profile_ui(u, t)) };
    g_social.show_store_ui = [](void* c, FerriteOnlineLocalUser u, FerriteOnlineStr product) -> uint32_t { GUARD_U32(SP(c)->soc_show_store_ui(u, product)) };
    g_social.register_recent_players = [](void* c, FerriteOnlineLocalUser u, const FerriteOnlineUserId* p, uint32_t n) -> uint32_t { GUARD_U32(SP(c)->soc_register_recent_players(u, p, n)) };
}
} // namespace

void build_platform_table(SteamPlatform&, FerriteOnlinePlatformV1& t)
{
    build_identity();
    build_auth();
    build_privileges_and_moderation();
    build_sessions();
    build_connections();
    build_presence_and_social();

    std::memset(&t, 0, sizeof(t));
    t.struct_size = sizeof(t);
    t.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    t.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    t.name = "STEAM";
    t.display_name = "Steam";
    t.init_policy = FERRITE_ONLINE_INIT_BEFORE_GRAPHICS_DEVICE; // the Steam overlay hooks the graphics device
    t.io_threading = FERRITE_ONLINE_IO_FREE_THREADED;           // see steam_platform.hpp: sockets are called from the I/O thread concurrently
    t.supported_roles = (1u << FERRITE_ONLINE_ROLE_CLIENT) | (1u << FERRITE_ONLINE_ROLE_GAME_SERVER);

    t.pre_init = [](void* c, const FerriteOnlineHostV1* host, uint32_t* exit_flag, FerriteOnlineResult* r) -> uint32_t
    {
        try { return SP(c)->pre_init(host, exit_flag, r); }
        catch (...) { set_result(r, FERRITE_ONLINE_PLATFORM_ERROR, "pre_init threw"); return FERRITE_ONLINE_PLATFORM_ERROR; }
    };
    t.initialize = [](void* c, const FerriteOnlineHostV1* host, FerriteOnlineResult* r) -> uint32_t
    {
        try { return SP(c)->initialize(host, r); }
        catch (...) { set_result(r, FERRITE_ONLINE_PLATFORM_ERROR, "initialize threw"); return FERRITE_ONLINE_PLATFORM_ERROR; }
    };
    t.shutdown = [](void* c) { GUARD_VOID(SP(c)->shutdown()) };
    t.create_context = [](void* c, uint32_t role, FerriteOnlineStr settings, FerriteOnlineContext* out, FerriteOnlineResult* r) -> uint32_t
    {
        try { return SP(c)->create_context(role, settings, out, r); }
        catch (...) { set_result(r, FERRITE_ONLINE_PLATFORM_ERROR, "create_context threw"); return FERRITE_ONLINE_PLATFORM_ERROR; }
    };
    t.destroy_context = [](void* c, FerriteOnlineContext x) { GUARD_VOID(SP(c)->destroy_context(x)) };
    t.pump = [](void* c, uint64_t now) { GUARD_VOID(SP(c)->pump(now)) };
    t.cancel = [](void* c, FerriteOnlineRequestId r) { GUARD_VOID(SP(c)->cancel(r)) };
    t.has_capability = [](void* c, FerriteOnlineContext x, uint32_t cap) -> uint32_t { GUARD_U32(SP(c)->has_capability(x, cap)) };
    t.get_limits = [](void* c, FerriteOnlineContext x, FerriteOnlineLimits* out) -> uint32_t { GUARD_U32(SP(c)->get_limits(x, out)) };
    t.on_host_completion = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineResult* result, const uint8_t* payload, uint32_t size) { GUARD_VOID(SP(c)->on_host_completion(r, result, payload, size)) };

    t.identity = &g_identity;
    t.auth = &g_auth;
    t.privileges = &g_privileges;
    t.moderation = &g_moderation;
    t.sessions = &g_sessions;
    t.matchmaking = nullptr; // Steam has no service matchmaking: the engine matchmaker searches lobbies
    t.connections = &g_connections;
    t.presence = &g_presence;
    t.social = &g_social;
}
} // namespace online_steam
