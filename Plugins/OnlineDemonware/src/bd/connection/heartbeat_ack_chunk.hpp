// bdHeartbeatAckChunk (chunk C2, recomp bdConnection_bdHeartbeatAckChunk.cpp: 009cf040 ctor, 009cf060 dtor; 009cf0a0 is the shared serialize,
// and bdShutdownChunk.cpp 009cf170 is the shared deserialize). Wire: type 7, flags, length 0.
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class HeartbeatAckChunk : public Chunk
{
public:
    HeartbeatAckChunk() : Chunk(ChunkType::HeartbeatAck), m_flags(0) {}
    ~HeartbeatAckChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // BD_CA_NO_FLAGS
};
} // namespace online_demonware::bd
