// bdPlatformString (chunk C1): token helpers used by the log subscriber channel matching.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdStrGetToken: skips leading delimiters of `source`, copies the next token (up to the next delimiter) into `token`
// (capacity `token_size`, always NUL terminated when token_size != 0), stores the end of the token in `*next` (when not null) and
// returns the token length (not the copied length). Returns 0 and leaves `*next` untouched when `source` is null.
uint str_get_token(const char* source, const char* delimiters, char* token, uint token_size, const char** next);

// bdDelimSubstr: true when every token of `prefix` equals (ASCII case insensitive, tokens of up to 63 characters) the
// corresponding leading token of `text`, so the channel "core/bytebuffer" matches the registered channel "core".
bool delim_substr(const char* text, const char* prefix, const char* delimiters);
} // namespace online_demonware::bd
