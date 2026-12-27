// bdIPDiscoveryConfig (chunk C3b): request timeout and retry count of the IP discovery client.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdIPDiscoveryConfig.cpp (009515e0 ctor, 009515f0 sanityCheckConfig).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class IPDiscoveryConfig
{
public:
    IPDiscoveryConfig() : m_requestTimeout(0.5f), m_retries(5) {}

    // Logs a warning when the retry count is outside [2, 10] or the timeout outside [0.05, 2.0] seconds.
    void sanity_check_config();

    float m_requestTimeout;
    uchar m_retries;
};
} // namespace online_demonware::bd
