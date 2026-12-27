// bdSecurityKey (16 byte session key) (chunk C1). Default value: sixteen 0x01 bytes (retail constructor). Header only.
#pragma once

#include "bd/core/types.hpp"

#include <cstring>

namespace online_demonware::bd
{
struct SecurityKey
{
    uchar ab[16];
    SecurityKey() { std::memset(ab, 0x01, sizeof(ab)); }
    SecurityKey(const SecurityKey&) = default;
    SecurityKey& operator=(const SecurityKey&) = default;
    bool operator==(const SecurityKey& other) const { return std::memcmp(ab, other.ab, sizeof(ab)) == 0; }
    bool operator!=(const SecurityKey& other) const { return !(*this == other); }
};
static_assert(sizeof(SecurityKey) == 16, "bdSecurityKey is 16 bytes on the wire");
} // namespace online_demonware::bd
