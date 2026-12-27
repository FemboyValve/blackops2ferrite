// LeaderboardFileShareRow (chunk C5b; recomp Misc/LeaderBoardInfo.cpp: 00536dd0 deserialize, 00536e70 sizeOf (0xd0 on x86)). Header only. Not a Demonware
// class: the title's leaderboard row of the file share (a bdStatsInfo, chunk C5a, plus one value per leaderboard column).
//
// deserialize (recomp literal): StatsInfo::deserialize, u64 entityID, string entityName (0x41), then `column count` x u32 (the count is the title's
// current leaderboard width, a process global in the recomp = column_count()). The retail result is the result of the LAST read only (the results
// of the earlier reads are discarded), which is kept.
#pragma once

#include "bd/lobby/stats_info.hpp"

namespace online_demonware::bd
{
class LeaderboardFileShareRow : public StatsInfo
{
public:
    static constexpr uint kMaxColumns = 4;

    // LeaderboardFileShareRow::m_columnCount (a static of the recomp, set by the title for the leaderboard being read); clamped to kMaxColumns.
    static uint column_count() { return s_columnCount; }
    static void set_column_count(uint count) { s_columnCount = count < kMaxColumns ? count : kMaxColumns; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        StatsInfo::deserialize(buffer);
        buffer->read_uint64(&m_entityID);
        bool ok = buffer->read_string(m_entityName, sizeof(m_entityName));
        for (uint i = 0; i < s_columnCount; ++i) ok = buffer->read_uint32(&m_columns[i]);
        return ok;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeaderboardFileShareRow)); }

    uint m_columns[kMaxColumns] = {};

private:
    static inline uint s_columnCount = 0;
};
} // namespace online_demonware::bd
