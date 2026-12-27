// bdByteBuffer (recomp bdCore/bdCore_bdByteBuffer.cpp: 00926bb0 ~bdByteBuffer, 00926c30 allocateBuffer, 00926a00 getDataSize,
// 00926a80 read, 00926a10 write, 00926b10 readDataType, 00926af0 writeDataType, 00927190 readAndAllocateBlob, 00927540 readArrayStart,
// 009274d0 writeArrayStart, 00926a70 writeArrayEnd, 00927100 readBlob, 00927430 writeBlob, 00926e60 readBool, 00927240 writeBool,
// 00927050 readFloat32, 00926e00 writeFloat32, 00926ef0 readInt32, 009272c0 writeInt32, 00926f90 readInt64, 00926d40 writeInt64,
// 009270a0 readString, 00927360 writeString, 00927480 readUByte8, 00927280 writeUByte8, 00926ea0 readUInt16, 00926c80 writeUInt16,
// 00926f40 readUInt32, 00927310 writeUInt32, 00926ff0 readUInt64, 00926da0 writeUInt64, 00926cc0 writeNAN, 00926d00 writeNoType).
// The constructors are inlined in retail and are the SDK's (size, typeChecked) / (data, size, typeChecked) forms.
#include "bd/core/byte_buffer.hpp"

#include "bd/core/bit_buffer.hpp"
#include "bd/core/byte_packer.hpp"
#include "bd/core/memory.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr float kFloatNanSentinel = 2147483648.0f; // retail compares against the float constant 0x4f000000
}

ByteBuffer::ByteBuffer(uint size, bool type_checked)
    : m_size(size), m_data(nullptr), m_readPtr(nullptr), m_writePtr(nullptr), m_typeChecked(type_checked), m_typeCheckedCopy(type_checked),
      m_allocatedData(false)
{
}

ByteBuffer::ByteBuffer(uchar* data, uint size, bool type_checked)
    : m_size(size), m_data(data), m_readPtr(data), m_writePtr(data), m_typeChecked(type_checked), m_typeCheckedCopy(type_checked),
      m_allocatedData(false)
{
}

ByteBuffer::~ByteBuffer()
{
    if (m_data != nullptr && m_allocatedData) Memory::deallocate(m_data);
    m_data = nullptr;
    m_readPtr = nullptr;
    m_writePtr = nullptr;
}

void ByteBuffer::allocate_buffer()
{
    if (m_data != nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "core/bytebuffer", "Buffer already allocated.");
        return;
    }
    m_data = static_cast<uchar*>(Memory::allocate(m_size));
    m_allocatedData = true;
    m_writePtr = m_data;
    m_readPtr = m_data;
}

void ByteBuffer::set_data_size(uint bytes)
{
    if (m_data != nullptr && bytes <= m_size) m_writePtr = m_data + bytes;
}

bool ByteBuffer::read(void* data, uint size)
{
    const uint remaining = get_remaining_read();
    if (size <= remaining)
    {
        uint new_offset = 0;
        const bool ok = BytePacker::remove_buffer(m_readPtr, remaining, 0, &new_offset, data, size);
        if (m_readPtr != nullptr) m_readPtr += size;
        return ok;
    }
    BD_LOG(LogType::Warning, "warn/", "core/bytebuffer", "Could not read data from buffer. Insufficient data available.\n");
    return false;
}

bool ByteBuffer::write(const void* data, uint size)
{
    if (m_data == nullptr)
    {
        m_size += size; // counting pass
        return true;
    }
    const uint remaining = static_cast<uint>(m_data + m_size - m_writePtr); // m_data is non-null here
    if (size > remaining) return false;
    uint new_offset = 0;
    const bool ok = BytePacker::append_buffer(m_writePtr, remaining, 0, &new_offset, data, size);
    if (ok) m_writePtr += size;
    return ok;
}

bool ByteBuffer::read_data_type(BitBufferDataType expected)
{
    if (!m_typeChecked) return true;
    uchar type = 0;
    if (!read(&type, 1)) return false;
    if (type == static_cast<uchar>(expected)) return true;
    char expected_name[40];
    char received_name[40];
    BitBuffer::type_to_string(expected, expected_name, sizeof(expected_name));
    BitBuffer::type_to_string(static_cast<BitBufferDataType>(type), received_name, sizeof(received_name));
    BD_LOG(LogType::Error, "err/", "core/bytebuffer", "Expected: %s , read: %s ", expected_name, received_name);
    return false;
}

bool ByteBuffer::write_data_type(BitBufferDataType type)
{
    const uchar value = static_cast<uchar>(type);
    return !m_typeChecked || write(&value, 1);
}

bool ByteBuffer::read_bool(bool* value)
{
    if (!read_data_type(BitBufferDataType::Bool)) return false;
    uchar raw = 0;
    const bool ok = read(&raw, 1);
    if (ok) *value = raw != 0;
    return ok;
}

bool ByteBuffer::read_int32(int* value)
{
    int raw = 0;
    if (!read_data_type(BitBufferDataType::SignedInteger32) || !read(&raw, 4)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_int64(longlong* value)
{
    longlong raw = 0;
    if (!read_data_type(BitBufferDataType::SignedInteger64) || !read(&raw, 8)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_uint16(ushort* value)
{
    ushort raw = 0;
    if (!read_data_type(BitBufferDataType::UnsignedInteger16) || !read(&raw, 2)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_uint32(uint* value)
{
    uint raw = 0;
    if (!read_data_type(BitBufferDataType::UnsignedInteger32) || !read(&raw, 4)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_uint64(ulong64* value)
{
    ulong64 raw = 0;
    if (!read_data_type(BitBufferDataType::UnsignedInteger64) || !read(&raw, 8)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_ubyte8(uchar* value)
{
    uchar raw = 0;
    if (!read_data_type(BitBufferDataType::UnsignedChar8) || !read(&raw, 1)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_float32(float* value)
{
    float raw = 0.0f;
    if (!read_data_type(BitBufferDataType::Float32) || !read(&raw, 4)) return false;
    *value = raw;
    return true;
}

bool ByteBuffer::read_string(char* text, uint max_length)
{
    bool ok = read_data_type(BitBufferDataType::SignedChar8String);
    if (ok && text != nullptr)
    {
        uint index = 0;
        for (;;)
        {
            char c = 0;
            ok = read(&c, 1);
            if (index < max_length) text[index] = c;
            if (!ok || c == '\0') break;
            ++index;
        }
        if (max_length != 0) text[max_length - 1] = '\0';
    }
    return ok;
}

bool ByteBuffer::read_blob(uchar* blob, uint* length)
{
    if (!read_data_type(BitBufferDataType::Blob)) return false;
    uint wire_size = 0;
    bool ok = read_uint32(&wire_size);
    if (ok && blob != nullptr)
    {
        const uint capacity = *length;
        ok = read(blob, wire_size < capacity ? wire_size : capacity);
        if (wire_size > capacity)
            BD_LOG(LogType::Warning, "warn/", "core/bytebuffer", "Reading BLOB (%u bytes) buffer too small (%u bytes).", wire_size, capacity);
    }
    *length = wire_size;
    return ok;
}

bool ByteBuffer::read_and_allocate_blob(uchar** blob, uint* length)
{
    uchar* data = nullptr;
    uint size = 0;
    if (read_data_type(BitBufferDataType::Blob) && read_uint32(&size))
    {
        data = static_cast<uchar*>(Memory::allocate(size));
        bool ok = true;
        if (data != nullptr) ok = read(data, size);
        if (ok)
        {
            *blob = data;
            *length = size;
            return true;
        }
    }
    Memory::deallocate(data);
    return false;
}

bool ByteBuffer::read_array_start(uchar expected_type, uint* num_elements)
{
    m_typeCheckedCopy = m_typeChecked;
    m_typeChecked = false;
    uchar stored_type = 0;
    if (read_ubyte8(&stored_type))
    {
        if (static_cast<uint>(stored_type) - 100u != expected_type)
        {
            BD_LOG(LogType::Error, "err/", "err", "readArrayStart: Expected type %d but read type %d\n", static_cast<int>(expected_type),
                static_cast<int>(stored_type));
            return false;
        }
        m_typeChecked = false;
        uchar tag = 0;
        uint total_size = 0;
        if (read_ubyte8(&tag) && read_uint32(&total_size) && read_uint32(num_elements)) return true;
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "warn", "readArrayStart: No array %d\n", static_cast<int>(expected_type));
        *num_elements = 0;
    }
    return false;
}

bool ByteBuffer::write_bool(bool value)
{
    // Native 00927240: the value goes through the same one-byte local that is passed to write.
    const uchar raw = static_cast<uchar>(value);
    return write_data_type(BitBufferDataType::Bool) && write(&raw, 1);
}

bool ByteBuffer::write_int32(int value)
{
    if (value == 0x7fffffff) return write_nan();
    return write_data_type(BitBufferDataType::SignedInteger32) && write(&value, 4);
}

bool ByteBuffer::write_int64(longlong value)
{
    if (value == 0x7fffffffffffffffll) return write_nan();
    return write_data_type(BitBufferDataType::SignedInteger64) && write(&value, 8);
}

bool ByteBuffer::write_uint16(ushort value) { return write_data_type(BitBufferDataType::UnsignedInteger16) && write(&value, 2); }

bool ByteBuffer::write_uint32(uint value)
{
    if (value == 0xffffffffu) return write_nan();
    return write_data_type(BitBufferDataType::UnsignedInteger32) && write(&value, 4);
}

bool ByteBuffer::write_uint64(ulong64 value)
{
    if (value == 0xffffffffffffffffull) return write_nan();
    return write_data_type(BitBufferDataType::UnsignedInteger64) && write(&value, 8);
}

bool ByteBuffer::write_ubyte8(uchar value) { return write_data_type(BitBufferDataType::UnsignedChar8) && write(&value, 1); }

bool ByteBuffer::write_float32(float value)
{
    if (value == kFloatNanSentinel) return write_nan();
    return write_data_type(BitBufferDataType::Float32) && write(&value, 4);
}

bool ByteBuffer::write_string(const char* text, uint max_length)
{
    if (text == nullptr) return write_nan();
    const bool type_written = write_data_type(BitBufferDataType::SignedChar8String);
    const void* terminator_at = std::memchr(text, 0, max_length);
    const bool truncated = terminator_at == nullptr || static_cast<uint>(static_cast<const char*>(terminator_at) - text) >= max_length;
    uint length;
    if (truncated)
    {
        // Native behaviour kept: unsigned max_length - 1 even for max_length == 0.
        length = max_length - 1;
        BD_LOG(LogType::Warning, "warn/", "core/bytebuffer", "String was not null terminated. Data will be truncated.");
    }
    else length = static_cast<uint>(static_cast<const char*>(terminator_at) - text) + 1;
    bool written = type_written && write(text, length);
    if (truncated && written)
    {
        const uchar zero = 0;
        written = write(&zero, 1);
    }
    return written;
}

bool ByteBuffer::write_blob(const void* blob, uint length)
{
    return write_data_type(BitBufferDataType::Blob) && write_uint32(length) && write(blob, length);
}

bool ByteBuffer::write_array_start(uchar type, uint num_elements, uint element_size)
{
    m_typeCheckedCopy = m_typeChecked;
    m_typeChecked = false;
    bool ok = write_ubyte8(static_cast<uchar>(type + 'd'));
    m_typeChecked = true;
    ok = ok && write_uint32(num_elements * element_size);
    m_typeChecked = false;
    return ok && write_uint32(num_elements);
}

void ByteBuffer::write_array_end() { m_typeChecked = m_typeCheckedCopy; }

bool ByteBuffer::write_nan()
{
    if (m_typeChecked) return write_data_type(BitBufferDataType::NaN);
    BD_LOG(LogType::Error, "err/", "core/bytebuffer", "NaN types cannot be used on not type checked byte buffers");
    return false;
}

bool ByteBuffer::write_no_type()
{
    if (m_typeChecked) return write_data_type(BitBufferDataType::NoType);
    BD_LOG(LogType::Error, "err/", "core/bytebuffer", "No type cannot be written to not type checked byte buffers");
    return false;
}
} // namespace online_demonware::bd
