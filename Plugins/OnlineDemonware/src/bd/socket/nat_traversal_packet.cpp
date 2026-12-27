#include "bd/socket/nat_traversal_packet.hpp"

#include "bd/core/byte_packer.hpp"

#include <cstring>

namespace online_demonware::bd
{
NATTraversalPacket::NATTraversalPacket(uchar type, uint ident, const Addr& addr_src, const Addr& addr_dest)
    : m_type(type), m_protocolVersion(2), m_hmac{}, m_ident(ident), m_addrSrc(addr_src), m_addrDest(addr_dest)
{
}

NATTraversalPacket::NATTraversalPacket() : m_type(0), m_protocolVersion(0), m_hmac{}, m_ident(0) {}

void NATTraversalPacket::set_hmac(const uchar* hmac, uint size)
{
    (void)size; // retail copies a fixed 10 bytes
    std::memcpy(m_hmac, hmac, kHmacSize);
}

uint NATTraversalPacket::get_size() const
{
    // Retail serializes into a null buffer once and caches the size; the layout is fixed, so measure into a scratch buffer.
    uchar scratch[64] = {};
    uint size = 0;
    serialize(scratch, sizeof(scratch), 0, &size);
    return size;
}

bool NATTraversalPacket::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (BytePacker::append_basic_type(data, size, offset, new_offset, m_type) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_protocolVersion) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_hmac, kHmacSize) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_ident) &&
        m_addrSrc.serialize(data, size, *new_offset, new_offset) && m_addrDest.serialize(data, size, *new_offset, new_offset))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool NATTraversalPacket::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    bool ok = BytePacker::remove_basic_type(data, size, offset, new_offset, &m_type) &&
        BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &m_protocolVersion);
    if (ok && m_protocolVersion > 1 && BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_hmac, kHmacSize) &&
        BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &m_ident) &&
        m_addrSrc.deserialize(data, size, *new_offset, new_offset) && m_addrDest.deserialize(data, size, *new_offset, new_offset))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
