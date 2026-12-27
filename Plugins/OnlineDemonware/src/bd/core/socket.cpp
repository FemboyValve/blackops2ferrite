// bdSocket (recomp bdCore/bdCore_bdSocket.cpp: 009d0780 bdSocket, 009d0960 ~bdSocket, 009d0790 create, 009d0950 close, 009d0820 bind(addr),
// 009d0970 bind(port), 009d08b0 receiveFrom, 009d0860 sendTo).
#include "bd/core/socket.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_socket_win32.hpp"

namespace online_demonware::bd
{
Socket::~Socket() { close(); }

bool Socket::create(bool blocking, bool broadcast)
{
    if (m_handle != -1)
    {
        BD_LOG(LogType::Error, "err/", "socket", "bdSocket::create(), already created.");
        return false;
    }
    const int handle = PlatformSocket::create(blocking, broadcast);
    if (handle < 0)
    {
        BD_LOG(LogType::Error, "err/", "socket", "Failed to create socket. Err: %i", handle);
        return false;
    }
    m_handle = handle;
    return true;
}

bool Socket::close() { return PlatformSocket::close(&m_handle); }

SocketStatus Socket::bind(const Addr& addr)
{
    return PlatformSocket::bind(&m_handle, addr.get_address().get_in_addr(), addr.get_port());
}

SocketStatus Socket::bind(ushort port) { return bind(Addr(InetAddr::any(), port)); }

int Socket::receive_from(Addr* addr, void* data, uint size)
{
    InAddr from;
    ushort port = 0;
    const int received = PlatformSocket::receive_from(m_handle, &from, &port, data, size);
    if (received >= 0 || received == static_cast<int>(SocketStatus::ConnectionReset))
    {
        InetAddr address(from.m_iaddr);
        addr->set(address, port);
    }
    return received;
}

int Socket::send_to(const Addr& addr, const void* data, uint length)
{
    return PlatformSocket::send_to(m_handle, addr.get_address().get_in_addr(), addr.get_port(), data, length);
}
} // namespace online_demonware::bd
