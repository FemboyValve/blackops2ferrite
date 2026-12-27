// bdBitOperations (chunk C1): index of the highest set bit and next power of two (retail's exact bit tricks, kept as is).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class BitOperations
{
public:
    // Index (0 based) of the highest set bit; 0 for 0 and 1.
    static uint high_bit_number(uint value);
    // Smallest power of two >= value (retail: 0 -> 0, which the bit trick yields as well).
    static uint next_power_of_2(uint value);
};
} // namespace online_demonware::bd
