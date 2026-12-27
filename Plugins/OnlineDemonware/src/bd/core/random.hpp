// bdRandom (chunk C1): Park-Miller "minimal standard" generator (a=16807, m=2^31-1, Schrage: q=127773=0x1f31d, r=2836=0xb14).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Random
{
public:
    Random();                       // seeded with the low 32 bits of the hi-res clock
    explicit Random(uint seed) { set_seed(seed); }
    uint next_uint();
    void next_ubytes(uchar* out, int length);
    // A seed of 0 is replaced by 12,195,257 (0xba15b9) with a warning (the generator would stay 0).
    void set_seed(uint seed);

private:
    uint m_val = 1;
};
} // namespace online_demonware::bd
