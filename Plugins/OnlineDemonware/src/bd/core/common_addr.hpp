// bdCommonAddr (chunk C1): the address of a peer as exchanged between clients: up to five local (LAN) addresses, the public
// (NAT mapped) address and the NAT type. Reference counted. Wire layout (kSerializedSize = 0x25 = 37 bytes):
//   5 x Addr (6 bytes each; unused slots are the default Addr: invalid IP 0xff00ff00 and port 0), the public Addr (6), the NAT type (1).
// m_hash = the first four bytes of Tiger-192 over the 6 serialized bytes of the public address (when valid, else of the first local
// address, else of an empty Addr). RECOVERY FIX of calculateHash: Ghidra split the hashed bdAddr into two stack locals and the port came
// from unrelated stack bytes, so every address on one IP hashed alike; a real Addr is hashed here.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class CommonAddr : public Referencable
{
public:
    static constexpr uint kSerializedSize = 0x25;
    static constexpr uint kMaxLocalAddrs = 5;

    CommonAddr();
    // Local addresses + public address + NAT type; marked loopback (retail constructor for the local node).
    CommonAddr(const Array<Addr>& local_addrs, const Addr& public_addr, NATType nat_type);
    // Only a public address (NAT Open, also added to the local list, not loopback).
    explicit CommonAddr(const Addr& public_addr);
    ~CommonAddr() override = default;

    const Array<Addr>& get_local_addrs() const { return m_localAddrs; }
    const Addr& get_local_addr_by_index(uint index) const { return m_localAddrs[index]; }
    const Addr& get_public_addr() const { return m_publicAddr; }
    NATType get_nat_type() const { return m_natType; }
    uint get_hash() const { return m_hash; }
    bool is_loopback() const { return m_isLoopback; }

    // Writes kSerializedSize bytes into `buffer`.
    void serialize(uchar* buffer) const;
    // Reads kSerializedSize bytes; `me` is the local node's own address (loopback detection: equal -> m_isLoopback). False on a short buffer.
    bool deserialize(const Reference<CommonAddr>& me, const uchar* buffer);

    // Equal when the hashes are equal and the public addresses (or the first local address as a fallback) are equal.
    bool operator==(const CommonAddr& other) const;
    bool operator!=(const CommonAddr& other) const { return !(*this == other); }

    void calculate_hash();

private:
    Array<Addr> m_localAddrs;
    Addr m_publicAddr;
    NATType m_natType = NATType::Open;
    uint m_hash = 0;
    bool m_isLoopback = false;
};
} // namespace online_demonware::bd
