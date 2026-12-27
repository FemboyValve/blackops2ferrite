// bdUPnPDevice (chunk C3b): one UPnP internet gateway device (IGD). Talks plain HTTP/SOAP over a non-blocking TCP socket (Windows-native
// sockets through the C1 StreamSocket; nothing extra to install): fetch the device description, read the control URL and the connection
// service type (WANIPConnection / WANPPPConnection), query the external IP address, query then create (and on shutdown delete) the UDP
// port mapping of the game port.
//
// Recomp: Engine/Demonware/bdNet/bdNet_bdUPnPDevice.cpp (00946340 ctor, 00945d80 dtor, 00945e00 cleanup, 009461f0 confirmHttpSuccess,
// 00945f00 connectToDevice, 009467a0 extractControlURL, 00946930 extractExternalAddress, 00946ac0 extractMappingOwner, 009462c0
// extractServiceType, 00946210 extractTag, 00946670 extractURLBase, 00946540 genUPnPCommand, 00945ea0 getDeviceAddr, 00945ed0
// getExternalAddr, 00946400 init, 00946c70 parseDescriptionResponse, 00946d70 parseGetExternalIPResponse, 00946df0
// parseGetMappingsResponse, 00946bb0 prepareCreatePortMappingRequest, 00946610 prepareGetDescriptionRequest, 00946920
// prepareGetExternalIPRequest, 00946a40 prepareGetMappingsRequest, 00946c20 preparePortUnMappingRequest, 00946fa0 pump, 00946120
// pumpReceive, 00946040 pumpSendRequest, 00945f80 setLocalConnectedAddr, 00946000 setupReceive, 00946500 startShutdown).
//
// RECONSTRUCTED (not a transliteration): bdUPnPDevice::pump is a jump table over the 20 device states that the recomp's decompiler
// could not recover (PTR_LAB_0094755c), and the installed t6mp .text is SteamStub encrypted, so the per-state bodies are written here
// from the state names and the helper functions above (see pump()). Everything else follows the recomp bodies.
// Class tags of the XML: "<controlURL", "<NewExternalIPAddress", "<URLBase", "<NewInternalClient" (the string constants have no closing '>').
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/inet_addr.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/core/stream_socket.hpp"
#include "bd/net/upnp_config.hpp"

namespace online_demonware::bd
{
// bdUPnPDeviceState.
enum class UPnPDeviceState : int
{
    Uninitialised = 0,
    Initialised = 1,
    SendingDescriptionReq = 2,
    GettingDescription = 3,
    GotDescription = 4,
    SendingIpReq = 5,
    DiscoveringIp = 6,
    DiscoveredIp = 7,
    SendingPortQueryReq = 8,
    DiscoveringPortMapping = 9,
    DiscoveredPortMapping = 10,
    SendingMappingReq = 11,
    MappingPort = 12,
    MappedPort = 13,
    SendingUnmappingReq = 14,
    UnmappingPort = 15,
    UnmappedPort = 16,
    ShuttingDown = 17,
    Finished = 18,
    Failed = 19,
};

// bdUPnPDeviceShutdownType.
enum class UPnPDeviceShutdownType : int
{
    Elegant = 0,   // delete the port mapping first
    Immediate = 1, // just clean up
};

// bdUPnPPortStatus.
enum class UPnPPortStatus : int
{
    Unknown = 0,
    CollisionFound = 1,
    NotMapped = 2,
    Mapped = 3,
};

class UPnPDevice
{
public:
    static constexpr uint kRequestBufferSize = 2048;
    static constexpr uint kReadBufferSize = 6144;
    static constexpr uint kFetchLocationSize = 64;
    static constexpr uint kControlUrlSize = 128;

    UPnPDevice();
    ~UPnPDevice() = default;
    UPnPDevice(const UPnPDevice&) = delete;
    UPnPDevice& operator=(const UPnPDevice&) = delete;

    // Only valid in the Uninitialised state. `local_addrs` (not owned) are the local interface addresses used to recognise our own
    // mappings; `fetch_location` is the path of the device description on `device_address`.
    bool init(const UPnPConfig& config, const Array<InetAddr>* local_addrs, const Addr& device_address, const char* fetch_location,
        uint fetch_location_length, ushort port);
    void pump();
    // Elegant: delete our port mapping first. Immediate: clean up now.
    void start_shutdown(UPnPDeviceShutdownType type);
    void cleanup();

    UPnPDeviceState get_state() const { return m_state; }
    UPnPPortStatus get_port_status() const { return m_portStatus; }
    Addr get_device_addr() const { return m_deviceAddr; }
    // External (public) address of the gateway with the game port.
    Addr get_external_addr() const { return Addr(m_externalDeviceAddr, m_gamePort); }
    const char* get_control_url() const { return m_controlURL; }
    const char* get_request() const { return m_requestBuffer; }
    bool is_ip_connection() const { return m_isIp; }

    // --- parsing and request building (public so the unit tests can drive them with canned device responses) ---
    // Replaces the received response text.
    void load_response(const char* text);
    bool parse_description_response();
    bool parse_get_external_ip_response();
    bool parse_get_mappings_response(bool* mapping_exists, bool* mapping_is_mine);
    bool confirm_http_success() const;
    void prepare_get_description_request();
    void prepare_get_external_ip_request();
    void prepare_get_mappings_request();
    void prepare_create_port_mapping_request();
    void prepare_port_unmapping_request();
    void set_local_connected_addr_for_test(const InetAddr& addr) { m_localConnectedAddr = addr; }

private:
    bool connect_to_device();
    bool set_local_connected_addr();
    void setup_receive();
    bool pump_send_request(bool* is_complete);
    bool pump_receive();
    bool response_complete() const;
    void gen_upnp_command(const char* command, const char* arguments);
    bool extract_tag(const char* tag, const char* buffer, const char** value, uint* value_len) const;
    bool extract_url_base(const char** base_loc, uint* base_len);
    bool extract_service_type(bool* service_type) const;
    bool extract_control_url(const char** control_loc, uint* control_len);
    bool extract_external_address(InetAddr* external_address) const;
    static bool extract_mapping_owner(InetAddr* owner, const char* addr_loc, uint addr_len);
    // Opens a new connection to the device and starts sending `m_requestBuffer`; false when the connection cannot be started.
    bool begin_request(UPnPDeviceState next_state);
    void fail(const char* reason);

    UPnPDeviceState m_state;
    bool m_shutdownRequested;
    UPnPDeviceShutdownType m_shutdownType;
    UPnPPortStatus m_portStatus;
    Addr m_deviceAddr;
    const Array<InetAddr>* m_localAddrs;
    InetAddr m_localConnectedAddr;
    StreamSocket m_streamSocket;
    bool m_isIp;
    UPnPConfig m_config;
    ushort m_gamePort;
    InetAddr m_externalDeviceAddr;
    char m_requestBuffer[kRequestBufferSize];
    uint m_requestSize;
    char m_readBuffer[kReadBufferSize];
    uint m_bytesReceived;
    char m_fetchLocation[kFetchLocationSize];
    char m_controlURL[kControlUrlSize];
    Stopwatch m_connectTimer;
    Stopwatch m_responseTimer;
};
} // namespace online_demonware::bd
