#include "bd/socket/ip_discovery_config.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void IPDiscoveryConfig::sanity_check_config()
{
    if (m_retries > 10 || m_retries < 2)
    {
        BD_LOG(LogType::Warning, "warn/", "IPDiscoveryConfig",
            "Max resends configured to %u. This is outside the normal recommended range", static_cast<uint>(m_retries));
    }
    if (m_requestTimeout > 2.0f || m_requestTimeout < 0.05f)
    {
        BD_LOG(LogType::Warning, "warn/", "IPDiscoveryConfig",
            "Send timeout configured to %f. This is outside the normal recommended range", static_cast<double>(m_requestTimeout));
    }
}
} // namespace online_demonware::bd
