// bdMessage (recomp bdConnection_bdMessage.cpp: 009cd650 ctor, 009cd870 getPayload).
#include "bd/connection/message.hpp"

namespace online_demonware::bd
{
Message::Message(uchar type, const uchar* payload, uint size, bool has_type_checked_bit, const uchar* unenc_payload, uint unenc_size)
    : m_type(type), m_payloadTypeChecked(false)
{
    if (payload != nullptr && size != 0)
    {
        m_payload = Reference<BitBuffer>(new BitBuffer(payload, size * 8, has_type_checked_bit));
        m_payloadTypeChecked = m_payload->get_type_check();
    }
    if (unenc_payload != nullptr && unenc_size != 0) set_unencrypted_payload(unenc_payload, unenc_size);
}

Message::Message(uchar type, bool payload_type_checked) : m_type(type), m_payloadTypeChecked(payload_type_checked) {}

Reference<BitBuffer> Message::get_payload()
{
    if (m_payload.get() == nullptr) m_payload = Reference<BitBuffer>(new BitBuffer(0, m_payloadTypeChecked));
    return m_payload;
}

void Message::set_unencrypted_payload(const uchar* data, uint size)
{
    Reference<ByteBuffer> buffer(new ByteBuffer(size, false));
    buffer->allocate_buffer();
    buffer->write(data, size);
    m_unencPayload = buffer;
}
} // namespace online_demonware::bd
