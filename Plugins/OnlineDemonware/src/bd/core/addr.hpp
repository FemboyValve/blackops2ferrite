// bdAddr (chunk C1): an IPv4 address and a port. Wire layout 6 bytes: 4 address bytes + port (little endian, host order of the packer).
#pragma once

#include "bd/core/inet_addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Addr
{
public:
    Addr() : m_port(0) {}
    Addr(const InetAddr& address, ushort port) : m_address(address), m_port(port) {}
    explicit Addr(const char* socket_address) : m_port(0) { set(socket_address); }

    const InetAddr& get_address() const { return m_address; }
    ushort get_port() const { return m_port; }
    void set_port(ushort port) { m_port = port; }
    void set(const InetAddr& address, ushort port)
    {
        m_address = address;
        m_port = port;
    }
    // "a.b.c.d" (port 0) or "a.b.c.d:port" (the address part is cut at 15 characters like retail).
    void set(const char* socket_address);

    bool operator==(const Addr& other) const { return m_port == other.m_port && m_address == other.m_address; }
    bool operator!=(const Addr& other) const { return !(*this == other); }

    // 6 bytes. On failure `*new_offset` is reset to `offset`.
    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);
    // "a.b.c.d:port": returns the length that would be written (retail: toString length + snprintf of ":%u").
    uint to_string(char* str, uint size) const;

private:
    InetAddr m_address;
    ushort m_port;
};
} // namespace online_demonware::bd
