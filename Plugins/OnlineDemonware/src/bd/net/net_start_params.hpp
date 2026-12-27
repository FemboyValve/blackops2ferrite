// bdNetStartParams (chunk C3a): everything NetImpl::start needs. Recomp: Engine/Demonware/bdNet/bdNet_bdNetStartParams.cpp
// (009446d0 default ctor) and bdNet_bdNet.cpp (00942f70 copy ctor, 00942ed0 operator=, which are the defaulted copy here).
//
// Defaults (retail): offline game, game port 0xc02 (3074), no socket (NetImpl creates and owns one), NAT traversal hosts
// stun.{us,eu,jp,au}.demonware.net on port 0xc02, no local addresses, NAT type Open, bind to any IP, default thread stack.
// The host names are the public Demonware NAT traversal DNS names (a protocol fact, no key material); dwNet replaces the list with the
// title's own names (see dw_net.cpp).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/get_host_by_name_config.hpp"
#include "bd/core/inet_addr.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/string.hpp"
#include "bd/core/types.hpp"
#include "bd/net/upnp_config.hpp"
#include "bd/socket/socket_router_config.hpp"

namespace online_demonware::bd
{
struct NetStartParams
{
    bool m_onlineGame;
    ushort m_gamePort;
    // Not owned by the params; NetImpl allocates one (and owns it) when this is null.
    Socket* m_socket;
    Array<String> m_natTravHosts;
    ushort m_natTravPort;
    // The addresses of the local machine (bound to / advertised in the common address). Only the first is used when m_useAnyIP is false.
    Array<InetAddr> m_localAddresses;
    // Valid (non default) value = skip the public address discovery and advertise this address.
    Addr m_overridePublicAddr;
    NATType m_overrideNATType;
    GetHostByNameConfig m_hostNameLookupConfig;
    UPnPConfig m_UPnPConfig;
    bool m_useAnyIP;
    uint m_threadStackSize;
    SocketRouterConfig m_socketRouterConfig;

    NetStartParams();
};
} // namespace online_demonware::bd
