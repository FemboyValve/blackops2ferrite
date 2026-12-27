// bdSAckChunk (chunk C2, recomp bdConnection_bdSAckChunk.cpp: 009d0020 default ctor, 009d0050 (windowCredit, flags) ctor, 009d0090 dtor,
// 009d0120 addGap, 009d0140 deserialize, 00957bf0 getCumulativeAck, 009cfe00 getGapList, 009cfeb0 serialize, 009cfdf0 setCumulativeAck,
// 009cfe10 setWindowCredit; the list template instance 009cfe20 insertAfter).
//
// Selective acknowledgement of the reliable stream. Wire: type 5 | flags | length 0 (2) | 1 reserved byte | cumulativeAck (2) |
// windowCredit (4) | gapCount (2) | 2 reserved bytes | gapCount x {start (2), end (2)}. The gap offsets are relative to the cumulative ack:
// a gap {start, end} acknowledges cumulativeAck + start .. cumulativeAck + end.
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/core/containers.hpp"

namespace online_demonware::bd
{
// bdSAckChunk::bdGapAckBlock
struct GapAckBlock
{
    uint m_start = 0;
    uint m_end = 0;
};

class SAckChunk : public Chunk
{
public:
    SAckChunk() : Chunk(ChunkType::SAck), m_flags(0), m_cumulativeAck(0), m_windowCredit(0) {}
    explicit SAckChunk(int window_credit, uchar flags = 0) : Chunk(ChunkType::SAck), m_flags(flags), m_cumulativeAck(0), m_windowCredit(window_credit) {}
    ~SAckChunk() override = default;

    void add_gap(const GapAckBlock& gap) { m_gaps.push_back(gap); }
    LinkedList<GapAckBlock>& get_gap_list() { return m_gaps; }
    const LinkedList<GapAckBlock>& get_gap_list() const { return m_gaps; }
    ushort get_cumulative_ack() const { return m_cumulativeAck; }
    void set_cumulative_ack(ushort seq_num_ack) { m_cumulativeAck = seq_num_ack; }
    int get_window_credit() const { return m_windowCredit; }
    void set_window_credit(int credit) { m_windowCredit = credit; }
    uchar get_flags() const { return m_flags; }

    uint serialize(uchar* data, uint size) const override;
    bool deserialize(const uchar* data, uint size, uint* offset) override;

private:
    uchar m_flags; // bdSAckFlags (BD_SC_NO_FLAGS = 0)
    ushort m_cumulativeAck;
    LinkedList<GapAckBlock> m_gaps;
    int m_windowCredit;
};
} // namespace online_demonware::bd
