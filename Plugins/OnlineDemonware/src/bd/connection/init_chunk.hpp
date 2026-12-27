// bdInitChunk (chunk C2, recomp bdConnection_bdInitChunk.cpp: 009cdd90 default ctor, 009cde00 (initTag, windowCredit) ctor, 009cde80 dtor,
// 009cdfc0 deserialize, 009cdf30 serialize). Wire (8 bytes): type 3 | flags | length 0 (2) | initTag (4). m_windowCredit, m_id and
// m_theirKey are local only (never on the wire).
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/core/byte_buffer.hpp"
#include "bd/core/security_id.hpp"

namespace online_demonware::bd
{
class InitChunk : public Chunk
{
public:
    InitChunk() : Chunk(ChunkType::Init), m_initTag(0), m_flags(0), m_windowCredit(0) {}
    InitChunk(uint init_tag, int window_credit) : Chunk(ChunkType::Init), m_initTag(init_tag), m_flags(0), m_windowCredit(window_credit) {}
    ~InitChunk() override = default;

    // bdInitChunk's tag is read through the folded bdCookie::getLocalTieTag getter in the recomp's callers.
    uint get_init_tag() const { return m_initTag; }
    int get_window_credit() const { return m_windowCredit; }
    uchar get_flags() const { return m_flags; }

    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uint m_initTag;
    uchar m_flags; // bdInitChunkFlags (BD_IC_NO_FLAGS = 0)
    SecurityID m_id;
    Reference<ByteBuffer> m_theirKey;
    int m_windowCredit;
};
} // namespace online_demonware::bd
