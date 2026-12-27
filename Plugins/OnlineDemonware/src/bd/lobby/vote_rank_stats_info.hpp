// bdVoteRankStatsInfo (chunk C5b; recomp bdLobby/bdLobby_bdVoteRankStatsInfo.cpp: 0093bcd0 ctor, 0093bd20 sizeOf, 0093bd30 serialize, 0093bdb0 deserialize).
// Header only. A vote ranking leaderboard row: the bdStatsInfo row (StatsInfo, chunk C5a) plus
//   deserialize: u64 fileOwnerID, string fileOwnerName (0x41), u32 avgVoteValue, u32 totalVotes, u32 createTime,
//   serialize:   u64 fileOwnerID, string fileOwnerName (0x41), u32 avgVoteValue, u32 totalVotes (no createTime, retail).
#pragma once

#include "bd/lobby/stats_info.hpp"

namespace online_demonware::bd
{
class VoteRankStatsInfo : public StatsInfo
{
public:
    VoteRankStatsInfo() { m_fileOwnerName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return StatsInfo::deserialize(buffer) && buffer->read_uint64(&m_fileOwnerID) && buffer->read_string(m_fileOwnerName, sizeof(m_fileOwnerName)) &&
               buffer->read_uint32(&m_avgVoteValue) && buffer->read_uint32(&m_totalVotes) && buffer->read_uint32(&m_createTime);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(VoteRankStatsInfo)); }
    void serialize(ByteBuffer* buffer) const override
    {
        StatsInfo::serialize(buffer);
        buffer->write_uint64(m_fileOwnerID);
        buffer->write_string(m_fileOwnerName, sizeof(m_fileOwnerName));
        buffer->write_uint32(m_avgVoteValue);
        buffer->write_uint32(m_totalVotes);
    }

    ulong64 m_fileOwnerID = 0;
    char m_fileOwnerName[0x41];
    uint m_totalVotes = 0;
    uint m_avgVoteValue = 0;
    uint m_createTime = 0;
};
} // namespace online_demonware::bd
