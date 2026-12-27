// bdAddressMap (chunk C3a): the list of address handles of the socket router. The connection layer asks it for the handle of a
// (common address, security id) pair (get_addr_handle creates it on first use); the router and the DTLS associations update the
// handles' status and real address. Recomp: Engine/Demonware/bdSocket/bdSocket_bdAddressMap.cpp
// (0094c430 addrToCommonAddr, 0094c560 addrToString, 0094c740 findAddrHandle, 0094cc60 getAddrHandle, 0094cdc0 unregisterAddr,
// 0094c940 unregisterRealAddr; the bdArray<bdReference<bdAddrHandle>> instantiation is a std::vector here).
//
// Lookup is linear and compares endpoints (hash + security id, see Endpoint::operator==), like retail. Not thread safe: the caller
// (the router, or dwNet under its lock) serializes access.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/types.hpp"
#include "bd/socket/addr_handle.hpp"

#include <vector>

namespace online_demonware::bd
{
class AddressMap
{
public:
    AddressMap() = default;
    AddressMap(const AddressMap&) = delete;
    AddressMap& operator=(const AddressMap&) = delete;

    // Handle's common address and security id. False (logged) for a null handle or a handle without a common address.
    bool addr_to_common_addr(const Reference<AddrHandle>& addr_handle, Reference<CommonAddr>* ca, SecurityID* id) const;
    // "loopback" / "not resolved" / the real address "a.b.c.d:port" (resolved handles) / "Null addr handle ref". Returns the written length
    // like retail (0x14 for the null case, 8 loopback, 12 not resolved, else Addr::to_string).
    static uint addr_to_string(const Reference<AddrHandle>& addr_handle, char* out, uint size);
    // True and *addr_handle set when a handle for (ca, id) exists; false for a null common address (logged).
    bool find_addr_handle(const Reference<CommonAddr>& ca, const SecurityID& id, Reference<AddrHandle>* addr_handle) const;
    // find_addr_handle, creating, storing and returning a new handle when none exists. Always true (unless the common address is null: a
    // handle with no common address is still created, like retail; callers guard against it).
    bool get_addr_handle(const Reference<CommonAddr>& ca, const SecurityID& id, Reference<AddrHandle>* addr_handle);
    // Removes the handle (every handle equal to it) and marks it Unresolved. False when none was removed.
    bool unregister_addr(const Reference<AddrHandle>& addr_handle);
    // Marks every handle whose real address equals `real_addr` Unresolved (they stay in the list). False when none matched (logged).
    bool unregister_real_addr(const Addr& real_addr);

    uint get_num_handles() const { return static_cast<uint>(m_addrHandles.size()); }
    // Releases every handle (retail: ~bdArray run by dwNetStop).
    void clear() { m_addrHandles.clear(); }

private:
    std::vector<Reference<AddrHandle>> m_addrHandles;
};
} // namespace online_demonware::bd
