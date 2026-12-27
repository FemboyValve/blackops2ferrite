// bdPlatformSocket (chunk C1): UDP socket calls with the retail result codes. The "-win32" file name is kept for the 1:1 map;
// the implementation also builds on POSIX (BSD sockets). Handles are int like retail (-1 = invalid).
#pragma once

#include "bd/core/types.hpp"
#include "bd/platform/in_addr.hpp"

namespace online_demonware::bd
{
class PlatformSocket
{
public:
    // Returns Success, InvalidHandle (handle -1), AddressInUse (bind errors 0x271d/0x2740/0x2741) or Error. On any bind failure the
    // socket is closed (retail behaviour) but *handle keeps its value.
    static SocketStatus bind(int* handle, InAddr address, ushort port);
    // closesocket + *handle = -1. True when the handle was already -1 or the close succeeded.
    static bool close(int* handle);
    // socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP), non-blocking unless `blocking`, SO_BROADCAST when `broadcast`. -1 on failure.
    static int create(bool blocking, bool broadcast);
    // gethostbyname for names starting with a letter, inet_addr otherwise (and "255.255.255.255" is accepted). Returns the number of
    // addresses written to `out` (at most `max`), 0 on failure. `unused` mirrors retail's fourth argument.
    static uint get_host_by_name(const char* host, InAddr* out, uint max, int unused);
    // >= 0 bytes received; negative = SocketStatus (-10 invalid handle, -8 canceled, -9 not bound, -2 would block, -6 message size,
    // -5 connection reset (address filled in), -1 error). Counts bytes + 28 (IP/UDP header) and packets.
    static int receive_from(int handle, InAddr* address, ushort* port, void* data, uint size);
    // >= 0 bytes sent; negative = SocketStatus as above (-7 for address errors).
    static int send_to(int handle, InAddr address, ushort port, const void* data, uint size);

    static ulong64 total_bytes_sent();
    static ulong64 total_bytes_received();
    static ulong64 total_packets_sent();
    static ulong64 total_packets_received();
};
} // namespace online_demonware::bd
