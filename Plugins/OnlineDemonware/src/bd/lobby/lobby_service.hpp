// bdLobbyService (chunk C4; recomp bdLobby/bdLobby_bdLobbyService.cpp: 0092b4b0 ctor, 0092d640 dtor, 0092b980 cleanup, 0092cff0 / 0092d6f0 connect,
// 0092d1b0 disconnect, 0092b290 getAntiCheat, 0092d570 getTitleUtilities, 0092bd30 handlePushMessage, 0092b600 onConnect, 0092b8f0 onDisconnect,
// 0092d1e0 pump, 0092a930 registerEventHandler, 0092a9e0 getStatus; the other get* accessors are in the service chunks).
//
// The lobby service session: owns the lobby connection and the remote task manager and hands out the service objects (anti cheat, title
// utilities here; matchmaking, stats, storage ... of chunk C5 through get_service<T>()).
//
// Handshake sent by on_connect() (kept):
//   1. raw: u32 protocol version 0xc8 (200), u32 receive limit of the connection;
//   2. framed, UNENCRYPTED: bit buffer { byte 0x07, type-check bit, untyped bool 1, typed u32 title id, typed u32 IV seed (0 unless encrypted),
//      128 bytes (0x400 bits) of the service ticket AuthInfo::m_data };
//   3. the connection's 3DES session key is installed (AuthInfo::m_sessionKey), a RemoteTaskManager is created.
//   The server answers with message type 4 (LSG connection id), after which get_status() reports Connected.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/lobby/anti_cheat.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_connection_listener.hpp"
#include "bd/lobby/lobby_event_handler.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/title_utilities.hpp"

#include <memory>
#include <vector>

namespace online_demonware::bd
{
class LobbyService : public LobbyConnectionListener
{
public:
    static constexpr uint kProtocolVersion = 0xc8;

    LobbyService();
    ~LobbyService() override;
    LobbyService(const LobbyService&) = delete;
    LobbyService& operator=(const LobbyService&) = delete;

    // Connects to the lobby (the auth reply's AuthInfo is copied). False without auth info or when the connect fails right away.
    bool connect(const Addr& lobby_service_addr, const AuthInfo* auth_info, uint max_send_buf_size, uint max_recv_buf_size, bool use_encryption);
    bool connect(const Addr& lobby_service_addr, const AuthInfo* auth_info, bool use_encryption);
    void disconnect();
    // Pumps the connection and dispatches every received message.
    void pump();
    // NotConnected without a connection; Connecting until the LSG connection id arrived; else the connection's status.
    LobbyConnectionStatus get_status() const;

    void register_event_handler(LobbyEventHandler* event_handler) { m_eventHandler = event_handler; }
    RemoteTaskManager* get_task_manager() const { return m_taskManager.get(); }
    AuthInfo& get_auth_info() { return m_authInfo; }
    uint get_title_id() const { return m_titleID; }
    LobbyErrorCode get_error_code() const { return m_errorCode; }
    bool is_lobby_connection_established() const { return m_lobbyConnectionEstablished; }
    const Reference<LobbyConnection>& get_lobby_connection() const { return m_lobbyConnection; }

    // Service accessors: null (with a "Not connected." warning) unless get_status() == Connected.
    AntiCheat* get_anti_cheat() { return get_service<AntiCheat>("bdLobbyService::getAntiCheat"); }
    TitleUtilities* get_title_utilities() { return get_service<TitleUtilities>("bdLobbyService::getTitleUtilities"); }

    // Generic lazily created service object T(RemoteTaskManager*) (the C5 chunks use this for MatchMaking, Stats, Storage, ...). One instance per type.
    template <class T>
    T* get_service(const char* caller = "bdLobbyService::getService")
    {
        if (get_status() != LobbyConnectionStatus::Connected)
        {
            log_not_connected(caller);
            return nullptr;
        }
        const void* key = service_key<T>();
        for (ServiceEntry& entry : m_services)
            if (entry.key == key) return static_cast<T*>(entry.object.get());
        std::shared_ptr<void> object(new T(m_taskManager.get()), [](void* p) { delete static_cast<T*>(p); });
        m_services.push_back(ServiceEntry{key, object});
        return static_cast<T*>(object.get());
    }

    // LobbyConnectionListener
    void on_connect(Reference<LobbyConnection> connection) override;
    void on_connect_failed(Reference<LobbyConnection> connection) override;
    void on_disconnect(Reference<LobbyConnection> connection) override;

    // Test seam: installs a task manager over `connection` without connecting.
    void attach_task_manager_for_tests(const Reference<LobbyConnection>& connection) { m_taskManager = std::make_unique<RemoteTaskManager>(connection, false); }

    // Routes a task reply message type (1: decoded, 5: raw) to the task manager; the pump uses it (public for tests).
    void route_task_reply(LobbyMessageType type, Reference<ByteBuffer> message);

    // Decodes one push message (public for tests).
    void handle_push_message(Reference<ByteBuffer> message);

private:
    struct ServiceEntry
    {
        const void* key;
        std::shared_ptr<void> object;
    };
    template <class T>
    static const void* service_key()
    {
        static const char marker = 0; // address identifies the type without RTTI
        return &marker;
    }
    void cleanup();
    void log_not_connected(const char* caller) const;

    std::unique_ptr<RemoteTaskManager> m_taskManager;
    std::vector<ServiceEntry> m_services;
    uint m_titleID;
    LobbyEventHandler* m_eventHandler;
    Reference<LobbyConnection> m_lobbyConnection;
    bool m_lobbyConnectionEstablished;
    AuthInfo m_authInfo;
    bool m_encryptedConnection;
    LobbyErrorCode m_errorCode;
};
} // namespace online_demonware::bd
