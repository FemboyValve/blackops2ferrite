// bdSecurityID (8 byte session/secure id) + bd_memcmp (chunk C1). Default value: eight 0x01 bytes (retail constructor).
#pragma once

#include "bd/core/types.hpp"

#include <cstring>

namespace online_demonware::bd
{
// bdMemcmp: retail's word-wise compare; returns 0 when equal, else -1 / 1 by the first differing byte (unsigned).
int bd_memcmp(const void* a, const void* b, uint length);

struct SecurityID
{
    uchar ab[8];
    SecurityID() { std::memset(ab, 0x01, sizeof(ab)); }
    SecurityID(const SecurityID&) = default;
    SecurityID& operator=(const SecurityID&) = default;
    bool operator==(const SecurityID& other) const { return std::memcmp(ab, other.ab, sizeof(ab)) == 0; }
    bool operator!=(const SecurityID& other) const { return !(*this == other); }
};
static_assert(sizeof(SecurityID) == 8, "bdSecurityID is 8 bytes on the wire");
} // namespace online_demonware::bd
