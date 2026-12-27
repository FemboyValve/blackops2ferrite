// bdAntiCheatResponses. Recomp: bdLobby/bdLobby_bdAntiCheatResponses.cpp (0093aca0 addResponse, 0093aa90 clear, 0093aae0 serialize).
#include "bd/lobby/anti_cheat_responses.hpp"

#include <algorithm>
#include <cstring>

namespace online_demonware::bd
{
void AntiCheatResponses::add_response(const AntiCheatChallenge& challenge, longlong response)
{
    for (size_t i = 0; i < m_challengeIDs.size(); ++i)
    {
        if (m_challengeIDs[i] == challenge.m_challengeID)
        {
            m_responses[i] = response; // the same challenge answered again: replace
            return;
        }
    }
    m_responses.push_back(response);
    m_challengeIDs.push_back(challenge.m_challengeID);
    ++m_numResponses;
}

void AntiCheatResponses::clear()
{
    m_numResponses = 0;
    m_responses.clear();
    m_challengeIDs.clear();
    m_logMessageSize = 0;
    std::memset(m_logMessage, 0, sizeof(m_logMessage));
}

void AntiCheatResponses::set_log_message(const void* message, uint size)
{
    const uint copy = std::min(size, kMaxLogMessageSize);
    std::memset(m_logMessage, 0, sizeof(m_logMessage));
    if (message != nullptr && copy != 0) std::memcpy(m_logMessage, message, copy);
    m_logMessageSize = message != nullptr ? copy : 0u;
}

bool AntiCheatResponses::serialize(ByteBuffer* buffer) const
{
    bool ok = buffer->write_uint16(m_numResponses);
    for (uint i = 0; i < m_numResponses; ++i)
    {
        if (!ok) return false;
        ok = buffer->write_uint64(m_challengeIDs[i]) && buffer->write_int64(m_responses[i]);
    }
    return ok && buffer->write_blob(m_logMessage, m_logMessageSize);
}
} // namespace online_demonware::bd
