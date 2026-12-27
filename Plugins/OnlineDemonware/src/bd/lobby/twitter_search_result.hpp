// bdTwitterSearchResult (chunk C5b; recomp bdLobby/bdLobby_bdTwitterSearchResult.cpp: 0093c2a0 serialize, 0093c300 sizeOf, 0093c310 deserialize).
// Header only. Wire (typed): string screenName (0x400), string profileImageURL (0x230), string text (0x230), u32 createdTimestamp. The strings are
// cleared before the read (retail memset).
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class TwitterSearchResult : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        std::memset(m_screenName, 0, sizeof(m_screenName));
        std::memset(m_profileImageURL, 0, sizeof(m_profileImageURL));
        std::memset(m_text, 0, sizeof(m_text));
        return buffer->read_string(m_screenName, 0x400) && buffer->read_string(m_profileImageURL, 0x230) && buffer->read_string(m_text, 0x230) &&
               buffer->read_uint32(&m_createdTimestamp);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TwitterSearchResult)); }
    bool serialize(ByteBuffer* buffer) const
    {
        return buffer->write_string(m_screenName, 0x400) && buffer->write_string(m_profileImageURL, 0x230) && buffer->write_string(m_text, 0x230) &&
               buffer->write_uint32(m_createdTimestamp);
    }

    char m_screenName[0x400] = {};
    char m_profileImageURL[0x230] = {};
    char m_text[0x230] = {};
    uint m_createdTimestamp = 0;
};
} // namespace online_demonware::bd
