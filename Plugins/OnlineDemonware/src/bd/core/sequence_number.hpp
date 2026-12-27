// bdSequenceNumber (chunk C1): an extended (unwrapped) sequence number rebuilt from the low `bits` bits sent on the wire.
// set(last, seq, bits): picks the unwrapped value nearest to `last` that has the same low bits as `seq` (range 2^bits).
// Operators work on the unwrapped int. RECOVERY FIX (retail 00a8dfd0 / 00a8e010): operator+ and operator- are
// result = this +/- other (Ghidra typed the hidden return slot as the right-hand operand).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class SequenceNumber
{
public:
    SequenceNumber() : m_seqNum(0) {}
    explicit SequenceNumber(int value) : m_seqNum(value) {}
    SequenceNumber(const SequenceNumber& last, uint seq_number, uint bits);

    int get_value() const { return m_seqNum; }
    void set(const SequenceNumber& last, uint seq_number, uint bits);

    SequenceNumber operator+(const SequenceNumber& other) const;
    SequenceNumber operator-(const SequenceNumber& other) const;
    SequenceNumber operator++(int); // post-increment: returns the old value
    bool operator<(const SequenceNumber& other) const { return m_seqNum < other.m_seqNum; }
    bool operator<=(const SequenceNumber& other) const { return m_seqNum <= other.m_seqNum; }
    bool operator>(const SequenceNumber& other) const { return other.m_seqNum < m_seqNum; }
    bool operator>=(const SequenceNumber& other) const { return other.m_seqNum <= m_seqNum; }
    bool operator==(const SequenceNumber& other) const { return m_seqNum == other.m_seqNum; }
    bool operator!=(const SequenceNumber& other) const { return m_seqNum != other.m_seqNum; }

private:
    int m_seqNum;
};
} // namespace online_demonware::bd
