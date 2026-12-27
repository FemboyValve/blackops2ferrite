// bdDTLSCookieAck (recomp bdSocket_bdDTLSCookieAck.cpp: 00957870 deserialize, 00957800 serialize).
#include "bd/dtls/dtls_cookie_ack.hpp"

#include "bd/core/byte_packer.hpp"

#include <cstring>

namespace online_demonware::bd
{
DTLSCookieAck::DTLSCookieAck() { std::memset(m_ECCKey, 0, sizeof(m_ECCKey)); }

DTLSCookieAck::DTLSCookieAck(ushort vtag, const uchar* key, const SecurityID& sec_id) : DTLSHeader(DTLSPacketType::CookieAck, vtag, 0), m_secID(sec_id)
{
    std::memcpy(m_ECCKey, key, sizeof(m_ECCKey));
}

bool DTLSCookieAck::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (DTLSHeader::serialize(data, size, offset, new_offset) && BytePacker::append_buffer(data, size, *new_offset, new_offset, m_ECCKey, ECCKey::kExportedSize) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSCookieAck::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (DTLSHeader::deserialize(data, size, offset, new_offset) && BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_ECCKey, ECCKey::kExportedSize) &&
        BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
