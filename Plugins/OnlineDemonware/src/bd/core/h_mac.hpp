// bdHMac (chunk C1): abstract HMAC. Header only.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class HMac
{
public:
    virtual ~HMac() = default;
    virtual bool process(const uchar* data, uint length) = 0;
    // Finishes the MAC: `*length` is the capacity on entry and the MAC size on exit.
    virtual bool get_data(uchar* destination, uint* length) = 0;
};
} // namespace online_demonware::bd
