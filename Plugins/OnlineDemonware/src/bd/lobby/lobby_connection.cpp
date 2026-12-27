// bdLobbyConnection + bdPendingBufferTransfer. Recomp: bdLobby/bdLobby_bdLobbyConnection.cpp (function addresses in lobby_connection.hpp).
//
// Transliteration notes
//  * Retail constants kept: protocol framing, keep alive 40 s, receive silence timeout 120 s, async connect timeout 30 s, the 0xdeadbeef
//    check word of decrypted replies, HMAC-SHA1 truncated to 4 bytes over message bytes 1.. plus the padding, padding bytes = low byte of
//    the message counter.
//  * RECOVERY FIX 0093ee30 (sendTask): the 24 byte IV buffer is zeroed first and the header is built in the room in front of the payload.
//  * RECOVERY FIX 0093e120 (bdReference<bdByteBuffer>::operator=<bdTaskByteBuffer>): the dispatched payload is the received task buffer.
//  * Non-retail hardening (documented where it applies): messages shorter than their framing header close the connection instead of
//    underflowing the payload size; the raw send copies its bytes; the outgoing queue is locked for every enqueue.
//  * Recomp-only: Com_PrintWarning("Demonware TCP send failed ...") is a game call; the BD_LOG line replaces it.
#include "bd/lobby/lobby_connection.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/crypto_utils.hpp"
#include "bd/core/h_mac_sha1.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "bdLobby/bdLobbyConnection";
constexpr uint kDecryptCheckWord = 0xdeadbeefu;
constexpr float kKeepAliveSeconds = 40.0f;        // ___real_42200000
constexpr float kReceiveSilenceSeconds = 120.0f;  // __real_405e000000000000
constexpr float kAsyncConnectSeconds = 30.0f;     // __real_403e000000000000
} // namespace

// ---- bdPendingBufferTransfer ------------------------------------------------------------------------------------------------------
PendingBufferTransfer::PendingBufferTransfer(Reference<TaskByteBuffer> buffer, uint total_size)
    : m_txPtr(buffer ? buffer->get_header_start() : nullptr), m_txAvail(0), m_buffer(buffer)
{
    m_txAvail = m_txPtr != nullptr ? total_size : 0; // -(ptr != 0) & totalSize
}

PendingBufferTransfer::PendingBufferTransfer(Reference<ByteBuffer> buffer, uint total_size)
    : m_txPtr(buffer ? buffer->get_buffer() : nullptr), m_txAvail(0), m_buffer(buffer)
{
    m_txAvail = m_txPtr != nullptr ? total_size : 0;
}

PendingBufferTransfer::PendingBufferTransfer(const PendingBufferTransfer& other)
    : Referencable(), m_txPtr(other.m_txPtr), m_txAvail(other.m_txAvail), m_buffer(other.m_buffer)
{
}

uint PendingBufferTransfer::update_transfer(uint amount_transferred)
{
    if (m_txAvail <= amount_transferred) amount_transferred = m_txAvail;
    m_txPtr += amount_transferred;
    m_txAvail -= amount_transferred;
    return m_txAvail;
}

// ---- bdLobbyConnection ------------------------------------------------------------------------------------------------------------
Mutex& LobbyConnection::mutex()
{
    static Mutex instance; // bdLobbyConnection::m_mutex (a static of the class in retail)
    return instance;
}

LobbyConnection::LobbyConnection(Reference<CommonAddr> addr, uint send_buf_size, uint recv_buf_size, LobbyConnectionListener* listener)
    : m_addr(addr), m_maxSendMessageSize(send_buf_size), m_maxRecvMessageSize(recv_buf_size), m_recvState(RecvState::ReadInit),
      m_msgSizeBuffer{}, m_recvCount(0), m_recvEncryptType(0), m_messageSize(0), m_status(LobbyConnectionStatus::NotConnected),
      m_connectionListener(listener), m_sessionKey{}, m_messageCount(0)
{
    m_socket.create(false);
}

LobbyConnection::LobbyConnection(Reference<CommonAddr> addr, LobbyConnectionListener* listener)
    : LobbyConnection(addr, kDefaultMaxMessageSize, kDefaultMaxMessageSize, listener)
{
}

LobbyConnection::~LobbyConnection()
{
    m_socket.close();
    std::memset(m_sessionKey, 0, sizeof(m_sessionKey)); // non-retail: do not leave the session key in freed memory
}

void LobbyConnection::set_session_key(const uchar* session_key)
{
    std::memcpy(m_sessionKey, session_key, sizeof(m_sessionKey));
    m_cypher.init(m_sessionKey, sizeof(m_sessionKey));
}

void LobbyConnection::call_listeners_connect(bool success)
{
    if (success)
    {
        m_keepAliveTimer.reset();
        m_keepAliveTimer.start();
        m_lastReceivedTimer.reset();
        m_lastReceivedTimer.start();
        if (m_connectionListener != nullptr) m_connectionListener->on_connect(Reference<LobbyConnection>(this));
    }
    else if (m_connectionListener != nullptr)
    {
        m_connectionListener->on_connect_failed(Reference<LobbyConnection>(this));
    }
}

void LobbyConnection::call_listeners_disconnect()
{
    if (m_connectionListener != nullptr) m_connectionListener->on_disconnect(Reference<LobbyConnection>(this));
}

void LobbyConnection::close()
{
    if (m_status == LobbyConnectionStatus::Connecting)
    {
        call_listeners_connect(false);
        m_status = LobbyConnectionStatus::Disconnected;
        m_socket.close();
        return;
    }
    if (m_status != LobbyConnectionStatus::Disconnected) call_listeners_disconnect();
    m_status = LobbyConnectionStatus::Disconnected;
    m_socket.close();
}

void LobbyConnection::disconnect() { close(); } // 0093e540 is the same body as close()

bool LobbyConnection::connect(const AuthInfo* auth_info)
{
    m_status = LobbyConnectionStatus::Connecting;
    set_session_key(auth_info->m_sessionKey);
    const Addr addr = m_addr->get_public_addr();
    const SocketStatus status = m_socket.connect(addr);
    if (status == SocketStatus::WouldBlock)
    {
        m_asyncConnectTimer.reset();
        m_asyncConnectTimer.start();
        return true;
    }
    if (status != SocketStatus::Success)
    {
        close();
        return false;
    }
    m_status = LobbyConnectionStatus::Connected;
    call_listeners_connect(true);
    return true;
}

bool LobbyConnection::pump()
{
    if (m_status == LobbyConnectionStatus::Connecting)
    {
        SocketStatus error = SocketStatus::Success;
        const bool writable = m_socket.is_writable(&error);
        if (!writable)
        {
            if (error == SocketStatus::Success)
            {
                if (m_asyncConnectTimer.get_elapsed_time_in_seconds() > kAsyncConnectSeconds)
                {
                    BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to establish connection due to timeout");
                    close();
                    return false;
                }
                return true;
            }
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to establish connection due to socket error %d", static_cast<int>(error));
            close();
            return false;
        }
        if (error != SocketStatus::Success)
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to establish connection due to socket error %d", static_cast<int>(error));
            close();
            return false;
        }
        m_status = LobbyConnectionStatus::Connected;
        call_listeners_connect(true);
    }

    MutexGuard lock(mutex());
    for (;;)
    {
        if (m_status != LobbyConnectionStatus::Connected || m_outgoingBuffers.empty())
        {
            // Idle: keep alive and receive timeout (the send mutex is released first in retail; the guard keeps it, which is harmless
            // because the mutex is recursive).
            if (m_keepAliveTimer.get_elapsed_time_in_seconds() > kKeepAliveSeconds)
            {
                const uint zero = 0;
                m_socket.send(&zero, 4);
                m_keepAliveTimer.start();
            }
            if (m_lastReceivedTimer.get_elapsed_time_in_seconds() > kReceiveSilenceSeconds)
            {
                BD_LOG(LogType::Warning, "warn/", kChannel, "Connection timed out\n");
                close();
            }
            return true;
        }
        PendingBufferTransfer& front = m_outgoingBuffers.front();
        if (front.m_txAvail == 0)
        {
            m_outgoingBuffers.dequeue(); // non-retail: an empty transfer is dropped (retail sent 0 bytes and treated it as an error)
            continue;
        }
        const int sent = m_socket.send(front.m_txPtr, front.m_txAvail);
        if (sent >= 1)
        {
            m_keepAliveTimer.start();
            if (front.update_transfer(static_cast<uint>(sent)) == 0) m_outgoingBuffers.dequeue();
            continue;
        }
        switch (sent)
        {
        case -4:  // address in use
        case -2:  // would block
            return m_status == LobbyConnectionStatus::Connected;
        case -7:
            BD_LOG(LogType::Info, "info/", kChannel, "Invalid address. Closing connection.");
            break;
        case -6:  // message size
        case -5:  // connection reset
            break;
        case -11:
            BD_LOG(LogType::Warning, "warn/", kChannel, "not connected to host!");
            break;
        case -10:
            BD_LOG(LogType::Warning, "warn/", kChannel, "invalid handle.");
            break;
        case -3:
            BD_LOG(LogType::Warning, "warn/", kChannel, "net subsystem error!");
            break;
        default:
            BD_LOG(LogType::Warning, "warn/", kChannel, "unknown error.");
            break;
        }
        BD_LOG(LogType::Warning, "warn/", kChannel, "Demonware TCP send failed (socket status %d).", sent); // replaces Com_PrintWarning
        close();
        return m_status == LobbyConnectionStatus::Connected;
    }
}

int LobbyConnection::recv_message_size()
{
    const int received = m_socket.recv(m_msgSizeBuffer + m_recvCount, 4 - m_recvCount);
    if (received > 0)
    {
        m_recvCount += static_cast<uint>(received);
        if (m_recvCount == 4)
        {
            uint offset = 0;
            uint size = 0;
            if (BytePacker::remove_buffer(m_msgSizeBuffer, 4, 0, &offset, &size, 4)) m_messageSize = size;
            if (m_messageSize == 0)
            {
                m_recvState = RecvState::ReadInit; // a keep alive (four zero bytes)
                return received;
            }
            if (m_maxRecvMessageSize < m_messageSize)
            {
                BD_LOG(LogType::Warning, "warn/", kChannel, "Message received is too large to fit in the receive buffer.");
                close();
                return -11;
            }
            m_recvState = RecvState::ReadEncrypt;
        }
    }
    return received;
}

int LobbyConnection::recv_encrypt_type()
{
    const int received = m_socket.recv(&m_recvEncryptType, 1);
    if (received > 0)
    {
        // Header bytes in front of the payload: encrypted = IV seed (4) + check word (4) + type (1); plain = type (1).
        const uint header_size = m_recvEncryptType == 1 ? 9u : 1u;
        if (m_messageSize < header_size + 1)
        {
            // Non-retail hardening: retail computed messageSize - (header + 1) as an unsigned value.
            BD_LOG(LogType::Warning, "warn/", kChannel, "Message received is too small for its header (%u bytes).", m_messageSize);
            close();
            return -11;
        }
        const uint payload_size = m_messageSize - (header_size + 1);
        m_recvMessage = make_reference<TaskByteBuffer>(payload_size, true);
        m_recvMessage->set_header_size(header_size);
        if (payload_size == 0) m_recvMessage->reserve_header_room();
        m_recvTransfer = make_reference<PendingBufferTransfer>(m_recvMessage, m_messageSize - 1);
        m_recvState = RecvState::ReadMessage;
    }
    return received;
}

bool LobbyConnection::recv_message_data()
{
    for (;;)
    {
        if (m_status != LobbyConnectionStatus::Connected) return false;
        const RecvState before = m_recvState;
        int result = 0;
        switch (before)
        {
        case RecvState::ReadInit:
            m_recvCount = 0;
            m_recvEncryptType = 0;
            m_messageSize = 0;
            m_recvMessage.reset();
            m_recvTransfer.reset();
            m_recvState = RecvState::ReadSize;
            result = recv_message_size();
            break;
        case RecvState::ReadSize: result = recv_message_size(); break;
        case RecvState::ReadEncrypt: result = recv_encrypt_type(); break;
        case RecvState::ReadMessage:
            result = m_socket.recv(m_recvTransfer->m_txPtr, m_recvTransfer->m_txAvail);
            if (result > 0 && m_recvTransfer->update_transfer(static_cast<uint>(result)) == 0) m_recvState = RecvState::ReadComplete;
            break;
        default: return true; // ReadComplete
        }
        if (result > 0)
        {
            m_lastReceivedTimer.reset();
            m_lastReceivedTimer.start();
        }
        if (m_recvState == before)
        {
            if (result < 1 && !received_full_message())
            {
                switch (result)
                {
                case 0: // the peer closed the connection
                    m_status = LobbyConnectionStatus::Disconnecting;
                    call_listeners_disconnect();
                    m_status = LobbyConnectionStatus::Disconnected;
                    return m_status == LobbyConnectionStatus::Connected;
                case -11:
                case -9:
                case -8:
                case -2: break;
                case -6:
                    BD_LOG(LogType::Warning, "warn/", kChannel, "Couldn't receive message. Buffer too small?");
                    return m_status == LobbyConnectionStatus::Connected;
                case -5:
                    BD_LOG(LogType::Info, "info/", kChannel, "Received 'connection reset'. Closing connection.");
                    close();
                    return m_status == LobbyConnectionStatus::Connected;
                default: BD_LOG(LogType::Warning, "warn/", kChannel, "net error. status : %i", result); break;
                }
            }
            return m_status == LobbyConnectionStatus::Connected;
        }
    }
}

bool LobbyConnection::get_message_to_dispatch(uchar* type, Reference<ByteBuffer>* payload)
{
    if (m_status == LobbyConnectionStatus::Disconnected) return false;
    pump();
    if (m_status != LobbyConnectionStatus::Connected) return false;
    if (!recv_message_data()) return false;
    if (!received_full_message()) return false;

    uchar* header = m_recvMessage->get_header_start();
    const uint body_size = m_messageSize - 1; // everything after the encryption type byte
    uchar message_type = 0;
    uint offset = 0;
    bool ok;
    if (m_recvEncryptType == 1)
    {
        uint seed = 0;
        uint check_word = 0;
        uchar iv[24] = {};
        bool good = BytePacker::remove_basic_type(header, body_size, 0, &offset, &seed);
        uchar* encrypted = header + offset;
        CryptoUtils::calculate_initial_vector(seed, iv);
        uint inner_offset = 0;
        good = good && m_cypher.decrypt(iv, encrypted, encrypted, m_messageSize - 5) &&
               BytePacker::remove_basic_type(encrypted, body_size, 0, &inner_offset, &check_word);
        if (check_word == kDecryptCheckWord)
        {
            ok = good && BytePacker::remove_basic_type(encrypted, body_size, inner_offset, &inner_offset, &message_type);
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Decryption failed.");
            ok = false;
        }
    }
    else
    {
        ok = BytePacker::remove_basic_type(header, body_size, 0, &offset, &message_type);
    }
    if (ok)
    {
        *type = message_type;
        *payload = Reference<ByteBuffer>(m_recvMessage); // RECOVERY FIX 0093e120: the task buffer is the dispatched payload
    }
    m_recvState = RecvState::ReadInit;
    return ok;
}

bool LobbyConnection::get_message_to_dispatch(uchar* type, Reference<BitBuffer>* payload)
{
    // 0093f680. (Retail note: this overload calls the byte-buffer overload above; the recomp had it call itself.)
    Reference<ByteBuffer> bytes;
    const bool ok = get_message_to_dispatch(type, &bytes);
    if (ok && bytes)
        *payload = Reference<BitBuffer>(new BitBuffer(bytes->get_buffer(), bytes->get_buffer_size() * 8, true));
    return ok;
}

bool LobbyConnection::send(const uchar* message, uint message_size, bool encrypt)
{
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(static_cast<const void*>(message), message_size, false);
    return send_task(buffer, message_size, encrypt);
}

void LobbyConnection::send_raw(Reference<ByteBuffer> buffer, uint buffer_size)
{
    {
        MutexGuard lock(mutex());
        m_outgoingBuffers.enqueue(PendingBufferTransfer(buffer, buffer_size));
    }
    pump();
}

void LobbyConnection::send_raw(const void* buffer, uint buffer_size)
{
    Reference<ByteBuffer> copy = make_reference<ByteBuffer>(buffer_size, false);
    copy->allocate_buffer();
    copy->write(buffer, buffer_size);
    send_raw(copy, buffer_size);
}

bool LobbyConnection::send_task(Reference<TaskByteBuffer> message, uint message_size, bool encrypt)
{
    bool queued = false;
    if (m_maxSendMessageSize < message_size)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Message too big for outgoing buffer");
    }
    else if (m_status != LobbyConnectionStatus::Connected && m_status != LobbyConnectionStatus::Connecting)
    {
        // not connected: the message is dropped (retail returns false after pumping)
    }
    else if (!message || message_size == 0)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Empty task message");
    }
    else if (!encrypt)
    {
        // Plain frame: [u32 messageSize + 1][u8 0][message]
        message->set_header_size(5);
        uchar* header = message->get_header_start();
        if (header != nullptr)
        {
            const uint length = message_size + 1;
            const uchar flag = 0;
            uint offset = 0;
            if (BytePacker::append_buffer(header, 5, 0, &offset, &length, 4) && BytePacker::append_buffer(header, 5, offset, &offset, &flag, 1))
            {
                MutexGuard lock(mutex());
                m_outgoingBuffers.enqueue(PendingBufferTransfer(message, message_size + 5));
                queued = true;
            }
        }
    }
    else
    {
        // Encrypted frame, built in place in front of / inside the task buffer (see the header comment for the layout).
        constexpr uint kHmacSize = 4;
        const uint padded = (message_size + 0xbu) & 0xfffffff8u; // round up (message + 4 HMAC bytes) to 8
        const uint length_field = padded + 5;                    // flag + IV seed + encrypted block
        const uint header_size = kHmacSize + 9;                  // 13
        MutexGuard lock(mutex());
        message->set_header_size(header_size);
        if (message->get_valid_header_size() != header_size) return false; // retail: returns false without pumping
        uchar iv[24] = {}; // RECOVERY FIX: zeroed before the IV derivation
        CryptoUtils::calculate_initial_vector(m_messageCount, iv);
        uchar* header = message->get_header_start();
        uint offset = 0;
        const uchar flag = 1;
        const bool header_ok = header != nullptr && BytePacker::append_buffer(header, header_size, 0, &offset, &length_field, 4) &&
                               BytePacker::append_buffer(header, header_size, offset, &offset, &flag, 1) &&
                               BytePacker::append_buffer(header, header_size, offset, &offset, &m_messageCount, 4);
        bool ok = header_ok;
        if (header_ok)
        {
            uchar* block = header + offset; // start of the encrypted region = payload - 4
            uint block_offset = 0;
            const uchar mac_placeholder[kHmacSize] = {};
            ok = BytePacker::append_buffer(block, padded, 0, &block_offset, mac_placeholder, kHmacSize);
            if (ok)
            {
                block_offset += message_size; // the message itself is already in place (the payload follows the HMAC bytes)
                const uint pad_count = padded - message_size - kHmacSize;
                const uchar pad_byte = static_cast<uchar>(m_messageCount);
                for (uint i = 0; i < pad_count; ++i) BytePacker::append_buffer(block, padded, block_offset, &block_offset, &pad_byte, 1);
                // HMAC-SHA1 over message bytes 1.. and the padding (the first message byte is the message type, not covered), truncated
                // to the first 4 bytes.
                HMacSHA1 hmac(m_sessionKey, sizeof(m_sessionKey));
                uchar mac_full[20] = {};
                uint mac_size = sizeof(mac_full);
                ok = hmac.process(block + 5, (message_size - 1) + pad_count) && hmac.get_data(mac_full, &mac_size) && mac_size >= kHmacSize;
                if (ok)
                {
                    uint mac_offset = 0;
                    ok = BytePacker::append_buffer(block, padded, 0, &mac_offset, mac_full, kHmacSize) &&
                         m_cypher.encrypt(iv, block, block, padded);
                }
            }
        }
        ++m_messageCount;
        if (ok)
        {
            m_outgoingBuffers.enqueue(PendingBufferTransfer(message, padded + 9));
            queued = true;
        }
    }
    pump();
    return queued;
}

uint LobbyConnection::get_queued_bytes(std::vector<uchar>* out)
{
    MutexGuard lock(mutex());
    out->clear();
    for (PendingBufferTransfer& transfer : m_outgoingBuffers)
        if (transfer.m_txPtr != nullptr) out->insert(out->end(), transfer.m_txPtr, transfer.m_txPtr + transfer.m_txAvail);
    return static_cast<uint>(out->size());
}
} // namespace online_demonware::bd
