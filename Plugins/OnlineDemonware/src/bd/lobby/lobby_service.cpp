// bdLobbyService. Recomp: bdLobby/bdLobby_bdLobbyService.cpp (function addresses in lobby_service.hpp).
//
// Decisions
//  * The recomp's service getters (getMatchMaking, getStats, getStorage, ...) construct their service with the task manager when connected;
//    get_service<T>() is the generic form; the two services of chunk C4 have their named getters.
//  * handlePushMessage decodes the push types whose payload classes belong to C4 (see lobby_event_handler.hpp); the others are forwarded.
//  * The lobby connection is dropped (listener detached) before the service dies, so a late callback cannot reach a destroyed service.
#include "bd/lobby/lobby_service.hpp"

#include "bd/core/bit_buffer.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "lobby service";
} // namespace

LobbyService::LobbyService()
    : m_titleID(0), m_eventHandler(nullptr), m_lobbyConnectionEstablished(false), m_encryptedConnection(false), m_errorCode(LobbyErrorCode::NoError)
{
}

LobbyService::~LobbyService() { cleanup(); }

void LobbyService::log_not_connected(const char* caller) const { BD_LOG(LogType::Warning, "warn/", kChannel, "%s: Not connected.", caller); }

void LobbyService::cleanup()
{
    // 0092b980
    m_services.clear();
    m_taskManager.reset();
    if (m_lobbyConnection)
    {
        m_lobbyConnection->clear_listener();
        m_lobbyConnection.reset();
    }
    m_lobbyConnectionEstablished = false;
}

bool LobbyService::connect(const Addr& lobby_service_addr, const AuthInfo* auth_info, uint max_send_buf_size, uint max_recv_buf_size,
    bool use_encryption)
{
    // 0092cff0
    if (auth_info == nullptr)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "No authentication info specified");
        return false;
    }
    if (m_lobbyConnection)
    {
        m_lobbyConnection->disconnect();
        cleanup();
    }
    m_encryptedConnection = use_encryption;
    m_authInfo = *auth_info;
    Reference<CommonAddr> addr = make_reference<CommonAddr>(lobby_service_addr);
    m_lobbyConnection = make_reference<LobbyConnection>(addr, max_send_buf_size, max_recv_buf_size, static_cast<LobbyConnectionListener*>(this));
    m_lobbyConnectionEstablished = false;
    return m_lobbyConnection->connect(&m_authInfo);
}

bool LobbyService::connect(const Addr& lobby_service_addr, const AuthInfo* auth_info, bool use_encryption)
{
    // 0092d6f0: the default buffer sizes are 0xffff
    return connect(lobby_service_addr, auth_info, LobbyConnection::kDefaultMaxMessageSize, LobbyConnection::kDefaultMaxMessageSize, use_encryption);
}

void LobbyService::disconnect()
{
    // 0092d1b0
    if (m_lobbyConnection) m_lobbyConnection->disconnect();
    m_titleID = 0;
    cleanup();
}

LobbyConnectionStatus LobbyService::get_status() const
{
    // 0092a9e0
    if (!m_lobbyConnection) return LobbyConnectionStatus::NotConnected;
    LobbyConnectionStatus status = m_lobbyConnection->get_status();
    if (!m_lobbyConnectionEstablished && status == LobbyConnectionStatus::Connected) status = LobbyConnectionStatus::Connecting;
    return status;
}

void LobbyService::on_connect(Reference<LobbyConnection> connection)
{
    // 0092b600
    m_lobbyConnectionEstablished = false;

    // 1. the raw hello: protocol version and the receive limit (two host order u32).
    uchar hello[8];
    const uint protocol_version = kProtocolVersion;
    const uint receive_limit = connection->get_max_recv_message_size();
    std::memcpy(hello, &protocol_version, 4);
    std::memcpy(hello + 4, &receive_limit, 4);
    connection->send_raw(hello, sizeof(hello));

    // 2. the authentication frame (unencrypted, before the session key is installed).
    const uchar message_type = 7;
    Reference<BitBuffer> frame = make_reference<BitBuffer>(&message_type, 8u, true);
    frame->set_type_check(false);
    frame->write_data_type(BitBufferDataType::Bool);
    const uchar checked = 0xff;
    frame->write_bits(&checked, 1);
    frame->set_type_check(true);
    frame->write_uint32(m_authInfo.m_titleID);
    frame->write_uint32(m_encryptedConnection ? m_authInfo.m_IVSeed : 0u);
    frame->write_bits(m_authInfo.m_data, 0x400);
    connection->send(frame->get_data(), frame->get_data_byte_size(), false);

    // 3. session key and task manager.
    connection->set_session_key(m_authInfo.m_sessionKey);
    m_taskManager = std::make_unique<RemoteTaskManager>(connection, m_encryptedConnection);
    BD_LOG(LogType::Info, "info/", kChannel, "Connected to MatchMaking Service.");
}

void LobbyService::on_connect_failed(Reference<LobbyConnection>) {}

void LobbyService::on_disconnect(Reference<LobbyConnection>)
{
    // 0092b8f0
    BD_LOG(LogType::Info, "info/", kChannel, "Disconnected from MatchMaking Service.");
}

void LobbyService::pump()
{
    // 0092d1e0
    if (!m_lobbyConnection) return;
    Reference<ByteBuffer> message;
    uchar type = 0;
    do
    {
        Reference<LobbyConnection> connection = m_lobbyConnection;
        if (!connection->get_message_to_dispatch(&type, &message)) break;
        switch (static_cast<LobbyMessageType>(type))
        {
        case LobbyMessageType::TaskReply:
            BD_LOG(LogType::Info, "info/", kChannel, "Received message of type: BD_LOBBY_SERVICE_TASK_REPLY");
            if (!m_taskManager) BD_LOG(LogType::Warning, "warn/", kChannel, "No task manager.");
            else route_task_reply(LobbyMessageType::TaskReply, message); // RECOVERY FIX (retail pump 0092d1e0 case 1): decoded by handleLSGTaskReply
            break;
        case LobbyMessageType::PushMessage:
            BD_LOG(LogType::Info, "info/", kChannel, "Received message of type: BD_LOBBY_SERVICE_PUSH_MESSAGE");
            handle_push_message(message);
            break;
        case LobbyMessageType::LsgError:
        {
            uint code = 0;
            if (message->read_uint32(&code))
            {
                m_errorCode = static_cast<LobbyErrorCode>(code);
                BD_LOG(LogType::Info, "info/", kChannel, "Received LSG error: %u", code);
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", kChannel, "Received LSG error message, but cannot read out errorCode.");
            }
            break;
        }
        case LobbyMessageType::LsgConnectionId:
        {
            ulong64 connection_id = 0;
            if (message->read_uint64(&connection_id))
            {
                if (!m_taskManager)
                {
                    BD_LOG(LogType::Warning, "warn/", kChannel, "No task manager to assign connection ID to.");
                }
                else
                {
                    BD_LOG(LogType::Info, "info/", kChannel, "Received LSG connection ID:%08x%08x", static_cast<uint>(connection_id >> 32),
                        static_cast<uint>(connection_id));
                    m_taskManager->set_connection_id(connection_id);
                    m_lobbyConnectionEstablished = true;
                }
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", kChannel, "Received LSG connection ID header, but couldn't read ID.");
            }
            break;
        }
        case LobbyMessageType::LsgTaskReply:
            BD_LOG(LogType::Info, "info/", kChannel, "Received message of type: BD_LSG_SERVICE_TASK_REPLY");
            if (!m_taskManager || !message) BD_LOG(LogType::Warning, "warn/", kChannel, "No task manager.");
            else route_task_reply(LobbyMessageType::LsgTaskReply, message); // retail case 5: handleTaskReply (raw reply kept)
            break;
        default: BD_LOG(LogType::Warning, "warn/", kChannel, "Received unknown message type: %u.", static_cast<uint>(type)); break;
        }
    } while (m_lobbyConnection);
    if (m_taskManager) m_taskManager->clean_up_async_state();
}

void LobbyService::handle_push_message(Reference<ByteBuffer> message)
{
    // 0092bd30
    uint push_type = 0;
    const bool have_type = message->read_uint32(&push_type);
    if (have_type && push_type == 0x14) // the asynchronous reply of a task
    {
        if (m_taskManager) m_taskManager->handle_async_result(message);
        return;
    }
    if (m_eventHandler == nullptr) return;
    ulong64 user_id = 0;
    switch (push_type)
    {
    case 0x13: // challenges
    {
        bool ok = have_type && message->read_uint64(&user_id);
        char sender_name[0x41] = {};
        if (ok) ok = message->read_string(sender_name, 0x40);
        Reference<AntiCheatChallenges> challenges = make_reference<AntiCheatChallenges>();
        if (ok && challenges->deserialize(message))
            m_eventHandler->on_challenges_received(user_id, challenges); // RECOVERY FIX: passed by reference, with the user id
        else
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to read challenges.");
        break;
    }
    case 0x15: // global instant message
    {
        bool ok = have_type && message->read_uint64(&user_id);
        char sender_name[0x41] = {};
        if (ok) ok = message->read_string(sender_name, 0x40);
        uchar text[0x1000] = {};
        uint text_size = sizeof(text);
        if (ok) message->read_blob(text, &text_size);
        else text_size = 0;
        m_eventHandler->on_global_instant_message(user_id, sender_name, text, text_size > sizeof(text) ? static_cast<uint>(sizeof(text)) : text_size);
        break;
    }
    case 0x1d: // multiple logon
        if (have_type) message->read_uint64(&user_id);
        m_eventHandler->on_multiple_logon(user_id);
        break;
    case 0x1e: // player banned
    {
        uint reputation = 0;
        if (have_type && message->read_uint64(&user_id)) message->read_uint32(&reputation);
        m_eventHandler->on_player_banned(user_id, reputation);
        break;
    }
    default:
        if (have_type) m_eventHandler->on_unhandled_push_message(push_type, message);
        break;
    }
}
} // namespace online_demonware::bd

namespace online_demonware::bd
{
// RECOVERY FIX (retail bdLobbyService::pump 0092d1e0, from the recomp's recovered body): message type 1 (BD_LOBBY_SERVICE_TASK_REPLY) goes to
// bdRemoteTaskManager::handleLSGTaskReply, which parses the reply into the task's registered results; type 5 (BD_LSG_SERVICE_TASK_REPLY) goes to
// handleTaskReply, which only stores the raw reply. The port had the two calls swapped, so a storage reply (type 1) completed with no rows.
void LobbyService::route_task_reply(LobbyMessageType type, Reference<ByteBuffer> message)
{
    if (!m_taskManager || !message) return;
    if (type == LobbyMessageType::TaskReply)
        m_taskManager->handle_lsg_task_reply(message);
    else if (type == LobbyMessageType::LsgTaskReply)
        m_taskManager->handle_task_reply(message);
}
} // namespace online_demonware::bd
