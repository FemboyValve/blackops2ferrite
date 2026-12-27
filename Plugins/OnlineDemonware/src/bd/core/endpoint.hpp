// bdEndpoint (chunk C1): (CommonAddr, SecurityID) pair identifying a peer in the socket router / DTLS maps. Hashed by value
// (the recomp's pointer-hashed maps are replaced by Endpoint::get_hash, see below).
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Endpoint
{
public:
    Endpoint() = default;
    Endpoint(const Reference<CommonAddr>& addr, const SecurityID& sec_id) : m_ca(addr), m_secID(sec_id) {}

    Reference<CommonAddr> get_common_addr() const { return m_ca; }
    const SecurityID& get_security_id() const { return m_secID; }

    // RECOVERY FIX (retail 009261f0, reconstructed from the function's own arithmetic): 0 without a common address; otherwise
    // m_ca->m_hash + base-31 hash of the 8 security id bytes (h = h * 31 + byte, starting at 0). Ghidra lost the hidden-return
    // getCommonAddr temporaries (the crash after the first DTLS association) and bound the hash to a folded getter.
    uint get_hash() const;
    // Equal when both have no common address, or both have one with the same hash and the security ids are equal. (Retail compares the
    // folded getter bdConnection::getStatus = bdCommonAddr::m_hash, not the full address.)
    bool operator==(const Endpoint& other) const;
    bool operator!=(const Endpoint& other) const { return !(*this == other); }

private:
    Reference<CommonAddr> m_ca;
    SecurityID m_secID;
};

// bdEndpointHashingClass: the Hasher of HashMap<Endpoint, ...>.
struct EndpointHashingClass
{
    static uint get_hash(const Endpoint& endpoint) { return endpoint.get_hash(); }
};
} // namespace online_demonware::bd
