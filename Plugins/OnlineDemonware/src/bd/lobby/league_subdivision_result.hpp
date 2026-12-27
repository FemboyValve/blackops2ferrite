// bdLeagueSubdivisionResult (chunk C5b; recomp bdLobby/bdLobby_bdLeagueSubdivisionResult.cpp: 00938030 ctor, 009380b0 deserialize). Header only.
// Wire (typed): u64 teamID, u64 leagueID, u64 subdivisionID, blob metadata (capacity 0x40, set before each read).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueSubdivisionResult : public TaskResult
{
public:
    static constexpr uint kMetadataCapacity = 0x40;

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        m_metadataLength = kMetadataCapacity;
        return buffer->read_uint64(&m_teamID) && buffer->read_uint64(&m_leagueID) && buffer->read_uint64(&m_subdivisionID) &&
               buffer->read_blob(m_metadata, &m_metadataLength);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueSubdivisionResult)); }

    ulong64 m_teamID = 0;
    ulong64 m_leagueID = 0;
    ulong64 m_subdivisionID = 0;
    uchar m_metadata[kMetadataCapacity] = {};
    uint m_metadataLength = 0;
};
} // namespace online_demonware::bd
