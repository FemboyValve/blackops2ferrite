// bdCryptoUtils (chunk C1): the 3DES / AES CBC helpers and the IV derivation of the lobby protocol.
//  * calculate_initial_vector(seed, iv24): IV = Tiger-192 over the 4 raw bytes of `seed` (24 bytes; the first 8 (3DES) or 16 (AES) are used).
//  * encrypt/decrypt: 3DES-CBC with a 24 byte key; decrypt_aes: AES-CBC with a 24 byte key, source length must be a multiple of 16.
//  * get_new_iv_seed(): 32 random bits from the OS source.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class CryptoUtils
{
public:
    static void calculate_initial_vector(uint seed, uchar* iv24);
    static bool encrypt(const uchar* key24, const uchar* iv, const uchar* plain, uchar* cipher, uint size);
    static bool decrypt(const uchar* key24, const uchar* iv, const uchar* cipher, uchar* plain, uint size);
    static bool decrypt_aes(const uchar* key24, const uchar* iv, const uchar* cipher, uchar* plain, uint size);
    static uint get_new_iv_seed();
};
} // namespace online_demonware::bd
