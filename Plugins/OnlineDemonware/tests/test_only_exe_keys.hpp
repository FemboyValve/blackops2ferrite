// TEST ONLY. Owner decision ("put in the repo as a test"): the SDK placeholder defaults of the Demonware auth constants, as found in the data
// of the installed Steam clients (t6mp 00BFB308..00BFB32B, t6zm 00BF8F18..00BF8F3B). They are placeholders ("DE AD BE EF" pattern), NOT secrets,
// and are used ONLY by the unit tests so they can run without the game installed. Nothing in src/ includes this header; the plugin always reads
// the values from the installed game (src/bd/core/exe_keys.*). Do not add real key material here.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd::test_only
{
inline constexpr uchar kLicenseKey[24] = {0xDE, 0xAD, 0xBE, 0xEF, 0xDE, 0xAD, 0xBE, 0xEF, 0xDE, 0xAD, 0xBE, 0xEF,
    0xDE, 0xAD, 0xBE, 0xEF, 0, 0, 0, 0, 0, 0, 0, 0};
inline constexpr uint kMagicNumber = 0xEFBDADDEu; // bytes DE AD BD EF
inline constexpr ulong64 kLicenseId = 0;
} // namespace online_demonware::bd::test_only
