// bdUnreliableReceiveWindow (recomp bdConnection_bdUnreliableReceiveWindow.cpp: 009cdb50 add, 009cd9d0 getNextToRead, 009cda60 reset).
#include "bd/connection/unreliable_receive_window.hpp"

namespace online_demonware::bd
{
bool UnreliableReceiveWindow::add(const Reference<DataChunk>& chunk)
{
    const SequenceNumber seq(m_seqNumber, chunk->get_sequence_number(), 16);
    if (seq > m_seqNumber)
    {
        m_recvQueue.push_back(chunk);
        m_seqNumber = seq;
    }
    return true;
}

Reference<DataChunk> UnreliableReceiveWindow::get_next_to_read()
{
    Reference<DataChunk> result;
    if (m_recvQueue.size() != 0)
    {
        result = m_recvQueue.front();
        m_recvQueue.remove_at(m_recvQueue.begin());
    }
    return result;
}

void UnreliableReceiveWindow::reset()
{
    m_seqNumber = SequenceNumber(-1);
    m_recvQueue.clear();
}
} // namespace online_demonware::bd
