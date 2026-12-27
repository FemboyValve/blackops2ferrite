// bdNATTypeDiscoveryConfig (chunk C3b): resend count and send timeout of the NAT type discovery client.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTypeDiscoveryConfig.cpp (00951530 ctor, 00951550 sanityCheckConfig).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class NATTypeDiscoveryConfig
{
public:
    NATTypeDiscoveryConfig() : m_NtdcsMaxResends(5), m_NtdcsSendTimeout(0.5f) {}

    // Logs a warning when the resend count is outside [2, 10] or the timeout outside [0.05, 2.0] seconds.
    void sanity_check_config();

    uint m_NtdcsMaxResends;
    float m_NtdcsSendTimeout;
};
} // namespace online_demonware::bd
