// bdNetImpl (recomp Engine/Demonware/bdNet/bdNet_bdNet.cpp; function addresses in net.hpp).
//
// The Ghidra output of pump() and start() lost most of the hidden-return slots and the by-value argument slots; the control flow below
// follows the recomp's decompile (with its retail-checked retail-disassembly comments) and the structure of the original library source.
// Log strings that Ghidra could not resolve (lines 0x4d / 0xb0 of start, the two UPnP external-address messages of pump) are
// reconstructed; they only appear in logs.
#include "bd/net/net.hpp"

#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_timing_win32.hpp"

#include <algorithm>
#include <memory>

namespace online_demonware::bd
{
namespace
{
// bdUPnPState / bdUPnPPortStatus values the state machine tests (retail numeric values).
constexpr int kUPnPStateUninitialised = 0;
constexpr int kUPnPStateFinished = 6;
constexpr int kUPnPPortCollisionFound = 1;
constexpr int kUPnPRunModeExternalIpOnly = 1;

constexpr uint kMaxUPnPCollisionRetries = 0x14;   // retail: "retry count < 0x15" keeps moving to the next port
constexpr ushort kFallbackGamePort = 0xc02;
constexpr uint kFindFreePortTries = 100;
constexpr uint kDiscoveryDatagramSize = 0x508;

bool contains_addr(const Array<Addr>& addrs, const Addr& addr)
{
    for (uint index = 0; index < addrs.size(); ++index)
        if (addrs[index] == addr) return true;
    return false;
}

void log_host_lookup_result(const char* format, const Addr& addr, const char* host)
{
    char text[0x16] = {};
    addr.to_string(text, sizeof(text));
    BD_LOG(LogType::Info, "info/", "bdNet/net", format, text, host);
}
} // namespace

NetImpl& NetImpl::get_instance()
{
    static NetImpl instance;
    return instance;
}

NetImpl::NetImpl()
    : m_socketRouter(nullptr),
      m_status(NetStatus::Stopped),
      m_ipDiscClient(nullptr),
      m_natTypeDiscClient(nullptr),
      m_getHostByName(nullptr),
      m_currentNatTravAddrIndex(0),
      m_currentNatTravHostIndex(0),
      m_upnpCollisionRetryCount(0)
{
}

NetImpl::~NetImpl()
{
    release_host_lookup();
    release_discovery_clients();
    if (m_socketRouter != nullptr)
    {
        m_socketRouter->quit();
        delete m_socketRouter;
        m_socketRouter = nullptr;
    }
}

void NetImpl::release_host_lookup()
{
    if (m_getHostByName != nullptr)
    {
        m_getHostByName->quit();
        delete m_getHostByName;
        m_getHostByName = nullptr;
    }
}

void NetImpl::release_discovery_clients()
{
    if (m_natTypeDiscClient != nullptr)
    {
        m_natTypeDiscClient->quit();
        delete m_natTypeDiscClient;
        m_natTypeDiscClient = nullptr;
    }
    if (m_ipDiscClient != nullptr)
    {
        m_ipDiscClient->quit();
        delete m_ipDiscClient;
        m_ipDiscClient = nullptr;
    }
}

void NetImpl::dispatch_all()
{
    m_connectionStore.dispatch_all();
}

bool NetImpl::receive_all()
{
    const bool ok = m_connectionStore.receive_all();
    if (!ok)
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to receive data for all connections in the connection store");
    return ok;
}

bool NetImpl::send_all()
{
    const bool ok = m_connectionStore.flush_all();
    if (!ok) BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to flush all connections in the connection store");
    return ok;
}

Reference<CommonAddr> NetImpl::get_local_common_addr()
{
    // Retail 00942700: an owning copy of the router's reference (empty without a router).
    if (m_socketRouter == nullptr) return Reference<CommonAddr>();
    return m_socketRouter->get_local_common_addr();
}

bool NetImpl::find_free_port(Addr* addr)
{
    ushort port = addr->get_port();
    for (uint attempt = 0; attempt < kFindFreePortTries; ++attempt)
    {
        Socket socket;
        if (!socket.create(false, true))
        {
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Create socket failed ");
            return false;
        }
        const Addr candidate(addr->get_address(), port);
        const SocketStatus status = socket.bind(candidate);
        if (status == SocketStatus::Success)
        {
            if (!socket.close()) BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Socket failed to close with an error");
            *addr = candidate;
            return true;
        }
        if (status == SocketStatus::AddressInUse)
        {
            // Retail logs when the close SUCCEEDS here (the message is misleading but kept).
            if (socket.close()) BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Socket bind failed, but subsequent close succeeded!");
        }
        else if (!socket.close())
        {
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Socket failed to close with an error");
        }
        ++port;
    }
    return false;
}

bool NetImpl::get_bind_addr(Addr* addr)
{
    if (m_params.m_useAnyIP)
    {
        *addr = Addr(InetAddr::any(), m_params.m_gamePort);
        return true;
    }
    if (m_params.m_localAddresses.size() > 1)
        BD_LOG(LogType::Warning, "warn/", "bdNet/net",
            "When binding to a specific IP, entries in m_localAddresses other than the zeroth are ignored");
    if (m_params.m_localAddresses.size() == 0)
    {
        BD_LOG(LogType::Error, "err/", "bdNet/net", "When binding to a specific IP, m_localAddresses should not be empty");
        return false;
    }
    *addr = Addr(m_params.m_localAddresses[0], m_params.m_gamePort);
    return true;
}

Reference<CommonAddr> NetImpl::make_common_addr(const Addr& public_addr, NATType nat_type) const
{
    Array<Addr> local_addrs;
    for (uint index = 0; index < m_params.m_localAddresses.size(); ++index)
        local_addrs.push_back(Addr(m_params.m_localAddresses[index], m_params.m_gamePort));
    return Reference<CommonAddr>(new CommonAddr(local_addrs, public_addr, nat_type));
}

bool NetImpl::start(const NetStartParams& params)
{
    if (m_status != NetStatus::Stopped)
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "bdNet can only be started when in the uninitialized state. Call stop() to reset");
        return false;
    }
    m_params = params;
    Addr bind_addr;
    if (!get_bind_addr(&bind_addr))
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to configure bind address");
        m_status = NetStatus::ParamsConfigError;
        return true; // retail returns the initial true on this path (the status carries the error)
    }
    if (!find_free_port(&bind_addr))
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to find a free port to bind the game socket to");
        m_status = NetStatus::BindFailed;
        return false;
    }
    bool socket_ok = true;
    if (m_params.m_socket == nullptr)
    {
        m_params.m_socket = new Socket();
        socket_ok = m_params.m_socket->create(false, true);
    }
    if (m_params.m_socket->bind(bind_addr) != SocketStatus::Success)
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to bind");
        m_status = NetStatus::BindFailed;
        return true; // retail: the bind failure is reported through the status only
    }
    m_params.m_gamePort = bind_addr.get_port();
    BD_LOG(LogType::Info, "info/", "bdNet/net", "Requested port %u, using port %u", static_cast<uint>(params.m_gamePort),
        static_cast<uint>(m_params.m_gamePort));
    if (!socket_ok)
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to create the game socket");
        m_status = NetStatus::BindFailed;
        return false;
    }

    m_socketRouter = new SocketRouter();
    if (!m_params.m_onlineGame)
    {
        m_status = NetStatus::Done;
        if (m_params.m_localAddresses.size() == 0)
        {
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "No local address specified when starting bdNet. See bdNetStartParams.");
            return false;
        }
        const Reference<CommonAddr> local = make_common_addr(Addr(), NATType::Open);
        m_socketRouter->init(m_params.m_socket, local, m_params.m_socketRouterConfig);
        m_connectionStore.init(m_socketRouter, ConnectionStoreConfig());
        return true;
    }

    m_status = NetStatus::Pending;
    m_currentNatTravAddrIndex = 0;
    m_currentNatTravHostIndex = 0;
    m_getHostByName = new GetHostByName(m_params.m_threadStackSize);
    // Not retail: an empty host list cannot start a lookup (retail indexes the array blindly).
    const bool lookup_started = m_params.m_natTravHosts.size() != 0 &&
        m_getHostByName->start(m_params.m_natTravHosts[m_currentNatTravHostIndex].c_str(), m_params.m_hostNameLookupConfig);
    if (!lookup_started)
    {
        BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start DNS lookup task.");
        m_status = NetStatus::InitFailed;
        return false;
    }
    if (!m_UPnP.init(m_params.m_gamePort, &m_params.m_localAddresses, m_params.m_UPnPConfig))
        BD_LOG(LogType::Error, "err/", "bdNet/net", "UPnP module failed to start.");
    return true;
}

void NetImpl::stop()
{
    if (static_cast<int>(m_UPnP.get_state()) != kUPnPStateUninitialised) m_UPnP.start_shutdown();
    m_connectionStore.start_shutdown();
    Stopwatch timer;
    timer.start();
    while (true)
    {
        const ConnectionStoreStatus store_status = m_connectionStore.get_status();
        if (store_status != ConnectionStoreStatus::Uninitialized)
        {
            receive_all();
            dispatch_all();
            send_all();
        }
        const int upnp_state = static_cast<int>(m_UPnP.get_state());
        if (upnp_state != kUPnPStateUninitialised) m_UPnP.pump();
        if (timer.get_elapsed_time_in_seconds() > 1.0f)
        {
            // Not finished in time: force the shutdown.
            m_connectionStore.start_shutdown();
            m_UPnP.start_shutdown();
            break;
        }
        if (upnp_state == kUPnPStateUninitialised && store_status == ConnectionStoreStatus::Uninitialized) break;
        PlatformTiming::sleep(0x14);
    }
    if (m_socketRouter != nullptr)
    {
        m_socketRouter->quit();
        delete m_socketRouter;
        m_socketRouter = nullptr;
    }
    if (m_params.m_socket != nullptr)
    {
        if (!m_params.m_socket->close())
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Game socket failed to close with an error");
        delete m_params.m_socket;
        m_params.m_socket = nullptr;
    }
    release_discovery_clients();
    release_host_lookup();
    m_status = NetStatus::Stopped;
    m_currentNatTravAddrIndex = 0;
    m_currentNatTravHostIndex = 0;
    m_params.m_localAddresses.clear();
    m_params.m_natTravHosts.clear();
    m_natTravAddrs.clear();
}

void NetImpl::pump()
{
    if (!m_params.m_onlineGame || m_status != NetStatus::Pending) return;

    const uint host_count = m_params.m_natTravHosts.size();
    // Retail reads this once, before anything below can advance the host index.
    const bool all_hosts_done = m_currentNatTravHostIndex == host_count;

    if (m_UPnP.is_running())
    {
        m_UPnP.pump();
    }
    else if (static_cast<int>(m_UPnP.get_state()) == kUPnPStateFinished &&
        static_cast<int>(m_UPnP.get_port_status()) == kUPnPPortCollisionFound)
    {
        // The mapped port is taken: restart the whole sequence on the next port (at most 20 times).
        ++m_upnpCollisionRetryCount;
        NetStartParams restart(m_params);
        restart.m_socket = nullptr;
        if (m_upnpCollisionRetryCount < kMaxUPnPCollisionRetries + 1)
        {
            restart.m_gamePort = static_cast<ushort>(restart.m_gamePort + 1);
            BD_LOG(LogType::Info, "info/", "bdNet/net", "UPnP Mapping collision found. New port Selected: %d", static_cast<int>(restart.m_gamePort));
        }
        else
        {
            m_UPnP.start_shutdown();
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "UPnP stopping after %u port collisions. ", m_upnpCollisionRetryCount);
            restart.m_gamePort = kFallbackGamePort;
            restart.m_UPnPConfig.m_runMode = static_cast<decltype(restart.m_UPnPConfig.m_runMode)>(kUPnPRunModeExternalIpOnly);
        }
        stop();
        start(restart);
    }

    if (m_getHostByName != nullptr)
    {
        const LookupStatus lookup_status = m_getHostByName->get_status();
        if (lookup_status == LookupStatus::Pending)
        {
            m_getHostByName->pump();
        }
        else
        {
            const char* host = m_currentNatTravHostIndex < host_count ? m_params.m_natTravHosts[m_currentNatTravHostIndex].c_str() : "";
            if (lookup_status == LookupStatus::Succeeded)
            {
                const uint count = m_getHostByName->get_num_addresses();
                for (uint index = 0; index < count; ++index)
                {
                    const InAddr resolved = m_getHostByName->get_address_at(index);
                    const Addr addr(InetAddr(resolved.m_iaddr), m_params.m_natTravPort);
                    if (contains_addr(m_natTravAddrs, addr))
                    {
                        log_host_lookup_result("Duplicate IP %s for Host: %s ignored", addr, host);
                    }
                    else
                    {
                        log_host_lookup_result("Adding IP %s for Host: %s ", addr, host);
                        m_natTravAddrs.push_back(addr);
                    }
                }
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", "bdNet/net", "No IP found for Host: %s ", host);
            }
            ++m_currentNatTravHostIndex;
        }
        uint index = m_currentNatTravHostIndex;
        if (index < host_count)
        {
            if (lookup_status != LookupStatus::Pending)
            {
                m_getHostByName->quit();
                if (!m_getHostByName->start(m_params.m_natTravHosts[index].c_str(), m_params.m_hostNameLookupConfig))
                {
                    BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start DNS lookup task.");
                    m_status = NetStatus::InitFailed;
                }
            }
            index = m_currentNatTravHostIndex;
        }
        if (index == host_count) release_host_lookup();
    }

    // All lookups (DNS, UPnP) are over and no discovery runs yet.
    const bool lookups_done = m_getHostByName == nullptr && !m_UPnP.is_running() &&
        static_cast<int>(m_UPnP.get_port_status()) != kUPnPPortCollisionFound && m_ipDiscClient == nullptr && m_natTypeDiscClient == nullptr;
    const bool no_public_override = lookups_done && m_params.m_overridePublicAddr == Addr();
    if (no_public_override)
    {
        if (m_natTravAddrs.size() == 0)
        {
            for (uint index = 0; index < host_count; ++index)
                BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to lookup address %s", m_params.m_natTravHosts[index].c_str());
            m_status = NetStatus::OnlineFailed;
        }
        else
        {
            const Addr server = m_natTravAddrs[m_currentNatTravAddrIndex];
            m_ipDiscClient = new IPDiscoveryClient();
            const bool ip_ok = m_ipDiscClient->init(m_params.m_socket, server, IPDiscoveryConfig());
            m_natTypeDiscClient = new NATTypeDiscoveryClient();
            const bool nat_ok = m_natTypeDiscClient->init(m_params.m_socket, server, NATTypeDiscoveryConfig());
            if (!ip_ok)
            {
                BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start IP discovery");
                m_status = NetStatus::OnlineFailed;
            }
            if (!nat_ok)
            {
                BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start NAT type discovery");
                m_status = NetStatus::OnlineFailed;
            }
        }
    }
    else if (lookups_done)
    {
        // The public address is overridden: no STUN, the router is initialized from the configured address and NAT type.
        const Addr public_addr = m_params.m_overridePublicAddr;
        char text[0x16] = {};
        public_addr.to_string(text, sizeof(text));
        BD_LOG(LogType::Info, "info/", "bdNet/net", "Public IP overriding specified. Disabling STUN. Public address: %s.", text);
        Addr upnp_external;
        if (m_UPnP.get_external_addr(&upnp_external))
        {
            if (upnp_external == public_addr)
                BD_LOG(LogType::Info, "info/", "bdNet/net", "UPnP external address matches the override.");
            else
                BD_LOG(LogType::Info, "info/", "bdNet/net", "UPnP external address differs from the override.");
        }
        const Reference<CommonAddr> local = make_common_addr(public_addr, m_params.m_overrideNATType);
        m_socketRouter->init(m_params.m_socket, local, m_params.m_socketRouterConfig);
        m_connectionStore.init(m_socketRouter, ConnectionStoreConfig());
        m_status = NetStatus::Done;
    }

    if (m_status != NetStatus::Pending) return;

    // Retail 00944046 .. 0094410c: read one datagram and feed both discovery clients.
    Addr from_addr;
    uchar packet[kDiscoveryDatagramSize];
    const int received = m_params.m_socket->receive_from(&from_addr, packet, sizeof(packet));
    bool ip_finished = false;
    if (m_ipDiscClient != nullptr)
    {
        m_ipDiscClient->pump(from_addr, packet, received);
        ip_finished = m_ipDiscClient->get_status() != IPDiscoveryClientStatus::Running;
    }
    bool nat_finished = false;
    if (m_natTypeDiscClient != nullptr)
    {
        m_natTypeDiscClient->pump(from_addr, packet, received);
        nat_finished = !m_natTypeDiscClient->is_running();
    }
    if (!(all_hosts_done && ip_finished && nat_finished)) return;

    if (m_ipDiscClient->get_status() == IPDiscoveryClientStatus::Success && m_natTypeDiscClient->get_state() == NATTypeDiscoveryClientState::Fini)
    {
        const Addr public_addr = m_ipDiscClient->get_public_address();
        const NATType nat_type = m_natTypeDiscClient->get_nat_type();
        Addr upnp_external;
        if (m_UPnP.get_external_addr(&upnp_external))
        {
            if (upnp_external == public_addr)
                BD_LOG(LogType::Info, "info/", "bdNet/net", "UPnP external address matches the discovered public address.");
            else
                BD_LOG(LogType::Info, "info/", "bdNet/net", "UPnP external address differs from the discovered public address.");
        }
        const Reference<CommonAddr> local = make_common_addr(public_addr, nat_type);
        release_discovery_clients();
        // The introducers are the NAT traversal server addresses, the one that worked first.
        Array<Addr> introducers = m_natTravAddrs;
        if (m_currentNatTravAddrIndex != 0)
        {
            const Addr first = m_natTravAddrs[0];
            introducers[0] = m_natTravAddrs[m_currentNatTravAddrIndex];
            introducers[m_currentNatTravAddrIndex] = first;
        }
        m_socketRouter->init(m_params.m_socket, local, m_params.m_socketRouterConfig);
        m_socketRouter->setup_introducers(introducers);
        m_connectionStore.init(m_socketRouter, ConnectionStoreConfig());
        m_status = NetStatus::Done;
    }
    else if (m_currentNatTravAddrIndex + 1 < m_natTravAddrs.size())
    {
        BD_LOG(LogType::Info, "info/", "bdNet/net", "Trying next IP address for IP and NAT discovery.");
        ++m_currentNatTravAddrIndex;
        const Addr server = m_natTravAddrs[m_currentNatTravAddrIndex];
        release_discovery_clients();
        m_ipDiscClient = new IPDiscoveryClient();
        const bool ip_ok = m_ipDiscClient->init(m_params.m_socket, server, IPDiscoveryConfig());
        m_natTypeDiscClient = new NATTypeDiscoveryClient();
        const bool nat_ok = m_natTypeDiscClient->init(m_params.m_socket, server, NATTypeDiscoveryConfig());
        if (!ip_ok)
        {
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start IP discovery");
            m_status = NetStatus::OnlineFailed;
        }
        if (!nat_ok)
        {
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to start NAT type discovery");
            m_status = NetStatus::OnlineFailed;
        }
    }
    else
    {
        for (uint index = 0; index < host_count; ++index)
            BD_LOG(LogType::Warning, "warn/", "bdNet/net", "Failed to do IP and NAT discovery using %s", m_params.m_natTravHosts[index].c_str());
        m_status = NetStatus::OnlineFailed;
    }
}
} // namespace online_demonware::bd
