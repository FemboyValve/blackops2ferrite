// bdNATTypeDiscoveryPacketReply (chunk C3b): the NAT type discovery reply. Wire (version 2): u8 type (0x14..0x1d; the client
// accepts 0x15), u16 version, Addr mapped (6), Addr secondary (6). Version 1 has one extra byte before the version and two
// bytes between the two addresses.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTypeDiscoveryPacketReply.cpp (009593b0 ctor, 00959410 deserialize,
// 00959600 getType).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class NATTypeDiscoveryPacketReply
{
public:
    NATTypeDiscoveryPacketReply() : m_type(0), m_protocolVersion(0) {}

    uchar get_type() const { return m_type; }
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

    uchar m_type;
    ushort m_protocolVersion;
    Addr m_mappedAddr;
    Addr m_secAddr;
};
} // namespace online_demonware::bd
