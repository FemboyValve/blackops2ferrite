// derive_dtls_shared_key: the body of bdDTLSAssociation::calculateSharedKey (recomp 00954fa0) without the key map lookup and the cypher setup.
#include "bd/dtls/dtls_shared_key.hpp"

#include "bd/core/hash_tiger192.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
bool derive_dtls_shared_key(ECCKey& ecc_key, const uchar* peer_public_key, uint peer_key_length, const SecurityKey& security_key, uchar* shared_key)
{
    uchar block[kDtlsSharedKeyBlockSize];
    std::memset(block, 0, sizeof(block));
    if (!ecc_key.generate_shared_secret(peer_public_key, peer_key_length, block, kDtlsSharedKeyBlockSize))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "couldn't generate shared key.");
        return false;
    }
    std::memcpy(block + 0x1c, security_key.ab, sizeof(security_key.ab));
    HashTiger192 hash;
    uint length = kDtlsSharedKeySize;
    if (!hash.hash(block, kDtlsSharedKeyBlockSize, shared_key, &length))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "unable to create hash.");
        return false;
    }
    return true;
}
} // namespace online_demonware::bd
