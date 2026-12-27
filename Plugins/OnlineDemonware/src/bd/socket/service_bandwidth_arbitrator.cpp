// bdServiceBandwidthArbitrator (recomp Engine/Demonware/bdSocket/bdSocket_bdServiceBandwidthArbitrator.cpp: 00958a00 addSliceQuota).
#include "bd/socket/service_bandwidth_arbitrator.hpp"

namespace online_demonware::bd
{
void ServiceBandwidthArbitrator::add_slice_quota(uint bytes)
{
    // Retail divides the signed balance by the slice size (signed division); a zero slice is not a valid call.
    if (bytes != 0 && m_allowedSend / static_cast<int>(bytes) < 2)
    {
        if (m_allowedSend < 1 || m_sentThisSlice) m_allowedSend += static_cast<int>(bytes);
    }
    m_sentThisSlice = false;
}
} // namespace online_demonware::bd
