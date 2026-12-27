// bdDTLSInitAck (recomp bdSocket_bdDTLSInitAck.cpp: 00957e80 deserialize, 00957d10 serialize, 00957a40 sign, 00957b10 verify).
// RECOVERY FIX (recomp comments at sign/verify, retail 0x957AE6 / 0x957BAC): the serialized peer address is passed to hmac.process by POINTER
// (the recomp had passed its bytes by value); the address is hashed in its 6 byte wire form.
#include "bd/dtls/dtls_init_ack.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool DTLSInitAck::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (DTLSHeader::serialize(data, size, offset, new_offset) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_timestamp, 4) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_signature, 4) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_initTag, 2) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_localTag, 2) && BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_peerTag, 2) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_localTieTag, 2) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, &m_peerTieTag, 2) && m_peerAddr.serialize(data, size, *new_offset, new_offset) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSInitAck::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (!DTLSHeader::deserialize(data, size, offset, new_offset)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_timestamp, 4)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_signature, 4)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_initTag, 2)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_localTag, 2)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_peerTag, 2)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_localTieTag, 2)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, &m_peerTieTag, 2)) goto failed;
    if (!m_peerAddr.deserialize(data, size, *new_offset, new_offset)) goto failed;
    if (!BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_secID.ab, 8)) goto failed;
    return true;
failed:
    *new_offset = offset;
    return false;
}

void DTLSInitAck::feed(HMac& hmac) const
{
    hmac.process(reinterpret_cast<const uchar*>(&m_timestamp), 4);
    hmac.process(reinterpret_cast<const uchar*>(&m_initTag), 2);
    hmac.process(reinterpret_cast<const uchar*>(&m_localTag), 2);
    hmac.process(reinterpret_cast<const uchar*>(&m_peerTag), 2);
    hmac.process(reinterpret_cast<const uchar*>(&m_localTieTag), 2);
    hmac.process(reinterpret_cast<const uchar*>(&m_peerTieTag), 2);
    uchar address[8] = {};
    uint address_length = 0;
    m_peerAddr.serialize(address, 8, 0, &address_length);
    hmac.process(address, address_length);
}

void DTLSInitAck::sign(HMac& hmac)
{
    m_signature = 0;
    feed(hmac);
    uint length = 4;
    hmac.get_data(reinterpret_cast<uchar*>(&m_signature), &length);
}

bool DTLSInitAck::verify(HMac& hmac) const
{
    feed(hmac);
    uint expected = 0;
    uint length = 4;
    hmac.get_data(reinterpret_cast<uchar*>(&expected), &length);
    return m_signature == expected;
}
} // namespace online_demonware::bd
