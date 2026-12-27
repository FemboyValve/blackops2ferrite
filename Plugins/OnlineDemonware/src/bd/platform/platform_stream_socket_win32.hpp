// bdPlatformStreamSocket (chunk C1): non-blocking TCP socket calls with the retail result codes (also builds on POSIX).
#pragma once

#include "bd/core/types.hpp"
#include "bd/platform/in_addr.hpp"

namespace online_demonware::bd
{
class PlatformStreamSocket
{
public:
    // Creates a TCP socket (always non-blocking, like retail where the `blocking` argument is not used); -1 on failure.
    static int create(bool blocking);
    static bool close(int handle);
    // Success, BlockingCallCanceled, NotBound, WouldBlock (the normal result of a non-blocking connect), MsgSize,
    // ConnectionReset or Error.
    static SocketStatus connect(int handle, InAddr address, ushort port);
    // select(): writable and no pending exception. `*status` receives the exception category.
    static bool is_writable(int handle, SocketStatus* status);
    static bool is_writable(int handle);
    // getsockname: the local IPv4 address.
    static bool get_socket_addr(int handle, InAddr* address);
    // >= 0 bytes; negative = SocketStatus (-10 invalid, -8 canceled, -9 not bound, -2 would block, -6 message size, -5 reset,
    // -11 not connected, -1 error). The ENOTCONN case answers -5 when the socket has a pending exception, else -11.
    static int receive(int handle, void* data, uint size);
    static int send(int handle, const void* data, uint size);
    static bool check_socket_exception(int handle);

    static ulong64 total_bytes_sent();
    static ulong64 total_bytes_received();
};
} // namespace online_demonware::bd
