// bdIPDiscoveryPacketReply (chunk C3b): the IP discovery reply. Wire (version 2): u8 type (0x1e..0x27), u16 version, Addr (6 bytes).
// Version 1 has one extra byte between the type and the version and two trailing bytes after the address.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdIPDiscoveryPacketReply.cpp (00959170 ctor, 00959190 deserialize).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class IPDiscoveryPacketReply
{
public:
    IPDiscoveryPacketReply() : m_type(0), m_protocolVersion(0) {}

    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

    uchar m_type;
    ushort m_protocolVersion;
    Addr m_addr;
};
} // namespace online_demonware::bd
