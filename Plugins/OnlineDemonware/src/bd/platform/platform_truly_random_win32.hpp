// bdPlatformTrulyRandom (chunk C1): operating system cryptographic random bytes (retail: CryptGenRandom on a provider acquired at startup).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdGetRandomUChar8: fills `buffer` with `length` cryptographically strong random bytes. Returns false when the OS source failed
// (the buffer is then zero filled; retail ignored the result).
bool get_random_uchar8(uchar* buffer, uint length);
} // namespace online_demonware::bd
