// bdAddr (recomp bdCore/bdCore_bdAddr.cpp: 009259a0 bdAddr(), 009259c0 copy, 009259e0 (addr,port), 00925d10 (const char*), 00925ca0 deserialize,
// 00925c40 serialize, 00925a50 getAddress, 00925a70 getPort, 00925a60 setPort, 00925a00 set(addr,port), 00925b00 set(const char*),
// 00925a20 operator==, 00925bf0 toString; bdSnprintf 00925ac0 is bd_snprintf in platform_log).
#include "bd/core/addr.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstdlib>
#include <cstring>

namespace online_demonware::bd
{
void Addr::set(const char* socket_address)
{
    const char* colon = std::strchr(socket_address, ':');
    if (colon == nullptr)
    {
        set(InetAddr(socket_address), 0);
        return;
    }
    const uint colon_index = static_cast<uint>(colon - socket_address);
    char ip[16];
    const uint copy = colon_index + 1 < 0x11 ? colon_index + 1 : 0x10;
    std::memcpy(ip, socket_address, copy);
    ip[colon_index + 1 < 0x11 ? colon_index : 0xf] = '\0';
    m_address.set(ip);
    m_port = static_cast<ushort>(std::strtoul(colon + 1, nullptr, 10));
}

bool Addr::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (m_address.serialize(data, size, offset, new_offset))
    {
        const ushort port = m_port;
        if (BytePacker::append_buffer(data, size, *new_offset, new_offset, &port, 2)) return true;
    }
    *new_offset = offset;
    return false;
}

bool Addr::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (m_address.deserialize(data, size, offset, new_offset))
    {
        ushort port = 0;
        if (BytePacker::remove_buffer(data, size, *new_offset, new_offset, &port, 2))
        {
            m_port = port;
            return true;
        }
    }
    *new_offset = offset;
    return false;
}

uint Addr::to_string(char* str, uint size) const
{
    const uint written = m_address.to_string(str, size);
    const uint room = size < written ? 0 : size - written;
    const int tail = bd_snprintf(str + written, room, ":%u", static_cast<uint>(m_port));
    return static_cast<uint>(tail) + written;
}
} // namespace online_demonware::bd
