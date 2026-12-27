// bdDTLSData (recomp bdSocket_bdDTLSData.cpp: 00959e50 / 00959df0 header forms, 0095a100 payload deserialize, 00959ee0 payload serialize).
#include "bd/dtls/dtls_data.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/security_id.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
bool DTLSData::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (DTLSHeader::serialize(data, size, offset, new_offset) && BytePacker::append_buffer(data, size, *new_offset, new_offset, m_hmac, kHmacSize)) return true;
    *new_offset = offset;
    return false;
}

bool DTLSData::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (DTLSHeader::deserialize(data, size, offset, new_offset) && BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_hmac, kHmacSize)) return true;
    *new_offset = offset;
    return false;
}

bool DTLSData::serialize(void* out_data, uint out_size, uint out_offset, uint* out_new_offset, const SequenceNumber* last_sequence_number,
    const uchar* shared_key, const uchar* in_data, uint in_size, Cypher* cypher, const SecurityID& sec_id)
{
    (void)last_sequence_number;
    (void)cypher;
    ushort prefix_length = 0;
    uint in_offset = 0;
    bool header_ok = false;
    if (BytePacker::remove_buffer(in_data, in_size, 0, &in_offset, &prefix_length, 2))
    {
        // the first call only positions the offset behind header, key tag and length; the real key tag is written by the second call
        if (serialize(out_data, out_size, out_offset, out_new_offset))
        {
            header_ok = BytePacker::append_buffer(out_data, out_size, *out_new_offset, out_new_offset, &prefix_length, 2);
        }
    }
    const uint prefix = prefix_length;
    const uint padded = (prefix + 7) & ~7u;
    const uint start = *out_new_offset;
    if (in_size < in_offset || in_size < in_offset + prefix || in_size < prefix + 2)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Packet format is invalid.");
        *out_new_offset = out_offset;
        return false;
    }
    const uint rest = (in_size - prefix) - 2;
    if (!header_ok || out_size < (start - out_offset) + padded + rest)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Insufficient space in the destination buffer.");
        *out_new_offset = out_offset;
        return false;
    }
    uchar* destination = static_cast<uchar*>(out_data) + start;
    std::memcpy(destination, in_data + in_offset, prefix);
    std::memset(destination + prefix, 0x01, padded - prefix);
    std::memcpy(destination + padded, in_data + in_offset + prefix, rest);
    for (uint block = 0; block < padded; block += 8)
    {
        for (uint index = 0; index < 8; ++index) destination[block + index] = static_cast<uchar>(destination[block + index] ^ sec_id.ab[index]);
    }
    std::memcpy(m_hmac, shared_key, kHmacSize);
    if (serialize(out_data, out_size, out_offset, out_new_offset))
    {
        *out_new_offset = start + padded + rest;
        return true;
    }
    *out_new_offset = out_offset;
    return false;
}

bool DTLSData::deserialize(const void* in_data, uint in_size, uint in_offset, uint* in_new_offset, const SequenceNumber* last_sequence_number,
    const uchar* shared_key, uchar* out_data, uint out_max_size, uint* out_size, Cypher* cypher, const SecurityID& sec_id)
{
    (void)last_sequence_number;
    (void)cypher;
    ushort prefix_length = 0;
    if (!deserialize(in_data, in_size, in_offset, in_new_offset) || !BytePacker::remove_buffer(in_data, in_size, *in_new_offset, in_new_offset, &prefix_length, 2))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Failed to deserialize header.");
        *in_new_offset = in_offset;
        *out_size = 0;
        return false;
    }
    const uint prefix = prefix_length;
    const uint padded = (prefix + 7) & ~7u;
    const uint position = *in_new_offset;
    if (in_size < position || in_size - position < padded)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Truncated packet.");
        *in_new_offset = in_offset;
        *out_size = 0;
        return false;
    }
    const uint rest = (in_size - position) - padded;
    const uchar* encrypted = static_cast<const uchar*>(in_data) + position;
    const uchar* plain = encrypted + padded;
    *out_size = prefix + 2 + rest;
    if (out_max_size < *out_size + 8)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Insufficient space in the destination buffer.");
        *in_new_offset = in_offset;
        *out_size = 0;
        return false;
    }
    if (bd_memcmp(m_hmac, shared_key, kHmacSize) != 0)
    {
        *in_new_offset = in_offset;
        *out_size = 0;
        return false;
    }
    uchar* destination = out_data + 2;
    for (uint block = 0; block < padded; block += 8)
    {
        for (uint index = 0; index < 8; ++index) destination[block + index] = static_cast<uchar>(encrypted[block + index] ^ sec_id.ab[index]);
    }
    std::memmove(destination + prefix, plain, rest); // the router decrypts in place: destination < source, the regions may overlap
    uint length_offset = 0;
    if (BytePacker::append_buffer(out_data, out_max_size, 0, &length_offset, &prefix_length, 2)) return true;
    BD_LOG(LogType::Warning, "warn/", "bdSocket/dtls", "Decryption failed.");
    *in_new_offset = in_offset;
    *out_size = 0;
    return false;
}
} // namespace online_demonware::bd
