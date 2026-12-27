// bdAddrHandleRefWrapper (recomp Engine/Demonware/bdSocket/bdSocket_bdAddrHandleRefWrapper.cpp: 009d20a0 operator==).
#include "bd/socket/addr_handle_ref_wrapper.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
bool AddrHandleRefWrapper::operator==(const AddrHandleRefWrapper& other) const
{
    if (m_handle.get() != nullptr && other.m_handle.get() != nullptr) return *m_handle == *other.m_handle;
    BD_LOG(LogType::Warning, "warn/", "bdSocket/bdAddrHandle", "Unexpected Null addrHandle.");
    return false;
}
} // namespace online_demonware::bd
