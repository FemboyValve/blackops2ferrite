#include "bd/net/upnp.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr uint kDiscoveryReadSize = 0x400;
}

UPnP::UPnP()
    : m_state(UPnPState::Uninitialised), m_gamePort(0), m_localAddrs(nullptr), m_readBuffer{}, m_bytesReceived(0),
      m_device(new UPnPDevice()), m_cachedDevice(new UPnPDevice()), m_numDiscoveryAttempts(0), m_shutdownRequested(false)
{
}

bool UPnP::init(ushort port, const Array<InetAddr>* local_addrs, const UPnPConfig& config)
{
    if (config.m_disabled)
    {
        BD_LOG(LogType::Info, "info/", "bdnet/upnp", "UPnP disabled.");
        m_state = UPnPState::Uninitialised;
        return true;
    }
    if (m_state != UPnPState::Uninitialised)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "Cannot initialize class unless it is in the uninitialized state (%d).",
            static_cast<int>(m_state));
        return false;
    }
    if (local_addrs == nullptr || local_addrs->size() == 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "Cannot start class unless at least one local common addr is supplied..");
        return false;
    }
    m_localAddrs = local_addrs;
    m_config = config;
    m_gamePort = port;
    m_config.sanity_check_config();
    if (!m_config.m_gatewayAddr.is_valid())
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp",
            "Starting UPnP without setting a gateway address in the config. Will use first UPnP device found");
    }
    m_state = UPnPState::Initialised;
    return true;
}

bool UPnP::is_running() const
{
    return m_state != UPnPState::Finished && m_state != UPnPState::Failed && m_state != UPnPState::Uninitialised;
}

bool UPnP::get_external_addr(Addr* external_addr) const
{
    *external_addr = m_device->get_external_addr();
    return external_addr->get_address().is_valid();
}

UPnPPortStatus UPnP::get_port_status() const
{
    // Retail: the port status is only reported once the device is Finished (state 18).
    if (m_device->get_state() == UPnPDeviceState::Finished) return m_device->get_port_status();
    return UPnPPortStatus::Unknown;
}

void UPnP::start_shutdown(UPnPDeviceShutdownType type)
{
    if (m_state == UPnPState::Uninitialised) return;
    if (type == UPnPDeviceShutdownType::Immediate)
    {
        m_device->start_shutdown(UPnPDeviceShutdownType::Immediate);
        cleanup();
        return;
    }
    if (type == UPnPDeviceShutdownType::Elegant && m_state != UPnPState::ShuttingDown)
    {
        m_device->start_shutdown(UPnPDeviceShutdownType::Elegant);
        m_shutdownRequested = true;
    }
}

void UPnP::cleanup()
{
    m_state = UPnPState::Uninitialised;
    m_shutdownRequested = false;
    m_gamePort = 0;
    m_localAddrs = nullptr;
    m_config.reset();
    m_discoverySocket.close();
    m_bytesReceived = 0;
    m_device.reset(new UPnPDevice());
    m_cachedDevice.reset(new UPnPDevice());
    m_discoveryTimer.reset();
}

bool UPnP::setup_discovery_socket()
{
    // Retail passes (blocking = false, broadcast = true) to bdSocket::create.
    if (m_discoverySocket.create(false, true)) return true;
    BD_LOG(LogType::Error, "err/", "bdnet/upnp", "Failed to create discovery socket.");
    return false;
}

bool UPnP::start_discovery()
{
    bool ok = true;
    for (uint i = 0; i < 2; ++i)
    {
        char packet[0x88];
        const int length = bd_snprintf(packet, sizeof(packet),
            "M-SEARCH * HTTP/1.1\r\nMX: 1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nST: urn:schemas-upnp-org:service:%s\r\n\r\n",
            i == 0 ? "WANIPConnection:1" : "WANPPPConnection:1");
        const Addr ssdp("239.255.255.250:1900");
        if (m_discoverySocket.send_to(ssdp, packet, static_cast<uint>(length)) != length)
        {
            ok = false;
            BD_LOG(LogType::Error, "err/", "bdnet/upnp", "Failed to send discovery packet");
        }
    }
    return ok;
}

bool UPnP::extract_device_info(Addr* device_addr, const char** fetch_loc, uint* fetch_len) const
{
    const char* http = std::strstr(m_readBuffer, "http://");
    if (http == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "no http:// token found in discovery response");
        return false;
    }
    const char* host = http + 7;
    const char* slash = std::strstr(host, "/");
    if (slash == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "No fetch path found after URL");
        return false;
    }
    if (static_cast<uint>(slash - host) > 0x15) return false; // host:port longer than an address string
    char text[24];
    const uint host_length = static_cast<uint>(slash - host);
    std::memcpy(text, host, host_length);
    text[host_length] = '\0';
    *device_addr = Addr(text);
    const char* end_of_line = std::strchr(host, '\r');
    if (end_of_line == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "No carriage return after fetch location");
        return false;
    }
    *fetch_loc = slash;
    *fetch_len = static_cast<uint>(end_of_line - slash);
    return true;
}

bool UPnP::handle_discovery_response(UPnPDevice* discovered_device)
{
    Addr device_addr;
    const char* fetch_loc = nullptr;
    uint fetch_len = 0;
    if (!extract_device_info(&device_addr, &fetch_loc, &fetch_len)) return false;
    char text[24];
    device_addr.to_string(text, 0x16);
    BD_LOG(LogType::Info, "info/", "bdnet/upnp", "Discovered Device at address %s", text);
    return discovered_device->init(m_config, m_localAddrs, device_addr, fetch_loc, fetch_len, m_gamePort);
}

bool UPnP::handle_discovery_response_for_test(const char* response, UPnPDevice* device)
{
    std::memset(m_readBuffer, 0, sizeof(m_readBuffer));
    std::strncpy(m_readBuffer, response, sizeof(m_readBuffer) - 1);
    return handle_discovery_response(device);
}

bool UPnP::check_for_discovered_devices(UPnPDevice* discovered_device)
{
    Addr from;
    const int received = m_discoverySocket.receive_from(&from, m_readBuffer, kDiscoveryReadSize);
    if (received >= 1 && static_cast<uint>(received) <= kDiscoveryReadSize)
    {
        m_bytesReceived = static_cast<uint>(received);
        m_readBuffer[received] = '\0';
        return handle_discovery_response(discovered_device);
    }
    // "No datagram yet" is not an error (retail returns true for WouldBlock).
    return received == static_cast<int>(SocketStatus::WouldBlock);
}

// RECONSTRUCTED state machine (see the header).
void UPnP::pump()
{
    if (m_shutdownRequested)
    {
        m_state = UPnPState::ShuttingDown;
        m_shutdownRequested = false;
    }
    else if (static_cast<int>(m_state) > static_cast<int>(UPnPState::Failed))
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "Pumping UPnP in Unknown State");
        m_state = UPnPState::Failed;
        return;
    }

    switch (m_state)
    {
    case UPnPState::Uninitialised:
    case UPnPState::Finished:
    case UPnPState::Failed:
        break;

    case UPnPState::Initialised:
        if (!setup_discovery_socket())
        {
            m_state = UPnPState::Failed;
            break;
        }
        if (!start_discovery()) BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "Discovery request failed to send; waiting for responses anyway");
        m_discoveryTimer.start();
        m_numDiscoveryAttempts = 1;
        m_state = UPnPState::DiscoveringDevices;
        break;

    case UPnPState::DiscoveringDevices:
    {
        // Several responses can be waiting (both service types, several gateways): read until the socket is empty.
        for (uint guard = 0; guard < 8; ++guard)
        {
            std::unique_ptr<UPnPDevice> found(new UPnPDevice());
            if (!check_for_discovered_devices(found.get()) || found->get_state() == UPnPDeviceState::Uninitialised) break;
            const Addr found_addr = found->get_device_addr();
            const bool matches_gateway = !m_config.m_gatewayAddr.is_valid() || found_addr.get_address() == m_config.m_gatewayAddr;
            if (matches_gateway)
            {
                m_device = std::move(found);
                m_state = UPnPState::DiscoveredDevice;
                break;
            }
            // A device other than the configured gateway: keep the first one as a fallback unless only the gateway may be used.
            if (!m_config.m_onlyUseGateway && m_cachedDevice->get_state() == UPnPDeviceState::Uninitialised) m_cachedDevice = std::move(found);
        }
        if (m_state == UPnPState::DiscoveringDevices && m_config.m_discoveryTimeout < m_discoveryTimer.get_elapsed_time_in_seconds())
        {
            if (m_cachedDevice->get_state() != UPnPDeviceState::Uninitialised)
            {
                m_device = std::move(m_cachedDevice);
                m_cachedDevice.reset(new UPnPDevice());
                m_state = UPnPState::DiscoveredDevice;
            }
            else if (m_numDiscoveryAttempts <= m_config.m_discoveryRetries)
            {
                ++m_numDiscoveryAttempts;
                start_discovery();
                m_discoveryTimer.start();
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", "bdnet/upnp", "No UPnP device found.");
                m_state = UPnPState::Failed;
            }
        }
        break;
    }

    case UPnPState::DiscoveredDevice:
        m_discoverySocket.close();
        m_state = UPnPState::ConfiguringDevice;
        break;

    case UPnPState::ConfiguringDevice:
        m_device->pump();
        if (m_device->get_state() == UPnPDeviceState::Finished) m_state = UPnPState::Finished;
        else if (m_device->get_state() == UPnPDeviceState::Failed) m_state = UPnPState::Failed;
        break;

    case UPnPState::ShuttingDown:
        m_device->pump();
        if (m_device->get_state() == UPnPDeviceState::Finished || m_device->get_state() == UPnPDeviceState::Failed ||
            m_device->get_state() == UPnPDeviceState::Uninitialised)
        {
            m_state = UPnPState::Finished;
        }
        break;
    }
}
} // namespace online_demonware::bd
