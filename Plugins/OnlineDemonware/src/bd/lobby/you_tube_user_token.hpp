// bdYouTubeUserToken (chunk C5b; recomp bdLobby/bdLobby_bdYouTubeUserToken.cpp: 00939bf0 ctor, 00939c70 sizeOf, 00939c80 deserialize). Header only.
// Wire (typed): string tokenType (0x81), string token (0x1001), string tokenSecret (0x401), string keyIdentifier (0x201), u32 tokenTTL, u32 expiryTime.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class YouTubeUserToken : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_tokenType, sizeof(m_tokenType)) && buffer->read_string(m_token, sizeof(m_token)) &&
               buffer->read_string(m_tokenSecret, sizeof(m_tokenSecret)) && buffer->read_string(m_keyIdentifier, sizeof(m_keyIdentifier)) &&
               buffer->read_uint32(&m_tokenTTL) && buffer->read_uint32(&m_expiryTime);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(YouTubeUserToken)); }

    char m_tokenType[129] = {};
    char m_token[4097] = {};
    char m_tokenSecret[1025] = {};
    char m_keyIdentifier[513] = {};
    uint m_tokenTTL = 0;
    uint m_expiryTime = 0;
};
} // namespace online_demonware::bd
