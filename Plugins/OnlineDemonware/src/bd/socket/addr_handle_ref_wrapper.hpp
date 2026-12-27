// bdAddrHandleRefWrapper (chunk C3a): hashes and compares a Reference<AddrHandle> by its endpoint (used as the key class of the
// connection store's handle -> connection map, chunk C2). Recomp: Engine/Demonware/bdSocket/bdSocket_bdAddrHandleRefWrapper.cpp
// (009d2110 ctor, 009d20f0 getHash, 009d20a0 operator==).
#pragma once

#include "bd/socket/addr_handle.hpp"

namespace online_demonware::bd
{
class AddrHandleRefWrapper
{
public:
    AddrHandleRefWrapper() = default;
    explicit AddrHandleRefWrapper(const Reference<AddrHandle>& handle) : m_handle(handle) {}

    const Reference<AddrHandle>& get_handle() const { return m_handle; }

    // bdEndpointHashingClass::getHash of the handle's endpoint (0 for a null handle).
    uint get_hash() const { return m_handle.get() == nullptr ? 0u : m_handle->get_endpoint().get_hash(); }
    // Retail logs "Unexpected Null addrHandle." and returns false when either wrapper holds no handle.
    bool operator==(const AddrHandleRefWrapper& other) const;
    bool operator!=(const AddrHandleRefWrapper& other) const { return !(*this == other); }

    // Hasher for HashMap<AddrHandleRefWrapper, V, AddrHandleRefWrapper> (retail uses the wrapper as its own hashing class).
    static uint get_hash(const AddrHandleRefWrapper& wrapper) { return wrapper.get_hash(); }

private:
    Reference<AddrHandle> m_handle;
};
} // namespace online_demonware::bd
