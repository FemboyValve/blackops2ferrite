#include "bd/socket/nat_type_discovery_config.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void NATTypeDiscoveryConfig::sanity_check_config()
{
    if (m_NtdcsMaxResends > 10 || m_NtdcsMaxResends < 2)
    {
        BD_LOG(LogType::Warning, "warn/", "NATTypeDiscoveryConfig",
            "Max resends configured to %u. This is outside the normal recommended range", m_NtdcsMaxResends);
    }
    // Retail compares against 2.0f and (float)0x3fa99999a0000000 (= 0.05).
    if (m_NtdcsSendTimeout > 2.0f || m_NtdcsSendTimeout < 0.05f)
    {
        BD_LOG(LogType::Warning, "warn/", "NATTypeDiscoveryConfig",
            "Send timeout configured to %f. This is outside the normal recommended range", static_cast<double>(m_NtdcsSendTimeout));
    }
}
} // namespace online_demonware::bd
