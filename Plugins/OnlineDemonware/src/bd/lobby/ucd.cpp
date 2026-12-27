// bdUCD::setPublicKey. Recomp: bdLobby/bdLobby_bdUCD.cpp 009340d0.
#include "bd/lobby/ucd.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool UCD::set_public_key(const uchar* key, uint key_size)
{
    m_keySet = false;
    if (key != nullptr)
    {
        m_keySet = m_rsaKey.import_key(key, key_size);
        if (m_keySet) return true;
        BD_LOG(LogType::Warning, "warn/", "bdUCD", "Unable to import server public key - UCD will be unavailable");
    }
    return m_keySet;
}
} // namespace online_demonware::bd
