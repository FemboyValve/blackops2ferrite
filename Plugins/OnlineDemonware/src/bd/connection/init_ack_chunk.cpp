// bdInitAckChunk (recomp bdConnection_bdInitAckChunk.cpp: 009ce390 deserialize, 009ce170 getCookie, 009ce2b0 serialize).
//
// Deviation: the recomp's deserialize accepted a buffer with fewer than 5 bytes left without reading it (Ghidra control flow artefact, as
// in bdInitChunk); the port returns false.
#include "bd/connection/init_ack_chunk.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool InitAckChunk::get_cookie(Reference<ByteBuffer>* cookie) const
{
    if (m_cookieBuffer.get() != nullptr && cookie != nullptr && cookie->get() != m_cookieBuffer.get()) *cookie = m_cookieBuffer;
    return m_cookieBuffer.get() != nullptr;
}

uint InitAckChunk::serialize(uchar* data, uint size) const
{
    if (m_cookie.get() == nullptr) return 0;
    uint offset = Chunk::serialize(data, size);
    const uchar flags = m_flags;
    const bool flags_ok = BytePacker::append_buffer(data, size, offset, &offset, &flags, 1);
    uint length_offset = offset;
    offset += 2; // the cookie length is back-patched
    bool ok = false;
    if (flags_ok && BytePacker::append_buffer(data, size, offset, &offset, &m_initTag, 4)) ok = true;
    uchar* cookie_data = data == nullptr ? nullptr : data + offset;
    const uint cookie_size = m_cookie->serialize(cookie_data, size - offset) & 0xffff;
    offset += cookie_size;
    if (ok)
    {
        const ushort length = static_cast<ushort>(cookie_size);
        BytePacker::append_buffer(data, size, length_offset, &length_offset, &length, 2);
    }
    return offset;
}

bool InitAckChunk::deserialize(const uchar* data, uint size, uint* offset)
{
    uint local = *offset;
    if (size - local < 5 || size < local) return false;
    uchar flags = 0;
    bool ok = Chunk::deserialize(data, size, &local) && BytePacker::remove_buffer(data, size, local, &local, &flags, 1);
    m_flags = ok ? flags : 0;
    ushort length = 0;
    uint init_tag = 0;
    ok = ok && BytePacker::remove_buffer(data, size, local, &local, &length, 2) && BytePacker::remove_buffer(data, size, local, &local, &init_tag, 4);
    if (!ok) return false;
    m_initTag = init_tag;
    Reference<ByteBuffer> buffer(new ByteBuffer(length, false));
    buffer->allocate_buffer();
    m_cookieBuffer = buffer;
    if (!BytePacker::remove_buffer(data, size, local, &local, m_cookieBuffer->get_buffer(), length)) return false;
    *offset = local;
    return true;
}
} // namespace online_demonware::bd
