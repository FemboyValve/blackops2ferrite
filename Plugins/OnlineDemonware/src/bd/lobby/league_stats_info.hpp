// bdLeagueStatsInfo (chunk C5b; recomp bdLobby/bdLobby_bdLeagueStatsInfo.cpp: 00938490 ctor, 00938500 serialize, 009385b0 sizeOf (a
// LeaderboardRow<10> thunk, 0xa0 on x86), 009385f0 deserialize). Header only.
//
// One league leaderboard row. Wire (typed) read: u64 teamID, u64 subdivisionID, string name (0x41), u32 secondsSinceUpdate, u32 rank,
// i64 rating, 8 x i32 integers, 3 x f32 floats. The write side (stats upload, a refused write) is: u64 teamID, u64 subdivisionID, u8 writeType,
// the rating through write_uint64 (sic, retail), 8 x i32, 3 x f32.
// Defaults (retail ctor): integers 0x7fffffff, floats 0x4f000000 (2147483648.0f, the write sentinel that serialises as NaN).
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstdint>

namespace online_demonware::bd
{
class LeagueStatsInfo : public TaskResult
{
public:
    static constexpr uint kNumIntegers = 8;
    static constexpr uint kNumFloats = 3;

    LeagueStatsInfo()
    {
        for (int& value : m_integers) value = 0x7fffffff;
        for (float& value : m_floats) value = 2147483648.0f; // recovered_float32_from_bits(0x4f000000)
        m_name[0] = '\0';
    }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        bool ok = buffer->read_uint64(&m_teamID) && buffer->read_uint64(&m_subdivisionID) && buffer->read_string(m_name, sizeof(m_name)) &&
                  buffer->read_uint32(&m_secondsSinceUpdate) && buffer->read_uint32(&m_rank) && buffer->read_int64(&m_rating);
        for (uint i = 0; i < kNumIntegers; ++i) ok = ok && buffer->read_int32(&m_integers[i]);
        for (uint i = 0; i < kNumFloats; ++i) ok = ok && buffer->read_float32(&m_floats[i]);
        return ok;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueStatsInfo)); }

    bool serialize(ByteBuffer* buffer) const
    {
        bool ok = buffer->write_uint64(m_teamID) && buffer->write_uint64(m_subdivisionID) && buffer->write_ubyte8(m_writeType) &&
                  buffer->write_uint64(static_cast<ulong64>(m_rating)); // retail writeUInt64 on the rating
        for (uint i = 0; i < kNumIntegers; ++i) ok = ok && buffer->write_int32(m_integers[i]);
        for (uint i = 0; i < kNumFloats; ++i) ok = ok && buffer->write_float32(m_floats[i]);
        return ok;
    }

    ulong64 m_teamID = 0;
    ulong64 m_subdivisionID = 0;
    uchar m_writeType = 0;
    longlong m_rating = 0;
    int m_integers[kNumIntegers];
    float m_floats[kNumFloats];
    uint m_rank = 0;
    uint m_secondsSinceUpdate = 0;
    char m_name[65];
};
} // namespace online_demonware::bd
