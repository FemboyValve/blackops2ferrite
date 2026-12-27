// bdUPnPConfig (chunk C3b): timeouts and mode of the UPnP port mapping client.
// Recomp: Engine/Demonware/bdNet/bdNet_bdUPnPConfig.cpp (00945ba0 ctor, 00945be0 reset, 00945c30 sanityCheckConfig).
#pragma once

#include "bd/core/inet_addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdUPnPRunMode.
enum class UPnPRunMode : int
{
    DoPortMapping = 0,
    ExternalIpOnly = 1,
};

class UPnPConfig
{
public:
    UPnPConfig() { reset(); }

    // Defaults: discovery timeout 3 s, response timeout 10 s, connect timeout 5 s, port mapping mode, 1 discovery retry, enabled,
    // any gateway.
    void reset();
    // Logs warnings for values outside the recommended ranges (discovery 0.5..12 s, response 1..40 s, connect 1..20 s, retries <= 4).
    void sanity_check_config() const;

    float m_discoveryTimeout;
    float m_responseTimeout;
    float m_connectTimeout;
    UPnPRunMode m_runMode;
    uint m_discoveryRetries;
    bool m_disabled;
    InetAddr m_gatewayAddr;
    bool m_onlyUseGateway;
};
} // namespace online_demonware::bd
