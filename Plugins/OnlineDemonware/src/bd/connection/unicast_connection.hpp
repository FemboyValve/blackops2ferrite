// bdUnicastConnection (chunk C2, recomp bdConnection_bdUnicastConnection.cpp: 009c9210 ctor, 009c8fd0 dtor, 009c8c50 callListenersConnect,
// 009c8cc0 callListenersDisconnect, 009c8d00 callListenersReconnect, 009c8dc0 close, 009ca0a0 connect, 009c8210 disconnect, 009ca100 getDataToSend,
// 009c8670 getMessageToDispatch, 009c8250 getStatus, 009c8e00 handleCookieAck, 009caa20 handleCookieEcho, 009c8880 handleData, 009cad80 handleHeartbeat,
// 009c82d0 handleHeartbeatAck, 009ca6f0 handleInit, 009ca880 handleInitAck, 009c89c0 handleSAck, 009cadc0 handleShutdown, 009caec0 handleShutdownAck,
// 009c82e0 handleShutdownComplete, 009caf60 receive, 009c90c0 reset, 009c83c0 send, 009c99f0 sendCookieAck, 009c9790 sendCookieEcho,
// 009c9b40 sendHeartbeatAck, 009c9330 sendInit, 009c94d0 sendInitAck, 009c9c90 sendShutdown, 009c9e00 sendShutdownAck, 009c9f70 sendShutdownComplete,
// 009c8370 windowsEmpty; list/queue instances 009c8ec0 clear, 009c8f20 insertAfter, 009c8d40 removeAt, 009c8fc0 ~bdQueue).
//
// The reliable/unreliable unicast connection of one peer: the SCTP-like 4 way handshake (INIT, INIT_ACK(cookie), COOKIE_ECHO, COOKIE_ACK), the
// data transfer through the reliable (selective ack) and unreliable windows, heartbeats and the SHUTDOWN / SHUTDOWN_ACK / SHUTDOWN_COMPLETE close.
// Tags: every packet carries the receiver's tag (its local tag) as the verification tag; INIT packets carry tag 0 on the first send.
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/connection/connection.hpp"
#include "bd/connection/connection_statistics.hpp"
#include "bd/connection/init_ack_chunk.hpp"
#include "bd/connection/reliable_receive_window.hpp"
#include "bd/connection/reliable_send_window.hpp"
#include "bd/connection/unreliable_receive_window.hpp"
#include "bd/connection/unreliable_send_window.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/stopwatch.hpp"

#include <memory>

namespace online_demonware::bd
{
class AddressMap; // C3a (src/bd/socket/address_map.hpp)

// bdUnicastConnectionStatus
enum class UnicastConnectionStatus : int
{
    Closed = 0,
    CookieWait = 1,
    CookieEchoed = 2,
    Established = 3,
    ShutdownPending = 4,
    ShutdownSent = 5,
    ShutdownReceived = 6,
    ShutdownAckSent = 7,
};

class UnicastConnection : public Connection
{
public:
    static constexpr uint kMaxPacketSize = 0x508;  // 1288: the datagram buffer of the connection store
    static constexpr uint kMaxMessageSize = 0x4dd; // BD_MAX_MESSAGE_SIZE
    static constexpr int kWindowCredit = 15000;
    static constexpr uint kUdpOverhead = 0x1c;     // bytes added to the statistics per datagram (IP + UDP header)

    // bdUnicastConnection::bdControlChunkStore
    struct ControlChunkStore
    {
        Reference<Chunk> m_chunk;
        bool m_lone = false; // true: the chunk is sent alone in its own packet (INIT_ACK)
    };

    explicit UnicastConnection(AddressMap* addr_map);
    ~UnicastConnection() override;

    bool receive(const uchar* buffer, uint size) override;
    bool send(const Reference<Message>& message, bool reliable) override;
    bool get_message_to_dispatch(Reference<Message>* message) override;
    ConnectionStatus get_status() const override;
    bool connect() override;
    void disconnect() override;
    void close() override;
    uint get_data_to_send(uchar* buffer, uint size) override;

    // Back to the CLOSED state with fresh windows and a new random local tag.
    void reset();

    UnicastConnectionStatus get_state() const { return m_state; }
    uint get_local_tag() const { return m_localTag; }
    uint get_peer_tag() const { return m_peerTag; }
    float get_smoothed_rtt() const { return m_smoothedRTT; }
    const ConnectionStatistics& get_statistics() const { return m_stats; }

private:
    void call_listeners_connect(bool success);
    void call_listeners_disconnect();
    void call_listeners_reconnect();

    bool handle_cookie_ack(const Reference<Chunk>& chunk, uint vtag);
    bool handle_cookie_echo(const Reference<Chunk>& chunk, uint vtag);
    bool handle_data(const Reference<Chunk>& chunk);
    bool handle_heartbeat(const Reference<Chunk>& chunk);
    bool handle_heartbeat_ack(const Reference<Chunk>& chunk);
    bool handle_init(const Reference<Chunk>& chunk);
    bool handle_init_ack(const Reference<Chunk>& chunk, uint vtag);
    bool handle_s_ack(const Reference<Chunk>& chunk);
    bool handle_shutdown(const Reference<Chunk>& chunk);
    bool handle_shutdown_ack(const Reference<Chunk>& chunk);
    bool handle_shutdown_complete(const Reference<Chunk>& chunk);

    bool send_cookie_ack();
    bool send_cookie_echo(const Reference<InitAckChunk>& chunk);
    bool send_heartbeat_ack(const Reference<Chunk>& chunk);
    bool send_init();
    bool send_init_ack(const Reference<Chunk>& chunk);
    bool send_shutdown();
    bool send_shutdown_ack();
    bool send_shutdown_complete();
    bool windows_empty() const;
    void enqueue_control_chunk(const Reference<Chunk>& chunk, bool lone);

    ConnectionStatistics m_stats;
    std::unique_ptr<ReliableSendWindow> m_reliableSendWindow;
    std::unique_ptr<ReliableReceiveWindow> m_reliableRecvWindow;
    UnreliableSendWindow m_unreliableSendWindow;
    UnreliableReceiveWindow m_unreliableReceiveWindow;
    Queue<ControlChunkStore> m_outQueue;
    Stopwatch m_sendTimer;
    Stopwatch m_receiveTimer;
    UnicastConnectionStatus m_state;
    uint m_localTag;
    uint m_peerTag;
    Stopwatch m_initTimer;
    uchar m_initResends;
    Stopwatch m_cookieTimer;
    uchar m_cookieResends;
    Stopwatch m_shutdownTimer;
    uchar m_shutdownResends;
    Stopwatch m_shutdownGuard;
    Reference<InitAckChunk> m_initAckChunk;
    float m_smoothedRTT;
    float m_RTTVariation;
    AddressMap* m_addrMap;
};
} // namespace online_demonware::bd
