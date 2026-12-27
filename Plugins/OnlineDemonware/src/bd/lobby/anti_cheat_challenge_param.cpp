// bdAntiCheatChallengeParam. Recomp: bdLobby/bdLobby_bdAntiCheatChallengeParam.cpp (00942310 deserialize).
#include "bd/lobby/anti_cheat_challenge_param.hpp"

#include "bd/core/memory.hpp"

namespace online_demonware::bd
{
bool AntiCheatChallengeParam::deserialize(Reference<ByteBuffer> buffer)
{
    m_data.clear();
    uchar* blob = nullptr;
    uint size = 0;
    if (!buffer->read_and_allocate_blob(&blob, &size)) return false;
    if (blob != nullptr && size != 0) m_data.assign(blob, blob + size);
    Memory::deallocate(blob);
    return true;
}

void AntiCheatChallengeParam::set_data(const void* data, uint size)
{
    const uchar* bytes = static_cast<const uchar*>(data);
    m_data.assign(bytes, bytes + (data != nullptr ? size : 0u));
}
} // namespace online_demonware::bd
