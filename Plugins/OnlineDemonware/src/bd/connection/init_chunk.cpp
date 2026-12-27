// bdInitChunk (recomp bdConnection_bdInitChunk.cpp: 009cdfc0 deserialize, 009cdf30 serialize).
//
// Deviation: the recomp's deserialize accepted a buffer with fewer than 5 bytes left without reading anything (a Ghidra control flow
// artefact: the `size - offset < 5` test jumps to the success label); the port returns false.
#include "bd/connection/init_chunk.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
uint InitChunk::serialize(uchar* data, uint size) const
{
    uint offset = Chunk::serialize(data, size);
    const uchar flags = m_flags;
    if (BytePacker::append_buffer(data, size, offset, &offset, &flags, 1))
    {
        const ushort length = 0;
        if (BytePacker::append_buffer(data, size, offset, &offset, &length, 2)) BytePacker::append_buffer(data, size, offset, &offset, &m_initTag, 4);
    }
    return offset;
}

bool InitChunk::deserialize(const uchar* data, uint size, uint* offset)
{
    uint local = *offset;
    if (size - local < 5 || size < local) return false;
    uchar flags = 0;
    bool ok = Chunk::deserialize(data, size, &local) && BytePacker::remove_buffer(data, size, local, &local, &flags, 1);
    m_flags = ok ? flags : 0;
    if (!ok) return false;
    ushort length = 0;
    uint init_tag = 0;
    if (BytePacker::remove_buffer(data, size, local, &local, &length, 2) && BytePacker::remove_buffer(data, size, local, &local, &init_tag, 4))
    {
        m_initTag = init_tag;
        *offset = local;
        return true;
    }
    return false;
}
} // namespace online_demonware::bd
