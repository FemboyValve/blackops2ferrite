// bdGenericLeagueID (chunk C5b; recomp bdLobby/bdLobby_bdGenericLeagueID.cpp: 009383b0 ctor, 00938410 deserialize). Header only.
// One typed u64 (the team id answered by bdLeague::getTeamID).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class GenericLeagueID : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_ID); }
    uint size_of() const override { return static_cast<uint>(sizeof(GenericLeagueID)); }

    ulong64 m_ID = 0;
};
} // namespace online_demonware::bd
