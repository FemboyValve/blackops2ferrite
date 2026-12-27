// bdCypher (chunk C1): abstract CBC block cipher. Header only (retail: a vtable with a destructor).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Cypher
{
public:
    virtual ~Cypher() = default;
    // Starts CBC mode with `key` (all-zero IV; encrypt/decrypt set the IV per call).
    virtual bool init(const uchar* key, uint key_size) = 0;
    // CBC over `size` bytes (a multiple of the block size); `iv` is one block (8 bytes for 3DES, 16 for AES).
    virtual bool encrypt(const uchar* iv, const uchar* plain, uchar* cipher, uint size) = 0;
    virtual bool decrypt(const uchar* iv, const uchar* cipher, uchar* plain, uint size) = 0;
};
} // namespace online_demonware::bd
