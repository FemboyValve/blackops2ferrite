// bdSocketRouterConfig (chunk C3a): tunables of the socket router. Recomp: Engine/Demonware/bdSocket/bdSocket_bdSocketRouterConfig.cpp
// (009504c0 ctor, 009504e0 reset, 00950500 sanityCheckConfig). Defaults: ignore connection resets, DTLS association receive timeout
// 120.0 s (retail bits 0x42f00000), at most 10 ignored resets per receive loop, NAT simulation off.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct SocketRouterConfig
{
    bool m_ignoreConnectionReset = true;
    float m_DTLSAssociationReceiveTimeout = 120.0f;
    uint m_maxConnectionResets = 10;
    bool m_simulateNAT = false;

    SocketRouterConfig() = default;
    // Back to the constructor defaults.
    void reset();
    // Warns (logs) when a value differs from the recommended range: reset handling off, receive timeout outside 10 .. 1800 s
    // (retail bits 0x41200000 / double 0x409c200000000000 = 1800.0), maxConnectionResets 0 or above 100.
    void sanity_check_config() const;
};
} // namespace online_demonware::bd
