// bdCookieEchoChunk (recomp bdConnection_bdCookieEchoChunk.cpp: 009ced40 deserialize, 009ceb10 getCookie, 009cec40 serialize).
//
// Deviation (provenance doc): the recomp's deserialize returned true when the embedded cookie failed its HMAC check (Ghidra folded the
// `cookie.deserialize() && lengthMismatch` into the failure test); the port returns false, so a forged cookie never reaches the
// handshake handler.
#include "bd/connection/cookie_echo_chunk.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool CookieEchoChunk::get_cookie(Reference<Cookie>* cookie) const
{
    if (m_cookie.get() != nullptr && cookie != nullptr && cookie->get() != m_cookie.get()) *cookie = m_cookie;
    return m_cookie.get() != nullptr;
}

uint CookieEchoChunk::serialize(uchar* data, uint size) const
{
    if (m_cookie.get() == nullptr && m_cookieBuffer.get() == nullptr) return 0;
    uint offset = Chunk::serialize(data, size);
    const uchar flags = m_flags;
    const bool flags_ok = BytePacker::append_buffer(data, size, offset, &offset, &flags, 1);
    if (m_cookieBuffer.get() == nullptr)
    {
        // parsed cookie: reserve the 2 byte length, write the cookie, then back-patch the length
        uint length_offset = offset;
        offset += 2;
        uchar* cookie_data = data == nullptr ? nullptr : data + offset;
        const uint cookie_size = m_cookie->serialize(cookie_data, size - offset) & 0xffff;
        offset += cookie_size;
        if (!flags_ok) return offset;
        const ushort length = static_cast<ushort>(cookie_size);
        BytePacker::append_buffer(data, size, length_offset, &length_offset, &length, 2);
        return offset;
    }
    const ushort length = static_cast<ushort>(m_cookieBuffer->get_buffer_size());
    if (!flags_ok) return offset;
    if (!BytePacker::append_buffer(data, size, offset, &offset, &length, 2)) return offset;
    BytePacker::append_buffer(data, size, offset, &offset, m_cookieBuffer->get_buffer(), length);
    return offset;
}

bool CookieEchoChunk::deserialize(const uchar* data, uint size, uint* offset)
{
    uint local = *offset;
    uchar flags = 0;
    bool ok = Chunk::deserialize(data, size, &local) && BytePacker::remove_buffer(data, size, local, &local, &flags, 1);
    m_flags = ok ? flags : 0;
    ushort length = 0;
    if (ok) ok = BytePacker::remove_buffer(data, size, local, &local, &length, 2);
    m_cookie = Reference<Cookie>(new Cookie());
    if (!ok) return false;
    const uint cookie_start = local;
    if (!m_cookie->deserialize(data, size, &local)) return false;
    if (local - cookie_start != length)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "Invalid cookie echo.");
        return false;
    }
    *offset = local;
    return true;
}
} // namespace online_demonware::bd
