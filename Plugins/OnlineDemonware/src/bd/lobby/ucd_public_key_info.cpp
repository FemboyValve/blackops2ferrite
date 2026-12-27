// bdUCDPublicKeyInfo::deserialize. Recomp: bdLobby/bdLobby_bdUCDPublicKeyInfo.cpp 00941900.
#include "bd/lobby/ucd_public_key_info.hpp"

#include "bd/lobby/ucd.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool UCDPublicKeyInfo::deserialize(Reference<ByteBuffer> buffer)
{
    uint key_size = kPublicKeyCapacity;
    if (!buffer->read_blob(m_publicKey, &key_size))
    {
        BD_LOG(LogType::Error, "err/", "bdUCDPublicKeyInfo", "Key Deserialization failed");
        return false;
    }
    if (m_requestingUCDService == nullptr) return false;
    // A blob longer than the capacity was truncated by read_blob; hand over only what fits.
    return m_requestingUCDService->set_public_key(m_publicKey, key_size < kPublicKeyCapacity ? key_size : kPublicKeyCapacity);
}
} // namespace online_demonware::bd
