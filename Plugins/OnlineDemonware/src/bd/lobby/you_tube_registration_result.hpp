// bdYouTubeRegistrationResult (chunk C5b; recomp bdLobby/bdLobby_bdYouTubeRegistrationResult.cpp: 0093f800 ctor, 0093f860 deserialize). Header only.
// The payload of push message 0x25 (see extra_push_handler). Wire (typed): u32 result (a lobby error code; 0 = registered).
#pragma once

#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class YouTubeRegistrationResult : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        uint value = 0;
        if (!buffer->read_uint32(&value)) return false;
        m_result = static_cast<LobbyErrorCode>(value);
        return true;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(YouTubeRegistrationResult)); }

    LobbyErrorCode m_result = LobbyErrorCode::NoError;
};
} // namespace online_demonware::bd
