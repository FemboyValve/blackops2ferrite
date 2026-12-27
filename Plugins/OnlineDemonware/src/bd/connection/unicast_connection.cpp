// bdUnicastConnection (recomp bdConnection_bdUnicastConnection.cpp; the function addresses are in unicast_connection.hpp).
//
// What the recomp's Ghidra output hid and this port restores (each documented in DemonwareProvenance.md):
//  * Folded getters: bdCookie::getLocalTieTag / bdCookie::getPeerTag / bdSAckChunk::getCumulativeAck / bdInitAckChunk::getPeerTag called on
//    chunks and packets are plain field reads at the same offsets: INIT / INIT_ACK chunk -> m_initTag (offset 16), bdPacket -> m_tag (offset 20),
//    bdCookie -> m_localTag (8) / m_peerTag (12) / m_localTieTag (16) / m_peerTieTag (20).
//  * bdControlChunkStore.m_lone (offset 4 of the queue entry): the control chunk is sent alone in its own packet. Only INIT_ACK is stored lone.
//  * startShutdown's hidden argument at the flushAll call site is bdConnectionStoreShutdownType IMMEDIATE (see connection_store.cpp).
//  * sendCookieEcho returns true for every call below the resend limit, also when the INIT_ACK carries no cookie bytes (retail).
// Constants (float bit patterns of the recomp): 0x40a00000 = 5.0 s shutdown guard, 0x3f000000 = 0.5 s retry timers, 0x41100000 = 9.0 s receive
// timeout, 1.8 s heartbeat interval, RTT filter 0.125 / 0.875 and 0.25 / 0.75, RTO = srtt + 2 * rttvar clamped to [0.02, 2.0] s.
#include "bd/connection/unicast_connection.hpp"

#include "bd/connection/cookie_ack_chunk.hpp"
#include "bd/connection/cookie_echo_chunk.hpp"
#include "bd/connection/data_chunk.hpp"
#include "bd/connection/heartbeat_ack_chunk.hpp"
#include "bd/connection/heartbeat_chunk.hpp"
#include "bd/connection/init_chunk.hpp"
#include "bd/connection/packet.hpp"
#include "bd/connection/s_ack_chunk.hpp"
#include "bd/connection/shutdown_ack_chunk.hpp"
#include "bd/connection/shutdown_chunk.hpp"
#include "bd/connection/shutdown_complete_chunk.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/socket/address_map.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr float kShutdownGuardSeconds = 5.0f;
constexpr float kRetryTimerSeconds = 0.5f;
constexpr float kReceiveTimeoutSeconds = 9.0f;
constexpr float kHeartbeatSeconds = 1.8f;
constexpr float kMinRto = 0.02f;
constexpr float kMaxRto = 2.0f;
constexpr uint kMaxResends = 5;
} // namespace

UnicastConnection::UnicastConnection(AddressMap* addr_map)
    : m_state(UnicastConnectionStatus::Closed), m_localTag(0), m_peerTag(0), m_initResends(0), m_cookieResends(0), m_shutdownResends(0), m_smoothedRTT(0.0f),
      m_RTTVariation(0.0f), m_addrMap(addr_map)
{
    if (addr_map == nullptr) BD_LOG(LogType::Error, "err/", "bdConnection/connections", "Addr map pointer not initialised.");
    reset();
}

UnicastConnection::~UnicastConnection() = default;

void UnicastConnection::enqueue_control_chunk(const Reference<Chunk>& chunk, bool lone)
{
    ControlChunkStore store;
    store.m_chunk = chunk;
    store.m_lone = lone;
    m_outQueue.enqueue(store);
}

void UnicastConnection::call_listeners_connect(bool success)
{
    for (uint index = 0; index < m_listeners.size(); ++index)
    {
        if (success) m_listeners[index]->on_connect(Reference<Connection>(this));
        else m_listeners[index]->on_connect_failed(Reference<Connection>(this));
    }
}

void UnicastConnection::call_listeners_disconnect()
{
    for (uint index = 0; index < m_listeners.size(); ++index) m_listeners[index]->on_disconnect(Reference<Connection>(this));
}

void UnicastConnection::call_listeners_reconnect()
{
    for (uint index = 0; index < m_listeners.size(); ++index) m_listeners[index]->on_reconnect(Reference<Connection>(this));
}

void UnicastConnection::close()
{
    if (m_state != UnicastConnectionStatus::Closed)
    {
        if (static_cast<int>(m_state) < 3)
        {
            call_listeners_connect(false);
            m_state = UnicastConnectionStatus::Closed;
            return;
        }
        call_listeners_disconnect();
    }
    m_state = UnicastConnectionStatus::Closed;
}

bool UnicastConnection::connect()
{
    if (m_state == UnicastConnectionStatus::Closed && Connection::connect() && send_init())
    {
        m_state = UnicastConnectionStatus::CookieWait;
        return true;
    }
    BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "failed to connect!");
    return false;
}

void UnicastConnection::disconnect()
{
    const int state = static_cast<int>(m_state);
    if (state > 0)
    {
        if (state < 3)
        {
            close();
            return;
        }
        if (m_state == UnicastConnectionStatus::Established)
        {
            m_state = UnicastConnectionStatus::ShutdownPending;
            m_shutdownGuard.start();
        }
    }
}

ConnectionStatus UnicastConnection::get_status() const
{
    switch (m_state)
    {
    case UnicastConnectionStatus::Closed: break;
    case UnicastConnectionStatus::CookieWait:
    case UnicastConnectionStatus::CookieEchoed: return ConnectionStatus::Connecting;
    case UnicastConnectionStatus::Established: return ConnectionStatus::Connected;
    case UnicastConnectionStatus::ShutdownPending:
    case UnicastConnectionStatus::ShutdownSent:
    case UnicastConnectionStatus::ShutdownReceived:
    case UnicastConnectionStatus::ShutdownAckSent: return ConnectionStatus::Disconnecting;
    default: BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Unknown state"); break;
    }
    return ConnectionStatus::Disconnected;
}

void UnicastConnection::reset()
{
    m_reliableRecvWindow.reset();
    m_reliableSendWindow.reset();
    m_outQueue.clear();
    m_unreliableReceiveWindow.reset();
    m_unreliableSendWindow.reset();
    m_sendTimer.start();
    m_receiveTimer.start();
    m_initResends = 0;
    m_cookieResends = 0;
    m_shutdownResends = 0;
    m_smoothedRTT = 0.0f;
    m_peerTag = 0;
    m_RTTVariation = 0.0f;
    m_localTag = TrulyRandomImpl::get_instance().get_random_uint();
}

bool UnicastConnection::windows_empty() const
{
    if (m_reliableSendWindow != nullptr && !m_reliableSendWindow->is_empty()) return false;
    return true;
}

bool UnicastConnection::send(const Reference<Message>& message, bool reliable)
{
    bool result = false;
    if (m_state == UnicastConnectionStatus::Established)
    {
        uint size = 0;
        if (message->has_payload()) size = message->get_payload()->get_data_byte_size();
        if (message->has_unencrypted_payload()) size += message->get_unencrypted_payload()->get_data_size();
        if (size < kMaxMessageSize)
        {
            Reference<DataChunk> chunk(new DataChunk(message, reliable ? DataFlags::NoFlags : DataFlags::Unreliable));
            if (reliable)
            {
                if (m_reliableSendWindow == nullptr) m_reliableSendWindow.reset(new ReliableSendWindow());
                result = m_reliableSendWindow->add(chunk);
                if (!result) BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Failed to add message to reliable send window.");
            }
            else
            {
                m_unreliableSendWindow.add(chunk);
                result = true;
            }
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Message size > BD_MAX_MESSAGE_SIZE (%u > %u).", size, kMaxMessageSize);
        }
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "connection not established.");
    }
    return result;
}

bool UnicastConnection::get_message_to_dispatch(Reference<Message>* message)
{
    if (m_reliableRecvWindow != nullptr)
    {
        const Reference<DataChunk> chunk = m_reliableRecvWindow->get_next_to_read();
        if (chunk.get() != nullptr)
        {
            *message = chunk->get_message();
            return true;
        }
    }
    const Reference<DataChunk> chunk = m_unreliableReceiveWindow.get_next_to_read();
    if (chunk.get() == nullptr) return false;
    *message = chunk->get_message();
    return true;
}

// ---------------------------------------------------------------------------------------------------------------------------- receive

bool UnicastConnection::receive(const uchar* buffer, uint size)
{
    if (m_shutdownGuard.get_elapsed_time_in_seconds() > kShutdownGuardSeconds)
    {
        close();
        return false;
    }
    if (size == 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Received zero size packet passed.");
        return false;
    }
    bool result = false;
    Packet packet;
    const bool parsed = packet.deserialize(buffer, size);
    m_stats.add_bytes_recv(size + kUdpOverhead);
    if (!parsed)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "bdUnicastConnection::receive(): Invalid packet received.");
    }
    else
    {
        m_stats.add_packets_recv(1);
        m_stats.add_packet_size_recv(size);
        Reference<Chunk> chunk;
        packet.get_next_chunk(&chunk);
        const uint vtag = packet.get_tag();
        if (chunk.get() != nullptr && chunk->is_control())
        {
            switch (chunk->get_type())
            {
            case ChunkType::Init: result = handle_init(chunk); break;
            case ChunkType::InitAck: result = handle_init_ack(chunk, vtag); break;
            case ChunkType::CookieEcho: result = handle_cookie_echo(chunk, vtag); break;
            case ChunkType::CookieAck: result = handle_cookie_ack(chunk, vtag); break;
            default: break;
            }
            if (result) chunk.reset();
        }
        if (m_localTag == vtag)
        {
            do
            {
                if (chunk.get() != nullptr)
                {
                    switch (chunk->get_type())
                    {
                    case ChunkType::Data: result = handle_data(chunk); break;
                    case ChunkType::SAck: result = handle_s_ack(chunk); break;
                    case ChunkType::Heartbeat: result = handle_heartbeat(chunk); break;
                    case ChunkType::HeartbeatAck: result = handle_heartbeat_ack(chunk); break;
                    case ChunkType::Shutdown: result = handle_shutdown(chunk); break;
                    case ChunkType::ShutdownAck: result = handle_shutdown_ack(chunk); break;
                    case ChunkType::ShutdownComplete: result = handle_shutdown_complete(chunk); break;
                    default: break;
                    }
                }
            } while (packet.get_next_chunk(&chunk));
        }
        if (result) m_receiveTimer.start();
    }
    if (m_state == UnicastConnectionStatus::ShutdownSent && !send_shutdown()) close();
    return result;
}

bool UnicastConnection::handle_init(const Reference<Chunk>& chunk)
{
    SecurityID sec_id;
    if (m_addrMap == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdConnection/connections", "Addr map pointer not initialised.");
        return false;
    }
    m_addrMap->addr_to_common_addr(m_addrHandle, &m_addr, &sec_id);
    const uint init_tag = static_cast<const InitChunk*>(chunk.get())->get_init_tag();
    if (init_tag == 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "handleInit: invalid init tag (%u)", init_tag);
        return false;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling init: m_localTag: %d", static_cast<int>(m_localTag));
    return send_init_ack(chunk);
}

bool UnicastConnection::handle_init_ack(const Reference<Chunk>& chunk, uint vtag)
{
    if (m_state != UnicastConnectionStatus::CookieWait) return false;
    if (vtag != m_localTag)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Invalid verification tag on init ack.");
        return false;
    }
    Reference<InitAckChunk> ack(static_cast<InitAckChunk*>(chunk.get()));
    m_peerTag = ack->get_init_tag();
    if (m_peerTag == 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "handleInitAck: invalid init tag (%u)", m_peerTag);
        return false;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling init ack: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
        static_cast<int>(m_peerTag));
    if (!send_cookie_echo(ack)) return false;
    m_initTimer.reset();
    m_state = UnicastConnectionStatus::CookieEchoed;
    return true;
}

bool UnicastConnection::handle_cookie_echo(const Reference<Chunk>& chunk, uint vtag)
{
    (void)vtag;
    Reference<Cookie> cookie;
    if (!static_cast<const CookieEchoChunk*>(chunk.get())->get_cookie(&cookie)) return false;
    const uint cookie_local_tag = cookie->get_local_tag();       // bdChunk::getType alias of the recomp: offset 8
    const uint cookie_peer_tag = cookie->get_peer_tag();
    const uint cookie_local_tie_tag = cookie->get_local_tie_tag();
    const uint cookie_peer_tie_tag = cookie->get_peer_tie_tag();

    if (m_state == UnicastConnectionStatus::Closed)
    {
        // Case "closed": a fresh association from the cookie.
        SecurityID sec_id;
        if (m_addrMap == nullptr)
        {
            BD_LOG(LogType::Error, "err/", "bdConnection/connections", "Addr map pointer not initialised.");
            return false;
        }
        m_addrMap->addr_to_common_addr(m_addrHandle, &m_addr, &sec_id);
        m_localTag = cookie_local_tag;
        m_peerTag = cookie_peer_tag;
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling cookie echo: m_localTag/m_peerTag: %d/%d", static_cast<int>(cookie_local_tag),
            static_cast<int>(cookie_peer_tag));
        if (!send_cookie_ack()) return false;
        m_state = UnicastConnectionStatus::Established;
        call_listeners_connect(true);
        return true;
    }

    if (m_localTag == cookie_local_tag)
    {
        // The local tag matches the cookie: a duplicate echo (peer tags equal) or a peer that restarted with the same local tag.
        if (m_peerTag == cookie_peer_tag)
        {
            if (m_state != UnicastConnectionStatus::Established)
            {
                m_state = UnicastConnectionStatus::Established;
                call_listeners_connect(true);
            }
        }
        else
        {
            if (m_state != UnicastConnectionStatus::Established)
            {
                m_state = UnicastConnectionStatus::Established;
                call_listeners_connect(true);
            }
            m_peerTag = cookie_peer_tag;
        }
        m_initTimer.reset();
        m_cookieTimer.reset();
        return send_cookie_ack();
    }

    if (m_peerTag != cookie_peer_tag && m_localTag == cookie_local_tie_tag && m_peerTag == cookie_peer_tie_tag)
    {
        // Case "restart": the peer restarted (its tie tags are our current tags).
        reset();
        if (!send_cookie_ack()) return false;
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling cookie echo: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
            static_cast<int>(m_peerTag));
        SecurityID sec_id;
        if (m_addrMap == nullptr)
        {
            BD_LOG(LogType::Error, "err/", "bdConnection/connections", "Addr map pointer not initialised.");
            return false;
        }
        m_addrMap->addr_to_common_addr(m_addrHandle, &m_addr, &sec_id);
        m_localTag = cookie_local_tag;
        m_peerTag = cookie_peer_tag;
        m_state = UnicastConnectionStatus::Established;
        call_listeners_reconnect();
        return true;
    }
    if (m_peerTag == cookie_peer_tag) return false; // stale echo of an old association
    return true;                                    // unexpected combination: ignored, nothing to retry
}

bool UnicastConnection::handle_cookie_ack(const Reference<Chunk>& chunk, uint vtag)
{
    (void)chunk;
    if (vtag != m_localTag)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Invalid verification tag on cookie ack. (%u)", vtag);
        return false;
    }
    if (m_state != UnicastConnectionStatus::CookieEchoed)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Cookie ack received in invalid state: %u", static_cast<unsigned>(m_state));
        return false;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling cookie ack: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
        static_cast<int>(m_peerTag));
    m_state = UnicastConnectionStatus::Established;
    call_listeners_connect(true);
    m_cookieTimer.reset();
    return true;
}

bool UnicastConnection::handle_data(const Reference<Chunk>& chunk)
{
    Reference<DataChunk> data(static_cast<DataChunk*>(chunk.get()));
    bool result;
    if ((data->get_flags() & static_cast<uchar>(DataFlags::Unreliable)) == 0)
    {
        if (m_reliableRecvWindow == nullptr) m_reliableRecvWindow.reset(new ReliableReceiveWindow());
        result = m_reliableRecvWindow->add(data);
        if (!result) BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "receive window full.");
    }
    else
    {
        result = m_unreliableReceiveWindow.add(data);
    }
    return result;
}

bool UnicastConnection::handle_heartbeat(const Reference<Chunk>& chunk)
{
    m_receiveTimer.start();
    return send_heartbeat_ack(chunk);
}

bool UnicastConnection::handle_heartbeat_ack(const Reference<Chunk>& chunk)
{
    (void)chunk;
    m_receiveTimer.start();
    return true;
}

bool UnicastConnection::handle_s_ack(const Reference<Chunk>& chunk)
{
    bool result = false;
    Reference<SAckChunk> sack(static_cast<SAckChunk*>(chunk.get()));
    if (m_reliableSendWindow == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "invalid stream id.");
        return false;
    }
    float rtt = 0.0f;
    result = m_reliableSendWindow->handle_ack(sack, &rtt);
    if (result)
    {
        if (rtt > 0.0f)
        {
            if (m_smoothedRTT == 0.0f && m_RTTVariation == 0.0f)
            {
                m_smoothedRTT = rtt;
                m_RTTVariation = rtt * 0.5f;
            }
            else
            {
                const float deviation = m_smoothedRTT <= rtt ? rtt - m_smoothedRTT : m_smoothedRTT - rtt;
                m_RTTVariation = deviation * 0.25f + m_RTTVariation * 0.75f;
                m_smoothedRTT = rtt * 0.125f + m_smoothedRTT * 0.875f;
            }
            m_stats.set_last_rtt(m_smoothedRTT);
            if (m_RTTVariation == 0.0f) m_RTTVariation = 100.0f;
            const float rto = m_RTTVariation + m_RTTVariation + m_smoothedRTT;
            if (rto < kMinRto) m_reliableSendWindow->set_timeout_period(kMinRto);
            else if (rto <= kMaxRto) m_reliableSendWindow->set_timeout_period(rto);
            else m_reliableSendWindow->set_timeout_period(kMaxRto);
        }
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "Unable to handle ack. disconnecting connection.");
        disconnect();
    }
    return result;
}

bool UnicastConnection::handle_shutdown(const Reference<Chunk>& chunk)
{
    (void)chunk;
    if (m_state == UnicastConnectionStatus::Established)
    {
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown (a)");
        m_state = UnicastConnectionStatus::ShutdownReceived;
    }
    else
    {
        if (m_state != UnicastConnectionStatus::ShutdownSent)
        {
            BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "uc::handling shutdown (c) - unexpected (%u)!", static_cast<unsigned>(m_state));
            return true;
        }
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown (b)");
        m_state = UnicastConnectionStatus::ShutdownReceived;
        if (!send_shutdown_ack()) return true;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown.");
    m_shutdownGuard.start();
    return true;
}

bool UnicastConnection::handle_shutdown_ack(const Reference<Chunk>& chunk)
{
    (void)chunk;
    if (m_state == UnicastConnectionStatus::ShutdownSent)
    {
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown ack (a)");
    }
    else
    {
        if (m_state != UnicastConnectionStatus::ShutdownAckSent)
        {
            BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown ack (c) - unexpected (%u).", static_cast<unsigned>(m_state));
            return false;
        }
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown ack (b)");
    }
    send_shutdown_complete();
    close();
    m_shutdownTimer.reset();
    return true;
}

bool UnicastConnection::handle_shutdown_complete(const Reference<Chunk>& chunk)
{
    (void)chunk;
    if (m_state != UnicastConnectionStatus::ShutdownAckSent)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "uc::handling shutdown complete (b) - unexpected!");
        return false;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::handling shutdown complete (a)");
    m_shutdownTimer.reset();
    close();
    return true;
}

// ------------------------------------------------------------------------------------------------------------------------------- send

bool UnicastConnection::send_init()
{
    const bool state_ok = m_state == UnicastConnectionStatus::Closed || m_state == UnicastConnectionStatus::CookieWait;
    if (m_initResends++ >= kMaxResends) return false;
    m_initTimer.start();
    enqueue_control_chunk(Reference<Chunk>(new InitChunk(m_localTag, kWindowCredit)), false);
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending init: m_localTag: %d", static_cast<int>(m_localTag));
    return state_ok;
}

bool UnicastConnection::send_init_ack(const Reference<Chunk>& chunk)
{
    const uint peer_init_tag = static_cast<const InitChunk*>(chunk.get())->get_init_tag();
    uint local_tie_tag = 0;
    uint peer_tie_tag = 0;
    uint our_tag = 0;
    switch (m_state)
    {
    case UnicastConnectionStatus::Closed:
    case UnicastConnectionStatus::ShutdownAckSent:
        our_tag = m_localTag;
        m_peerTag = peer_init_tag;
        break;
    case UnicastConnectionStatus::CookieEchoed:
        peer_tie_tag = m_peerTag;
        local_tie_tag = m_localTag;
        our_tag = m_localTag;
        break;
    case UnicastConnectionStatus::CookieWait: our_tag = m_localTag; break;
    case UnicastConnectionStatus::Established:
    case UnicastConnectionStatus::ShutdownPending:
    case UnicastConnectionStatus::ShutdownSent:
    case UnicastConnectionStatus::ShutdownReceived:
        our_tag = TrulyRandomImpl::get_instance().get_random_uint();
        peer_tie_tag = m_peerTag;
        local_tie_tag = m_localTag;
        break;
    default:
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "bdUnicastConnection::sendInitAck(): Failed to send init ack.");
        return false;
    }
    Reference<Cookie> cookie(new Cookie(our_tag, peer_init_tag, local_tie_tag, peer_tie_tag));
    Reference<InitAckChunk> init_ack(new InitAckChunk(our_tag, cookie, kWindowCredit, peer_init_tag));
    enqueue_control_chunk(Reference<Chunk>(init_ack.get()), true);
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending init ack: m_localTag/localTag/m_peerTag: %d/%d/%d", static_cast<int>(m_localTag),
        static_cast<int>(our_tag), static_cast<int>(m_peerTag));
    return true;
}

bool UnicastConnection::send_cookie_echo(const Reference<InitAckChunk>& chunk)
{
    if (&chunk != &m_initAckChunk) m_initAckChunk = chunk;
    if (m_cookieResends++ >= kMaxResends) return false;
    if (chunk.get() == nullptr) return true;
    Reference<ByteBuffer> cookie_buffer;
    if (chunk->get_cookie(&cookie_buffer))
    {
        m_cookieTimer.start();
        enqueue_control_chunk(Reference<Chunk>(new CookieEchoChunk(cookie_buffer)), false);
        BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending cookie echo: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
            static_cast<int>(m_peerTag));
    }
    return true;
}

bool UnicastConnection::send_cookie_ack()
{
    enqueue_control_chunk(Reference<Chunk>(new CookieAckChunk()), false);
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending cookie ack: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
        static_cast<int>(m_peerTag));
    return true;
}

bool UnicastConnection::send_heartbeat_ack(const Reference<Chunk>& chunk)
{
    (void)chunk;
    if (m_outQueue.size() == 0 && windows_empty()) enqueue_control_chunk(Reference<Chunk>(new HeartbeatAckChunk()), false);
    return true;
}

bool UnicastConnection::send_shutdown()
{
    if (m_shutdownResends++ >= kMaxResends) return false;
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending shutdown (%u/%u)", static_cast<unsigned>(m_shutdownResends), kMaxResends);
    enqueue_control_chunk(Reference<Chunk>(new ShutdownChunk()), false);
    m_shutdownTimer.start();
    return true;
}

bool UnicastConnection::send_shutdown_ack()
{
    if (m_shutdownResends++ >= kMaxResends) return false;
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending shutdown ack (%u/%u)", static_cast<unsigned>(m_shutdownResends), kMaxResends);
    enqueue_control_chunk(Reference<Chunk>(new ShutdownAckChunk()), false);
    m_shutdownTimer.start();
    return true;
}

bool UnicastConnection::send_shutdown_complete()
{
    BD_LOG(LogType::Info, "info/", "bdConnection/connections", "uc::sending shutdown complete");
    enqueue_control_chunk(Reference<Chunk>(new ShutdownCompleteChunk()), false);
    return true;
}

uint UnicastConnection::get_data_to_send(uchar* buffer, uint buffer_size)
{
    Packet packet(m_peerTag, buffer_size);
    if (m_shutdownGuard.get_elapsed_time_in_seconds() > kShutdownGuardSeconds)
    {
        close();
        return 0;
    }
    if (m_outQueue.size() == 0)
    {
        bool ok = true;
        bool tried = true;
        if (m_initTimer.get_elapsed_time_in_seconds() > kRetryTimerSeconds)
        {
            ok = send_init();
        }
        else if (m_cookieTimer.get_elapsed_time_in_seconds() > kRetryTimerSeconds)
        {
            ok = send_cookie_echo(m_initAckChunk);
        }
        else if (m_shutdownTimer.get_elapsed_time_in_seconds() > kRetryTimerSeconds)
        {
            if (m_state == UnicastConnectionStatus::ShutdownSent) ok = send_shutdown();
            else if (m_state == UnicastConnectionStatus::ShutdownReceived || m_state == UnicastConnectionStatus::ShutdownAckSent) ok = send_shutdown_ack();
            else tried = false;
        }
        else
        {
            tried = false;
        }
        if (tried && !ok) close();
    }
    while (m_outQueue.size() != 0)
    {
        const ControlChunkStore head = m_outQueue.front();
        if (head.m_lone)
        {
            // A lone chunk gets its own datagram: whatever was already collected goes back to the queue tail (as ordinary chunks).
            Reference<Chunk> pending;
            while (packet.get_next_chunk(&pending)) enqueue_control_chunk(pending, false);
            uint tag = m_peerTag;
            if (head.m_chunk->get_type() == ChunkType::InitAck) tag = static_cast<const InitAckChunk*>(head.m_chunk.get())->get_peer_tag();
            Packet lone_packet(tag, buffer_size);
            lone_packet.add_chunk(head.m_chunk);
            m_outQueue.dequeue();
            return lone_packet.serialize(buffer, buffer_size);
        }
        if (!packet.add_chunk(head.m_chunk)) break;
        m_outQueue.dequeue();
    }

    const float since_receive = m_receiveTimer.get_elapsed_time_in_seconds();
    const int state = static_cast<int>(m_state);
    if (state >= static_cast<int>(UnicastConnectionStatus::Established) && state < static_cast<int>(UnicastConnectionStatus::Established) + 4)
    {
        if (since_receive <= kReceiveTimeoutSeconds)
        {
            if (m_reliableRecvWindow != nullptr) m_reliableRecvWindow->get_data_to_send(&packet);
            if (m_reliableSendWindow != nullptr) m_reliableSendWindow->get_data_to_send(&packet);
            m_unreliableSendWindow.get_data_to_send(&packet);
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "bdConnection/connections", "bdUnicastConnection: Connection timed out.");
            close();
        }
    }
    if (m_state == UnicastConnectionStatus::ShutdownPending)
    {
        if (packet.is_empty() && windows_empty())
        {
            if (send_shutdown()) m_state = UnicastConnectionStatus::ShutdownSent;
            else close();
        }
    }
    else if (m_state == UnicastConnectionStatus::ShutdownReceived && packet.is_empty() && windows_empty())
    {
        if (send_shutdown_ack()) m_state = UnicastConnectionStatus::ShutdownAckSent;
        else close();
    }
    if (m_state == UnicastConnectionStatus::Established && packet.is_empty())
    {
        const float since_send = m_sendTimer.get_elapsed_time_in_seconds();
        if (since_send > kHeartbeatSeconds)
        {
            BD_LOG(LogType::Info, "info/", "bdConnection/connections", "Sending Heartbeat. Last send %.2fs ago.", static_cast<double>(since_send));
            packet.add_chunk(Reference<Chunk>(new HeartbeatChunk()));
        }
    }
    uint written = 0;
    if (!packet.is_empty())
    {
        written = packet.serialize(buffer, buffer_size);
        if (buffer_size < written) BD_LOG(LogType::Error, "err/", "bdConnection/connections", "buffer overflow!");
        m_sendTimer.start();
        if (written != 0)
        {
            m_stats.add_bytes_sent(written + kUdpOverhead);
            m_stats.add_packets_sent(1);
            m_stats.add_packet_size_sent(written);
        }
    }
    return written;
}
} // namespace online_demonware::bd
