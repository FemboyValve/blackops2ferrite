// bdTag (chunk C5b; recomp bdLobby/bdLobby_bdTag.cpp: 00939d80 ctor, 00939db0 serialize, 00939df0 set, 00939e10 isSerializable). Header only.
//
// A file tag: two 64 bit words (primary, secondary) that the content streaming and file share services search by. Wire: two typed u64.
// The recomp class has no deserialize (the retail vtable slot is the base bdTaskResult one); the file meta data reads its tags itself. Port
// addition: deserialize() reads the same two u64 that serialize() writes, so a Tag array can be a TaskResult array.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class Tag : public TaskResult
{
public:
    Tag() = default;
    Tag(ulong64 pri_tag, ulong64 sec_tag) : m_priTag(pri_tag), m_secTag(sec_tag) {}

    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_priTag) && buffer->read_uint64(&m_secTag); }
    uint size_of() const override { return static_cast<uint>(sizeof(Tag)); }

    void serialize(ByteBuffer* buffer) const
    {
        buffer->write_uint64(m_priTag);
        buffer->write_uint64(m_secTag);
    }
    void set(ulong64 pri_tag, ulong64 sec_tag)
    {
        m_priTag = pri_tag;
        m_secTag = sec_tag;
    }
    // Retail: ((low32 & high32) of each word) != 0xffffffff, i.e. neither word is all ones (an all ones word marks an unused tag).
    bool is_serializable() const
    {
        return ((static_cast<uint>(m_priTag) & static_cast<uint>(m_priTag >> 32)) != 0xffffffffu) &&
               ((static_cast<uint>(m_secTag) & static_cast<uint>(m_secTag >> 32)) != 0xffffffffu);
    }

    ulong64 m_priTag = 0;
    ulong64 m_secTag = 0;
};
} // namespace online_demonware::bd
