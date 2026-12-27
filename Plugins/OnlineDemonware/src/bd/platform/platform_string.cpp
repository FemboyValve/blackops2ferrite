// bdPlatformString (recomp bdPlatform/bdPlatform_bdPlatformString.cpp: 00948220 bdStrGetToken, 009482c0 bdDelimSubstr).
// The recomp comment on bdStrGetToken: retail keeps strspn() and strcspn() in stack slots across the memcpy; the lead and the
// token length must be captured before the copy (here they simply are locals).
#include "bd/platform/platform_string.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
bool equal_ignore_case(const char* a, const char* b)
{
    for (;; ++a, ++b)
    {
        unsigned char ca = static_cast<unsigned char>(*a);
        unsigned char cb = static_cast<unsigned char>(*b);
        if (ca >= 'A' && ca <= 'Z') ca = static_cast<unsigned char>(ca + 32);
        if (cb >= 'A' && cb <= 'Z') cb = static_cast<unsigned char>(cb + 32);
        if (ca != cb) return false;
        if (ca == 0) return true;
    }
}
} // namespace

uint str_get_token(const char* source, const char* delimiters, char* token, uint token_size, const char** next)
{
    if (source == nullptr) return 0;
    const std::size_t lead = std::strspn(source, delimiters);
    const char* start = source + lead;
    const std::size_t length = std::strcspn(start, delimiters);
    if (token != nullptr && token_size != 0)
    {
        std::size_t copy = length + 1 < token_size ? length + 1 : token_size;
        const std::size_t available = std::strlen(start);
        if (copy - 1 > available) copy = available + 1;
        std::memcpy(token, start, copy - 1);
        token[copy - 1] = '\0';
    }
    if (next != nullptr) *next = source + lead + length;
    return static_cast<uint>(length);
}

bool delim_substr(const char* text, const char* prefix, const char* delimiters)
{
    const char* text_cursor = text;
    const char* prefix_cursor = prefix;
    bool matches = true;
    uint prefix_length = 0;
    do
    {
        char prefix_token[64] = {};
        prefix_length = str_get_token(prefix_cursor, delimiters, prefix_token, sizeof(prefix_token), &prefix_cursor);
        if (prefix_length < 64 && prefix_length != 0)
        {
            char text_token[64] = {};
            const uint text_length = str_get_token(text_cursor, delimiters, text_token, sizeof(text_token), &text_cursor);
            if (text_length < 64) matches = equal_ignore_case(prefix_token, text_token);
        }
    } while (matches && prefix_length != 0);
    return matches;
}
} // namespace online_demonware::bd
