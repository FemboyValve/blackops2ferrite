// bdHashMD5 (chunk C1): MD5 (16 byte digest) from libtomcrypt.
#pragma once

#include "bd/core/hash.hpp"

namespace online_demonware::bd
{
class HashMD5 : public Hash
{
public:
    static constexpr uint kDigestSize = 0x10;
    HashMD5();
    ~HashMD5() override = default;
    bool hash(const uchar* data, uint data_size, uchar* result, uint* result_size) override;
};
} // namespace online_demonware::bd
