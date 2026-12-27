// bdInAddr (recomp bdPlatform/bdPlatform_bdInAddr.cpp: 00947f30 bdInAddr(), 00947f60 bdInAddr(const char*), 00947f40 fromString,
// 00947f80 toString). inet_ntoa (static buffer, not thread safe) is replaced by formatting the four octets.
#include "bd/platform/in_addr.hpp"

#include <cstdio>
#include <cstring>

#if defined(_WIN32)
#include <winsock2.h>
#include <ws2tcpip.h>
#else
#include <arpa/inet.h>
#endif

namespace online_demonware::bd
{
void InAddr::from_string(const char* address)
{
    m_iaddr = address != nullptr ? static_cast<uint>(::inet_addr(address)) : 0xffffffffu;
}

uint InAddr::to_string(char* str, uint size) const
{
    char text[16];
    const int length = std::snprintf(text, sizeof(text), "%u.%u.%u.%u", m_caddr[0], m_caddr[1], m_caddr[2], m_caddr[3]);
    if (length <= 0 || str == nullptr || size == 0) return 0;
    const uint copy = static_cast<uint>(length) < size - 1 ? static_cast<uint>(length) : size - 1;
    std::memcpy(str, text, copy);
    str[copy] = '\0';
    return copy;
}
} // namespace online_demonware::bd
