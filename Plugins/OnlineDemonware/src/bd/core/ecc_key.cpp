// bdECCKey (recomp bdCore/bdCore_bdECCKey.cpp: 009d05e0 bdECCKey, 009d10e0 ~bdECCKey, 009d1320 init, 009d1100 exportKey, 009d11d0 generateSharedSecret).
// recomp-only: left out: the "[dtlstx]" Com_Printf diagnostic in exportKey (1 marked line).
// Note: retail pads the export with zeroes up to 100 bytes and reports 100 even when the export is longer (the caller's buffer is 100).
#include "bd/core/ecc_key.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
struct ECCKey::State
{
#if OD_HAVE_TOMCRYPT
    ecc_key key;
#endif
    bool initialized = false;
};

ECCKey::ECCKey() : m_state(new State())
{
#if OD_HAVE_TOMCRYPT
    std::memset(&m_state->key, 0, sizeof(m_state->key));
#endif
}

ECCKey::~ECCKey()
{
#if OD_HAVE_TOMCRYPT
    if (m_state && m_state->initialized) ecc_free(&m_state->key);
#endif
}

bool ECCKey::is_initialized() const { return m_state->initialized; }

bool ECCKey::init()
{
    if (m_state->initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "ecckey", "Cannot reinitialize key.");
        return false;
    }
#if OD_HAVE_TOMCRYPT
    if (!ensure_crypto_registered())
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Register PRNG failed.");
        return false;
    }
    uchar entropy[128];
    TrulyRandomImpl::get_instance().get_random_ubyte8(entropy, sizeof(entropy));
    prng_state prng;
    int error = yarrow_start(&prng);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Start error %s.", error_to_string(error));
        return false;
    }
    error = yarrow_add_entropy(entropy, sizeof(entropy), &prng);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Add_entropy error %s.", error_to_string(error));
        return false;
    }
    error = yarrow_ready(&prng);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Ready error %s.", error_to_string(error));
        return false;
    }
    error = ecc_make_key(&prng, find_prng("yarrow"), kKeySize, &m_state->key);
    std::memset(entropy, 0, sizeof(entropy));
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Unable to create private key %s.", error_to_string(error));
        return false;
    }
    m_state->initialized = true;
    return true;
#else
    log_crypto_unavailable("ECCKey::init");
    return false;
#endif
}

bool ECCKey::export_key(uchar* public_key, uint* key_length)
{
    if (!m_state->initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "ecckey", "Cannot only export initialized private key.");
        return false;
    }
#if OD_HAVE_TOMCRYPT
    unsigned long length = *key_length;
    const int error = ecc_export(public_key, &length, PK_PUBLIC, &m_state->key);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Unable to export public key. Error: %s", error_to_string(error));
        return false;
    }
    if (length < kExportedSize) std::memset(public_key + length, 0, kExportedSize - length);
    *key_length = kExportedSize;
    return true;
#else
    (void)public_key;
    (void)key_length;
    return false;
#endif
}

bool ECCKey::generate_shared_secret(const uchar* public_key, uint public_key_length, uchar* secret_buffer, uint secret_buffer_length)
{
#if OD_HAVE_TOMCRYPT
    ecc_key peer;
    std::memset(&peer, 0, sizeof(peer));
    int error = ecc_import(public_key, public_key_length, &peer);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "ecckey", "Unable to import public key: %s.", error_to_string(error));
        return false;
    }
    bool ok = true;
    if (m_state->initialized)
    {
        unsigned long length = secret_buffer_length;
        error = ecc_shared_secret(&m_state->key, &peer, secret_buffer, &length);
        if (error == CRYPT_OK)
        {
            if (length < secret_buffer_length) std::memset(secret_buffer + length, 0, secret_buffer_length - length);
        }
        else
        {
            BD_LOG(LogType::Error, "err/", "ecckey", "Unable to generate secret key. Error: %s", error_to_string(error));
            ok = false;
        }
    }
    else BD_LOG(LogType::Warning, "warn/", "ecckey", "Cannot generate secret with uninitialized key.");
    ecc_free(&peer);
    return ok;
#else
    (void)public_key;
    (void)public_key_length;
    (void)secret_buffer;
    (void)secret_buffer_length;
    log_crypto_unavailable("ECCKey::generate_shared_secret");
    return false;
#endif
}
} // namespace online_demonware::bd
