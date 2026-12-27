// bdHashTiger192 (recomp bdCore/bdCore_bdHashTiger192.cpp: 009287a0 bdHashTiger192, 009286c0 ~bdHashTiger192, 009286d0 hash).
// libtomcrypt error 6 (CRYPT_BUFFER_OVERFLOW) is the "result buffer smaller than 24 bytes" case of retail.
#include "bd/core/hash_tiger192.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
HashTiger192::HashTiger192()
{
    if (crypto_available() && !ensure_crypto_registered()) BD_LOG(LogType::Error, "err/", "hashtiger192", "Unable to register hash.");
}

bool HashTiger192::hash(const uchar* data, uint data_size, uchar* result, uint* result_size)
{
#if OD_HAVE_TOMCRYPT
    if (*result_size > kDigestSize)
        BD_LOG(LogType::Warning, "warn/", "hashtiger192", "Tiger hash only requires result buffer of 24 bytes. Remainder of buffer will not be used");
    unsigned long out_length = *result_size;
    const int error = hash_memory(find_hash("tiger"), data, data_size, result, &out_length);
    if (error == CRYPT_BUFFER_OVERFLOW)
    {
        BD_LOG(LogType::Error, "err/", "hashtiger192", "Unable to create tiger hash of less than 24 bytes in length!.");
        return false;
    }
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "hashtiger192", "Unable to create hash.");
        return false;
    }
    *result_size = static_cast<uint>(out_length);
    return true;
#else
    (void)data;
    (void)data_size;
    (void)result;
    (void)result_size;
    log_crypto_unavailable("HashTiger192::hash");
    return false;
#endif
}
} // namespace online_demonware::bd
