// bdHMacSHA1 (recomp bdCore/bdCore_bdHMacSHA1.cpp: 009d0d90 bdHMacSHA1, 009d0cb0 ~bdHMacSHA1, 009d0cc0 process, 009d0d20 getData).
#include "bd/core/h_mac_sha1.hpp"

#include "bd/core/crypto_backend.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
struct HMacSHA1::State
{
#if OD_HAVE_TOMCRYPT
    hmac_state hmac;
    bool ready = false;
#endif
};

HMacSHA1::HMacSHA1(const uchar* key, uint key_size) : m_state(new State())
{
#if OD_HAVE_TOMCRYPT
    if (!ensure_crypto_registered()) BD_LOG(LogType::Error, "err/", "hmacsha1", "Error registering SHA1");
    const int error = hmac_init(&m_state->hmac, find_hash("sha1"), key, key_size);
    if (error != CRYPT_OK) BD_LOG(LogType::Error, "err/", "hmacsha1", "Error setting up hmac: %s", error_to_string(error));
    else m_state->ready = true;
#else
    (void)key;
    (void)key_size;
    log_crypto_unavailable("HMacSHA1");
#endif
}

HMacSHA1::~HMacSHA1() = default;

bool HMacSHA1::process(const uchar* data, uint length)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->ready) return false;
    const int error = hmac_process(&m_state->hmac, data, length);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "hmacsha1", "Error processing hmac: %s", error_to_string(error));
        return false;
    }
    return true;
#else
    (void)data;
    (void)length;
    return false;
#endif
}

bool HMacSHA1::get_data(uchar* destination, uint* length)
{
#if OD_HAVE_TOMCRYPT
    if (!m_state->ready) return false;
    unsigned long out_length = *length;
    const int error = hmac_done(&m_state->hmac, destination, &out_length);
    if (error != CRYPT_OK)
    {
        BD_LOG(LogType::Error, "err/", "hmacsha1", "Error getting hmac done data : %s", error_to_string(error));
        return false;
    }
    *length = static_cast<uint>(out_length);
    return true;
#else
    (void)destination;
    (void)length;
    return false;
#endif
}
} // namespace online_demonware::bd
