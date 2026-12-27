// bdHeartbeatChunk (chunk C2, recomp bdConnection_bdHeartbeatChunk.cpp: 009cefe0 ctor, 009cf000 dtor). serialize/deserialize are the folded
// 4 byte flags chunk bodies (009cf0a0 / 009cf170). Wire: type 6, flags, length 0.
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class HeartbeatChunk : public Chunk
{
public:
    HeartbeatChunk() : Chunk(ChunkType::Heartbeat), m_flags(0) {}
    ~HeartbeatChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // BD_CA_NO_FLAGS
};
} // namespace online_demonware::bd
