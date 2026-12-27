// bdTwitterUserAttribute (chunk C5b; recomp bdLobby/bdLobby_bdTwitterUserAttribute.cpp: 0093c1b0 serialize, 0093c1e0 sizeOf, 0093c1f0 deserialize).
// Header only. Wire (typed): u32 name (attribute id), string value (0x200); the value is cleared before the read.
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class TwitterUserAttribute : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        std::memset(m_value, 0, sizeof(m_value));
        return buffer->read_uint32(&m_name) && buffer->read_string(m_value, sizeof(m_value));
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TwitterUserAttribute)); }
    bool serialize(ByteBuffer* buffer) const { return buffer->write_uint32(m_name) && buffer->write_string(m_value, sizeof(m_value)); }

    uint m_name = 0;
    char m_value[0x200] = {};
};
} // namespace online_demonware::bd
