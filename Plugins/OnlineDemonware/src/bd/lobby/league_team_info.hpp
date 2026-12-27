// bdLeagueTeamInfo (chunk C5b; recomp bdLobby/bdLobby_bdLeagueTeamInfo.cpp: 00938170 ctor, 009381e0 deserialize, 0093fe30 sizeOf (0x460 on x86)).
// Header only. Wire (typed): u64 teamID, string name (0x41), blob icon (capacity 0x400, set before each read), u32 createdTime.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueTeamInfo : public TaskResult
{
public:
    static constexpr uint kIconCapacity = 0x400;

    LeagueTeamInfo() { m_name[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        m_iconLength = kIconCapacity;
        return buffer->read_uint64(&m_teamID) && buffer->read_string(m_name, sizeof(m_name)) && buffer->read_blob(m_icon, &m_iconLength) &&
               buffer->read_uint32(&m_createdTime);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueTeamInfo)); }

    ulong64 m_teamID = 0;
    uint m_createdTime = 0;
    char m_name[65];
    uchar m_icon[kIconCapacity] = {};
    uint m_iconLength = 0;
};
} // namespace online_demonware::bd
