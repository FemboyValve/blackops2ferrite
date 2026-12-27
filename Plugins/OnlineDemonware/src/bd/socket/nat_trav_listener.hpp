// bdNATTravListener (chunk C3b): callback interface of the NAT traversal client. The recomp's vtable slot 1 is
// onNATAddrDiscovery(remote, realAddr), slot 2 onNATAddrDiscoveryFailed(remote); both default to doing nothing
// (the retail base only releases the passed reference).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTravListener.cpp (00958960 ctor, 00958970 dtor, 009589b0 onNATAddrDiscovery).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"

namespace online_demonware::bd
{
class NATTravListener
{
public:
    virtual ~NATTravListener() = default;
    virtual void on_nat_addr_discovery(Reference<CommonAddr> /*remote*/, const Addr& /*real_addr*/) {}
    virtual void on_nat_addr_discovery_failed(Reference<CommonAddr> /*remote*/) {}
};
} // namespace online_demonware::bd
