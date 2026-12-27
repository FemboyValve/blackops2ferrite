// bdSequenceNumberStore (chunk C1): replay window of the last 32 sequence numbers (bit i = "lastSeq - i was seen").
#pragma once

#include "bd/core/sequence_number.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class SequenceNumberStore
{
public:
    explicit SequenceNumberStore(const SequenceNumber& initial) : m_bitmap(0), m_lastSeq(initial) {}
    SequenceNumberStore() : m_bitmap(0), m_lastSeq() {}

    // ValidLarger (< 32 ahead, window shifted), ValidMuchLarger (>= 32 ahead, window reset to 1), ValidSmaller (inside the window and not
    // seen yet), InvalidDuplicate (seen), InvalidSmaller (older than the window). RECOVERY FIX (retail 00a8e100): delta = thisSeq - last
    // (larger case) or last - thisSeq (smaller case); Ghidra wrote it into the argument slot.
    SequenceStatus check(const SequenceNumber& this_seq);
    const SequenceNumber& get_last_sequence_number() const { return m_lastSeq; }
    uint get_bitmap() const { return m_bitmap; }

private:
    uint m_bitmap;
    SequenceNumber m_lastSeq;
};
} // namespace online_demonware::bd
