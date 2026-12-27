// bdHTTPWrapper (chunk C4; recomp bdLobby/bdLobby_bdHTTPWrapper-curl.cpp: 00940b50 ctor, 00940650 dtor, 00940c10 _startDownload,
// 00940df0 _startUpload, 00940700 startCopy, 00940960 startDelete, 00940540 abortInProgress, 00940530 abortOperation, 00940ad0 / 00940b10
// curl callbacks, 009403d0 / 00940450 default callbacks, 009404a0 / 009404e0 user callbacks, 00940370 getLastHTTPError, 00940310
// getTransferSpeed, 00940300 getTransferProgress, 00940610 init, 00940550 initCurlSSL, 00940020 performOperation, 00940380 resetState,
// 009402f0 resetTransferStats, 009406d0 run).
//
// BACKEND (owner decision): the recomp wraps libcurl; this port uses WinHTTP on Windows (no extra installs) and a stub on other platforms
// (TODO: POSIX backend; the operation fails with a logged message). The request contract of the curl version is kept:
//   download : GET, "X-TransactionID: <id>", "Range: bytes=a-b" / "bytes=a-" when a range is given
//   upload   : PUT, "Expect:" (cleared), "X-TransactionID", optional "X-Checksum: <text>", "Transfer-Encoding: chunked" when the size is unknown
//   copy     : "COPY", "Destination: <url>", "Host: <host[:port]>", "X-TransactionID", "Overwrite: T"
//   delete   : "DELETE", "X-TransactionID"
// Deviation: retail disabled peer verification unless a CA path was set (curl opt 0x40 = 0); WinHTTP verifies against the system store.
// set_verify_peer(false) restores the retail behaviour for a self signed test server.
//
// Uploads are driven only by the storage classes (chunks C5): the remote tasks that hand out upload URLs are Refused by the allowlist, so
// no upload can start from the plugin; the code is ported for completeness.
#pragma once

#include "bd/core/stopwatch.hpp"
#include "bd/lobby/download_interceptor.hpp"
#include "bd/lobby/http_wrapper_base.hpp"
#include "bd/lobby/upload_interceptor.hpp"

#include <string>
#include <vector>

namespace online_demonware::bd
{
class HTTPWrapper : public HTTPWrapperBase
{
public:
    HTTPWrapper();
    ~HTTPWrapper() override;

    // Starts a download into `download_buffer` (capacity `buffer_size`) or into `download_handler`. start_byte/end_byte: 0/0 = whole file.
    // Returns the status (Pending when started).
    TaskStatus start_download(const char* download_url, void* download_buffer, uint buffer_size, DownloadInterceptor* download_handler,
        ulong64 transaction_id, uint start_byte, uint end_byte);
    TaskStatus start_upload(const char* upload_url, const void* file_data, UploadInterceptor* upload_handler, uint upload_size,
        ulong64 transaction_id, const char* checksum);
    TaskStatus start_copy(const char* copy_url, const char* destination, ulong64 transaction_id);
    TaskStatus start_delete(const char* delete_url, ulong64 transaction_id);

    void abort_operation() { m_abortOperation = true; }
    bool abort_in_progress() const { return m_abortOperation; }
    uint get_transfer_progress() const { return m_bytesTransfered; }
    float get_transfer_speed();
    int get_last_http_error() const { return m_status == TaskStatus::Pending ? 0 : m_httpErrorCode; }
    void set_ca_path(const char* path) { m_caPath = path != nullptr ? path : ""; }
    void set_verify_peer(bool verify) { m_verifyPeer = verify; }
    void set_verbose_output(bool verbose) { m_verboseOutput = verbose; }

    // Callbacks of the transfer (the curl write/read callbacks of the recomp); public so tests can drive them without a network.
    int download_data(const void* data, uint size);   // curlDownloadCallback -> user / default download callback
    int upload_data(void* buffer, uint size);         // curlUploadCallback -> user / default upload callback

protected:
    void perform_operation() override;

private:
    struct Request
    {
        std::string method;
        std::string url;
        std::vector<std::string> headers;
        bool has_body = false;
        bool chunked = false;
    };

    void reset_state();
    void reset_transfer_stats();
    bool begin(Request request, HTTPOperation operation);
    bool run_request(const Request& request, std::string* error);  // the platform backend

    Request m_request;
    uint m_bytesTransfered;
    DownloadInterceptor* m_downloadHandler;
    uchar* m_downloadBuffer;
    uint m_downloadBufferSize;
    UploadInterceptor* m_uploadHandler;
    const uchar* m_uploadBuffer;
    uint m_uploadSize;
    volatile bool m_abortOperation;
    float m_dataRate;
    Stopwatch m_stopwatch;
    std::string m_caPath;
    int m_httpErrorCode;
    bool m_verboseOutput;
    bool m_verifyPeer;
    std::string m_errorBuffer;
};
} // namespace online_demonware::bd
