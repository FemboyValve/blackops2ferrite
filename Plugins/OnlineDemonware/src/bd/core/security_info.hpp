// bdSecurityInfo (chunk C1): hex formatting of security ids and keys for logs. Never log a SecurityKey outside developer diagnostics.
#pragma once

#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class SecurityInfo
{
public:
    // "%02hhx" per byte with a space every four bytes ("01010101 01010101"); returns the written length, 0 on failure/truncation.
    static uint buffer_to_string(const uchar* buffer, uint length, char* out, uint out_size);
    static uint to_string(const SecurityID& id, char* out, uint out_size);
    static uint to_string(const SecurityKey& key, char* out, uint out_size);
};
} // namespace online_demonware::bd
