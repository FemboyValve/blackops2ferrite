// bdUnreliableSendWindow (chunk C2, recomp bdConnection_bdUnreliableSendWindow.cpp: 009ccd10 ctor, 009ccb20 dtor, 009ccd60 add,
// 009ccb30 getDataToSend, 009ccc90 reset; list instances 009cf560 removeAt). A FIFO of data chunks that get a 16 bit counter when they are
// put into a packet; nothing is retransmitted.
#pragma once

#include "bd/connection/data_chunk.hpp"
#include "bd/connection/packet.hpp"
#include "bd/core/containers.hpp"

namespace online_demonware::bd
{
class UnreliableSendWindow
{
public:
    UnreliableSendWindow() : m_seqNumber(0) {}
    ~UnreliableSendWindow() = default;
    UnreliableSendWindow(const UnreliableSendWindow&) = delete;
    UnreliableSendWindow& operator=(const UnreliableSendWindow&) = delete;

    void add(const Reference<DataChunk>& chunk) { m_sendQueue.push_back(chunk); }
    // Moves queued chunks into the packet until it is full (each moved chunk gets the next counter value).
    void get_data_to_send(Packet* packet);
    // Drops the queue and restarts the counter at 0.
    void reset();
    uint get_queued_count() const { return m_sendQueue.size(); }

private:
    ushort m_seqNumber;
    LinkedList<Reference<DataChunk>> m_sendQueue;
};
} // namespace online_demonware::bd
