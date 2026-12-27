// bdConnectionStatistics (recomp bdConnection_bdConnectionStatistics.cpp).
#include "bd/connection/connection_statistics.hpp"

namespace online_demonware::bd
{
void ConnectionStatistics::reset()
{
    m_maxRTT = 0.0f;
    m_bytesSent = 0;
    m_bytesSentPerSecond = 0;
    m_minRTT = 0.0f;
    m_lastBytesSent = 0;
    m_avgRTT = 0.0f;
    m_avgBytesSent = 0;
    m_bytesRecv = 0;
    m_avgPacketSentSize = 0;
    m_avgPacketRecvSize = 0;
    m_packetsSent = 0;
    m_packetsRecv = 0;
    m_maxPacketSizeSent = 0;
    m_maxPacketSizeRecv = 0;
    m_minPacketSizeSent = 0xffffffffu;
    m_minPacketSizeRecv = 0xffffffffu;
}

void ConnectionStatistics::add_packet_size_recv(uint bytes)
{
    if (m_maxPacketSizeRecv <= bytes) m_maxPacketSizeRecv = bytes;
    if (bytes <= m_minPacketSizeRecv) m_minPacketSizeRecv = bytes;
    if (m_avgPacketRecvSize == 0) m_avgPacketRecvSize = bytes;
    else m_avgPacketRecvSize = (m_avgPacketRecvSize + bytes) >> 1;
}

void ConnectionStatistics::add_packet_size_sent(uint bytes)
{
    if (m_maxPacketSizeSent <= bytes) m_maxPacketSizeSent = bytes;
    if (bytes <= m_minPacketSizeSent) m_minPacketSizeSent = bytes;
    if (m_avgPacketSentSize == 0) m_avgPacketSentSize = bytes;
    else m_avgPacketSentSize = (m_avgPacketSentSize + bytes) >> 1;
}

void ConnectionStatistics::set_last_rtt(float time)
{
    const float last = time;
    if (m_maxRTT == 0.0f && m_minRTT == 0.0f)
    {
        m_maxRTT = time;
        m_minRTT = time;
    }
    if (time < m_maxRTT) time = m_maxRTT;
    m_maxRTT = time;
    if (last <= m_minRTT) m_minRTT = last;
    m_avgRTT = last;
}
} // namespace online_demonware::bd
