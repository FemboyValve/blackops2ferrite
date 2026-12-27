#include "bd/socket/nat_trav_client_data.hpp"

namespace online_demonware::bd
{
NATTravClientData::NATTravClientData()
    : m_state(NATTravClientDataState::Initial), m_listener(nullptr), m_secondaryListener(nullptr), m_tries(0), m_throttled(false)
{
}

NATTravClientData::NATTravClientData(const Reference<CommonAddr>& local, const Reference<CommonAddr>& remote, NATTravListener* listener)
    : m_state(NATTravClientDataState::Stage1), m_local(local), m_remote(remote), m_listener(listener), m_secondaryListener(nullptr),
      m_tries(0), m_throttled(false)
{
}

void NATTravClientData::call_on_nat_addr_discovery(const Reference<CommonAddr>& remote, const Addr& real_addr)
{
    // RECOVERY FIX: the listener receives (remote, realAddr), not only itself.
    if (m_listener != nullptr) m_listener->on_nat_addr_discovery(remote, real_addr);
    if (m_secondaryListener != nullptr) m_secondaryListener->on_nat_addr_discovery(remote, real_addr);
}

void NATTravClientData::call_on_nat_addr_discovery_failed(const Reference<CommonAddr>& remote)
{
    if (m_listener != nullptr) m_listener->on_nat_addr_discovery_failed(remote);
    if (m_secondaryListener != nullptr) m_secondaryListener->on_nat_addr_discovery_failed(remote);
}
} // namespace online_demonware::bd
