#include "bd/socket/nat_type_discovery_packet.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool NATTypeDiscoveryPacket::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    const uchar request = static_cast<uchar>(m_request);
    if (BytePacker::append_basic_type(data, size, offset, new_offset, m_type) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_protocolVersion) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, request))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
