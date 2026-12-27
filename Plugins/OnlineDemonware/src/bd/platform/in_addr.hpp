// bdInAddr: an IPv4 address in network byte order (the 4 bytes of in_addr). Chunk C1.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct InAddr
{
    // Same bytes as sockaddr_in.sin_addr: m_caddr[0] is the first dotted octet. m_iaddr is the little endian load of them.
    union
    {
        uint m_iaddr;
        uchar m_caddr[4];
    };

    // Default = 0xff00ff00, the retail "invalid address" marker (bdInetAddr::is_valid compares against it).
    InAddr() : m_iaddr(0xff00ff00u) {}
    explicit InAddr(const char* address) : m_iaddr(0xff00ff00u) { from_string(address); }

    // inet_addr semantics: INADDR_NONE (0xffffffff) when the text is not a dotted quad (stored as is, like retail).
    void from_string(const char* address);
    // Writes "a.b.c.d" (NUL terminated, truncated to `size`), returns the string length (0 when nothing was written).
    uint to_string(char* str, uint size) const;
};
} // namespace online_demonware::bd
