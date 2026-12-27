// bdBase64 (chunk C1): standard base64 encoder with '=' padding (the alphabet is the retail "cvt" table: A-Z a-z 0-9 + /).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Base64
{
public:
    // `out` must hold encoded_size(length) bytes; the result is NUL terminated.
    static void encode(const uchar* in, char* out, uint length);
    static uint encoded_size(uint length) { return ((length + 2) / 3) * 4 + 1; }
};
} // namespace online_demonware::bd
