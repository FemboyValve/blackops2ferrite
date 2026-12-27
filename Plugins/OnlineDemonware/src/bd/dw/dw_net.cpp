// dwNet (recomp Engine/Demonware/dw/dwNet.cpp; function addresses in dw_net.hpp). The endpoint table functions live in
// dw_common_addr_table.cpp.
#include "bd/dw/dw_net.hpp"

#include "bd/core/common_addr_info.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_socket_internal.hpp"
#include "bd/platform/platform_socket_win32.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
// The NAT traversal host names the title uses in place of bdNetStartParams' defaults (retail dwNetStart; public DNS names, a protocol fact).
constexpr const char* kNatTravHosts[] = {
    "cod7-stun.us.demonware.net",
    "cod7-stun.eu.demonware.net",
    "cod7-stun.jp.demonware.net",
    "cod7-stun.au.demonware.net",
};

constexpr int kSendNotReady = -9;
constexpr int kSendUnknownAddr = -7;
constexpr int kSendTooLarge = -6;
constexpr int kSendConnectionLost = -10;
constexpr int kRecvNotReady = -9; // 0xfffffff7
constexpr uint kFrameHeaderSize = 2;
} // namespace

DwNet& DwNet::get_instance()
{
    static DwNet instance;
    return instance;
}

DwNet::DwNet()
    : m_netStatus(DwNetStatus::NotStarted),
      m_onlineFailed(false),
      m_inited(false),
      m_errorHandler(nullptr),
      m_platformInit(&DwNet::default_platform_init)
{
}

void DwNet::report_error(DwNetErrorKind kind, const char* message)
{
    if (m_errorHandler != nullptr)
    {
        m_errorHandler(kind, message);
        return;
    }
    BD_LOG(LogType::Error, "err/", "dw/net", "%s", message);
}

int DwNet::default_platform_init(NetStartParams* params)
{
    // t6mp dwPlatformInit: gethostname + gethostbyname of the machine's own name; the first IPv4 address becomes the local address.
    detail::ensure_network_started();
    char name[256] = {};
    if (::gethostname(name, static_cast<int>(sizeof(name))) == -1) return -1;
    InAddr resolved[1];
    if (PlatformSocket::get_host_by_name(name, resolved, 1, 0) == 0) return -1;
    const InetAddr address(resolved[0].m_iaddr);
    if (address.is_valid()) params->m_localAddresses.push_back(address);
    return 0;
}

Reference<CommonAddr> DwNet::get_local_common_addr()
{
    // RECOVERY FIX (retail dwGetLocalCommonAddr): the result is a bdReference BY VALUE (an owning copy of the router's reference).
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    return NetImpl::get_instance().get_local_common_addr();
}

void DwNet::print_addr_groups()
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    m_table.print();
}

int DwNet::check_connections()
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    return static_cast<int>(m_table.check_connections());
}

void DwNet::net_init()
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    m_table.init();
    m_inited = true;
}

void DwNet::clear_common_addr_groups()
{
    m_table.clear_slots();
    SocketRouter* router = NetImpl::get_instance().get_socket_router();
    for (const SecurityID& id : m_table.get_active_group_ids())
    {
        if (router != nullptr) router->get_security_key_map()->unregister_key(id);
        const char* error = m_table.unregister_group(id);
        if (error != nullptr) report_error(DwNetErrorKind::Drop, error);
    }
}

void DwNet::net_stop()
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    clear_common_addr_groups();
    NetImpl& net = NetImpl::get_instance();
    if (net.get_socket_router() != nullptr) net.get_socket_router()->get_address_map()->clear();
    if (net.get_status() != NetStatus::Stopped) net.stop();
}

void DwNet::net_start(bool online)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    switch (m_netStatus)
    {
    case DwNetStatus::StartingLan:
    case DwNetStatus::StartedLan:
        if (!online) return; // already running as a LAN game
        break;
    case DwNetStatus::StartingOnline:
        if (online) return;
        break;
    case DwNetStatus::StartedOnline:
        return;
    default:
        break;
    }
    check_connections();
    NetImpl& net = NetImpl::get_instance();
    net_stop();
    NetStartParams params;
    if (m_platformInit(&params) != 0) params.m_localAddresses.push_back(InetAddr("127.0.0.1"));
    params.m_natTravHosts.clear();
    for (const char* host : kNatTravHosts) params.m_natTravHosts.push_back(String(host));
    params.m_onlineGame = online;
    params.m_UPnPConfig.m_discoveryTimeout = 1.0f;
    params.m_UPnPConfig.m_discoveryRetries = 3;
    if (net.start(params))
    {
        m_netStatus = online ? DwNetStatus::StartingOnline : DwNetStatus::StartingLan;
    }
    else if (m_netStatus != DwNetStatus::ErrorStartFailed)
    {
        BD_LOG(LogType::Error, "err/", "dw/net", "Failed to start network system - error %u!", static_cast<uint>(m_netStatus));
        m_netStatus = DwNetStatus::ErrorStartFailed;
    }
}

void DwNet::net_pump()
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    NetImpl& net = NetImpl::get_instance();
    if (net.get_status() == NetStatus::Pending) net.pump();
    const NetStatus status = net.get_status();
    if (status == NetStatus::Done)
    {
        if (m_netStatus == DwNetStatus::StartingLan)
            m_netStatus = DwNetStatus::StartedLan;
        else if (m_netStatus == DwNetStatus::StartingOnline)
            m_netStatus = DwNetStatus::StartedOnline;
        SocketRouter* router = net.get_socket_router();
        if (router != nullptr)
            router->pump();
        else
            BD_LOG(LogType::Info, "info/", "dw/net", "dwNetPump():No socket router.");
    }
    else if (status == NetStatus::BindFailed || status == NetStatus::OnlineFailed || status == NetStatus::InitFailed)
    {
        if (m_netStatus == DwNetStatus::StartingOnline) m_onlineFailed = true;
        m_netStatus = DwNetStatus::ErrorStartFailed;
    }
    check_connections();
}

Reference<AddrHandle> DwNet::netadr_to_addr_handle_locked(const DwNetAdr& adr)
{
    Reference<AddrHandle> result;
    SocketRouter* router = NetImpl::get_instance().get_socket_router();
    if (router == nullptr || adr.m_type == DwNetAdrType::Loopback) return result;
    uint group_index = 0;
    uint slot_index = 0;
    if (!m_table.from_in_addr(adr.m_inaddr, &group_index, &slot_index)) return result;
    const Reference<CommonAddr> ca = m_table.get_slot(slot_index).m_addr;
    router->get_address_map()->find_addr_handle(ca, m_table.get_group(group_index).m_securityID, &result);
    return result;
}

Reference<AddrHandle> DwNet::netadr_to_addr_handle(const DwNetAdr& adr)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    return netadr_to_addr_handle_locked(adr);
}

bool DwNet::close_connection(const DwNetAdr& adr)
{
    const char* error = nullptr;
    bool result = false;
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        const Reference<AddrHandle> handle = netadr_to_addr_handle_locked(adr);
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        if (handle.get() != nullptr && router != nullptr)
        {
            error = m_table.deregister_endpoint(handle->get_endpoint());
            if (error == nullptr)
            {
                router->disconnect(handle);
                result = true;
            }
        }
    }
    if (error != nullptr) report_error(DwNetErrorKind::Fatal, error); // retail leaves the lock before Com_Error
    return result;
}

uint DwNet::common_addr_to_in_addr(const uchar* common_addr_buf)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    uint result = 0;
    const Reference<CommonAddr> parsed(new CommonAddr());
    const Reference<CommonAddr> local = NetImpl::get_instance().get_local_common_addr();
    if (parsed.get() != nullptr && local.get() != nullptr && parsed->deserialize(local, common_addr_buf))
        result = parsed->get_public_addr().get_address().get_in_addr().m_iaddr;
    return result;
}

bool DwNet::common_addr_to_netadr(DwNetAdr* adr, const uchar* common_addr_buf, const SecurityID& id)
{
    const char* error = nullptr;
    bool result = false;
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        const Reference<CommonAddr> local = NetImpl::get_instance().get_local_common_addr();
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        if (local.get() == nullptr) return false;
        const Reference<CommonAddr> parsed(new CommonAddr());
        const bool deserialized = parsed->deserialize(local, common_addr_buf);
        bool have_handle = true;
        bool have_endpoint = false;
        if (parsed->is_loopback())
        {
            adr->m_port = 0;
            adr->m_type = DwNetAdrType::Ip;
            adr->m_inaddr = kDwLoopbackInAddr;
            adr->m_serverID = kDwNetServerId;
            have_endpoint = true;
        }
        else if (router != nullptr) // retail dereferences the router unchecked
        {
            Reference<AddrHandle> handle;
            have_handle = router->get_address_map()->get_addr_handle(parsed, id, &handle);
            const uint in_addr = m_table.register_endpoint(handle->get_endpoint(), &error);
            adr->m_inaddr = in_addr;
            if (in_addr != 0)
            {
                router->connect(handle);
                router->pump();
                adr->m_port = kDwNetAdrPort;
                adr->m_type = DwNetAdrType::Ip;
                adr->m_serverID = kDwNetServerId;
                have_endpoint = true;
            }
        }
        result = deserialized && have_handle && have_endpoint;
    }
    if (error != nullptr) report_error(DwNetErrorKind::Fatal, error);
    return result;
}

uint DwNet::common_addr_to_string(const uchar* common_addr_buf, char* out, uint out_size)
{
    // RECOVERY FIX (retail 00533fe0, reconstruction): the decompile used an uninitialised register for the local common address that
    // dwGetLocalCommonAddr returns, so deserialising a remote address dereferenced garbage. Same steps: under the lock, clear the
    // result buffer, deserialize the address relative to our local one, write its brief info; the result is the length it returns.
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    uint length = 0;
    if (out == nullptr || out_size == 0) return 0;
    std::memset(out, 0, out_size < 0x100 ? out_size : 0x100);
    const Reference<CommonAddr> address(new CommonAddr());
    const Reference<CommonAddr> local = NetImpl::get_instance().get_local_common_addr();
    if (address.get() != nullptr && local.get() != nullptr && address->deserialize(local, common_addr_buf))
        length = CommonAddrInfo::get_brief_info(address, out, out_size < 0x100 ? out_size : 0x100);
    return length;
}

DwTaskResult DwNet::get_connection_task_status(const DwNetAdr& adr)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    DwTaskResult result = DwTaskResult::Error;
    SocketRouter* router = NetImpl::get_instance().get_socket_router();
    const Reference<AddrHandle> handle = netadr_to_addr_handle_locked(adr);
    if (handle.get() != nullptr && router != nullptr)
    {
        // RECOVERY FIX (retail): getStatus takes the reference by value and releases it; the caller's AddRef was lost in the decompile.
        switch (router->get_status(handle))
        {
        case DTLSAssociationStatus::Pending:
            result = DwTaskResult::NotComplete;
            break;
        case DTLSAssociationStatus::Connected:
            result = DwTaskResult::Complete;
            break;
        default:
            break;
        }
    }
    return result;
}

bool DwNet::netadr_to_common_addr(const DwNetAdr& adr, uchar* common_addr_buf, SecurityID* id)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    if (adr.m_type == DwNetAdrType::Loopback)
    {
        // RECOVERY FIX (retail 00533f20): the local common address is the by-value result of dwGetLocalCommonAddr.
        const Reference<CommonAddr> local = NetImpl::get_instance().get_local_common_addr();
        if (local.get() == nullptr) return false;
        local->serialize(common_addr_buf);
        return true;
    }
    uint group_index = 0;
    uint slot_index = 0;
    if (!m_table.from_in_addr(adr.m_inaddr, &group_index, &slot_index)) return false;
    const Reference<CommonAddr>& address = m_table.get_slot(slot_index).m_addr;
    if (address.get() == nullptr) return false;
    address->serialize(common_addr_buf);
    if (id != nullptr) *id = m_table.get_group(group_index).m_securityID;
    return true;
}

int DwNet::recv_from(DwNetAdr* adr, void* data, uint size)
{
    const char* error = nullptr;
    int result = kRecvNotReady;
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        if (router != nullptr && router->get_router_status() == SocketRouterStatus::Initialized)
        {
            Reference<AddrHandle> handle;
            result = router->receive_from(&handle, data, size);
            if (result > 0 && handle.get() != nullptr)
            {
                const uint in_addr = m_table.register_endpoint(handle->get_endpoint(), &error);
                if (in_addr == 0)
                {
                    result = 0;
                }
                else if (static_cast<uint>(result) >= kFrameHeaderSize)
                {
                    // Strip the [length16] prefix the sender framed the payload with.
                    result -= static_cast<int>(kFrameHeaderSize);
                    std::memmove(data, static_cast<uchar*>(data) + kFrameHeaderSize, static_cast<size_t>(result));
                    adr->m_inaddr = in_addr;
                    adr->m_port = kDwNetAdrPort;
                    adr->m_type = DwNetAdrType::Ip;
                }
            }
        }
    }
    if (error != nullptr) report_error(DwNetErrorKind::Fatal, error);
    return result;
}

bool DwNet::register_sec_id_and_key(const SecurityID& id, const SecurityKey& key)
{
    const char* error = nullptr;
    bool result = false;
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        if (router != nullptr)
        {
            result = router->get_security_key_map()->register_key(id, key);
            if (result) error = m_table.register_group(id);
        }
    }
    if (error != nullptr) report_error(DwNetErrorKind::Delayed, error); // retail: Live_DelayedComError
    return result;
}

int DwNet::send_to(uint length, const void* data, const DwNetAdr& adr)
{
    const std::lock_guard<std::recursive_mutex> guard(m_lock);
    int result = kSendNotReady;
    const Reference<AddrHandle> handle = netadr_to_addr_handle_locked(adr);
    SocketRouter* router = NetImpl::get_instance().get_socket_router();
    if (handle.get() == nullptr || router == nullptr) return kSendUnknownAddr;
    switch (router->get_status(handle))
    {
    case DTLSAssociationStatus::Connected:
        if (length <= kDwMaxSendPayload)
        {
            // RECOVERY FIX (retail 005337c0): the 2 byte length prefix and the payload are ONE contiguous block ([len16][payload]);
            // separate locals made the DTLS DATA packets garbage.
            uchar packet[kFrameHeaderSize + kDwMaxSendPayload];
            packet[0] = static_cast<uchar>(length & 0xff);
            packet[1] = static_cast<uchar>((length >> 8) & 0xff);
            std::memcpy(packet + kFrameHeaderSize, data, length);
            result = router->send_to(handle, packet, length + kFrameHeaderSize);
        }
        else
        {
            result = kSendTooLarge;
        }
        break;
    case DTLSAssociationStatus::Pending:
        result = 0;
        break;
    case DTLSAssociationStatus::Lost:
        result = kSendConnectionLost;
        break;
    default:
        break;
    }
    return result;
}

bool DwNet::ensure_sec_id_and_key(const SecurityID& id, const SecurityKey& key)
{
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        SecurityKey stored;
        if (router != nullptr && router->get_security_key_map()->get(id, &stored)) return stored == key;
    }
    return register_sec_id_and_key(id, key);
}

void DwNet::unregister_sec_id_and_key(const SecurityID& id)
{
    const char* error = nullptr;
    {
        const std::lock_guard<std::recursive_mutex> guard(m_lock);
        SocketRouter* router = NetImpl::get_instance().get_socket_router();
        if (router != nullptr) router->get_security_key_map()->unregister_key(id);
        error = m_table.unregister_group(id);
    }
    if (error != nullptr) report_error(DwNetErrorKind::Drop, error);
}
} // namespace online_demonware::bd
