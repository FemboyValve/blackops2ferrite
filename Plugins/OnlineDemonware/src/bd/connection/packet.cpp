// bdPacket (recomp bdConnection_bdPacket.cpp: 009cfa50 addChunk, 009cf5e0 deserialize, 009cfbe0 getNextChunk, 009cf2d0 serialize).
//
// Deviations: deserialize rejects an encrypted length that does not fit the datagram (the recomp computed the unencrypted section size by
// unsigned wrap); the ABORT / ERROR chunk types are logged and skipped exactly like retail (no chunk object, the offset does not advance,
// so the chunk loop ends at the 100 chunk limit and the packet is accepted).
#include "bd/connection/packet.hpp"

#include "bd/connection/cookie_ack_chunk.hpp"
#include "bd/connection/cookie_echo_chunk.hpp"
#include "bd/connection/data_chunk.hpp"
#include "bd/connection/heartbeat_ack_chunk.hpp"
#include "bd/connection/heartbeat_chunk.hpp"
#include "bd/connection/init_ack_chunk.hpp"
#include "bd/connection/init_chunk.hpp"
#include "bd/connection/s_ack_chunk.hpp"
#include "bd/connection/shutdown_ack_chunk.hpp"
#include "bd/connection/shutdown_chunk.hpp"
#include "bd/connection/shutdown_complete_chunk.hpp"
#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool Packet::add_chunk(const Reference<Chunk>& chunk)
{
    const uint size = m_currentSize + chunk->get_serialized_size();
    if (size > m_bufferSize) return false;
    m_chunks.push_back(chunk);
    m_currentSize = size;
    return true;
}

bool Packet::get_next_chunk(Reference<Chunk>* chunk)
{
    if (m_chunks.size() == 0) return false;
    *chunk = m_chunks.front();
    m_chunks.remove_at(m_chunks.begin());
    return true;
}

uint Packet::serialize(uchar* out_buffer, uint out_size)
{
    uint offset = 2;
    bool ok = BytePacker::append_buffer(out_buffer, out_size, 2, &offset, &m_tag, 4);
    uint remaining = out_size - offset;
    uint encrypted_length = offset - 2;
    for (auto it = m_chunks.begin(); it != m_chunks.end() && ok; ++it)
    {
        const Reference<Chunk> chunk = *it;
        const uint chunk_size = chunk->get_serialized_size();
        if (remaining < chunk_size)
        {
            ok = false;
            BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "Buffer not big enough for all chunks.");
        }
        else
        {
            remaining -= chunk_size;
            const uint written = chunk->serialize(out_buffer == nullptr ? nullptr : out_buffer + offset, out_size - offset);
            encrypted_length += written;
            offset += written;
        }
    }
    for (auto it = m_chunks.begin(); it != m_chunks.end() && ok; ++it)
    {
        const Reference<Chunk> chunk = *it;
        if (chunk->get_type() == ChunkType::Data)
        {
            const DataChunk* data_chunk = static_cast<const DataChunk*>(chunk.get());
            offset += data_chunk->serialize_unencrypted(out_buffer == nullptr ? nullptr : out_buffer + offset, out_size - offset);
        }
    }
    if (ok)
    {
        if ((encrypted_length & 0xffff) == encrypted_length)
        {
            const ushort length = static_cast<ushort>(encrypted_length);
            uint length_offset = 0;
            if (BytePacker::append_buffer(out_buffer, out_size, 0, &length_offset, &length, 2)) return offset;
        }
        else
        {
            BD_LOG(LogType::Error, "err/", "bdConnection/packet", "Encrypted data section size too big to fit in bdUInt16.");
        }
    }
    return 0;
}

bool Packet::deserialize(const uchar* in_data, uint in_size)
{
    if (in_data == nullptr || in_size < 7) return false;
    uint offset = 0;
    ushort encrypted_length = 0;
    if (!BytePacker::remove_buffer(in_data, in_size, 0, &offset, &encrypted_length, 2)) return false;
    if (static_cast<uint>(encrypted_length) > in_size - offset) return false;
    const uchar* encrypted = in_data + offset;
    const uchar* unencrypted = encrypted + encrypted_length;
    const uint unencrypted_size = (in_size - encrypted_length) - offset;
    uint unencrypted_offset = 0;
    uint chunk_offset = 0;
    bool ok = BytePacker::remove_buffer(encrypted, encrypted_length, 0, &chunk_offset, &m_tag, 4);
    uint count = 0;
    while (chunk_offset < encrypted_length)
    {
        if (!ok) return false;
        if (count > kMaxChunks - 1) return ok;
        const ChunkType type = Chunk::peek_type(encrypted + chunk_offset, encrypted_length - chunk_offset);
        Reference<Chunk> chunk;
        bool create = true;
        switch (type)
        {
        case ChunkType::Padding:
            chunk_offset += 1;
            create = false;
            break;
        case ChunkType::Data: chunk = Reference<Chunk>(new DataChunk()); break;
        case ChunkType::Init: chunk = Reference<Chunk>(new InitChunk()); break;
        case ChunkType::InitAck: chunk = Reference<Chunk>(new InitAckChunk()); break;
        case ChunkType::SAck: chunk = Reference<Chunk>(new SAckChunk()); break;
        case ChunkType::Heartbeat: chunk = Reference<Chunk>(new HeartbeatChunk()); break;
        case ChunkType::HeartbeatAck: chunk = Reference<Chunk>(new HeartbeatAckChunk()); break;
        case ChunkType::Abort:
            BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "Not implemented! (BD_CT_ABORT)");
            create = false;
            break;
        case ChunkType::Shutdown: chunk = Reference<Chunk>(new ShutdownChunk()); break;
        case ChunkType::ShutdownAck: chunk = Reference<Chunk>(new ShutdownAckChunk()); break;
        case ChunkType::ShutdownComplete: chunk = Reference<Chunk>(new ShutdownCompleteChunk()); break;
        case ChunkType::Error:
            BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "Not implemented! (BD_CT_ERROR)");
            create = false;
            break;
        case ChunkType::CookieEcho: chunk = Reference<Chunk>(new CookieEchoChunk()); break;
        case ChunkType::CookieAck: chunk = Reference<Chunk>(new CookieAckChunk()); break;
        default:
            BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "unknown chunk type.");
            ok = false;
            create = false;
            break;
        }
        if (create && chunk.get() != nullptr)
        {
            bool chunk_ok;
            if (type == ChunkType::Data)
            {
                chunk_ok = static_cast<DataChunk*>(chunk.get())->deserialize(encrypted, encrypted_length, &chunk_offset, unencrypted, unencrypted_size, &unencrypted_offset);
            }
            else
            {
                chunk_ok = chunk->deserialize(encrypted, encrypted_length, &chunk_offset);
            }
            if (chunk_ok) m_chunks.push_back(chunk);
            else
            {
                BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "Chunk deserialization failed.");
                ok = false;
            }
        }
        ++count;
    }
    return ok;
}
} // namespace online_demonware::bd
