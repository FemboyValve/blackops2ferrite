// bdStreamSocket (chunk C1): non-blocking TCP socket over the platform layer (HTTP wrapper / bandwidth test users).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class StreamSocket
{
public:
    StreamSocket() : m_handle(-1) {}
    ~StreamSocket() { close(); }
    StreamSocket(const StreamSocket&) = delete;
    StreamSocket& operator=(const StreamSocket&) = delete;

    bool create(bool blocking = false);
    SocketStatus connect(const Addr& addr);
    void close();
    bool is_connected();
    bool is_writable(SocketStatus* error);
    bool get_socket_addr(InAddr* socket_addr);
    int recv(void* data, uint size);
    int send(const void* data, uint length);
    int get_handle() const { return m_handle; }

private:
    int m_handle;
};
} // namespace online_demonware::bd
