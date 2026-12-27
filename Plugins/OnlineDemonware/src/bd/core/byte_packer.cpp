// bdBytePacker (recomp bdCore/bdCore_bdBytePacker.cpp: 00927a90 appendBuffer, 00927b20 removeBuffer, 00927ba0 skipBytes,
// 00927bc0 rewindBytes, 00927c30 appendEncodedUInt16, 00927cc0 removeEncodedUInt16, 00927bf0 removeBasicType<uchar>).
#include "bd/core/byte_packer.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool BytePacker::append_buffer(void* buffer, uint buffer_size, uint offset, uint* new_offset, const void* data, uint length)
{
    const uint end = offset + length;
    *new_offset = end;
    if (buffer == nullptr || data == nullptr) return true;
    if (buffer_size < end)
        BD_LOG(LogType::Warning, "warn/", "byte packer", "Not enough room left to write %u bytes.", length);
    if (buffer_size < offset || buffer_size < end) return false;
    std::memmove(static_cast<uchar*>(buffer) + offset, data, length);
    return true;
}

bool BytePacker::remove_buffer(const void* buffer, uint buffer_size, uint offset, uint* new_offset, void* data, uint length)
{
    *new_offset = offset + length;
    if (data == nullptr || buffer == nullptr) return true;
    if (buffer_size < offset + length)
    {
        BD_LOG(LogType::Warning, "warn/", "byte packer", "Not enough data left to read %u bytes.", length);
        return false;
    }
    if (offset > buffer_size) return false;
    std::memmove(data, static_cast<const uchar*>(buffer) + offset, length);
    return true;
}

bool BytePacker::skip_bytes(const void* buffer, uint buffer_size, uint offset, uint* new_offset, uint count)
{
    *new_offset = offset + count;
    return buffer != nullptr && offset + count <= buffer_size;
}

bool BytePacker::rewind_bytes(const void* buffer, uint, uint offset, uint* new_offset, uint count)
{
    *new_offset = offset - count;
    return buffer != nullptr && count <= offset;
}

bool BytePacker::append_encoded_uint16(void* buffer, uint buffer_size, uint offset, uint* new_offset, ushort value)
{
    if (value < 0x80)
    {
        const uchar single = static_cast<uchar>(value);
        return append_buffer(buffer, buffer_size, offset, new_offset, &single, 1);
    }
    const uchar high = static_cast<uchar>(0x80 | ((value >> 8) & 0x7f));
    const uchar low = static_cast<uchar>(value & 0xff);
    if (!append_buffer(buffer, buffer_size, offset, new_offset, &high, 1)) return false;
    return append_buffer(buffer, buffer_size, *new_offset, new_offset, &low, 1);
}

bool BytePacker::remove_encoded_uint16(const void* buffer, uint buffer_size, uint offset, uint* new_offset, ushort* value)
{
    uchar first = 0;
    if (!remove_buffer(buffer, buffer_size, offset, new_offset, &first, 1))
    {
        *value = 0;
        return false;
    }
    if (first <= 0x7f)
    {
        *value = first;
        return true;
    }
    const uchar high = static_cast<uchar>(first & 0x7f); // retail clears bit 7 of the first byte
    uchar low = 0;
    const bool ok = remove_buffer(buffer, buffer_size, *new_offset, new_offset, &low, 1);
    *value = static_cast<ushort>(high * 0x100 + (ok ? low : 0));
    return ok;
}
} // namespace online_demonware::bd
