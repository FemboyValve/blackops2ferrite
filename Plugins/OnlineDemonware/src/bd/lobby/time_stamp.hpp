// bdTimeStamp (chunk C4; recomp bdLobby/bdLobby_bdTimeStamp.cpp: 0093c070 ctor, 0093c090 deserialize). Header only.
// The server time: one typed u32 (seconds since the Unix epoch).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TimeStamp : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint32(&m_timeStamp); }
    uint size_of() const override { return static_cast<uint>(sizeof(TimeStamp)); }

    uint m_timeStamp = 0;
};
} // namespace online_demonware::bd
