// bdConnectionStoreConfig (chunk C2, recomp bdConnection_bdConnectionStoreConfig.cpp: 009c7e80 ctor, 009c7ea0 reset).
// Defaults: m_maxShutdownDuration = 5.0 (0x40a00000), m_maxReceiveIterations = 100, m_maxFlushIterations = 5.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class ConnectionStoreConfig
{
public:
    ConnectionStoreConfig() { reset(); }
    void reset()
    {
        m_maxShutdownDuration = 5.0f;
        m_maxReceiveIterations = 100;
        m_maxFlushIterations = 5;
    }

    float m_maxShutdownDuration;
    uint m_maxReceiveIterations;
    uint m_maxFlushIterations;
};
} // namespace online_demonware::bd
