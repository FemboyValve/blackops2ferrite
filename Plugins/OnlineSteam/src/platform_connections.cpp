// Connections of the STEAM platform over ISteamNetworkingSockets (P2P through the Steam relay network).
//
// Purpose -> virtual port: the contract's "purpose" (<= 32 ASCII bytes) selects a listener on the remote side; Steam P2P selects
// a listener with an integer virtual port. Both sides compute it the same way, so no table is exchanged:
//     purpose ""      -> virtual port 0
//     otherwise       -> 0x100 + (FNV-1a-32(purpose bytes) % 0xFE00)   (0x100 .. 0xFEFF)
// The FNV-1a hash is fixed (offset basis 2166136261, prime 16777619), so a port never changes between builds.
// The port is kept inside 16 bits: Steam's P2P layer is only documented for small virtual ports, and the earlier 30-bit range is the
// prime suspect for CreateListenSocketP2P returning an invalid handle.
//
// Handles: the contract's connection handle is a plugin-issued 64 bit id (never reused). It is stored as the Steam connection's
// user data, so a received message (which carries m_nConnUserData) maps to its id without a lookup.
//
// Data plane: send_batch / receive_any / release / flush / status run on the engine I/O thread while the main thread calls the
// control plane. They only touch Steam through the thread-safe sockets / utils interfaces, and the connection tables under
// conn_mu_.
#include "steam_platform.hpp"

#include <cstring>

namespace online_steam
{
namespace
{
bool valid_purpose(const std::string& purpose)
{
    if (purpose.size() > kMaxPurposeBytes) return false;
    for (const char c : purpose)
        if (c < 0x21 || c > 0x7e) return false;
    return true;
}

int end_reason_for(uint32_t reason) { return k_ESteamNetConnectionEnd_App_Min + static_cast<int>(reason % 1000u); }

uint32_t send_result_code(int64_t value)
{
    if (value > 0) return FERRITE_ONLINE_OK; // the message number
    const int result = static_cast<int>(-value);
    if (result == k_EResultLimitExceeded || result == k_EResultIgnored) return FERRITE_ONLINE_BUSY; // send buffer full / NoDelay drop
    return code_from_eresult(result);
}

uint32_t state_value(ESteamNetworkingConnectionState state)
{
    switch (state)
    {
    case k_ESteamNetworkingConnectionState_Connecting:
    case k_ESteamNetworkingConnectionState_FindingRoute: return FERRITE_ONLINE_CONNECTION_CONNECTING;
    case k_ESteamNetworkingConnectionState_Connected: return FERRITE_ONLINE_CONNECTION_CONNECTED;
    case k_ESteamNetworkingConnectionState_ProblemDetectedLocally: return FERRITE_ONLINE_CONNECTION_PROBLEM;
    default: return FERRITE_ONLINE_CONNECTION_CLOSED;
    }
}
} // namespace

int SteamPlatform::virtual_port_for_purpose(const std::string& purpose)
{
    if (purpose.empty()) return 0;
    return static_cast<int>(0x100u + (fnv1a32(purpose) % 0xFE00u));
}

HSteamNetPollGroup SteamPlatform::poll_group_locked(ContextState& ctx, uint32_t group)
{
    auto it = ctx.poll_groups.find(group);
    if (it != ctx.poll_groups.end()) return it->second;
    if (ctx.sockets == nullptr) return k_HSteamNetPollGroup_Invalid;
    const HSteamNetPollGroup created = S().SteamAPI_ISteamNetworkingSockets_CreatePollGroup(ctx.sockets);
    if (created != k_HSteamNetPollGroup_Invalid) ctx.poll_groups[group] = created;
    return created;
}

FerriteOnlineEndpoint SteamPlatform::endpoint_for(const Connection& conn) const
{
    FerriteOnlineEndpoint e;
    std::memset(&e, 0, sizeof(e));
    e.struct_size = sizeof(e);
    e.kind = FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER;
    e.id = make_user_id(platform_index_, conn.remote_steam);
    std::strncpy(e.purpose, conn.purpose.c_str(), 32);
    return e;
}

void SteamPlatform::post_connection_event(uint32_t kind, const ContextState& ctx, const Connection& conn, uint32_t close_reason, const std::string& close_text)
{
    PayloadBuilder pb;
    const uint32_t head = pb.reserve_struct<FerriteOnlineConnectionPayload>();
    FerriteOnlineConnectionPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.connection = conn.id;
    const FerriteOnlineEndpoint endpoint = endpoint_for(conn);
    payload.endpoint = pb.add_struct(&endpoint, sizeof(endpoint));
    payload.close_reason = close_reason;
    payload.close_text = pb.add_string(close_text);
    pb.write(head, payload);
    post_event(kind, ctx.id, &pb);
}

void SteamPlatform::close_all_connections(FerriteOnlineContext context)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr || ctx->sockets == nullptr) return;
    std::lock_guard<std::mutex> lock(conn_mu_);
    for (auto it = connections_.begin(); it != connections_.end();)
    {
        if (it->second.context == context)
        {
            S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, it->second.handle, k_ESteamNetConnectionEnd_App_Generic, "shutdown", false);
            it = connections_.erase(it);
        }
        else ++it;
    }
    for (auto it = listeners_.begin(); it != listeners_.end();)
    {
        if (it->context == context)
        {
            S().SteamAPI_ISteamNetworkingSockets_CloseListenSocket(ctx->sockets, it->handle);
            it = listeners_.erase(it);
        }
        else ++it;
    }
    for (auto& group : ctx->poll_groups) S().SteamAPI_ISteamNetworkingSockets_DestroyPollGroup(ctx->sockets, group.second);
    ctx->poll_groups.clear();
}

void SteamPlatform::cancel_pending_connection(FerriteOnlineRequestId request)
{
    std::lock_guard<std::mutex> lock(conn_mu_);
    for (auto it = connections_.begin(); it != connections_.end(); ++it)
    {
        if (it->second.request != request || it->second.connected) continue;
        ContextState* ctx = context_by_id(it->second.context);
        if (ctx != nullptr && ctx->sockets != nullptr)
            S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, it->second.handle, k_ESteamNetConnectionEnd_App_Generic, "cancelled", false);
        connections_.erase(it);
        return;
    }
}

// ---- control plane ------------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::con_listen(FerriteOnlineContext context, FerriteOnlineStr purpose_text, uint32_t receive_group)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->sockets == nullptr) return FERRITE_ONLINE_NOT_SUPPORTED;
    const std::string purpose = to_string(purpose_text);
    if (!valid_purpose(purpose)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::lock_guard<std::mutex> lock(conn_mu_);
    for (const Listener& existing : listeners_)
    {
        if (existing.context == context && existing.purpose == purpose) return existing.group == receive_group ? FERRITE_ONLINE_OK : FERRITE_ONLINE_ALREADY_EXISTS;
    }
    static bool logged_poll_failure = false;
    static bool logged_listen_failure = false;
    if (poll_group_locked(*ctx, receive_group) == k_HSteamNetPollGroup_Invalid)
    {
        if (!logged_poll_failure)
        {
            logged_poll_failure = true;
            log(FERRITE_ONLINE_LOG_ERROR, "STEAM connections: ISteamNetworkingSockets::CreatePollGroup returned k_HSteamNetPollGroup_Invalid (receive group "
                + std::to_string(receive_group) + ", purpose '" + purpose + "').");
        }
        return FERRITE_ONLINE_PLATFORM_ERROR;
    }
    const int virtual_port = virtual_port_for_purpose(purpose);
    const HSteamListenSocket handle = S().SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2P(ctx->sockets, virtual_port, 0, nullptr);
    if (handle == k_HSteamListenSocket_Invalid)
    {
        if (!logged_listen_failure)
        {
            logged_listen_failure = true;
            log(FERRITE_ONLINE_LOG_ERROR, "STEAM connections: ISteamNetworkingSockets::CreateListenSocketP2P(virtual port " + std::to_string(virtual_port)
                + ", purpose '" + purpose + "') returned k_HSteamListenSocket_Invalid (Steam logged on: "
                + ((user_if_ != nullptr && ctx->sockets == client_sockets_) ? (S().SteamAPI_ISteamUser_BLoggedOn(user_if_) ? "yes" : "no") : "n/a")
                + "). Steam gives no further reason; check the Steam client is online and the app id is owned.");
        }
        return FERRITE_ONLINE_PLATFORM_ERROR;
    }
    Listener listener;
    listener.handle = handle;
    listener.context = context;
    listener.purpose = purpose;
    listener.group = receive_group;
    listeners_.push_back(std::move(listener));
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::con_stop_listening(FerriteOnlineContext context, FerriteOnlineStr purpose_text)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const std::string purpose = to_string(purpose_text);
    std::lock_guard<std::mutex> lock(conn_mu_);
    for (auto it = listeners_.begin(); it != listeners_.end(); ++it)
    {
        if (it->context != context || it->purpose != purpose) continue;
        const HSteamListenSocket handle = it->handle;
        S().SteamAPI_ISteamNetworkingSockets_CloseListenSocket(ctx->sockets, handle); // also closes the connections accepted through it
        for (auto c = connections_.begin(); c != connections_.end();)
            c = (c->second.listen == handle) ? connections_.erase(c) : std::next(c);
        listeners_.erase(it);
        return FERRITE_ONLINE_OK;
    }
    return FERRITE_ONLINE_NOT_FOUND;
}

uint32_t SteamPlatform::con_connect(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineEndpoint* remote, uint32_t receive_group)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (user != ctx->user || ctx->sockets == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (remote == nullptr || remote->struct_size < sizeof(FerriteOnlineEndpoint)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (remote->kind != FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER && remote->kind != FERRITE_ONLINE_ENDPOINT_PLATFORM_SERVER)
        return FERRITE_ONLINE_NOT_SUPPORTED; // IP endpoints are not reached through the Steam relay by this platform
    const uint64_t steam = steam_id_of(remote->id);
    if (steam == 0 || remote->id.platform != platform_index_) return FERRITE_ONLINE_INVALID_ARGUMENT;
    char purpose_buffer[34];
    std::memcpy(purpose_buffer, remote->purpose, 33);
    purpose_buffer[33] = '\0';
    const std::string purpose(purpose_buffer);
    if (!valid_purpose(purpose)) return FERRITE_ONLINE_INVALID_ARGUMENT;

    SteamNetworkingIdentity identity;
    identity.Clear();
    identity.SetSteamID64(steam);
    std::lock_guard<std::mutex> lock(conn_mu_);
    const HSteamNetPollGroup group = poll_group_locked(*ctx, receive_group);
    if (group == k_HSteamNetPollGroup_Invalid) return FERRITE_ONLINE_PLATFORM_ERROR;
    const HSteamNetConnection handle = S().SteamAPI_ISteamNetworkingSockets_ConnectP2P(ctx->sockets, identity, virtual_port_for_purpose(purpose), 0, nullptr);
    if (handle == k_HSteamNetConnection_Invalid)
    {
        static bool logged_connect_failure = false;
        if (!logged_connect_failure)
        {
            logged_connect_failure = true;
            log(FERRITE_ONLINE_LOG_ERROR, "STEAM connections: ISteamNetworkingSockets::ConnectP2P(steam id " + std::to_string(steam) + ", virtual port "
                + std::to_string(virtual_port_for_purpose(purpose)) + ", purpose '" + purpose + "') returned k_HSteamNetConnection_Invalid.");
        }
        return FERRITE_ONLINE_NETWORK_ERROR;
    }
    Connection conn;
    conn.id = next_handle();
    conn.handle = handle;
    conn.context = context;
    conn.group = receive_group;
    conn.outbound = true;
    conn.request = request;
    conn.remote_steam = steam;
    conn.purpose = purpose;
    S().SteamAPI_ISteamNetworkingSockets_SetConnectionUserData(ctx->sockets, handle, static_cast<int64>(conn.id));
    S().SteamAPI_ISteamNetworkingSockets_SetConnectionPollGroup(ctx->sockets, handle, group);
    connections_[conn.id] = std::move(conn);
    return FERRITE_ONLINE_PENDING;
}

uint32_t SteamPlatform::con_accept(FerriteOnlineConnection connection)
{
    std::lock_guard<std::mutex> lock(conn_mu_);
    auto it = connections_.find(connection);
    if (it == connections_.end()) return FERRITE_ONLINE_NOT_FOUND;
    ContextState* ctx = context_by_id(it->second.context);
    if (ctx == nullptr || ctx->sockets == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const EResult r = S().SteamAPI_ISteamNetworkingSockets_AcceptConnection(ctx->sockets, it->second.handle);
    if (r != k_EResultOK)
    {
        log(FERRITE_ONLINE_LOG_ERROR, "STEAM connections: ISteamNetworkingSockets::AcceptConnection failed with EResult " + std::to_string(static_cast<int>(r)) + ".");
        return FERRITE_ONLINE_PLATFORM_ERROR;
    }
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::con_reject(FerriteOnlineConnection connection, uint32_t reason)
{
    std::lock_guard<std::mutex> lock(conn_mu_);
    auto it = connections_.find(connection);
    if (it == connections_.end()) return FERRITE_ONLINE_NOT_FOUND;
    ContextState* ctx = context_by_id(it->second.context);
    if (ctx != nullptr && ctx->sockets != nullptr)
        S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, it->second.handle, end_reason_for(reason), "rejected", false);
    connections_.erase(it);
    return FERRITE_ONLINE_OK;
}

void SteamPlatform::con_close(FerriteOnlineConnection connection, uint32_t reason, FerriteOnlineStr text)
{
    std::lock_guard<std::mutex> lock(conn_mu_);
    auto it = connections_.find(connection);
    if (it == connections_.end()) return; // already closed (compensation after a closed connection is a no-op)
    ContextState* ctx = context_by_id(it->second.context);
    if (ctx != nullptr && ctx->sockets != nullptr)
    {
        std::string debug = to_string(text);
        if (debug.size() > 120) debug.resize(120);
        S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, it->second.handle, end_reason_for(reason), debug.c_str(), true);
    }
    connections_.erase(it);
}

uint32_t SteamPlatform::con_configure_lanes(FerriteOnlineConnection connection, uint32_t lane_count, const int32_t* priorities, const uint16_t* weights)
{
    if (lane_count == 0 || lane_count > 16) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::lock_guard<std::mutex> lock(conn_mu_);
    auto it = connections_.find(connection);
    if (it == connections_.end()) return FERRITE_ONLINE_NOT_FOUND;
    ContextState* ctx = context_by_id(it->second.context);
    if (ctx == nullptr || ctx->sockets == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const EResult r = S().SteamAPI_ISteamNetworkingSockets_ConfigureConnectionLanes(ctx->sockets, it->second.handle, static_cast<int>(lane_count),
        reinterpret_cast<const int*>(priorities), weights);
    if (r == k_EResultOK) return FERRITE_ONLINE_OK;
    return r == k_EResultInvalidParam ? FERRITE_ONLINE_INVALID_ARGUMENT : FERRITE_ONLINE_PLATFORM_ERROR;
}

uint32_t SteamPlatform::con_remote_identity(FerriteOnlineConnection connection, FerriteOnlineUserId* out)
{
    if (out == nullptr) return 0;
    HSteamNetConnection handle = 0;
    ISteamNetworkingSockets* sockets = nullptr;
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        auto it = connections_.find(connection);
        if (it == connections_.end()) return 0;
        ContextState* ctx = context_by_id(it->second.context);
        if (ctx == nullptr) return 0;
        handle = it->second.handle;
        sockets = ctx->sockets;
    }
    SteamNetConnectionInfo_t info;
    std::memset(&info, 0, sizeof(info));
    if (sockets == nullptr || !S().SteamAPI_ISteamNetworkingSockets_GetConnectionInfo(sockets, handle, &info)) return 0;
    if (info.m_nFlags & k_nSteamNetworkConnectionInfoFlags_Unauthenticated) return 0; // not proven by Steam: not transport identity
    const uint64_t steam = info.m_identityRemote.GetSteamID64();
    if (steam == 0) return 0;
    *out = user_id_for(steam);
    return 1;
}

uint32_t SteamPlatform::con_local_location(FerriteOnlineContext context, uint8_t* buffer, uint32_t capacity, uint32_t* needed)
{
    if (context_by_id(context) == nullptr || utils_if_ == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    SteamNetworkPingLocation_t location;
    std::memset(&location, 0, sizeof(location));
    const float age = S().SteamAPI_ISteamNetworkingUtils_GetLocalPingLocation(utils_if_, location);
    if (age < 0.0f) return FERRITE_ONLINE_SERVICE_UNAVAILABLE; // not measured yet (the relay network is still starting)
    // The blob is the location's ASCII string form (compact, stable across SDK versions, no terminating NUL).
    char text[k_cchMaxSteamNetworkingPingLocationString];
    text[0] = '\0';
    S().SteamAPI_ISteamNetworkingUtils_ConvertPingLocationToString(utils_if_, location, text, static_cast<int>(sizeof(text)));
    const uint32_t length = static_cast<uint32_t>(std::strlen(text));
    if (needed != nullptr) *needed = length;
    if (buffer == nullptr || capacity < length) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memcpy(buffer, text, length);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::con_estimate_ping(FerriteOnlineContext context, FerriteOnlineBlob remote_location, uint32_t* out_ping_ms)
{
    if (context_by_id(context) == nullptr || utils_if_ == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (out_ping_ms == nullptr || remote_location.data == nullptr || remote_location.size == 0 || remote_location.size >= k_cchMaxSteamNetworkingPingLocationString)
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    const std::string text(reinterpret_cast<const char*>(remote_location.data), remote_location.size);
    SteamNetworkPingLocation_t location;
    std::memset(&location, 0, sizeof(location));
    if (!S().SteamAPI_ISteamNetworkingUtils_ParsePingLocationString(utils_if_, text.c_str(), location)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const int ping = S().SteamAPI_ISteamNetworkingUtils_EstimatePingTimeFromLocalHost(utils_if_, location);
    if (ping < 0) return FERRITE_ONLINE_SERVICE_UNAVAILABLE; // failed or unknown (local location not measured yet)
    *out_ping_ms = static_cast<uint32_t>(ping);
    return FERRITE_ONLINE_OK;
}

// ---- callbacks ----------------------------------------------------------------------------------------------------------
void SteamPlatform::on_connection_status(uint32_t role, const uint8_t* data, int)
{
    SteamNetConnectionStatusChangedCallback_t change;
    std::memcpy(&change, data, sizeof(change));
    ContextState* ctx = context_for_role(role);
    if (ctx == nullptr || ctx->sockets == nullptr) return;
    const SteamNetConnectionInfo_t& info = change.m_info;
    const uint64_t id = static_cast<uint64_t>(info.m_nUserData);

    Connection snapshot;
    FerriteOnlineRequestId request = 0;
    uint32_t event_kind = 0;
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        auto it = connections_.find(id);
        if (it == connections_.end())
        {
            if (info.m_hListenSocket == k_HSteamListenSocket_Invalid || info.m_eState != k_ESteamNetworkingConnectionState_Connecting) return;
            // An incoming connection: the engine's accept policy decides (accept / reject).
            const Listener* listener = nullptr;
            for (const Listener& candidate : listeners_)
                if (candidate.handle == info.m_hListenSocket) listener = &candidate;
            const uint64_t remote = info.m_identityRemote.GetSteamID64();
            if (listener == nullptr || remote == 0)
            {
                S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, change.m_hConn, k_ESteamNetConnectionEnd_App_Generic, "no listener", false);
                return;
            }
            Connection conn;
            conn.id = next_handle();
            conn.handle = change.m_hConn;
            conn.context = ctx->id;
            conn.listen = listener->handle;
            conn.group = listener->group;
            conn.outbound = false;
            conn.remote_steam = remote;
            conn.purpose = listener->purpose;
            S().SteamAPI_ISteamNetworkingSockets_SetConnectionUserData(ctx->sockets, conn.handle, static_cast<int64>(conn.id));
            const HSteamNetPollGroup group = poll_group_locked(*ctx, conn.group);
            if (group != k_HSteamNetPollGroup_Invalid) S().SteamAPI_ISteamNetworkingSockets_SetConnectionPollGroup(ctx->sockets, conn.handle, group);
            snapshot = conn;
            connections_[conn.id] = std::move(conn);
            event_kind = FERRITE_ONLINE_EVENT_CONNECTION_INCOMING;
        }
        else
        {
            Connection& conn = it->second;
            switch (info.m_eState)
            {
            case k_ESteamNetworkingConnectionState_Connected:
                if (conn.connected) return;
                conn.connected = true;
                request = conn.request;
                conn.request = 0;
                snapshot = conn;
                event_kind = FERRITE_ONLINE_EVENT_CONNECTION_CONNECTED;
                break;
            case k_ESteamNetworkingConnectionState_ClosedByPeer:
            case k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                request = conn.request;
                conn.request = 0;
                snapshot = conn;
                event_kind = FERRITE_ONLINE_EVENT_CONNECTION_CLOSED;
                S().SteamAPI_ISteamNetworkingSockets_CloseConnection(ctx->sockets, conn.handle, 0, nullptr, false);
                connections_.erase(it);
                break;
            case k_ESteamNetworkingConnectionState_FindingRoute:
                snapshot = conn;
                event_kind = FERRITE_ONLINE_EVENT_CONNECTION_STATUS_CHANGED;
                break;
            default:
                return;
            }
        }
    }

    if (event_kind == FERRITE_ONLINE_EVENT_CONNECTION_CLOSED)
    {
        if (request != 0)
        {
            // The outbound connect never completed: answer the request instead of a Closed event for a connection nobody holds.
            const uint32_t code = (info.m_eEndReason == k_ESteamNetConnectionEnd_Misc_Timeout || info.m_eEndReason == k_ESteamNetConnectionEnd_Remote_Timeout)
                ? FERRITE_ONLINE_TIMEOUT : FERRITE_ONLINE_NETWORK_ERROR;
            complete(request, ctx->id, make_result(code, info.m_szEndDebug, info.m_eEndReason, true));
        }
        else
        {
            post_connection_event(event_kind, *ctx, snapshot, static_cast<uint32_t>(info.m_eEndReason), info.m_szEndDebug);
        }
        return;
    }
    post_connection_event(event_kind, *ctx, snapshot, 0, std::string());
    if (event_kind == FERRITE_ONLINE_EVENT_CONNECTION_CONNECTED && request != 0)
    {
        PayloadBuilder pb;
        const uint32_t head = pb.reserve_struct<FerriteOnlineConnectionPayload>();
        FerriteOnlineConnectionPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.connection = snapshot.id;
        const FerriteOnlineEndpoint endpoint = endpoint_for(snapshot);
        payload.endpoint = pb.add_struct(&endpoint, sizeof(endpoint));
        pb.write(head, payload);
        complete(request, ctx->id, make_result(FERRITE_ONLINE_OK), &pb);
    }
}

// ---- data plane (the engine I/O thread) ---------------------------------------------------------------------------------
void SteamPlatform::con_send_batch(FerriteOnlineContext context, const FerriteOnlineOutgoingMessage* messages, uint32_t count, uint32_t* out_results)
{
    if (out_results != nullptr)
        for (uint32_t i = 0; i < count; ++i) out_results[i] = FERRITE_ONLINE_PLATFORM_ERROR;
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr || ctx->sockets == nullptr || utils_if_ == nullptr || messages == nullptr)
    {
        if (out_results != nullptr)
            for (uint32_t i = 0; i < count; ++i) out_results[i] = FERRITE_ONLINE_NOT_FOUND;
        return;
    }
    thread_local std::vector<SteamNetworkingMessage_t*> pointers;
    thread_local std::vector<int64> numbers;
    thread_local std::vector<uint32_t> origin;
    pointers.clear();
    numbers.clear();
    origin.clear();
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        for (uint32_t i = 0; i < count; ++i)
        {
            const FerriteOnlineOutgoingMessage& m = messages[i];
            auto it = connections_.find(m.connection);
            uint32_t failure = 0;
            if (it == connections_.end()) failure = FERRITE_ONLINE_NOT_FOUND;
            else if (m.size > static_cast<uint32_t>(k_cbMaxSteamNetworkingSocketsMessageSizeSend) || (m.data == nullptr && m.size != 0)) failure = FERRITE_ONLINE_INVALID_ARGUMENT;
            if (failure != 0)
            {
                if (out_results != nullptr) out_results[i] = failure;
                continue;
            }
            SteamNetworkingMessage_t* message = S().SteamAPI_ISteamNetworkingUtils_AllocateMessage(utils_if_, static_cast<int>(m.size));
            if (message == nullptr) continue;
            if (m.size != 0) std::memcpy(message->m_pData, m.data, m.size);
            int flags = k_nSteamNetworkingSend_Unreliable;
            if (m.flags & FERRITE_ONLINE_SEND_RELIABLE) flags |= k_nSteamNetworkingSend_Reliable;
            if (m.flags & FERRITE_ONLINE_SEND_NO_NAGLE) flags |= k_nSteamNetworkingSend_NoNagle;
            if (m.flags & FERRITE_ONLINE_SEND_NO_DELAY) flags |= k_nSteamNetworkingSend_NoDelay | k_nSteamNetworkingSend_NoNagle;
            message->m_conn = it->second.handle;
            message->m_nFlags = flags;
            message->m_idxLane = m.lane;
            pointers.push_back(message);
            origin.push_back(i);
        }
    }
    if (pointers.empty()) return;
    numbers.assign(pointers.size(), 0);
    S().SteamAPI_ISteamNetworkingSockets_SendMessages(ctx->sockets, static_cast<int>(pointers.size()), pointers.data(), numbers.data());
    if (out_results != nullptr)
        for (size_t k = 0; k < origin.size(); ++k) out_results[origin[k]] = send_result_code(numbers[k]);
}

uint32_t SteamPlatform::con_receive_any(FerriteOnlineContext context, uint32_t receive_group, FerriteOnlineIncomingMessage* out, uint32_t capacity)
{
    if (out == nullptr || capacity == 0) return 0;
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr || ctx->sockets == nullptr) return 0;
    HSteamNetPollGroup group = k_HSteamNetPollGroup_Invalid;
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        auto it = ctx->poll_groups.find(receive_group);
        if (it != ctx->poll_groups.end()) group = it->second;
    }
    if (group == k_HSteamNetPollGroup_Invalid) return 0;
    thread_local std::vector<SteamNetworkingMessage_t*> pointers;
    pointers.assign(capacity, nullptr);
    const int received = S().SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup(ctx->sockets, group, pointers.data(), static_cast<int>(capacity));
    uint32_t written = 0;
    for (int i = 0; i < received; ++i)
    {
        SteamNetworkingMessage_t* message = pointers[static_cast<size_t>(i)];
        const uint64_t id = static_cast<uint64_t>(message->m_nConnUserData);
        if (id == 0) { message->m_pfnRelease(message); continue; } // a connection this plugin no longer tracks
        FerriteOnlineIncomingMessage& m = out[written++];
        std::memset(&m, 0, sizeof(m));
        m.connection = id;
        m.data = static_cast<const uint8_t*>(message->m_pData);
        m.size = static_cast<uint32_t>(message->m_cbSize);
        m.lane = message->m_idxLane;
        m.platform_handle = static_cast<uint64_t>(reinterpret_cast<uintptr_t>(message));
    }
    return written;
}

void SteamPlatform::con_release(const FerriteOnlineIncomingMessage* messages, uint32_t count)
{
    if (messages == nullptr) return;
    for (uint32_t i = 0; i < count; ++i)
    {
        auto* message = reinterpret_cast<SteamNetworkingMessage_t*>(static_cast<uintptr_t>(messages[i].platform_handle));
        if (message != nullptr) message->m_pfnRelease(message);
    }
}

void SteamPlatform::con_flush(FerriteOnlineConnection connection)
{
    HSteamNetConnection handle = 0;
    ISteamNetworkingSockets* sockets = nullptr;
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        auto it = connections_.find(connection);
        if (it == connections_.end()) return;
        ContextState* ctx = context_by_id(it->second.context);
        if (ctx == nullptr) return;
        handle = it->second.handle;
        sockets = ctx->sockets;
    }
    if (sockets != nullptr) S().SteamAPI_ISteamNetworkingSockets_FlushMessagesOnConnection(sockets, handle);
}

uint32_t SteamPlatform::con_status(FerriteOnlineConnection connection, FerriteOnlineConnectionStatus* out)
{
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    HSteamNetConnection handle = 0;
    ISteamNetworkingSockets* sockets = nullptr;
    {
        std::lock_guard<std::mutex> lock(conn_mu_);
        auto it = connections_.find(connection);
        if (it == connections_.end()) return FERRITE_ONLINE_NOT_FOUND;
        ContextState* ctx = context_by_id(it->second.context);
        if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
        handle = it->second.handle;
        sockets = ctx->sockets;
    }
    SteamNetConnectionRealTimeStatus_t status;
    std::memset(&status, 0, sizeof(status));
    if (sockets == nullptr || S().SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus(sockets, handle, &status, 0, nullptr) != k_EResultOK)
        return FERRITE_ONLINE_NOT_FOUND;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->state = state_value(status.m_eState);
    out->ping_ms = status.m_nPing > 0 ? static_cast<uint32_t>(status.m_nPing) : 0u;
    float quality = status.m_flConnectionQualityLocal;
    if (quality < 0.0f) quality = 0.0f; // -1: unknown
    if (quality > 1.0f) quality = 1.0f;
    out->quality = quality;
    out->queued_bytes = static_cast<uint32_t>(status.m_cbPendingUnreliable + status.m_cbPendingReliable);
    out->send_rate_bytes_per_second = status.m_nSendRateBytesPerSecond > 0 ? static_cast<uint32_t>(status.m_nSendRateBytesPerSecond) : 0u;
    return FERRITE_ONLINE_OK;
}
} // namespace online_steam
