// bdDTLSAssociation (recomp bdSocket_bdDTLSAssociation.cpp; the function addresses are in dtls_association.hpp).
//
// RECOVERY FIX list (every item is either kept by construction in C++ or covered by tests/c2_connection_tests.cpp):
//  * calculateSharedKey: one contiguous 0x2c byte block (28 byte ECDH secret zero padded + 16 byte security key), hashed with Tiger-192 (see
//    dtls_shared_key.cpp; the test derives the same key from two ECC key pairs).
//  * handleData: bdEndpoint::getCommonAddr() returns an AddRef'd reference through a hidden slot; retail tests it and RELEASES it. Ghidra never stored
//    it, so the release decremented a LONG 5 bytes into the received packet and corrupted hmac byte 3 (every DATA packet failed to deserialize).
//    Here the reference is a scoped Reference<CommonAddr> (the test checks the reference count is unchanged after the null check).
//  * getStatus (bad state branch) and pump: the same dropped getCommonAddr result / bdAddr by value (RAII).
//  * receiveFrom: the header type switch has all six cases (INIT, INIT_ACK, COOKIE_ECHO, COOKIE_ACK, ERROR, DATA); Ghidra had folded the getter and
//    emitted only INIT.
//  * bdDTLSInitAck copy / operator= copy the header fields and keep the derived type (m_initAck's vtag and an embedded cookie).
//  * bdSocket::sendTo takes (socket, address, buffer, length).
// Deviations: the "Shared key: %08x ..." log line of calculateSharedKey is NOT ported (key material never goes to the log); the recomp-only
// [dtlsrx] / [dtlstx] diagnostics are left out.
#include "bd/dtls/dtls_association.hpp"

#include "bd/core/h_mac_sha1.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/dtls/dtls_cookie_ack.hpp"
#include "bd/dtls/dtls_error.hpp"
#include "bd/dtls/dtls_shared_key.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_timing_win32.hpp"
#include "bd/socket/addr_handle.hpp"
#include "bd/socket/address_map.hpp"
#include "bd/socket/security_key_map.hpp"

#include <cstring>
#include <mutex>

namespace online_demonware::bd
{
namespace
{
constexpr uint kCookieKeySize = 16;
uchar g_cookieKey[kCookieKeySize]; // bdDTLSAssociation::m_cookieKey (a bdNonce<16>)
std::once_flag g_cookieKeyOnce;

void ensure_cookie_key()
{
    std::call_once(g_cookieKeyOnce, []() { TrulyRandomImpl::get_instance().get_random_ubyte8(g_cookieKey, kCookieKeySize); });
}

constexpr uint kCookieMaxAgeSeconds = 60; // 0x3c
constexpr float kRetransmitSeconds = 1.0f;
} // namespace

DTLSAssociation::DTLSAssociation(Socket* socket, SecurityKeyMap* key_map, ECCKey* ecc_key, const Addr& addr, const Reference<AddrHandle>& addr_handle,
    const Reference<CommonAddr>& local_common_addr, AddressMap* addr_map, float receive_timeout)
    : m_socket(socket), m_keyMap(key_map), m_ECCKey(ecc_key), m_addr(addr), m_addrHandle(addr_handle), m_state(DTLSStatus::Closed), m_initResends(0), m_cookieResends(0),
      m_localTag(0), m_peerTag(0), m_seqNum(-1), m_incomingSeqNums(SequenceNumber(-1)), m_localCommonAddr(local_common_addr), m_addrMap(addr_map),
      m_receiveTimeout(receive_timeout)
{
    std::memset(m_sharedKey, 0, sizeof(m_sharedKey));
    reset();
    ensure_cookie_key();
}

DTLSAssociation::~DTLSAssociation()
{
    m_ECCKey = nullptr;
    m_keyMap = nullptr;
    m_socket = nullptr;
}

void DTLSAssociation::reset()
{
    m_initResends = 0;
    m_cookieResends = 0;
    m_seqNum = SequenceNumber(0);
    m_localTag = static_cast<ushort>(TrulyRandomImpl::get_instance().get_random_uint());
    m_lastReceived.start();
    m_peerTag = 0;
    m_incomingSeqNums = SequenceNumberStore(SequenceNumber(-1));
}

void DTLSAssociation::connect()
{
    send_init();
    m_state = DTLSStatus::CookieWait;
}

DTLSAssociationStatus DTLSAssociation::get_status() const
{
    switch (m_state)
    {
    case DTLSStatus::Closed: break;
    case DTLSStatus::CookieWait:
    case DTLSStatus::CookieEchoed: return DTLSAssociationStatus::Pending;
    case DTLSStatus::Established: return DTLSAssociationStatus::Connected;
    default: BD_LOG(LogType::Error, "err/", "bdSocket/dtls", "Bad state!"); break;
    }
    return DTLSAssociationStatus::Lost;
}

bool DTLSAssociation::calculate_shared_key(const uchar* public_key, uint key_length, const SecurityID& sec_id)
{
    SecurityKey security_key;
    if (!m_keyMap->get(sec_id, &security_key))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "secid not in keymap.");
        return false;
    }
    if (!derive_dtls_shared_key(*m_ECCKey, public_key, key_length, security_key, m_sharedKey)) return false;
    m_cypher.init(m_sharedKey, kDtlsSharedKeySize);
    return true;
}

bool DTLSAssociation::check_cookie_validity(const Addr& peer_addr, const DTLSCookieEcho& cookie_packet) const
{
    const DTLSInitAck& cookie = cookie_packet.get_cookie();
    const uint now = PlatformTiming::get_lo_res_time_stamp();
    const uint age = PlatformTiming::get_lo_res_elapsed_time(cookie.get_timestamp(), now);
    if (age < kCookieMaxAgeSeconds)
    {
        if (cookie.get_peer_addr() == peer_addr)
        {
            ensure_cookie_key();
            HMacSHA1 hmac(g_cookieKey, kCookieKeySize);
            const bool verified = cookie.verify(hmac);
            if (!verified) BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "HMac Verification failed.");
            return verified;
        }
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Wrong peer address");
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Cookie expired. Age: %us", age);
    }
    return false;
}

bool DTLSAssociation::verify(const DTLSData& data_packet)
{
    if (data_packet.get_vtag() != m_localTag)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "vtag not the same as local tag.");
        return false;
    }
    const SequenceNumber last = m_incomingSeqNums.get_last_sequence_number();
    const SequenceNumber sequence(last, data_packet.get_counter(), 16);
    const SequenceStatus status = m_incomingSeqNums.check(sequence);
    if (status != SequenceStatus::ValidSmaller && status != SequenceStatus::ValidLarger)
    {
        if (status != SequenceStatus::ValidMuchLarger)
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "invalid seq num.");
            return false;
        }
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "New sequence number (%u) much larger than last (%u).", static_cast<unsigned>(sequence.get_value()),
            static_cast<unsigned>(last.get_value()));
    }
    return true;
}

// ------------------------------------------------------------------------------------------------------------------------------- receive

int DTLSAssociation::receive_from(const Addr& addr, const void* data, uint size, Reference<AddrHandle>* addr_handle, void* buffer, uint buffer_size)
{
    int result = kNoData;
    DTLSHeader header;
    uint new_offset = 0;
    if (header.deserialize(data, size, 0, &new_offset))
    {
        switch (static_cast<DTLSPacketType>(header.get_type()))
        {
        case DTLSPacketType::Init: result = handle_init(addr, data, size); break;
        case DTLSPacketType::InitAck: result = handle_init_ack(addr, data, size); break;
        case DTLSPacketType::CookieEcho: result = handle_cookie_echo(addr, data, size); break;
        case DTLSPacketType::CookieAck: result = handle_cookie_ack(data, size); break;
        case DTLSPacketType::Error: result = handle_error(addr, data, size); break;
        case DTLSPacketType::Data: result = handle_data(static_cast<const uchar*>(data), size, addr_handle, static_cast<uchar*>(buffer), buffer_size); break;
        default: result = kNoData; break;
        }
    }
    return result;
}

int DTLSAssociation::handle_init(const Addr& addr, const void* data, uint size)
{
    DTLSInit init;
    uint new_offset = 0;
    if (init.deserialize(data, size, 0, &new_offset))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling init: m_localTag: %d, init->m_initTag: %d", static_cast<int>(m_localTag),
            static_cast<int>(init.get_init_tag()));
        send_init_ack(addr, init);
        m_lastReceived.start();
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "bad init packet.");
    }
    return kNoData;
}

int DTLSAssociation::handle_init_ack(const Addr& addr, const void* data, uint size)
{
    if (m_state != DTLSStatus::CookieWait) return kNoData;
    DTLSInitAck init_ack;
    uint new_offset = 0;
    if (init_ack.deserialize(data, size, 0, &new_offset))
    {
        m_initAck = init_ack; // RECOVERY FIX: the assignment copies the header (vtag) and keeps the derived type
        if (m_initAck.get_vtag() == m_localTag)
        {
            m_peerTag = m_initAck.get_init_tag();
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling init ack: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag), static_cast<int>(m_peerTag));
            send_cookie_echo(addr);
            m_lastReceived.start();
            m_state = DTLSStatus::CookieEchoed;
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Received init ack with invalid vtag. Ignoring");
        }
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to deserialize init ack .Ignoring");
    }
    return kNoData;
}

int DTLSAssociation::handle_cookie_ack(const void* data, uint size)
{
    DTLSCookieAck ack;
    uint new_offset = 0;
    if (!ack.deserialize(data, size, 0, &new_offset))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to deserialize cookie ack. Ignoring");
        return kNoData;
    }
    if (ack.get_vtag() != m_localTag)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Received cookie ack with invalid vtag. Ignoring");
        return kNoData;
    }
    const SecurityID sec_id = ack.get_sec_id();
    switch (m_state)
    {
    case DTLSStatus::Closed:
    case DTLSStatus::CookieWait:
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "Received cookie ack when in unexpected state %u. ", static_cast<unsigned>(m_state));
        break;
    case DTLSStatus::CookieEchoed:
        if (calculate_shared_key(ack.get_ecc_key(), ECCKey::kExportedSize, sec_id))
        {
            m_lastReceived.start();
            m_state = DTLSStatus::Established;
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handled cookie ack. DTLS established.");
            // The first 8 bytes of the shared key travel in clear in every DATA packet (the key tag), so logging them reveals nothing: compare them with the host's
            // "Shared key: ..." line (a recomp host prints it) to tell a key mismatch (host drops every DATA) from a tag / sequence problem.
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "dtls: established, key tag %02x%02x%02x%02x%02x%02x%02x%02x, local tag %u, peer tag %u (DATA carries the peer tag)", m_sharedKey[0], m_sharedKey[1],
                m_sharedKey[2], m_sharedKey[3], m_sharedKey[4], m_sharedKey[5], m_sharedKey[6], m_sharedKey[7], static_cast<unsigned>(m_localTag), static_cast<unsigned>(m_peerTag));
            m_localId = sec_id;
        }
        else
        {
            char text[24];
            m_addr.to_string(text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to calculate shared key for %s ", text);
        }
        break;
    case DTLSStatus::Established:
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "Received cookie ack for already established DTLS, ignoring.");
        break;
    }
    return kNoData;
}

int DTLSAssociation::handle_error(const Addr& addr, const void* data, uint size)
{
    DTLSError error;
    uint new_offset = 0;
    if (error.deserialize(data, size, 0, &new_offset) && error.get_vtag() == m_localTag)
    {
        char text[24];
        addr.to_string(text, sizeof(text));
        if (error.get_error_type() == DTLSErrorType::BadSecurityId)
        {
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "Received bad_security_id error reset from %s. Closing the association.", text);
            m_state = DTLSStatus::Closed;
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Received unrecognized error message from %s. Ignoring.", text);
        }
    }
    return kNoData;
}

int DTLSAssociation::handle_cookie_echo(const Addr& addr, const void* data, uint size)
{
    DTLSCookieEcho echo;
    uint new_offset = 0;
    if (!echo.deserialize(data, size, 0, &new_offset)) return kNoData;
    if (!check_cookie_validity(addr, echo))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Received bad cookie. Ignoring.");
        return kNoData;
    }
    const DTLSInitAck& cookie = echo.get_cookie();
    const ushort cookie_local_tag = cookie.get_local_tag();
    const ushort cookie_peer_tag = cookie.get_peer_tag();
    const ushort cookie_local_tie_tag = cookie.get_local_tie_tag();
    const ushort cookie_peer_tie_tag = cookie.get_peer_tie_tag();
    SecurityID sec_id;
    std::memcpy(sec_id.ab, echo.get_sec_id(), 8);
    Reference<CommonAddr> remote(new CommonAddr());
    bool result = remote->deserialize(m_localCommonAddr, echo.get_ca());
    if (result)
    {
        const auto no_key_error = [&]()
        {
            send_error(addr, sec_id, DTLSErrorType::BadSecurityId);
            m_state = DTLSStatus::Closed;
        };
        const auto bind_peer = [&]()
        {
            const bool bound = m_addrMap->get_addr_handle(remote, sec_id, &m_addrHandle);
            if (bound && m_addrHandle.get() != nullptr) m_addrHandle->set_real_addr(addr);
            m_addr = addr;
            return bound;
        };
        if (m_state == DTLSStatus::Closed)
        {
            m_localTag = cookie_local_tag;
            m_peerTag = cookie_peer_tag;
            if (!m_keyMap->contains(sec_id))
            {
                BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "secID not in keymap.");
                no_key_error();
            }
            else if (!calculate_shared_key(echo.get_ecc_key(), ECCKey::kExportedSize, sec_id))
            {
                BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to generate shared secret");
                result = false;
            }
            else
            {
                result = bind_peer();
                if (result)
                {
                    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (expected): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                        static_cast<int>(m_peerTag));
                    send_cookie_ack(addr);
                    m_state = DTLSStatus::Established;
                    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "DTLS established.");
                    m_localId = sec_id;
                }
            }
        }
        else if (m_localTag == cookie_local_tag)
        {
            if (m_peerTag == cookie_peer_tag && cookie_peer_tie_tag != 0)
            {
                // case D: both tags match, a duplicate / retransmitted cookie echo
                if (!(m_localId == sec_id))
                {
                    BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls",
                        "Received cookie echo in state D, but local secID doesn't match the cookie one. This connection is unlikely to work.");
                }
                m_state = DTLSStatus::Established;
                BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (D): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                    static_cast<int>(m_peerTag));
                send_cookie_ack(addr);
                result = true;
                m_localId = sec_id;
            }
            else
            {
                // case B: same local tag, new / unknown peer tag
                if (m_addrHandle.get() != nullptr && static_cast<int>(m_addrHandle->get_status()) != 3)
                {
                    BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Invalid addr handle!");
                }
                m_peerTag = cookie_peer_tag;
                BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (B): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                    static_cast<int>(m_peerTag));
                if (!m_keyMap->contains(sec_id))
                {
                    BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "secID not in keymap.");
                    no_key_error();
                }
                else if (!calculate_shared_key(echo.get_ecc_key(), ECCKey::kExportedSize, sec_id))
                {
                    BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to generate shared secret.");
                    result = false;
                }
                else
                {
                    bind_peer();
                    send_cookie_ack(addr);
                    m_state = DTLSStatus::Established;
                    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "DTLS established.");
                    m_localId = sec_id;
                    result = true;
                }
            }
        }
        else if (m_peerTag != cookie_peer_tag && m_localTag == cookie_local_tie_tag && m_peerTag == cookie_peer_tie_tag)
        {
            // case A: the peer restarted (its tie tags are our current tags)
            if (!m_keyMap->contains(sec_id))
            {
                m_localTag = cookie_local_tag;
                m_peerTag = cookie_peer_tag;
                BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "secID not in keymap.");
                no_key_error();
            }
            else if (!calculate_shared_key(echo.get_ecc_key(), ECCKey::kExportedSize, sec_id))
            {
                BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to generate shared secret");
                result = false;
            }
            else
            {
                reset();
                m_localTag = cookie_local_tag;
                m_peerTag = cookie_peer_tag;
                bind_peer();
                send_cookie_ack(addr);
                BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (A): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                    static_cast<int>(m_peerTag));
                m_state = DTLSStatus::Established;
                BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "DTLS established.");
                result = true;
                m_localId = sec_id;
            }
        }
        else if (m_peerTag == cookie_peer_tag)
        {
            // case C: stale echo of the same peer incarnation
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (C): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                static_cast<int>(m_peerTag));
        }
        else
        {
            // case E: unrelated tags
            BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "handling cookie echo (E): m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag),
                static_cast<int>(m_peerTag));
            result = true;
        }
    }
    if (result) m_lastReceived.start();
    return kNoData;
}

int DTLSAssociation::handle_data(const uchar* data, uint size, Reference<AddrHandle>* addr_handle, uchar* buffer, uint buffer_size)
{
    if (m_state != DTLSStatus::Established) return kNoData;
    // RECOVERY FIX (retail sub_A0C950): the common address returned by the endpoint is an owned reference that retail releases right after the null
    // test; a scoped Reference does exactly that (the recomp released a stack garbage pointer into the packet bytes).
    bool has_common_addr = false;
    SecurityID sec_id;
    if (m_addrHandle.get() != nullptr)
    {
        const Reference<CommonAddr> common_addr = m_addrHandle->get_endpoint().get_common_addr();
        has_common_addr = common_addr.get() != nullptr;
        sec_id = m_addrHandle->get_endpoint().get_security_id();
    }
    if (!has_common_addr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Receiving data before m_addrHandle is set!!");
        return kNoData;
    }
    DTLSData data_packet;
    uint new_offset = 0;
    uint out_size = 0;
    const SequenceNumber last = m_incomingSeqNums.get_last_sequence_number();
    if (!data_packet.deserialize(data, size, 0, &new_offset, &last, m_sharedKey, buffer, buffer_size, &out_size, &m_cypher, sec_id))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Received data but deserialization failed!!");
        return kNoData;
    }
    if (!verify(data_packet)) return kNoData;
    // Retail also overwrote the caller's address with m_addr; the router passes the datagram's source (const) which is equal for an established
    // association (try_decrypt_packet matches handle.real_addr == source), so only the handle is handed back.
    *addr_handle = m_addrHandle;
    m_lastReceived.start();
    return static_cast<int>(out_size);
}

// ---------------------------------------------------------------------------------------------------------------------------------- send

int DTLSAssociation::send_to(const Addr& addr, const void* data, uint length, const SecurityID& sec_id)
{
    const int state = static_cast<int>(m_state);
    if (state >= 0)
    {
        if (state < 3)
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "not connected. Cannot send.");
        }
        else if (m_state == DTLSStatus::Established)
        {
            return send_data(addr, data, length, sec_id);
        }
    }
    return -1;
}

int DTLSAssociation::send_data(const Addr& addr, const void* data, uint length, const SecurityID& sec_id)
{
    if (length >= kMaxPayloadSize) return static_cast<int>(SocketStatus::MsgSize);
    uchar buffer[kMaxPacketSize];
    m_seqNum++;
    DTLSData packet(m_peerTag, static_cast<ushort>(m_seqNum.get_value()));
    uint new_offset = 0;
    if (!packet.serialize(buffer, kMaxPacketSize, 0, &new_offset, &m_seqNum, m_sharedKey, static_cast<const uchar*>(data), length, &m_cypher, sec_id))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Packet creation failed.");
        return -1;
    }
    return m_socket->send_to(addr, buffer, new_offset);
}

void DTLSAssociation::send_init()
{
    if (m_initResends++ > kMaxResends)
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending init: too many retries, closing");
        m_state = DTLSStatus::Closed;
        return;
    }
    const SecurityID sec_id = m_addrHandle->get_endpoint().get_security_id();
    const DTLSInit init(m_localTag, sec_id);
    uchar buffer[kMaxPacketSize];
    uint length = 0;
    init.serialize(buffer, kMaxPacketSize, 0, &length);
    m_socket->send_to(m_addr, buffer, length);
    m_initTimer.start();
    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending init: m_localTag: %d", static_cast<int>(m_localTag));
}

void DTLSAssociation::send_init_ack(const Addr& addr, const DTLSInit& init)
{
    const ushort vtag = init.get_init_tag();
    ushort init_tag = 0;
    ushort local_tie_tag = 0;
    ushort peer_tie_tag = 0;
    switch (m_state)
    {
    case DTLSStatus::Closed:
        init_tag = m_localTag;
        m_peerTag = vtag;
        break;
    case DTLSStatus::CookieEchoed:
        peer_tie_tag = m_peerTag;
        local_tie_tag = m_localTag;
        init_tag = m_localTag;
        break;
    case DTLSStatus::CookieWait: init_tag = m_localTag; break;
    case DTLSStatus::Established:
        init_tag = static_cast<ushort>(TrulyRandomImpl::get_instance().get_random_uint());
        local_tie_tag = m_localTag;
        peer_tie_tag = m_peerTag;
        break;
    default: return;
    }
    DTLSInitAck init_ack(vtag, init_tag, init_tag, vtag, local_tie_tag, peer_tie_tag, PlatformTiming::get_lo_res_time_stamp(), addr, init.get_sec_id());
    ensure_cookie_key();
    HMacSHA1 hmac(g_cookieKey, kCookieKeySize);
    init_ack.sign(hmac);
    uchar buffer[kMaxPacketSize];
    uint length = 0;
    init_ack.serialize(buffer, kMaxPacketSize, 0, &length);
    const int sent = m_socket->send_to(addr, buffer, length);
    if (sent < 0 || static_cast<uint>(sent) != length) BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "problem with socket?");
    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending init ack: m_localTag/localTag/m_peerTag: %d/%d/%d", static_cast<int>(m_localTag),
        static_cast<int>(init_tag), static_cast<int>(m_peerTag));
}

void DTLSAssociation::send_cookie_echo(const Addr& addr)
{
    if (m_cookieResends++ > kMaxResends)
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending cookie echo: too many retries, closing");
        m_state = DTLSStatus::Closed;
        return;
    }
    const DTLSCookieEcho echo(m_peerTag, m_initAck, m_localCommonAddr, m_ECCKey);
    uchar buffer[kMaxPacketSize];
    uint length = 0;
    echo.serialize(buffer, kMaxPacketSize, 0, &length);
    const int sent = m_socket->send_to(addr, buffer, length);
    if (sent < 0)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/dtls", "Failed to send cookie echo");
    }
    else
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending cookie echo: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag), static_cast<int>(m_peerTag));
        m_state = DTLSStatus::CookieEchoed;
    }
    m_cookieTimer.start();
}

void DTLSAssociation::send_cookie_ack(const Addr& addr)
{
    uchar public_key[ECCKey::kExportedSize] = {};
    uint key_length = ECCKey::kExportedSize;
    if (!m_ECCKey->export_key(public_key, &key_length) || key_length != ECCKey::kExportedSize)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "problem with dh key");
    }
    const SecurityID sec_id = m_addrHandle->get_endpoint().get_security_id();
    const DTLSCookieAck ack(m_peerTag, public_key, sec_id);
    uchar buffer[kMaxPacketSize];
    uint length = 0;
    ack.serialize(buffer, kMaxPacketSize, 0, &length);
    m_socket->send_to(addr, buffer, length);
    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending cookie ack: m_localTag/m_peerTag: %d/%d", static_cast<int>(m_localTag), static_cast<int>(m_peerTag));
}

void DTLSAssociation::send_error(const Addr& addr, const SecurityID& sec_id, DTLSErrorType type)
{
    const DTLSError error(m_peerTag, type, sec_id);
    uchar buffer[kMaxPacketSize];
    uint length = 0;
    error.serialize(buffer, kMaxPacketSize, 0, &length);
    m_socket->send_to(addr, buffer, length);
    BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "sending error: etype: %d", static_cast<int>(type));
}

void DTLSAssociation::pump()
{
    if (m_addrHandle.get() != nullptr)
    {
        const char* message = nullptr;
        LogType type = LogType::Warning;
        char text[24];
        switch (static_cast<int>(m_addrHandle->get_status()))
        {
        case 0: // not constructed
            m_addrHandle->get_real_addr().to_string(text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Address not constructed (%s). Shouldn't be here. Closing.", text);
            m_state = DTLSStatus::Closed;
            break;
        case 1: // not resolved
            m_addrHandle->get_real_addr().to_string(text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Address not resolved (%s). Shouldn't be here. Closing.", text);
            m_state = DTLSStatus::Closed;
            break;
        case 2: message = "Address error."; break;
        case 4:
            message = "Address unregistered. Closing DTLS.";
            type = LogType::Info;
            break;
        default: break; // resolved
        }
        if (message != nullptr)
        {
            BD_LOG(type, type == LogType::Info ? "info/" : "warn/", "bdSocket/dtls", "%s", message);
            m_state = DTLSStatus::Closed;
        }
    }
    if (m_lastReceived.get_elapsed_time_in_seconds() <= m_receiveTimeout)
    {
        if (m_state == DTLSStatus::CookieWait)
        {
            if (m_initTimer.get_elapsed_time_in_seconds() > kRetransmitSeconds) send_init();
        }
        else if (m_state == DTLSStatus::CookieEchoed && m_cookieTimer.get_elapsed_time_in_seconds() > kRetransmitSeconds)
        {
            send_cookie_echo(m_addr);
        }
    }
    else
    {
        char text[24];
        if (m_addrHandle.get() != nullptr) m_addrHandle->get_real_addr().to_string(text, sizeof(text));
        else text[0] = '\0';
        BD_LOG(LogType::Info, "info/", "bdSocket/dtls", "DTLS receive timeout. Closing connection to %s", text);
        m_state = DTLSStatus::Closed;
    }
}
} // namespace online_demonware::bd
