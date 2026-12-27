// bdBandwidthTestClient. Recomp: bdLobby/bdLobby_bdBandwidthTest.cpp. The only task this class emits (finalizeTest, service 0x12 task 1) goes through the
// allowlist RemoteTaskDispatcher (RemoteTaskManager::submit_task) and is Telemetry / Refused.
#include "bd/lobby/bandwidth_test.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/memory.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/platform/platform_log.hpp"

#include <cmath>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "bdBandwidthTestClient";

float ms_to_seconds(uint milliseconds) { return static_cast<float>(milliseconds) / 1000.0f; }
} // namespace

BandwidthTestClient::BandwidthTestClient() = default;

BandwidthTestClient::~BandwidthTestClient()
{
    stop();
    if (m_initStatus != BandwidthTestInitStatus::Uninitialized) quit();
}

bool BandwidthTestClient::init(LobbyService* lobby_service)
{
    if (lobby_service == nullptr) return false;
    m_lobbyService = lobby_service;
    if (m_initStatus == BandwidthTestInitStatus::Initialized) return true;
    if (!m_socket.create(false, false) || m_socket.bind(static_cast<ushort>(0)) != SocketStatus::Success)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient failed to create the UDP socket.");
        return false;
    }
    m_initStatus = BandwidthTestInitStatus::Initialized;
    return true;
}

void BandwidthTestClient::begin_request_for_tests(const Reference<RemoteTask>& request_task, BandwidthTestType type)
{
    m_remoteTask = request_task;
    m_type = type;
    m_testStatus = BandwidthTestStatus::RequestingTest;
}

void BandwidthTestClient::quit()
{
    if (m_initStatus == BandwidthTestInitStatus::Uninitialized)
    {
        BD_LOG(LogType::Info, "info/", kChannel, "quit called on uninitialized bdBandwidthTestClient instance.");
        return;
    }
    if (!m_socket.close()) BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient failed to close UDP socket.");
    m_initStatus = BandwidthTestInitStatus::Uninitialized;
    BD_LOG(LogType::Info, "info/", kChannel, "Quit client.");
}

void BandwidthTestClient::stop()
{
    BD_LOG(LogType::Info, "info/", kChannel, "Stopping bandwidth test of type: %u.", static_cast<uint>(m_type));
    m_remoteTask.reset();
    if (m_packetBuffer != nullptr)
    {
        Memory::deallocate(m_packetBuffer);
        m_packetBuffer = nullptr;
    }
    m_error = LobbyErrorCode::NoError;
    m_testStatus = BandwidthTestStatus::Idle;
}

void BandwidthTestClient::pump()
{
    if (m_initStatus != BandwidthTestInitStatus::Initialized) BD_LOG(LogType::Warning, "warn/", kChannel, "Pumping uninitialized bdBandwidthTestClient.");
    switch (m_testStatus)
    {
    case BandwidthTestStatus::Idle: BD_LOG(LogType::Warning, "warn/", kChannel, "Pumping idle bdBandwidthTestClient."); break;
    case BandwidthTestStatus::RequestingTest: pump_request(); break;
    case BandwidthTestStatus::UploadWaiting: pump_upload_wait(); break;
    case BandwidthTestStatus::UploadSending: pump_upload_send(); break;
    case BandwidthTestStatus::DownloadWaiting:
    case BandwidthTestStatus::DownloadReceiving: pump_download_receive(); break;
    case BandwidthTestStatus::Finalizing: pump_finalize(); break;
    case BandwidthTestStatus::Done: break;
    }
}

void BandwidthTestClient::pump_request()
{
    m_error = LobbyErrorCode::HandleTaskFailed;
    if (!m_remoteTask || m_testStatus != BandwidthTestStatus::RequestingTest) return;
    switch (m_remoteTask->get_status())
    {
    case TaskStatus::Empty: BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient status is BD_BANDWIDTH_TEST_REQUESTING_TEST but task is bdRemoteTask::BD_EMPTY."); break;
    case TaskStatus::Pending: m_error = LobbyErrorCode::NoError; break;
    case TaskStatus::Done:
    {
        m_error = LobbyErrorCode::NoError;
        Reference<ByteBuffer> reply = m_remoteTask->get_byte_results();
        m_remoteTask.reset();
        handle_request_reply(reply);
        break;
    }
    case TaskStatus::TimedOut: BD_LOG(LogType::Warning, "warn/", kChannel, "bdBandwidthTestClient test request timed out."); break;
    case TaskStatus::MaxStatus: BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient test request invalid remote task state (bdRemoteTask::BD_MAX_STATUS)."); break;
    default: break;
    }
}

void BandwidthTestClient::handle_request_reply(Reference<ByteBuffer> reply)
{
    m_error = LobbyErrorCode::HandleTaskFailed;
    uchar status = 0;
    if (!reply || !reply->read(&status, 1)) return;
    if (status == 1)
    {
        ushort code = 0;
        if (reply->read(&code, 2))
            m_error = static_cast<LobbyErrorCode>(code);
        else
            BD_LOG(LogType::Error, "err/", kChannel, "Failed to parse bandwidth test error code.");
        BD_LOG(LogType::Info, "info/", kChannel, "Request for bandwidth test rejected (%u).", static_cast<uint>(m_error));
        return;
    }
    if (status != 0) return;
    bool ok = reply->read(&m_packetSize, 4) && reply->read(&m_numPackets, 4) && reply->read(&m_senderInitialWait, 4) && reply->read(&m_sendDuration, 4) &&
              reply->read(&m_receiverInitialWait, 4) && reply->read(&m_receiveDuration, 4) && reply->read(&m_lingerDuration, 4) && reply->read(&m_lsgPort, 2) &&
              reply->read(&m_lsgAddr, 4);
    std::memset(m_cookie, 0, sizeof(m_cookie));
    for (uint i = 0; i < sizeof(m_cookie) && ok; ++i) ok = reply->read(&m_cookie[i], 1);
    // RECOVERY NOTE: retail reallocates the packet buffer with the (untrusted) packet size before checking the parse result; here a failed parse
    // or a packet size of 0 keeps the previous buffer and fails the reply.
    uchar* buffer = ok && m_packetSize != 0 ? static_cast<uchar*>(Memory::reallocate(m_packetBuffer, m_packetSize)) : nullptr;
    if (!ok || buffer == nullptr)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Failed to parse bandwidth test reply.");
        return;
    }
    m_packetBuffer = buffer;
    m_error = LobbyErrorCode::NoError;
    start_upload_test();
}

void BandwidthTestClient::start_upload_test()
{
    BD_LOG(LogType::Info, "info/", kChannel,
        "Starting upload test: m_packetSize:%u m_numPackets:%u m_senderInitialWait:%u m_sendDuration:%u m_receiverInitialWait:%u m_receiveDuration:%u m_lingerDuration:%u m_lsgPort:%u m_lsgAddr:%u ",
        m_packetSize, m_numPackets, m_senderInitialWait, m_sendDuration, m_receiverInitialWait, m_receiveDuration, m_lingerDuration, static_cast<uint>(m_lsgPort), m_lsgAddr);
    m_timer.start();
    m_testStatus = BandwidthTestStatus::UploadWaiting;
}

void BandwidthTestClient::start_download_test()
{
    BD_LOG(LogType::Info, "info/", kChannel,
        "Starting download test: m_packetSize:%u m_numPackets:%u m_senderInitialWait:%u m_sendDuration:%u m_receiverInitialWait:%u m_receiveDuration:%u m_lingerDuration:%u m_lsgPort:%u m_lsgAddr:%u ",
        m_packetSize, m_numPackets, m_senderInitialWait, m_sendDuration, m_receiverInitialWait, m_receiveDuration, m_lingerDuration, static_cast<uint>(m_lsgPort), m_lsgAddr);
    m_testStatus = BandwidthTestStatus::DownloadWaiting;
    m_timer.start();
    m_seqNumberTotal = 0;
}

void BandwidthTestClient::pump_upload_wait()
{
    if (ms_to_seconds(m_senderInitialWait) < m_timer.get_elapsed_time_in_seconds())
    {
        m_testStatus = BandwidthTestStatus::UploadSending;
        m_nextPacketNum = 0;
        m_timer.start();
    }
}

void BandwidthTestClient::pump_upload_send()
{
    const float send_seconds = ms_to_seconds(m_sendDuration);
    const auto progress = [&]()
    {
        float fraction = m_timer.get_elapsed_time_in_seconds() / send_seconds;
        if (fraction > 1.0f) fraction = 1.0f;
        if (fraction < 0.0f) fraction = 0.0f;
        return fraction;
    };
    const float target = static_cast<float>(m_numPackets) * progress();
    const uint first_packet = m_nextPacketNum;
    while (static_cast<float>(m_nextPacketNum) < target)
    {
        uint offset = 0;
        const uint packet_number = m_nextPacketNum;
        if (m_packetBuffer == nullptr || !BytePacker::append_buffer(m_packetBuffer, m_packetSize, 0, &offset, &packet_number, 4) ||
            !BytePacker::append_buffer(m_packetBuffer, m_packetSize, offset, &offset, m_cookie, 8))
        {
            BD_LOG(LogType::Error, "err/", kChannel, "Failed to create UDP packet.");
            break;
        }
        if (offset < m_packetSize)
        {
            Random random;
            random.next_ubytes(m_packetBuffer + offset, static_cast<int>(m_packetSize - offset));
        }
        const Addr destination(InetAddr(m_lsgAddr), m_lsgPort);
        const int sent = m_socket.send_to(destination, m_packetBuffer, m_packetSize);
        if (sent > 0 && m_packetSize == static_cast<uint>(sent))
        {
            ++m_nextPacketNum;
            ++m_actualNumSent;
        }
        else
            break;
    }
    // A late pump skips ahead to the packet the schedule expects (the lagging packets are dropped), when that is closer than the packets sent now.
    const uint expected = static_cast<uint>(std::lrint(static_cast<float>(m_numPackets) * progress()));
    if (m_nextPacketNum != first_packet && m_nextPacketNum < expected && (m_nextPacketNum - first_packet) < (expected - m_nextPacketNum)) m_nextPacketNum = expected;
    if (m_nextPacketNum == m_numPackets)
    {
        BD_LOG(LogType::Info, "info/", kChannel, "Upload bandwidth test took %.2fs to send %u/%u packets of %u bytes each.",
            static_cast<double>(m_timer.get_elapsed_time_in_seconds()), m_actualNumSent, m_numPackets, m_packetSize);
        if (m_type == BandwidthTestType::Upload) finalize_test();
        if (m_type == BandwidthTestType::UploadDownload) start_download_test();
    }
}

void BandwidthTestClient::pump_download_receive()
{
    for (;;)
    {
        Addr from;
        const int received = m_socket.receive_from(&from, m_packetBuffer, m_packetSize);
        if (received <= 0) break;
        const Addr expected_source(InetAddr(m_lsgAddr), m_lsgPort);
        uint offset = 0;
        uint sequence = m_numPackets;
        bool valid = static_cast<uint>(received) == m_packetSize && from == expected_source &&
                     BytePacker::remove_buffer(m_packetBuffer, static_cast<uint>(received), 0, &offset, &sequence, 4) && sequence < m_numPackets;
        for (uint i = 0; valid && i < 8; ++i)
        {
            uchar cookie_byte = 0;
            valid = BytePacker::remove_buffer(m_packetBuffer, static_cast<uint>(received), offset, &offset, &cookie_byte, 1) && cookie_byte == m_cookie[i];
        }
        if (!valid)
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Received malformed bandwidth test packet.");
            continue;
        }
        if (m_downloadResults.m_bytesReceived == 0)
        {
            m_testStatus = BandwidthTestStatus::DownloadReceiving;
            m_timer.start();
            m_downloadResults.m_avgSeqNumber = sequence;
            m_downloadResults.m_minSeqNumber = sequence;
            m_downloadResults.m_maxSeqNumber = sequence;
        }
        m_downloadResults.m_bytesReceived += static_cast<uint>(received) + 8;
        m_downloadResults.m_receivePeriodMs = static_cast<uint>(std::lrint(m_timer.get_elapsed_time_in_seconds() * 1000.0f));
        if (sequence < m_downloadResults.m_minSeqNumber) m_downloadResults.m_minSeqNumber = sequence;
        if (sequence > m_downloadResults.m_maxSeqNumber) m_downloadResults.m_maxSeqNumber = sequence;
        m_seqNumberTotal += sequence;
        m_downloadResults.m_avgSeqNumber = static_cast<uint>(static_cast<ulong64>(m_seqNumberTotal) / (static_cast<ulong64>(m_downloadResults.m_bytesReceived) / (m_packetSize + 8)));
        m_recvTimeoutTimer.start();
    }
    if (m_testStatus == BandwidthTestStatus::DownloadWaiting)
    {
        const uint extra = m_sendDuration < m_receiveDuration ? m_receiveDuration - m_sendDuration : 0;
        const float limit = ms_to_seconds(m_receiverInitialWait + extra);
        if (limit < m_timer.get_elapsed_time_in_seconds())
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Download test timed out. Failed to receive any download packets in %.2fs.", static_cast<double>(limit));
            finalize_test();
        }
    }
    if (m_testStatus == BandwidthTestStatus::DownloadReceiving && ms_to_seconds(m_receiveDuration) < m_timer.get_elapsed_time_in_seconds())
    {
        const uint period = m_downloadResults.m_receivePeriodMs;
        if (ms_to_seconds(m_lingerDuration + period) <= m_recvTimeoutTimer.get_elapsed_time_in_seconds())
        {
            BD_LOG(LogType::Info, "info/", kChannel, "Download test complete. Received %u bytes in %.2fs.", m_downloadResults.m_bytesReceived,
                static_cast<double>(ms_to_seconds(period)));
            finalize_test();
        }
    }
}

void BandwidthTestClient::finalize_test()
{
    m_error = LobbyErrorCode::StartTaskFailed;
    m_testStatus = BandwidthTestStatus::Finalizing;
    if (m_lobbyService == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "Finalize bandwidth test failed, lobby service invalid.");
        return;
    }
    RemoteTaskManager* manager = m_lobbyService->get_task_manager();
    if (manager == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to retreive task manager from lobby service.");
        return;
    }
    uchar request[kFinalizeBufferSize] = {};
    uint offset = 0;
    const uchar flag = 1;
    if (!BytePacker::append_buffer(request, kFinalizeBufferSize, 0, &offset, &flag, 1) || !m_downloadResults.serialize(request + offset, kFinalizeBufferSize - offset))
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to pack request buffer for finalize bandwidth test.");
        return;
    }
    // Through the allowlist RemoteTaskDispatcher: (0x12, 1) is Telemetry / Refused, so the manager's start function is never called.
    m_error = RemoteTaskManager::submit_task(kFinalizeServiceId, kFinalizeTaskId, "bdBandwidthTest::finalizeTest",
        [&] { return manager->start_lsg_task(&m_remoteTask, kFinalizeServiceId, kFinalizeTaskId, request, kFinalizeBufferSize); });
    if (m_error == LobbyErrorCode::NoError)
        BD_LOG(LogType::Info, "info/", kChannel, "Finalize bandwidth test task started.");
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to start task for finalize bandwidth test.");
}

void BandwidthTestClient::pump_finalize()
{
    m_error = LobbyErrorCode::HandleTaskFailed;
    if (!m_remoteTask || m_testStatus != BandwidthTestStatus::Finalizing) return;
    switch (m_remoteTask->get_status())
    {
    case TaskStatus::Empty: BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient status is BD_BANDWIDTH_TEST_FINALIZING but task is bdRemoteTask::BD_EMPTY."); break;
    case TaskStatus::Pending: m_error = LobbyErrorCode::NoError; break;
    case TaskStatus::Done:
    {
        m_error = LobbyErrorCode::NoError;
        Reference<ByteBuffer> reply = m_remoteTask->get_byte_results();
        m_remoteTask.reset();
        handle_finalize_reply(reply);
        break;
    }
    case TaskStatus::TimedOut: BD_LOG(LogType::Warning, "warn/", kChannel, "bdBandwidthTestClient finalize request timed out."); break;
    case TaskStatus::MaxStatus: BD_LOG(LogType::Error, "err/", kChannel, "bdBandwidthTestClient finalize request invalid remote task state (bdRemoteTask::BD_MAX_STATUS)."); break;
    default: break;
    }
}

void BandwidthTestClient::handle_finalize_reply(Reference<ByteBuffer> reply)
{
    m_error = LobbyErrorCode::HandleTaskFailed;
    uchar status = 0;
    if (!reply || !reply->read(&status, 1)) return;
    if (status == 1)
    {
        ushort code = 0;
        if (reply->read(&code, 2))
            m_error = static_cast<LobbyErrorCode>(code);
        else
            BD_LOG(LogType::Error, "err/", kChannel, "Failed to parse bandwidth test error code.");
        BD_LOG(LogType::Info, "info/", kChannel, "Request for bandwidth finalize rejected (%u).", static_cast<uint>(m_error));
    }
    else if (status == 0 && m_uploadResults.deserialize(reply))
    {
        BD_LOG(LogType::Info, "info/", kChannel, "Bandwidth test finalize complete.");
        m_error = LobbyErrorCode::NoError;
        m_testStatus = BandwidthTestStatus::Done;
    }
}
} // namespace online_demonware::bd
