// bdAntiCheatResponses (chunk C4; recomp bdLobby/bdLobby_bdAntiCheatResponses.cpp: 0093ab80 ctor, 0093abf0 dtor, 0093aca0 addResponse,
// 0093aa90 clear, 0093aae0 serialize). The answers to a set of challenges. Wire (typed) of serialize(): u16 count, per response u64
// challengeID + i64 response, then the log message as a blob (0..0x40 bytes).
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/lobby/anti_cheat_challenge.hpp"

#include <vector>

namespace online_demonware::bd
{
class AntiCheatResponses : public Referencable
{
public:
    static constexpr uint kMaxLogMessageSize = 0x40;

    AntiCheatResponses() = default;
    ~AntiCheatResponses() override = default;

    // Sets the answer to `challenge` (replaces an earlier answer to the same challenge id).
    void add_response(const AntiCheatChallenge& challenge, longlong response);
    void clear();
    // Writes the answers into `buffer` (counting buffers included). False when a write fails.
    bool serialize(ByteBuffer* buffer) const;

    // Log message sent along (retail: the game filled m_logMessage / m_logMessageSize directly). Truncated to 0x40 bytes.
    void set_log_message(const void* message, uint size);
    ushort get_num_responses() const { return m_numResponses; }
    uint get_log_message_size() const { return m_logMessageSize; }

private:
    std::vector<ulong64> m_challengeIDs;
    std::vector<longlong> m_responses;
    ushort m_numResponses = 0;
    uint m_logMessageSize = 0;
    uchar m_logMessage[kMaxLogMessageSize] = {};
};
} // namespace online_demonware::bd
