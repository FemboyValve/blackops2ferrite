// bdCommonAddr (recomp bdCore/bdCore_bdCommonAddr.cpp: 00925510 bdCommonAddr(), 00925630 (local,public,nat), 009256f0 (public), 00925590 ~,
// 009251f0 calculateHash, 009257c0 deserialize, 00924f40 serialize, 00925030 operator==, 009251e0 getLocalAddrByIndex, 00924e40 getLocalAddrs,
// 00924e30 getPublicAddr, 00924e10 isLoopback; bdArray<bdAddr> helpers 00925380..009254a0).
// recomp-only: left out: the "[hashdiag]" Com_Printf diagnostics in calculateHash (4 marked lines).
#include "bd/core/common_addr.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/hash_tiger192.hpp"

namespace online_demonware::bd
{
CommonAddr::CommonAddr() = default;

CommonAddr::CommonAddr(const Array<Addr>& local_addrs, const Addr& public_addr, NATType nat_type)
    : m_localAddrs(local_addrs), m_publicAddr(public_addr), m_natType(nat_type), m_isLoopback(true)
{
    calculate_hash();
}

CommonAddr::CommonAddr(const Addr& public_addr) : m_publicAddr(public_addr), m_natType(NATType::Open), m_isLoopback(false)
{
    m_localAddrs.push_back(public_addr); // retail ignores the isValid() result and always adds it
    calculate_hash();
}

void CommonAddr::calculate_hash()
{
    // RECOVERY FIX: hash a real Addr (public when valid, else the first local one, else an empty one).
    Addr hashed;
    if (m_publicAddr.get_address().is_valid()) hashed = m_publicAddr;
    else if (m_localAddrs.size() != 0) hashed = m_localAddrs[0];

    uchar serialized[6];
    uint offset = 0;
    if (!hashed.serialize(serialized, sizeof(serialized), 0, &offset)) return;
    uchar digest[HashTiger192::kDigestSize];
    uint digest_size = sizeof(digest);
    HashTiger192 tiger;
    if (!tiger.hash(serialized, sizeof(serialized), digest, &digest_size)) return;
    uint first_word = 0;
    uint digest_offset = 0;
    if (BytePacker::remove_buffer(digest, sizeof(digest), 0, &digest_offset, &first_word, 4)) m_hash = first_word;
}

void CommonAddr::serialize(uchar* buffer) const
{
    uint offset = 0;
    const Addr empty;
    bool ok = true;
    for (uint slot = 0; slot < kMaxLocalAddrs; ++slot)
    {
        const Addr& addr = slot < m_localAddrs.size() ? m_localAddrs[slot] : empty;
        ok = ok && addr.serialize(buffer, kSerializedSize, offset, &offset);
    }
    if (ok && m_publicAddr.serialize(buffer, kSerializedSize, offset, &offset))
    {
        const uchar nat = static_cast<uchar>(m_natType);
        BytePacker::append_buffer(buffer, kSerializedSize, offset, &offset, &nat, 1);
    }
}

bool CommonAddr::deserialize(const Reference<CommonAddr>& me, const uchar* buffer)
{
    m_localAddrs.clear();
    uint offset = 0;
    bool ok = true;
    for (uint slot = 0; slot < kMaxLocalAddrs; ++slot)
    {
        Addr addr;
        if (!ok || !addr.deserialize(buffer, kSerializedSize, offset, &offset)) ok = false;
        else
        {
            ok = true;
            if (addr.get_address().is_valid()) m_localAddrs.push_back(addr);
        }
    }
    uchar nat = 0;
    if (!ok || !m_publicAddr.deserialize(buffer, kSerializedSize, offset, &offset) ||
        !BytePacker::remove_buffer(buffer, kSerializedSize, offset, &offset, &nat, 1))
        return false;
    m_natType = static_cast<NATType>(nat);
    calculate_hash();
    m_isLoopback = me.get() != nullptr && *me.get() == *this;
    return true;
}

bool CommonAddr::operator==(const CommonAddr& other) const
{
    const Addr empty;
    const Addr& own_fallback = m_localAddrs.size() == 0 ? empty : m_localAddrs[0];
    const Addr& other_fallback = other.m_localAddrs.size() == 0 ? empty : other.m_localAddrs[0];
    if (m_hash != other.m_hash) return false;
    const Addr& own = m_publicAddr.get_address().is_valid() ? m_publicAddr : own_fallback;
    const Addr& theirs = other.m_publicAddr.get_address().is_valid() ? other.m_publicAddr : other_fallback;
    return own == theirs;
}
} // namespace online_demonware::bd
