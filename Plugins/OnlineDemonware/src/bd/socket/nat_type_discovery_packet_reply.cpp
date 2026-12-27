#include "bd/socket/nat_type_discovery_packet_reply.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool NATTypeDiscoveryPacketReply::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    bool ok = BytePacker::remove_basic_type(data, size, offset, new_offset, &m_type);
    if (m_type > 0x13 && m_type < 0x1e)
    {
        ok = ok && BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &m_protocolVersion);
        if (m_protocolVersion != 2)
        {
            // Version 1: one extra byte precedes the version field (retail: rewind 2, skip 1, re-read the u16).
            ok = ok && BytePacker::rewind_bytes(data, size, *new_offset, new_offset, 2) &&
                BytePacker::skip_bytes(data, size, *new_offset, new_offset, 1) &&
                BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &m_protocolVersion);
            if (m_protocolVersion != 1)
            {
                *new_offset = offset;
                return false;
            }
        }
        ok = ok && m_mappedAddr.deserialize(data, size, *new_offset, new_offset);
        if (m_protocolVersion == 1)
        {
            if (!ok)
            {
                *new_offset = offset;
                return false;
            }
            ok = BytePacker::skip_bytes(data, size, *new_offset, new_offset, 2);
        }
        if (ok && m_secAddr.deserialize(data, size, *new_offset, new_offset)) return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
