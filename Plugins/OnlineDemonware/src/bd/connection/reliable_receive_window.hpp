// bdReliableReceiveWindow (chunk C2, recomp bdConnection_bdReliableReceiveWindow.cpp: 009cb4a0 ctor, 009cb500 dtor, 009cba60 add,
// 009cb7e0 calculateAck, 009cb590 getDataToSend, 009cb630 getNextToRead).
//
// Receiver of the reliable stream: a 128 slot ring of chunks that arrived out of order (slot = sequence & 0x7f), the cumulative ack
// point and a rebuilt selective ack (gap list) that is handed to the packet builder. The advertised credit starts at 15000 bytes.
#pragma once

#include "bd/connection/data_chunk.hpp"
#include "bd/connection/packet.hpp"
#include "bd/connection/s_ack_chunk.hpp"
#include "bd/core/sequence_number.hpp"

namespace online_demonware::bd
{
class ReliableReceiveWindow
{
public:
    static constexpr uint kWindowSize = 0x80;
    static constexpr int kInitialCredit = 15000;

    ReliableReceiveWindow();
    ~ReliableReceiveWindow() = default;
    ReliableReceiveWindow(const ReliableReceiveWindow&) = delete;
    ReliableReceiveWindow& operator=(const ReliableReceiveWindow&) = delete;

    // Stores a received chunk; false when the window or the credit is exceeded (the SACK is recalculated in every case).
    bool add(const Reference<DataChunk>& chunk);
    // Rebuilds m_sack from the received/missing pattern (cumulative ack + gap blocks).
    void calculate_ack();
    // Moves the pending SACK into the packet (it stays pending when it does not fit).
    void get_data_to_send(Packet* packet);
    // The next in-order chunk, or a null reference.
    Reference<DataChunk> get_next_to_read();

    const SequenceNumber& get_newest() const { return m_newest; }
    const SequenceNumber& get_last_cumulative() const { return m_lastCumulative; }
    const SequenceNumber& get_last_dispatched() const { return m_lastDispatched; }
    const Reference<SAckChunk>& get_sack() const { return m_sack; }
    int get_used_credit() const { return m_recvWindowUsedCredit; }

private:
    SequenceNumber m_newest;
    SequenceNumber m_lastCumulative;
    SequenceNumber m_lastDispatched;
    Reference<DataChunk> m_frame[kWindowSize];
    bool m_shouldAck;
    int m_recvWindowCredit;
    int m_recvWindowUsedCredit;
    Reference<SAckChunk> m_sack;
};
} // namespace online_demonware::bd
