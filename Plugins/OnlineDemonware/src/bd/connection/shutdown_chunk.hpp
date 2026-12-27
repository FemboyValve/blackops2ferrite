// bdShutdownChunk (chunk C2, recomp bdConnection_bdShutdownChunk.cpp: 009cf110 ctor, 009cf130 dtor; the file also holds the folded shared
// deserialize 009cf170). Wire: type 9, flags, length 0.
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class ShutdownChunk : public Chunk
{
public:
    ShutdownChunk() : Chunk(ChunkType::Shutdown), m_flags(0) {}
    ~ShutdownChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // BD_SC_NO_FLAGS
};
} // namespace online_demonware::bd
