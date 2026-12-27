// bdIPDiscoveryPacket (chunk C3b): the IP discovery request. Wire: u8 type (0x1e), u16 protocol version (2) = 3 bytes.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdIPDiscoveryPacket.cpp (009590f0 ctor, 00959100 serialize).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class IPDiscoveryPacket
{
public:
    IPDiscoveryPacket() : m_type(0x1e), m_protocolVersion(2) {}

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;

    uchar m_type;
    ushort m_protocolVersion;
};
} // namespace online_demonware::bd
