// bdServiceBandwidthArbitrator (chunk C3a): per-slice byte quota shared by the NAT traversal client and the QoS prober so that service
// traffic does not flood the socket. Recomp: Engine/Demonware/bdSocket/bdSocket_bdServiceBandwidthArbitrator.cpp
// (009589e0 ctor, 009589f0 reset, 00958a00 addSliceQuota, 00958a40 allowedSend, 00958a50 send).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class ServiceBandwidthArbitrator
{
public:
    ServiceBandwidthArbitrator() : m_allowedSend(0), m_sentThisSlice(false) {}
    void reset()
    {
        m_allowedSend = 0;
        m_sentThisSlice = false;
    }
    // Retail logic (kept): the quota only grows while less than two slices are banked (allowed / bytes < 2), and an unused slice with a
    // positive balance does not grow it again. The "sent this slice" flag is always cleared.
    void add_slice_quota(uint bytes);
    bool allowed_send(uint /*bytes*/) const { return m_allowedSend > 0; }
    void send(uint bytes)
    {
        m_allowedSend -= static_cast<int>(bytes);
        m_sentThisSlice = true;
    }
    int get_allowed_send() const { return m_allowedSend; }

private:
    int m_allowedSend;
    bool m_sentThisSlice;
};
} // namespace online_demonware::bd
