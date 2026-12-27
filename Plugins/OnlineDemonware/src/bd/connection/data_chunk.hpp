// bdDataChunk (chunk C2, recomp bdConnection_bdDataChunk.cpp: 009cce10 default ctor, 009cce30 (message, flags) ctor, 009ccfb0 dtor,
// 009cd400 deserialize (7 arguments), 009cd610 deserialize (3 arguments), 009cce00 getFlags, 009cd030 getMessage, 009ccdf0 getSequenceNumber,
// 009cd120 getSerializedSize, 009cd180 serialize, 009cd060 serializeUnencrypted, 009ccde0 setSequenceNumber).
//
// Wire (encrypted section of a packet): type 2 | flags | message type | sequence number (2) | [encoded uint16 encrypted length if flag 2] |
// [encoded uint16 unencrypted length if flag 4] | encrypted payload bytes. The unencrypted payload bytes are NOT in this section: the packet
// appends them after the encrypted section (Packet::serialize second pass, serializeUnencrypted). Flags: 1 = unreliable, 2 = has encrypted
// data, 4 = has unencrypted data.
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/connection/message.hpp"

namespace online_demonware::bd
{
// bdDataFlags
enum class DataFlags : uchar
{
    NoFlags = 0,
    Unreliable = 1,
    EncData = 2,
    UnencData = 4,
};

class DataChunk : public Chunk
{
public:
    DataChunk() : Chunk(ChunkType::Data), m_flags(0), m_seqNum(0) {}
    // Sets flag 2 / 4 when the message has an encrypted payload with data bits (more than the type check bit) / unencrypted bytes.
    DataChunk(const Reference<Message>& data, DataFlags flags);
    ~DataChunk() override = default;

    uchar get_flags() const { return m_flags; }
    Reference<Message> get_message() const { return m_message; }
    ushort get_sequence_number() const { return m_seqNum; }
    void set_sequence_number(ushort seq_num) { m_seqNum = seq_num; }

    uint serialize(uchar* data, uint size) const override;
    // The unencrypted section part of this chunk (0 when flag 4 is not set); counts bytes when data is null.
    uint serialize_unencrypted(uchar* data, uint size) const;
    uint get_serialized_size() const override { return serialize(nullptr, 0) + serialize_unencrypted(nullptr, 0); }

    using Chunk::deserialize;
    bool deserialize(const uchar* data, uint size, uint* offset) override;
    // `unenc_data/unenc_size` = the unencrypted section of the packet and `*unenc_offset` the running position inside it.
    bool deserialize(const uchar* data, uint size, uint* offset, const uchar* unenc_data, uint unenc_size, uint* unenc_offset);

private:
    uchar m_flags;
    ushort m_seqNum;
    Reference<Message> m_message;
};
} // namespace online_demonware::bd
