// bdSocketRouterConfig (recomp Engine/Demonware/bdSocket/bdSocket_bdSocketRouterConfig.cpp: 009504c0, 009504e0, 00950500).
#include "bd/socket/socket_router_config.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void SocketRouterConfig::reset()
{
    m_ignoreConnectionReset = true;
    m_DTLSAssociationReceiveTimeout = 120.0f;
    m_maxConnectionResets = 10;
    m_simulateNAT = false;
}

void SocketRouterConfig::sanity_check_config() const
{
    if (!m_ignoreConnectionReset)
        BD_LOG(LogType::Warning, "warn/", "socketRouterConfig", "Ignore connection reset differs from recommended setting of %s", "true");
    if (m_DTLSAssociationReceiveTimeout > 1800.0f || m_DTLSAssociationReceiveTimeout < 10.0f)
        BD_LOG(LogType::Warning, "warn/", "socketRouterConfig",
            "Receive timeout configured to %f. This is outside the normal recommended range",
            static_cast<double>(m_DTLSAssociationReceiveTimeout));
    if (m_maxConnectionResets > 100 || m_maxConnectionResets == 0)
        BD_LOG(LogType::Warning, "warn/", "socketRouterConfig",
            "Max connection resets to ignore configured to %u. This is outside the normal recommended range", m_maxConnectionResets);
}
} // namespace online_demonware::bd
