// bdBandwidthTestClient (chunk C5a; recomp bdLobby/bdLobby_bdBandwidthTest.cpp: 0093c700 ctor, 0093cb00 finalizeTest, 0093c5c0 getDownloadResults,
// 0093c5a0 getErrorCode, 0093c590 getStatus, 0093c5b0 getUploadResults, 0093cc50 handleFinalizeReply, 0093c810 handleRequestReply, 0093d770 pump,
// 0093d260 pumpDownloadReceive, 0093d5f0 pumpFinalize, 0093cdf0 pumpRequest, 0093cf70 pumpUploadSend, 0093c640 pumpUploadWait, 0093c520 quit,
// 0093c690 startDownloadTest, 0093c5d0 startUploadTest, 0093c790 stop).
//
// The UDP bandwidth probe of the lobby: after a test request (an LSG task, see below) the lobby answers with the test parameters and the client sends
// (upload) and/or receives (download) numbered UDP packets to / from the LSG server, then reports the measured results with one finalize task.
//
// Allowlist (rules_lobby_services.inc): the finalize task (service 0x12 task 1, started with start_lsg_task) = Telemetry / REFUSED: it reports
// measurements to the server and this client sends no telemetry. The request task that starts a test has NO recomp function (the recomp has no
// init / requestTest in this object), so it is not emitted by this port; consequently a test can never be started and the pump functions stay
// reachable only through tests. init() (non retail: stores the lobby service, creates the UDP socket) exists so the class can be driven.
#pragma once

#include "bd/core/random.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/lobby/bandwidth_test_results.hpp"
#include "bd/lobby/remote_task.hpp"

namespace online_demonware::bd
{
class LobbyService;

enum class BandwidthTestInitStatus : int
{
    Uninitialized = 0,
    Initialized = 1,
};

enum class BandwidthTestStatus : int
{
    Idle = 0,
    RequestingTest = 1,
    UploadWaiting = 2,
    UploadSending = 3,
    DownloadWaiting = 4,
    DownloadReceiving = 5,
    Finalizing = 6,
    Done = 7,
};

enum class BandwidthTestType : int
{
    Upload = 0,
    UploadDownload = 1,
};

class BandwidthTestClient
{
public:
    static constexpr uchar kFinalizeServiceId = 0x12;
    static constexpr uchar kFinalizeTaskId = 1;
    static constexpr uint kFinalizeBufferSize = 0x15;

    BandwidthTestClient();
    ~BandwidthTestClient();
    BandwidthTestClient(const BandwidthTestClient&) = delete;
    BandwidthTestClient& operator=(const BandwidthTestClient&) = delete;

    // Non retail: binds the lobby service the finalize task goes through and creates the non blocking UDP socket.
    bool init(LobbyService* lobby_service);
    void pump();
    void stop();
    void quit();

    BandwidthTestStatus get_status() const { return m_testStatus; }
    LobbyErrorCode get_error_code() const { return m_error; }
    const BandwidthTestResults& get_upload_results() const { return m_uploadResults; }
    const BandwidthTestResults& get_download_results() const { return m_downloadResults; }

    // Test seams (the recomp's request starter is not part of the port): installs a pending request task / sets the type.
    void begin_request_for_tests(const Reference<RemoteTask>& request_task, BandwidthTestType type);
    // The reply handlers take the raw (untyped) reply: status byte 0 = ok followed by the parameters, 1 = rejected followed by a u16 error.
    void handle_request_reply(Reference<ByteBuffer> reply);
    void handle_finalize_reply(Reference<ByteBuffer> reply);
    void finalize_test();

    // Parameters of the running test (filled by handle_request_reply).
    uint m_packetSize = 0;
    uint m_numPackets = 0;
    uint m_senderInitialWait = 0;
    uint m_sendDuration = 0;
    uint m_receiverInitialWait = 0;
    uint m_receiveDuration = 0;
    uint m_lingerDuration = 0;
    ushort m_lsgPort = 0;
    uint m_lsgAddr = 0;
    uchar m_cookie[8] = {};

private:
    void pump_request();
    void pump_upload_wait();
    void pump_upload_send();
    void pump_download_receive();
    void pump_finalize();
    void start_upload_test();
    void start_download_test();

    Socket m_socket;
    Reference<RemoteTask> m_remoteTask;
    Stopwatch m_timer;
    Stopwatch m_recvTimeoutTimer;
    uchar* m_packetBuffer = nullptr;
    uint m_nextPacketNum = 0;
    uint m_actualNumSent = 0;
    uint m_seqNumberTotal = 0;
    LobbyService* m_lobbyService = nullptr;
    BandwidthTestInitStatus m_initStatus = BandwidthTestInitStatus::Uninitialized;
    BandwidthTestStatus m_testStatus = BandwidthTestStatus::Idle;
    BandwidthTestResults m_uploadResults;
    BandwidthTestResults m_downloadResults;
    LobbyErrorCode m_error = LobbyErrorCode::NoError;
    BandwidthTestType m_type = BandwidthTestType::Upload;
};
} // namespace online_demonware::bd
