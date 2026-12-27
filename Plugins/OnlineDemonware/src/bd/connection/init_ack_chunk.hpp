// bdInitAckChunk (chunk C2, recomp bdConnection_bdInitAckChunk.cpp: 009ce090 default ctor, 009ce200 (initTag, cookie, windowCredit, peerTag)
// ctor, 009ce0c0 dtor, 009ce390 deserialize, 009ce170 getCookie, 009ce2b0 serialize).
//
// Wire: type 4 | flags | cookieLength (2) | initTag (4) | cookie (cookieLength bytes, the 40 byte Cookie). The client keeps the cookie as
// opaque bytes (m_cookieBuffer) and echoes them back; m_peerTag is local only (the peer's init tag, used as the packet tag of the
// stand-alone INIT_ACK packet).
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/connection/cookie.hpp"
#include "bd/core/byte_buffer.hpp"

namespace online_demonware::bd
{
class InitAckChunk : public Chunk
{
public:
    InitAckChunk() : Chunk(ChunkType::InitAck), m_initTag(0), m_flags(0), m_windowCredit(0), m_peerTag(0) {}
    InitAckChunk(uint init_tag, const Reference<Cookie>& cookie, int window_credit, uint peer_tag)
        : Chunk(ChunkType::InitAck), m_initTag(init_tag), m_flags(0), m_cookie(cookie), m_windowCredit(window_credit), m_peerTag(peer_tag)
    {
    }
    ~InitAckChunk() override = default;

    uint get_init_tag() const { return m_initTag; }
    uint get_peer_tag() const { return m_peerTag; }
    int get_window_credit() const { return m_windowCredit; }
    uchar get_flags() const { return m_flags; }
    // True when the raw cookie bytes of a received chunk exist (and hands them out).
    bool get_cookie(Reference<ByteBuffer>* cookie) const;

    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uint m_initTag;
    uchar m_flags; // bdInitAckChunkFlags (BD_IC_NO_FLAGS = 0)
    Reference<ByteBuffer> m_cookieBuffer;
    Reference<Cookie> m_cookie;
    int m_windowCredit;
    uint m_peerTag;
};
} // namespace online_demonware::bd
