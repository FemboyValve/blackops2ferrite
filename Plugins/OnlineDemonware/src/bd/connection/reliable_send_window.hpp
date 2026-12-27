// bdReliableSendWindow (chunk C2, recomp bdConnection_bdReliableSendWindow.cpp: 009cbe60 ctor, 009cbf20 dtor, 009cc520 add,
// 009cbcb0 decreaseCongestionWindow, 009cbfb0 getDataToSend, 009cc650 handleAck, 009cbc30 increaseCongestionWindow, 009cc4b0 isEmpty,
// 009cbc20 setTimeoutPeriod, 009cbd60 / 009cbdc0 / 009cbf40 bdMessageFrame ctor / ctor(chunk) / operator=).
//
// Sender of the reliable stream: a 128 slot ring of unacknowledged data chunks indexed by sequenceNumber & 0x7f, an SCTP style congestion
// window (slow start / congestion avoidance, 0x508 = 1288 byte MTU) and a retransmission timer. Constants: remote credit and slow start
// threshold start at 15000, congestion window at 0xa10 (2 MTU), retransmit threshold 3 missing reports, timeout period 0.3 s.
#pragma once

#include "bd/connection/data_chunk.hpp"
#include "bd/connection/packet.hpp"
#include "bd/connection/s_ack_chunk.hpp"
#include "bd/core/sequence_number.hpp"
#include "bd/core/stopwatch.hpp"

namespace online_demonware::bd
{
// bdCongestionWindowDecreaseReason
enum class CongestionWindowDecreaseReason : int
{
    PacketLossDetected = 0,
    ResendTimerExpired = 1,
    Inactive = 2,
};

class ReliableSendWindow
{
public:
    static constexpr uint kWindowSize = 0x80;
    static constexpr int kMtu = 0x508;
    static constexpr int kInitialCredit = 15000;
    static constexpr int kMinCongestionWindow = 0xa10;
    static constexpr float kMaxTimeoutPeriod = 2.0f;

    // bdReliableSendWindow::bdMessageFrame
    struct MessageFrame
    {
        Reference<DataChunk> m_chunk;
        Stopwatch m_timer;
        uchar m_sendCount = 0;
        uchar m_missingCount = 0;
        bool m_gapAcked = false;
    };

    ReliableSendWindow();
    ~ReliableSendWindow() = default;
    ReliableSendWindow(const ReliableSendWindow&) = delete;
    ReliableSendWindow& operator=(const ReliableSendWindow&) = delete;

    // Gives the chunk the next sequence number; false (warn "reliable message window is full.") when its slot is still in use.
    bool add(const Reference<DataChunk>& chunk);
    // Retransmission scan + new data selection (rule a / rule b / RTO retransmit / fast retransmit), appends chunks to the packet.
    void get_data_to_send(Packet* packet);
    // Processes a selective ack; `*rtt` receives the round trip time of the cumulatively acked chunk (0 when unknown). False = invalid ack.
    bool handle_ack(const Reference<SAckChunk>& chunk, float* rtt);
    void increase_congestion_window(uint bytes_acked);
    void decrease_congestion_window(CongestionWindowDecreaseReason reason);
    bool is_empty() const;
    void set_timeout_period(float secs) { m_timeoutPeriod = secs; }

    float get_timeout_period() const { return m_timeoutPeriod; }
    int get_congestion_window() const { return m_congestionWindow; }
    int get_slow_start_threshold() const { return m_slowStartThresh; }
    int get_flight_size() const { return m_flightSize; }
    int get_remote_receive_window_credit() const { return m_remoteReceiveWindowCredit; }
    const SequenceNumber& get_last_acked() const { return m_lastAcked; }
    const SequenceNumber& get_next_free() const { return m_nextFree; }

private:
    SequenceNumber m_lastAcked;
    SequenceNumber m_nextFree;
    float m_timeoutPeriod;
    uchar m_retransmitCountThreshold;
    MessageFrame m_frame[kWindowSize];
    int m_remoteReceiveWindowCredit;
    int m_flightSize;
    int m_partialBytesAcked;
    int m_slowStartThresh;
    int m_congestionWindow;
    Stopwatch m_lastSent;
};
} // namespace online_demonware::bd
