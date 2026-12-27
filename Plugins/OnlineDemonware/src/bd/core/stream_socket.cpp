// bdStreamSocket (recomp bdCore/bdCore_bdStreamSocket.cpp: 009d0af0 bdStreamSocket, 009d0b00 create, 009d0b20 connect, 009d0bb0 isConnected,
// 009d0bc0 isWritable, 009d0be0 send, 009d0c00 recv, 009d0c20 close, 009d0c60 getSocketAddr).
#include "bd/core/stream_socket.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_stream_socket_win32.hpp"

namespace online_demonware::bd
{
bool StreamSocket::create(bool blocking)
{
    m_handle = PlatformStreamSocket::create(blocking);
    return m_handle != -1;
}

SocketStatus StreamSocket::connect(const Addr& addr)
{
    return PlatformStreamSocket::connect(m_handle, addr.get_address().get_in_addr(), addr.get_port());
}

void StreamSocket::close()
{
    if (m_handle == -1) return;
    const bool closed = PlatformStreamSocket::close(m_handle);
    m_handle = -1;
    if (!closed) BD_LOG(LogType::Error, "err/", "bdSocket", "Failed to close stream socket, system resources may be leaked.");
}

bool StreamSocket::is_connected() { return PlatformStreamSocket::is_writable(m_handle); }

bool StreamSocket::is_writable(SocketStatus* error)
{
    *error = SocketStatus::Success;
    return PlatformStreamSocket::is_writable(m_handle, error);
}

bool StreamSocket::get_socket_addr(InAddr* socket_addr) { return PlatformStreamSocket::get_socket_addr(m_handle, socket_addr); }
int StreamSocket::recv(void* data, uint size) { return PlatformStreamSocket::receive(m_handle, data, size); }
int StreamSocket::send(const void* data, uint length) { return PlatformStreamSocket::send(m_handle, data, length); }
} // namespace online_demonware::bd
