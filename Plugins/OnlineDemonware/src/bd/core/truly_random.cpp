// bdTrulyRandomImpl (recomp bdCore/bdCore_bdTrulyRandom.cpp: 00926080 getRandomUByte8, 009260a0 getRandomUInt).
#include "bd/core/truly_random.hpp"

#include "bd/platform/platform_truly_random_win32.hpp"

namespace online_demonware::bd
{
TrulyRandomImpl& TrulyRandomImpl::get_instance()
{
    static TrulyRandomImpl instance;
    return instance;
}

void TrulyRandomImpl::get_random_ubyte8(uchar* out, uint length) { get_random_uchar8(out, length); }

uint TrulyRandomImpl::get_random_uint()
{
    uint value = 0;
    get_random_ubyte8(reinterpret_cast<uchar*>(&value), sizeof(value));
    return value;
}
} // namespace online_demonware::bd
