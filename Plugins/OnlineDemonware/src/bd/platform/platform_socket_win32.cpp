// bdPlatformSocket (recomp bdPlatform/bdPlatform_bdPlatformSocket-win32.cpp: 009478e0 create, 00947950 bind, 00947a50 sendTo,
// 00947c20 receiveFrom, 00947e10 close, 00947e40 getHostByName). Win32 and POSIX share this file; the error switch of the retail
// code is the NetError category mapping below. Decision (the recomp passes an uninitialised stack slot as the ioctlsocket argument):
// the socket is non-blocking exactly when `blocking` is false.
#include "bd/platform/platform_socket_win32.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_socket_internal.hpp"

#include <atomic>
#include <cctype>
#include <cstring>
#include <mutex>

#if defined(_WIN32)
#pragma comment(lib, "ws2_32.lib")
#endif

namespace online_demonware::bd
{
namespace detail
{
int last_native_error_code()
{
#if defined(_WIN32)
    return ::WSAGetLastError();
#else
    return errno;
#endif
}

NetError last_net_error()
{
    const int code = last_native_error_code();
#if defined(_WIN32)
    switch (code)
    {
    case 0x2714: return NetError::Interrupted;
    case 0x2726: return NetError::InvalidArgument;
    case 0x2733: return NetError::WouldBlock;
    case 0x2738: return NetError::MessageSize;
    case 0x2737:
    case 0x273f: return NetError::DestinationAddress;
    case 0x271d: return NetError::AccessDenied;
    case 0x2740: return NetError::AddressInUse;
    case 0x2741: return NetError::AddressNotAvailable;
    case 0x2742: return NetError::NetworkDown;
    case 0x2743: return NetError::NetworkUnreachable;
    case 0x2745: return NetError::ConnectionAborted;
    case 0x2746: return NetError::ConnectionReset;
    case 0x2749: return NetError::NotConnected;
    case 0x274c: return NetError::TimedOut;
    case 0x274d: return NetError::ConnectionRefused;
    case 0x2751: return NetError::HostUnreachable;
    default: return NetError::Other;
    }
#else
    switch (code)
    {
    case EINTR: return NetError::Interrupted;
    case EBADF:
    case ENOTSOCK:
    case EINVAL: return NetError::InvalidArgument;
    case EWOULDBLOCK:
#if EAGAIN != EWOULDBLOCK
    case EAGAIN:
#endif
    case EINPROGRESS: return NetError::WouldBlock;
    case EMSGSIZE: return NetError::MessageSize;
    case EDESTADDRREQ:
    case EAFNOSUPPORT: return NetError::DestinationAddress;
    case EACCES: return NetError::AccessDenied;
    case EADDRINUSE: return NetError::AddressInUse;
    case EADDRNOTAVAIL: return NetError::AddressNotAvailable;
    case ENETDOWN: return NetError::NetworkDown;
    case ENETUNREACH: return NetError::NetworkUnreachable;
    case ECONNABORTED: return NetError::ConnectionAborted;
    case ECONNRESET: return NetError::ConnectionReset;
    case ENOTCONN: return NetError::NotConnected;
    case ETIMEDOUT: return NetError::TimedOut;
    case ECONNREFUSED: return NetError::ConnectionRefused;
    case EHOSTUNREACH: return NetError::HostUnreachable;
    default: return NetError::Other;
    }
#endif
}

bool set_non_blocking(NativeSocket s, bool non_blocking)
{
#if defined(_WIN32)
    u_long value = non_blocking ? 1u : 0u;
    return ::ioctlsocket(s, FIONBIO, &value) == 0;
#else
    const int flags = ::fcntl(s, F_GETFL, 0);
    if (flags < 0) return false;
    return ::fcntl(s, F_SETFL, non_blocking ? (flags | O_NONBLOCK) : (flags & ~O_NONBLOCK)) == 0;
#endif
}

bool ensure_network_started()
{
#if defined(_WIN32)
    static std::once_flag once;
    static bool started = false;
    std::call_once(once, [] {
        WSADATA data;
        started = ::WSAStartup(MAKEWORD(2, 2), &data) == 0;
    });
    return started;
#else
    return true;
#endif
}
} // namespace detail

namespace
{
std::atomic<ulong64> g_bytesSent{0};
std::atomic<ulong64> g_bytesReceived{0};
std::atomic<ulong64> g_packetsSent{0};
std::atomic<ulong64> g_packetsReceived{0};
constexpr uint kUdpIpHeaderBytes = 0x1c; // retail adds 28 bytes (IPv4 + UDP header) per packet

sockaddr_in make_address(InAddr address, ushort port)
{
    sockaddr_in endpoint;
    std::memset(&endpoint, 0, sizeof(endpoint));
    endpoint.sin_family = AF_INET;
    endpoint.sin_port = htons(port);
    std::memcpy(&endpoint.sin_addr, address.m_caddr, 4);
    return endpoint;
}
} // namespace

SocketStatus PlatformSocket::bind(int* handle, InAddr address, ushort port)
{
    if (handle == nullptr || *handle == -1) return SocketStatus::InvalidHandle;
    const sockaddr_in endpoint = make_address(address, port);
    if (::bind(detail::to_native(*handle), reinterpret_cast<const sockaddr*>(&endpoint), sizeof(endpoint)) == -1)
    {
        const int native = detail::last_native_error_code();
        const detail::NetError error = detail::last_net_error();
        BD_LOG(LogType::Warning, "warn/", "platform/socket", "Call to bind() failed, error: %d", native);
        detail::close_native(detail::to_native(*handle)); // retail closes the socket on every bind failure (handle value unchanged)
        if (error == detail::NetError::AccessDenied || error == detail::NetError::AddressInUse || error == detail::NetError::AddressNotAvailable)
            return SocketStatus::AddressInUse;
        return SocketStatus::Error;
    }
    return SocketStatus::Success;
}

bool PlatformSocket::close(int* handle)
{
    if (handle == nullptr) return false;
    bool ok = *handle == -1;
    if (!ok)
    {
        ok = detail::close_native(detail::to_native(*handle)) == 0;
        *handle = -1;
    }
    return ok;
}

int PlatformSocket::create(bool blocking, bool broadcast)
{
    detail::ensure_network_started();
    const detail::NativeSocket s = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
#if defined(_WIN32)
    if (s == INVALID_SOCKET) return -1;
#else
    if (s < 0) return -1;
#endif
    if (broadcast)
    {
        const int enable = 1;
        if (::setsockopt(s, SOL_SOCKET, SO_BROADCAST, reinterpret_cast<const char*>(&enable), sizeof(enable)) != 0)
        {
            detail::close_native(s);
            return -1;
        }
    }
    if (!detail::set_non_blocking(s, !blocking))
    {
        detail::close_native(s);
        return -1;
    }
    return static_cast<int>(s);
}

uint PlatformSocket::get_host_by_name(const char* host, InAddr* out, uint max, int)
{
    if (host == nullptr || out == nullptr || max == 0 || *host == '\0') return 0;
    detail::ensure_network_started();
    if (std::isalpha(static_cast<unsigned char>(*host)) != 0)
    {
        addrinfo hints;
        std::memset(&hints, 0, sizeof(hints));
        hints.ai_family = AF_INET;
        hints.ai_socktype = SOCK_DGRAM;
        addrinfo* result = nullptr;
        const int status = ::getaddrinfo(host, nullptr, &hints, &result);
        if (status != 0 || result == nullptr)
        {
            BD_LOG(LogType::Warning, "warn/", "platform/socket", "getaddrinfo: Error : %i", status);
            return 0;
        }
        uint count = 0;
        for (addrinfo* entry = result; entry != nullptr && count < max; entry = entry->ai_next)
        {
            if (entry->ai_family != AF_INET) continue;
            const auto* endpoint = reinterpret_cast<const sockaddr_in*>(entry->ai_addr);
            std::memcpy(out[count].m_caddr, &endpoint->sin_addr, 4);
            ++count;
        }
        ::freeaddrinfo(result);
        return count;
    }
    out->m_iaddr = static_cast<uint>(::inet_addr(host));
    if (out->m_iaddr != 0xffffffffu) return 1;
    // inet_addr reports INADDR_NONE for the broadcast address itself ("magicCase" in the recomp = "255.255.255.255").
    return std::strcmp(host, "255.255.255.255") == 0 ? 1u : 0u;
}

int PlatformSocket::receive_from(int handle, InAddr* address, ushort* port, void* data, uint size)
{
    if (handle == -1) return static_cast<int>(SocketStatus::InvalidHandle);
    sockaddr_in from;
    std::memset(&from, 0, sizeof(from));
#if defined(_WIN32)
    int from_length = sizeof(from);
#else
    socklen_t from_length = sizeof(from);
#endif
    const int received = static_cast<int>(::recvfrom(detail::to_native(handle), static_cast<char*>(data), static_cast<int>(size), 0,
        reinterpret_cast<sockaddr*>(&from), &from_length));
    if (received < 0)
    {
        const detail::NetError error = detail::last_net_error();
        if (error == detail::NetError::Interrupted) return static_cast<int>(SocketStatus::BlockingCallCanceled);
        if (error == detail::NetError::InvalidArgument) return static_cast<int>(SocketStatus::NotBound);
        if (error == detail::NetError::WouldBlock) return static_cast<int>(SocketStatus::WouldBlock);
        if (error == detail::NetError::MessageSize) return static_cast<int>(SocketStatus::MsgSize);
        if (detail::is_reset_group(error))
        {
            BD_LOG(LogType::Info, "info/", "platform/socket", "recv: Received connection reset : %i", detail::last_native_error_code());
            if (port != nullptr) *port = ntohs(from.sin_port);
            if (address != nullptr) std::memcpy(address->m_caddr, &from.sin_addr, 4);
            return static_cast<int>(SocketStatus::ConnectionReset);
        }
        return static_cast<int>(SocketStatus::Error);
    }
    if (port != nullptr) *port = ntohs(from.sin_port);
    if (address != nullptr) std::memcpy(address->m_caddr, &from.sin_addr, 4);
    g_bytesReceived += static_cast<ulong64>(received) + kUdpIpHeaderBytes;
    ++g_packetsReceived;
    return received;
}

int PlatformSocket::send_to(int handle, InAddr address, ushort port, const void* data, uint size)
{
    if (handle == -1) return static_cast<int>(SocketStatus::InvalidHandle);
    const sockaddr_in endpoint = make_address(address, port);
    const int sent = static_cast<int>(::sendto(detail::to_native(handle), static_cast<const char*>(data), static_cast<int>(size), 0,
        reinterpret_cast<const sockaddr*>(&endpoint), sizeof(endpoint)));
    if (sent < 0)
    {
        const detail::NetError error = detail::last_net_error();
        if (error == detail::NetError::Interrupted) return static_cast<int>(SocketStatus::BlockingCallCanceled);
        if (error == detail::NetError::InvalidArgument || error == detail::NetError::DestinationAddress ||
            error == detail::NetError::AddressNotAvailable)
            return static_cast<int>(SocketStatus::AddressInvalid);
        if (error == detail::NetError::WouldBlock) return static_cast<int>(SocketStatus::WouldBlock);
        if (error == detail::NetError::MessageSize) return static_cast<int>(SocketStatus::MsgSize);
        if (detail::is_reset_group(error))
        {
            BD_LOG(LogType::Info, "info/", "platform/socket", "send: Received connection reset : %i", detail::last_native_error_code());
            return static_cast<int>(SocketStatus::ConnectionReset);
        }
        return static_cast<int>(SocketStatus::Error);
    }
    g_bytesSent += static_cast<ulong64>(sent) + kUdpIpHeaderBytes;
    ++g_packetsSent;
    return sent;
}

ulong64 PlatformSocket::total_bytes_sent() { return g_bytesSent.load(); }
ulong64 PlatformSocket::total_bytes_received() { return g_bytesReceived.load(); }
ulong64 PlatformSocket::total_packets_sent() { return g_packetsSent.load(); }
ulong64 PlatformSocket::total_packets_received() { return g_packetsReceived.load(); }
} // namespace online_demonware::bd
