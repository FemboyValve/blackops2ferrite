// bdSAckChunk (recomp bdConnection_bdSAckChunk.cpp: 009d0140 deserialize, 009cfeb0 serialize).
//
// Deviation: the two reserved bytes of the wire form (the 1 byte after the length and the 2 bytes after the gap count) are skipped
// without being written in retail (uninitialised stack bytes in a counting-free buffer); the port writes zeros so packets are deterministic.
#include "bd/connection/s_ack_chunk.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
uint SAckChunk::serialize(uchar* data, uint size) const
{
    uint offset = Chunk::serialize(data, size);
    const uchar flags = m_flags;
    bool ok = BytePacker::append_buffer(data, size, offset, &offset, &flags, 1);
    const ushort length = 0;
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &length, 2);
    const uchar reserved1 = 0;
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &reserved1, 1);
    ok = ok &&BytePacker::append_buffer(data, size, offset, &offset, &m_cumulativeAck, 2) &&
         BytePacker::append_buffer(data, size, offset, &offset, &m_windowCredit, 4);
    const ushort gap_count = static_cast<ushort>(m_gaps.size());
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &gap_count, 2);
    const ushort reserved2 = 0;
    ok = ok && BytePacker::append_buffer(data, size, offset, &offset, &reserved2, 2);
    for (const GapAckBlock& gap : m_gaps)
    {
        if (!ok) continue;
        const ushort start = static_cast<ushort>(gap.m_start);
        const ushort end = static_cast<ushort>(gap.m_end);
        ok = BytePacker::append_buffer(data, size, offset, &offset, &start, 2) && BytePacker::append_buffer(data, size, offset, &offset, &end, 2);
    }
    return offset;
}

bool SAckChunk::deserialize(const uchar* data, uint size, uint* offset)
{
    uint local = *offset;
    uchar flags = 0;
    bool ok = Chunk::deserialize(data, size, &local) && BytePacker::remove_buffer(data, size, local, &local, &flags, 1);
    m_flags = ok ? flags : 0;
    ushort length = 0;
    ok = ok && BytePacker::remove_buffer(data, size, local, &local, &length, 2);
    local += 1; // reserved byte
    ushort cumulative_ack = 0;
    ok = ok && BytePacker::remove_buffer(data, size, local, &local, &cumulative_ack, 2);
    m_cumulativeAck = ok ? cumulative_ack : 0;
    uint window_credit = 0;
    ok = ok && BytePacker::remove_buffer(data, size, local, &local, &window_credit, 4);
    m_windowCredit = ok ? static_cast<int>(window_credit) : 0;
    ushort gap_count = 0;
    ok = ok && BytePacker::remove_buffer(data, size, local, &local, &gap_count, 2);
    if (!ok) return false;
    local += 2; // reserved bytes
    for (ushort index = 0; index < gap_count; ++index)
    {
        ushort start = 0;
        ushort end = 0;
        if (!BytePacker::remove_buffer(data, size, local, &local, &start, 2) || !BytePacker::remove_buffer(data, size, local, &local, &end, 2)) return false;
        GapAckBlock gap;
        gap.m_start = start;
        gap.m_end = end;
        add_gap(gap);
        BD_LOG(LogType::Info, "info/", "bdConnection/chunks", "gap ack: %hu-%hu", static_cast<unsigned short>(start), static_cast<unsigned short>(end));
    }
    *offset = local;
    return true;
}
} // namespace online_demonware::bd
