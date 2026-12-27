// bdPacketBuffer (recomp Engine/Demonware/bdSocket/bdSocket_bdPacketBuffer.cpp: 00957550, 00957350, 009575d0, 00957370, 00957600;
// bdPacketBufferInternal 009573d0, 00957320, 00957330, 00957340, 00957470).
#include "bd/socket/packet_buffer.hpp"

namespace online_demonware::bd
{
bool PacketBufferInternal::buffer_packet(const void* data, uint length)
{
    if (m_offset + 4 + length < kBufferSize)
    {
        if (BytePacker::append_buffer(m_buffer, kBufferSize, m_offset, &m_offset, &length, 4) &&
            BytePacker::append_buffer(m_buffer, kBufferSize, m_offset, &m_offset, data, length))
            return true;
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/socketbuffer",
            "Failed to buffer packet, not enough room in buffer. Consider increasing BD_SENDTO_BUFFER_SIZE");
    }
    return false;
}

PacketBufferInternal* PacketBuffer::find_buffer(uint key, bool find_empty)
{
    PacketBufferInternal* first_empty = nullptr;
    for (uint index = 0; index < kMaxBuffers; ++index)
    {
        const uint buffer_key = m_buffers[index].get_key();
        if (buffer_key == 0)
        {
            if (find_empty && first_empty == nullptr) first_empty = &m_buffers[index];
        }
        else if (buffer_key == key)
        {
            return &m_buffers[index];
        }
    }
    return first_empty;
}

bool PacketBuffer::buffer_packet(uint key, const void* data, uint length)
{
    PacketBufferInternal* buffer = find_buffer(key, true);
    if (buffer == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/socketbuffer",
            "Failed to buffer packet, no empty buffers for new connection. Consider increasing BD_MAX_BUFFERED_CONNECTIONS");
        return false;
    }
    if (buffer->get_key() == 0)
    {
        buffer->set_key(key);
        ++m_numActiveBuffers;
    }
    return buffer->buffer_packet(data, length);
}

void PacketBuffer::clear_all()
{
    for (PacketBufferInternal& buffer : m_buffers) buffer.clear_buffer();
    m_numActiveBuffers = 0;
}

void PacketBuffer::clear_buffer(uint key)
{
    PacketBufferInternal* buffer = find_buffer(key, false);
    if (buffer != nullptr)
    {
        buffer->clear_buffer();
        --m_numActiveBuffers;
    }
}
} // namespace online_demonware::bd
