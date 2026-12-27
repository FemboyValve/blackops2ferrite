// bdLobbyConnection + bdPendingBufferTransfer (chunk C4; recomp bdLobby/bdLobby_bdLobbyConnection.cpp: 0093e7f0 / 0093ecf0 ctors,
// 0093e900 dtor, 0093de70 callListenersConnect, 0093df00 callListenersDisconnect, 0093e2e0 close, 0093e4b0 connect, 0093e540 disconnect,
// 0093f4d0 / 0093f680 getMessageToDispatch, 0093dd60 getStatus, 0093ea00 pump, 0093dd70 receivedFullMessage, 0093e170 recvEncryptType,
// 0093e590 recvMessageData, 0093e3e0 recvMessageSize, 0093dda0 send, 0093f320 / 0093f3e0 sendRaw, 0093ee30 sendTask, 0093dd20 setSessionKey,
// 0093df30..0093e0a0 bdPendingBufferTransfer, 0093dd80 updateTransfer).
//
// The lobby TCP connection (auth service on port 0xc02 and the lobby service). NOT the DTLS/UDP connection layer of C2: it only needs the
// stream socket of the foundation.
//
// Wire format (kept, see the .cpp for the derivation)
//   frame      : u32 length (bytes that follow), u8 encryption type (0 plain, 1 encrypted), body
//   plain body : the message bytes (message type byte first)
//   enc. body  : u32 IV seed (the sender's message counter), then 3DES-CBC over [ message bytes ... ] where the receive side expects
//                [u32 0xdeadbeef][u8 type][payload]; the send side builds [4 bytes HMAC-SHA1(sessionKey) over bytes 1.. of the message and the
//                padding][message][padding bytes = low byte of the counter] padded to a multiple of 8.
//   IV         : Tiger-192 over the 4 raw bytes of the seed, first 8 bytes (CryptoUtils::calculate_initial_vector).
//   keep alive : four zero bytes every 40 s; a connection that received nothing for 120 s is closed.
//   async connect timeout: 30 s.
#pragma once

#include "bd/core/bit_buffer.hpp"
#include "bd/core/byte_buffer.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/cypher3_des.hpp"
#include "bd/core/mutex.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/core/stream_socket.hpp"
#include "bd/core/types.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/lobby_connection_listener.hpp"
#include "bd/lobby/task_byte_buffer.hpp"
#include "bd/lobby/task_status.hpp"

#include <vector>

namespace online_demonware::bd
{
// bdPendingBufferTransfer: a buffer that is being sent (or received) piece by piece: m_txPtr is the next byte, m_txAvail what is left.
class PendingBufferTransfer : public Referencable
{
public:
    // Task buffer: the transfer starts at its framing header (0093df30). A null header start gives an empty transfer.
    PendingBufferTransfer(Reference<TaskByteBuffer> buffer, uint total_size);
    // Plain byte buffer: the transfer starts at its data (0093dfe0).
    PendingBufferTransfer(Reference<ByteBuffer> buffer, uint total_size);
    PendingBufferTransfer(const PendingBufferTransfer& other);
    ~PendingBufferTransfer() override = default;

    // Returns what is left to transfer after `amount_transferred` (clamped) bytes were moved.
    uint update_transfer(uint amount_transferred);

    uchar* m_txPtr;
    uint m_txAvail;
    Reference<ByteBuffer> m_buffer;
};

class LobbyConnection : public Referencable
{
public:
    static constexpr uint kDefaultMaxMessageSize = 0xffff;
    static constexpr uint kHeaderRoom = TaskByteBuffer::kHeaderRoom;

    LobbyConnection(Reference<CommonAddr> addr, uint send_buf_size, uint recv_buf_size, LobbyConnectionListener* listener);
    LobbyConnection(Reference<CommonAddr> addr, LobbyConnectionListener* listener);
    ~LobbyConnection() override;

    // TCP connect to the public address of m_addr using authInfo's session key (3DES key of the connection). A would-block connect
    // completes in pump(). False when the immediate connect failed (the connection is closed and the listener told).
    bool connect(const AuthInfo* auth_info);
    void close();
    void disconnect();
    LobbyConnectionStatus get_status() const { return m_status; }

    // Pumps sends/receives and returns the next complete message: its type byte and the payload as a (type checked) byte buffer
    // (the TaskByteBuffer converts to ByteBuffer) or wrapped as a bit buffer (the auth service replies).
    bool get_message_to_dispatch(uchar* type, Reference<ByteBuffer>* payload);
    bool get_message_to_dispatch(uchar* type, Reference<BitBuffer>* payload);

    // Frames `message` (copied into a task buffer) and queues it. See send_task.
    bool send(const uchar* message, uint message_size, bool encrypt);
    // Frames the task buffer IN PLACE (header room in front of the payload) and queues it; pumps afterwards. False when the message is too
    // big, the connection is not connected/connecting, the header cannot be written or the cipher failed.
    bool send_task(Reference<TaskByteBuffer> message, uint message_size, bool encrypt);
    // Queues raw bytes without framing (the 8 byte protocol hello, the 4 zero bytes the auth service starts with).
    void send_raw(Reference<ByteBuffer> buffer, uint buffer_size);
    void send_raw(const void* buffer, uint buffer_size); // the bytes are COPIED (retail kept the caller's pointer, which dangled when a send was partial)

    void set_session_key(const uchar* session_key);
    // Non-retail: the owner (a listener) detaches itself before it is destroyed so a late callback cannot reach a dead object.
    void clear_listener() { m_connectionListener = nullptr; }
    bool pump();
    bool received_full_message() const { return m_recvState == RecvState::ReadComplete; }

    uint get_max_send_message_size() const { return m_maxSendMessageSize; }
    uint get_max_recv_message_size() const { return m_maxRecvMessageSize; }
    const Reference<CommonAddr>& get_addr() const { return m_addr; }
    uint get_message_count() const { return m_messageCount; }

    // Test hooks (not retail): force the status so frames can be queued without a socket, and read back every byte that is still queued
    // (all pending frames, in order) without sending it.
    void set_status_for_tests(LobbyConnectionStatus status) { m_status = status; }
    uint get_queued_bytes(std::vector<uchar>* out);

private:
    void call_listeners_connect(bool success);
    void call_listeners_disconnect();
    bool recv_message_data();
    int recv_message_size();
    int recv_encrypt_type();
    static Mutex& mutex();

    Reference<CommonAddr> m_addr;
    uint m_maxSendMessageSize;
    uint m_maxRecvMessageSize;
    RecvState m_recvState;
    uchar m_msgSizeBuffer[4];
    uint m_recvCount;
    uchar m_recvEncryptType;
    uint m_messageSize;
    Reference<TaskByteBuffer> m_recvMessage;
    Reference<PendingBufferTransfer> m_recvTransfer;
    Queue<PendingBufferTransfer> m_outgoingBuffers;
    StreamSocket m_socket;
    LobbyConnectionStatus m_status;
    LobbyConnectionListener* m_connectionListener;
    Cypher3Des m_cypher;
    uchar m_sessionKey[24];
    uint m_messageCount;
    Stopwatch m_keepAliveTimer;
    Stopwatch m_lastReceivedTimer;
    Stopwatch m_asyncConnectTimer;
};
} // namespace online_demonware::bd
