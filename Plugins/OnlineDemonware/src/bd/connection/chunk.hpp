// bdChunk (chunk C2, recomp bdConnection/bdConnection_bdChunk.cpp: 009cfc80 bdChunk, 009cfda0 deserialize, 009cfcd0 getSerializedSize,
// 009cfd20 getType(data,size), 009cfce0 isControl, 009cfd60 serialize): the base of every unit of the connection layer protocol.
//
// Wire: every chunk starts with one type byte (ChunkType). The control chunks that follow the SCTP-like layout then carry
// flags (1 byte) and a 2 byte length field; see the derived classes. Vtable slots of the retail class: +0 dtor, +4 getType,
// +8 serialize(data,size), +0xc deserialize(data,size,offset), +0x10 getSerializedSize.
#pragma once

#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdChunkTypes (values are wire facts).
enum class ChunkType : int
{
    Invalid = 0,
    Padding = 1,
    Data = 2,
    Init = 3,
    InitAck = 4,
    SAck = 5,
    Heartbeat = 6,
    HeartbeatAck = 7,
    Abort = 8,
    Shutdown = 9,
    ShutdownAck = 10,
    ShutdownComplete = 11,
    Error = 12,
    CookieEcho = 13,
    CookieAck = 14,
};

class Chunk : public Referencable
{
public:
    explicit Chunk(ChunkType type) : m_type(type) {}
    ~Chunk() override = default;

    ChunkType get_type() const { return m_type; }
    bool is_control() const { return m_type != ChunkType::Data; }

    // Writes the chunk at data[0..size) (data == nullptr is the counting pass) and returns the number of bytes, 0 on failure
    // (retail: the offset reached; the base class writes the one type byte).
    virtual uint serialize(uchar* data, uint size) const;
    // Reads the chunk at data[*offset..size); *offset is advanced on success.
    virtual bool deserialize(const uchar* data, uint size, uint* offset);
    virtual uint get_serialized_size() const { return serialize(nullptr, 0); }

    // bdChunk::getType(data, size): peeks the type byte, Invalid when the buffer is empty.
    static ChunkType peek_type(const uchar* data, uint size);

protected:
    // The fixed 4 byte shape type(1) flags(1) length(2 = 0) shared by the cookie ack, heartbeat, heartbeat ack and shutdown chunks (the
    // recomp's compiler folded their identical serialize/deserialize bodies into bdCookieAckChunk::serialize 009cf0a0 and
    // bdHeartbeatAckChunk::deserialize 009cf170).
    uint serialize_flags_only(uchar* data, uint size, uchar flags) const;
    bool deserialize_flags_only(const uchar* data, uint size, uint* offset, uchar* flags);

    ChunkType m_type;
};
} // namespace online_demonware::bd
