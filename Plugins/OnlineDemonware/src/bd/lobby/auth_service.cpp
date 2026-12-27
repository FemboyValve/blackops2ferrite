// bdAuthService. Recomp: bdLobby/bdLobby_bdAuthService.cpp (function addresses in auth_service.hpp).
//
// Dispatcher: the exchange starts only through remote_task_dispatcher().submit(kAuthService, 1, ...) (RemoteTaskDispatcher, rules_lobby_core.inc).
#include "bd/lobby/auth_service.hpp"

#include "bd/lobby/remote_task_manager.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "auth service";
constexpr uint16_t kAuthTaskStart = 1; // (kAuthService, 1) in rules_lobby_core.inc
} // namespace

AuthService::AuthService(uint title_id, const Addr& auth_service_addr)
    : m_titleID(title_id), m_status(AuthStatus::Ready), m_steamCookieKey{}, m_errorCode(LobbyErrorCode::NoError), m_sendBufSize(0), m_recvBufSize(0)
{
    m_authServiceAddr = make_reference<CommonAddr>(auth_service_addr); // 00934770
}

AuthService::~AuthService()
{
    if (m_connection)
    {
        m_connection->clear_listener();
        m_connection->close();
    }
    std::memset(m_steamCookieKey, 0, sizeof(m_steamCookieKey));
    std::memset(&m_authInfo, 0, sizeof(m_authInfo)); // non-retail: the session key does not outlive the service in freed memory
}

bool AuthService::begin_connection()
{
    // 00934530 (the body of startTask after the dispatcher check): a fresh lobby connection to the auth service, connected unencrypted.
    Reference<LobbyConnection> connection = m_sendBufSize == 0
        ? make_reference<LobbyConnection>(m_authServiceAddr, static_cast<LobbyConnectionListener*>(this))
        : make_reference<LobbyConnection>(m_authServiceAddr, m_sendBufSize, m_recvBufSize, static_cast<LobbyConnectionListener*>(this));
    m_connection = connection;
    m_status = AuthStatus::Connecting; // connect() can invoke the listener immediately, including a failed send
    const bool ok = connection && connection->connect(&m_authInfo);
    if (!ok)
    {
        m_errorCode = LobbyErrorCode::StartTaskFailed;
        m_status = AuthStatus::Ready;
        return false;
    }
    return true;
}

void AuthService::start_exchange()
{
    const int32_t submitted = remote_task_dispatcher().submit(kAuthService, kAuthTaskStart, "bdAuthService::startTask",
        [this]() -> int32_t { return begin_connection() ? 0 : -2; });
    if (submitted == kSubmitRefused)
    {
        m_errorCode = LobbyErrorCode::StartTaskFailed;
        m_status = AuthStatus::Ready;
    }
}

void AuthService::on_connect(Reference<LobbyConnection> connection)
{
    // 00934150
    if (!connection)
    {
        if (!m_request)
        {
            m_errorCode = LobbyErrorCode::StartTaskFailed;
            BD_LOG(LogType::Warning, "warn/", kChannel, "Received onConnect callback for NULL connection");
        }
        else
        {
            m_errorCode = LobbyErrorCode::ConnectionReset;
            BD_LOG(LogType::Warning, "warn/", kChannel, "Received onConnect callback for NULL connection");
        }
        m_status = AuthStatus::Ready;
        return;
    }
    if (!m_request)
    {
        m_errorCode = LobbyErrorCode::StartTaskFailed;
        m_status = AuthStatus::Ready;
        BD_LOG(LogType::Warning, "warn/", kChannel, "Received onConnect callback for NULL connection");
        return;
    }
    const uint zero = 0;
    connection->send_raw(&zero, 4); // the 4 zero bytes the auth protocol starts with
    if (connection->get_status() == LobbyConnectionStatus::Connected &&
        connection->send(m_request->get_data(), m_request->get_data_byte_size(), false) &&
        connection->get_status() == LobbyConnectionStatus::Connected)
    {
        m_status = AuthStatus::PendingReply;
    }
    else
    {
        m_errorCode = LobbyErrorCode::ConnectionReset;
        m_status = AuthStatus::Ready;
    }
}

void AuthService::on_connect_failed(Reference<LobbyConnection>)
{
    // 00934250
    if (m_status == AuthStatus::Connecting)
    {
        m_status = AuthStatus::Ready;
        m_errorCode = LobbyErrorCode::ConnectionReset;
        BD_LOG(LogType::Info, "info/", kChannel, "Received onConnectFailed callback for connection");
    }
    else
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Unexpected value for m_status : %u ", static_cast<uint>(m_status));
    }
}

void AuthService::on_disconnect(Reference<LobbyConnection>)
{
    // 00934330
    if (m_status != AuthStatus::Ready)
    {
        m_status = AuthStatus::Ready;
        m_errorCode = LobbyErrorCode::ConnectionReset;
        BD_LOG(LogType::Info, "info/", kChannel, "Received onDisconnect callback  for connection");
    }
}

AuthStatus AuthService::get_status()
{
    // 00935620
    if (m_connection)
    {
        uchar type = 0;
        Reference<BitBuffer> reply;
        // The connection pump can call back into this object (on_disconnect): keep the connection alive meanwhile.
        Reference<LobbyConnection> connection = m_connection;
        if (connection->get_message_to_dispatch(&type, &reply))
        {
            m_errorCode = handle_reply(type, reply);
            m_status = AuthStatus::Ready;
            connection->close();
            m_connection.reset();
        }
    }
    return m_status;
}

LobbyErrorCode AuthService::handle_reply(uchar reply_type, Reference<BitBuffer> reply)
{
    // 00934b50: the reply starts with the typed u32 error code; 700 (BD_AUTH_NO_ERROR) means the body follows.
    uint code = 0;
    if (!reply || !reply->read_uint32(&code))
    {
        // Deviation: retail logged and returned BD_NO_ERROR (0) here, which made an unreadable reply look like a success.
        BD_LOG(LogType::Error, "err/", kChannel, "Could not read error code from authentication server response.");
        return LobbyErrorCode::AuthUnknownError;
    }
    if (code != static_cast<uint>(LobbyErrorCode::AuthNoError))
    {
        BD_LOG(LogType::Info, "info/", kChannel, "Task returned with error code %u\n", code);
        return static_cast<LobbyErrorCode>(code);
    }
    switch (reply_type)
    {
    case kAuthSteamReplyType:
        if (!handle_steam_reply(reply)) return LobbyErrorCode::AuthUnknownError;
        break;
    default:
        // The legacy reply types are not ported (see auth_service.hpp). Retail logged this and still returned the server's 700.
        BD_LOG(LogType::Error, "err/", kChannel, "Failed to handle reply from Auth Server (reply type %u is not supported)",
            static_cast<uint>(reply_type));
        return LobbyErrorCode::AuthUnknownError;
    }
    BD_LOG(LogType::Info, "info/", kChannel, "Task completed successfully\n");
    return static_cast<LobbyErrorCode>(code);
}
} // namespace online_demonware::bd
