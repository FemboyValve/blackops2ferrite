// bdShutdownAckChunk (chunk C2, recomp bdConnection_bdShutdownAckChunk.cpp: 009cf210 ctor, 009cf230 dtor). Wire: type 10, flags, length 0.
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class ShutdownAckChunk : public Chunk
{
public:
    ShutdownAckChunk() : Chunk(ChunkType::ShutdownAck), m_flags(0) {}
    ~ShutdownAckChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // BD_SA_NO_FLAGS
};
} // namespace online_demonware::bd
