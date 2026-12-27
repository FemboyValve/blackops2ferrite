// DEMONWARE platform adapter, part 4 (chunk C5a): the C ABI service tables. Each slot guards against exceptions and forwards to the functions of
// platform_core.cpp / platform_sessions.cpp / platform_connections.cpp. Slots that are null answer NotSupported (hosting, presence, social, privileges,
// moderation, auth tickets, matchmaking tickets, listen / accept, lanes, ping estimation).
#include "platform_internal.hpp"

namespace online_demonware
{
namespace detail
{
namespace
{
#define DP(c) (*static_cast<DemonwarePlatform*>(c))
#define GUARD_U32(expr, fallback) \
    try { return (expr); } \
    catch (...) { return (fallback); }
#define GUARD_VOID(expr) \
    try { expr; } \
    catch (...) {}

FerriteOnlineIdentityV1 g_identity;
FerriteOnlineSessionsV1 g_sessions;
FerriteOnlineConnectionsV1 g_connections;
FerriteOnlineStorageV1 g_storage;
FerriteOnlinePopulationV1 g_population;
FerriteOnlinePresenceContextV1 g_presence_context;
} // namespace

void fill_service_tables(FerriteOnlinePlatformV1& t)
{
    t.destroy_context = [](void* c, FerriteOnlineContext x) { GUARD_VOID(core_destroy_context(DP(c), x)) };
    t.pump = [](void* c, uint64_t now_us) { GUARD_VOID(core_pump(DP(c), now_us)) };
    t.cancel = [](void* c, FerriteOnlineRequestId r) { GUARD_VOID(core_cancel(DP(c), r)) };
    t.has_capability = [](void* c, FerriteOnlineContext x, uint32_t cap) -> uint32_t { GUARD_U32(core_has_capability(DP(c), x, cap), 0u) };
    t.get_limits = [](void* c, FerriteOnlineContext x, FerriteOnlineLimits* out) -> uint32_t { GUARD_U32(core_get_limits(DP(c), x, out), FERRITE_ONLINE_PLATFORM_ERROR) };
    t.on_host_completion = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineResult* result, const uint8_t* payload, uint32_t size)
    {
        GUARD_VOID(core_on_host_completion(DP(c), r, result, payload, size))
    };

    std::memset(&g_identity, 0, sizeof(g_identity));
    g_identity.struct_size = sizeof(g_identity);
    g_identity.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_identity.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_identity.enumerate_local_users = [](void* c, FerriteOnlineContext x, FerriteOnlineLocalUser* out, uint32_t cap) -> uint32_t
    {
        GUARD_U32(identity_enumerate_local_users(DP(c), x, out, cap), 0u)
    };
    g_identity.primary_local_user = [](void* c, FerriteOnlineContext x) -> FerriteOnlineLocalUser { GUARD_U32(identity_primary_local_user(DP(c), x), 0u) };
    g_identity.sign_in_state = [](void* c, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(identity_sign_in_state(DP(c), u), FERRITE_ONLINE_SIGNED_OUT) };
    g_identity.user_id = [](void* c, FerriteOnlineLocalUser u, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(identity_user_id(DP(c), u, out), FERRITE_ONLINE_PLATFORM_ERROR) };
    g_identity.display_name = [](void* c, FerriteOnlineLocalUser u, uint32_t* kind, char* buffer, uint32_t cap, uint32_t* needed) -> uint32_t
    {
        GUARD_U32(identity_display_name(DP(c), u, kind, buffer, cap, needed), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_identity.display_name_for = [](void* c, FerriteOnlineLocalUser, const FerriteOnlineUserId* target, char* buffer, uint32_t cap, uint32_t* needed) -> uint32_t
    {
        GUARD_U32(identity_display_name_for(DP(c), target, buffer, cap, needed), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_identity.user_id_to_text = [](void* c, const FerriteOnlineUserId* id, char* buffer, uint32_t cap, uint32_t* needed) -> uint32_t
    {
        GUARD_U32(identity_user_id_to_text(DP(c), id, buffer, cap, needed), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_identity.user_id_from_text = [](void* c, FerriteOnlineStr text, FerriteOnlineUserId* out) -> uint32_t
    {
        GUARD_U32(identity_user_id_from_text(DP(c), text, out), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_identity.login = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineCredentials* cred) -> uint32_t
    {
        GUARD_U32(identity_login(DP(c), r, x, u, cred), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_identity.logout = [](void* c, FerriteOnlineRequestId r, FerriteOnlineLocalUser u) -> uint32_t { GUARD_U32(identity_logout(DP(c), r, u), FERRITE_ONLINE_PLATFORM_ERROR) };
    t.identity = &g_identity;

    std::memset(&g_sessions, 0, sizeof(g_sessions));
    g_sessions.struct_size = sizeof(g_sessions);
    g_sessions.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_sessions.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_sessions.find = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineSessionQuery* q) -> uint32_t
    {
        GUARD_U32(sessions_find(DP(c), r, x, u, q), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_sessions.join = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineSessionId* s) -> uint32_t
    {
        GUARD_U32(sessions_join(DP(c), r, x, u, s), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_sessions.leave = [](void* c, FerriteOnlineRequestId r, const FerriteOnlineSessionId* s) -> uint32_t { GUARD_U32(sessions_leave(DP(c), r, s), FERRITE_ONLINE_PLATFORM_ERROR) };
    g_sessions.get_game_host = [](void* c, const FerriteOnlineSessionId* s, FerriteOnlineEndpoint* out) -> uint32_t
    {
        GUARD_U32(sessions_get_game_host(DP(c), s, out), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    t.sessions = &g_sessions;

    std::memset(&g_connections, 0, sizeof(g_connections));
    g_connections.struct_size = sizeof(g_connections);
    g_connections.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_connections.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_connections.connect = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineEndpoint* remote, uint32_t group) -> uint32_t
    {
        GUARD_U32(connections_connect(DP(c), r, x, u, remote, group), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_connections.listen = [](void* c, FerriteOnlineContext x, FerriteOnlineStr purpose, uint32_t group) -> uint32_t
    {
        GUARD_U32(connections_listen(DP(c), x, purpose, group), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_connections.stop_listening = [](void* c, FerriteOnlineContext x, FerriteOnlineStr purpose) -> uint32_t
    {
        GUARD_U32(connections_stop_listening(DP(c), x, purpose), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_connections.local_location = [](void* c, FerriteOnlineContext x, uint8_t* buffer, uint32_t capacity, uint32_t* needed) -> uint32_t
    {
        GUARD_U32(connections_local_location(DP(c), x, buffer, capacity, needed), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_connections.accept = [](void* c, FerriteOnlineConnection h) -> uint32_t { GUARD_U32(connections_accept(DP(c), h), FERRITE_ONLINE_PLATFORM_ERROR) };
    g_connections.reject = [](void* c, FerriteOnlineConnection h, uint32_t reason) -> uint32_t { GUARD_U32(connections_reject(DP(c), h, reason), FERRITE_ONLINE_PLATFORM_ERROR) };
    g_connections.close = [](void* c, FerriteOnlineConnection h, uint32_t reason, FerriteOnlineStr text) { GUARD_VOID(connections_close(DP(c), h, reason, text)) };
    g_connections.remote_identity = [](void* c, FerriteOnlineConnection h, FerriteOnlineUserId* out) -> uint32_t { GUARD_U32(connections_remote_identity(DP(c), h, out), 0u) };
    g_connections.send_batch = [](void* c, FerriteOnlineContext x, const FerriteOnlineOutgoingMessage* messages, uint32_t count, uint32_t* out_results)
    {
        GUARD_VOID(connections_send_batch(DP(c), x, messages, count, out_results))
    };
    g_connections.receive_any = [](void* c, FerriteOnlineContext x, uint32_t group, FerriteOnlineIncomingMessage* out, uint32_t cap) -> uint32_t
    {
        GUARD_U32(connections_receive_any(DP(c), x, group, out, cap), 0u)
    };
    g_connections.release = [](void* c, const FerriteOnlineIncomingMessage* messages, uint32_t count) { GUARD_VOID(connections_release(DP(c), messages, count)) };
    g_connections.flush = [](void* c, FerriteOnlineConnection h) { GUARD_VOID(connections_flush(DP(c), h)) };
    g_connections.status = [](void* c, FerriteOnlineConnection h, FerriteOnlineConnectionStatus* out) -> uint32_t
    {
        GUARD_U32(connections_status(DP(c), h, out), 0u)
    };
    t.connections = &g_connections;

    std::memset(&g_storage, 0, sizeof(g_storage));
    g_storage.struct_size = sizeof(g_storage);
    g_storage.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_storage.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_storage.read_title_file = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, FerriteOnlineStr name) -> uint32_t
    {
        GUARD_U32(storage_read_title_file(DP(c), r, x, u, name), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    g_storage.read_user_file = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const FerriteOnlineUserId* owner,
                                   FerriteOnlineStr name) -> uint32_t { GUARD_U32(storage_read_user_file(DP(c), r, x, u, owner, name), FERRITE_ONLINE_PLATFORM_ERROR) };
    g_storage.list_title_files = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, FerriteOnlineStr prefix) -> uint32_t
    {
        GUARD_U32(storage_list_title_files(DP(c), r, x, u, prefix), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    t.reserved_services[0] = &g_storage;

    std::memset(&g_population, 0, sizeof(g_population));
    g_population.struct_size = sizeof(g_population);
    g_population.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_population.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_population.query_counts = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, const uint32_t* ids, uint32_t count) -> uint32_t
    {
        GUARD_U32(population_query_counts(DP(c), r, x, u, ids, count), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    t.reserved_services[1] = &g_population;

    std::memset(&g_presence_context, 0, sizeof(g_presence_context));
    g_presence_context.struct_size = sizeof(g_presence_context);
    g_presence_context.version_major = FERRITE_ONLINE_CONTRACT_MAJOR;
    g_presence_context.version_minor = FERRITE_ONLINE_CONTRACT_MINOR;
    g_presence_context.set_context = [](void* c, FerriteOnlineRequestId r, FerriteOnlineContext x, FerriteOnlineLocalUser u, FerriteOnlineBlob data) -> uint32_t
    {
        GUARD_U32(presence_set_context(DP(c), r, x, u, data), FERRITE_ONLINE_PLATFORM_ERROR)
    };
    t.reserved_services[2] = &g_presence_context;
}
} // namespace detail
} // namespace online_demonware
