// bdChunk (recomp bdConnection/bdConnection_bdChunk.cpp: 009cfc80 ctor, 009cfcb0 dtor, 009cfda0 deserialize, 009cfcd0 getSerializedSize,
// 009cfd20 getType, 009cfce0 isControl, 009cfd60 serialize; the shared 4 byte chunk body is 009cf0a0 / 009cf170).
#include "bd/connection/chunk.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
uint Chunk::serialize(uchar* data, uint size) const
{
    const uchar type = static_cast<uchar>(m_type);
    uint offset = 0;
    BytePacker::append_buffer(data, size, 0, &offset, &type, 1);
    return offset;
}

bool Chunk::deserialize(const uchar* data, uint size, uint* offset)
{
    // retail: `3 < size - *offset` (at least the 4 byte chunk header must be there).
    if (size - *offset > 3)
    {
        uchar type = 0;
        if (BytePacker::remove_buffer(data, size, *offset, offset, &type, 1))
        {
            m_type = static_cast<ChunkType>(type);
            return true;
        }
    }
    return false;
}

ChunkType Chunk::peek_type(const uchar* data, uint size)
{
    uint offset = 0;
    uchar type = 0;
    if (!BytePacker::remove_buffer(data, size, 0, &offset, &type, 1)) return ChunkType::Invalid;
    return static_cast<ChunkType>(type);
}

uint Chunk::serialize_flags_only(uchar* data, uint size, uchar flags) const
{
    uint offset = Chunk::serialize(data, size);
    if (BytePacker::append_buffer(data, size, offset, &offset, &flags, 1))
    {
        const ushort length = 0;
        BytePacker::append_buffer(data, size, offset, &offset, &length, 2);
    }
    return offset;
}

bool Chunk::deserialize_flags_only(const uchar* data, uint size, uint* offset, uchar* flags)
{
    uint local = *offset;
    uchar value = 0;
    bool ok = Chunk::deserialize(data, size, &local) && BytePacker::remove_buffer(data, size, local, &local, &value, 1);
    *flags = ok ? value : 0;
    if (ok)
    {
        ushort length = 0;
        if (BytePacker::remove_buffer(data, size, local, &local, &length, 2))
        {
            *offset = local;
            return true;
        }
    }
    return false;
}
} // namespace online_demonware::bd
