// bdHashMD5 (recomp bdCore/bdCore_bdHashMD5.cpp: 009d0530 bdHashMD5, 009d0450 ~bdHashMD5, 009d0460 hash).
#include "bd/core/hash_md5.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
HashMD5::HashMD5()
{
    if (crypto_available() && !ensure_crypto_registered()) BD_LOG(LogType::Error, "err/", "hashmd5", "Unable to register hash.");
}

bool HashMD5::hash(const uchar* data, uint data_size, uchar* result, uint* result_size)
{
#if OD_HAVE_TOMCRYPT
    if (*result_size > kDigestSize)
        BD_LOG(LogType::Warning, "warn/", "hashmd5", "MD5 hash only requires result buffer of 16 bytes. Remainder of buffer will not be used");
    unsigned long out_length = *result_size;
    const int error = hash_memory(find_hash("md5"), data, data_size, result, &out_length);
    if (error == CRYPT_BUFFER_OVERFLOW)
    {
        BD_LOG(LogType::Error, "err/", "hashmd5", "Unable to create md5 hash of less than 16 bytes in length!.");
        return false;
    }
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "hashmd5", "Unable to create hash.");
        return false;
    }
    *result_size = static_cast<uint>(out_length);
    return true;
#else
    (void)data;
    (void)data_size;
    (void)result;
    (void)result_size;
    log_crypto_unavailable("HashMD5::hash");
    return false;
#endif
}
} // namespace online_demonware::bd
