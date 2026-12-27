// bdEndpoint (recomp bdCore/bdCore_bdEndpoint.cpp: 009260c0 bdEndpoint, 009261c0 getCommonAddr, 009261f0 getHash (RECOVERY FIX), 00926160 operator==,
// 00926330 bdEndpointHashingClass::getHash).
#include "bd/core/endpoint.hpp"

namespace online_demonware::bd
{
uint Endpoint::get_hash() const
{
    const CommonAddr* ca = m_ca.get();
    if (ca == nullptr) return 0;
    uint hash = 0;
    for (const uchar byte : m_secID.ab) hash = hash * 0x1f + byte;
    return hash + ca->get_hash();
}

bool Endpoint::operator==(const Endpoint& other) const
{
    const CommonAddr* own = m_ca.get();
    const CommonAddr* theirs = other.m_ca.get();
    if (own == nullptr) return theirs == nullptr;
    if (theirs == nullptr) return false;
    return own->get_hash() == theirs->get_hash() && m_secID == other.m_secID;
}
} // namespace online_demonware::bd
