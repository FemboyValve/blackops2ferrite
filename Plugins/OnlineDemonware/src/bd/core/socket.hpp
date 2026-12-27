// bdSocket (chunk C1): UDP socket over the platform layer (the socket router owns one). Handle -1 = not created.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Socket
{
public:
    Socket() : m_handle(-1) {}
    virtual ~Socket();
    Socket(const Socket&) = delete;
    Socket& operator=(const Socket&) = delete;

    // False (logged) when already created or the platform create failed. `blocking`/`broadcast` as PlatformSocket::create.
    bool create(bool blocking, bool broadcast);
    bool close();
    SocketStatus bind(const Addr& addr);
    SocketStatus bind(ushort port); // binds on any local address
    // >= 0 bytes received, negative = SocketStatus (-5 connection reset: `addr` is filled in). `addr` is set for >= 0 and -5.
    int receive_from(Addr* addr, void* data, uint size);
    int send_to(const Addr& addr, const void* data, uint length);
    int get_handle() const { return m_handle; }

protected:
    int m_handle;
};
} // namespace online_demonware::bd
