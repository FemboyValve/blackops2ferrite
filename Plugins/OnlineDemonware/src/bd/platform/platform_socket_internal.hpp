// Private helpers shared by platform_socket_win32.cpp and platform_stream_socket_win32.cpp (chunk C1): the OS socket headers and
// the translation of the native error code into the categories the retail switch statements use (WSA codes 0x2714 ... 0x2751).
#pragma once

#include "bd/core/types.hpp"

#if defined(_WIN32)
#include <winsock2.h>
#include <ws2tcpip.h>
#else
#include <arpa/inet.h>
#include <cerrno>
#include <fcntl.h>
#include <netdb.h>
#include <netinet/in.h>
#include <sys/select.h>
#include <sys/socket.h>
#include <unistd.h>
#endif

namespace online_demonware::bd::detail
{
// The error categories of the retail switch statements (value = the WSA code they stand for, in the comment).
enum class NetError
{
    Other,            // default
    Interrupted,      // 0x2714 WSAEINTR
    InvalidArgument,  // 0x2726 WSAEINVAL / not a socket
    WouldBlock,       // 0x2733 WSAEWOULDBLOCK
    MessageSize,      // 0x2738 WSAEMSGSIZE
    DestinationAddress, // 0x2737 WSAEDESTADDRREQ, 0x273f WSAEAFNOSUPPORT, 0x2741 WSAEADDRNOTAVAIL (send side)
    AccessDenied,     // 0x271d WSAEACCES (bind)
    AddressInUse,     // 0x2740 WSAEADDRINUSE
    AddressNotAvailable, // 0x2741 WSAEADDRNOTAVAIL
    NetworkDown,      // 0x2742 WSAENETDOWN
    NetworkUnreachable, // 0x2743 WSAENETUNREACH
    ConnectionAborted, // 0x2745 WSAECONNABORTED
    ConnectionReset,  // 0x2746 WSAECONNRESET
    NotConnected,     // 0x2749 WSAENOTCONN
    TimedOut,         // 0x274c WSAETIMEDOUT
    ConnectionRefused, // 0x274d WSAECONNREFUSED
    HostUnreachable,  // 0x2751 WSAEHOSTUNREACH
};

NetError last_net_error();
int last_native_error_code();

// True for the group the retail code answers with "connection reset": 0x2742, 0x2743, 0x2745, 0x2746, 0x274c, 0x2751.
inline bool is_reset_group(NetError e)
{
    return e == NetError::NetworkDown || e == NetError::NetworkUnreachable || e == NetError::ConnectionAborted ||
        e == NetError::ConnectionReset || e == NetError::TimedOut || e == NetError::HostUnreachable;
}

#if defined(_WIN32)
using NativeSocket = SOCKET;
#else
using NativeSocket = int;
#endif
inline NativeSocket to_native(int handle) { return static_cast<NativeSocket>(handle); }
inline int close_native(NativeSocket s)
{
#if defined(_WIN32)
    return ::closesocket(s);
#else
    return ::close(s);
#endif
}
bool set_non_blocking(NativeSocket s, bool non_blocking);
bool ensure_network_started(); // WSAStartup once (no-op on POSIX); idempotent, thread safe.
} // namespace online_demonware::bd::detail
