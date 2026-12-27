// bdPerformanceValue (chunk C5b; recomp bdLobby/bdLobby_bdPerformanceValue.cpp: 0092df10 ctor, 0092df40 serialize, 0092dfa0 deserialize).
// Header only. Wire (typed): u64 entityID, i64 performanceValue.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class PerformanceValue : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint64(&m_entityID) && buffer->read_int64(&m_performanceValue);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(PerformanceValue)); }
    bool serialize(ByteBuffer* buffer) const { return buffer->write_uint64(m_entityID) && buffer->write_int64(m_performanceValue); }

    ulong64 m_entityID = 0;
    longlong m_performanceValue = 0;
};
} // namespace online_demonware::bd
