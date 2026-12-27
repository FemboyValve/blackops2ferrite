// bdConnectionStatistics (chunk C2, recomp bdConnection_bdConnectionStatistics.cpp: 009cdd80 ctor, 009cdc50 addBytesRecv, 009cdc40 addBytesSent,
// 009cdca0 addPacketSizeRecv, 009cdc60 addPacketSizeSent, 009cdcf0 addPacketsRecv, 009cdce0 addPacketsSent, 009cdc00 reset, 009cdd00 setLastRTT).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class ConnectionStatistics
{
public:
    ConnectionStatistics() { reset(); }

    void add_bytes_recv(uint bytes) { m_bytesRecv += bytes; }
    void add_bytes_sent(uint bytes) { m_bytesSent += bytes; }
    void add_packet_size_recv(uint bytes);
    void add_packet_size_sent(uint bytes);
    void add_packets_recv(uint num_packets) { m_packetsRecv += num_packets; }
    void add_packets_sent(uint num_packets) { m_packetsSent += num_packets; }
    void reset();
    void set_last_rtt(float time);

    uint get_bytes_sent() const { return m_bytesSent; }
    uint get_bytes_recv() const { return m_bytesRecv; }
    uint get_packets_sent() const { return m_packetsSent; }
    uint get_packets_recv() const { return m_packetsRecv; }
    uint get_min_packet_size_sent() const { return m_minPacketSizeSent; }
    uint get_max_packet_size_sent() const { return m_maxPacketSizeSent; }
    uint get_avg_packet_sent_size() const { return m_avgPacketSentSize; }
    uint get_min_packet_size_recv() const { return m_minPacketSizeRecv; }
    uint get_max_packet_size_recv() const { return m_maxPacketSizeRecv; }
    uint get_avg_packet_recv_size() const { return m_avgPacketRecvSize; }
    float get_max_rtt() const { return m_maxRTT; }
    float get_min_rtt() const { return m_minRTT; }
    float get_avg_rtt() const { return m_avgRTT; }

private:
    float m_maxRTT;
    uint m_bytesSent;
    uint m_bytesSentPerSecond;
    float m_minRTT;
    uint m_lastBytesSent;
    float m_avgRTT;
    uint m_avgBytesSent;
    uint m_bytesRecv;
    uint m_avgPacketSentSize;
    uint m_avgPacketRecvSize;
    uint m_packetsSent;
    uint m_packetsRecv;
    uint m_maxPacketSizeSent;
    uint m_maxPacketSizeRecv;
    uint m_minPacketSizeSent;
    uint m_minPacketSizeRecv;
};
} // namespace online_demonware::bd
