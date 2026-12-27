// bdDTLSHeader (recomp bdSocket_bdDTLSHeader.cpp: 00959cd0 deserialize, 00959c20 serialize).
#include "bd/dtls/dtls_header.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool DTLSHeader::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (BytePacker::append_buffer(data, size, offset, new_offset, &m_type, 1) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_version, 1) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_vtag, 2) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_counter, 2))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSHeader::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    uchar type = 0;
    uchar version = 0;
    ushort vtag = 0;
    ushort counter = 0;
    if (BytePacker::remove_buffer(data, size, offset, new_offset, &type, 1))
    {
        m_type = type;
        if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, &version, 1))
        {
            m_version = version;
            if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, &vtag, 2))
            {
                m_vtag = vtag;
                if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, &counter, 2))
                {
                    m_counter = counter;
                    return true;
                }
            }
        }
    }
    *new_offset = 0;
    return false;
}
} // namespace online_demonware::bd
