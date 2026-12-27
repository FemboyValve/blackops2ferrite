// bdDTLSInit (recomp bdSocket_bdDTLSInit.cpp: 009588e0 deserialize, 00958860 serialize).
#include "bd/dtls/dtls_init.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool DTLSInit::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (DTLSHeader::serialize(data, size, offset, new_offset) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_initTag, 2) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSInit::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    ushort init_tag = 0;
    if (DTLSHeader::deserialize(data, size, offset, new_offset) && BytePacker::remove_buffer(data, size, *new_offset, new_offset, &init_tag, 2))
    {
        m_initTag = init_tag;
        if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8)) return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
