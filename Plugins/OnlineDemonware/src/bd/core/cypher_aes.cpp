// bdCypherAES (recomp bdCore/bdCore_bdCypherAES.cpp: 00928de0 bdCypherAES, 00928bd0 ~bdCypherAES, 00928be0 init, 00928c80 encrypt,
// 00928d30 decrypt). Retail finds the cipher by `find_cipher_id(aes_desc.ID)`; the name lookup "aes" is the same descriptor.
#include "bd/core/cypher_aes.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
struct CypherAES::State
{
#if OD_HAVE_TOMCRYPT
    symmetric_CBC cbc;
    bool started = false;
#endif
};

CypherAES::CypherAES() : m_state(new State())
{
    if (crypto_available() && !ensure_crypto_registered()) BD_LOG(LogType::Error, "err/", "bdCypherAES", "Error registering cipher.");
}

CypherAES::~CypherAES()
{
#if OD_HAVE_TOMCRYPT
    if (m_state && m_state->started) cbc_done(&m_state->cbc);
#endif
}

bool CypherAES::init(const uchar* key, uint key_size)
{
#if OD_HAVE_TOMCRYPT
    if (m_state->started)
    {
        cbc_done(&m_state->cbc);
        m_state->started = false;
    }
    const uchar zero_iv[16] = {};
    const int error = cbc_start(find_cipher_id(aes_desc.ID), zero_iv, key, static_cast<int>(key_size), 0, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "bdCypherAES", "Error starting cipher %s.", error_to_string(error));
        return false;
    }
    m_state->started = true;
    return true;
#else
    (void)key;
    (void)key_size;
    log_crypto_unavailable("CypherAES::init");
    return false;
#endif
}

bool CypherAES::encrypt(const uchar* iv, const uchar* plain, uchar* cipher, uint size)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->started) return false;
    int error = cbc_setiv(iv, 16, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "bdCypherAES", "Failed to set IV seed > %s", error_to_string(error));
        return false;
    }
    error = cbc_encrypt(plain, cipher, size, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "bdCypherAES", "Error encrypting > %s", error_to_string(error));
        return false;
    }
    return true;
#else
    (void)iv;
    (void)plain;
    (void)cipher;
    (void)size;
    log_crypto_unavailable("CypherAES::encrypt");
    return false;
#endif
}

bool CypherAES::decrypt(const uchar* iv, const uchar* cipher, uchar* plain, uint size)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->started) return false;
    int error = cbc_setiv(iv, 16, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "bdCypherAES", "Failed to set IV seed > %s", error_to_string(error));
        return false;
    }
    error = cbc_decrypt(cipher, plain, size, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "bdCypherAES", "Error decrypting > %s", error_to_string(error));
        return false;
    }
    return true;
#else
    (void)iv;
    (void)cipher;
    (void)plain;
    (void)size;
    log_crypto_unavailable("CypherAES::decrypt");
    return false;
#endif
}
} // namespace online_demonware::bd
