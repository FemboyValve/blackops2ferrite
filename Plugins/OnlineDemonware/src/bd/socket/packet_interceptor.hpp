// bdPacketInterceptor (chunk C3a): hook that gets the datagrams the socket router does not handle itself. Recomp:
// Engine/Demonware/bdSocket/bdSocket_bdPacketInterceptor.cpp (009590a0 ctor, 009590b0 dtor; the class only has a vftable of two slots:
// [0] the deleting destructor, [1] acceptPacket).
//
// Contract of the router (bdSocketRouter::processPacket, `default:` arm): every datagram whose first byte is not a DTLS packet type
// (1 .. 6) is offered to the registered interceptors in registration order until one returns true. The implementations
// (NATTravClient accepts the NAT traversal packet types 10 .. 19, QoSProbe the QoS packet types 40 .. 49; chunk C3b) check the type byte
// they are passed and return false for every other value.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class PacketInterceptor
{
public:
    virtual ~PacketInterceptor() = default;
    // `data`/`size` is the whole datagram (type byte first). True when the packet was consumed.
    virtual bool accept_packet(Socket* socket, const Addr& addr, void* data, uint size, uchar type) = 0;
};
} // namespace online_demonware::bd
