// bdTaskByteBuffer (chunk C4; recomp bdLobby/bdLobby_bdTaskByteBuffer.cpp: 0093db80 bdTaskByteBuffer(size,typeChecked), 0093dc40
// bdTaskByteBuffer(bytes,size,typeChecked), 0093dac0 ~bdTaskByteBuffer, 0093dce0 allocateBuffer, 0093dab0 getHeaderStart,
// 0093da90 setHeaderSize, 0093db30 setupTaskData).
//
// A ByteBuffer whose storage has room IN FRONT of the payload for the lobby framing header, so a task can be framed and sent in place:
//
//   taskData:  [ 14 byte header room ][ payload (m_size bytes) ][ padding ]
//                                      ^ ByteBuffer::m_data
//   header_start() = taskData + 14 - valid_header_size
//
//   padding = ((size + 0xb) & ~7) - size, total = padding + 14 + size (enough for the encrypted block rounded to 8 bytes).
//   set_header_size(n) clamps to 14 (n > 13 -> 14). The lobby connection writes its frame header (size, encrypt flag, IV seed, HMAC)
//   into the room in front of the payload and the receive side reads the reply header into it.
//
// x64 notes (rewritten 32-bit parts): the base ByteBuffer is re-seated on the task storage with the implicit copy assignment (the
// constructor of the recomp wrote the base fields directly). allocate_buffer() HIDES ByteBuffer::allocate_buffer (it is not virtual
// in the foundation): always call it through a TaskByteBuffer reference/pointer. Counting mode (size 0, then writes, then
// allocate_buffer()) works exactly like retail.
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
namespace detail
{
// First base of TaskByteBuffer: owns the memory block so it exists before the ByteBuffer base is constructed.
class TaskDataStorage
{
public:
    static constexpr uint kHeaderRoom = 0xe;

protected:
    explicit TaskDataStorage(uint size) { setup(size); }
    ~TaskDataStorage();
    TaskDataStorage(const TaskDataStorage&) = delete;
    TaskDataStorage& operator=(const TaskDataStorage&) = delete;

    // bdTaskByteBuffer::setupTaskData: allocates the block for `size` payload bytes (nothing when size is 0).
    void setup(uint size);

    uchar* m_taskData = nullptr;
    uint m_taskDataSize = 0;
    uint m_validHeaderSize = 0;
    uint m_paddingSize = 0;
};
} // namespace detail

class TaskByteBuffer : private detail::TaskDataStorage, public ByteBuffer
{
public:
    using detail::TaskDataStorage::kHeaderRoom; // 14: bytes of header room in front of the payload
    // Task buffer of `size` payload bytes (size 0 = counting mode, see allocate_buffer()).
    explicit TaskByteBuffer(uint size = 0, bool type_checked = false);
    // Copies `size` bytes into the payload area (the write pointer stays at the front, like retail). A null `bytes` allocates nothing.
    TaskByteBuffer(const void* bytes, uint size, bool type_checked);
    ~TaskByteBuffer() override = default;

    // Allocates the storage after a counting pass (warns "Buffer already allocated." when storage exists).
    void allocate_buffer();
    // Start of the framing header (null without storage). Always payload - valid_header_size.
    uchar* get_header_start() const { return m_taskData == nullptr ? nullptr : m_taskData + (kHeaderRoom - m_validHeaderSize); }
    void set_header_size(uint size) { m_validHeaderSize = size > 0xd ? kHeaderRoom : size; }
    uint get_valid_header_size() const { return m_validHeaderSize; }
    uint get_padding_size() const { return m_paddingSize; }
    uint get_task_data_size() const { return m_taskDataSize; }
    bool has_storage() const { return m_taskData != nullptr; }
    // Non-retail: the receive path of the lobby connection needs the header room even for an empty payload (retail allocated nothing and
    // then received 0 bytes into a null pointer). Allocates the block without changing the payload size.
    void reserve_header_room();

private:
    void reseat_base(uint size);
};
} // namespace online_demonware::bd
