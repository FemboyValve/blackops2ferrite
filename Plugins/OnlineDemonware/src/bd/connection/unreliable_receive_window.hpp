// bdUnreliableReceiveWindow (chunk C2, recomp bdConnection_bdUnreliableReceiveWindow.cpp: 009cdaf0 ctor, 009cd9c0 dtor, 009cdb50 add,
// 009cd9d0 getNextToRead, 009cda60 reset). Keeps chunks whose (unwrapped) counter is larger than the last accepted one; older ones are dropped
// silently (the add still succeeds).
#pragma once

#include "bd/connection/data_chunk.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/sequence_number.hpp"

namespace online_demonware::bd
{
class UnreliableReceiveWindow
{
public:
    UnreliableReceiveWindow() : m_seqNumber(-1) {}
    ~UnreliableReceiveWindow() = default;
    UnreliableReceiveWindow(const UnreliableReceiveWindow&) = delete;
    UnreliableReceiveWindow& operator=(const UnreliableReceiveWindow&) = delete;

    bool add(const Reference<DataChunk>& chunk);
    Reference<DataChunk> get_next_to_read();
    void reset();
    const SequenceNumber& get_sequence_number() const { return m_seqNumber; }

private:
    SequenceNumber m_seqNumber;
    LinkedList<Reference<DataChunk>> m_recvQueue;
};
} // namespace online_demonware::bd
