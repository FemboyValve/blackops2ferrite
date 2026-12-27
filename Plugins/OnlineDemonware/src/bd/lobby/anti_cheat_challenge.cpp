// bdAntiCheatChallenge. Recomp: bdLobby/bdLobby_bdAntiCheatChallenge.cpp (009420c0 deserialize).
#include "bd/lobby/anti_cheat_challenge.hpp"

namespace online_demonware::bd
{
bool AntiCheatChallenge::deserialize(Reference<ByteBuffer> buffer)
{
    ushort count = 0;
    bool ok = buffer->read_uint16(&m_functionID) && buffer->read_uint64(&m_challengeID) && buffer->read_uint16(&count);
    m_parameters.clear();
    if (!ok) return false;
    m_parameters.resize(count);
    for (ushort i = 0; i < count && ok; ++i) ok = m_parameters[i].deserialize(buffer);
    return ok;
}
} // namespace online_demonware::bd
