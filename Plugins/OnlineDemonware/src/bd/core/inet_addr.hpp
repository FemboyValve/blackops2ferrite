// bdInetAddr (chunk C1): an IPv4 address with the wire layout (4 raw bytes, network order) and the "invalid" marker 0xff00ff00.
#pragma once

#include "bd/core/types.hpp"
#include "bd/platform/in_addr.hpp"

namespace online_demonware::bd
{
class InetAddr
{
public:
    InetAddr() = default;                                  // invalid (0xff00ff00)
    explicit InetAddr(const char* address) { set(address); }   // dotted quad
    explicit InetAddr(uint address) { set(address); }          // raw network order dword
    // bdInetAddr::Any(): 0.0.0.0
    static InetAddr any() { return InetAddr(0u); }

    void set(const InetAddr& other) { m_addr = other.m_addr; }
    void set(const char* address) { m_addr.from_string(address); }
    void set(uint address) { m_addr.m_iaddr = address; }
    bool is_valid() const { return m_addr.m_iaddr != 0xff00ff00u; }
    InAddr get_in_addr() const { return m_addr; }
    uint get_raw() const { return m_addr.m_iaddr; }
    bool operator==(const InetAddr& other) const { return m_addr.m_iaddr == other.m_addr.m_iaddr; }
    bool operator!=(const InetAddr& other) const { return !(*this == other); }

    // Wire: 4 raw bytes. `*new_offset` is always set (offset + 4).
    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);
    // "a.b.c.d" when valid (returns its length), else 0.
    uint to_string(char* str, uint size) const;

private:
    InAddr m_addr;
};
} // namespace online_demonware::bd
