// bdLeagueUserTeamResult (chunk C5b; recomp bdLobby/bdLobby_bdLeagueUserTeamResult.cpp: 00938880 ctor, 009388f0 deserialize). Header only.
// Wire (typed): u64 teamID, string name (0x41), blob icon (capacity 0x400, set before each read), u32 lastLoginTimestamp.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueUserTeamResult : public TaskResult
{
public:
    static constexpr uint kIconCapacity = 0x400;

    LeagueUserTeamResult() { m_name[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        m_iconLength = kIconCapacity;
        return buffer->read_uint64(&m_teamID) && buffer->read_string(m_name, sizeof(m_name)) && buffer->read_blob(m_icon, &m_iconLength) &&
               buffer->read_uint32(&m_lastLoginTimestamp);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueUserTeamResult)); }

    ulong64 m_teamID = 0;
    char m_name[65];
    uchar m_icon[kIconCapacity] = {};
    uint m_iconLength = 0;
    uint m_lastLoginTimestamp = 0;
};
} // namespace online_demonware::bd
