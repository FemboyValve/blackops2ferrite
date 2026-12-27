// bdHTTPWrapperBase. Recomp: bdLobby/bdLobby_bdHTTPWrapperBase.cpp (function addresses in http_wrapper_base.hpp).
#include "bd/lobby/http_wrapper_base.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstdlib>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "http";

// bdStrlcpy (dwUtils.cpp 00536520), kept private here so the HTTP files do not depend on the dw glue.
uint strlcpy_bd(char* destination, const char* source, uint size)
{
    const uint length = static_cast<uint>(std::strlen(source));
    if (size != 0 && destination != nullptr)
    {
        const uint copy = length < size - 1 ? length : size - 1;
        std::memcpy(destination, source, copy);
        destination[copy] = '\0';
    }
    return length;
}
} // namespace

HTTPWrapperBase::HTTPWrapperBase()
    : m_status(TaskStatus::Empty), m_operation(HTTPOperation::Idle), m_threadExiting(false), m_httpSema(new Semaphore(0, 1))
{
}

HTTPWrapperBase::~HTTPWrapperBase()
{
    // The derived destructor calls finalize() (the worker uses virtual perform_operation); do it here too for a bare base.
    finalize();
}

void HTTPWrapperBase::finalize()
{
    m_threadMutex.lock();
    if (m_thread && !m_threadExiting)
    {
        m_threadExiting = true;
        m_threadMutex.unlock();
        m_httpSema->release();
        m_thread->join();
        m_threadMutex.lock();
        m_thread->cleanup();
        m_thread.reset();
        m_threadExiting = false;
    }
    m_threadMutex.unlock();
}

bool HTTPWrapperBase::start_async_operation(HTTPOperation operation)
{
    bool ok = true;
    m_threadMutex.lock();
    if (!m_threadExiting)
    {
        if (!m_thread)
        {
            m_thread = std::make_unique<Thread>(this, 0, 0x8000);
            ok = m_thread->start(nullptr, 0);
            if (!ok) m_thread.reset();
        }
    }
    else
    {
        ok = false;
    }
    m_threadMutex.unlock();
    if (!ok)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Unable to start thread for HTTP operations");
        m_status = TaskStatus::Failed;
        m_operation = HTTPOperation::Idle;
        return false;
    }
    m_status = TaskStatus::Pending;
    m_operation = operation;
    m_httpSema->release();
    return true;
}

uint HTTPWrapperBase::run(void*)
{
    for (;;)
    {
        m_httpSema->wait();
        if (m_threadExiting) break;
        if (m_operation != HTTPOperation::Idle) perform_operation();
    }
    return 0;
}

bool HTTPWrapperBase::parse_url(const char* url, char* server_name, const char** start_request_path, uint* port) const
{
    // 00941340
    if (std::strncmp(url, "http", 4) != 0)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "URL was not of expected form. expected: http(s)://serverName:port/resource\nactual: %s", url);
        return false;
    }
    const char* scheme_colon = std::strchr(url, ':');
    if (scheme_colon == nullptr)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "URL was not of expected form. expected: proto://serverName:port/resource\nactual: %s", url);
        return false;
    }
    const char* host = scheme_colon + 3; // skips "://"
    *start_request_path = std::strchr(host, '/');
    if (*start_request_path == nullptr)
    {
        BD_LOG(LogType::Error, "err/", kChannel, "URL was not of expected form. expected: proto://serverName:port/resource\nactual: %s", url);
        return false;
    }
    const char* host_end; // last character of the host
    const char* port_colon = std::strchr(host, ':');
    if (port_colon == nullptr)
    {
        *port = std::strncmp(url, "https://", 8) != 0 ? 80u : 443u;
        host_end = *start_request_path - 1;
    }
    else
    {
        *port = static_cast<uint>(std::atoi(port_colon + 1));
        host_end = port_colon - 1;
        if (host_end < host || *start_request_path < host_end || *port == 0)
        {
            BD_LOG(LogType::Error, "err/", kChannel, "URL was not of expected form. expected: proto://serverName:port/resource\nactual: %s", url);
            return false;
        }
    }
    const long length_with_nul = static_cast<long>(host_end - host) + 2; // hostLength + 1
    if (length_with_nul >= 0 && length_with_nul <= static_cast<long>(kMaxServerHostSize))
    {
        strlcpy_bd(server_name, host, static_cast<uint>(length_with_nul));
        return true;
    }
    BD_LOG(LogType::Error, "err/", kChannel, "URL host greater than BD_MAX_SERVER_HOST_SIZE. ('%s')", url);
    return false;
}

uint HTTPWrapperBase::parse_url_port(const char* url) const
{
    // 009412c0
    const char* scheme_end = std::strstr(url, "://");
    if (scheme_end != nullptr) url = scheme_end + 3;
    const char* colon = std::strchr(url, ':');
    if (colon == nullptr) return 0;
    const uint port = static_cast<uint>(std::atoi(colon + 1));
    return port - 1 > 0xfffe ? 0u : port;
}
} // namespace online_demonware::bd
