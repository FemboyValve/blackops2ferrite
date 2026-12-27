// bdCypher3Des (recomp bdCore/bdCore_bdCypher3Des.cpp: 00928b20 bdCypher3Des, 009288c0 ~bdCypher3Des, 009288d0 init, 00928960 encrypt,
// 00928a50 decrypt). Retail init starts CBC with an all-zero IV and num_rounds 0; every call then sets the IV with cbc_setiv.
#include "bd/core/cypher3_des.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
struct Cypher3Des::State
{
#if OD_HAVE_TOMCRYPT
    symmetric_CBC cbc;
    bool started = false;
#endif
};

Cypher3Des::Cypher3Des() : m_state(new State())
{
    if (crypto_available() && !ensure_crypto_registered()) BD_LOG(LogType::Error, "err/", "cypher3DES", "Error registering cipher.");
}

Cypher3Des::~Cypher3Des()
{
#if OD_HAVE_TOMCRYPT
    if (m_state && m_state->started) cbc_done(&m_state->cbc);
#endif
}

bool Cypher3Des::init(const uchar* key, uint key_size)
{
#if OD_HAVE_TOMCRYPT
    if (m_state->started)
    {
        cbc_done(&m_state->cbc);
        m_state->started = false;
    }
    const uchar zero_iv[8] = {};
    if (cbc_start(find_cipher("3des"), zero_iv, key, static_cast<int>(key_size), 0, &m_state->cbc) != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "cypher3DES", "Error starting cipher.");
        return false;
    }
    m_state->started = true;
    return true;
#else
    (void)key;
    (void)key_size;
    log_crypto_unavailable("Cypher3Des::init");
    return false;
#endif
}

bool Cypher3Des::encrypt(const uchar* iv, const uchar* plain, uchar* cipher, uint size)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->started) return false;
    int error = cbc_setiv(iv, 8, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "cypher3DES", "Failed to set IV seed");
        BD_LOG(LogType::Error, "err/", "cypher3DES", "> %s", error_to_string(error));
        return false;
    }
    error = cbc_encrypt(plain, cipher, size, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "cypher3DES", "Error encrypting ");
        BD_LOG(LogType::Error, "err/", "cypher3DES", "> %s", error_to_string(error));
        return false;
    }
    return true;
#else
    (void)iv;
    (void)plain;
    (void)cipher;
    (void)size;
    log_crypto_unavailable("Cypher3Des::encrypt");
    return false;
#endif
}

bool Cypher3Des::decrypt(const uchar* iv, const uchar* cipher, uchar* plain, uint size)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->started) return false;
    int error = cbc_setiv(iv, 8, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "cypher3DES", "Failed to set IV seed");
        BD_LOG(LogType::Error, "err/", "cypher3DES", "> %s", error_to_string(error));
        return false;
    }
    error = cbc_decrypt(cipher, plain, size, &m_state->cbc);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "cypher3DES", "Error decrypting.");
        return false;
    }
    return true;
#else
    (void)iv;
    (void)cipher;
    (void)plain;
    (void)size;
    log_crypto_unavailable("Cypher3Des::decrypt");
    return false;
#endif
}
} // namespace online_demonware::bd
