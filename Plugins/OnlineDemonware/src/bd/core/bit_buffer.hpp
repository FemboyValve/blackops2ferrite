// bdBitBuffer (chunk C1): bit granular buffer (LSB first inside each byte). Bit 0 of every buffer is the "type checked" flag;
// with it set every typed value is preceded by a 5 bit data type tag (writeRangedUInt32(type, 0, 31)).
#pragma once

#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

#include <vector>

namespace online_demonware::bd
{
class BitBuffer : public Referencable
{
public:
    // Empty buffer with room for `capacity_bits` bits; writes the type-check bit (1 when `type_checked`) and positions the reader after it.
    explicit BitBuffer(uint capacity_bits = 0, bool type_checked = false);
    // Wraps `num_bits` bits of `bits`. When `data_has_type_checked_bit` the first bit of the data is read as the flag, else the data is
    // appended after a cleared flag bit (type checking off).
    BitBuffer(const uchar* bits, uint num_bits, bool data_has_type_checked_bit);
    ~BitBuffer() override = default;

    bool get_type_check() const { return m_typeChecked; }
    void set_type_check(bool flag) { m_typeChecked = flag; }

    // Raw bits (retail writeBits/readBits). write_bits(…, 0) is a no-op (retail grows by a huge amount for numBits == 0 at position 0).
    void write_bits(const void* bits, uint num_bits);
    bool read_bits(void* bits, uint num_bits);

    void write_data_type(BitBufferDataType type);
    bool read_data_type(BitBufferDataType expected);

    void write_ranged_uint32(uint value, uint begin, uint end, bool type_checked);
    bool read_ranged_uint32(uint* value, uint begin, uint end, bool type_checked);

    // Typed 32 bit values (tag + 32 raw bits). write_uint32/write_int32 are completions: retail inlines them, same layout as read_*.
    void write_uint32(uint value);
    void write_int32(int value);
    bool read_uint32(uint* value);
    bool read_int32(int* value);

    // bdBitBuffer::typeToString: short name of a data type ("UInt32", "Blob", ... "Unknown Type").
    static void type_to_string(BitBufferDataType type, char* out, uint size);

    // Access to the serialized bytes (ceil(bits / 8) bytes) and the positions in bits.
    const uchar* get_data() const { return m_data.data(); }
    uint get_data_byte_size() const { return static_cast<uint>(m_data.size()); }
    uint get_write_position() const { return m_writePosition; }
    uint get_max_write_position() const { return m_maxWritePosition; }
    uint get_read_position() const { return m_readPosition; }
    bool has_failed_read() const { return m_failedRead; }

private:
    std::vector<uchar> m_data;
    uint m_writePosition = 0;
    uint m_maxWritePosition = 0;
    uint m_readPosition = 0;
    bool m_failedRead = false;
    bool m_typeChecked = false;
};
} // namespace online_demonware::bd
