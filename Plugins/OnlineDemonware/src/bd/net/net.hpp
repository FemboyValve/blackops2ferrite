// bdNet / bdNetImpl (chunk C3a): the singleton that owns the UDP socket, the socket router, the connection store and the start-up state
// machine (bind -> UPnP -> NAT traversal server DNS -> IP discovery + NAT type discovery -> router init). Recomp: Engine/Demonware/bdNet/
// bdNet_bdNet.cpp (bdNetImpl: 009430d0 ctor, 00943180 dtor, 009424d0 dispatchAll, 009424e0 findFreePort, 009427e0 getBindAddr,
// 00942700 getLocalCommonAddr, 009426b0 getSocketRouter, 00942440 getStatus, 00943780 pump, 00942490 receiveAll, 00942450 sendAll,
// 009432f0 start, 00942a40 stop). The recomp calls the class bdNetImpl and reaches it through bdSingleton<bdNetImpl>::getInstance();
// here it is NetImpl::get_instance() (alias Net).
//
// Start-up state machine (kept): start() binds the game socket (a free port is searched upwards from m_gamePort, at most 100 tries). An
// offline game builds the common address from the local addresses and finishes at once (status Done). An online game goes Pending: it
// resolves every NAT traversal host name (GetHostByName, one at a time, collecting all addresses), runs UPnP in parallel, then talks to
// the first NAT traversal server (IPDiscoveryClient + NATTypeDiscoveryClient on the game socket) and, when both succeed, initializes the
// router with the discovered public address and NAT type. A UPnP port collision restarts the whole sequence on the next port (at most 20
// times, then once more on port 3074 with UPnP in external-IP-only mode).
//
// Decisions of the port:
//  * Not thread safe (like retail); dwNet serializes every call under its lock.
//  * The recomp-only `config.m_disabled = true` UPnP switch of the non-MSVC build (NOT RETAIL) is left out.
//
// Interfaces used from other chunks: C2 ConnectionStore (bd/connection/connection_store.hpp): init(SocketRouter*, const
// ConnectionStoreConfig&), dispatch_all(), receive_all() -> bool, flush_all() -> bool, start_shutdown(), get_status() -> ConnectionStoreStatus;
// C3b UPnP (bd/net/upnp.hpp): init(ushort port, const Array<InetAddr>*, const UPnPConfig&) -> bool, is_running(), pump(), get_state(),
// get_port_status(), start_shutdown(), get_external_addr(Addr*) -> bool.
#pragma once

#include "bd/connection/connection_store.hpp"
#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/get_host_by_name.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"
#include "bd/net/net_start_params.hpp"
#include "bd/net/upnp.hpp"
#include "bd/socket/ip_discovery_client.hpp"
#include "bd/socket/nat_type_discovery_client.hpp"
#include "bd/socket/socket_router.hpp"

namespace online_demonware::bd
{
// bdNetStatus (the signed values are retail's; the errors are negative).
enum class NetStatus : int
{
    Stopped = 0,
    Pending = 1,
    Done = 2,
    ParamsConfigError = -4,
    BindFailed = -3,
    OnlineFailed = -2,
    InitFailed = -1,
};

class NetImpl
{
public:
    // bdSingleton<bdNetImpl>::getInstance().
    static NetImpl& get_instance();

    NetImpl();
    ~NetImpl();
    NetImpl(const NetImpl&) = delete;
    NetImpl& operator=(const NetImpl&) = delete;

    // Stopped -> Pending (online) or Done (offline). False (status BindFailed / InitFailed) when the socket, the bind or the first DNS
    // lookup cannot be set up; a warning and false when not Stopped. Note (retail): a bind or parameter error AFTER the port search
    // leaves the status set and still returns true; callers read get_status().
    bool start(const NetStartParams& params);
    // Elegant shutdown of UPnP and the connection store (at most one second), then everything is torn down; status Stopped.
    void stop();
    // Advances the online start-up state machine (only while Pending and for online games).
    void pump();

    void dispatch_all();
    bool receive_all();
    bool send_all();

    NetStatus get_status() const { return m_status; }
    SocketRouter* get_socket_router() { return m_socketRouter; }
    Reference<CommonAddr> get_local_common_addr();
    ConnectionStore& get_connection_store() { return m_connectionStore; }
    const NetStartParams& get_params() const { return m_params; }
    // The NAT traversal server addresses found so far (online start-up).
    const Array<Addr>& get_nat_trav_addrs() const { return m_natTravAddrs; }

private:
    // Searches upwards from addr's port for a port that can be bound (100 tries); *addr gets the free port.
    bool find_free_port(Addr* addr);
    bool get_bind_addr(Addr* addr);
    void release_discovery_clients();
    void release_host_lookup();
    // Common address from the local addresses (at the game port), a public address and a NAT type.
    Reference<CommonAddr> make_common_addr(const Addr& public_addr, NATType nat_type) const;

    NetStartParams m_params;
    ConnectionStore m_connectionStore;
    SocketRouter* m_socketRouter;
    NetStatus m_status;
    IPDiscoveryClient* m_ipDiscClient;
    NATTypeDiscoveryClient* m_natTypeDiscClient;
    GetHostByName* m_getHostByName;
    UPnP m_UPnP;
    Array<Addr> m_natTravAddrs;
    uint m_currentNatTravAddrIndex;
    uint m_currentNatTravHostIndex;
    uint m_upnpCollisionRetryCount;
};

using Net = NetImpl;
} // namespace online_demonware::bd
