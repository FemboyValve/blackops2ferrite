// bdTeamMember (chunk C5b; recomp bdLobby/bdLobby_bdTeamMember.cpp: 0093bb10 ctor, 0093bb80 deserialize). Header only.
// Wire (typed): u64 teamID (retail ignores the result of this first read, kept), u64 userID, string userName (0x40), bool isOnline, u8 status.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TeamMember : public TaskResult
{
public:
    TeamMember() { m_userName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        buffer->read_uint64(&m_teamID); // retail discards the result of this read
        return buffer->read_uint64(&m_userID) && buffer->read_string(m_userName, sizeof(m_userName)) && buffer->read_bool(&m_isOnline) &&
               buffer->read_ubyte8(&m_status);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TeamMember)); }

    ulong64 m_teamID = 0;
    ulong64 m_userID = 0;
    char m_userName[64];
    bool m_isOnline = false;
    uchar m_status = 0;
};
} // namespace online_demonware::bd
