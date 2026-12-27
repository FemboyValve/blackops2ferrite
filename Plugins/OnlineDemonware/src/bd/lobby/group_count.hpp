// bdGroupCount (chunk C5a; recomp bdLobby/bdLobby_bdGroupCount.cpp: 0093a200 ctor, 0093a250 deserialize, 0093a220 serialize). Header only.
// Wire (typed): u32 groupID, u32 groupCount.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class GroupCount : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint32(&m_groupID) && buffer->read_uint32(&m_groupCount); }
    uint size_of() const override { return static_cast<uint>(sizeof(GroupCount)); }
    void serialize(ByteBuffer* buffer) const
    {
        buffer->write_uint32(m_groupID);
        buffer->write_uint32(m_groupCount);
    }

    uint m_groupID = 0;
    uint m_groupCount = 0;
};
} // namespace online_demonware::bd
