// bdDataChunk (recomp bdConnection_bdDataChunk.cpp: 009cce30 ctor, 009cd400 / 009cd610 deserialize, 009cd180 serialize, 009cd060 serializeUnencrypted).
//
// The encrypted length of a serialized payload follows retail: bits = payload.maxWritePosition; length = ((bits - 1) & 0xffff) != 0 ? the byte
// size of the bit buffer : 0 (Ghidra showed the reads as offsets 0x18 / 0x10 of a mistyped bdByteBuffer; they are m_maxWritePosition and the
// byte array size of the bdBitBuffer).
// Deviation: the 7 argument deserialize checks the payload lengths against the buffer sizes (the recomp copied unchecked).
#include "bd/connection/data_chunk.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
DataChunk::DataChunk(const Reference<Message>& data, DataFlags flags) : Chunk(ChunkType::Data), m_flags(static_cast<uchar>(flags)), m_seqNum(0), m_message(data)
{
    if (m_message.get() == nullptr) return;
    if (m_message->has_payload())
    {
        const uint bits = m_message->get_payload()->get_max_write_position();
        if (bits != 0 && bits != 1) m_flags |= static_cast<uchar>(DataFlags::EncData);
    }
    if (m_message->has_unencrypted_payload())
    {
        if (m_message->get_unencrypted_payload()->get_remaining_read() != 0) m_flags |= static_cast<uchar>(DataFlags::UnencData);
    }
}

uint DataChunk::serialize(uchar* data, uint size) const
{
    uint offset = Chunk::serialize(data, size);
    bool ok = true;
    if (m_message.get() == nullptr) return offset;
    const uchar flags = m_flags;
    ok = BytePacker::append_buffer(data, size, offset, &offset, &flags, 1);
    const uchar message_type = m_message->get_type();
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &message_type, 1);
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &m_seqNum, 2);
    ushort payload_length = 0;
    Reference<BitBuffer> payload;
    if ((m_flags & static_cast<uchar>(DataFlags::EncData)) != 0)
    {
        payload = m_message->get_payload();
        const uint bits = payload->get_max_write_position();
        const uint bits_minus_one = bits != 0 ? bits - 1 : 0;
        payload_length = static_cast<ushort>(bits_minus_one);
        if (payload_length != 0) payload_length = static_cast<ushort>(payload->get_data_byte_size());
        ok = ok && BytePacker::append_encoded_uint16(data, size, offset, &offset, payload_length);
    }
    if ((m_flags & static_cast<uchar>(DataFlags::UnencData)) != 0)
    {
        const Reference<ByteBuffer> unenc = m_message->get_unencrypted_payload();
        const ushort unenc_length = unenc.get() != nullptr ? static_cast<ushort>(unenc->get_data_size()) : static_cast<ushort>(0);
        ok = ok && BytePacker::append_encoded_uint16(data, size, offset, &offset, unenc_length);
    }
    if (payload_length != 0)
    {
        ok = ok && BytePacker::append_buffer(data, size, offset, &offset, payload->get_data(), payload_length);
    }
    return ok ? offset : 0;
}

uint DataChunk::serialize_unencrypted(uchar* data, uint size) const
{
    if ((m_flags & static_cast<uchar>(DataFlags::UnencData)) == 0) return 0;
    const Reference<ByteBuffer> unenc = m_message->get_unencrypted_payload();
    if (unenc.get() == nullptr) return 0;
    uint offset = 0;
    if (BytePacker::append_buffer(data, size, 0, &offset, unenc->get_buffer(), unenc->get_data_size())) return offset;
    return 0;
}

bool DataChunk::deserialize(const uchar* data, uint size, uint* offset)
{
    uint unenc_offset = 0;
    return deserialize(data, size, offset, nullptr, 0, &unenc_offset);
}

bool DataChunk::deserialize(const uchar* data, uint size, uint* offset, const uchar* unenc_data, uint unenc_size, uint* unenc_offset)
{
    uint local = *offset;
    const uint unenc_start = *unenc_offset;
    uchar flags = 0;
    uchar message_type = 0;
    ushort seq_num = 0;
    if (!Chunk::deserialize(data, size, &local)) return false;
    if (!BytePacker::remove_buffer(data, size, local, &local, &flags, 1)) return false;
    m_flags = flags;
    if (!BytePacker::remove_buffer(data, size, local, &local, &message_type, 1)) return false;
    if (!BytePacker::remove_buffer(data, size, local, &local, &seq_num, 2)) return false;
    m_seqNum = seq_num;
    ushort enc_length = 0;
    if ((m_flags & static_cast<uchar>(DataFlags::EncData)) != 0 && !BytePacker::remove_encoded_uint16(data, size, local, &local, &enc_length)) return false;
    ushort unenc_length = 0;
    if ((m_flags & static_cast<uchar>(DataFlags::UnencData)) != 0 && !BytePacker::remove_encoded_uint16(data, size, local, &local, &unenc_length)) return false;
    if (local > size || enc_length > size - local) return false;
    if (unenc_length != 0 && (unenc_data == nullptr || unenc_start > unenc_size || unenc_length > unenc_size - unenc_start)) return false;
    m_message = Reference<Message>(
        new Message(message_type, data + local, enc_length, true, unenc_data == nullptr ? nullptr : unenc_data + unenc_start, unenc_length));
    *offset = local + enc_length;
    *unenc_offset = unenc_start + unenc_length;
    return m_message.get() != nullptr;
}
} // namespace online_demonware::bd
