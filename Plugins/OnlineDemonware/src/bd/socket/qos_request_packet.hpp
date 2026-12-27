// bdQoSRequestPacket (chunk C3b): the QoS probe request. Wire (17 bytes, little endian):
//   u8 type (0x28) | u64 timestamp (hi-res clock at send time) | u32 probe id | u32 shrunk security id.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdQoSRequestPacket.cpp (00958ec0 ctor(secid, id), 00958ef0 default ctor,
// 00958fe0 deserialize, 00958f10 getTimestamp, 00958f20 serialize).
// RECOVERY FIX (kept): the 8-byte timestamp is one 64-bit value in serialize and deserialize (Ghidra split it into two 4-byte locals
// that were not contiguous, so the echoed time came out as garbage). Covered by tests/c3b_nat_qos_tests.cpp.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class QoSRequestPacket
{
public:
    static constexpr uchar kType = 0x28;
    static constexpr uint kSerializedSize = 17;

    // Stamps the request with the current hi-res time.
    QoSRequestPacket(uint secid, uint id);
    QoSRequestPacket() : m_type(0), m_timestamp(0), m_id(0), m_secid(0) {}

    ulong64 get_timestamp() const { return m_timestamp; }
    uint get_id() const { return m_id; }
    uint get_secid() const { return m_secid; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

    uchar m_type;
    ulong64 m_timestamp;
    uint m_id;
    uint m_secid;
};
} // namespace online_demonware::bd
