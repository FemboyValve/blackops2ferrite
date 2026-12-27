// bdKeyValuePair (chunk C4; recomp bdLobby/bdLobby_bdKeyValuePair.cpp: 0093b2b0 ctor, 0093b2e0 deserialize). Header only.
// Wire (typed): u16 index, i64 value. m_updateType defaults to 1 (the write mode used by the key archive, a C5a class).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class KeyValuePair : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint16(&m_index) && buffer->read_int64(&m_value); }
    uint size_of() const override { return static_cast<uint>(sizeof(KeyValuePair)); }

    ushort m_index = 0;
    longlong m_value = 0;
    uchar m_updateType = 1;
};
} // namespace online_demonware::bd
