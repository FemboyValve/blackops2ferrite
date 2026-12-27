// bdHTTPWrapper (the "-curl" file of the recomp; WinHTTP backend here). Recomp: bdLobby/bdLobby_bdHTTPWrapper-curl.cpp (addresses in the header).
#include "bd/lobby/http_wrapper_curl.hpp"

#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <utility>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <winhttp.h>
#pragma comment(lib, "winhttp.lib")
#endif

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "http";
constexpr uint kIoChunk = 16 * 1024;
} // namespace

HTTPWrapper::HTTPWrapper()
    : m_bytesTransfered(0), m_downloadHandler(nullptr), m_downloadBuffer(nullptr), m_downloadBufferSize(0), m_uploadHandler(nullptr),
      m_uploadBuffer(nullptr), m_uploadSize(0), m_abortOperation(false), m_dataRate(0.0f), m_httpErrorCode(0), m_verboseOutput(false),
      m_verifyPeer(true)
{
}

HTTPWrapper::~HTTPWrapper()
{
    abort_operation();
    finalize(); // the worker thread calls perform_operation(): join it before the members go away
}

void HTTPWrapper::reset_transfer_stats()
{
    m_bytesTransfered = 0;
    m_dataRate = 0.0f;
}

void HTTPWrapper::reset_state()
{
    reset_transfer_stats();
    m_downloadHandler = nullptr;
    m_downloadBuffer = nullptr;
    m_downloadBufferSize = 0;
    m_uploadHandler = nullptr;
    m_uploadBuffer = nullptr;
    m_uploadSize = 0;
    m_abortOperation = false;
    m_httpErrorCode = 0;
    m_status = TaskStatus::FailedToStart; // 00940380: a start that bails out leaves BD_FAILED_TO_START
    m_request = Request();
    m_errorBuffer.clear();
}

float HTTPWrapper::get_transfer_speed()
{
    if (m_status == TaskStatus::Pending)
    {
        const float elapsed = m_stopwatch.get_elapsed_time_in_seconds();
        if (elapsed < 0.1f) // 0x3fb99999a0000000
        {
            m_dataRate = 0.0f;
            return m_dataRate;
        }
        m_dataRate = static_cast<float>(m_bytesTransfered) / elapsed;
    }
    return m_dataRate;
}

bool HTTPWrapper::begin(Request request, HTTPOperation operation)
{
    m_request = std::move(request);
    reset_transfer_stats();
    m_stopwatch.reset();
    m_stopwatch.start();
    return start_async_operation(operation);
}

TaskStatus HTTPWrapper::start_download(const char* download_url, void* download_buffer, uint buffer_size,
    DownloadInterceptor* download_handler, ulong64 transaction_id, uint start_byte, uint end_byte)
{
    if (!is_okay_to_start())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "An HTTP operation is already in progress");
        return TaskStatus::Failed;
    }
    reset_state();
    Request request;
    request.method = "GET";
    request.url = download_url;
    char header[64];
    std::snprintf(header, sizeof(header), "X-TransactionID: %llu", static_cast<unsigned long long>(transaction_id));
    request.headers.emplace_back(header);
    if (start_byte != 0 || end_byte != 0)
    {
        if (end_byte != 0) std::snprintf(header, sizeof(header), "Range: bytes=%u-%u", start_byte, end_byte);
        else std::snprintf(header, sizeof(header), "Range: bytes=%u-", start_byte);
        request.headers.emplace_back(header);
    }
    if (download_handler == nullptr)
    {
        m_downloadBuffer = static_cast<uchar*>(download_buffer);
        m_downloadBufferSize = buffer_size;
    }
    else
    {
        m_downloadHandler = download_handler;
    }
    begin(std::move(request), HTTPOperation::Download);
    return m_status;
}

TaskStatus HTTPWrapper::start_upload(const char* upload_url, const void* file_data, UploadInterceptor* upload_handler, uint upload_size,
    ulong64 transaction_id, const char* checksum)
{
    if (!is_okay_to_start())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "An HTTP operation is already in progress");
        return TaskStatus::Failed;
    }
    reset_state();
    Request request;
    request.method = "PUT";
    request.url = upload_url;
    request.has_body = true;
    if (upload_handler == nullptr)
    {
        m_uploadBuffer = static_cast<const uchar*>(file_data);
        m_uploadSize = upload_size;
    }
    else
    {
        m_uploadHandler = upload_handler;
        if (upload_size == 0)
        {
            request.headers.emplace_back("Transfer-Encoding: chunked");
            request.chunked = true;
        }
    }
    char header[64];
    std::snprintf(header, sizeof(header), "X-TransactionID: %llu", static_cast<unsigned long long>(transaction_id));
    request.headers.emplace_back(header);
    if (checksum != nullptr)
    {
        char checksum_header[0x32] = {};
        std::snprintf(checksum_header, sizeof(checksum_header), "X-Checksum: %s", checksum);
        request.headers.emplace_back(checksum_header);
    }
    request.headers.emplace_back("Expect:");
    m_uploadSize = upload_size;
    begin(std::move(request), HTTPOperation::Upload);
    return m_status;
}

TaskStatus HTTPWrapper::start_copy(const char* copy_url, const char* destination, ulong64 transaction_id)
{
    if (!is_okay_to_start())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "An HTTP operation is already in progress");
        return TaskStatus::Failed;
    }
    reset_state();
    char server_name[kMaxServerHostSize + 1] = {};
    const char* start_path = nullptr;
    uint port = 0;
    if (!parse_url(copy_url, server_name, &start_path, &port)) return m_status;
    Request request;
    request.method = "COPY";
    request.url = copy_url;
    char header[0x1a0];
    std::snprintf(header, sizeof(header), "Destination: %s", destination);
    request.headers.emplace_back(header);
    if ((port == 80 || port == 443) && parse_url_port(destination) == 0) std::snprintf(header, sizeof(header), "Host: %s", server_name);
    else std::snprintf(header, sizeof(header), "Host: %s:%u", server_name, port);
    request.headers.emplace_back(header);
    std::snprintf(header, sizeof(header), "X-TransactionID: %llu", static_cast<unsigned long long>(transaction_id));
    request.headers.emplace_back(header);
    request.headers.emplace_back("Overwrite: T");
    begin(std::move(request), HTTPOperation::Copy);
    return m_status;
}

TaskStatus HTTPWrapper::start_delete(const char* delete_url, ulong64 transaction_id)
{
    if (!is_okay_to_start())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "An HTTP operation is already in progress");
        return TaskStatus::Failed;
    }
    reset_state();
    Request request;
    request.method = "DELETE";
    request.url = delete_url;
    char header[64];
    std::snprintf(header, sizeof(header), "X-TransactionID: %llu", static_cast<unsigned long long>(transaction_id));
    request.headers.emplace_back(header);
    begin(std::move(request), HTTPOperation::Delete);
    return m_status;
}

int HTTPWrapper::download_data(const void* data, uint size)
{
    if (m_downloadHandler != nullptr) // userDownloadCallback 009404a0
    {
        if (m_abortOperation) return 0;
        const uint consumed = m_downloadHandler->receive_data(data, size);
        m_bytesTransfered += size;
        return m_abortOperation ? 0 : static_cast<int>(consumed);
    }
    // defaultDownloadCallback 009403d0
    if (m_abortOperation) return 0;
    if (m_bytesTransfered + size <= m_downloadBufferSize)
    {
        std::memcpy(m_downloadBuffer + m_bytesTransfered, data, size);
        m_bytesTransfered += size;
        return static_cast<int>(size);
    }
    BD_LOG(LogType::Warning, "warn/", kChannel, "Not enough space in user supplied userBuffer to copy incoming data");
    return 0;
}

int HTTPWrapper::upload_data(void* buffer, uint size)
{
    if (m_uploadHandler != nullptr) // userUploadCallback 009404e0
    {
        if (m_abortOperation) return 0;
        const uint written = m_uploadHandler->load_data(buffer, size, m_bytesTransfered);
        if (static_cast<int>(written) > 0) m_bytesTransfered += written;
        return m_abortOperation ? 0 : static_cast<int>(written);
    }
    // defaultUploadCallback 00940450
    if (m_abortOperation) return 0;
    uint count = 0;
    if (m_bytesTransfered < m_uploadSize)
    {
        count = std::min(size, m_uploadSize - m_bytesTransfered);
        std::memcpy(buffer, m_uploadBuffer + m_bytesTransfered, count);
        m_bytesTransfered += count;
    }
    return static_cast<int>(count);
}

void HTTPWrapper::perform_operation()
{
    // 00940020. The multi/easy curl calls are the platform backend below; the result handling is the retail one (log, status).
    std::string error;
    const bool ok = run_request(m_request, &error);
    if (!ok)
    {
        if (m_httpErrorCode != 0)
            BD_LOG(LogType::Error, "err/", kChannel, "HTTP operation returned HTTP error %d: %s", m_httpErrorCode, error.c_str());
        else
            BD_LOG(LogType::Error, "err/", kChannel, "HTTP operation returned error: %s", error.c_str());
    }
    m_errorBuffer = error;
    m_status = ok ? TaskStatus::Done : TaskStatus::Failed;
    m_operation = HTTPOperation::Idle;
}

#if defined(_WIN32)
namespace
{
std::wstring widen(const std::string& text)
{
    if (text.empty()) return std::wstring();
    const int count = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(count), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide.data(), count);
    return wide;
}

struct WinHttpHandle
{
    HINTERNET handle = nullptr;
    explicit WinHttpHandle(HINTERNET h = nullptr) : handle(h) {}
    ~WinHttpHandle()
    {
        if (handle != nullptr) WinHttpCloseHandle(handle);
    }
    WinHttpHandle(const WinHttpHandle&) = delete;
    WinHttpHandle& operator=(const WinHttpHandle&) = delete;
};

std::string win_error(const char* what)
{
    char text[96];
    std::snprintf(text, sizeof(text), "%s failed (WinHTTP error %lu)", what, static_cast<unsigned long>(GetLastError()));
    return text;
}
} // namespace

bool HTTPWrapper::run_request(const Request& request, std::string* error)
{
    const std::wstring wide_url = widen(request.url);
    URL_COMPONENTS parts = {};
    parts.dwStructSize = sizeof(parts);
    parts.dwSchemeLength = parts.dwHostNameLength = parts.dwUrlPathLength = parts.dwExtraInfoLength = static_cast<DWORD>(-1);
    if (!WinHttpCrackUrl(wide_url.c_str(), static_cast<DWORD>(wide_url.size()), 0, &parts))
    {
        *error = win_error("WinHttpCrackUrl");
        return false;
    }
    const std::wstring host(parts.lpszHostName, parts.dwHostNameLength);
    std::wstring path(parts.lpszUrlPath, parts.dwUrlPathLength);
    if (parts.dwExtraInfoLength != 0) path.append(parts.lpszExtraInfo, parts.dwExtraInfoLength);
    if (path.empty()) path = L"/";
    const bool secure = parts.nScheme == INTERNET_SCHEME_HTTPS;

    WinHttpHandle session(WinHttpOpen(L"OnlineDemonware", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0));
    if (session.handle == nullptr)
    {
        *error = win_error("WinHttpOpen");
        return false;
    }
    WinHttpSetTimeouts(session.handle, 60000, 60000, 60000, 300000);
    WinHttpHandle connection(WinHttpConnect(session.handle, host.c_str(), parts.nPort, 0));
    if (connection.handle == nullptr)
    {
        *error = win_error("WinHttpConnect");
        return false;
    }
    WinHttpHandle http(WinHttpOpenRequest(connection.handle, widen(request.method).c_str(), path.c_str(), nullptr, WINHTTP_NO_REFERER,
        WINHTTP_DEFAULT_ACCEPT_TYPES, secure ? WINHTTP_FLAG_SECURE : 0));
    if (http.handle == nullptr)
    {
        *error = win_error("WinHttpOpenRequest");
        return false;
    }
    if (secure && !m_verifyPeer)
    {
        DWORD flags = SECURITY_FLAG_IGNORE_UNKNOWN_CA | SECURITY_FLAG_IGNORE_CERT_DATE_INVALID | SECURITY_FLAG_IGNORE_CERT_CN_INVALID |
                      SECURITY_FLAG_IGNORE_CERT_WRONG_USAGE;
        WinHttpSetOption(http.handle, WINHTTP_OPTION_SECURITY_FLAGS, &flags, sizeof(flags));
    }
    for (const std::string& header : request.headers)
    {
        if (header == "Expect:") continue; // WinHTTP never adds Expect: 100-continue
        const std::wstring wide_header = widen(header);
        WinHttpAddRequestHeaders(http.handle, wide_header.c_str(), static_cast<DWORD>(wide_header.size()),
            WINHTTP_ADDREQ_FLAG_ADD | WINHTTP_ADDREQ_FLAG_REPLACE);
    }

    const DWORD total_length = request.has_body ? (request.chunked ? WINHTTP_IGNORE_REQUEST_TOTAL_LENGTH : static_cast<DWORD>(m_uploadSize)) : 0;
    if (!WinHttpSendRequest(http.handle, WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, total_length, 0))
    {
        *error = win_error("WinHttpSendRequest");
        return false;
    }
    if (request.has_body)
    {
        std::vector<uchar> chunk(kIoChunk);
        for (;;)
        {
            if (m_abortOperation)
            {
                *error = "aborted";
                return false;
            }
            const int count = upload_data(chunk.data(), kIoChunk);
            if (count < 0)
            {
                *error = "upload data source failed";
                return false;
            }
            if (request.chunked)
            {
                char frame[16];
                const int frame_length = std::snprintf(frame, sizeof(frame), "%x\r\n", static_cast<unsigned>(count));
                DWORD written = 0;
                if (!WinHttpWriteData(http.handle, frame, static_cast<DWORD>(frame_length), &written) ||
                    (count != 0 && !WinHttpWriteData(http.handle, chunk.data(), static_cast<DWORD>(count), &written)) ||
                    !WinHttpWriteData(http.handle, "\r\n", 2, &written))
                {
                    *error = win_error("WinHttpWriteData");
                    return false;
                }
                if (count == 0) break;
                continue;
            }
            if (count == 0) break;
            DWORD written = 0;
            if (!WinHttpWriteData(http.handle, chunk.data(), static_cast<DWORD>(count), &written))
            {
                *error = win_error("WinHttpWriteData");
                return false;
            }
        }
        if (request.chunked)
        {
            DWORD written = 0;
            WinHttpWriteData(http.handle, "\r\n", 2, &written); // trailer terminator after the 0 sized chunk
        }
    }
    if (!WinHttpReceiveResponse(http.handle, nullptr))
    {
        *error = win_error("WinHttpReceiveResponse");
        return false;
    }
    DWORD status = 0;
    DWORD status_size = sizeof(status);
    WinHttpQueryHeaders(http.handle, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &status_size,
        WINHTTP_NO_HEADER_INDEX);
    const bool deliver = status >= 200 && status < 300;
    std::vector<uchar> block(kIoChunk);
    for (;;)
    {
        if (m_abortOperation)
        {
            *error = "aborted";
            return false;
        }
        DWORD read = 0;
        if (!WinHttpReadData(http.handle, block.data(), kIoChunk, &read))
        {
            *error = win_error("WinHttpReadData");
            return false;
        }
        if (read == 0) break;
        // Only a successful response body is delivered (retail delivered error bodies too, which is never wanted).
        if (deliver && request.method == "GET" && download_data(block.data(), read) != static_cast<int>(read))
        {
            *error = "the download consumer rejected the data";
            return false;
        }
    }
    if (!deliver)
    {
        m_httpErrorCode = static_cast<int>(status);
        char text[48];
        std::snprintf(text, sizeof(text), "HTTP status %lu", static_cast<unsigned long>(status));
        *error = text;
        return false;
    }
    return true;
}
#else
bool HTTPWrapper::run_request(const Request&, std::string* error)
{
    // TODO(POSIX backend): libcurl or a plain socket/TLS client. The Windows backend is WinHTTP (owner decision).
    *error = "the HTTP backend is not implemented on this platform";
    return false;
}
#endif
} // namespace online_demonware::bd
