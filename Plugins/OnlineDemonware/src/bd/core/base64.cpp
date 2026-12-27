// bdBase64::encode (recomp bdCore/bdCore_bdBase64.cpp: 009279b0). The alphabet constant is the public base64 alphabet.
#include "bd/core/base64.hpp"

namespace online_demonware::bd
{
void Base64::encode(const uchar* in, char* out, uint length)
{
    static constexpr char kAlphabet[] = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    uint o = 0;
    for (uint i = 0; i < length; i += 3)
    {
        out[o++] = kAlphabet[in[i] >> 2];
        uint second = (in[i] & 0x3u) << 4;
        if (i + 1 < length) second |= (in[i + 1] >> 4) & 0xfu;
        out[o++] = kAlphabet[second];
        if (i + 1 < length)
        {
            uint third = (in[i + 1] & 0xfu) << 2;
            if (i + 2 < length) third |= (in[i + 2] >> 6) & 0x3u;
            out[o++] = kAlphabet[third];
        }
        else out[o++] = '=';
        if (i + 2 < length) out[o++] = kAlphabet[in[i + 2] & 0x3fu];
        else out[o++] = '=';
    }
    out[o] = '\0';
}
} // namespace online_demonware::bd
