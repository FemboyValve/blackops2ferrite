#include "bd/socket/qos_reply_packet.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_timing_win32.hpp"

namespace online_demonware::bd
{
QoSReplyPacket::QoSReplyPacket() : m_type(kType), m_id(0), m_timestamp(0), m_enabledMode(true), m_dataSize(0), m_serializedSize(0) {}

float QoSReplyPacket::get_elapsed_time() const
{
    return PlatformTiming::get_elapsed_time(m_timestamp, PlatformTiming::get_hi_res_time_stamp());
}

uint QoSReplyPacket::get_header_size()
{
    const uint saved = m_dataSize;
    m_dataSize = 0;
    uint header_size = 0;
    serialize(nullptr, 0xffff, 0, &header_size);
    m_dataSize = saved;
    return header_size;
}

uint QoSReplyPacket::get_serialized_size()
{
    serialize(nullptr, 0xffff, 0, &m_serializedSize);
    return m_serializedSize;
}

bool QoSReplyPacket::set_data(const uchar* data, uint data_size)
{
    if (data_size > kMaxPacketSize - get_header_size())
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Attempted to set more data then available.");
        return false;
    }
    if (!m_data.empty())
    {
        m_data.clear();
        m_dataSize = 0;
        m_serializedSize = 0;
    }
    if (data_size != 0)
    {
        m_data.assign(data, data + data_size);
        m_dataSize = data_size;
    }
    return true;
}

bool QoSReplyPacket::serialize(void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    // RECOVERY FIX: the timestamp is appended as one 8-byte value.
    const uchar enabled = m_enabledMode ? 1 : 0;
    bool ok = BytePacker::append_basic_type(data, size, offset, new_offset, m_type) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_id) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_timestamp) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, enabled) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_dataSize);
    if (m_dataSize == 0)
    {
        if (!ok) *new_offset = offset;
        return ok;
    }
    if (ok && BytePacker::append_buffer(data, size, *new_offset, new_offset, get_data(), m_dataSize)) return true;
    *new_offset = offset;
    return false;
}

bool QoSReplyPacket::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    bool header_ok = false;
    uchar type = 0;
    if (BytePacker::remove_basic_type(data, size, offset, new_offset, &type))
    {
        m_type = type;
        uint id = 0;
        ulong64 timestamp = 0; // RECOVERY FIX: one contiguous 8-byte read
        uchar enabled = 0;
        uint data_size = 0;
        if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &id))
        {
            m_id = id;
            if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &timestamp))
            {
                m_timestamp = timestamp;
                if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &enabled))
                {
                    m_enabledMode = enabled != 0;
                    if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &data_size))
                    {
                        m_dataSize = data_size;
                        header_ok = true;
                    }
                }
            }
        }
    }

    if (size - *new_offset != m_dataSize)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received a packet with invalid dataSize!");
    }
    else if (header_ok)
    {
        m_data.clear();
        if (m_dataSize == 0) return true;
        m_data.resize(m_dataSize);
        if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_data.data(), m_dataSize)) return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
