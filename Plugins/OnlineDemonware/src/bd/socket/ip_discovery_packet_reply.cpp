#include "bd/socket/ip_discovery_packet_reply.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool IPDiscoveryPacketReply::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (data == nullptr) return false;

    uint cursor = offset;
    if (!BytePacker::remove_basic_type(data, size, cursor, &cursor, &m_type) || m_type < 0x1e || m_type > 0x27 ||
        !BytePacker::remove_basic_type(data, size, cursor, &cursor, &m_protocolVersion))
    {
        return false;
    }
    if (m_protocolVersion != 2)
    {
        // Version 1 has one extra byte before the version field: step back over the 2 version bytes and skip 1.
        if (!BytePacker::rewind_bytes(data, size, cursor, &cursor, 1) ||
            !BytePacker::remove_basic_type(data, size, cursor, &cursor, &m_protocolVersion) || m_protocolVersion != 1)
        {
            return false;
        }
    }
    if (!m_addr.deserialize(data, size, cursor, &cursor)) return false;
    if (m_protocolVersion == 1 && !BytePacker::skip_bytes(data, size, cursor, &cursor, 2)) return false;
    *new_offset = cursor;
    return true;
}
} // namespace online_demonware::bd
