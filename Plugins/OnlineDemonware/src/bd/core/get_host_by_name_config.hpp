// bdGetHostByNameConfig (chunk C1): lookup timeout in seconds (default 10.0; the recommended range is 1.0 .. 40.0).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct GetHostByNameConfig
{
    float m_timeout;
    GetHostByNameConfig() : m_timeout(10.0f) {} // retail bits 0x41200000
    // Warns (logs) when the timeout is outside 1.0 .. 40.0 seconds (retail bits 0x42200000 = 40.0).
    void sanity_check_config() const;
};
} // namespace online_demonware::bd
