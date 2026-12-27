#include "bd/net/upnp_device.hpp"

#include "bd/platform/platform_log.hpp"

#include <cctype>
#include <cstdlib>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
// bdStrlcpy: copies at most size - 1 characters and always terminates.
void strlcpy_bd(char* destination, const char* source, uint size)
{
    if (size == 0) return;
    uint i = 0;
    for (; i + 1 < size && source[i] != '\0'; ++i) destination[i] = source[i];
    destination[i] = '\0';
}

const char* service_name(bool is_ip) { return is_ip ? "WANIPConnection:1" : "WANPPPConnection:1"; }

bool starts_with(const char* text, uint length, const char* prefix)
{
    const uint prefix_length = static_cast<uint>(std::strlen(prefix));
    return length >= prefix_length && std::strncmp(text, prefix, prefix_length) == 0;
}
} // namespace

UPnPDevice::UPnPDevice()
    : m_state(UPnPDeviceState::Uninitialised), m_shutdownRequested(false), m_shutdownType(UPnPDeviceShutdownType::Elegant),
      m_portStatus(UPnPPortStatus::Unknown), m_localAddrs(nullptr), m_isIp(true), m_gamePort(0), m_requestBuffer{}, m_requestSize(0),
      m_readBuffer{}, m_bytesReceived(0), m_fetchLocation{}, m_controlURL{}
{
}

void UPnPDevice::cleanup()
{
    m_state = UPnPDeviceState::Uninitialised;
    m_shutdownRequested = false;
    m_portStatus = UPnPPortStatus::Unknown;
    m_deviceAddr = Addr();
    m_localAddrs = nullptr;
    m_localConnectedAddr = InetAddr();
    m_streamSocket.close();
    m_config = UPnPConfig();
    m_gamePort = 0;
    m_externalDeviceAddr = InetAddr();
    m_requestSize = 0;
    m_bytesReceived = 0;
}

bool UPnPDevice::init(const UPnPConfig& config, const Array<InetAddr>* local_addrs, const Addr& device_address, const char* fetch_location,
    uint fetch_location_length, ushort port)
{
    if (m_state != UPnPDeviceState::Uninitialised)
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Cannot initialize class unless it is in the uninitialized state.");
        return false;
    }
    m_deviceAddr = device_address;
    m_gamePort = port;
    m_config = config;
    m_localAddrs = local_addrs;
    // Retail snprintf'ed fetchLocationLength + 1 bytes (the fetch location is not NUL terminated in the discovery buffer).
    uint copy = fetch_location_length < kFetchLocationSize - 1 ? fetch_location_length : kFetchLocationSize - 1;
    std::memset(m_fetchLocation, 0, sizeof(m_fetchLocation));
    for (uint i = 0; i < copy && fetch_location[i] != '\0'; ++i) m_fetchLocation[i] = fetch_location[i];
    m_state = UPnPDeviceState::Initialised;
    m_portStatus = UPnPPortStatus::Unknown;
    m_shutdownRequested = false;
    if (m_streamSocket.is_connected()) m_streamSocket.close();
    return true;
}

void UPnPDevice::start_shutdown(UPnPDeviceShutdownType type)
{
    if (m_state == UPnPDeviceState::Uninitialised) return;
    if (type == UPnPDeviceShutdownType::Immediate)
    {
        cleanup();
        return;
    }
    if (type == UPnPDeviceShutdownType::Elegant && m_state != UPnPDeviceState::ShuttingDown &&
        m_state != UPnPDeviceState::SendingUnmappingReq && m_state != UPnPDeviceState::UnmappingPort &&
        m_state != UPnPDeviceState::UnmappedPort)
    {
        m_shutdownType = UPnPDeviceShutdownType::Elegant;
        m_shutdownRequested = true;
    }
}

bool UPnPDevice::confirm_http_success() const
{
    return std::strstr(m_readBuffer, "200 OK") != nullptr;
}

bool UPnPDevice::connect_to_device()
{
    if (!m_streamSocket.create(false)) return false;
    if (m_deviceAddr.get_port() == 0) m_deviceAddr.set_port(80);
    const SocketStatus status = m_streamSocket.connect(m_deviceAddr);
    if (status != SocketStatus::Success && status != SocketStatus::WouldBlock) return false;
    m_connectTimer.reset();
    m_connectTimer.start();
    return true;
}

bool UPnPDevice::set_local_connected_addr()
{
    if (m_streamSocket.is_connected())
    {
        InAddr local;
        if (m_streamSocket.get_socket_addr(&local))
        {
            m_localConnectedAddr.set(local.m_iaddr);
            return true;
        }
    }
    else
    {
        BD_LOG(LogType::Error, "err/", "bdnet/upnpdevice", "Local addr setup should only be attempted when connected.");
    }
    return false;
}

void UPnPDevice::setup_receive()
{
    m_bytesReceived = 0;
    std::memset(m_readBuffer, 0, sizeof(m_readBuffer));
    m_responseTimer.reset();
    m_responseTimer.start();
}

void UPnPDevice::load_response(const char* text)
{
    std::memset(m_readBuffer, 0, sizeof(m_readBuffer));
    strlcpy_bd(m_readBuffer, text, kReadBufferSize);
    m_bytesReceived = static_cast<uint>(std::strlen(m_readBuffer));
}

bool UPnPDevice::pump_send_request(bool* is_complete)
{
    *is_complete = false;
    if (m_streamSocket.is_connected())
    {
        const int sent = m_streamSocket.send(m_requestBuffer, m_requestSize);
        if (sent < 1)
        {
            if (sent != static_cast<int>(SocketStatus::WouldBlock))
            {
                BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Error sending to UPnP Device");
                m_streamSocket.close();
                return false;
            }
        }
        else
        {
            setup_receive();
            *is_complete = true;
        }
    }
    else if (m_config.m_connectTimeout < m_connectTimer.get_elapsed_time_in_seconds())
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Timed out while connecting to UPnP device");
        m_streamSocket.close();
        return false;
    }
    return true;
}

bool UPnPDevice::pump_receive()
{
    if (m_config.m_responseTimeout < m_responseTimer.get_elapsed_time_in_seconds())
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Timed out while getting response from device");
        m_streamSocket.close();
        return false;
    }
    const int received = m_streamSocket.recv(m_readBuffer + m_bytesReceived, kReadBufferSize - 1 - m_bytesReceived);
    if (received < 1)
    {
        if (received != static_cast<int>(SocketStatus::WouldBlock))
        {
            if (received != 0)
            {
                BD_LOG(LogType::Info, "info/", "bdnet/upnpdevice", "Error recieving from socket %d", received);
                m_streamSocket.close();
                return false;
            }
            m_streamSocket.close(); // the device closed the connection: the response is complete
            return false;
        }
    }
    else
    {
        m_readBuffer[m_bytesReceived + static_cast<uint>(received)] = '\0';
        m_bytesReceived += static_cast<uint>(received);
    }
    return true;
}

bool UPnPDevice::response_complete() const
{
    const char* header_end = std::strstr(m_readBuffer, "\r\n\r\n");
    if (header_end == nullptr) return false;
    const uint body_start = static_cast<uint>(header_end - m_readBuffer) + 4;
    // Content-Length (any case) decides when the device keeps the connection open.
    for (const char* p = m_readBuffer; p < header_end; ++p)
    {
        const char* label = "content-length:";
        uint i = 0;
        while (label[i] != '\0' && std::tolower(static_cast<unsigned char>(p[i])) == label[i]) ++i;
        if (label[i] == '\0')
        {
            const uint expected = static_cast<uint>(std::strtoul(p + i, nullptr, 10));
            return m_bytesReceived >= body_start + expected;
        }
    }
    return false;
}

bool UPnPDevice::extract_tag(const char* tag, const char* buffer, const char** value, uint* value_len) const
{
    *value = nullptr;
    *value_len = 0;
    const char* found = std::strstr(buffer, tag);
    if (found == nullptr) return false;
    const char* open_end = std::strstr(found, ">");
    if (open_end != nullptr)
    {
        const char* start = open_end + 1;
        const char* close = std::strstr(start, "</");
        if (close == nullptr)
        {
            BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Tag %s is improperly formatted", tag);
        }
        else if (close - start != 0)
        {
            *value = start;
            *value_len = static_cast<uint>(close - start);
            return true;
        }
    }
    return false;
}

bool UPnPDevice::extract_service_type(bool* service_type) const
{
    if (std::strstr(m_readBuffer, "WANIPConnection:1") != nullptr)
    {
        *service_type = true;
        return true;
    }
    if (std::strstr(m_readBuffer, "WANPPPConnection:1") != nullptr)
    {
        *service_type = false;
        return true;
    }
    BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "No service type found.");
    return false;
}

bool UPnPDevice::extract_url_base(const char** base_loc, uint* base_len)
{
    *base_loc = nullptr;
    *base_len = 0;
    const char* value = nullptr;
    uint length = 0;
    if (!extract_tag("<URLBase", m_readBuffer, &value, &length)) return true; // the tag is optional
    if (!starts_with(value, length, "http://"))
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Description [URLBase tag] is improperly formatted. Missing http://");
        return false;
    }
    const char* end = value + length;
    const char* host = value + 7;
    const char* slash = std::strstr(host, "/");
    if (slash != nullptr && slash < end)
    {
        *base_loc = slash;
        *base_len = static_cast<uint>(end - slash);
        end = slash;
    }
    if (static_cast<uint>(end - host) < 0x16)
    {
        char text[24];
        strlcpy_bd(text, host, static_cast<uint>(end - host) + 1);
        m_deviceAddr.set(text);
        return true;
    }
    return false;
}

bool UPnPDevice::extract_control_url(const char** control_loc, uint* control_len)
{
    *control_loc = nullptr;
    *control_len = 0;
    const char* service = std::strstr(m_readBuffer, service_name(m_isIp));
    if (service == nullptr) return false;
    const char* value = nullptr;
    uint length = 0;
    if (!extract_tag("<controlURL", service, &value, &length))
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "ControlURL specifier tag is missing");
        return false;
    }
    const char* end = value + length;
    if (starts_with(value, length, "http://"))
    {
        const char* host = value + 7;
        const char* slash = std::strstr(host, "/");
        const char* split = (slash == nullptr || end < slash) ? end : slash;
        if (static_cast<uint>(split - host) < 0x16)
        {
            char text[24];
            strlcpy_bd(text, host, static_cast<uint>(split - host) + 1);
            m_deviceAddr.set(text);
        }
        *control_loc = split;
        *control_len = static_cast<uint>(end - split);
        return true;
    }
    *control_loc = value;
    *control_len = length;
    return true;
}

bool UPnPDevice::extract_external_address(InetAddr* external_address) const
{
    *external_address = InetAddr();
    const char* value = nullptr;
    uint length = 0;
    if (!extract_tag("<NewExternalIPAddress", m_readBuffer, &value, &length)) return true; // retail: no tag is not an error here
    const bool fits = length - 1 < 0x15;
    if (fits)
    {
        char text[24];
        strlcpy_bd(text, value, length + 1);
        external_address->set(text);
        BD_LOG(LogType::Info, "info/", "bdnet/upnpdevice", "External address on device determined to be: %s", text);
    }
    return fits;
}

bool UPnPDevice::extract_mapping_owner(InetAddr* owner, const char* addr_loc, uint addr_len)
{
    *owner = InetAddr();
    if (addr_len - 1 < 0x15)
    {
        const uint text_length = static_cast<uint>(std::strlen(addr_loc));
        const uint copy = text_length < addr_len ? text_length : addr_len;
        char text[24];
        std::memcpy(text, addr_loc, copy);
        text[copy] = '\0';
        const InetAddr candidate(text);
        if (candidate.is_valid())
        {
            *owner = candidate;
            return true;
        }
    }
    return false;
}

bool UPnPDevice::parse_description_response()
{
    if (!confirm_http_success()) return false;
    const char* base = nullptr;
    uint base_length = 0;
    const char* control = nullptr;
    uint control_length = 0;
    bool is_ip = false;
    if (!extract_url_base(&base, &base_length) || !extract_service_type(&is_ip)) return false;
    // Deviation from the recomp (which assigns m_isIp after extractControlURL and so searched for the stale service type, breaking every
    // WANPPPConnection gateway): the service type is stored before the control URL is looked up.
    m_isIp = is_ip;
    if (extract_control_url(&control, &control_length))
    {
        if (base_length != 0 && control_length + base_length < kControlUrlSize)
        {
            uint adjusted = control_length;
            if (base[base_length - 1] == '/' && *control == '/')
            {
                ++control;
                adjusted = control_length - 1;
            }
            strlcpy_bd(m_controlURL, base, base_length + 1);
            strlcpy_bd(m_controlURL + base_length, control, adjusted + 1);
            return true;
        }
        if (control_length - 1 > kControlUrlSize - 2) return false;
        strlcpy_bd(m_controlURL, control, control_length + 1);
        return true;
    }
    return false;
}

bool UPnPDevice::parse_get_external_ip_response()
{
    if (!confirm_http_success()) return false;
    InetAddr address;
    if (!extract_external_address(&address)) return false;
    m_externalDeviceAddr = address;
    return true;
}

bool UPnPDevice::parse_get_mappings_response(bool* mapping_exists, bool* mapping_is_mine)
{
    *mapping_exists = false;
    *mapping_is_mine = false;
    *mapping_exists = confirm_http_success();
    if (*mapping_exists)
    {
        const char* value = nullptr;
        uint length = 0;
        if (extract_tag("<NewInternalClient", m_readBuffer, &value, &length))
        {
            InetAddr owner;
            const bool owner_ok = extract_mapping_owner(&owner, value, length);
            if (m_localAddrs != nullptr)
            {
                for (uint i = 0; i < m_localAddrs->size() && !*mapping_is_mine; ++i)
                {
                    if ((*m_localAddrs)[i] == owner) *mapping_is_mine = true;
                }
            }
            if (!*mapping_is_mine)
            {
                char text[24] = {};
                owner.to_string(text, 0x16);
                BD_LOG(LogType::Info, "info/", "bdnet/upnpdevice", "Port Mapping collision found, owned by %s.", text);
            }
            return owner_ok;
        }
        *mapping_exists = false;
    }
    return true;
}

void UPnPDevice::gen_upnp_command(const char* command, const char* arguments)
{
    char body[0x2aa];
    const int body_length = bd_snprintf(body, sizeof(body),
        "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">\r\n"
        "<s:Body>\r\n<u:%s xmlns:u=\"urn:schemas-upnp-org:service:%s\">\r\n%s</u:%s>\r\n</s:Body>\r\n</s:Envelope>\r\n",
        command, service_name(m_isIp), arguments, command);
    char host[24] = {};
    m_deviceAddr.to_string(host, 0x16);
    const int request_length = bd_snprintf(m_requestBuffer, kRequestBufferSize,
        "POST %s HTTP/1.1\r\nHOST: %s\r\nSOAPACTION: \"urn:schemas-upnp-org:service:%s#%s\"\r\nCONTENT-TYPE: text/xml; charset=\"utf-8\"\r\n"
        "CONTENT-LENGTH: %d\r\n\r\n%s",
        m_controlURL, host, service_name(m_isIp), command, body_length, body);
    m_requestSize = static_cast<uint>(request_length) < kRequestBufferSize ? static_cast<uint>(request_length) : kRequestBufferSize - 1;
}

void UPnPDevice::prepare_get_description_request()
{
    char host[24] = {};
    m_deviceAddr.to_string(host, 0x16);
    const int length = bd_snprintf(m_requestBuffer, kRequestBufferSize, "GET %s HTTP/1.1\r\nConnection: close\r\nHost: %s\r\n\r\n",
        m_fetchLocation, host);
    m_requestSize = static_cast<uint>(length) < kRequestBufferSize ? static_cast<uint>(length) : kRequestBufferSize - 1;
}

void UPnPDevice::prepare_get_external_ip_request()
{
    gen_upnp_command("GetExternalIPAddress", "\r\n");
}

void UPnPDevice::prepare_get_mappings_request()
{
    char arguments[0x70];
    bd_snprintf(arguments, 0x6e,
        "<NewRemoteHost></NewRemoteHost>\r\n<NewExternalPort>%d</NewExternalPort>\r\n<NewProtocol>UDP</NewProtocol>\r\n",
        static_cast<uint>(m_gamePort));
    gen_upnp_command("GetSpecificPortMappingEntry", arguments);
    BD_LOG(LogType::Info, "info/", "bdnet/upnpdevice", "Querying UPnP device for existing mappings on port %u.",
        static_cast<uint>(m_gamePort));
}

void UPnPDevice::prepare_create_port_mapping_request()
{
    char client[24] = {};
    m_localConnectedAddr.to_string(client, 0x16);
    char arguments[0x19c];
    bd_snprintf(arguments, sizeof(arguments),
        "      <NewRemoteHost></NewRemoteHost>\r\n      <NewExternalPort>%d</NewExternalPort>\r\n      <NewProtocol>UDP</NewProtocol>\r\n"
        "      <NewInternalPort>%d</NewInternalPort>\r\n      <NewInternalClient>%s</NewInternalClient>\r\n      <NewEnabled>1</NewEnabled>\r\n"
        "      <NewPortMappingDescription>DemonwarePortMapping</NewPortMappingDescription>\r\n      <NewLeaseDuration>0</NewLeaseDuration>\r\n",
        static_cast<uint>(m_gamePort), static_cast<uint>(m_gamePort), client);
    gen_upnp_command("AddPortMapping", arguments);
}

void UPnPDevice::prepare_port_unmapping_request()
{
    char arguments[0x70];
    bd_snprintf(arguments, 0x6e,
        "<NewRemoteHost></NewRemoteHost>\r\n<NewExternalPort>%d</NewExternalPort>\r\n<NewProtocol>UDP</NewProtocol>\r\n",
        static_cast<uint>(m_gamePort));
    gen_upnp_command("DeletePortMapping", arguments);
}

void UPnPDevice::fail(const char* reason)
{
    BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "UPnP device failed: %s", reason);
    m_streamSocket.close();
    m_state = UPnPDeviceState::Failed;
}

bool UPnPDevice::begin_request(UPnPDeviceState next_state)
{
    m_streamSocket.close();
    if (!connect_to_device()) return false;
    m_state = next_state;
    return true;
}

// RECONSTRUCTED state machine (see the header): one step per call, forward only.
void UPnPDevice::pump()
{
    if (m_shutdownRequested)
    {
        m_streamSocket.close();
        m_state = UPnPDeviceState::ShuttingDown;
        m_shutdownRequested = false;
    }
    else if (static_cast<int>(m_state) > static_cast<int>(UPnPDeviceState::Failed))
    {
        BD_LOG(LogType::Warning, "warn/", "bdnet/upnpdevice", "Pumping Device in Unknown State");
        m_state = UPnPDeviceState::Failed;
        return;
    }

    bool sent = false;
    switch (m_state)
    {
    case UPnPDeviceState::Uninitialised:
    case UPnPDeviceState::Finished:
    case UPnPDeviceState::Failed:
        break;

    case UPnPDeviceState::Initialised:
        prepare_get_description_request();
        if (!begin_request(UPnPDeviceState::SendingDescriptionReq)) fail("cannot connect to the device");
        break;

    case UPnPDeviceState::SendingDescriptionReq:
        if (!pump_send_request(&sent)) fail("sending the description request");
        else if (sent) m_state = UPnPDeviceState::GettingDescription;
        break;

    case UPnPDeviceState::GettingDescription:
    {
        const bool alive = pump_receive();
        if (response_complete() || !alive)
        {
            m_streamSocket.close();
            if (m_bytesReceived != 0 && parse_description_response()) m_state = UPnPDeviceState::GotDescription;
            else fail("reading the description");
        }
        break;
    }

    case UPnPDeviceState::GotDescription:
        prepare_get_external_ip_request();
        if (!begin_request(UPnPDeviceState::SendingIpReq)) fail("cannot connect to the device");
        break;

    case UPnPDeviceState::SendingIpReq:
        if (!m_localConnectedAddr.is_valid() && m_streamSocket.is_connected()) set_local_connected_addr();
        if (!pump_send_request(&sent)) fail("sending the external address request");
        else if (sent) m_state = UPnPDeviceState::DiscoveringIp;
        break;

    case UPnPDeviceState::DiscoveringIp:
    {
        const bool alive = pump_receive();
        if (response_complete() || !alive)
        {
            m_streamSocket.close();
            if (m_bytesReceived != 0 && parse_get_external_ip_response()) m_state = UPnPDeviceState::DiscoveredIp;
            else fail("reading the external address");
        }
        break;
    }

    case UPnPDeviceState::DiscoveredIp:
        if (m_config.m_runMode == UPnPRunMode::ExternalIpOnly)
        {
            m_state = UPnPDeviceState::Finished;
            break;
        }
        prepare_get_mappings_request();
        if (!begin_request(UPnPDeviceState::SendingPortQueryReq)) fail("cannot connect to the device");
        break;

    case UPnPDeviceState::SendingPortQueryReq:
        if (!pump_send_request(&sent)) fail("sending the port mapping query");
        else if (sent) m_state = UPnPDeviceState::DiscoveringPortMapping;
        break;

    case UPnPDeviceState::DiscoveringPortMapping:
    {
        const bool alive = pump_receive();
        if (response_complete() || !alive)
        {
            m_streamSocket.close();
            bool exists = false;
            bool mine = false;
            if (m_bytesReceived != 0 && parse_get_mappings_response(&exists, &mine))
            {
                if (exists && mine)
                {
                    m_portStatus = UPnPPortStatus::Mapped; // already mapped by this machine: nothing to create
                    m_state = UPnPDeviceState::Finished;
                }
                else if (exists)
                {
                    m_portStatus = UPnPPortStatus::CollisionFound;
                    m_state = UPnPDeviceState::Finished;
                }
                else
                {
                    m_state = UPnPDeviceState::DiscoveredPortMapping;
                }
            }
            else
            {
                fail("reading the port mapping query");
            }
        }
        break;
    }

    case UPnPDeviceState::DiscoveredPortMapping:
        prepare_create_port_mapping_request();
        if (!begin_request(UPnPDeviceState::SendingMappingReq)) fail("cannot connect to the device");
        break;

    case UPnPDeviceState::SendingMappingReq:
        if (!pump_send_request(&sent)) fail("sending the port mapping request");
        else if (sent) m_state = UPnPDeviceState::MappingPort;
        break;

    case UPnPDeviceState::MappingPort:
    {
        const bool alive = pump_receive();
        if (response_complete() || !alive)
        {
            m_streamSocket.close();
            if (m_bytesReceived != 0 && confirm_http_success())
            {
                m_portStatus = UPnPPortStatus::Mapped;
                m_state = UPnPDeviceState::MappedPort;
            }
            else
            {
                m_portStatus = UPnPPortStatus::NotMapped;
                m_state = UPnPDeviceState::Finished;
            }
        }
        break;
    }

    case UPnPDeviceState::MappedPort:
        BD_LOG(LogType::Info, "info/", "bdnet/upnpdevice", "UPnP mapping confirmed.");
        m_state = UPnPDeviceState::Finished;
        break;

    case UPnPDeviceState::ShuttingDown:
        if (m_portStatus == UPnPPortStatus::Mapped)
        {
            prepare_port_unmapping_request();
            if (!begin_request(UPnPDeviceState::SendingUnmappingReq)) m_state = UPnPDeviceState::Finished;
        }
        else
        {
            m_state = UPnPDeviceState::Finished;
        }
        break;

    case UPnPDeviceState::SendingUnmappingReq:
        if (!pump_send_request(&sent)) m_state = UPnPDeviceState::Finished;
        else if (sent) m_state = UPnPDeviceState::UnmappingPort;
        break;

    case UPnPDeviceState::UnmappingPort:
    {
        const bool alive = pump_receive();
        if (response_complete() || !alive)
        {
            m_streamSocket.close();
            m_portStatus = UPnPPortStatus::NotMapped;
            m_state = UPnPDeviceState::UnmappedPort;
        }
        break;
    }

    case UPnPDeviceState::UnmappedPort:
        m_state = UPnPDeviceState::Finished;
        break;
    }
}
} // namespace online_demonware::bd
