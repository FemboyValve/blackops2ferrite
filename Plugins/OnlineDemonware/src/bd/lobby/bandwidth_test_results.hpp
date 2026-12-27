// bdBandwidthTestResults (chunk C5a; recomp bdLobby/bdLobby_bdBandwidthTestResults.cpp: 0093d820 ctor, 0093d980 deserialize, 0093d840 getBandwidth,
// 0093d8a0 serialize). Five raw (untyped, little endian) u32: bytesReceived, receivePeriodMs, avgSeqNumber, minSeqNumber, maxSeqNumber (20 bytes).
// getBandwidth = bytesReceived * 8 / (receivePeriodMs / 1000) / 1024 (kbit/s), with the period clamped to at least 1 ms (retail float arithmetic kept).
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct BandwidthTestResults
{
    static constexpr uint kSerializedSize = 20;

    uint m_bytesReceived = 0;
    uint m_receivePeriodMs = 1;
    uint m_avgSeqNumber = 0;
    uint m_minSeqNumber = 0;
    uint m_maxSeqNumber = 0;

    bool deserialize(Reference<ByteBuffer> buffer);
    // Writes the 20 bytes into `buffer` (`buffer_size` >= 20); false when it does not fit.
    bool serialize(uchar* buffer, uint buffer_size) const;
    float get_bandwidth() const;
};
} // namespace online_demonware::bd
