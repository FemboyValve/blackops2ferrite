// bdBoolResult (chunk C4; recomp bdLobby/bdLobby_bdBoolResult.cpp: 00939a00 ctor, 00939a70 deserialize, 00939a20 serialize). Header only.
// A single typed bool reply (wire: type tag + 1 byte).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class BoolResult : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_bool(&m_result); }
    uint size_of() const override { return static_cast<uint>(sizeof(BoolResult)); }
    void serialize(ByteBuffer* buffer) const { buffer->write_bool(m_result); }

    bool m_result = false;
};
} // namespace online_demonware::bd
