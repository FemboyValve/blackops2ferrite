// bdEventLogID (chunk C5a; recomp bdLobby/bdLobby_bdEventLogID.cpp: 0092dc40 ctor, 0092dc60 dtor). Header only.
// The result row of recordEventsMixed: the server's id of a recorded event (one u64). The recomp class has no deserialize of its own (the retail slot is
// the base one); this port reads the u64 the log id is, so an array of ids can be the task result.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class EventLogID : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_eventLogID); }
    uint size_of() const override { return static_cast<uint>(sizeof(EventLogID)); }

    ulong64 m_eventLogID = 0;
};
} // namespace online_demonware::bd
