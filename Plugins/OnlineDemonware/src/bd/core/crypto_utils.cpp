// bdCryptoUtils (recomp bdCore/bdCore_bdCryptoUtils.cpp: 00927880 calculateInitialVector, 00927610 encrypt, 009276c0 decrypt,
// 00927770 decryptAES, 00927910 getNewIVSeed). Retail's encrypt/decrypt return void (the cipher result is dropped); here the cipher
// result is returned (callers that ignore it behave as retail).
#include "bd/core/crypto_utils.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/cypher3_des.hpp"
#include "bd/core/cypher_aes.hpp"
#include "bd/core/hash_tiger192.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
void CryptoUtils::calculate_initial_vector(uint seed, uchar* iv24)
{
    HashTiger192 tiger;
    uchar seed_bytes[4];
    uint offset = 0;
    BytePacker::append_buffer(seed_bytes, sizeof(seed_bytes), 0, &offset, &seed, 4);
    uint result_size = HashTiger192::kDigestSize;
    tiger.hash(seed_bytes, sizeof(seed_bytes), iv24, &result_size);
}

bool CryptoUtils::encrypt(const uchar* key24, const uchar* iv, const uchar* plain, uchar* cipher, uint size)
{
    Cypher3Des des;
    return des.init(key24, 0x18) && des.encrypt(iv, plain, cipher, size);
}

bool CryptoUtils::decrypt(const uchar* key24, const uchar* iv, const uchar* cipher, uchar* plain, uint size)
{
    Cypher3Des des;
    return des.init(key24, 0x18) && des.decrypt(iv, cipher, plain, size);
}

bool CryptoUtils::decrypt_aes(const uchar* key24, const uchar* iv, const uchar* cipher, uchar* plain, uint size)
{
    if ((size & 0xf) != 0)
    {
        BD_LOG(LogType::Error, "err/", "bdCryptoUtils", "Source data length must be a multiple of 16 for AES");
        return false;
    }
    CypherAES aes;
    return aes.init(key24, 0x18) && aes.decrypt(iv, cipher, plain, size);
}

uint CryptoUtils::get_new_iv_seed() { return TrulyRandomImpl::get_instance().get_random_uint(); }
} // namespace online_demonware::bd
