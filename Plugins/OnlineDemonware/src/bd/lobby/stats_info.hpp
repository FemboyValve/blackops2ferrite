// bdStatsInfo / bdStatsInfoEx (chunk C5a; recomp bdLobby/bdLobby_bdStatsInfo.cpp: 009379a0 bdStatsInfo ctor, 009379f0 dtor, 00937b00 deserialize,
// 00937a00 serialize, 00937a50 / 00937a80 bdStatsInfoEx ctors, 00937ac0 dtor, 00937c20 bdStatsInfoEx::deserialize).
//
// StatsInfo wire (typed):  read  : u64 entityID, i64 rating, u64 rank, string entityName (64), u32 secondsSinceUpdate
//                          write : u32 leaderboardID, u64 entityID, u8 writeType, i64 rating   (stats WRITE: refused by the allowlist)
// StatsInfoEx wraps a StatsInfo for the multi-leaderboard read: u32 leaderboardID, u32 error, then (error 0) the StatsInfo row, else u64 entityID.
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
// bdWriteType (STAT_WRITE_*).
enum class StatWriteType : int
{
    Replace = 0,
    Add = 1,
    Max = 2,
    Min = 3,
    ReplaceWhenRatingIncrease = 4,
    AddWhenRatingIncrease = 5,
    MaxWhenRatingIncrease = 6,
    MinWhenRatingIncrease = 7,
};

class StatsInfo : public TaskResult
{
public:
    StatsInfo() { std::memset(m_entityName, 0, sizeof(m_entityName)); }
    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(StatsInfo)); }
    virtual void serialize(ByteBuffer* buffer) const;

    uint m_leaderboardID = 0;
    ulong64 m_entityID = 0;
    StatWriteType m_writeType = StatWriteType::Add;
    longlong m_rating = 0;
    ulong64 m_rank = 0;
    char m_entityName[0x41];
    uint m_secondsSinceUpdate = 0;
};

class StatsInfoEx : public TaskResult
{
public:
    StatsInfoEx() = default;
    explicit StatsInfoEx(StatsInfo* stats_info) : m_entityID(stats_info != nullptr ? stats_info->m_entityID : 0), m_statsInfo(stats_info) {}
    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(StatsInfoEx)); }

    uint m_leaderboardID = 0;
    uint m_error = 0;
    ulong64 m_entityID = 0;
    StatsInfo* m_statsInfo = nullptr;
};
} // namespace online_demonware::bd
