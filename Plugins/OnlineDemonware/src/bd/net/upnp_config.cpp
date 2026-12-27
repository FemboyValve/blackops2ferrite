#include "bd/net/upnp_config.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void UPnPConfig::reset()
{
    m_discoveryTimeout = 3.0f;
    m_responseTimeout = 10.0f;
    m_connectTimeout = 5.0f;
    m_runMode = UPnPRunMode::DoPortMapping;
    m_discoveryRetries = 1;
    m_disabled = false;
    m_gatewayAddr = InetAddr();
    m_onlyUseGateway = false;
}

void UPnPConfig::sanity_check_config() const
{
    if (m_discoveryTimeout > 12.0f || m_discoveryTimeout < 0.5f)
    {
        BD_LOG(LogType::Warning, "warn/", "UPnPConfig",
            "UPnP discovery timeout set to %f seconds. This is outside the normal recommended range",
            static_cast<double>(m_discoveryTimeout));
    }
    if (m_responseTimeout > 40.0f || m_responseTimeout < 1.0f)
    {
        BD_LOG(LogType::Warning, "warn/", "UPnPConfig",
            "UPnP response timeout set to %f seconds. This is outside the normal recommended range",
            static_cast<double>(m_responseTimeout));
    }
    if (m_connectTimeout > 20.0f || m_connectTimeout < 1.0f)
    {
        BD_LOG(LogType::Warning, "warn/", "UPnPConfig",
            "UPnP response timeout set to %f seconds. This is outside the normal recommended range",
            static_cast<double>(m_connectTimeout));
    }
    if (m_runMode != UPnPRunMode::DoPortMapping && m_runMode != UPnPRunMode::ExternalIpOnly)
    {
        BD_LOG(LogType::Warning, "warn/", "UPnPConfig", "UPnP run mode misconfigured. This will cause undefined behaviour");
    }
    if (m_discoveryRetries > 4)
    {
        BD_LOG(LogType::Warning, "warn/", "UPnPConfig",
            "UPnP discovery retries set to %u . This is outside the normal recommended range", m_discoveryRetries);
    }
}
} // namespace online_demonware::bd
