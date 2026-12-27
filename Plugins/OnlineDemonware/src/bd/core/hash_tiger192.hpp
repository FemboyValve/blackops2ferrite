// bdHashTiger192 (chunk C1): Tiger-192 (24 byte digest) from libtomcrypt (hashes/tiger.c).
#pragma once

#include "bd/core/hash.hpp"

namespace online_demonware::bd
{
class HashTiger192 : public Hash
{
public:
    static constexpr uint kDigestSize = 0x18;
    HashTiger192();
    ~HashTiger192() override = default;
    // Warns when the result buffer is larger than 24 bytes, fails (logs) when it is smaller.
    bool hash(const uchar* data, uint data_size, uchar* result, uint* result_size) override;
};
} // namespace online_demonware::bd
