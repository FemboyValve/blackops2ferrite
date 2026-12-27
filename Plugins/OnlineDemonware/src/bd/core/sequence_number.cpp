// bdSequenceNumber (recomp bdCore/bdCore_bdSequenceNumber.cpp: 009d1780 bdSequenceNumber(last,seq,bits), 009d1560 set, 00926860 getValue,
// 009d1680 operator+, 009d16c0 operator-, 009d16a0 operator++, 009d1700/009d1720/009d1740/009d1760/009d16e0 comparisons).
#include "bd/core/sequence_number.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
SequenceNumber::SequenceNumber(const SequenceNumber& last, uint seq_number, uint bits) : m_seqNum(-1) { set(last, seq_number, bits); }

SequenceNumber SequenceNumber::operator+(const SequenceNumber& other) const { return SequenceNumber(m_seqNum + other.m_seqNum); }
SequenceNumber SequenceNumber::operator-(const SequenceNumber& other) const { return SequenceNumber(m_seqNum - other.m_seqNum); }

SequenceNumber SequenceNumber::operator++(int)
{
    SequenceNumber old(m_seqNum);
    ++m_seqNum;
    return old;
}

void SequenceNumber::set(const SequenceNumber& last, uint seq_number, uint bits)
{
    const int last_value = last.m_seqNum;
    const int range = static_cast<int>(2u << ((bits - 1) & 0x1f)); // 2^bits (bits is 1..31 in every caller; 0 would divide by zero in retail too)
    if (range == 0)
    {
        m_seqNum = static_cast<int>(seq_number);
        return;
    }
    const int last_low = last_value % range;
    const int seq_low = static_cast<int>(seq_number) % range;
    if (last_low < 0) // `last` is still the "unset" value (-1): take the received number as is
    {
        m_seqNum = static_cast<int>(seq_number);
        return;
    }
    if (last_low == seq_low)
    {
        m_seqNum = last_value;
        return;
    }
    const int half = range / 2;
    const bool forward = (last_low < seq_low && seq_low - last_low < half) || (seq_low < last_low && half < last_low - seq_low);
    const bool backward = (last_low < seq_low && half < seq_low - last_low) || (seq_low < last_low && last_low - seq_low < half);
    int wraps = 0; // retail iVar6: +1 = next cycle, -1 = previous cycle
    if (backward)
    {
        if (seq_low < last_low) wraps = 0;
        else if (last_low < seq_low) wraps = -1;
        else if (forward && seq_low < last_low) wraps = 1;
    }
    else if (!forward)
    {
        BD_LOG(LogType::Warning, "warn/", "bdCore/bdContainers/sequenceNumber", "Sequence numbers are too far away and cannot be compared.");
    }
    else if (seq_low < last_low) wraps = 1;
    m_seqNum = wraps * range + seq_low + (last_value - last_low);
}
} // namespace online_demonware::bd
