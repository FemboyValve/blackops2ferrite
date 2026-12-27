// bdNATTraversalPacket (chunk C3b): the NAT traversal packet (intro request, intro, ping, pong ...). Wire (version >= 2):
// u8 type, u16 protocol version (2), 10 bytes HMAC (first 10 bytes of the HMAC-SHA1), u32 ident, Addr src (6), Addr dest (6).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTraversalPacket.cpp (00959580/00959660 ctors, 009597a0 deserialize,
// 00959630 getAddrDest, 00959890 getSize, 009596c0 serialize, 00959640 setHMAC, 00959610 setType).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class NATTraversalPacket
{
public:
    static constexpr uint kHmacSize = 10;

    NATTraversalPacket(uchar type, uint ident, const Addr& addr_src, const Addr& addr_dest);
    NATTraversalPacket();

    uchar get_type() const { return m_type; }
    void set_type(uchar type) { m_type = type; }
    uint get_ident() const { return m_ident; }
    const Addr& get_addr_src() const { return m_addrSrc; }
    const Addr& get_addr_dest() const { return m_addrDest; }
    const uchar* get_hmac() const { return m_hmac; }
    // Copies the first kHmacSize bytes of `hmac`.
    void set_hmac(const uchar* hmac, uint size);
    // Serialized size (retail caches it in a static after the first serialize into a null buffer).
    uint get_size() const;

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

    uchar m_type;
    ushort m_protocolVersion;
    uchar m_hmac[kHmacSize];
    uint m_ident;
    Addr m_addrSrc;
    Addr m_addrDest;
};
} // namespace online_demonware::bd
