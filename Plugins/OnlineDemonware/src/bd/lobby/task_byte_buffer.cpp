// bdTaskByteBuffer: see task_byte_buffer.hpp. Recomp: bdLobby/bdLobby_bdTaskByteBuffer.cpp (0093db80, 0093dc40, 0093dac0, 0093dce0,
// 0093dab0, 0093da90, 0093db30).
#include "bd/lobby/task_byte_buffer.hpp"

#include "bd/core/memory.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace detail
{
void TaskDataStorage::setup(uint size)
{
    if (size == 0) return;
    m_paddingSize = ((size + 0xbu) & 0xfffffff8u) - size; // 009 db30: (size + 0xb & ~7) - size
    m_taskDataSize = m_paddingSize + kHeaderRoom + size;
    m_taskData = static_cast<uchar*>(Memory::allocate(m_taskDataSize));
    if (m_taskData != nullptr) std::memset(m_taskData, 0, m_taskDataSize); // non-retail: deterministic frames (retail left it uninitialised)
    m_validHeaderSize = kHeaderRoom;
}

TaskDataStorage::~TaskDataStorage()
{
    if (m_taskData != nullptr) Memory::deallocate(m_taskData); // 0093dac0
    m_taskData = nullptr;
}
} // namespace detail

TaskByteBuffer::TaskByteBuffer(uint size, bool type_checked)
    : detail::TaskDataStorage(size), ByteBuffer(m_taskData == nullptr ? nullptr : m_taskData + kHeaderRoom, size, type_checked)
{
}

TaskByteBuffer::TaskByteBuffer(const void* bytes, uint size, bool type_checked)
    : detail::TaskDataStorage(bytes != nullptr ? size : 0u), ByteBuffer(m_taskData == nullptr ? nullptr : m_taskData + kHeaderRoom, 0u, type_checked)
{
    // 0093dc40: with bytes != null the storage is set up and the bytes are copied to the payload start; ByteBuffer::m_size was 0 there
    // (the retail constructor wrote m_size = 0 and setupTaskData then set it to `size`). Re-seat the base on the real size.
    if (bytes != nullptr && m_taskData != nullptr)
    {
        std::memcpy(m_taskData + kHeaderRoom, bytes, size);
        reseat_base(size);
    }
}

void TaskByteBuffer::reseat_base(uint size)
{
    static_cast<ByteBuffer&>(*this) = ByteBuffer(m_taskData + kHeaderRoom, size, get_type_check());
}

void TaskByteBuffer::allocate_buffer()
{
    if (m_taskData != nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "core/taskbytebuffer", "Buffer already allocated.");
        return;
    }
    const uint size = get_buffer_size();
    setup(size);
    if (m_taskData != nullptr) reseat_base(size);
}

void TaskByteBuffer::reserve_header_room()
{
    if (m_taskData != nullptr) return;
    // Room for the header and the padding of an empty payload; the base keeps its (counting, size 0) state.
    m_paddingSize = 0;
    m_taskDataSize = kHeaderRoom + 8;
    m_taskData = static_cast<uchar*>(Memory::allocate(m_taskDataSize));
    if (m_taskData != nullptr) std::memset(m_taskData, 0, m_taskDataSize);
    m_validHeaderSize = kHeaderRoom;
}
} // namespace online_demonware::bd
