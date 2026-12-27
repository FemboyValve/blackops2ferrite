// DEMONWARE platform adapter, part 1 (chunk C5a): lifecycle, settings, event queue, Identity and the login state machine.
// The login state machine follows the retail client's ClientOnlineConnection (recomp Game/Client/src/PC/cl_party_pc/cl_live_base_client.cpp):
//   NOT_CONNECTED -> DNS_RESOLVING (auth host) -> GETTING_TICKET (Steam, through the engine) -> AUTHORIZING (AuthService) -> CONNECTING (lobby host,
//   LobbyService::connect) -> CONNECTED. Every remote task the adapter causes goes through the allowlist RemoteTaskDispatcher inside the bd classes.
#include "platform_internal.hpp"
#include "product_argument.hpp"

#include "bd/core/core.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/auth_service.hpp"
#include "bd/lobby/client_anticheat_report.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <cstdlib>

namespace online_demonware
{
// ---- settings reader -----------------------------------------------------------------------------------------------------------
namespace
{
size_t find_key(const std::string& json, const char* key)
{
    const std::string needle = std::string("\"") + key + "\"";
    size_t at = json.find(needle);
    while (at != std::string::npos)
    {
        size_t cursor = at + needle.size();
        while (cursor < json.size() && (json[cursor] == ' ' || json[cursor] == '\t' || json[cursor] == '\n' || json[cursor] == '\r')) ++cursor;
        if (cursor < json.size() && json[cursor] == ':') return cursor + 1;
        at = json.find(needle, at + 1);
    }
    return std::string::npos;
}
} // namespace

bool json_find_string(const std::string& json, const char* key, std::string* out)
{
    size_t cursor = find_key(json, key);
    if (cursor == std::string::npos) return false;
    while (cursor < json.size() && (json[cursor] == ' ' || json[cursor] == '\t' || json[cursor] == '\n' || json[cursor] == '\r')) ++cursor;
    if (cursor >= json.size() || json[cursor] != '"') return false;
    std::string value;
    for (++cursor; cursor < json.size() && json[cursor] != '"'; ++cursor)
    {
        if (json[cursor] == '\\' && cursor + 1 < json.size()) ++cursor;
        value.push_back(json[cursor]);
    }
    *out = value;
    return true;
}

bool json_find_int(const std::string& json, const char* key, int64_t* out)
{
    size_t cursor = find_key(json, key);
    if (cursor == std::string::npos) return false;
    while (cursor < json.size() && (json[cursor] == ' ' || json[cursor] == '\t' || json[cursor] == '\n' || json[cursor] == '\r')) ++cursor;
    char* end = nullptr;
    const long long value = std::strtoll(json.c_str() + cursor, &end, 0);
    if (end == json.c_str() + cursor) return false;
    *out = value;
    return true;
}

bool json_find_bool(const std::string& json, const char* key, bool* out)
{
    size_t cursor = find_key(json, key);
    if (cursor == std::string::npos) return false;
    while (cursor < json.size() && (json[cursor] == ' ' || json[cursor] == '\t' || json[cursor] == '\n' || json[cursor] == '\r')) ++cursor;
    if (json.compare(cursor, 4, "true") == 0 || (cursor < json.size() && json[cursor] == '1')) { *out = true; return true; }
    if (json.compare(cursor, 5, "false") == 0 || (cursor < json.size() && json[cursor] == '0')) { *out = false; return true; }
    return false;
}

// ---- event queue -----------------------------------------------------------------------------------------------------------------
void PlatformState::queue_completion(FerriteOnlineRequestId request, const FerriteOnlineResult& result, const PayloadBuilder* payload)
{
    QueuedEvent event;
    event.kind = FERRITE_ONLINE_EVENT_COMPLETED;
    event.request = request;
    event.result = result;
    if (payload != nullptr) event.payload = payload->bytes();
    events.push_back(std::move(event));
}

void PlatformState::queue_event(uint32_t kind, const PayloadBuilder* payload)
{
    QueuedEvent event;
    event.kind = kind;
    event.result = make_result(FERRITE_ONLINE_OK);
    if (payload != nullptr) event.payload = payload->bytes();
    events.push_back(std::move(event));
}

void PlatformState::flush_events()
{
    if (host == nullptr || host->post_event == nullptr)
    {
        events.clear();
        return;
    }
    while (!events.empty())
    {
        QueuedEvent event = std::move(events.front());
        events.pop_front();
        FerriteOnlineEvent abi;
        std::memset(&abi, 0, sizeof(abi));
        abi.struct_size = sizeof(abi);
        abi.kind = event.kind;
        abi.request_id = event.request;
        abi.context = context;
        abi.result = event.result;
        abi.payload_version = 1;
        abi.payload_size = static_cast<uint32_t>(event.payload.size());
        abi.payload = event.payload.empty() ? nullptr : event.payload.data();
        host->post_event(host->host, &abi);
    }
}

void PlatformState::log(uint32_t level, const std::string& text) const
{
    if (host == nullptr || host->log == nullptr) return;
    host->log(host->host, level, 0, FerriteOnlineStr{text.c_str(), static_cast<uint32_t>(text.size())});
}

void PlatformState::log_pii(uint32_t level, const std::string& text) const
{
    if (host == nullptr || host->log == nullptr) return;
    host->log(host->host, level, 1, FerriteOnlineStr{text.c_str(), static_cast<uint32_t>(text.size())});
}

// ---- join token --------------------------------------------------------------------------------------------------------------------
std::vector<uint8_t> pack_join_token(const JoinToken& token)
{
    std::vector<uint8_t> bytes(kJoinTokenSize);
    std::memcpy(bytes.data(), token.id.ab, 8);
    std::memcpy(bytes.data() + 8, token.key.ab, 16);
    std::memcpy(bytes.data() + 24, token.common_addr, bd::CommonAddr::kSerializedSize);
    return bytes;
}

std::vector<uint8_t> pack_peer_id(const JoinToken& token)
{
    std::vector<uint8_t> bytes(kPeerIdSize);
    std::memcpy(bytes.data(), token.id.ab, 8);
    std::memcpy(bytes.data() + 8, token.common_addr, bd::CommonAddr::kSerializedSize);
    return bytes;
}

bool unpack_join_token(const uint8_t* bytes, uint32_t size, JoinToken* out)
{
    if (bytes == nullptr || size != kJoinTokenSize || out == nullptr) return false;
    std::memcpy(out->id.ab, bytes, 8);
    std::memcpy(out->key.ab, bytes + 8, 16);
    std::memcpy(out->common_addr, bytes + 24, bd::CommonAddr::kSerializedSize);
    return true;
}

FerriteOnlineUserId make_peer_id(uint16_t platform, const std::vector<uint8_t>& token)
{
    FerriteOnlineUserId id;
    std::memset(&id, 0, sizeof(id));
    id.struct_size = sizeof(id);
    id.platform = platform;
    id.size = static_cast<uint16_t>(std::min<size_t>(token.size(), sizeof(id.bytes)));
    std::memcpy(id.bytes, token.data(), id.size);
    return id;
}

FerriteOnlineSessionId make_session_id(uint16_t platform, const std::vector<uint8_t>& token)
{
    FerriteOnlineSessionId id;
    std::memset(&id, 0, sizeof(id));
    id.struct_size = sizeof(id);
    id.platform = platform;
    id.size = static_cast<uint16_t>(std::min<size_t>(token.size(), sizeof(id.bytes)));
    std::memcpy(id.bytes, token.data(), id.size);
    return id;
}

namespace detail
{
namespace
{
PlatformState& st(DemonwarePlatform& p) { return p.state(); }

void log_sink(void* user, bd::LogType type, const char* line)
{
    auto* state = static_cast<PlatformState*>(user);
    if (state == nullptr || line == nullptr) return;
    uint32_t level = type == bd::LogType::Error ? FERRITE_ONLINE_LOG_ERROR : (type == bd::LogType::Warning ? FERRITE_ONLINE_LOG_WARNING : FERRITE_ONLINE_LOG_VERBOSE);
    // The NAT traversal, QoS and DTLS lines are the evidence of a failed probe or a closed association (bad_security_id, receive timeout, address unregistered ...): INFO instead of VERBOSE. A peer address never reaches a log (wire::redact_ipv4).
    if (level == FERRITE_ONLINE_LOG_VERBOSE && (std::strstr(line, "NAT") != nullptr || std::strstr(line, "QOS") != nullptr || std::strstr(line, "QoS") != nullptr ||
            std::strstr(line, "INTRO") != nullptr || std::strstr(line, "Nat trav") != nullptr || std::strstr(line, "DTLS") != nullptr || std::strstr(line, "dtls") != nullptr || std::strstr(line, "bad_security_id") != nullptr ||
            std::strstr(line, "association") != nullptr || std::strstr(line, "Closing") != nullptr || std::strstr(line, "Socket lost") != nullptr || std::strstr(line, "Address ") != nullptr))
        level = FERRITE_ONLINE_LOG_INFO;
    state->log(level, std::string("bd: ") + wire::redact_ipv4(line));
}

bd::Reference<bd::CommonAddr> local_common_addr_provider(void*) { return bd::DwNet::get_instance().get_local_common_addr(); }

std::string to_hex(const uint8_t* bytes, uint32_t size)
{
    static const char digits[] = "0123456789abcdef";
    std::string text;
    text.reserve(size * 2);
    for (uint32_t i = 0; i < size; ++i)
    {
        text.push_back(digits[bytes[i] >> 4]);
        text.push_back(digits[bytes[i] & 15]);
    }
    return text;
}

bool begin_dns(PlatformState& s, const std::string& host_name)
{
    s.dns = std::make_unique<bd::GetHostByName>();
    bd::GetHostByNameConfig config;
    config.m_timeout = 30.0f;
    return s.dns->start(host_name.c_str(), config);
}

void fail_login(PlatformState& s, uint32_t code, const char* message, int64_t platform_code = 0)
{
    s.log(FERRITE_ONLINE_LOG_WARNING, std::string("login failed: ") + message);
    if (s.login_request != 0) s.queue_completion(s.login_request, make_result(code, message, platform_code, code == FERRITE_ONLINE_NETWORK_ERROR || code == FERRITE_ONLINE_TIMEOUT));
    s.login_request = 0;
    s.ticket_request = 0;
    s.phase = LoginPhase::Idle;
    s.dns.reset();
    s.console_report.reset();
    s.console_report_attempts = 0;
    s.user_id_value = 0;
    bd::dw_destroy_lobbies(); // a failure after the lobby connected must not leave the connection up
    bd::dw_destroy_auth_service();
}

void set_phase(PlatformState& s, LoginPhase phase)
{
    s.phase = phase;
    s.phase_started_us = s.now_us;
}

void post_local_user(PlatformState& s, uint32_t kind)
{
    PayloadBuilder b;
    const uint32_t at = b.reserve_struct<FerriteOnlineLocalUserPayload>();
    FerriteOnlineLocalUserPayload payload{};
    payload.user = kLocalUserHandle;
    payload.sign_in_state = s.sign_in_state;
    b.write(at, payload);
    s.queue_event(kind, &b);
}

void complete_login(PlatformState& s)
{
    const bool was_signed_in = s.sign_in_state == FERRITE_ONLINE_SIGNED_IN;
    s.sign_in_state = FERRITE_ONLINE_SIGNED_IN;
    if (s.login_request != 0)
    {
        PayloadBuilder b;
        const uint32_t at = b.reserve_struct<FerriteOnlineLoginPayload>();
        FerriteOnlineLoginPayload payload{};
        payload.user = kLocalUserHandle;
        b.write(at, payload);
        s.queue_completion(s.login_request, make_result(FERRITE_ONLINE_OK), &b);
    }
    s.login_request = 0;
    if (!was_signed_in)
    {
        post_local_user(s, FERRITE_ONLINE_EVENT_LOCAL_USER_ADDED);
        post_local_user(s, FERRITE_ONLINE_EVENT_SIGN_IN_STATE_CHANGED);
    }
}

void advance_login(PlatformState& s)
{
    using bd::AuthService;
    using bd::LobbyService;
    switch (s.phase)
    {
    case LoginPhase::Idle: break;
    case LoginPhase::DnsAuth:
    {
        if (!s.dns) { fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "no DNS lookup"); break; }
        s.dns->pump();
        const bd::LookupStatus status = s.dns->get_status();
        if (status == bd::LookupStatus::Pending) break;
        if (status != bd::LookupStatus::Succeeded || s.dns->get_num_addresses() == 0)
        {
            fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the authentication host could not be resolved");
            break;
        }
        s.auth_addr = bd::InetAddr(s.dns->get_address_at(0).m_iaddr);
        s.dns.reset();
        bd::dw_destroy_auth_service(); // a fresh service per sign-in (the retail singleton is keyed by its first address)
        AuthService* auth = bd::dw_get_auth_service(s.auth_addr, s.settings.title_id);
        bd::uint size = 0;
        const bd::uchar* binding = auth->get_steam_request_data(s.account_name.c_str(), &size);
        if (binding == nullptr || size == 0) { fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "the authentication request data could not be built"); break; }
        // The app ticket seam (platform_internal.hpp): the identity platform's encrypted app ticket must be bound to these 88 bytes.
        s.ticket_request = s.next_internal_request++;
        const uint32_t code = request_app_ticket(s.host, s.ticket_request, s.ticket_issuer, binding, size);
        if (code != FERRITE_ONLINE_PENDING)
        {
            fail_login(s, code == FERRITE_ONLINE_OK ? FERRITE_ONLINE_PLATFORM_ERROR : code, "the application ticket request was refused");
            break;
        }
        s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: the authentication host resolved; waiting for the application ticket");
        set_phase(s, LoginPhase::WaitingTicket);
        break;
    }
    case LoginPhase::WaitingTicket:
        if (s.now_us - s.phase_started_us > 60ull * 1000000ull) fail_login(s, FERRITE_ONLINE_TIMEOUT, "the application ticket did not arrive");
        break;
    case LoginPhase::Authorizing:
    {
        AuthService* auth = bd::dw_get_auth_service(s.auth_addr, s.settings.title_id);
        if (auth->get_status() != bd::AuthStatus::Ready) break;
        const bd::LobbyErrorCode code = auth->get_error_code();
        if (code != bd::LobbyErrorCode::AuthNoError)
        {
            const AuthFailure failure = describe_auth_failure(code);
            s.log(FERRITE_ONLINE_LOG_WARNING, std::string("sign-in: the online service answered ") + bd::lobby_error_code_to_string(code));
            fail_login(s, failure.code, failure.message, static_cast<int64_t>(code));
            break;
        }
        s.user_id_value = auth->get_auth_ticket().m_userID; // the account id comes from the service, never from the caller
        if (s.user_id_value == 0) { fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "the authentication reply carries no account id"); break; }
        s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: authenticated by the online service");
        s.log_pii(FERRITE_ONLINE_LOG_INFO, "sign-in: account id " + std::to_string(s.user_id_value));
        if (!begin_dns(s, s.settings.lobby_host)) { fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the lobby host lookup could not start"); break; }
        set_phase(s, LoginPhase::DnsLobby);
        break;
    }
    case LoginPhase::DnsLobby:
    {
        if (!s.dns) { fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "no DNS lookup"); break; }
        s.dns->pump();
        const bd::LookupStatus status = s.dns->get_status();
        if (status == bd::LookupStatus::Pending) break;
        if (status != bd::LookupStatus::Succeeded || s.dns->get_num_addresses() == 0)
        {
            fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the lobby host could not be resolved");
            break;
        }
        const bd::InetAddr lobby_addr(s.dns->get_address_at(0).m_iaddr);
        s.dns.reset();
        // The network layer starts online (NAT discovery runs while the lobby connects), like dwNetStart(true) of the retail pump.
        bd::DwNet& net = bd::DwNet::get_instance();
        net.net_init();
        net.net_start(true);
        s.net_started = true;
        AuthService* auth = bd::dw_get_auth_service(s.auth_addr, s.settings.title_id);
        LobbyService* lobby = bd::dw_create_lobby(0);
        if (lobby == nullptr || !lobby->connect(bd::Addr(lobby_addr, s.settings.lobby_port), &auth->get_auth_info(), true))
        {
            fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the lobby connection could not start");
            break;
        }
        set_phase(s, LoginPhase::Connecting);
        break;
    }
    case LoginPhase::Connecting:
    {
        LobbyService* lobby = bd::dw_get_lobby(0);
        if (lobby == nullptr) { fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "the lobby service is gone"); break; }
        lobby->pump();
        const bd::LobbyConnectionStatus status = lobby->get_status();
        if (status == bd::LobbyConnectionStatus::Connected)
        {
            s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: the lobby connection is up; reporting the console details like the retail client");
            s.console_report.reset();
            s.console_report_attempts = 0;
            set_phase(s, LoginPhase::ReportingConsole);
        }
        else if (status != bd::LobbyConnectionStatus::Connecting)
            fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the lobby connection ended during sign-in", static_cast<int64_t>(lobby->get_error_code()));
        else if (s.now_us - s.phase_started_us > 60ull * 1000000ull)
            fail_login(s, FERRITE_ONLINE_TIMEOUT, "the lobby connection timed out");
        break;
    }
    case LoginPhase::ReportingConsole:
    {
        // Retail (CL_Client_AntiCheatLobbyConnected): platform 2 / build 0x1cf6f4 (MP) or 3 / 0x1d0723 (ZM), zero identifier, controller id,
        // internal address and MAC, the default PC platform id; up to four submissions, then the sign-in fails (retail: terminal disconnect).
        LobbyService* lobby = bd::dw_get_lobby(0);
        if (lobby == nullptr || lobby->get_status() != bd::LobbyConnectionStatus::Connected) { fail_login(s, FERRITE_ONLINE_NETWORK_ERROR, "the lobby connection ended before the console report"); break; }
        lobby->pump();
        if (s.console_report)
        {
            const bd::TaskStatus status = s.console_report->get_status();
            if (status == bd::TaskStatus::Pending)
            {
                if (s.now_us - s.phase_started_us > 60ull * 1000000ull) fail_login(s, FERRITE_ONLINE_TIMEOUT, "the console report timed out");
                break;
            }
            const bool done = status == bd::TaskStatus::Done;
            s.console_report.reset();
            if (done)
            {
                s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: console details reported; signed in");
                set_phase(s, LoginPhase::Connected);
                complete_login(s);
                break;
            }
        }
        if (s.console_report_attempts >= 4) { fail_login(s, FERRITE_ONLINE_ACCESS_DENIED, "the console details report failed four times"); break; }
        ++s.console_report_attempts;
        bd::AntiCheat* anti_cheat = lobby->get_anti_cheat();
        if (anti_cheat != nullptr)
        {
            bd::ConsoleDetails details;
            const bd::ConsoleDetailsDefaults defaults = bd::console_details_defaults(s.settings.zombies ? bd::GameProduct::Zombies : bd::GameProduct::Multiplayer);
            details.platform = defaults.platform;
            details.build = defaults.build;
            s.console_report = bd::client_anticheat_report_console_details(anti_cheat, details);
        }
        s.phase_started_us = s.now_us;
        break;
    }
    case LoginPhase::Connected:
    {
        LobbyService* lobby = bd::dw_get_lobby(0);
        if (lobby != nullptr) lobby->pump();
        if (lobby == nullptr || lobby->get_status() != bd::LobbyConnectionStatus::Connected)
        {
            s.phase = LoginPhase::Idle;
            s.sign_in_state = FERRITE_ONLINE_SIGNED_IN_OFFLINE;
            post_local_user(s, FERRITE_ONLINE_EVENT_SIGN_IN_STATE_CHANGED);
        }
        break;
    }
    }
}
} // namespace

// ---- lifecycle ---------------------------------------------------------------------------------------------------------------------
uint32_t core_initialize(DemonwarePlatform& p, const FerriteOnlineHostV1* host, FerriteOnlineResult* out)
{
    PlatformState& s = st(p);
    s.host = host;
    if (host != nullptr && host->intern_platform != nullptr) s.platform_index = host->intern_platform(host->host, FerriteOnlineStr{"DEMONWARE", 9});
    bd::set_log_sink(&log_sink, &s);
    // The owner of the network singleton installs the local address provider the dw glue needs (dwGetLocalCommonAddr).
    bd::dw_set_local_common_addr_provider(&local_common_addr_provider, nullptr);
    set_result(out, FERRITE_ONLINE_OK);
    return FERRITE_ONLINE_OK;
}

void core_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    connections_shutdown(p);
    sessions_shutdown(p);
    bd::dw_destroy_lobbies();
    storage_shutdown(p); // after the lobby: no task writes into a read buffer any more
    population_shutdown(p);
    presence_shutdown(p);
    bd::dw_destroy_auth_service();
    if (s.net_started)
    {
        bd::DwNet::get_instance().net_stop();
        s.net_started = false;
    }
    bd::set_log_sink(nullptr, nullptr);
    bd::dw_set_local_common_addr_provider(nullptr, nullptr);
    s.events.clear();
    s.host = nullptr;
}

uint32_t core_create_context(DemonwarePlatform& p, uint32_t role, FerriteOnlineStr settings_json, FerriteOnlineContext* out, FerriteOnlineResult* r)
{
    PlatformState& s = st(p);
    if (out != nullptr) *out = 0;
    if (role != FERRITE_ONLINE_ROLE_CLIENT)
    {
        set_result(r, FERRITE_ONLINE_NOT_SUPPORTED, "DEMONWARE supports the client role only (join first, no hosting)");
        return FERRITE_ONLINE_NOT_SUPPORTED;
    }
    if (s.context != 0)
    {
        set_result(r, FERRITE_ONLINE_ALREADY_EXISTS, "the DEMONWARE client context exists");
        return FERRITE_ONLINE_ALREADY_EXISTS;
    }
    s.settings_json = to_string(settings_json);
    Settings settings;
    int64_t number = 0;
    std::string text;
    if (json_find_int(s.settings_json, "TitleId", &number) && number > 0) settings.title_id = static_cast<uint32_t>(number);
    if (json_find_string(s.settings_json, "AuthHost", &text) && !text.empty()) settings.auth_host = text;
    if (json_find_string(s.settings_json, "LobbyHost", &text) && !text.empty()) settings.lobby_host = text;
    if (json_find_int(s.settings_json, "LobbyPort", &number) && number > 0 && number < 65536) settings.lobby_port = static_cast<uint16_t>(number);
    if (json_find_string(s.settings_json, "GameInstallPath", &text)) settings.game_install_path = text;
    // The product follows the engine's launch argument (--product=..., the same one OnlineSteam uses to pick the Steam app id); the "Product" setting is the fallback.
    {
        std::string setting_product;
        std::string argument_name;
        json_find_string(s.settings_json, "Product", &setting_product);
        json_find_string(s.settings_json, "ProductArgument", &argument_name);
        const ProductChoice choice = choose_product(process_arguments(), argument_name, setting_product);
        settings.zombies = choice.zombies;
        s.log(choice.recognised ? FERRITE_ONLINE_LOG_INFO : FERRITE_ONLINE_LOG_WARNING,
            std::string("product '") + choice.name + (choice.from_argument ? "' (launch argument)" : "' (setting / default)") + (choice.recognised ? "" : ": not a known product, multiplayer rules apply"));
    }
    if (json_find_int(s.settings_json, "SearchTimeoutMs", &number) && number > 0) settings.search_timeout_ms = static_cast<uint32_t>(number);
    if (json_find_int(s.settings_json, "QosTimeoutMs", &number) && number > 0) settings.probe_timeout_ms = static_cast<uint32_t>(number);
    bool flag = true;
    if (json_find_bool(s.settings_json, "DryRun", &flag)) settings.dry_run = flag;
    flag = false;
    if (json_find_bool(s.settings_json, "DryRunAllowSearch", &flag)) settings.dry_run_allow_search = flag;
    flag = false;
    if (json_find_bool(s.settings_json, "ProbeAfterAssociation", &flag)) settings.probe_after_association = flag;
    if (json_find_int(s.settings_json, "StorageMaxFileBytes", &number) && number > 0)
        settings.storage_max_file_bytes = static_cast<uint32_t>(std::min<int64_t>(number, FERRITE_ONLINE_MAX_STORAGE_FILE_BYTES));
    if (json_find_int(s.settings_json, "StorageTimeoutMs", &number) && number > 0) settings.storage_timeout_ms = static_cast<uint32_t>(number);
    if (json_find_bool(s.settings_json, "RequireInstalledGame", &flag)) settings.require_installed_game = flag;
    if (settings.require_installed_game)
    {
        bd::ExeKeys keys;
        bd::uint magic = 0;
        std::string why;
        if (!keys.load(settings.game_install_path, settings.zombies ? bd::GameProduct::Zombies : bd::GameProduct::Multiplayer, &why) ||
            !keys.get_uint32(bd::KeyId::MagicNumber, &magic, &why))
        {
            const std::string message = "the installed game executable does not validate: " + why;
            set_result(r, FERRITE_ONLINE_ACCESS_DENIED, message.c_str());
            return FERRITE_ONLINE_ACCESS_DENIED;
        }
    }
    s.settings = settings;
    // Keys are read from the installed executable at run time (exe_keys); only the location is configured here.
    bd::AuthUtility::set_key_source(settings.game_install_path, settings.zombies ? bd::GameProduct::Zombies : bd::GameProduct::Multiplayer);
    s.context = 1;
    if (out != nullptr) *out = s.context;
    set_result(r, FERRITE_ONLINE_OK);
    return FERRITE_ONLINE_OK;
}

void core_destroy_context(DemonwarePlatform& p, FerriteOnlineContext context)
{
    PlatformState& s = st(p);
    if (context != s.context) return;
    connections_shutdown(p);
    sessions_shutdown(p);
    bd::dw_destroy_lobbies();
    storage_shutdown(p); // after the lobby: no task writes into a read buffer any more
    population_shutdown(p);
    presence_shutdown(p);
    bd::dw_destroy_auth_service();
    s.dns.reset();
    s.phase = LoginPhase::Idle;
    s.sign_in_state = FERRITE_ONLINE_SIGNED_OUT;
    s.login_request = 0;
    s.ticket_request = 0;
    s.console_report.reset();
    s.user_id_value = 0;
    if (s.net_started)
    {
        bd::DwNet::get_instance().net_stop();
        s.net_started = false;
    }
    s.context = 0;
}

void core_pump(DemonwarePlatform& p, uint64_t now_us)
{
    PlatformState& s = st(p);
    s.now_us = now_us;
    if (s.net_started) bd::DwNet::get_instance().net_pump();
    advance_login(s);
    sessions_pump(p);
    connections_pump(p);
    storage_pump(p);
    population_pump(p);
    presence_pump(p);
    s.flush_events();
}

void core_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    if (request == s.login_request && request != 0)
    {
        // The engine already completed the request; stop the sign-in.
        s.login_request = 0;
        s.ticket_request = 0;
        s.dns.reset();
        bd::dw_destroy_auth_service();
        s.phase = LoginPhase::Idle;
        return;
    }
    sessions_cancel(p, request);
    connections_cancel(p, request);
    storage_cancel(p, request);
    population_cancel(p, request);
    presence_cancel(p, request);
}

uint32_t core_has_capability(DemonwarePlatform&, FerriteOnlineContext, uint32_t capability)
{
    switch (capability)
    {
    case FERRITE_ONLINE_CAP_SESSIONS:
    case FERRITE_ONLINE_CAP_SESSION_SEARCH:
    case FERRITE_ONLINE_CAP_CONNECTIONS:
    case FERRITE_ONLINE_CAP_STORAGE_TITLE_FILES:
    case FERRITE_ONLINE_CAP_STORAGE_USER_FILES:
    case FERRITE_ONLINE_CAP_POPULATION_COUNTS:
    case FERRITE_ONLINE_CAP_PRESENCE_CONTEXT:
    case FERRITE_ONLINE_CAP_LOGIN: return 1;
    default: return 0;
    }
}

uint32_t core_get_limits(DemonwarePlatform&, FerriteOnlineContext, FerriteOnlineLimits* out)
{
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->max_attribute_key_bytes = 64;
    out->max_attribute_value_bytes = 256;
    out->max_session_attributes = 32;
    out->max_member_attributes = 0;
    out->max_session_members = 18;
    out->max_search_results = bd::MatchMaking::kMaxSessionResults;
    out->max_ticket_bytes = 1024;
    // dwSendTo takes at most 0x4ee bytes of the framed packet (Sys_SendPacket adds serverID + netsrc nibbles + checksum, wire::kFrameOverhead = 5): the payload
    // the game hands over is 1257 bytes at most (retail: a netchan fragment is 1232 + header).
    out->max_datagram_payload_bytes = bd::kDwMaxSendPayload - wire::kFrameOverhead;
    out->max_reliable_message_bytes = 0;                      // no reliable lane over dwNet
    out->max_lanes = 1;
    out->max_storage_file_bytes = FERRITE_ONLINE_MAX_STORAGE_FILE_BYTES;
    return FERRITE_ONLINE_OK;
}

void core_on_host_completion(DemonwarePlatform& p, FerriteOnlineRequestId request, const FerriteOnlineResult* result, const uint8_t* payload, uint32_t size)
{
    PlatformState& s = st(p);
    if (request == 0 || request != s.ticket_request || s.phase != LoginPhase::WaitingTicket) return;
    s.ticket_request = 0;
    if (result == nullptr || result->code != FERRITE_ONLINE_OK)
    {
        fail_login(s, result != nullptr && result->code != FERRITE_ONLINE_OK ? result->code : FERRITE_ONLINE_PLATFORM_ERROR, "the application ticket request failed",
            result != nullptr ? result->platform_code : 0);
        return;
    }
    const uint8_t* ticket_bytes = nullptr;
    uint32_t ticket_size = 0;
    if (!read_ticket_payload(payload, size, &ticket_bytes, &ticket_size))
    {
        fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "the application ticket payload is malformed or empty");
        return;
    }
    bd::AuthService* auth = bd::dw_get_auth_service(s.auth_addr, s.settings.title_id);
    // 0x11: the title service id the retail client passes (cl_live_base_client.cpp, WIN_STATUS_GOT_TICKET).
    if (!auth->authorize_steam(ticket_bytes, ticket_size, kAuthTitleServiceId))
    {
        fail_login(s, FERRITE_ONLINE_PLATFORM_ERROR, "the authentication request could not be built (is BD_MAGIC_NUMBER resolved?)");
        return;
    }
    s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: application ticket received; authenticating");
    set_phase(s, LoginPhase::Authorizing);
}

// ---- identity -----------------------------------------------------------------------------------------------------------------------
uint32_t identity_enumerate_local_users(DemonwarePlatform& p, FerriteOnlineContext, FerriteOnlineLocalUser* out, uint32_t capacity)
{
    if (st(p).sign_in_state == FERRITE_ONLINE_SIGNED_OUT) return 0;
    if (out != nullptr && capacity > 0) out[0] = kLocalUserHandle;
    return 1;
}

FerriteOnlineLocalUser identity_primary_local_user(DemonwarePlatform& p, FerriteOnlineContext)
{
    return st(p).sign_in_state == FERRITE_ONLINE_SIGNED_OUT ? 0 : kLocalUserHandle;
}

uint32_t identity_sign_in_state(DemonwarePlatform& p, FerriteOnlineLocalUser user) { return user == kLocalUserHandle ? st(p).sign_in_state : FERRITE_ONLINE_SIGNED_OUT; }

uint32_t identity_user_id(DemonwarePlatform& p, FerriteOnlineLocalUser user, FerriteOnlineUserId* out)
{
    PlatformState& s = st(p);
    if (out == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (user != kLocalUserHandle || s.sign_in_state == FERRITE_ONLINE_SIGNED_OUT) return FERRITE_ONLINE_NOT_FOUND;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->platform = s.platform_index;
    out->size = 8; // the account id, 8 bytes little endian
    for (int i = 0; i < 8; ++i) out->bytes[i] = static_cast<uint8_t>((s.user_id_value >> (8 * i)) & 0xffu);
    return FERRITE_ONLINE_OK;
}

uint32_t identity_display_name(DemonwarePlatform& p, FerriteOnlineLocalUser user, uint32_t* out_kind, char* buffer, uint32_t capacity, uint32_t* needed)
{
    if (user != kLocalUserHandle) return FERRITE_ONLINE_NOT_FOUND;
    if (out_kind != nullptr) *out_kind = FERRITE_ONLINE_DISPLAY_NAME_PLATFORM;
    if (st(p).account_name.empty()) return FERRITE_ONLINE_NOT_FOUND;
    return write_text(st(p).account_name, buffer, capacity, needed);
}

uint32_t identity_display_name_for(DemonwarePlatform& p, const FerriteOnlineUserId* target, char* buffer, uint32_t capacity, uint32_t* needed)
{
    PlatformState& s = st(p);
    if (target == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (target->platform == s.platform_index && target->size == 8)
    {
        uint64_t value = 0;
        for (int i = 0; i < 8; ++i) value |= static_cast<uint64_t>(target->bytes[i]) << (8 * i);
        if (value == s.user_id_value && value != 0 && !s.account_name.empty()) return write_text(s.account_name, buffer, capacity, needed);
    }
    return FERRITE_ONLINE_NOT_FOUND; // other players' names are not part of the join path (never invented)
}

uint32_t identity_user_id_to_text(DemonwarePlatform&, const FerriteOnlineUserId* id, char* buffer, uint32_t capacity, uint32_t* needed)
{
    if (id == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::string text;
    if (id->size == 8)
    {
        uint64_t value = 0;
        for (int i = 0; i < 8; ++i) value |= static_cast<uint64_t>(id->bytes[i]) << (8 * i);
        text = std::to_string(value);
    }
    else
        text = to_hex(id->bytes, id->size);
    return write_text(text, buffer, capacity, needed);
}

uint32_t identity_user_id_from_text(DemonwarePlatform& p, FerriteOnlineStr text, FerriteOnlineUserId* out)
{
    PlatformState& s = st(p);
    const std::string value = to_string(text);
    if (out == nullptr || value.empty() || value.size() > 20) return FERRITE_ONLINE_INVALID_ARGUMENT;
    char* end = nullptr;
    const unsigned long long number = std::strtoull(value.c_str(), &end, 10);
    if (end == nullptr || *end != '\0') return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->platform = s.platform_index;
    out->size = 8;
    for (int i = 0; i < 8; ++i) out->bytes[i] = static_cast<uint8_t>((number >> (8 * i)) & 0xffu);
    return FERRITE_ONLINE_OK;
}

uint32_t identity_login(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user,
    const FerriteOnlineCredentials* credentials)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (user != 0 && user != kLocalUserHandle) return FERRITE_ONLINE_NOT_FOUND;
    // Only the routed EXTERNAL_PLATFORM_TICKET sign-in exists (the engine signs the person in here after the identity platform did). The account id
    // is taken from the service's reply, the account name from the credentials; both fail closed.
    const LoginPlan plan = plan_login(credentials);
    if (plan.code != FERRITE_ONLINE_OK)
    {
        s.log(FERRITE_ONLINE_LOG_WARNING, std::string("login refused: ") + plan.message);
        return plan.code;
    }
    if (s.sign_in_state == FERRITE_ONLINE_SIGNED_IN && s.phase == LoginPhase::Connected)
    {
        s.login_request = request;
        complete_login(s);
        return FERRITE_ONLINE_PENDING;
    }
    if (s.phase != LoginPhase::Idle) return FERRITE_ONLINE_BUSY;
    s.account_name = plan.display_name;
    s.ticket_issuer = plan.issuer;
    s.user_id_value = 0;
    s.log(FERRITE_ONLINE_LOG_INFO, "sign-in: started (issuer " + plan.issuer + (s.settings.dry_run ? ", dry run" : "") + ")");
    if (!begin_dns(s, s.settings.auth_host)) return FERRITE_ONLINE_NETWORK_ERROR;
    s.login_request = request;
    set_phase(s, LoginPhase::DnsAuth);
    return FERRITE_ONLINE_PENDING;
}

uint32_t identity_logout(DemonwarePlatform& p, FerriteOnlineRequestId, FerriteOnlineLocalUser user)
{
    PlatformState& s = st(p);
    if (user != kLocalUserHandle) return FERRITE_ONLINE_NOT_FOUND;
    connections_shutdown(p);
    sessions_shutdown(p);
    bd::dw_destroy_lobbies();
    storage_shutdown(p); // after the lobby: no task writes into a read buffer any more
    population_shutdown(p);
    presence_shutdown(p);
    bd::dw_destroy_auth_service();
    s.dns.reset();
    s.phase = LoginPhase::Idle;
    s.login_request = 0;
    s.console_report.reset();
    s.user_id_value = 0;
    s.account_name.clear();
    s.sign_in_state = FERRITE_ONLINE_SIGNED_OUT;
    post_local_user(s, FERRITE_ONLINE_EVENT_SIGN_IN_STATE_CHANGED);
    post_local_user(s, FERRITE_ONLINE_EVENT_LOCAL_USER_REMOVED);
    return FERRITE_ONLINE_OK;
}
} // namespace detail
} // namespace online_demonware
