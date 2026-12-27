// bdByteBuffer (chunk C1): the typed byte stream every lobby message and task buffer is built on.
//
// Wire format (retail, kept): with type checking ON every value is preceded by one tag byte (BitBufferDataType, e.g. 8 = uint32);
// with it OFF the raw little endian bytes only. Counting mode: a buffer with no storage (m_data == nullptr) only adds the sizes of
// the writes to m_size, which is how a task buffer is measured before it is allocated (allocate_buffer()).
// Sentinels: writing INT32_MAX / UINT32_MAX / INT64_MAX / UINT64_MAX / the float 2147483648.0f writes a NaN tag instead of the value.
#pragma once

#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class ByteBuffer : public Referencable
{
public:
    // Counting/owning buffer of `size` bytes (storage is allocated by allocate_buffer()).
    explicit ByteBuffer(uint size = 0, bool type_checked = false);
    // Wraps caller memory (not owned) holding `size` bytes; the write pointer starts at the front (use set_data_size to read).
    ByteBuffer(uchar* data, uint size, bool type_checked);
    ~ByteBuffer() override;

    // Allocates m_size bytes through Memory (warns "Buffer already allocated." when storage exists).
    void allocate_buffer();
    uint get_data_size() const { return m_data == nullptr ? 0u : static_cast<uint>(m_writePtr - m_data); } // bytes written so far
    uint get_buffer_size() const { return m_size; }
    uchar* get_buffer() const { return m_data; }
    uint get_remaining_read() const { return m_data == nullptr ? m_size : static_cast<uint>(m_data + m_size - m_readPtr); }
    bool get_type_check() const { return m_typeChecked; }
    void set_type_check(bool type_checked) { m_typeChecked = type_checked; }
    // Non-retail helper for wrapping received bytes: marks the first `bytes` bytes as written.
    void set_data_size(uint bytes);
    void rewind_read() { m_readPtr = m_data; }

    // Raw copy with bounds check (retail read()/write()).
    bool read(void* data, uint size);
    bool write(const void* data, uint size);

    bool read_data_type(BitBufferDataType expected);
    bool write_data_type(BitBufferDataType type);

    bool read_bool(bool* value);
    bool read_int32(int* value);
    bool read_int64(longlong* value);
    bool read_uint16(ushort* value);
    bool read_uint32(uint* value);
    bool read_uint64(ulong64* value);
    bool read_ubyte8(uchar* value);
    bool read_float32(float* value);
    bool read_string(char* text, uint max_length);
    bool read_blob(uchar* blob, uint* length);
    bool read_and_allocate_blob(uchar** blob, uint* length); // the blob is allocated through Memory; the caller frees it
    bool read_array_start(uchar expected_type, uint* num_elements);
    void read_array_end() { write_array_end(); }

    bool write_bool(bool value);
    bool write_int32(int value);
    bool write_int64(longlong value);
    bool write_uint16(ushort value);
    bool write_uint32(uint value);
    bool write_uint64(ulong64 value);
    bool write_ubyte8(uchar value);
    bool write_float32(float value);
    bool write_string(const char* text, uint max_length);
    bool write_blob(const void* blob, uint length);
    bool write_array_start(uchar type, uint num_elements, uint element_size);
    void write_array_end();
    bool write_nan();
    bool write_no_type();

private:
    uint m_size;
    uchar* m_data;
    uchar* m_readPtr;
    uchar* m_writePtr;
    bool m_typeChecked;
    bool m_typeCheckedCopy;
    bool m_allocatedData;
};
} // namespace online_demonware::bd
