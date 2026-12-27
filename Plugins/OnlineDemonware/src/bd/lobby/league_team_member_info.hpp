// bdLeagueTeamMemberInfo (chunk C5b; recomp bdLobby/bdLobby_bdLeagueTeamMemberInfo.cpp: 009389c0 ctor, 00938a10 sizeOf (0x4a8 on x86),
// 00938a50 deserialize). Header only.
//
// Wire (typed): u64 teamID, then two arrays: a u64 array (array type 10) of the member ids and a string array (type 0x10) of the member names.
// Both counts must be below 16 and equal; the name array count must match the id array count (retail: the second readArrayStart result is not
// checked, only the count; kept). Retail calls writeArrayEnd (not readArrayEnd) to restore the type-check flag; the port's read_array_end is the
// same call.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueTeamMemberInfo : public TaskResult
{
public:
    static constexpr uint kMaxMembers = 16;

    LeagueTeamMemberInfo()
    {
        for (ulong64& id : m_userIDs) id = 0;
        for (auto& name : m_userNames) name[0] = '\0';
    }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        uint num_ids = 0;
        bool ok = buffer->read_uint64(&m_teamID) && buffer->read_array_start(10, &num_ids) && num_ids < kMaxMembers;
        for (uint i = 0; i < num_ids && ok; ++i) ok = buffer->read_uint64(&m_userIDs[i]);
        buffer->read_array_end();
        uint num_names = 0;
        buffer->read_array_start(0x10, &num_names);
        ok = ok && num_names < kMaxMembers && num_names == num_ids;
        for (uint i = 0; i < num_names && ok; ++i) ok = buffer->read_string(m_userNames[i], sizeof(m_userNames[i]));
        buffer->read_array_end();
        m_numMembers = num_ids;
        return ok;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueTeamMemberInfo)); }

    ulong64 m_teamID = 0;
    uint m_numMembers = 0;
    ulong64 m_userIDs[kMaxMembers];
    char m_userNames[kMaxMembers][65];
};
} // namespace online_demonware::bd
