// bdUnreliableSendWindow (recomp bdConnection_bdUnreliableSendWindow.cpp: 009ccb30 getDataToSend, 009ccc90 reset).
#include "bd/connection/unreliable_send_window.hpp"

namespace online_demonware::bd
{
void UnreliableSendWindow::get_data_to_send(Packet* packet)
{
    bool added = true;
    while (m_sendQueue.size() != 0 && added)
    {
        const Reference<DataChunk> chunk = m_sendQueue.front();
        chunk->set_sequence_number(m_seqNumber);
        added = packet->add_chunk(Reference<Chunk>(chunk.get()));
        if (added)
        {
            ++m_seqNumber;
            m_sendQueue.remove_at(m_sendQueue.begin());
        }
    }
}

void UnreliableSendWindow::reset()
{
    m_seqNumber = 0;
    m_sendQueue.clear();
}
} // namespace online_demonware::bd
