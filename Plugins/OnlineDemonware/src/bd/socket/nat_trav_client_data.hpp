// bdNATTravClientData (chunk C3b): per-target state of one NAT traversal attempt (stage, listeners, tries, timers).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTravClientData.cpp (009598b0 default ctor, 00959920 ctor(local, remote, listener),
// 00959a10 callOnNATAddrDiscovery, 00959ae0 callOnNATAddrDiscoveryFailed).
// RECOVERY FIX (kept): the listener calls pass the remote address (and the discovered address); Ghidra passed only the listener.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/socket/nat_trav_listener.hpp"

namespace online_demonware::bd
{
// bdNATTravClientDataState.
enum class NATTravClientDataState : int
{
    Initial = 0,
    Stage1 = 1,
    Stage2 = 2,
    Stage3 = 3,
};

class NATTravClientData
{
public:
    NATTravClientData();
    NATTravClientData(const Reference<CommonAddr>& local, const Reference<CommonAddr>& remote, NATTravListener* listener);

    // Calls the primary listener, then the secondary one when set.
    void call_on_nat_addr_discovery(const Reference<CommonAddr>& remote, const Addr& real_addr);
    void call_on_nat_addr_discovery_failed(const Reference<CommonAddr>& remote);

    NATTravClientDataState m_state;
    Reference<CommonAddr> m_local;
    Reference<CommonAddr> m_remote;
    NATTravListener* m_listener;
    NATTravListener* m_secondaryListener;
    uint m_tries;
    Stopwatch m_lastSent;
    bool m_throttled;
    Stopwatch m_age;
};
} // namespace online_demonware::bd
