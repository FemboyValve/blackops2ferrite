// bdSecurityID (recomp bdCore/bdCore_bdSecurityID.cpp: 00924cd0 bdSecurityID(), 00924ce0 copy, 00924d00 operator==, 00924c50 bdMemcmp).
#include "bd/core/security_id.hpp"

namespace online_demonware::bd
{
int bd_memcmp(const void* a, const void* b, uint length)
{
    const auto* left = static_cast<const uchar*>(a);
    const auto* right = static_cast<const uchar*>(b);
    for (uint i = 0; i < length; ++i)
    {
        if (left[i] != right[i]) return left[i] < right[i] ? -1 : 1;
    }
    return 0;
}
} // namespace online_demonware::bd
