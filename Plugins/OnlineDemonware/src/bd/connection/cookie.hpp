// bdCookie (chunk C2, recomp bdConnection_bdCookie.cpp: 009ce540 default ctor, 009ce9b0 (localTag, peerTag, localTieTag, peerTieTag) ctor,
// 009ce560 dtor, 009ce760 deserialize, 00959620 getLocalTieTag, 00954aa0 getPeerTieTag, 009ce750 getSerializedSize, 009ce5a0 serialize).
//
// The state cookie of the 4-way handshake (SCTP style). Stateless on the server: the cookie travels in INIT_ACK and returns in COOKIE_ECHO.
// Wire (kSerializedSize = 0x28 = 40 bytes): HMAC-SHA1 (20 bytes) over the rest | 4 reserved zero bytes | localTag | peerTag | peerTieTag |
// localTieTag (each 4 bytes, host order). The HMAC key is a process wide secret of 20 random bytes created by the first cookie that is
// built with the 4 tag constructor (retail: bdCookie::m_secret, bdCookie::m_secretInitialized).
#pragma once

#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Cookie : public Referencable
{
public:
    static constexpr uint kHmacSize = 0x14;
    static constexpr uint kSerializedSize = 0x28;

    Cookie() : m_localTag(0), m_peerTag(0), m_localTieTag(0), m_peerTieTag(0) {}
    Cookie(uint local_tag, uint peer_tag, uint local_tie_tag, uint peer_tie_tag);
    ~Cookie() override = default;

    uint get_local_tag() const { return m_localTag; }
    uint get_peer_tag() const { return m_peerTag; }
    uint get_local_tie_tag() const { return m_localTieTag; }
    uint get_peer_tie_tag() const { return m_peerTieTag; }

    // Writes the cookie (data == nullptr is the counting pass) and returns the number of bytes; the HMAC is filled when data != nullptr.
    uint serialize(uchar* data, uint size) const;
    uint get_serialized_size() const { return serialize(nullptr, 0); }
    // False on a short buffer, a failed HMAC check ("cookie failed HMac test.") or a failed read; *offset advances on success only.
    bool deserialize(const uchar* data, uint size, uint* offset);

private:
    uint m_localTag;
    uint m_peerTag;
    uint m_localTieTag;
    uint m_peerTieTag;
};
} // namespace online_demonware::bd
