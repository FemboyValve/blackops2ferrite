// bdCookieEchoChunk (chunk C2, recomp bdConnection_bdCookieEchoChunk.cpp: 009cea40 default ctor, 009ceba0 (cookieBuffer) ctor, 009cea60 dtor,
// 009ced40 deserialize, 009ceb10 getCookie, 009cec40 serialize).
//
// Wire: type 13 | flags | length (2) | cookie (length bytes). A client echoes the raw cookie bytes it got in INIT_ACK (m_cookieBuffer); a
// server parses them into m_cookie (HMAC checked) when it receives the chunk.
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/connection/cookie.hpp"
#include "bd/core/byte_buffer.hpp"

namespace online_demonware::bd
{
class CookieEchoChunk : public Chunk
{
public:
    CookieEchoChunk() : Chunk(ChunkType::CookieEcho), m_flags(0) {}
    explicit CookieEchoChunk(const Reference<ByteBuffer>& cookie_buffer) : Chunk(ChunkType::CookieEcho), m_flags(0), m_cookieBuffer(cookie_buffer) {}
    ~CookieEchoChunk() override = default;

    uchar get_flags() const { return m_flags; }
    // True when a parsed cookie exists (and hands it out).
    bool get_cookie(Reference<Cookie>* cookie) const;

    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // bdCookieEchoFlags (BD_CE_NO_FLAGS = 0)
    Reference<Cookie> m_cookie;
    Reference<ByteBuffer> m_cookieBuffer;
};
} // namespace online_demonware::bd
