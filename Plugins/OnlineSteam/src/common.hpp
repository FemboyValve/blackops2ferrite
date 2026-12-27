// Shared helpers of the OnlineSteam platform: result building, flat event payloads, ids, text and a tiny settings reader.
#pragma once

#include "ferrite_online_platform_abi.h"

#include <cstdint>
#include <cstring>
#include <string>
#include <string_view>
#include <vector>

namespace online_steam
{
// ---- results ------------------------------------------------------------------------------------------------------------
inline FerriteOnlineResult make_result(uint32_t code, const char* message = nullptr, int64_t platform_code = 0,
    bool retryable = false, uint32_t retry_after_ms = 0)
{
    FerriteOnlineResult r;
    std::memset(&r, 0, sizeof(r));
    r.code = code;
    r.platform_code = platform_code;
    r.retryable = retryable ? 1 : 0;
    r.retry_after_ms = retry_after_ms;
    if (message != nullptr)
    {
        std::strncpy(r.message, message, sizeof(r.message) - 1);
        r.message[sizeof(r.message) - 1] = '\0';
    }
    return r;
}

inline void set_result(FerriteOnlineResult* out, uint32_t code, const char* message = nullptr, int64_t platform_code = 0,
    bool retryable = false)
{
    if (out != nullptr) *out = make_result(code, message, platform_code, retryable);
}

// ---- flat self-relative event payloads (contract: spans from the payload start, 8-byte aligned offsets) ------------------
class PayloadBuilder
{
public:
    // Reserves size zeroed bytes at an 8-byte aligned offset and returns the offset.
    uint32_t reserve(uint32_t size)
    {
        const size_t aligned = (buf_.size() + 7u) & ~static_cast<size_t>(7u);
        buf_.resize(aligned + size, 0);
        return static_cast<uint32_t>(aligned);
    }
    template <class T> uint32_t reserve_struct() { return reserve(static_cast<uint32_t>(sizeof(T))); }
    template <class T> uint32_t reserve_array(uint32_t count) { return reserve(static_cast<uint32_t>(sizeof(T)) * count); }

    FerriteOnlineSpan add_bytes(const void* data, uint32_t size)
    {
        if (data == nullptr || size == 0) return FerriteOnlineSpan{0, 0};
        const uint32_t offset = reserve(size);
        std::memcpy(buf_.data() + offset, data, size);
        return FerriteOnlineSpan{offset, size};
    }
    FerriteOnlineSpan add_string(std::string_view text) { return add_bytes(text.data(), static_cast<uint32_t>(text.size())); }
    FerriteOnlineSpan add_struct(const void* data, uint32_t size) { return add_bytes(data, size); }

    template <class T> void write(uint32_t offset, const T& value) { std::memcpy(buf_.data() + offset, &value, sizeof(T)); }
    template <class T> void write_element(uint32_t array_offset, uint32_t index, const T& value)
    {
        std::memcpy(buf_.data() + array_offset + static_cast<size_t>(index) * sizeof(T), &value, sizeof(T));
    }

    const uint8_t* data() const { return buf_.empty() ? nullptr : buf_.data(); }
    uint32_t size() const { return static_cast<uint32_t>(buf_.size()); }

private:
    std::vector<uint8_t> buf_;
};

// ---- ids: a SteamID64 / lobby id is 8 bytes little-endian ---------------------------------------------------------------
inline FerriteOnlineUserId make_user_id(uint16_t platform, uint64_t steam_id)
{
    FerriteOnlineUserId id;
    std::memset(&id, 0, sizeof(id));
    id.struct_size = sizeof(id);
    id.platform = platform;
    id.size = 8;
    for (int i = 0; i < 8; ++i) id.bytes[i] = static_cast<uint8_t>((steam_id >> (8 * i)) & 0xFFu);
    return id;
}
inline FerriteOnlineSessionId make_session_id(uint16_t platform, uint64_t lobby_id)
{
    FerriteOnlineSessionId id;
    std::memset(&id, 0, sizeof(id));
    id.struct_size = sizeof(id);
    id.platform = platform;
    id.size = 8;
    for (int i = 0; i < 8; ++i) id.bytes[i] = static_cast<uint8_t>((lobby_id >> (8 * i)) & 0xFFu);
    return id;
}
// 0 when the id is not an 8 byte id.
inline uint64_t steam_id_from_bytes(const uint8_t* bytes, uint16_t size)
{
    if (size != 8) return 0;
    uint64_t v = 0;
    for (int i = 0; i < 8; ++i) v |= static_cast<uint64_t>(bytes[i]) << (8 * i);
    return v;
}
inline uint64_t steam_id_of(const FerriteOnlineUserId& id) { return steam_id_from_bytes(id.bytes, id.size); }
inline uint64_t lobby_id_of(const FerriteOnlineSessionId& id) { return steam_id_from_bytes(id.bytes, id.size); }

// ---- text ---------------------------------------------------------------------------------------------------------------
inline std::string to_string(FerriteOnlineStr s) { return (s.data != nullptr && s.size != 0) ? std::string(s.data, s.size) : std::string(); }

// Copies text into a caller buffer: *needed = text.size() + 1 (with the terminating NUL). OK when it fits; otherwise
// INVALID_ARGUMENT and the buffer is untouched.
inline uint32_t write_text(std::string_view text, char* buffer, uint32_t capacity, uint32_t* needed)
{
    const uint32_t required = static_cast<uint32_t>(text.size()) + 1u;
    if (needed != nullptr) *needed = required;
    if (buffer == nullptr || capacity < required) return FERRITE_ONLINE_INVALID_ARGUMENT;
    std::memcpy(buffer, text.data(), text.size());
    buffer[text.size()] = '\0';
    return FERRITE_ONLINE_OK;
}

inline uint32_t fnv1a32(std::string_view text)
{
    uint32_t h = 2166136261u;
    for (const char c : text) { h ^= static_cast<uint8_t>(c); h *= 16777619u; }
    return h;
}

// ---- minimal settings_json reader (flat or nested; the first "Key" wins) ------------------------------------------------
bool json_find_int(std::string_view json, std::string_view key, int64_t& out);
bool json_find_bool(std::string_view json, std::string_view key, bool& out);
} // namespace online_steam
