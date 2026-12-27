// bdShutdownCompleteChunk (chunk C2, recomp bdConnection_bdShutdownCompleteChunk.cpp: 009cf270 ctor, 009cf290 dtor). Wire: type 11, flags, length 0.
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class ShutdownCompleteChunk : public Chunk
{
public:
    ShutdownCompleteChunk() : Chunk(ChunkType::ShutdownComplete), m_flags(0) {}
    ~ShutdownCompleteChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // BD_SCC_NO_FLAGS
};
} // namespace online_demonware::bd
