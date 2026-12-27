#include "bd/socket/qos_request_packet.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_timing_win32.hpp"

namespace online_demonware::bd
{
QoSRequestPacket::QoSRequestPacket(uint secid, uint id)
    : m_type(kType), m_timestamp(PlatformTiming::get_hi_res_time_stamp()), m_id(id), m_secid(secid)
{
}

bool QoSRequestPacket::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    // RECOVERY FIX: the timestamp is appended as one 8-byte value.
    if (BytePacker::append_basic_type(data, size, offset, new_offset, m_type) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_timestamp) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_id) &&
        BytePacker::append_basic_type(data, size, *new_offset, new_offset, m_secid))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool QoSRequestPacket::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    uchar type = 0;
    if (BytePacker::remove_basic_type(data, size, offset, new_offset, &type))
    {
        m_type = type;
        ulong64 timestamp = 0; // RECOVERY FIX: one contiguous 8-byte read
        if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &timestamp))
        {
            m_timestamp = timestamp;
            uint id = 0;
            if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &id))
            {
                m_id = id;
                uint secid = 0;
                if (BytePacker::remove_basic_type(data, size, *new_offset, new_offset, &secid))
                {
                    m_secid = secid;
                    return true;
                }
            }
        }
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
