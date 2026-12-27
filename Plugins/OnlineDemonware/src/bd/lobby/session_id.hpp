// bdSessionID (chunk C5a; recomp bdLobby/bdLobby_bdSessionID.cpp: 009295f0 ctor, 00929650 copy ctor, 009296e0 deserialize, 009296c0 serialize). Header only.
// The 8 byte id of a matchmaking session (the matchmaking server's session credentials): one typed blob of 8 bytes. Retail zeroes the id in the
// constructor (the embedded bdSecurityID's own default of 0x01 bytes is overwritten). Allowlist: no task of its own (it is the result / parameter of
// the matchmaking tasks, see match_making.hpp; RemoteTaskDispatcher rows in rules_lobby_services.inc).
#pragma once

#include "bd/core/security_id.hpp"
#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class SessionID : public TaskResult
{
public:
    SessionID() { std::memset(m_sessionID.ab, 0, sizeof(m_sessionID.ab)); }
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        uint length = 8;
        return buffer->read_blob(m_sessionID.ab, &length);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(SessionID)); }
    void serialize(ByteBuffer* buffer) const { buffer->write_blob(m_sessionID.ab, 8); }

    SecurityID m_sessionID;
};
} // namespace online_demonware::bd
