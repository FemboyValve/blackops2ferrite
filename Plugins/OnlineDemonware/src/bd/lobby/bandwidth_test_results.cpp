// bdBandwidthTestResults. Recomp: bdLobby/bdLobby_bdBandwidthTestResults.cpp. No task is started here.
#include "bd/lobby/bandwidth_test_results.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool BandwidthTestResults::deserialize(Reference<ByteBuffer> buffer)
{
    return buffer->read(&m_bytesReceived, 4) && buffer->read(&m_receivePeriodMs, 4) && buffer->read(&m_avgSeqNumber, 4) &&
           buffer->read(&m_minSeqNumber, 4) && buffer->read(&m_maxSeqNumber, 4);
}

bool BandwidthTestResults::serialize(uchar* buffer, uint buffer_size) const
{
    uint offset = 0;
    return BytePacker::append_buffer(buffer, buffer_size, 0, &offset, &m_bytesReceived, 4) &&
           BytePacker::append_buffer(buffer, buffer_size, offset, &offset, &m_receivePeriodMs, 4) &&
           BytePacker::append_buffer(buffer, buffer_size, offset, &offset, &m_avgSeqNumber, 4) &&
           BytePacker::append_buffer(buffer, buffer_size, offset, &offset, &m_minSeqNumber, 4) &&
           BytePacker::append_buffer(buffer, buffer_size, offset, &offset, &m_maxSeqNumber, 4);
}

float BandwidthTestResults::get_bandwidth() const
{
    uint period = m_receivePeriodMs;
    if (period < 2) period = 1;
    const float bits = static_cast<float>(static_cast<uint>(m_bytesReceived * 8u));
    const float seconds = static_cast<float>(period) / 1000.0f;
    return (bits / seconds) * 0.0009765625f;
}
} // namespace online_demonware::bd
