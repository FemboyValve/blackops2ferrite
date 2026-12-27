// bdHTTPWrapperBase (chunk C4; recomp bdLobby/bdLobby_bdHTTPWrapperBase.cpp: 00941040 ctor, 009410e0 dtor, 00941170 finalize,
// 00941150 getStatus, 00941160 isOkayToStart, 00941340 parseURL, 009412c0 parseURLPort, 009411d0 startAsyncOperation).
//
// The worker thread of the HTTP wrapper: one operation at a time runs on its own thread; the caller polls get_status().
#pragma once

#include "bd/core/mutex.hpp"
#include "bd/core/runnable.hpp"
#include "bd/core/semaphore.hpp"
#include "bd/core/thread.hpp"
#include "bd/core/types.hpp"
#include "bd/lobby/task_status.hpp"

#include <memory>

namespace online_demonware::bd
{
// bdOperation.
enum class HTTPOperation : int
{
    Idle = 0,
    Upload = 1,
    Download = 2,
    Delete = 3,
    Copy = 4,
};

class HTTPWrapperBase : public Runnable
{
public:
    static constexpr uint kMaxServerHostSize = 0x180; // BD_MAX_SERVER_HOST_SIZE

    HTTPWrapperBase();
    ~HTTPWrapperBase() override;

    TaskStatus get_status() const { return m_status; }
    bool is_okay_to_start() const { return m_operation == HTTPOperation::Idle; }

    // Stops and joins the worker thread (idempotent).
    void finalize();

    // "http(s)://host[:port]/path": writes host (at most kMaxServerHostSize characters + NUL) into `server_name`, the pointer to the
    // '/' that starts the path into *start_request_path and the port (80 for http, 443 for https when the URL has none) into *port.
    bool parse_url(const char* url, char* server_name, const char** start_request_path, uint* port) const;
    // The explicit port of the URL (the part after the host's ':'), 0 when there is none or it is not in 1..65535.
    uint parse_url_port(const char* url) const;

protected:
    // Starts the worker thread when needed, marks the operation and wakes the worker. False (status Failed) when the thread cannot start.
    bool start_async_operation(HTTPOperation operation);
    // Worker body, runs on the thread: perform the operation that start_async_operation announced.
    virtual void perform_operation() = 0;
    // Runnable: waits for work until finalize().
    uint run(void* args) override;

    volatile TaskStatus m_status;
    volatile HTTPOperation m_operation;

private:
    volatile bool m_threadExiting;
    Mutex m_threadMutex;
    std::unique_ptr<Thread> m_thread;
    std::unique_ptr<Semaphore> m_httpSema;
};
} // namespace online_demonware::bd
