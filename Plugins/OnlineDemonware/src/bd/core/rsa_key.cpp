// bdRSAKey (recomp bdCore/bdCore_bdRSAKey.cpp: 009d0610 importKey, 009d06c0 decrypt, 009d0600 ~bdRSAKey).
// Deviations from the recomp (listed in Docs/DemonwareProvenance.md): the register_hash failure path returns false (retail printf()s and
// returns true); `stat` of rsa_decrypt_key_ex is checked; the libtommath descriptor is installed once by ensure_crypto_registered().
#include "bd/core/rsa_key.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
struct RSAKey::State
{
#if OD_HAVE_TOMCRYPT
    rsa_key key;
#endif
    bool initialized = false;
    bool key_valid = false; // rsa_import succeeded: only then does the key own libtommath numbers that rsa_free may release
};

RSAKey::RSAKey() : m_state(new State())
{
#if OD_HAVE_TOMCRYPT
    std::memset(&m_state->key, 0, sizeof(m_state->key));
#endif
}

RSAKey::~RSAKey()
{
#if OD_HAVE_TOMCRYPT
    if (m_state && m_state->key_valid) rsa_free(&m_state->key);
#endif
}

bool RSAKey::is_initialized() const { return m_state->initialized; }

bool RSAKey::import_key(const uchar* key, uint key_size)
{
    if (m_state->initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "rsakey", "Importing into initialized public key.");
        return false;
    }
#if OD_HAVE_TOMCRYPT
    if (!ensure_crypto_registered()) return false;
    const int error = rsa_import(key, key_size, &m_state->key);
    m_state->initialized = true; // retail sets BD_RSA_KEY_INITIALIZED on both outcomes
    if (error != CRYPT_OK)
    {
        // FIX (double free): libtomcrypt's rsa_import frees what it allocated when it fails, so rsa_free() on the failed key (the destructor did this
        // because retail marks the key initialised on both outcomes) released the numbers twice and corrupted the heap. The flag stays set (retail),
        // the key is zeroed and never freed.
        std::memset(&m_state->key, 0, sizeof(m_state->key));
        BD_LOG(LogType::Error, "err/", "rsakey", "rsa_import %s", error_to_string(error));
        return false;
    }
    m_state->key_valid = true;
    return true;
#else
    (void)key;
    (void)key_size;
    log_crypto_unavailable("RSAKey::import_key");
    return false;
#endif
}

bool RSAKey::decrypt(const uchar* data_to_decrypt, uint* data_size, uchar* out, uint* out_size)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->key_valid || !ensure_crypto_registered()) return false;
    static const unsigned char kLabel[] = "DW-RSAENC"; // lparamlen 10: the NUL is part of the label
    unsigned long out_length = *out_size;
    int stat = 0;
    const int error = rsa_decrypt_key_ex(data_to_decrypt, *data_size, out, &out_length, kLabel, sizeof(kLabel), find_hash("sha1"),
        LTC_PKCS_1_OAEP, &stat, &m_state->key);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "rsakey", "rsa_decrypt_key %s", error_to_string(error));
        return false;
    }
    if (stat == 0)
    {
        BD_LOG(LogType::Error, "err/", "rsakey", "rsa_decrypt_key: invalid padding");
        return false;
    }
    *out_size = static_cast<uint>(out_length);
    return true;
#else
    (void)data_to_decrypt;
    (void)data_size;
    (void)out;
    (void)out_size;
    log_crypto_unavailable("RSAKey::decrypt");
    return false;
#endif
}
} // namespace online_demonware::bd
