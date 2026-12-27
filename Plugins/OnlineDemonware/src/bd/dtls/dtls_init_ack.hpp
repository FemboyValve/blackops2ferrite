// bdDTLSInitAck (chunk C2, recomp bdSocket_bdDTLSInitAck.cpp: 00957930 full ctor, 00957c60 default ctor, 009579e0 dtor, 00957e80 deserialize,
// 00957c10 getLocalTieTag, 00957c30 getPeerAddr, 00957c00 getPeerTag, 00957c20 getPeerTieTag, 00957c40 getSecID, 00957d10 serialize, 00957a40 sign,
// 00957b10 verify; the copy constructor 009584f0 and operator= 009554f0 live in the DTLSCookieEcho / DTLSAssociation files of the recomp).
//
// Server -> client in the DTLS handshake and, embedded unchanged, the stateless cookie of DTLSCookieEcho. Wire (38 bytes): header (type 2) |
// timestamp (4) | signature (4) | initTag (2) | localTag (2) | peerTag (2) | localTieTag (2) | peerTieTag (2) | peer address (6) | security id (8).
// The signature is the first 4 bytes of an HMAC-SHA1 (key = the association's process wide cookie key) over timestamp, initTag, localTag, peerTag,
// localTieTag, peerTieTag and the serialized peer address; the server recomputes it when the cookie comes back.
//
// RECOVERY FIX (retail t6mp 00a0c790 / 00a0eec0): the copy constructor and the assignment must copy the header fields (type, version, vtag, counter)
// and keep the DERIVED type: with a bit copy of the wrong offsets m_initAck's vtag stayed 0 ("every INIT_ACK was invalid vtag") and a cookie copied into
// a COOKIE_ECHO serialized as a bare 6 byte header. C++ copy semantics give both for free; tests/c2_connection_tests.cpp covers them.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/h_mac.hpp"
#include "bd/core/security_id.hpp"
#include "bd/dtls/dtls_header.hpp"

namespace online_demonware::bd
{
class DTLSInitAck : public DTLSHeader
{
public:
    static constexpr uint kSerializedSize = 38;

    DTLSInitAck() : m_timestamp(0), m_signature(0), m_initTag(0), m_localTag(0), m_peerTag(0), m_localTieTag(0), m_peerTieTag(0) {}
    DTLSInitAck(ushort vtag, ushort init_tag, ushort local_tag, ushort peer_tag, ushort local_tie_tag, ushort peer_tie_tag, uint timestamp, const Addr& peer_addr,
        const SecurityID& sec_id)
        : DTLSHeader(DTLSPacketType::InitAck, vtag, 0), m_timestamp(timestamp), m_signature(0), m_initTag(init_tag), m_localTag(local_tag), m_peerTag(peer_tag),
          m_localTieTag(local_tie_tag), m_peerTieTag(peer_tie_tag), m_peerAddr(peer_addr), m_secID(sec_id)
    {
    }
    DTLSInitAck(const DTLSInitAck&) = default;
    DTLSInitAck& operator=(const DTLSInitAck&) = default;
    ~DTLSInitAck() override = default;

    uint get_timestamp() const { return m_timestamp; }
    uint get_signature() const { return m_signature; }
    ushort get_init_tag() const { return m_initTag; }
    ushort get_local_tag() const { return m_localTag; }
    ushort get_peer_tag() const { return m_peerTag; }
    ushort get_local_tie_tag() const { return m_localTieTag; }
    ushort get_peer_tie_tag() const { return m_peerTieTag; }
    const Addr& get_peer_addr() const { return m_peerAddr; }
    SecurityID get_sec_id() const { return m_secID; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

    // Fills m_signature from the HMAC (a fresh HMAC object keyed with the cookie key per call).
    void sign(HMac& hmac);
    // Recomputes the signature and compares it with m_signature.
    bool verify(HMac& hmac) const;

private:
    void feed(HMac& hmac) const;

    uint m_timestamp;
    uint m_signature;
    ushort m_initTag;
    ushort m_localTag;
    ushort m_peerTag;
    ushort m_localTieTag;
    ushort m_peerTieTag;
    Addr m_peerAddr;
    SecurityID m_secID;
};
} // namespace online_demonware::bd
