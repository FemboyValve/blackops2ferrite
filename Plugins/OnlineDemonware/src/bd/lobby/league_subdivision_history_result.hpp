// bdLeagueSubdivisionHistoryResult (chunk C5b; recomp bdLobby/bdLobby_bdLeagueSubdivisionHistoryResult.cpp: 009382b0 ctor, 00938310 deserialize).
// Header only. Wire (typed): u64 seasonID, u64 subdivisionID.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueSubdivisionHistoryResult : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_seasonID) && buffer->read_uint64(&m_subdivisionID); }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueSubdivisionHistoryResult)); }

    ulong64 m_seasonID = 0;
    ulong64 m_subdivisionID = 0;
};
} // namespace online_demonware::bd
