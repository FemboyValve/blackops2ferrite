// bdPlatformStreamSocket (recomp bdPlatform/bdPlatform_bdPlatformStreamSocket-win32.cpp: 009d18a0 create, 009d18f0 connect,
// 009d1a40 close, 009d1ab0 checkSocketException, 009d1b40 isWritable(handle,&status), 009d1f60 isWritable(handle),
// 009d1cf0 getSocketAddr, 009d1d60 send, 009d1e60 receive).
#include "bd/platform/platform_stream_socket_win32.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_socket_internal.hpp"

#include <atomic>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
std::atomic<ulong64> g_streamBytesSent{0};
std::atomic<ulong64> g_streamBytesReceived{0};

int status_code(SocketStatus status) { return static_cast<int>(status); }
} // namespace

int PlatformStreamSocket::create(bool)
{
    detail::ensure_network_started();
    const detail::NativeSocket s = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
#if defined(_WIN32)
    if (s == INVALID_SOCKET) return -1;
#else
    if (s < 0) return -1;
#endif
    if (!detail::set_non_blocking(s, true))
    {
        detail::close_native(s);
        return -1;
    }
    return static_cast<int>(s);
}

bool PlatformStreamSocket::close(int handle)
{
    if (handle == -1) return true;
    if (detail::close_native(detail::to_native(handle)) == 0) return true;
    BD_LOG(LogType::Warning, "warn/", "platform stream socket", "Failed to close socket Error %i.", detail::last_native_error_code());
    return false;
}

SocketStatus PlatformStreamSocket::connect(int handle, InAddr address, ushort port)
{
    sockaddr_in endpoint;
    std::memset(&endpoint, 0, sizeof(endpoint));
    endpoint.sin_family = AF_INET;
    endpoint.sin_port = htons(port);
    std::memcpy(&endpoint.sin_addr, address.m_caddr, 4);
    if (::connect(detail::to_native(handle), reinterpret_cast<const sockaddr*>(&endpoint), sizeof(endpoint)) >= 0) return SocketStatus::Success;
    const detail::NetError error = detail::last_net_error();
    if (error == detail::NetError::Interrupted) return SocketStatus::BlockingCallCanceled;
    if (error == detail::NetError::InvalidArgument) return SocketStatus::NotBound;
    if (error == detail::NetError::WouldBlock) return SocketStatus::WouldBlock;
    if (error == detail::NetError::MessageSize) return SocketStatus::MsgSize;
    if (detail::is_reset_group(error)) return SocketStatus::ConnectionReset;
    return SocketStatus::Error;
}

bool PlatformStreamSocket::check_socket_exception(int handle)
{
    fd_set exceptions;
    FD_ZERO(&exceptions);
    FD_SET(detail::to_native(handle), &exceptions);
    timeval zero;
    zero.tv_sec = 0;
    zero.tv_usec = 0;
    const int selected = ::select(static_cast<int>(handle) + 1, nullptr, nullptr, &exceptions, &zero);
    if (selected == -1) return true; // retail: select failure counts as an exception
    return FD_ISSET(detail::to_native(handle), &exceptions) != 0;
}

bool PlatformStreamSocket::is_writable(int handle, SocketStatus* status)
{
    if (status != nullptr) *status = SocketStatus::Success;
    fd_set writable;
    fd_set exceptions;
    FD_ZERO(&writable);
    FD_ZERO(&exceptions);
    FD_SET(detail::to_native(handle), &writable);
    FD_SET(detail::to_native(handle), &exceptions);
    timeval zero;
    zero.tv_sec = 0;
    zero.tv_usec = 0;
    const int selected = ::select(static_cast<int>(handle) + 1, nullptr, &writable, &exceptions, &zero);
    const bool can_write = FD_ISSET(detail::to_native(handle), &writable) != 0 && selected != -1;
    if (FD_ISSET(detail::to_native(handle), &exceptions) != 0 && status != nullptr)
    {
        const detail::NetError error = detail::last_net_error();
        switch (error)
        {
        case detail::NetError::Interrupted: *status = SocketStatus::BlockingCallCanceled; break;
        case detail::NetError::InvalidArgument: *status = SocketStatus::InvalidHandle; break;
        case detail::NetError::NetworkDown:
        case detail::NetError::ConnectionAborted:
        case detail::NetError::ConnectionReset:
        case detail::NetError::TimedOut: *status = SocketStatus::ConnectionReset; break;
        case detail::NetError::NetworkUnreachable:
        case detail::NetError::HostUnreachable: *status = SocketStatus::HostUnreachable; break;
        case detail::NetError::NotConnected: *status = SocketStatus::NotConnected; break;
        default: *status = SocketStatus::Error; break;
        }
    }
    return can_write;
}

bool PlatformStreamSocket::is_writable(int handle)
{
    SocketStatus ignored;
    return is_writable(handle, &ignored);
}

bool PlatformStreamSocket::get_socket_addr(int handle, InAddr* address)
{
    sockaddr_in local;
    std::memset(&local, 0, sizeof(local));
#if defined(_WIN32)
    int length = sizeof(local);
#else
    socklen_t length = sizeof(local);
#endif
    if (::getsockname(detail::to_native(handle), reinterpret_cast<sockaddr*>(&local), &length) == -1) return false;
    if (address != nullptr) std::memcpy(address->m_caddr, &local.sin_addr, 4);
    return true;
}

int PlatformStreamSocket::receive(int handle, void* data, uint size)
{
    if (handle == -1) return status_code(SocketStatus::InvalidHandle);
    const int received = static_cast<int>(::recv(detail::to_native(handle), static_cast<char*>(data), static_cast<int>(size), 0));
    if (received < 0)
    {
        const detail::NetError error = detail::last_net_error();
        if (error == detail::NetError::Interrupted) return status_code(SocketStatus::BlockingCallCanceled);
        if (error == detail::NetError::InvalidArgument) return status_code(SocketStatus::NotBound);
        if (error == detail::NetError::WouldBlock) return status_code(SocketStatus::WouldBlock);
        if (error == detail::NetError::MessageSize) return status_code(SocketStatus::MsgSize);
        if (detail::is_reset_group(error)) return status_code(SocketStatus::ConnectionReset);
        if (error == detail::NetError::NotConnected)
            return check_socket_exception(handle) ? status_code(SocketStatus::ConnectionReset) : status_code(SocketStatus::NotConnected);
        return status_code(SocketStatus::Error);
    }
    g_streamBytesReceived += static_cast<ulong64>(received);
    return received;
}

int PlatformStreamSocket::send(int handle, const void* data, uint size)
{
    if (handle == -1) return status_code(SocketStatus::InvalidHandle);
    const int sent = static_cast<int>(::send(detail::to_native(handle), static_cast<const char*>(data), static_cast<int>(size), 0));
    if (sent < 0)
    {
        const detail::NetError error = detail::last_net_error();
        if (error == detail::NetError::Interrupted) return status_code(SocketStatus::BlockingCallCanceled);
        if (error == detail::NetError::InvalidArgument || error == detail::NetError::DestinationAddress ||
            error == detail::NetError::AddressNotAvailable)
            return status_code(SocketStatus::AddressInvalid);
        if (error == detail::NetError::WouldBlock) return status_code(SocketStatus::WouldBlock);
        if (error == detail::NetError::MessageSize) return status_code(SocketStatus::MsgSize);
        if (detail::is_reset_group(error) || error == detail::NetError::ConnectionRefused) return status_code(SocketStatus::ConnectionReset);
        if (error == detail::NetError::NotConnected)
            return check_socket_exception(handle) ? status_code(SocketStatus::ConnectionReset) : status_code(SocketStatus::NotConnected);
        return status_code(SocketStatus::Error);
    }
    g_streamBytesSent += static_cast<ulong64>(sent);
    return sent;
}

ulong64 PlatformStreamSocket::total_bytes_sent() { return g_streamBytesSent.load(); }
ulong64 PlatformStreamSocket::total_bytes_received() { return g_streamBytesReceived.load(); }
} // namespace online_demonware::bd
