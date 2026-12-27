// bdBitOperations (recomp bdCore/bdCore_bdBitOperations.cpp: 00929120 highBitNumber, 009290e0 nextPowerOf2).
#include "bd/core/bit_operations.hpp"

namespace online_demonware::bd
{
uint BitOperations::high_bit_number(uint value)
{
    uint result = (value & 0xffff0000u) != 0 ? 0x10u : 0u;
    uint rest = value >> result;
    if ((rest & 0xff00u) != 0)
    {
        result |= 8;
        rest >>= 8;
    }
    if ((rest & 0xf0u) != 0)
    {
        result |= 4;
        rest >>= 4;
    }
    if ((rest & 0xcu) != 0)
    {
        result |= 2;
        rest >>= 2;
    }
    return (rest >> 1) | result;
}

uint BitOperations::next_power_of_2(uint value)
{
    uint folded = (value >> 1) | value;
    folded |= folded >> 2;
    folded |= folded >> 4;
    folded |= folded >> 8;
    folded |= folded >> 16;
    folded &= ~(folded >> 1); // highest set bit only
    if (folded != value) folded *= 2;
    return folded;
}
} // namespace online_demonware::bd
