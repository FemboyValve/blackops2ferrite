// bdGetHostByNameConfig (recomp bdNet/bdNet_bdGetHostByNameConfig.cpp: 00944c90 constructor (10.0f), 00944ca0 sanityCheckConfig (40.0f / 1.0f)).
#include "bd/core/get_host_by_name_config.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void GetHostByNameConfig::sanity_check_config() const
{
    if (m_timeout > 40.0f || m_timeout < 1.0f)
        BD_LOG(LogType::Warning, "warn/", "getHostByNameConfig",
            "Lookup timeout set to %f seconds. This is outside the normal recommended range", static_cast<double>(m_timeout));
}
} // namespace online_demonware::bd
