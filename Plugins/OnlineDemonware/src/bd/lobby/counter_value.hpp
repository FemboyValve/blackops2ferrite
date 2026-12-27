// bdCounterValue (chunk C5b; recomp bdLobby/bdLobby_bdCounterValue.cpp: 0093b080 ctor, 0093b0a0 serialize, 0093b0d0 deserialize). Header only.
// Wire (typed): u32 counterID, i64 counterValue.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class CounterValue : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint32(&m_counterID) && buffer->read_int64(&m_counterValue); }
    uint size_of() const override { return static_cast<uint>(sizeof(CounterValue)); }
    bool serialize(ByteBuffer* buffer) const { return buffer->write_uint32(m_counterID) && buffer->write_int64(m_counterValue); }

    uint m_counterID = 0;
    longlong m_counterValue = 0;
};
} // namespace online_demonware::bd
