// bdCookieAckChunk (chunk C2, recomp bdConnection_bdCookieAckChunk.cpp: 009ceee0 ctor, 009cef00 dtor, 009cef40 deserialize; serialize is the
// folded 009cf0a0). Wire (4 bytes): type 14, flags, length 0 (2 bytes).
#pragma once

#include "bd/connection/chunk.hpp"

namespace online_demonware::bd
{
class CookieAckChunk : public Chunk
{
public:
    CookieAckChunk() : Chunk(ChunkType::CookieAck), m_flags(0) {}
    ~CookieAckChunk() override = default;
    uchar get_flags() const { return m_flags; }
    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // bdCookieAckFlags (BD_CA_NO_FLAGS = 0)
};
} // namespace online_demonware::bd
