// bdReliableReceiveWindow (recomp bdConnection_bdReliableReceiveWindow.cpp). RECOVERY FIX list (tested in tests/c2_connection_tests.cpp):
//  * 00a88ce0: add(): the upper window bound is `lastDispatched + 128` (hidden return operator+).
//  * 00a88a60: calculateAck(): the scan starts at max(lastCumulative, lastDispatched) + 1.
//  * 00a88910: getNextToRead(): next = lastDispatched + 1.
//  * calculateAck(): the gap block {start, end} is ONE bdGapAckBlock copied by addGap (MSVC /GS reordered the two stack locals in retail);
//    gap start = seq - cumAck (00a88bee), gap end = (seq - 1) - cumAck (00a88c0c), trailing gap end = (seq - 1) - cumAck (00a88c74).
//  * the post-increment hidden return slot (the loops step one sequence number at a time).
#include "bd/connection/reliable_receive_window.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
ReliableReceiveWindow::ReliableReceiveWindow()
    : m_newest(-1), m_lastCumulative(-1), m_lastDispatched(-1), m_shouldAck(false), m_recvWindowCredit(kInitialCredit), m_recvWindowUsedCredit(0)
{
}

bool ReliableReceiveWindow::add(const Reference<DataChunk>& chunk)
{
    bool result = true;
    const SequenceNumber seq(m_newest, chunk->get_sequence_number(), 16);
    const int chunk_size = static_cast<int>(chunk->get_serialized_size());
    if (seq < m_newest || m_recvWindowUsedCredit + chunk_size <= m_recvWindowCredit)
    {
        // RECOVERY FIX (retail 00a88ce0): upper bound = lastDispatched + 128
        const SequenceNumber upper = m_lastDispatched + SequenceNumber(0x80);
        if (seq > upper)
        {
            BD_LOG(LogType::Info, "info/", "bdConnection/windows", "Window overflow (a) - info only");
            result = false;
        }
        else if (seq > m_lastDispatched)
        {
            const uint index = static_cast<uint>(seq.get_value()) & (kWindowSize - 1);
            if (m_frame[index].get() == nullptr)
            {
                m_recvWindowUsedCredit += static_cast<int>(chunk->get_serialized_size());
                m_frame[index] = chunk;
                if (seq > m_newest) m_newest = seq;
            }
            else if (m_frame[index]->get_sequence_number() != chunk->get_sequence_number())
            {
                BD_LOG(LogType::Error, "err/", "bdConnection/windows", "Window overflow (b) - error");
                result = false;
            }
        }
    }
    else
    {
        BD_LOG(LogType::Info, "info/", "bdConnection/windows", "Not enough recv window credit.");
        result = false;
    }
    calculate_ack();
    return result;
}

void ReliableReceiveWindow::calculate_ack()
{
    // RECOVERY FIX (retail 00a88a60): start = max(lastCumulative, lastDispatched) + 1
    const SequenceNumber& start_from = m_lastCumulative > m_lastDispatched ? m_lastCumulative : m_lastDispatched;
    SequenceNumber seq = start_from + SequenceNumber(1);
    while (seq <= m_newest)
    {
        if (m_frame[static_cast<uint>(seq.get_value()) & (kWindowSize - 1)].get() == nullptr) break;
        m_lastCumulative = seq;
        seq++;
    }
    if (m_lastCumulative == SequenceNumber(-1)) return;

    m_sack = Reference<SAckChunk>(new SAckChunk(m_recvWindowCredit - m_recvWindowUsedCredit, 0));
    GapAckBlock gap; // RECOVERY FIX: start and end are one bdGapAckBlock
    seq = m_lastCumulative + SequenceNumber(1);
    while (seq <= m_newest)
    {
        if (m_frame[static_cast<uint>(seq.get_value()) & (kWindowSize - 1)].get() == nullptr)
        {
            if (gap.m_start != 0)
            {
                gap.m_end = static_cast<uint>(((seq - SequenceNumber(1)) - m_lastCumulative).get_value()); // (seq - 1) - cumAck
                m_sack->add_gap(gap);
                gap.m_start = 0;
                gap.m_end = 0;
            }
        }
        else if (gap.m_start == 0)
        {
            gap.m_start = static_cast<uint>((seq - m_lastCumulative).get_value()); // seq - cumAck
        }
        seq++;
    }
    if (gap.m_start != 0)
    {
        gap.m_end = static_cast<uint>(((seq - SequenceNumber(1)) - m_lastCumulative).get_value()); // trailing gap: (seq - 1) - cumAck
        m_sack->add_gap(gap);
    }
    m_sack->set_cumulative_ack(static_cast<ushort>(m_lastCumulative.get_value()));
}

void ReliableReceiveWindow::get_data_to_send(Packet* packet)
{
    if (m_sack.get() == nullptr) return;
    if (packet->add_chunk(Reference<Chunk>(m_sack.get())))
    {
        m_sack.reset();
        return;
    }
    BD_LOG(LogType::Info, "info/", "bdConnection/windows", "SACK chunk didn't fit in packet");
}

Reference<DataChunk> ReliableReceiveWindow::get_next_to_read()
{
    Reference<DataChunk> result;
    // RECOVERY FIX (retail 00a88910): next = lastDispatched + 1
    const SequenceNumber next = m_lastDispatched + SequenceNumber(1);
    const uint index = static_cast<uint>(m_lastDispatched.get_value() + 1) & (kWindowSize - 1);
    if (m_frame[index].get() == nullptr) return result;
    const SequenceNumber rebuilt(m_lastDispatched, m_frame[index]->get_sequence_number(), 16);
    if (next == rebuilt)
    {
        result = m_frame[index];
        m_frame[index].reset();
        m_lastDispatched = rebuilt;
        m_recvWindowUsedCredit -= static_cast<int>(result->get_serialized_size());
        if (m_sack.get() == nullptr) BD_LOG(LogType::Error, "err/", "bdConnection/windows", "No SACK available");
        else m_sack->set_window_credit(m_recvWindowCredit - m_recvWindowUsedCredit);
    }
    else
    {
        BD_LOG(LogType::Info, "info/", "bdConnection/windows", "unexpected seq number. (%d != %d)", next.get_value(), rebuilt.get_value());
    }
    return result;
}
} // namespace online_demonware::bd
