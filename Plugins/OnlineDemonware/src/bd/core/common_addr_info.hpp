// bdCommonAddrInfo (chunk C1): human readable dumps of a CommonAddr for logs. Both return the number of bytes written (not counting the
// NUL); on overflow the text is cut at size - 1 and that value is returned (retail snprintf-chain behaviour).
#pragma once

#include "bd/core/common_addr.hpp"

namespace online_demonware::bd
{
class CommonAddrInfo
{
public:
    // "Public Addr: a.b.c.d:p\n" / "Local Addr: x, y\n" / "Empty Common Addr\n"
    static uint get_brief_info(const CommonAddr& addr, char* out, uint size);
    static uint get_brief_info(const Reference<CommonAddr>& addr, char* out, uint size);
    // NAT type, every local address, the public address, loopback flag and hash.
    static uint get_info(const CommonAddr& addr, char* out, uint size);
    static uint get_info(const Reference<CommonAddr>& addr, char* out, uint size);
};
} // namespace online_demonware::bd
