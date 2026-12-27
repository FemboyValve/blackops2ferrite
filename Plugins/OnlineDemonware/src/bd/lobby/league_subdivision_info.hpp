// bdLeagueSubdivisionInfo (chunk C5b; recomp bdLobby/bdLobby_bdLeagueSubdivisionInfo.cpp: 00938720 ctor, 009387a0 deserialize). Header only.
// Wire (typed): u64 subdivisionID, u64 leagueID, u64 seasonID, bool isDefault, u32 createdTime, blob metadata (capacity 0x40, length in/out).
// Retail sets the metadata capacity to 0x40 before every read.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class LeagueSubdivisionInfo : public TaskResult
{
public:
    static constexpr uint kMetadataCapacity = 0x40;

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        m_metadataLength = kMetadataCapacity;
        return buffer->read_uint64(&m_subdivisionID) && buffer->read_uint64(&m_leagueID) && buffer->read_uint64(&m_seasonID) &&
               buffer->read_bool(&m_isDefault) && buffer->read_uint32(&m_createdTime) && buffer->read_blob(m_metadata, &m_metadataLength);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(LeagueSubdivisionInfo)); }

    ulong64 m_subdivisionID = 0;
    ulong64 m_leagueID = 0;
    ulong64 m_seasonID = 0;
    bool m_isDefault = false;
    uint m_createdTime = 0;
    uchar m_metadata[kMetadataCapacity] = {};
    uint m_metadataLength = 0;
};
} // namespace online_demonware::bd
