// bdECCKey (chunk C1): elliptic curve key pair for the DTLS / auth key agreement (libtomcrypt ecc_*, key size 28 = the 224 bit curve).
//  * init(): seeds a yarrow PRNG with 128 bytes of OS entropy and generates the key pair (retail: ecc_make_key(prng, "yarrow", 0x1c)).
//  * export_key(): libtomcrypt's public key export (ecc_export, type 0), zero padded to exactly kExportedSize (100) bytes; *length = 100.
//  * generate_shared_secret(): ecc_import(peer public key) + ecc_shared_secret; the secret is zero padded up to the buffer length.
#pragma once

#include "bd/core/types.hpp"

#include <memory>

namespace online_demonware::bd
{
class ECCKey
{
public:
    static constexpr uint kExportedSize = 100;
    static constexpr int kKeySize = 0x1c;

    ECCKey();
    ~ECCKey();
    ECCKey(const ECCKey&) = delete;
    ECCKey& operator=(const ECCKey&) = delete;

    bool init();
    bool export_key(uchar* public_key, uint* key_length);
    bool generate_shared_secret(const uchar* public_key, uint public_key_length, uchar* secret_buffer, uint secret_buffer_length);
    bool is_initialized() const;

private:
    struct State;
    std::unique_ptr<State> m_state;
};
} // namespace online_demonware::bd
