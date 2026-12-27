// bdRSAKey (chunk C1): RSA public key import and OAEP decryption (libtomcrypt rsa_*). The key bytes come from the server or from
// the installed game executables (exe_keys.hpp); this class never holds a built-in key.
#pragma once

#include "bd/core/types.hpp"

#include <memory>

namespace online_demonware::bd
{
class RSAKey
{
public:
    RSAKey();
    ~RSAKey();
    RSAKey(const RSAKey&) = delete;
    RSAKey& operator=(const RSAKey&) = delete;

    // Imports a DER key (libtomcrypt rsa_import). Retail marks the key initialised even when the import FAILS (and returns false); that
    // quirk is kept (is_initialized() is true afterwards) but the key object is zeroed first so the destructor stays safe.
    // A second import is refused with a warning ("Importing into initialized public key.").
    bool import_key(const uchar* key, uint key_size);
    // RSAES-OAEP (SHA-1, label "DW-RSAENC" including its terminating NUL = 10 bytes, padding 2) of one block.
    // DEVIATION from retail: stat == 0 (invalid padding) is a failure; retail ignored `stat`.
    bool decrypt(const uchar* data_to_decrypt, uint* data_size, uchar* out, uint* out_size);
    bool is_initialized() const;

private:
    struct State;
    std::unique_ptr<State> m_state;
};
} // namespace online_demonware::bd
