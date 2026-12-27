// bdQoSReplyPacket (chunk C3b): the QoS probe reply. Wire (18 byte header + data, little endian):
//   u8 type (0x29) | u32 probe id | u64 timestamp (echo of the request's) | u8 enabled | u32 data size | data[data size].
// The receiver requires the remaining bytes after the header to equal the data size exactly. The data (at most 0x508 - header
// bytes) is the host's QoS payload (see qos_payload.hpp).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdQoSReplyPacket.cpp (00958a60 ctor, 00958af0 dtor, 00958c40 deserialize,
// 00958ac0 getElapsedTime, 00958ae0 getEnabled, 00958dc0 getHeaderSize, 00958df0 getSerializedSize, 00958b20 serialize,
// 00958e10 setData, 00958aa0 setEnabled, 00958a80 setTimestamp).
// RECOVERY FIX (kept): the 8-byte timestamp is one 64-bit value in serialize and deserialize (the split 4-byte locals made the echoed
// time garbage, so every QoS latency was the clock since boot).
#pragma once

#include "bd/core/types.hpp"

#include <vector>

namespace online_demonware::bd
{
class QoSReplyPacket
{
public:
    static constexpr uchar kType = 0x29;
    static constexpr uint kMaxPacketSize = 0x508;

    QoSReplyPacket();

    uchar get_type() const { return m_type; }
    uint get_id() const { return m_id; }
    void set_id(uint id) { m_id = id; }
    ulong64 get_timestamp() const { return m_timestamp; }
    void set_timestamp(ulong64 timestamp) { m_timestamp = timestamp; }
    bool get_enabled() const { return m_enabledMode; }
    void set_enabled(bool mode)
    {
        m_enabledMode = mode;
        m_serializedSize = 0;
    }
    const uchar* get_data() const { return m_data.empty() ? nullptr : m_data.data(); }
    uint get_data_size() const { return m_dataSize; }

    // Seconds between the (echoed) timestamp and now.
    float get_elapsed_time() const;
    // 18: the serialized size without data.
    uint get_header_size();
    // Header + data.
    uint get_serialized_size();
    // False (and a warning) when the data does not fit a packet.
    bool set_data(const uchar* data, uint data_size);

    bool serialize(void* data, uint size, uint offset, uint* new_offset);
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

    uchar m_type;
    uint m_id;
    ulong64 m_timestamp;
    bool m_enabledMode;
    std::vector<uchar> m_data;
    uint m_dataSize;
    uint m_serializedSize;
};
} // namespace online_demonware::bd
