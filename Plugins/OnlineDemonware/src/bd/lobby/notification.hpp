// bdNotification (chunk C4; recomp bdLobby/bdLobby_bdNotification.cpp: 00929f70 ctor, 00929f90 dtor, 00929fe0 deserialize, 00929fa0 sizeOf
// (0xf0 on x86; sizeof here)). Header only. Wire (typed): u32 type, u32 timeStamp, u64 id, u64 sourceUser + name(0x40), u64 affectedUser +
// name(0x40), u64 teamID + name(0x40).
// Deviation: retail evaluated the three groups independently (a failed early read did not fail the result); this version fails on the first
// failed read.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class Notification : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint32(&m_type) && buffer->read_uint32(&m_timeStamp) && buffer->read_uint64(&m_ID) &&
               buffer->read_uint64(&m_sourceUser) && buffer->read_string(m_sourceUserName, sizeof(m_sourceUserName)) &&
               buffer->read_uint64(&m_affectedUser) && buffer->read_string(m_affectedUserName, sizeof(m_affectedUserName)) &&
               buffer->read_uint64(&m_teamID) && buffer->read_string(m_teamName, sizeof(m_teamName));
    }
    uint size_of() const override { return static_cast<uint>(sizeof(Notification)); }

    uint m_type = 0;
    uint m_timeStamp = 0;
    ulong64 m_ID = 0;
    ulong64 m_sourceUser = 0;
    char m_sourceUserName[0x40] = {};
    ulong64 m_affectedUser = 0;
    char m_affectedUserName[0x40] = {};
    ulong64 m_teamID = 0;
    char m_teamName[0x40] = {};
};
} // namespace online_demonware::bd
