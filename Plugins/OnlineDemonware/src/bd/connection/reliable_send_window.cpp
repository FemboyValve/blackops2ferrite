// bdReliableSendWindow (recomp bdConnection_bdReliableSendWindow.cpp). RECOVERY FIX list (each is covered by tests/c2_connection_tests.cpp):
//  * 00a8921a / 00a89331: the sequence number operator+ hidden return slot was typed as the right hand operand; every `seq = lastAcked + 1`
//    in getDataToSend is a real addition.
//  * 00a89730: handleAck: nextFree - 1, cumAck + 1, lastAcked + 1, cumAck + gap.start / gap.end, gapEnd + 1 are real operator+/- results.
//  * post-increment of a SequenceNumber returns the old value through a hidden slot; the loops advance the sequence by one per iteration.
//  * Ghidra named the window credit read of handleAck bdInitAckChunk::getPeerTag (a folded getter); it is bdSAckChunk::getWindowCredit.
//  * decreaseCongestionWindow lost its reason argument: PacketLossDetected for the fast retransmit scan, ResendTimerExpired for an RTO expiry,
//    Inactive for 1 s without sending.
// Deviations: the frame index is `value & 0x7f` (retail used a signed modulo that indexes -1 for the initial lastAcked); a null frame chunk
// in the gap loop is not dereferenced.
#include "bd/connection/reliable_send_window.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
ReliableSendWindow::ReliableSendWindow()
    : m_lastAcked(-1), m_nextFree(0), m_timeoutPeriod(0.3f), m_retransmitCountThreshold(3), m_remoteReceiveWindowCredit(kInitialCredit), m_flightSize(0),
      m_partialBytesAcked(0), m_slowStartThresh(kInitialCredit), m_congestionWindow(kMinCongestionWindow)
{
    m_lastSent.start();
}

bool ReliableSendWindow::add(const Reference<DataChunk>& chunk)
{
    const uint index = static_cast<uint>(m_nextFree.get_value()) & (kWindowSize - 1);
    if (m_frame[index].m_chunk.get() != nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/windows", "reliable message window is full.");
        return false;
    }
    chunk->set_sequence_number(static_cast<ushort>(m_nextFree.get_value()));
    MessageFrame frame;
    frame.m_chunk = chunk;
    m_frame[index] = frame;
    m_nextFree++;
    return true;
}

void ReliableSendWindow::decrease_congestion_window(CongestionWindowDecreaseReason reason)
{
    switch (reason)
    {
    case CongestionWindowDecreaseReason::PacketLossDetected:
    {
        int half = m_congestionWindow / 2;
        if (half < kMinCongestionWindow + 1) half = kMinCongestionWindow;
        m_slowStartThresh = half;
        m_congestionWindow = half;
        m_partialBytesAcked = 0;
        break;
    }
    case CongestionWindowDecreaseReason::ResendTimerExpired:
    {
        int half = m_congestionWindow / 2;
        if (half < kMinCongestionWindow + 1) half = kMinCongestionWindow;
        m_partialBytesAcked = 0;
        m_slowStartThresh = half;
        m_congestionWindow = kMtu;
        break;
    }
    case CongestionWindowDecreaseReason::Inactive:
    {
        int half = m_congestionWindow / 2;
        if (half < 0x1421) half = 0x1420;
        m_flightSize = 0;
        m_partialBytesAcked = 0;
        m_congestionWindow = half;
        break;
    }
    }
}

void ReliableSendWindow::increase_congestion_window(uint bytes_acked)
{
    int window = m_congestionWindow;
    if (window > m_flightSize) return; // retail: the window only grows while it is filled
    if (window <= m_slowStartThresh)
    {
        // slow start
        m_congestionWindow = window + (bytes_acked > static_cast<uint>(kMtu) ? kMtu : static_cast<int>(bytes_acked));
        return;
    }
    // congestion avoidance
    m_partialBytesAcked += static_cast<int>(bytes_acked);
    const int partial = m_partialBytesAcked;
    if (window <= partial)
    {
        window += kMtu;
        m_congestionWindow = window;
        if (window < partial) m_partialBytesAcked = partial - window;
        else m_partialBytesAcked = 0;
    }
}

bool ReliableSendWindow::is_empty() const
{
    bool empty = true;
    SequenceNumber seq = m_lastAcked;
    while (seq < m_nextFree)
    {
        if (!empty) return empty;
        if (m_frame[static_cast<uint>(seq.get_value()) & (kWindowSize - 1)].m_chunk.get() != nullptr) empty = false;
        seq++;
    }
    return empty;
}

void ReliableSendWindow::get_data_to_send(Packet* packet)
{
    bool timeout_expired = false; // local_13
    bool fast_retransmit = false; // local_11
    bool data_sent = false;       // local_12

    // RECOVERY FIX (retail 00a8921a): seq = lastAcked + 1
    SequenceNumber seq = m_lastAcked + SequenceNumber(1);
    if (seq < m_nextFree)
    {
        do
        {
            MessageFrame& frame = m_frame[static_cast<uint>(seq.get_value()) & (kWindowSize - 1)];
            if (frame.m_chunk.get() != nullptr)
            {
                const SequenceNumber rebuilt(m_lastAcked, frame.m_chunk->get_sequence_number(), 16);
                if (rebuilt.get_value() != seq.get_value()) BD_LOG(LogType::Error, "err/", "bdConnection/windows", "Window error");
                const int chunk_size = static_cast<int>(frame.m_chunk->get_serialized_size());
                if (frame.m_sendCount == 0) break;
                if (frame.m_missingCount < m_retransmitCountThreshold)
                {
                    if (frame.m_timer.get_elapsed_time_in_seconds() <= m_timeoutPeriod)
                    {
                        seq++;
                        continue;
                    }
                    timeout_expired = true;
                }
                else
                {
                    fast_retransmit = true;
                }
                m_flightSize -= chunk_size;
            }
            seq++;
        } while (seq < m_nextFree);
        if (fast_retransmit) decrease_congestion_window(CongestionWindowDecreaseReason::PacketLossDetected);
        if (timeout_expired)
        {
            decrease_congestion_window(CongestionWindowDecreaseReason::ResendTimerExpired);
            m_timeoutPeriod = m_timeoutPeriod + m_timeoutPeriod;
            if (m_timeoutPeriod > kMaxTimeoutPeriod) m_timeoutPeriod = kMaxTimeoutPeriod;
        }
    }

    bool stop = false;
    // RECOVERY FIX (retail 00a89331): seq = lastAcked + 1
    seq = m_lastAcked + SequenceNumber(1);
    if (seq < m_nextFree)
    {
        do
        {
            if (stop) break;
            const uint index = static_cast<uint>(seq.get_value()) & (kWindowSize - 1);
            MessageFrame& frame = m_frame[index];
            if (frame.m_chunk.get() != nullptr)
            {
                const Reference<DataChunk> chunk = frame.m_chunk;
                const int chunk_size = static_cast<int>(chunk->get_serialized_size());
                if (frame.m_sendCount == 0)
                {
                    if (chunk_size < m_remoteReceiveWindowCredit - m_flightSize)
                    {
                        // rule (a): the remote receive window has credit
                        if (packet->add_chunk(chunk))
                        {
                            frame.m_sendCount++;
                            frame.m_timer.start();
                            m_flightSize += chunk_size;
                            data_sent = true;
                            seq++; // retail continues with the next chunk after rule (a)
                            continue;
                        }
                        BD_LOG(LogType::Info, "info/", "bdConnection/windows", "packet full.");
                    }
                    else if (m_flightSize < m_congestionWindow && chunk_size < kMtu)
                    {
                        // rule (b): one new packet is always allowed while the congestion window has room
                        if (packet->add_chunk(chunk))
                        {
                            BD_LOG(LogType::Info, "info/", "bdConnection/windows", "sent 1 new packet %u (rule b)",
                                static_cast<unsigned>(chunk->get_sequence_number()));
                            frame.m_sendCount++;
                            frame.m_timer.start();
                            m_flightSize += chunk_size;
                            data_sent = true;
                        }
                        else
                        {
                            BD_LOG(LogType::Info, "info/", "bdConnection/windows", "packet full.");
                        }
                    }
                    stop = true;
                }
                else if (frame.m_missingCount < m_retransmitCountThreshold)
                {
                    if (m_timeoutPeriod < frame.m_timer.get_elapsed_time_in_seconds() && m_flightSize < m_congestionWindow)
                    {
                        if (packet->add_chunk(chunk))
                        {
                            BD_LOG(LogType::Info, "info/", "bdConnection/windows", "sent retransmit (rto timeout) %u",
                                static_cast<unsigned>(chunk->get_sequence_number()));
                            frame.m_sendCount++;
                            frame.m_missingCount = 0;
                            frame.m_timer.start();
                            m_flightSize += static_cast<int>(chunk->get_serialized_size());
                            data_sent = true;
                        }
                        else
                        {
                            BD_LOG(LogType::Info, "info/", "bdConnection/windows", "packet full.");
                            stop = true;
                        }
                    }
                }
                else
                {
                    if (packet->add_chunk(chunk))
                    {
                        BD_LOG(LogType::Info, "info/", "bdConnection/windows", "sent retransmit (fast retransmit) %u",
                            static_cast<unsigned>(chunk->get_sequence_number()));
                        frame.m_sendCount++;
                        frame.m_missingCount = 0;
                        frame.m_timer.start();
                        m_flightSize += static_cast<int>(chunk->get_serialized_size());
                        data_sent = true;
                    }
                    else
                    {
                        BD_LOG(LogType::Info, "info/", "bdConnection/windows", "packet full.");
                        stop = true;
                    }
                }
            }
            seq++;
        } while (seq < m_nextFree);
        if (data_sent)
        {
            m_lastSent.start();
            return;
        }
    }
    if (m_lastSent.get_elapsed_time_in_seconds() <= 1.0f) return;
    decrease_congestion_window(CongestionWindowDecreaseReason::Inactive);
    m_lastSent.start();
}

bool ReliableSendWindow::handle_ack(const Reference<SAckChunk>& chunk, float* rtt)
{
    const SequenceNumber cumulative(m_lastAcked, chunk->get_cumulative_ack(), 16);
    bool ok = true;
    // RECOVERY FIX (retail 00a89730): last sent = nextFree - 1
    const SequenceNumber last_sent = m_nextFree - SequenceNumber(1);
    if (cumulative > last_sent)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/windows", "Acking unsent chunk.");
        return false;
    }
    if (m_lastAcked.get_value() > cumulative.get_value()) return ok; // an old ack: nothing to do

    const uint cumulative_index = static_cast<uint>(cumulative.get_value()) & (kWindowSize - 1);
    if (m_frame[cumulative_index].m_chunk.get() == nullptr || m_frame[cumulative_index].m_sendCount != 1) *rtt = 0.0f;
    else *rtt = m_frame[cumulative_index].m_timer.get_elapsed_time_in_seconds();

    m_remoteReceiveWindowCredit = chunk->get_window_credit();
    m_flightSize = 0;
    // the flight size is rebuilt from the chunks that stay in the window: cumAck + 1 ...
    SequenceNumber walk = cumulative + SequenceNumber(1);
    uint scanned = 0;
    do
    {
        const MessageFrame& frame = m_frame[static_cast<uint>(walk.get_value()) & (kWindowSize - 1)];
        if (frame.m_chunk.get() == nullptr) break;
        m_flightSize += static_cast<int>(frame.m_chunk->get_serialized_size()) * frame.m_sendCount;
        ++scanned;
        walk++;
    } while (scanned < kWindowSize);

    uint bytes_acked = 0;
    // lastAcked + 1 .. cumAck leave the window
    SequenceNumber acked = m_lastAcked + SequenceNumber(1);
    while (acked <= cumulative)
    {
        MessageFrame& frame = m_frame[static_cast<uint>(acked.get_value()) & (kWindowSize - 1)];
        if (frame.m_chunk.get() == nullptr)
        {
            BD_LOG(LogType::Warning, "warn/", "bdConnection/windows", "Invalid ack.");
            ok = false;
        }
        else
        {
            bytes_acked += frame.m_chunk->get_serialized_size();
            frame.m_chunk.reset();
            frame.m_timer.reset();
        }
        acked++;
    }

    LinkedList<GapAckBlock>& gaps = chunk->get_gap_list();
    SequenceNumber next = cumulative + SequenceNumber(1);
    while (ok && gaps.size() != 0)
    {
        const GapAckBlock gap = gaps.front();
        const SequenceNumber gap_start = cumulative + SequenceNumber(static_cast<int>(gap.m_start)); // cumAck + gap.start
        const SequenceNumber gap_end = cumulative + SequenceNumber(static_cast<int>(gap.m_end));     // cumAck + gap.end
        SequenceNumber seq = next;
        while (seq <= gap_end)
        {
            MessageFrame& frame = m_frame[static_cast<uint>(seq.get_value()) & (kWindowSize - 1)];
            if (frame.m_chunk.get() == nullptr)
            {
                BD_LOG(LogType::Warning, "warn/", "bdConnection/windows", "Shouldn't be null!");
                ok = false;
            }
            if (frame.m_sendCount == 0)
            {
                BD_LOG(LogType::Warning, "warn/", "bdConnection/windows", "Send count should be > 0");
                ok = false;
            }
            if (seq < gap_start)
            {
                // reported missing by a later gap: one more missing report
                frame.m_missingCount++;
                if (frame.m_gapAcked)
                {
                    frame.m_gapAcked = false;
                    if (frame.m_timer.get_elapsed_time_in_seconds() == 0.0f) frame.m_timer.start();
                }
            }
            else
            {
                frame.m_gapAcked = true;
                frame.m_timer.start();
                if (frame.m_chunk.get() != nullptr) bytes_acked += frame.m_chunk->get_serialized_size();
            }
            seq++;
        }
        next = gap_end + SequenceNumber(1); // gapEnd + 1
        gaps.remove_at(gaps.begin());
    }

    increase_congestion_window(bytes_acked);
    m_lastAcked = cumulative;
    return ok;
}
} // namespace online_demonware::bd
