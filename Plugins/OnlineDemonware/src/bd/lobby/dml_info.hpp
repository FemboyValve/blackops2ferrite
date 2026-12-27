// bdDMLInfo / bdDMLHierarchicalInfo (chunk C5a; recomp bdLobby/bdLobby_bdDMLInfo.cpp: 00941c00 ctor, 00941c60 dtor, 00941cb0 deserialize, 00941c70 sizeOf
// 0x114; bdLobby_bdDMLHierarchicalInfo.cpp: 0093a760 ctor, 0093a790 dtor, 0093a7e0 deserialize, 0093a7a0 sizeOf 0x124). Header only.
// DMLInfo wire (typed): string countryCode (3), string country (65), string region (65), string city (129), f32 latitude, f32 longitude.
// DMLHierarchicalInfo adds u32 tier0..tier3. Both are read results of bdDML (geo location of the player).
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class DMLInfo : public TaskResult
{
public:
    DMLInfo()
    {
        std::memset(m_countryCode, 0, sizeof(m_countryCode));
        std::memset(m_country, 0, sizeof(m_country));
        std::memset(m_region, 0, sizeof(m_region));
        std::memset(m_city, 0, sizeof(m_city));
    }
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_countryCode, 3) && buffer->read_string(m_country, 0x41) && buffer->read_string(m_region, 0x41) &&
               buffer->read_string(m_city, 0x81) && buffer->read_float32(&m_latitude) && buffer->read_float32(&m_longitude);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(DMLInfo)); }

    char m_countryCode[3];
    char m_country[0x41];
    char m_region[0x41];
    char m_city[0x81];
    float m_latitude = 0.0f;
    float m_longitude = 0.0f;
};

class DMLHierarchicalInfo : public DMLInfo
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return DMLInfo::deserialize(buffer) && buffer->read_uint32(&m_tier0) && buffer->read_uint32(&m_tier1) && buffer->read_uint32(&m_tier2) &&
               buffer->read_uint32(&m_tier3);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(DMLHierarchicalInfo)); }

    uint m_tier0 = 0;
    uint m_tier1 = 0;
    uint m_tier2 = 0;
    uint m_tier3 = 0;
};
} // namespace online_demonware::bd
