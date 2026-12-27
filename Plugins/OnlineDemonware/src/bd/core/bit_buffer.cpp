// bdBitBuffer (recomp bdCore/bdCore_bdBitBuffer.cpp: 00928440 bdBitBuffer(capacityBits,typeChecked), 00928500 bdBitBuffer(bits,numBits,flag),
// 009280f0 ~bdBitBuffer, 00927d70 getTypeCheck, 00927d60 setTypeCheck, 00928320 writeBits, 00927e80 readBits, 00928670 writeDataType,
// 00927f70 readDataType, 009285d0 writeRangedUInt32, 00928160 readRangedUInt32, 00928070 readInt32, 009280b0 readUInt32,
// 00927d80 typeToString, 00928010 bdFastArray<uchar>::ensureCapacity, 00928270 bdFastArray<uchar>::pushBack).
// Deviations: the byte array is a std::vector (zero filled growth; retail leaves the bytes between the old end and the last written
// byte uninitialised until written); write_bits(…, 0) returns at once.
#include "bd/core/bit_buffer.hpp"

#include "bd/core/bit_operations.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>

namespace online_demonware::bd
{
BitBuffer::BitBuffer(uint capacity_bits, bool type_checked)
{
    m_data.reserve((capacity_bits >> 3) + ((capacity_bits & 7) != 0 ? 1u : 0u));
    m_typeChecked = type_checked;
    const uchar flag = type_checked ? 0xff : 0x00;
    write_bits(&flag, 1);
    m_readPosition = 1;
}

BitBuffer::BitBuffer(const uchar* bits, uint num_bits, bool data_has_type_checked_bit)
{
    if (data_has_type_checked_bit && num_bits != 0)
    {
        m_data.assign(bits, bits + (num_bits >> 3) + ((num_bits & 7) != 0 ? 1u : 0u));
        m_writePosition = num_bits;
        m_maxWritePosition = num_bits;
        uchar flag = 0;
        read_bits(&flag, 1);
        m_typeChecked = flag != 0;
    }
    else
    {
        const uchar flag = 0;
        write_bits(&flag, 1);
        write_bits(bits, num_bits);
        m_readPosition = 1;
    }
}

void BitBuffer::write_bits(const void* bits, uint num_bits)
{
    if (num_bits == 0) return;
    const uchar* source = static_cast<const uchar*>(bits);
    const uint last_byte = (num_bits - 1 + m_writePosition) >> 3;
    if (m_data.size() <= last_byte) m_data.resize(last_byte + 1, 0);
    uint remaining = num_bits;
    do
    {
        const uint bit_offset = m_writePosition & 7;
        const uint room = 8 - bit_offset;
        const uint take = std::min(remaining, room);
        const uint keep_mask = ((0xffu << (take + bit_offset)) | (0xffu >> room)) & 0xffu;
        uchar& target = m_data[m_writePosition >> 3];
        const uint consumed = num_bits - remaining;
        const uint source_index = consumed >> 3;
        const uint source_bit = consumed & 7;
        const uint next = source_index < ((num_bits - 1) >> 3) ? source[source_index + 1] : 0u;
        const uint shifted = ((static_cast<uint>(source[source_index]) >> source_bit) | (next << (8 - source_bit))) << bit_offset;
        target = static_cast<uchar>((shifted & ~keep_mask) | (target & keep_mask));
        m_writePosition += take;
        remaining -= take;
        m_maxWritePosition = std::max(m_maxWritePosition, m_writePosition);
    } while (remaining != 0);
}

bool BitBuffer::read_bits(void* bits, uint num_bits)
{
    if (num_bits == 0) return true;
    if (m_maxWritePosition < m_readPosition + num_bits)
    {
        m_failedRead = true;
        return false;
    }
    uchar* out = static_cast<uchar*>(bits);
    uint index = m_readPosition >> 3;
    while (index < m_data.size())
    {
        const uint chunk = num_bits > 7 ? 8u : num_bits;
        uint value = m_data[index];
        const uint bit_offset = m_readPosition & 7;
        ++index;
        const uint width_mask = 0xffu >> (8 - chunk);
        if (bit_offset + chunk < 9) value = width_mask & (value >> bit_offset);
        else
        {
            if (m_data.size() <= index) break;
            value = (((static_cast<uint>(m_data[index]) << (8 - bit_offset)) | (value >> bit_offset)) & width_mask);
        }
        *out++ = static_cast<uchar>(value);
        m_readPosition += chunk;
        num_bits -= chunk;
        if (num_bits == 0) return true;
    }
    m_failedRead = true;
    return false;
}

void BitBuffer::write_data_type(BitBufferDataType type)
{
    if (m_typeChecked) write_ranged_uint32(static_cast<uint>(type), 0, 0x1f, false);
}

bool BitBuffer::read_data_type(BitBufferDataType expected)
{
    if (!m_typeChecked) return true;
    uint type = 0;
    if (!read_ranged_uint32(&type, 0, 0x1f, false)) return false;
    if (type == static_cast<uint>(expected)) return true;
    char expected_name[40];
    char received_name[40];
    type_to_string(expected, expected_name, sizeof(expected_name));
    type_to_string(static_cast<BitBufferDataType>(type), received_name, sizeof(received_name));
    BD_LOG(LogType::Error, "err/", "bdCore/bitBuffer", "Expected: %s , read: %s ", expected_name, received_name);
    return false;
}

void BitBuffer::write_ranged_uint32(uint value, uint begin, uint end, bool type_checked)
{
    if (type_checked && m_typeChecked)
    {
        write_data_type(BitBufferDataType::RangedUnsignedInteger32);
        write_data_type(BitBufferDataType::UnsignedInteger32);
        write_bits(&begin, 32);
        write_data_type(BitBufferDataType::UnsignedInteger32);
        write_bits(&end, 32);
    }
    const uint range = end - begin;
    if (range != 0)
    {
        const uint width = BitOperations::high_bit_number(range) + 1;
        const uint clamped = value > end ? end : (value < begin ? begin : value);
        const uint encoded = clamped - begin;
        write_bits(&encoded, width);
    }
}

bool BitBuffer::read_ranged_uint32(uint* value, uint begin, uint end, bool type_checked)
{
    if (type_checked && m_typeChecked)
    {
        uint received_begin = 0;
        uint received_end = 0;
        if (!read_data_type(BitBufferDataType::RangedUnsignedInteger32) || !read_uint32(&received_begin) || !read_uint32(&received_end))
            return false;
        if (begin != received_begin || end != received_end)
            BD_LOG(LogType::Error, "err/", "bdCore/bitBuffer", "Range error. Expected: (%u,%u), read: (%u,%u)", begin, end, received_begin,
                received_end);
    }
    const uint range = end - begin;
    const uint width = range != 0 ? BitOperations::high_bit_number(range) + 1 : 0;
    uint raw = 0;
    if (!read_bits(&raw, width)) return false;
    raw += begin;
    *value = raw > end ? end : (raw < begin ? begin : raw);
    return true;
}

void BitBuffer::write_uint32(uint value)
{
    write_data_type(BitBufferDataType::UnsignedInteger32);
    write_bits(&value, 32);
}

void BitBuffer::write_int32(int value)
{
    write_data_type(BitBufferDataType::SignedInteger32);
    write_bits(&value, 32);
}

bool BitBuffer::read_uint32(uint* value)
{
    uint raw = 0;
    if (!read_data_type(BitBufferDataType::UnsignedInteger32) || !read_bits(&raw, 32)) return false;
    *value = raw;
    return true;
}

bool BitBuffer::read_int32(int* value)
{
    int raw = 0;
    if (!read_data_type(BitBufferDataType::SignedInteger32) || !read_bits(&raw, 32)) return false;
    *value = raw;
    return true;
}

void BitBuffer::type_to_string(BitBufferDataType type, char* out, uint size)
{
    static constexpr const char* names[] = {"NoType", "Bool", "Char8", "UChar8", "WChar16", "Int16", "UInt16", "Int32", "UInt32", "Int64",
        "UInt64", "RangedInt32", "RangeUInt32", "Float32", "Float64", "RangeFloat32", "String", "String", "MultiByteString", "Blob", "NaN",
        "FullType", "Unknown Type"};
    if (out == nullptr || size == 0) return;
    const int value = static_cast<int>(type);
    const int index = value < 0 ? 0 : (value > 22 ? 22 : value);
    const char* name = names[index];
    uint i = 0;
    while (i < size - 1 && name[i] != '\0')
    {
        out[i] = name[i];
        ++i;
    }
    out[i] = '\0';
}
} // namespace online_demonware::bd
