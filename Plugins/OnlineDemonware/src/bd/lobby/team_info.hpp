// bdTeamInfo (chunk C5b; recomp bdLobby/bdLobby_bdTeamInfo.cpp: 0093b380 ctor, 0093bb40 sizeOf (0x60 on x86), 0093b3e0 deserialize). Header only.
// Wire (typed): u64 teamID, string teamName (0x40), u64 ownerUserID, u8 memberStatus.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TeamInfo : public TaskResult
{
public:
    TeamInfo() { m_teamName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint64(&m_teamID) && buffer->read_string(m_teamName, sizeof(m_teamName)) && buffer->read_uint64(&m_ownerUserID) &&
               buffer->read_ubyte8(&m_memberStatus);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TeamInfo)); }

    ulong64 m_teamID = 0;
    ulong64 m_ownerUserID = 0;
    char m_teamName[64];
    uchar m_memberStatus = 0;
};
} // namespace online_demonware::bd
