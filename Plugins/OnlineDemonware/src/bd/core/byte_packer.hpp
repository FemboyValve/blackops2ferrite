// bdBytePacker (chunk C1): bounded raw (host order) reads/writes into a caller buffer. Used by every packet and address layout.
//
// Calling convention of the retail functions (kept): (buffer, buffer_size, offset, uint* new_offset, ...). `*new_offset` is
// always set to offset + length (also on failure). A null buffer or null data pointer means "counting pass": nothing is copied and
// the call succeeds (bdByteBuffer uses this to measure a message before writing it).
#pragma once

#include "bd/core/types.hpp"

#include <cstring>

namespace online_demonware::bd
{
class BytePacker
{
public:
    static bool append_buffer(void* buffer, uint buffer_size, uint offset, uint* new_offset, const void* data, uint length);
    static bool remove_buffer(const void* buffer, uint buffer_size, uint offset, uint* new_offset, void* data, uint length);
    static bool skip_bytes(const void* buffer, uint buffer_size, uint offset, uint* new_offset, uint count);
    static bool rewind_bytes(const void* buffer, uint buffer_size, uint offset, uint* new_offset, uint count);

    // Encoded uint16: values < 0x80 take one byte (the value); larger values (up to 0x7fff) take two: first byte 0x80 | (value >> 8),
    // second byte value & 0xff. (The append side is derived from removeEncodedUInt16: Ghidra lost the stack bytes of
    // appendEncodedUInt16; the pair is round trip tested.)
    static bool append_encoded_uint16(void* buffer, uint buffer_size, uint offset, uint* new_offset, ushort value);
    static bool remove_encoded_uint16(const void* buffer, uint buffer_size, uint offset, uint* new_offset, ushort* value);

    template <class T>
    static bool append_basic_type(void* buffer, uint buffer_size, uint offset, uint* new_offset, const T& value)
    {
        return append_buffer(buffer, buffer_size, offset, new_offset, &value, static_cast<uint>(sizeof(T)));
    }
    template <class T>
    static bool remove_basic_type(const void* buffer, uint buffer_size, uint offset, uint* new_offset, T* value)
    {
        T local{};
        const bool ok = remove_buffer(buffer, buffer_size, offset, new_offset, &local, static_cast<uint>(sizeof(T)));
        if (ok) *value = local;
        return ok;
    }
};
} // namespace online_demonware::bd
