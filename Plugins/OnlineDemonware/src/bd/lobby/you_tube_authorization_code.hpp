// bdYouTubeAuthorizationCode (chunk C5b; recomp bdLobby/bdLobby_bdYouTubeAuthorizationCode.cpp: 00939af0 ctor, 00939b40 sizeOf, 00939b50 deserialize).
// Header only. Wire (typed): string userCode (0x20), string verificationUrl (0x200).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class YouTubeAuthorizationCode : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_userCode, 0x20) && buffer->read_string(m_verificationUrl, 0x200);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(YouTubeAuthorizationCode)); }

    char m_userCode[33] = {};
    char m_verificationUrl[513] = {};
};
} // namespace online_demonware::bd
