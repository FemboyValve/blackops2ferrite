// bdChannelMember (chunk C5b; recomp bdLobby/bdLobby_bdChannelMember.cpp: 0093fb90 ctor, 0093fbc0 sizeOf (0x58 on x86), 0093fc00 deserialize).
// Header only. Wire (typed): u64 userID, string userName (0x40). The subscribed timestamp is read by the push message decoder (extra_push_handler).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class ChannelMember : public TaskResult
{
public:
    ChannelMember() { m_userName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_userID) && buffer->read_string(m_userName, sizeof(m_userName)); }
    uint size_of() const override { return static_cast<uint>(sizeof(ChannelMember)); }

    ulong64 m_userID = 0;
    char m_userName[64];
    uint m_subscribedTimestamp = 0;
};
} // namespace online_demonware::bd
