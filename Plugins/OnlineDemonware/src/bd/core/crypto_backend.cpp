// Crypto backend glue: registration of the libtomcrypt descriptors (recomp: the constructors of bdCypher3Des 00928b20, bdCypherAES 00928de0,
// bdHashMD5 009d0530, bdHashTiger192 009287a0, bdHMacSHA1 009d0d90, the first call of bdRSAKey / bdECCKey / bdECCKey::init each did
// register_cipher / register_hash / register_prng and `_ltc_mp = _ltm_desc`; they are centralised here, once).
#include "bd/core/crypto_backend.hpp"

#include "bd/platform/platform_log.hpp"

#include <mutex>

namespace online_demonware::bd
{
bool crypto_available() { return OD_HAVE_TOMCRYPT != 0; }

void log_crypto_unavailable(const char* what)
{
    BD_LOG(LogType::Error, "err/", "crypto", "%s: the libtomcrypt backend is not vendored in this build (Thirdparty/README.md).", what);
}

bool ensure_crypto_registered()
{
#if OD_HAVE_TOMCRYPT
    static std::once_flag once;
    static bool ok = false;
    std::call_once(once, [] {
        ltc_mp = ltm_desc;
        bool all = true;
        all = register_cipher(&aes_desc) != -1 && all;
        all = register_cipher(&des3_desc) != -1 && all;
        all = register_hash(&sha1_desc) != -1 && all;
        all = register_hash(&md5_desc) != -1 && all;
        all = register_hash(&tiger_desc) != -1 && all;
        all = register_prng(&yarrow_desc) != -1 && all;
        if (!all) BD_LOG(LogType::Error, "err/", "crypto", "Error registering a libtomcrypt cipher, hash or PRNG.");
        ok = all;
    });
    return ok;
#else
    return false;
#endif
}
} // namespace online_demonware::bd
