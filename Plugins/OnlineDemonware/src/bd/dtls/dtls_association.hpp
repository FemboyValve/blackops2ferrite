// bdDTLSAssociation (chunk C2, recomp bdSocket/bdSocket_bdDTLSAssociation.cpp: 00956670 ctor, 00955280 dtor, 00954fa0 calculateSharedKey,
// 00955e20 checkCookieValidity, 00955fb0 connect, 009554c0 getAddrHandle, 00954c20 getLocalSecurityId, 00955370 getStatus, 00955570 handleCookieAck,
// 00956940 handleCookieEcho, 00955790 handleData, 00954c30 handleError, 00956830 handleInit, 00956230 handleInitAck, 00955fd0 pump, 009571e0 receiveFrom,
// 009565f0 reset, 00955cb0 sendCookieAck, 00955af0 sendCookieEcho, 00954e40 sendData, 00954d50 sendError, 00955970 sendInit, 00956390 sendInitAck,
// 00955460 sendTo, 00955160 verify, 009554f0 bdDTLSInitAck::operator=).
//
// One secure association with a peer endpoint, owned and driven by the socket router (chunk C3a): the DTLS-like handshake (INIT, INIT_ACK(signed
// stateless cookie), COOKIE_ECHO(cookie + common address + ECC public key), COOKIE_ACK(server ECC public key + security id)), then DATA packets
// protected by the 8 byte key tag and the security id XOR layer. The shared key comes from ECDH (28 bytes) + the security key from the key map
// (16 bytes), hashed with Tiger-192 (see dtls_shared_key.hpp).
//
// Dependencies on chunk C3a (headers written there): AddrHandle (get_endpoint, get_status, get_real_addr, set_real_addr), AddressMap (get_addr_handle),
// SecurityKeyMap (contains, get). The socket router calls receive_from / send_to / pump / connect / get_status.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/cypher3_des.hpp"
#include "bd/core/ecc_key.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/sequence_number.hpp"
#include "bd/core/sequence_number_store.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/dtls/dtls_cookie_echo.hpp"
#include "bd/dtls/dtls_data.hpp"
#include "bd/dtls/dtls_init.hpp"
#include "bd/dtls/dtls_init_ack.hpp"

namespace online_demonware::bd
{
class AddrHandle;
class AddressMap;
class SecurityKeyMap;

// bdDTLSStatus
enum class DTLSStatus : int
{
    Closed = 0,
    CookieWait = 1,
    CookieEchoed = 2,
    Established = 3,
};

// bdDTLSAssociationStatus (what the router reports for an address handle)
enum class DTLSAssociationStatus : int
{
    Idle = 0,
    Pending = 1,
    Connected = 2,
    Lost = 3,
};

class DTLSAssociation
{
public:
    static constexpr uint kMaxPacketSize = 0x508;
    static constexpr uint kMaxPayloadSize = 0x4f0;   // sendData refuses larger payloads with MsgSize (-6)
    static constexpr uint kMaxResends = 5;
    static constexpr int kNoData = -2;               // the "nothing to deliver" result (SocketStatus::WouldBlock)

    DTLSAssociation(Socket* socket, SecurityKeyMap* key_map, ECCKey* ecc_key, const Addr& addr, const Reference<AddrHandle>& addr_handle,
        const Reference<CommonAddr>& local_common_addr, AddressMap* addr_map, float receive_timeout);
    ~DTLSAssociation();
    DTLSAssociation(const DTLSAssociation&) = delete;
    DTLSAssociation& operator=(const DTLSAssociation&) = delete;

    // Starts the handshake as the client: sends INIT and waits for the cookie.
    void connect();
    // Timers: handle sanity, receive timeout, INIT / COOKIE_ECHO retransmission (1 s).
    void pump();
    // A datagram from `addr`. Returns the number of payload bytes written to `buffer` for a DATA packet, otherwise kNoData (-2). `buffer` may be
    // `data` itself (the router decrypts in place): the decryption only moves bytes towards the front.
    int receive_from(const Addr& addr, const void* data, uint size, Reference<AddrHandle>* addr_handle, void* buffer, uint buffer_size);
    // Sends `length` payload bytes (format: prefixLength (2) | prefix | rest) when ESTABLISHED. Returns the bytes sent, -1 or -6.
    int send_to(const Addr& addr, const void* data, uint length, const SecurityID& sec_id);
    // New random local tag, counters and sequence windows (state and keys stay).
    void reset();

    DTLSAssociationStatus get_status() const;
    Reference<AddrHandle> get_addr_handle() const { return m_addrHandle; }
    const SecurityID& get_local_security_id() const { return m_localId; }
    DTLSStatus get_state() const { return m_state; }
    ushort get_local_tag() const { return m_localTag; }
    ushort get_peer_tag() const { return m_peerTag; }
    const uchar* get_shared_key() const { return m_sharedKey; }

private:
    bool calculate_shared_key(const uchar* public_key, uint key_length, const SecurityID& sec_id);
    bool check_cookie_validity(const Addr& peer_addr, const DTLSCookieEcho& cookie_packet) const;
    bool verify(const DTLSData& data_packet);

    int handle_cookie_ack(const void* data, uint size);
    int handle_cookie_echo(const Addr& addr, const void* data, uint size);
    int handle_data(const uchar* data, uint size, Reference<AddrHandle>* addr_handle, uchar* buffer, uint buffer_size);
    int handle_error(const Addr& addr, const void* data, uint size);
    int handle_init(const Addr& addr, const void* data, uint size);
    int handle_init_ack(const Addr& addr, const void* data, uint size);

    void send_cookie_ack(const Addr& addr);
    void send_cookie_echo(const Addr& addr);
    int send_data(const Addr& addr, const void* data, uint length, const SecurityID& sec_id);
    void send_error(const Addr& addr, const SecurityID& sec_id, DTLSErrorType type);
    void send_init();
    void send_init_ack(const Addr& addr, const DTLSInit& init);

    Socket* m_socket;
    SecurityKeyMap* m_keyMap;
    ECCKey* m_ECCKey;
    Cypher3Des m_cypher;
    uchar m_sharedKey[24];
    Addr m_addr;
    Reference<AddrHandle> m_addrHandle;
    DTLSStatus m_state;
    Stopwatch m_lastReceived;
    Stopwatch m_initTimer;
    uchar m_initResends;
    Stopwatch m_cookieTimer;
    uchar m_cookieResends;
    ushort m_localTag;
    ushort m_peerTag;
    SequenceNumber m_seqNum;
    SequenceNumberStore m_incomingSeqNums;
    DTLSInitAck m_initAck;
    SecurityID m_localId;
    Reference<CommonAddr> m_localCommonAddr;
    AddressMap* m_addrMap;
    float m_receiveTimeout;
};
} // namespace online_demonware::bd
