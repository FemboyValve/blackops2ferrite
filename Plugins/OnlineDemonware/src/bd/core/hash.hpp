// bdHash (chunk C1): abstract one-shot hash. hash() writes at most *result_size bytes and returns the digest length in *result_size.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Hash
{
public:
    virtual ~Hash() = default;
    // data -> digest. `*result_size` is the capacity on entry and the digest length on exit. False on failure (bad size or backend error).
    virtual bool hash(const uchar* data, uint data_size, uchar* result, uint* result_size) = 0;
};
} // namespace online_demonware::bd
