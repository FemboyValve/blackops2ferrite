// bdAddressMap (recomp Engine/Demonware/bdSocket/bdSocket_bdAddressMap.cpp: 0094c430 addrToCommonAddr, 0094c560 addrToString,
// 0094c740 findAddrHandle, 0094cc60 getAddrHandle, 0094cdc0 unregisterAddr, 0094c940 unregisterRealAddr).
//
// The Ghidra output of this file lost every hidden-return reference temporary; the behaviour below follows the recomp's RECOVERY FIX
// comments and the retail control flow. The std::vector replaces bdArray<bdReference<bdAddrHandle>>; removal keeps retail's
// "move the last element into the hole" order (bdArray::removeAt), which the unregister loop depends on (it re-checks the same index).
#include "bd/socket/address_map.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
// bdStrlcpy: copies at most size - 1 characters and always terminates (size 0 writes nothing).
void copy_text(char* out, const char* text, uint size)
{
    if (out == nullptr || size == 0) return;
    const uint length = static_cast<uint>(std::strlen(text));
    const uint count = length < size - 1 ? length : size - 1;
    std::memcpy(out, text, count);
    out[count] = '\0';
}
} // namespace

bool AddressMap::addr_to_common_addr(const Reference<AddrHandle>& addr_handle, Reference<CommonAddr>* ca, SecurityID* id) const
{
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdAddressMap", "A invalid addr handle ref cannot be used.");
        return false;
    }
    *ca = addr_handle->get_common_addr();
    *id = addr_handle->get_security_id();
    // Retail 0094c430: the result is already true here; a missing common address only logs (the caller gets a null reference).
    if (ca->get() == nullptr)
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddressMap", "Addr handle ref has invalid common addr.");
    return true;
}

uint AddressMap::addr_to_string(const Reference<AddrHandle>& addr_handle, char* out, uint size)
{
    if (addr_handle.get() == nullptr)
    {
        copy_text(out, "Null addr handle ref", size);
        return 0x14;
    }
    if (addr_handle->get_status() == AddrHandleStatus::Resolved)
    {
        // RECOVERY FIX (retail 0x94c560): the real address is formatted by value (the decompile cast the IPv4 value to a bdAddr pointer).
        const Addr real_addr = addr_handle->get_real_addr();
        return real_addr.to_string(out, size);
    }
    // RECOVERY FIX (retail 0x94c560): getCommonAddr returns AddRef'd temporaries that are released after the test (the decompile
    // released stack garbage, an AV in bdSocketRouter::getStatus). Here the references simply live in locals.
    const Reference<CommonAddr> ca = addr_handle->get_common_addr();
    const bool loopback = ca.get() != nullptr && ca->is_loopback();
    if (!loopback)
    {
        copy_text(out, "not resolved", size);
        return 12;
    }
    copy_text(out, "loopback", size);
    return 8;
}

bool AddressMap::find_addr_handle(const Reference<CommonAddr>& ca, const SecurityID& id, Reference<AddrHandle>* addr_handle) const
{
    if (ca.get() == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdAddressMap", "Invalid common addr reference.");
        return false;
    }
    const Endpoint endpoint(ca, id);
    bool found = false;
    uint matches = 0;
    for (const Reference<AddrHandle>& handle : m_addrHandles)
    {
        if (handle.get() != nullptr && handle->get_endpoint() == endpoint)
        {
            if (matches == 0)
            {
                found = true;
                *addr_handle = handle;
            }
            ++matches;
        }
    }
    if (matches > 1)
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddressMap", "Found %u matching address handles, expected 0 or 1.", matches);
    return found;
}

bool AddressMap::get_addr_handle(const Reference<CommonAddr>& ca, const SecurityID& id, Reference<AddrHandle>* addr_handle)
{
    if (!find_addr_handle(ca, id, addr_handle))
    {
        *addr_handle = Reference<AddrHandle>(new AddrHandle(ca, id));
        m_addrHandles.push_back(*addr_handle);
    }
    return true;
}

bool AddressMap::unregister_addr(const Reference<AddrHandle>& addr_handle)
{
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdAddressMap", "A invalid addr handle ref cannot be unregistered.");
        return false;
    }
    bool removed = false;
    uint matches = 0;
    for (uint i = 0; i < m_addrHandles.size();)
    {
        const Reference<AddrHandle> current = m_addrHandles[i]; // holds the handle while it is being removed
        if (current.get() != nullptr && *current == *addr_handle)
        {
            // bdArray::removeAt: the last element moves into the hole, then the array shrinks; the same index is checked again.
            m_addrHandles[i] = m_addrHandles.back();
            m_addrHandles.pop_back();
            ++matches;
            removed = true;
        }
        else
        {
            ++i;
        }
    }
    if (matches > 1)
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddressMap", "Found %u matching address handles, expected 0 or 1.", matches);
    else if (matches == 0)
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddressMap", "Failed to remove addr handle from address map.");
    // Retail sets the status of the handle that was passed in on every path (also when it was not in the list).
    addr_handle->set_status(AddrHandleStatus::Unresolved);
    return removed;
}

bool AddressMap::unregister_real_addr(const Addr& real_addr)
{
    bool found = false;
    for (const Reference<AddrHandle>& handle : m_addrHandles)
    {
        if (handle.get() != nullptr && handle->get_real_addr() == real_addr)
        {
            handle->set_status(AddrHandleStatus::Unresolved);
            found = true;
        }
    }
    if (!found)
    {
        char text[0x16] = {};
        real_addr.to_string(text, sizeof(text));
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddressMap", "No address handles found matching the real address %s.", text);
    }
    return found;
}
} // namespace online_demonware::bd
