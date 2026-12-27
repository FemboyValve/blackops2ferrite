// bdAddrHandle (chunk C3a): the handle the connection layer holds for one remote peer. It pairs the peer's endpoint (common address +
// security id) with the resolved real address and the resolution status. Reference counted; the address map owns the list of handles.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdAddrHandle.cpp (00954ab0 ctor, 00954a60 getRealAddr, 00954a20 operator==,
// 00954a40 setRealAddr, 00954a90 setStatus). Ghidra's layout: vtable, refcount, endpoint (12 bytes), status (4), real addr (8) = 0x20.
//
// Handles compare by endpoint only (the real address and the status are not part of identity).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdAddrHandleStatus. The router's switch statements use these values (3 = resolved: the real address is valid).
enum class AddrHandleStatus : int
{
    NotConstructed = 0,
    NotResolved = 1,
    Error = 2,
    Resolved = 3,
    Unresolved = 4, // the address was unregistered (disconnect, lost DTLS, removed key)
};

class AddrHandle : public Referencable
{
public:
    AddrHandle(const Reference<CommonAddr>& ca, const SecurityID& sec_id) : m_endpoint(ca, sec_id), m_status(AddrHandleStatus::NotResolved) {}
    ~AddrHandle() override = default;

    // Copy of the resolved address (valid when get_status() == Resolved).
    Addr get_real_addr() const { return m_realAddr; }
    // Stores the address and marks the handle Resolved.
    void set_real_addr(const Addr& real_addr)
    {
        m_realAddr = real_addr;
        m_status = AddrHandleStatus::Resolved;
    }
    void set_status(AddrHandleStatus status) { m_status = status; }
    AddrHandleStatus get_status() const { return m_status; }
    const Endpoint& get_endpoint() const { return m_endpoint; }
    Reference<CommonAddr> get_common_addr() const { return m_endpoint.get_common_addr(); }
    const SecurityID& get_security_id() const { return m_endpoint.get_security_id(); }

    bool operator==(const AddrHandle& other) const { return m_endpoint == other.m_endpoint; }

private:
    Endpoint m_endpoint;
    AddrHandleStatus m_status;
    Addr m_realAddr;
};

using AddrHandleRef = Reference<AddrHandle>;
} // namespace online_demonware::bd
