// Lifecycle, event posting, the manual callback dispatcher, Identity, Auth, Privileges and Moderation of the STEAM platform.
#include "steam_platform.hpp"

#if defined(_WIN32)
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <stdlib.h>
#elif defined(__APPLE__)
#include <crt_externs.h>
#include <stdlib.h>
#else
#include <stdlib.h>
#endif

#include <cstdio>
#include <cstdlib>

namespace online_steam
{
namespace
{
// Steam networking diagnostics (connection failures, relay problems, refused listen sockets) go to the engine log.
SteamPlatform* g_debug_output_sink = nullptr;

void S_CALLTYPE steam_networking_debug_output(ESteamNetworkingSocketsDebugOutputType type, const char* message)
{
    if (g_debug_output_sink == nullptr || message == nullptr) return;
    const uint32_t level = type <= k_ESteamNetworkingSocketsDebugOutputType_Error ? 3u : (type == k_ESteamNetworkingSocketsDebugOutputType_Warning ? 2u : 1u);
    g_debug_output_sink->log_networking(level, message);
}

std::vector<std::string> process_arguments()
{
    std::vector<std::string> args;
#if defined(_WIN32)
    const wchar_t* line = GetCommandLineW();
    if (line == nullptr) return args;
    std::wstring current;
    bool in_quote = false;
    bool has_token = false;
    auto flush = [&]() {
        if (!has_token) return;
        const int bytes = WideCharToMultiByte(CP_UTF8, 0, current.c_str(), static_cast<int>(current.size()), nullptr, 0, nullptr, nullptr);
        std::string utf8(static_cast<size_t>(bytes > 0 ? bytes : 0), '\0');
        if (bytes > 0)
            WideCharToMultiByte(CP_UTF8, 0, current.c_str(), static_cast<int>(current.size()), &utf8[0], bytes, nullptr, nullptr);
        args.push_back(std::move(utf8));
        current.clear();
        has_token = false;
    };
    for (const wchar_t* p = line; *p != L'\0'; ++p)
    {
        if (*p == L'"') { in_quote = !in_quote; has_token = true; }
        else if (!in_quote && (*p == L' ' || *p == L'\t')) flush();
        else { current.push_back(*p); has_token = true; }
    }
    flush();
#elif defined(__APPLE__)
    const int argc = *_NSGetArgc();
    char** argv = *_NSGetArgv();
    for (int i = 0; i < argc; ++i) args.emplace_back(argv[i]);
#else
    std::FILE* file = std::fopen("/proc/self/cmdline", "rb");
    if (file != nullptr)
    {
        std::string all;
        char chunk[512];
        size_t n = 0;
        while ((n = std::fread(chunk, 1, sizeof(chunk), file)) > 0) all.append(chunk, n);
        std::fclose(file);
        size_t start = 0;
        while (start < all.size())
        {
            const size_t end = all.find('\0', start);
            if (end == std::string::npos) { args.push_back(all.substr(start)); break; }
            args.push_back(all.substr(start, end - start));
            start = end + 1;
        }
    }
#endif
    return args;
}

uint32_t sign_in_state_value(bool is_logged_on)
{
    return is_logged_on ? FERRITE_ONLINE_SIGNED_IN : FERRITE_ONLINE_SIGNED_IN_OFFLINE;
}

bool relationship_blocks(int relationship)
{
    return relationship == k_EFriendRelationshipBlocked || relationship == k_EFriendRelationshipIgnored || relationship == k_EFriendRelationshipIgnoredFriend;
}

uint64_t server_id_from_blob(FerriteOnlineBlob blob, uint16_t platform)
{
    if (blob.data == nullptr) return 0;
    if (blob.size == sizeof(FerriteOnlineUserId))
    {
        FerriteOnlineUserId id;
        std::memcpy(&id, blob.data, sizeof(id));
        return id.platform == platform ? steam_id_of(id) : 0;
    }
    if (blob.size == 8) return steam_id_from_bytes(blob.data, 8);
    return 0;
}

void write_process_state(PayloadBuilder& pb, uint32_t value, const char* reason)
{
    const uint32_t at = pb.reserve_struct<FerriteOnlineProcessStatePayload>();
    FerriteOnlineProcessStatePayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.value = value;
    if (reason != nullptr) payload.reason = pb.add_string(reason);
    pb.write(at, payload);
}
} // namespace

static_assert(kEResultOk == k_EResultOK && kEResultNoConnection == k_EResultNoConnection && kEResultBusy == k_EResultBusy &&
                  kEResultTimeout == k_EResultTimeout && kEResultLimitExceeded == k_EResultLimitExceeded &&
                  kEResultDuplicateRequest == k_EResultDuplicateRequest,
    "encrypted_app_ticket.hpp EResult constants must match the SDK");
static_assert(kEncryptedAppTicketResponseCallback == EncryptedAppTicketResponse_t::k_iCallback, "callback id must match the SDK");

uint32_t code_from_eresult(int result)
{
    switch (result)
    {
    case k_EResultOK: return FERRITE_ONLINE_OK;
    case k_EResultNoConnection: return FERRITE_ONLINE_NETWORK_ERROR;
    case k_EResultTimeout: return FERRITE_ONLINE_TIMEOUT;
    case k_EResultAccessDenied: return FERRITE_ONLINE_ACCESS_DENIED;
    case k_EResultInvalidParam: return FERRITE_ONLINE_INVALID_ARGUMENT;
    case k_EResultBusy: return FERRITE_ONLINE_BUSY;
    case k_EResultLimitExceeded:
    case k_EResultRateLimitExceeded: return FERRITE_ONLINE_RATE_LIMITED;
    case k_EResultIgnored: return FERRITE_ONLINE_ACCESS_DENIED;
    default: return FERRITE_ONLINE_PLATFORM_ERROR;
    }
}

SteamPlatform::SteamPlatform() { std::memset(&table_, 0, sizeof(table_)); }

void SteamPlatform::configure(const ferrite::RuntimePluginHostV2& host)
{
    plugin_directory_ = host.plugin_directory != nullptr ? host.plugin_directory : "";
    plugin_settings_json_ = host.plugin_settings_json != nullptr ? host.plugin_settings_json : "{}";
}

// ---- events -------------------------------------------------------------------------------------------------------------
void SteamPlatform::log(uint32_t level, const std::string& text, uint32_t pii)
{
    if (host_ == nullptr || host_->log == nullptr || shut_down_) return;
    host_->log(host_->host, level, pii, FerriteOnlineStr{text.data(), static_cast<uint32_t>(text.size())});
}

void SteamPlatform::post(uint32_t kind, uint64_t request, uint64_t context, const FerriteOnlineResult& result, const PayloadBuilder* payload)
{
    if (host_ == nullptr || host_->post_event == nullptr || shut_down_) return;
    FerriteOnlineEvent event;
    std::memset(&event, 0, sizeof(event));
    event.struct_size = sizeof(event);
    event.kind = kind;
    event.request_id = request;
    event.context = context;
    event.result = result;
    event.payload_version = 1;
    if (payload != nullptr && payload->size() != 0)
    {
        event.payload = payload->data();
        event.payload_size = payload->size();
    }
    host_->post_event(host_->host, &event);
}

void SteamPlatform::post_event(uint32_t kind, uint64_t context, const PayloadBuilder* payload)
{
    post(kind, 0, context, make_result(FERRITE_ONLINE_OK), payload);
}

void SteamPlatform::complete(FerriteOnlineRequestId request, uint64_t context, const FerriteOnlineResult& result, const PayloadBuilder* payload)
{
    post(FERRITE_ONLINE_EVENT_COMPLETED, request, context, result, payload);
}

// ---- contexts -----------------------------------------------------------------------------------------------------------
ContextState* SteamPlatform::context_by_id(uint64_t id)
{
    if (id == 0) return nullptr;
    if (client_.id == id) return &client_;
    if (server_.id == id) return &server_;
    return nullptr;
}
ContextState* SteamPlatform::context_for_role(uint32_t role)
{
    if (role == FERRITE_ONLINE_ROLE_CLIENT) return client_.id != 0 ? &client_ : nullptr;
    if (role == FERRITE_ONLINE_ROLE_GAME_SERVER) return server_.id != 0 ? &server_ : nullptr;
    return nullptr;
}
ContextState* SteamPlatform::context_for_user(uint64_t user)
{
    if (user == 0) return nullptr;
    if (client_.id != 0 && client_.user == user) return &client_;
    if (server_.id != 0 && server_.user == user) return &server_;
    return nullptr;
}

uint64_t SteamPlatform::local_steam_id(const ContextState& ctx)
{
    if (ctx.role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) return S().SteamAPI_ISteamUser_GetSteamID(user_if_);
    if (ctx.role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) return S().SteamAPI_ISteamGameServer_GetSteamID(server_if_);
    return 0;
}

bool SteamPlatform::logged_on(const ContextState& ctx)
{
    if (ctx.role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) return S().SteamAPI_ISteamUser_BLoggedOn(user_if_);
    if (ctx.role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) return S().SteamAPI_ISteamGameServer_BLoggedOn(server_if_);
    return false;
}

void SteamPlatform::set_app_environment(int64_t app_id)
{
    // No steam_appid.txt: the app id travels in the environment of this process (read by steam_api at init).
    const std::string id = std::to_string(app_id);
#if defined(_WIN32)
    SetEnvironmentVariableA("SteamAppId", id.c_str());
    SetEnvironmentVariableA("SteamGameId", id.c_str());
    _putenv_s("SteamAppId", id.c_str());
    _putenv_s("SteamGameId", id.c_str());
#else
    setenv("SteamAppId", id.c_str(), 1);
    setenv("SteamGameId", id.c_str(), 1);
#endif
}

// ---- lifecycle ----------------------------------------------------------------------------------------------------------
// The app id of this process, decided once from the settings and the launch arguments. With per-product app ids and no product
// argument the platform is disabled: pre_init does nothing and initialize reports the service unavailable, so Steam is never started
// (the game's chooser runs first and starts the process again with the product).
void SteamPlatform::resolve_product()
{
    if (product_resolved_) return;
    product_resolved_ = true;
    product_ = select_product(plugin_settings_json_, process_arguments());
    disabled_ = !product_.enabled();
    if (!disabled_) app_id_ = product_.app_id;
    log(FERRITE_ONLINE_LOG_INFO, "STEAM: " + product_.message);
}

uint32_t SteamPlatform::pre_init(const FerriteOnlineHostV1* host, uint32_t* out_should_exit, FerriteOnlineResult* out_result)
{
    if (out_should_exit != nullptr) *out_should_exit = 0;
    if (host != nullptr) host_ = host;
    resolve_product();
    if (disabled_)
    {
        set_result(out_result, FERRITE_ONLINE_OK);
        return FERRITE_ONLINE_OK;
    }
    json_find_bool(plugin_settings_json_, "RestartIfNotLaunchedBySteam", restart_if_not_launched_by_steam_);
    // Never for the shared test app 480; only a project that ships under its own app id relaunches through the client.
    if (restart_if_not_launched_by_steam_ && app_id_ != 480)
    {
        std::string error;
        if (!lib_.load(plugin_directory_, error))
        {
            set_result(out_result, FERRITE_ONLINE_SERVICE_UNAVAILABLE, error.c_str());
            return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
        }
        if (S().SteamAPI_RestartAppIfNecessary(static_cast<uint32>(app_id_)) && out_should_exit != nullptr) *out_should_exit = 1;
    }
    set_result(out_result, FERRITE_ONLINE_OK);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::initialize(const FerriteOnlineHostV1* host, FerriteOnlineResult* out_result)
{
    if (host == nullptr)
    {
        set_result(out_result, FERRITE_ONLINE_INVALID_ARGUMENT, "No host table.");
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    }
    host_ = host;
    shut_down_ = false;
    platform_index_ = host->intern_platform != nullptr ? host->intern_platform(host->host, FerriteOnlineStr{"STEAM", 5}) : 0;
    resolve_product();
    if (disabled_)
    {
        library_error_ = product_.message;
        set_result(out_result, FERRITE_ONLINE_SERVICE_UNAVAILABLE, product_.message.c_str());
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    std::string error;
    if (!lib_.load(plugin_directory_, error))
    {
        library_error_ = error;
        set_result(out_result, FERRITE_ONLINE_SERVICE_UNAVAILABLE, error.c_str());
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    // "+connect_lobby <id>" and "+connect <string>": parsed here, delivered as sticky intents after the first pump.
    const std::vector<std::string> args = process_arguments();
    for (size_t i = 0; i + 1 < args.size(); ++i)
    {
        if (args[i] == "+connect_lobby") launch_lobby_ = std::strtoull(args[i + 1].c_str(), nullptr, 10);
        else if (args[i] == "+connect") launch_connect_ = args[i + 1];
    }
    set_result(out_result, FERRITE_ONLINE_OK);
    return FERRITE_ONLINE_OK;
}

void SteamPlatform::teardown_context(ContextState& ctx)
{
    if (ctx.id == 0) return;
    const FerriteOnlineContext id = ctx.id;
    const uint32_t role = ctx.role;
    leave_all_lobbies(id);
    close_all_connections(id);
    for (auto it = calls_.begin(); it != calls_.end();)
        it = (it->second.context == id) ? calls_.erase(it) : std::next(it);
    for (auto it = tickets_pending_.begin(); it != tickets_pending_.end();)
        it = (it->second.context == id) ? tickets_pending_.erase(it) : std::next(it);
    for (auto it = tickets_.begin(); it != tickets_.end();)
    {
        if (it->second.role == role)
        {
            if (it->second.game_connection && user_if_ != nullptr) S().SteamAPI_ISteamUser_TerminateGameConnection_DEPRECATED(user_if_, 0, 0);
            else if (role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_CancelAuthTicket(user_if_, it->second.ticket);
            if (role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_CancelAuthTicket(server_if_, it->second.ticket);
            it = tickets_.erase(it);
        }
        else ++it;
    }
    for (auto it = verifies_.begin(); it != verifies_.end();)
    {
        if (it->first.first == role)
        {
            if (role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_EndAuthSession(user_if_, it->first.second);
            if (role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_EndAuthSession(server_if_, it->first.second);
            it = verifies_.erase(it);
        }
        else ++it;
    }
    if (role == FERRITE_ONLINE_ROLE_CLIENT && friends_if_ != nullptr) S().SteamAPI_ISteamFriends_ClearRichPresence(friends_if_);
    if (role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_LogOff(server_if_);
    ctx = ContextState();
}

void SteamPlatform::shutdown()
{
    try
    {
        teardown_context(client_);
        teardown_context(server_);
        if (lib_.loaded())
        {
            // Anything the contexts no longer own (a context destroyed early, a connection accepted after teardown) must be closed
            // before Steam shuts down, or Steam warns that low level sockets are still open.
            {
                std::lock_guard<std::mutex> lock(conn_mu_);
                ISteamNetworkingSockets* all[2] = {client_sockets_, server_sockets_};
                for (ISteamNetworkingSockets* sockets : all)
                {
                    if (sockets == nullptr) continue;
                    for (auto& entry : connections_)
                        S().SteamAPI_ISteamNetworkingSockets_CloseConnection(sockets, entry.second.handle, k_ESteamNetConnectionEnd_App_Generic, "shutdown", false);
                    for (const Listener& listener : listeners_)
                        S().SteamAPI_ISteamNetworkingSockets_CloseListenSocket(sockets, listener.handle);
                }
                connections_.clear();
                listeners_.clear();
            }
            if (server_inited_) S().SteamGameServer_Shutdown();
            if (client_inited_) S().SteamAPI_Shutdown();
        }
    }
    catch (...) {}
    server_inited_ = false;
    client_inited_ = false;
    deferred_.clear();
    shut_down_ = true;
    host_ = nullptr;
}

bool SteamPlatform::init_client(const std::string&, FerriteOnlineResult* out_result)
{
    set_app_environment(app_id_);
    if (!client_inited_)
    {
        SteamErrMsg message;
        message[0] = '\0';
        const ESteamAPIInitResult r = S().SteamAPI_InitFlat(&message);
        if (r != k_ESteamAPIInitResult_OK)
        {
            std::string text = std::string("Steam initialization failed: ") + message;
            uint32_t code = FERRITE_ONLINE_PLATFORM_ERROR;
            if (r == k_ESteamAPIInitResult_NoSteamClient)
            {
                code = FERRITE_ONLINE_SERVICE_UNAVAILABLE;
                text = std::string("The Steam client is not running. ") + message;
            }
            else if (r == k_ESteamAPIInitResult_VersionMismatch) code = FERRITE_ONLINE_VERSION_MISMATCH;
            if (out_result != nullptr) *out_result = make_result(code, text.c_str(), static_cast<int64_t>(r), code == FERRITE_ONLINE_SERVICE_UNAVAILABLE);
            return false;
        }
        client_inited_ = true;
        if (!manual_dispatch_) { S().SteamAPI_ManualDispatch_Init(); manual_dispatch_ = true; }
    }
    user_if_ = S().SteamAPI_SteamUser_v023();
    friends_if_ = S().SteamAPI_SteamFriends_v018();
    matchmaking_if_ = S().SteamAPI_SteamMatchmaking_v009();
    client_sockets_ = S().SteamAPI_SteamNetworkingSockets_SteamAPI_v012();
    utils_if_ = S().SteamAPI_SteamNetworkingUtils_SteamAPI_v004();
    if (user_if_ == nullptr || friends_if_ == nullptr || matchmaking_if_ == nullptr || client_sockets_ == nullptr || utils_if_ == nullptr)
    {
        set_result(out_result, FERRITE_ONLINE_PLATFORM_ERROR, "A Steam interface is not available (client too old for SDK 1.63?).");
        return false;
    }
    client_.pipe = S().SteamAPI_GetHSteamPipe();
    client_.sockets = client_sockets_;
    S().SteamAPI_ISteamNetworkingSockets_InitAuthentication(client_sockets_);
    g_debug_output_sink = this;
    S().SteamAPI_ISteamNetworkingUtils_SetDebugOutputFunction(utils_if_, k_ESteamNetworkingSocketsDebugOutputType_Msg, &steam_networking_debug_output);
    if (relay_network_access_) S().SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess(utils_if_);
    return true;
}

bool SteamPlatform::init_server(const std::string&, FerriteOnlineResult* out_result)
{
    set_app_environment(app_id_);
    if (!server_inited_)
    {
        // The interface-version list SteamGameServer_InitEx (steam_gameserver.h) builds, verbatim.
        static const char kVersions[] =
            STEAMUTILS_INTERFACE_VERSION "\0"
            STEAMNETWORKINGUTILS_INTERFACE_VERSION "\0"
            STEAMGAMESERVER_INTERFACE_VERSION "\0"
            STEAMGAMESERVERSTATS_INTERFACE_VERSION "\0"
            STEAMHTTP_INTERFACE_VERSION "\0"
            STEAMINVENTORY_INTERFACE_VERSION "\0"
            STEAMNETWORKING_INTERFACE_VERSION "\0"
            STEAMNETWORKINGMESSAGES_INTERFACE_VERSION "\0"
            STEAMNETWORKINGSOCKETS_INTERFACE_VERSION "\0"
            STEAMUGC_INTERFACE_VERSION "\0"
            "\0";
        SteamErrMsg message;
        message[0] = '\0';
        const ESteamAPIInitResult r = S().SteamInternal_GameServer_Init_V2(0, static_cast<uint16>(game_port_), static_cast<uint16>(query_port_),
            eServerModeAuthentication, "1.0.0.0", kVersions, &message);
        if (r != k_ESteamAPIInitResult_OK)
        {
            const std::string text = std::string("Steam game server initialization failed: ") + message;
            const uint32_t code = r == k_ESteamAPIInitResult_VersionMismatch ? FERRITE_ONLINE_VERSION_MISMATCH : FERRITE_ONLINE_PLATFORM_ERROR;
            if (out_result != nullptr) *out_result = make_result(code, text.c_str(), static_cast<int64_t>(r));
            return false;
        }
        server_inited_ = true;
        if (!manual_dispatch_) { S().SteamAPI_ManualDispatch_Init(); manual_dispatch_ = true; }
    }
    server_if_ = S().SteamAPI_SteamGameServer_v015();
    server_sockets_ = S().SteamAPI_SteamGameServerNetworkingSockets_SteamAPI_v012();
    if (utils_if_ == nullptr) utils_if_ = S().SteamAPI_SteamNetworkingUtils_SteamAPI_v004();
    if (server_if_ == nullptr || server_sockets_ == nullptr || utils_if_ == nullptr)
    {
        set_result(out_result, FERRITE_ONLINE_PLATFORM_ERROR, "A Steam game server interface is not available.");
        return false;
    }
    const std::string product = std::to_string(app_id_);
    S().SteamAPI_ISteamGameServer_SetProduct(server_if_, product.c_str());
    S().SteamAPI_ISteamGameServer_SetModDir(server_if_, "ferrite");
    S().SteamAPI_ISteamGameServer_SetGameDescription(server_if_, "Ferrite dedicated server");
    S().SteamAPI_ISteamGameServer_SetDedicatedServer(server_if_, true);
    S().SteamAPI_ISteamGameServer_LogOnAnonymous(server_if_);
    // Server listing (the master server list) is not offered by this platform: Sessions are lobbies.
    S().SteamAPI_ISteamGameServer_SetAdvertiseServerActive(server_if_, false);
    server_.pipe = S().SteamGameServer_GetHSteamPipe();
    server_.sockets = server_sockets_;
    S().SteamAPI_ISteamNetworkingSockets_InitAuthentication(server_sockets_);
    if (relay_network_access_) S().SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess(utils_if_);
    return true;
}

uint32_t SteamPlatform::create_context(uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out_context, FerriteOnlineResult* out_result)
{
    if (out_context == nullptr)
    {
        set_result(out_result, FERRITE_ONLINE_INVALID_ARGUMENT, "No output context.");
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    }
    *out_context = 0;
    if (!lib_.loaded())
    {
        set_result(out_result, FERRITE_ONLINE_SERVICE_UNAVAILABLE, library_error_.empty() ? "The Steam library is not loaded." : library_error_.c_str());
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    std::string settings = to_string(settings_json);
    if (settings.empty()) settings = plugin_settings_json_;
    // A launched product fixed the app id for this process; only a single-app-id game reads it from the context settings.
    if (product_.state == ProductState::SingleAppId) json_find_int(settings, "AppId", app_id_);
    json_find_int(settings, "GameServerPort", game_port_);
    json_find_int(settings, "QueryPort", query_port_);
    json_find_bool(settings, "RelayNetworkAccess", relay_network_access_);

    FerriteOnlineResult result = make_result(FERRITE_ONLINE_OK);
    if (role == FERRITE_ONLINE_ROLE_CLIENT)
    {
        if (client_.id != 0)
        {
            set_result(out_result, FERRITE_ONLINE_ALREADY_EXISTS, "A client context already exists.");
            return FERRITE_ONLINE_ALREADY_EXISTS;
        }
        if (!init_client(settings, &result))
        {
            if (out_result != nullptr) *out_result = result;
            return result.code;
        }
        client_.id = next_handle();
        client_.role = role;
        client_.user = next_handle();
        *out_context = client_.id;
    }
    else if (role == FERRITE_ONLINE_ROLE_GAME_SERVER)
    {
        if (server_.id != 0)
        {
            set_result(out_result, FERRITE_ONLINE_ALREADY_EXISTS, "A game server context already exists.");
            return FERRITE_ONLINE_ALREADY_EXISTS;
        }
        if (!init_server(settings, &result))
        {
            if (out_result != nullptr) *out_result = result;
            return result.code;
        }
        server_.id = next_handle();
        server_.role = role;
        server_.user = next_handle(); // the dedicated server identity is this context's one "local user"
        *out_context = server_.id;
    }
    else
    {
        set_result(out_result, FERRITE_ONLINE_INVALID_ARGUMENT, "Unknown role.");
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    }
    set_result(out_result, FERRITE_ONLINE_OK);
    return FERRITE_ONLINE_OK;
}

void SteamPlatform::destroy_context(FerriteOnlineContext context)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return;
    teardown_context(*ctx);
}

// ---- capabilities and limits --------------------------------------------------------------------------------------------
uint32_t SteamPlatform::has_capability(FerriteOnlineContext context, uint32_t capability)
{
    const ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return 0;
    const bool client = ctx->role == FERRITE_ONLINE_ROLE_CLIENT;
    switch (capability)
    {
    // transport and tickets: both roles
    case FERRITE_ONLINE_CAP_CONNECTIONS:
    case FERRITE_ONLINE_CAP_RELIABLE_CHANNEL:
    case FERRITE_ONLINE_CAP_CONNECTION_LANES:
    case FERRITE_ONLINE_CAP_PING_ESTIMATION:
    case FERRITE_ONLINE_CAP_TRANSPORT_IDENTITY:
    case FERRITE_ONLINE_CAP_AUTH_TICKETS:
    case FERRITE_ONLINE_CAP_SERVER_BOUND_TICKETS:
        return 1;
    // client only
    case FERRITE_ONLINE_CAP_SESSIONS:
    case FERRITE_ONLINE_CAP_SESSION_SEARCH:
    case FERRITE_ONLINE_CAP_SESSION_MESSAGES:
    case FERRITE_ONLINE_CAP_PARTIES:
    case FERRITE_ONLINE_CAP_TRANSFER_OWNERSHIP:
    case FERRITE_ONLINE_CAP_REGISTERED_PLAYERS:
    case FERRITE_ONLINE_CAP_PRESENCE:
    case FERRITE_ONLINE_CAP_JOIN_INFO:
    case FERRITE_ONLINE_CAP_FRIENDS:
    case FERRITE_ONLINE_CAP_INVITE_UI:
    case FERRITE_ONLINE_CAP_SEND_INVITE:
    case FERRITE_ONLINE_CAP_PROFILE_UI:
    case FERRITE_ONLINE_CAP_STORE_UI:
    case FERRITE_ONLINE_CAP_RECENT_PLAYERS:
    case FERRITE_ONLINE_CAP_PRIVILEGES:
    case FERRITE_ONLINE_CAP_BLOCK_LIST:
    case FERRITE_ONLINE_CAP_COMMUNICATION_CHECK:
    case FERRITE_ONLINE_CAP_OVERLAY:
        return client ? 1 : 0;
    // not provided: one regular lobby per user (no concurrent party and match), no kick enforcement, no service
    // matchmaking, no localized presence tokens, no login / sign-in UI / linked accounts (the Steam client signs in), one
    // local user, no text filter, no dedicated server listing (server browser), no suspend.
    default:
        return 0;
    }
}

uint32_t SteamPlatform::get_limits(FerriteOnlineContext context, FerriteOnlineLimits* out)
{
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (context_by_id(context) == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->max_attribute_key_bytes = kAttributeKeyBytes;
    out->max_attribute_value_bytes = kAttributeValueBytes; // the whole lobby metadata also shares one 8192 byte budget
    out->max_session_attributes = 64;
    out->max_member_attributes = 16;
    out->max_session_members = kMaxLobbyMembers;
    out->max_search_results = 50;                          // Steam's default lobby list size
    out->max_ticket_bytes = kMaxTicketBytes;
    out->max_datagram_payload_bytes = 1200;                // unreliable payload floor guidance (a longer message is lost whole if one packet is)
    out->max_reliable_message_bytes = static_cast<uint32_t>(k_cbMaxSteamNetworkingSocketsMessageSizeSend);
    out->max_lanes = 16;                                   // conservative: ConfigureConnectionLanes accepts more
    out->calls_per_minute[FERRITE_ONLINE_SERVICE_SESSIONS] = 60;
    return FERRITE_ONLINE_OK;
}

void SteamPlatform::on_host_completion(FerriteOnlineRequestId, const FerriteOnlineResult*, const uint8_t*, uint32_t) {}

// ---- cancel -------------------------------------------------------------------------------------------------------------
void SteamPlatform::cancel(FerriteOnlineRequestId request)
{
    // The engine has already completed the request; a late successful completion is compensated by the engine, so pending
    // Steam calls simply run to completion. Work that holds Steam state before it completes is released here.
    for (auto it = tickets_pending_.begin(); it != tickets_pending_.end(); ++it)
    {
        if (it->second.request != request) continue;
        const TicketPending pending = it->second;
        if (pending.role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_CancelAuthTicket(user_if_, it->first);
        if (pending.role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_CancelAuthTicket(server_if_, it->first);
        tickets_.erase(pending.handle);
        tickets_pending_.erase(it);
        break;
    }
    for (auto it = verifies_.begin(); it != verifies_.end(); ++it)
    {
        if (it->second.request != request) continue;
        if (it->first.first == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_EndAuthSession(user_if_, it->first.second);
        if (it->first.first == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_EndAuthSession(server_if_, it->first.second);
        verifies_.erase(it);
        break;
    }
    cancel_pending_connection(request);
}

// ---- pump and the manual callback dispatcher ----------------------------------------------------------------------------
void SteamPlatform::pump(uint64_t now_us)
{
    if (shut_down_ || !lib_.loaded()) return;
    now_us_ = now_us;
    try
    {
        std::vector<std::function<void()>> work;
        work.swap(deferred_);
        for (auto& item : work) item();
        post_local_user_added();
        if (client_.id != 0 && client_inited_) pump_pipe(client_.pipe, FERRITE_ONLINE_ROLE_CLIENT);
        if (server_.id != 0 && server_inited_) pump_pipe(server_.pipe, FERRITE_ONLINE_ROLE_GAME_SERVER);
        post_launch_intents();
        if (friends_dirty_ && client_.id != 0 && now_us_ - last_friends_post_us_ >= 1000000u)
        {
            friends_dirty_ = false;
            last_friends_post_us_ = now_us_;
            post_event(FERRITE_ONLINE_EVENT_FRIENDS_CHANGED, client_.id, nullptr);
        }
    }
    catch (...)
    {
        log(FERRITE_ONLINE_LOG_ERROR, "STEAM pump: an exception was contained.");
    }
}

void SteamPlatform::pump_pipe(HSteamPipe pipe, uint32_t role)
{
    S().SteamAPI_ManualDispatch_RunFrame(pipe);
    CallbackMsg_t message;
    std::memset(&message, 0, sizeof(message));
    while (S().SteamAPI_ManualDispatch_GetNextCallback(pipe, &message))
    {
        try
        {
            if (message.m_iCallback == SteamAPICallCompleted_t::k_iCallback && message.m_cubParam >= static_cast<int>(sizeof(SteamAPICallCompleted_t)))
            {
                SteamAPICallCompleted_t completed;
                std::memcpy(&completed, message.m_pubParam, sizeof(completed));
                if (calls_.find(completed.m_hAsyncCall) != calls_.end())
                {
                    std::vector<uint8_t> data(completed.m_cubParam);
                    bool failed = false;
                    const bool ok = S().SteamAPI_ManualDispatch_GetAPICallResult(pipe, completed.m_hAsyncCall, data.data(),
                        static_cast<int>(data.size()), completed.m_iCallback, &failed);
                    handle_call_result(completed.m_hAsyncCall, completed.m_iCallback, !ok || failed, data);
                }
            }
            else
            {
                handle_callback(role, message.m_iCallback, message.m_pubParam, message.m_cubParam);
            }
        }
        catch (...)
        {
            log(FERRITE_ONLINE_LOG_ERROR, "STEAM callback handler: an exception was contained.");
        }
        S().SteamAPI_ManualDispatch_FreeLastCallback(pipe);
    }
}

void SteamPlatform::handle_call_result(uint64_t call, int callback_id, bool failed, const std::vector<uint8_t>& data)
{
    auto it = calls_.find(call);
    if (it == calls_.end()) return;
    const PendingCall pending = it->second;
    calls_.erase(it);
    switch (pending.kind)
    {
    case CallKind::CreateLobby: on_lobby_created(pending, failed, data.data(), data.size()); break;
    case CallKind::JoinLobby: on_lobby_entered(pending, failed, data.data(), data.size()); break;
    case CallKind::LobbyList: find_in_flight_ = 0; on_lobby_list(pending, failed, data.data(), data.size()); break;
    case CallKind::EncryptedAppTicket:
        if (encrypted_ticket_request_ == pending.request) encrypted_ticket_request_ = 0;
        if (callback_id != kEncryptedAppTicketResponseCallback) failed = true;
        on_encrypted_app_ticket(pending, failed, data.data(), data.size());
        break;
    }
}

void SteamPlatform::post_local_user_state(ContextState& ctx, uint32_t kind)
{
    PayloadBuilder pb;
    const uint32_t at = pb.reserve_struct<FerriteOnlineLocalUserPayload>();
    FerriteOnlineLocalUserPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.user = ctx.user;
    payload.sign_in_state = sign_in_state_value(logged_on(ctx));
    payload.during_session = 1;
    pb.write(at, payload);
    post_event(kind, ctx.id, &pb);
}

void SteamPlatform::post_local_user_added()
{
    ContextState* contexts[2] = {&client_, &server_};
    for (ContextState* ctx : contexts)
    {
        if (ctx->id == 0 || ctx->user_added_posted) continue;
        ctx->user_added_posted = true;
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineLocalUserPayload>();
        FerriteOnlineLocalUserPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.user = ctx->user;
        payload.sign_in_state = sign_in_state_value(logged_on(*ctx));
        pb.write(at, payload);
        post_event(FERRITE_ONLINE_EVENT_LOCAL_USER_ADDED, ctx->id, &pb);
    }
}

void SteamPlatform::post_launch_intents()
{
    if (launch_intents_posted_ || client_.id == 0) return;
    launch_intents_posted_ = true;
    if (launch_lobby_ != 0)
    {
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineIntentPayload>();
        FerriteOnlineIntentPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.user = client_.user;
        const FerriteOnlineSessionId session = make_session_id(platform_index_, launch_lobby_);
        payload.session_id = pb.add_struct(&session, sizeof(session));
        pb.write(at, payload);
        post_event(FERRITE_ONLINE_EVENT_INVITE_ACCEPTED, client_.id, &pb);
    }
    if (!launch_connect_.empty())
    {
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineIntentPayload>();
        FerriteOnlineIntentPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.user = client_.user;
        payload.connect = pb.add_string(launch_connect_);
        pb.write(at, payload);
        post_event(FERRITE_ONLINE_EVENT_JOIN_REQUESTED, client_.id, &pb);
    }
}

void SteamPlatform::handle_callback(uint32_t role, int id, const uint8_t* data, int size)
{
#define FO_CB(T) (id == T::k_iCallback && size >= static_cast<int>(sizeof(T)))
    ContextState* ctx = context_for_role(role);
    if (ctx == nullptr) return;

    if (id == SteamServersConnected_t::k_iCallback)
    {
        PayloadBuilder state;
        write_process_state(state, 1, nullptr);
        post_event(FERRITE_ONLINE_EVENT_CONNECTIVITY_CHANGED, ctx->id, &state);
        post_local_user_state(*ctx, FERRITE_ONLINE_EVENT_SIGN_IN_STATE_CHANGED);
        post_local_user_state(*ctx, FERRITE_ONLINE_EVENT_PRIVILEGES_CHANGED);
        return;
    }
    if (id == SteamServersDisconnected_t::k_iCallback ||
        (FO_CB(SteamServerConnectFailure_t) && !reinterpret_cast<const SteamServerConnectFailure_t*>(data)->m_bStillRetrying))
    {
        PayloadBuilder state;
        write_process_state(state, 0, nullptr);
        post_event(FERRITE_ONLINE_EVENT_CONNECTIVITY_CHANGED, ctx->id, &state);
        post_local_user_state(*ctx, FERRITE_ONLINE_EVENT_SIGN_IN_STATE_CHANGED);
        post_local_user_state(*ctx, FERRITE_ONLINE_EVENT_PRIVILEGES_CHANGED);
        return;
    }
    if (FO_CB(GetAuthSessionTicketResponse_t))
    {
        const auto* response = reinterpret_cast<const GetAuthSessionTicketResponse_t*>(data);
        auto it = tickets_pending_.find(response->m_hAuthTicket);
        if (it == tickets_pending_.end()) return;
        const TicketPending pending = it->second;
        tickets_pending_.erase(it);
        if (response->m_eResult != k_EResultOK)
        {
            tickets_.erase(pending.handle);
            complete(pending.request, pending.context,
                make_result(code_from_eresult(response->m_eResult), "Steam did not issue the auth ticket.", response->m_eResult));
            return;
        }
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineTicketPayload>();
        FerriteOnlineTicketPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.ticket = pending.handle;
        payload.bytes = pb.add_bytes(pending.bytes.data(), static_cast<uint32_t>(pending.bytes.size()));
        pb.write(at, payload);
        complete(pending.request, pending.context, make_result(FERRITE_ONLINE_OK), &pb);
        return;
    }
    if (FO_CB(ValidateAuthTicketResponse_t))
    {
        const auto* response = reinterpret_cast<const ValidateAuthTicketResponse_t*>(data);
        const uint64_t steam = response->m_SteamID.ConvertToUint64();
        auto it = verifies_.find(std::make_pair(role, steam));
        if (it == verifies_.end())
        {
            log(FERRITE_ONLINE_LOG_VERBOSE, "STEAM auth: a validation update arrived without a pending verify.");
            return;
        }
        const VerifyPending pending = it->second;
        verifies_.erase(it);
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineVerifyPayload>();
        FerriteOnlineVerifyPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        if (response->m_eAuthSessionResponse == k_EAuthSessionResponseOK)
        {
            payload.outcome = FERRITE_ONLINE_VERIFIED;
            const FerriteOnlineUserId verified = user_id_for(steam);
            payload.verified_id = pb.add_struct(&verified, sizeof(verified));
        }
        else
        {
            payload.outcome = response->m_eAuthSessionResponse == k_EAuthSessionResponseVACCheckTimedOut ? FERRITE_ONLINE_UNVERIFIABLE : FERRITE_ONLINE_REJECTED;
            payload.reject_reason = static_cast<uint32_t>(response->m_eAuthSessionResponse);
        }
        pb.write(at, payload);
        // A failed verification is a successful request with outcome REJECTED, so it never triggers compensation.
        complete(pending.request, pending.context, make_result(FERRITE_ONLINE_OK), &pb);
        if (payload.outcome != FERRITE_ONLINE_VERIFIED)
        {
            if (role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_EndAuthSession(user_if_, steam);
            if (role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_EndAuthSession(server_if_, steam);
        }
        return;
    }
    if (FO_CB(GameOverlayActivated_t))
    {
        PayloadBuilder state;
        write_process_state(state, reinterpret_cast<const GameOverlayActivated_t*>(data)->m_bActive ? 1u : 0u, nullptr);
        post_event(FERRITE_ONLINE_EVENT_OVERLAY_ACTIVATED, ctx->id, &state);
        return;
    }
    if (FO_CB(SteamRelayNetworkStatus_t))
    {
        const auto* status = reinterpret_cast<const SteamRelayNetworkStatus_t*>(data);
        log(FERRITE_ONLINE_LOG_VERBOSE, std::string("STEAM relay network: ") + status->m_debugMsg);
        if (status->m_eAvail == k_ESteamNetworkingAvailability_Failed || status->m_eAvail == k_ESteamNetworkingAvailability_CannotTry)
        {
            PayloadBuilder state;
            write_process_state(state, FERRITE_ONLINE_SERVICE_CONNECTIONS, status->m_debugMsg);
            post_event(FERRITE_ONLINE_EVENT_SERVICE_DEGRADED, ctx->id, &state);
        }
        return;
    }
    if (FO_CB(SteamNetConnectionStatusChangedCallback_t)) { on_connection_status(role, data, size); return; }
    if (role != FERRITE_ONLINE_ROLE_CLIENT) return;
    if (FO_CB(PersonaStateChange_t)) { on_persona_state_change(data, size); return; }
    if (FO_CB(LobbyChatUpdate_t)) { on_lobby_chat_update(data, size); return; }
    if (FO_CB(LobbyDataUpdate_t)) { on_lobby_data_update(data, size); return; }
    if (FO_CB(LobbyChatMsg_t)) { on_lobby_chat_msg(data, size); return; }
    if (FO_CB(LobbyGameCreated_t)) { on_lobby_game_created(data, size); return; }
    if (FO_CB(LobbyKicked_t)) { on_lobby_kicked(data, size); return; }
    if (FO_CB(LobbyInvite_t)) { on_lobby_invite(data, size); return; }
    if (FO_CB(GameLobbyJoinRequested_t)) { on_game_lobby_join_requested(data, size); return; }
    if (FO_CB(GameRichPresenceJoinRequested_t))
    {
        const auto* request = reinterpret_cast<const GameRichPresenceJoinRequested_t*>(data);
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineIntentPayload>();
        FerriteOnlineIntentPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.user = client_.user;
        if (request->m_steamIDFriend.IsValid())
        {
            const FerriteOnlineUserId from = user_id_for(request->m_steamIDFriend.ConvertToUint64());
            payload.from_user = pb.add_struct(&from, sizeof(from));
        }
        payload.connect = pb.add_string(request->m_rgchConnect);
        pb.write(at, payload);
        post_event(FERRITE_ONLINE_EVENT_JOIN_REQUESTED, client_.id, &pb);
        return;
    }
    // LobbyEnter_t as a plain callback duplicates the JoinLobby / CreateLobby call results handled above; the rest is not used.
#undef FO_CB
}

// ---- Identity -----------------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::id_enumerate_local_users(FerriteOnlineContext context, FerriteOnlineLocalUser* out, uint32_t capacity)
{
    const ContextState* ctx = context_by_id(context);
    if (ctx == nullptr || ctx->user == 0) return 0;
    if (out != nullptr && capacity >= 1) out[0] = ctx->user;
    return 1;
}

FerriteOnlineLocalUser SteamPlatform::id_primary_local_user(FerriteOnlineContext context)
{
    const ContextState* ctx = context_by_id(context);
    return ctx != nullptr ? ctx->user : 0;
}

uint32_t SteamPlatform::id_sign_in_state(FerriteOnlineLocalUser user)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_SIGNED_OUT;
    return sign_in_state_value(logged_on(*ctx));
}

uint32_t SteamPlatform::id_user_id(FerriteOnlineLocalUser user, FerriteOnlineUserId* out)
{
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    const uint64_t steam = local_steam_id(*ctx);
    if (steam == 0) return FERRITE_ONLINE_NOT_SIGNED_IN;
    *out = user_id_for(steam);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::id_display_name(FerriteOnlineLocalUser user, uint32_t* out_kind, char* buffer, uint32_t capacity, uint32_t* needed)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (out_kind != nullptr) *out_kind = FERRITE_ONLINE_DISPLAY_NAME_PLATFORM;
    if (ctx->role == FERRITE_ONLINE_ROLE_GAME_SERVER) return write_text("dedicated server", buffer, capacity, needed);
    const char* name = S().SteamAPI_ISteamFriends_GetPersonaName(friends_if_);
    return write_text(name != nullptr ? name : "", buffer, capacity, needed);
}

uint32_t SteamPlatform::id_display_name_for(FerriteOnlineLocalUser viewer, const FerriteOnlineUserId* target, char* buffer, uint32_t capacity, uint32_t* needed)
{
    ContextState* ctx = context_for_user(viewer);
    if (ctx == nullptr || target == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    const uint64_t steam = steam_id_of(*target);
    if (steam == 0 || target->platform != platform_index_) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const char* name = steam == local_steam_id(*ctx) ? S().SteamAPI_ISteamFriends_GetPersonaName(friends_if_)
                                                      : S().SteamAPI_ISteamFriends_GetFriendPersonaName(friends_if_, steam);
    return write_text(name != nullptr ? name : "", buffer, capacity, needed);
}

uint32_t SteamPlatform::id_user_id_to_text(const FerriteOnlineUserId* id, char* buffer, uint32_t capacity, uint32_t* needed)
{
    if (id == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const uint64_t steam = steam_id_of(*id);
    if (steam == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return write_text(std::to_string(steam), buffer, capacity, needed); // decimal SteamID64
}

uint32_t SteamPlatform::id_user_id_from_text(FerriteOnlineStr text, FerriteOnlineUserId* out)
{
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const std::string value = to_string(text);
    if (value.empty() || value.size() > 20) return FERRITE_ONLINE_INVALID_ARGUMENT;
    for (const char c : value)
        if (c < '0' || c > '9') return FERRITE_ONLINE_INVALID_ARGUMENT;
    const uint64_t steam = std::strtoull(value.c_str(), nullptr, 10);
    if (steam == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    *out = user_id_for(steam);
    return FERRITE_ONLINE_OK;
}

uint32_t SteamPlatform::id_login(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const FerriteOnlineCredentials* credentials)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (user != 0 && user != ctx->user) return FERRITE_ONLINE_NOT_FOUND;
    const uint32_t kind = credentials != nullptr ? credentials->kind : static_cast<uint32_t>(FERRITE_ONLINE_CREDENTIAL_AUTO);
    if (kind != FERRITE_ONLINE_CREDENTIAL_AUTO && kind != FERRITE_ONLINE_CREDENTIAL_SYSTEM_UI && kind != FERRITE_ONLINE_CREDENTIAL_DEVELOPER)
        return FERRITE_ONLINE_NOT_SUPPORTED;
    const FerriteOnlineContext context_id = ctx->id;
    defer([this, request, context_id]() {
        ContextState* c = context_by_id(context_id);
        if (c == nullptr)
        {
            complete(request, context_id, make_result(FERRITE_ONLINE_CANCELLED, "Context destroyed."));
            return;
        }
        if (!logged_on(*c))
        {
            complete(request, context_id, make_result(FERRITE_ONLINE_NOT_SIGNED_IN, "Steam is not connected.", 0, true));
            return;
        }
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineLoginPayload>();
        FerriteOnlineLoginPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.user = c->user;
        pb.write(at, payload);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}

// ---- Auth ---------------------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::auth_request_ticket(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlineAudience* audience)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (audience == nullptr || audience->struct_size < sizeof(FerriteOnlineAudience)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (audience->kind == FERRITE_ONLINE_AUDIENCE_APP_DATA) return request_encrypted_app_ticket(*ctx, request, user, audience);
    if (audience->kind == FERRITE_ONLINE_AUDIENCE_GAME_CONNECTION) return request_game_connection_blob(*ctx, request, audience);

    SteamNetworkingIdentity identity;
    identity.Clear();
    bool bound = false;
    if (audience->kind == FERRITE_ONLINE_AUDIENCE_SERVER_IDENTITY)
    {
        const uint64_t server = server_id_from_blob(audience->bytes, platform_index_);
        if (server == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
        identity.SetSteamID64(server); // Steam only lets this server identity validate the ticket
        bound = true;
    }
    else if (audience->kind != FERRITE_ONLINE_AUDIENCE_NONCE)
    {
        // NONCE: an unbound ticket (Steam cannot bind a nonce). SERVICE: web API tickets are not offered.
        return FERRITE_ONLINE_NOT_SUPPORTED;
    }
    if (!logged_on(*ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;

    std::vector<uint8_t> buffer(kMaxTicketBytes);
    uint32 size = 0;
    HAuthTicket ticket = k_HAuthTicketInvalid;
    if (ctx->role == FERRITE_ONLINE_ROLE_CLIENT)
        ticket = S().SteamAPI_ISteamUser_GetAuthSessionTicket(user_if_, buffer.data(), static_cast<int>(buffer.size()), &size, bound ? &identity : nullptr);
    else
        ticket = S().SteamAPI_ISteamGameServer_GetAuthSessionTicket(server_if_, buffer.data(), static_cast<int>(buffer.size()), &size, bound ? &identity : nullptr);
    if (ticket == k_HAuthTicketInvalid) return FERRITE_ONLINE_PLATFORM_ERROR;
    buffer.resize(size);

    TicketPending pending;
    pending.request = request;
    pending.context = ctx->id;
    pending.handle = next_handle();
    pending.role = ctx->role;
    pending.bytes = std::move(buffer);
    TicketRecord record;
    record.role = ctx->role;
    record.ticket = ticket;
    tickets_[pending.handle] = record;
    tickets_pending_[ticket] = std::move(pending);
    return FERRITE_ONLINE_PENDING;
}

// FERRITE_ONLINE_AUDIENCE_GAME_CONNECTION: ISteamUser::InitiateGameConnection (the flat API's _DEPRECATED entry) makes the connection blob a game server
// that authenticates clients the older way hands to its Steam server interface. The server id is the audience bytes; the server address is not
// given (ip 0, port 0, secure true). Client role only. The blob is never logged. The blob is a ticket record without a Steam handle:
// auth_cancel_ticket calls TerminateGameConnection(0, 0).
uint32_t SteamPlatform::request_game_connection_blob(ContextState& ctx, FerriteOnlineRequestId request, const FerriteOnlineAudience* audience)
{
    if (ctx.role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    const uint64_t server = server_id_from_blob(audience->bytes, platform_index_);
    if (server == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (!logged_on(ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (user_if_ == nullptr) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;

    std::vector<uint8_t> buffer(kGameConnectionBlobBytes);
    const int size = S().SteamAPI_ISteamUser_InitiateGameConnection_DEPRECATED(user_if_, buffer.data(), static_cast<int>(buffer.size()), server, 0, 0, true);
    if (size <= 0 || static_cast<uint32_t>(size) > buffer.size() || static_cast<uint32_t>(size) > kMaxTicketBytes)
    {
        S().SteamAPI_ISteamUser_TerminateGameConnection_DEPRECATED(user_if_, 0, 0);
        return FERRITE_ONLINE_PLATFORM_ERROR;
    }
    buffer.resize(static_cast<size_t>(size));

    const uint64_t handle = next_handle();
    TicketRecord record;
    record.role = FERRITE_ONLINE_ROLE_CLIENT;
    record.ticket = k_HAuthTicketInvalid;
    record.game_connection = true;
    tickets_[handle] = record;
    const FerriteOnlineContext context_id = ctx.id;
    defer([this, request, context_id, handle, blob = std::move(buffer)]() {
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlineTicketPayload>();
        FerriteOnlineTicketPayload payload;
        std::memset(&payload, 0, sizeof(payload));
        payload.ticket = handle;
        payload.bytes = pb.add_bytes(blob.data(), static_cast<uint32_t>(blob.size()));
        pb.write(at, payload);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::auth_cancel_ticket(FerriteOnlineTicketHandle handle)
{
    auto it = tickets_.find(handle);
    if (it == tickets_.end()) return;
    const TicketRecord record = it->second;
    tickets_.erase(it);
    if (record.game_connection)
    {
        if (user_if_ != nullptr) S().SteamAPI_ISteamUser_TerminateGameConnection_DEPRECATED(user_if_, 0, 0);
        return;
    }
    if (record.ticket == k_HAuthTicketInvalid) return; // an encrypted app ticket has no Steam handle to cancel
    tickets_pending_.erase(record.ticket);
    if (record.role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_CancelAuthTicket(user_if_, record.ticket);
    if (record.role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_CancelAuthTicket(server_if_, record.ticket);
}

// Caller data bound into an encrypted application ticket (FERRITE_ONLINE_AUDIENCE_APP_DATA). Client role only; Steam serves one
// request at a time and rate limits them, so a second request while one is in flight answers BUSY. Ticket bytes are never logged.
uint32_t SteamPlatform::request_encrypted_app_ticket(ContextState& ctx, FerriteOnlineRequestId request, FerriteOnlineLocalUser,
    const FerriteOnlineAudience* audience)
{
    if (ctx.role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    const uint32_t check = check_app_data_audience(audience);
    if (check != FERRITE_ONLINE_OK) return check;
    if (!logged_on(ctx)) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (user_if_ == nullptr) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    if (encrypted_ticket_request_ != 0 && now_us_ - encrypted_ticket_started_us_ < kEncryptedTicketStaleUs) return FERRITE_ONLINE_BUSY;

    // Steam copies the data during the call; a local copy keeps the pointer non-const as the flat API wants.
    std::vector<uint8_t> data(audience->bytes.data, audience->bytes.data + audience->bytes.size);
    const SteamAPICall_t call = S().SteamAPI_ISteamUser_RequestEncryptedAppTicket(user_if_, data.empty() ? nullptr : data.data(),
        static_cast<int>(data.size()));
    if (call == 0) return FERRITE_ONLINE_NETWORK_ERROR;
    PendingCall pending;
    pending.kind = CallKind::EncryptedAppTicket;
    pending.request = request;
    pending.context = ctx.id;
    pending.ticket_handle = next_handle();
    calls_[call] = std::move(pending);
    encrypted_ticket_request_ = request;
    encrypted_ticket_started_us_ = now_us_;
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::on_encrypted_app_ticket(const PendingCall& call, bool failed, const uint8_t* data, size_t size)
{
    int eresult = 0;
    if (!failed && size >= sizeof(EncryptedAppTicketResponse_t))
    {
        EncryptedAppTicketResponse_t response;
        std::memcpy(&response, data, sizeof(response));
        eresult = static_cast<int>(response.m_eResult);
    }
    else
    {
        failed = true;
    }
    const EncryptedTicketOutcome outcome = map_encrypted_ticket_result(failed, eresult);
    if (outcome.code != FERRITE_ONLINE_OK)
    {
        complete(call.request, call.context, make_result(outcome.code, outcome.message, eresult, outcome.retryable, outcome.retry_after_ms));
        return;
    }
    std::vector<uint8_t> buffer(kEncryptedTicketBufferBytes);
    uint32 size_out = 0;
    bool ok = user_if_ != nullptr &&
              S().SteamAPI_ISteamUser_GetEncryptedAppTicket(user_if_, buffer.data(), static_cast<int>(buffer.size()), &size_out);
    if (!ok && user_if_ != nullptr && size_out > buffer.size() && size_out <= kEncryptedTicketMaxBytes)
    {
        buffer.resize(size_out); // Steam reports the size it needs
        ok = S().SteamAPI_ISteamUser_GetEncryptedAppTicket(user_if_, buffer.data(), static_cast<int>(buffer.size()), &size_out);
    }
    if (!ok || size_out == 0 || size_out > buffer.size())
    {
        complete(call.request, call.context, make_result(FERRITE_ONLINE_PLATFORM_ERROR, "Steam issued the encrypted app ticket but it could not be read.", eresult));
        return;
    }
    TicketRecord record;
    record.role = FERRITE_ONLINE_ROLE_CLIENT;
    record.ticket = k_HAuthTicketInvalid; // no Steam handle: auth_cancel_ticket only forgets the record
    tickets_[call.ticket_handle] = record;
    PayloadBuilder pb;
    const uint32_t at = pb.reserve_struct<FerriteOnlineTicketPayload>();
    FerriteOnlineTicketPayload payload;
    std::memset(&payload, 0, sizeof(payload));
    payload.ticket = call.ticket_handle;
    payload.bytes = pb.add_bytes(buffer.data(), size_out);
    pb.write(at, payload);
    complete(call.request, call.context, make_result(FERRITE_ONLINE_OK), &pb);
}

uint32_t SteamPlatform::auth_begin_verify(FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineBlob ticket,
    const FerriteOnlineUserId* claimed, const FerriteOnlineAudience*)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (claimed == nullptr || ticket.data == nullptr || ticket.size == 0 || ticket.size > kMaxTicketBytes * 2) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const uint64_t steam = steam_id_of(*claimed);
    if (steam == 0 || claimed->platform != platform_index_) return FERRITE_ONLINE_INVALID_ARGUMENT;
    const FerriteOnlineContext context_id = ctx->id;
    const uint32_t role = ctx->role;

    auto finish_later = [this, request, context_id](uint32_t outcome, uint32_t reason) {
        defer([this, request, context_id, outcome, reason]() {
            PayloadBuilder pb;
            const uint32_t at = pb.reserve_struct<FerriteOnlineVerifyPayload>();
            FerriteOnlineVerifyPayload payload;
            std::memset(&payload, 0, sizeof(payload));
            payload.outcome = outcome;
            payload.reject_reason = reason;
            pb.write(at, payload);
            complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
        });
        return static_cast<uint32_t>(FERRITE_ONLINE_PENDING);
    };

    if (!logged_on(*ctx)) return finish_later(FERRITE_ONLINE_UNVERIFIABLE, 0); // cannot reach Steam: unverifiable, not rejected
    auto begin = [&]() {
        return role == FERRITE_ONLINE_ROLE_CLIENT
            ? S().SteamAPI_ISteamUser_BeginAuthSession(user_if_, ticket.data, static_cast<int>(ticket.size), steam)
            : S().SteamAPI_ISteamGameServer_BeginAuthSession(server_if_, ticket.data, static_cast<int>(ticket.size), steam);
    };
    EBeginAuthSessionResult r = begin();
    if (r == k_EBeginAuthSessionResultDuplicateRequest)
    {
        // A rejoining player still has a session from before: end it and start over.
        if (role == FERRITE_ONLINE_ROLE_CLIENT) S().SteamAPI_ISteamUser_EndAuthSession(user_if_, steam);
        else S().SteamAPI_ISteamGameServer_EndAuthSession(server_if_, steam);
        r = begin();
    }
    if (r != k_EBeginAuthSessionResultOK) return finish_later(FERRITE_ONLINE_REJECTED, static_cast<uint32_t>(r));
    VerifyPending pending;
    pending.request = request;
    pending.context = context_id;
    pending.claimed = steam;
    verifies_[std::make_pair(role, steam)] = pending;
    return FERRITE_ONLINE_PENDING;
}

void SteamPlatform::auth_end_verify(FerriteOnlineContext context, const FerriteOnlineUserId* user)
{
    ContextState* ctx = context_by_id(context);
    if (ctx == nullptr || user == nullptr) return;
    const uint64_t steam = steam_id_of(*user);
    if (steam == 0) return;
    verifies_.erase(std::make_pair(ctx->role, steam));
    if (ctx->role == FERRITE_ONLINE_ROLE_CLIENT && user_if_ != nullptr) S().SteamAPI_ISteamUser_EndAuthSession(user_if_, steam);
    else if (ctx->role == FERRITE_ONLINE_ROLE_GAME_SERVER && server_if_ != nullptr) S().SteamAPI_ISteamGameServer_EndAuthSession(server_if_, steam);
}

// ---- Privileges ---------------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::priv_check(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, uint32_t privilege, uint32_t)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (privilege != FERRITE_ONLINE_PRIVILEGE_MULTIPLAYER) return FERRITE_ONLINE_NOT_SUPPORTED;
    const FerriteOnlineContext context_id = ctx->id;
    defer([this, request, context_id]() {
        ContextState* c = context_by_id(context_id);
        if (c == nullptr)
        {
            complete(request, context_id, make_result(FERRITE_ONLINE_CANCELLED, "Context destroyed."));
            return;
        }
        const bool allowed = logged_on(*c);
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_struct<FerriteOnlinePrivilegePayload>();
        FerriteOnlinePrivilegePayload payload;
        payload.allowed = allowed ? 1u : 0u;
        payload.denial = allowed ? FERRITE_ONLINE_DENIAL_NONE : FERRITE_ONLINE_DENIAL_NETWORK;
        pb.write(at, payload);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}

// ---- Moderation ---------------------------------------------------------------------------------------------------------
uint32_t SteamPlatform::mod_is_blocked(FerriteOnlineLocalUser user, const FerriteOnlineUserId* target)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr || ctx->role != FERRITE_ONLINE_ROLE_CLIENT || target == nullptr) return 0;
    const uint64_t steam = steam_id_of(*target);
    if (steam == 0) return 0;
    return relationship_blocks(S().SteamAPI_ISteamFriends_GetFriendRelationship(friends_if_, steam)) ? 1u : 0u;
}

uint32_t SteamPlatform::mod_can_communicate(FerriteOnlineRequestId request, FerriteOnlineLocalUser user, const FerriteOnlineUserId* targets, uint32_t count)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (targets == nullptr && count != 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::vector<uint32_t> results(count, static_cast<uint32_t>(FERRITE_ONLINE_COMMUNICATION_ALLOWED));
    for (uint32_t i = 0; i < count; ++i)
        if (mod_is_blocked(user, &targets[i])) results[i] = FERRITE_ONLINE_COMMUNICATION_BLOCKED;
    const FerriteOnlineContext context_id = ctx->id;
    defer([this, request, context_id, results = std::move(results)]() {
        PayloadBuilder pb;
        const uint32_t at = pb.reserve_array<uint32_t>(static_cast<uint32_t>(results.size()));
        for (uint32_t i = 0; i < results.size(); ++i) pb.write_element(at, i, results[i]);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}

uint32_t SteamPlatform::mod_query_block_list(FerriteOnlineRequestId request, FerriteOnlineLocalUser user)
{
    ContextState* ctx = context_for_user(user);
    if (ctx == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (ctx->role != FERRITE_ONLINE_ROLE_CLIENT) return FERRITE_ONLINE_NOT_SUPPORTED;
    const int flags = k_EFriendFlagBlocked | k_EFriendFlagIgnored | k_EFriendFlagIgnoredFriend;
    const int count = S().SteamAPI_ISteamFriends_GetFriendCount(friends_if_, flags);
    std::vector<uint64_t> ids;
    std::vector<std::string> names;
    for (int i = 0; i < count; ++i)
    {
        const uint64_t steam = S().SteamAPI_ISteamFriends_GetFriendByIndex(friends_if_, i, flags);
        if (steam == 0) continue;
        ids.push_back(steam);
        const char* name = S().SteamAPI_ISteamFriends_GetFriendPersonaName(friends_if_, steam);
        names.emplace_back(name != nullptr ? name : "");
    }
    const FerriteOnlineContext context_id = ctx->id;
    defer([this, request, context_id, ids = std::move(ids), names = std::move(names)]() {
        PayloadBuilder pb;
        const uint32_t head = pb.reserve_struct<FerriteOnlineUserListPayload>();
        const uint32_t n = static_cast<uint32_t>(ids.size());
        const uint32_t users_at = pb.reserve_array<FerriteOnlineUserId>(n);
        const uint32_t names_at = pb.reserve_array<FerriteOnlineSpan>(n);
        for (uint32_t i = 0; i < n; ++i)
        {
            pb.write_element(users_at, i, user_id_for(ids[i]));
            const FerriteOnlineSpan name_span = pb.add_string(names[i]); // display_names: one span per user, each to UTF-8 bytes
            pb.write_element(names_at, i, name_span);
        }
        FerriteOnlineUserListPayload payload;
        payload.users = n != 0 ? FerriteOnlineSpan{users_at, static_cast<uint32_t>(n * sizeof(FerriteOnlineUserId))} : FerriteOnlineSpan{0, 0};
        payload.display_names = n != 0 ? FerriteOnlineSpan{names_at, static_cast<uint32_t>(n * sizeof(FerriteOnlineSpan))} : FerriteOnlineSpan{0, 0};
        pb.write(head, payload);
        complete(request, context_id, make_result(FERRITE_ONLINE_OK), &pb);
    });
    return FERRITE_ONLINE_PENDING;
}
} // namespace online_steam
