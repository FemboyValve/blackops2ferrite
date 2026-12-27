// bdTwitchUserInfo (chunk C5b; recomp bdLobby/bdLobby_bdTwitchUserInfo.cpp: 009398d0 ctor, 00939920 sizeOf, 00939960 deserialize). Header only.
// Wire (typed): string token (0x401), string username. Retail passes 0x401 as the capacity of the username too although the member holds 0x101
// bytes (a buffer overrun on a long name); the port clamps the username read to its real size.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TwitchUserInfo : public TaskResult
{
public:
    static constexpr uint kMaxTokenSize = 0x401;
    static constexpr uint kMaxUsernameSize = 0x101;

    TwitchUserInfo() { m_token[0] = '\0'; m_username[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_token, kMaxTokenSize) && buffer->read_string(m_username, kMaxUsernameSize);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TwitchUserInfo)); }

    char m_token[kMaxTokenSize] = {};
    char m_username[kMaxUsernameSize] = {};
};
} // namespace online_demonware::bd
