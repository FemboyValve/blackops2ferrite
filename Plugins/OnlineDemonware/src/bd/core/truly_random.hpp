// bdTrulyRandomImpl / bdSingleton<bdTrulyRandomImpl> (chunk C1): operating system entropy behind the retail names.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class TrulyRandomImpl
{
public:
    // bdSingleton<bdTrulyRandomImpl>::getInstance()
    static TrulyRandomImpl& get_instance();
    void get_random_ubyte8(uchar* out, uint length);
    uint get_random_uint();
};
} // namespace online_demonware::bd
