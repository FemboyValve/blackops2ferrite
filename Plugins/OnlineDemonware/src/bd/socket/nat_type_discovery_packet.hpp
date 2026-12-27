// bdNATTypeDiscoveryPacket (chunk C3b): the NAT type discovery request. Wire: u8 type (0x14), u16 protocol version (2),
// u8 request (see NATTypeDiscoveryPacketRequest) = 4 bytes.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTypeDiscoveryPacket.cpp (009592f0 ctor, 00959310 serialize).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdNATTypeDiscoveryPacketRequest: which address the discovery server should answer from.
enum class NATTypeDiscoveryPacketRequest : int
{
    SameAddr = 0,
    DiffPort = 1,
    DiffIp = 2,
    DiffPortIp = 3,
    InvalidType = 4,
};

class NATTypeDiscoveryPacket
{
public:
    explicit NATTypeDiscoveryPacket(NATTypeDiscoveryPacketRequest request)
        : m_type(0x14), m_protocolVersion(2), m_request(request)
    {
    }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;

    uchar m_type;
    ushort m_protocolVersion;
    NATTypeDiscoveryPacketRequest m_request;
};
} // namespace online_demonware::bd
