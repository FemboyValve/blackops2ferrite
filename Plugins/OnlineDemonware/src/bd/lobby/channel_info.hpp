// bdChannelInfo (chunk C5b; recomp bdLobby/bdLobby_bdChannelInfo.cpp: 0093fca0 ctor, 0093fce0 sizeOf (0x28 on x86), 0093fd20 deserialize).
// Header only. A chat channel record of the channel push messages. Wire (typed): u64 channelID, u32 numSubscribers, u32 maxSubscribers (the other
// members stay at their defaults, retail reads nothing else).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class ChannelInfo : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint64(&m_channelID) && buffer->read_uint32(&m_numSubscribers) && buffer->read_uint32(&m_maxSubscribers);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(ChannelInfo)); }

    ulong64 m_channelID = 0;
    uint m_numSubscribers = 0;
    uint m_maxSubscribers = 0;
    ulong64 m_adminID = 0;
    bool m_isPasswordRequired = false;
    bool m_isPublicChannel = false;
    uint m_dataVersion = 0;
};
} // namespace online_demonware::bd
