// bdAntiCheatChallenges. Recomp: bdLobby/bdLobby_bdAntiCheatChallenges.cpp (0093ae30 deserialize).
#include "bd/lobby/anti_cheat_challenges.hpp"

namespace online_demonware::bd
{
bool AntiCheatChallenges::deserialize(Reference<ByteBuffer> buffer)
{
    m_challenges.clear();
    ushort count = 0;
    if (!buffer->read_uint16(&count)) return false;
    m_challenges.resize(count);
    bool ok = true;
    for (ushort i = 0; i < count && ok; ++i) ok = m_challenges[i].deserialize(buffer);
    return ok;
}
} // namespace online_demonware::bd
