// bdUPnP (chunk C3b): UPnP port mapping client. Discovers an internet gateway device with SSDP (M-SEARCH to 239.255.255.250:1900 for
// WANIPConnection:1 and WANPPPConnection:1 over a UDP socket), hands the first suitable response to a UPnPDevice that reads the external
// IP address and maps the game port, and removes the mapping again on an elegant shutdown. Windows-native sockets only.
//
// Recomp: Engine/Demonware/bdNet/bdNet_bdUPnP.cpp (00944dd0 ctor, 00944e70 dtor, 009455d0 checkForDiscoveredDevices, 00944f10 cleanup,
// 00945340 extractDeviceInfo, 00944fd0 getExternalAddr, 00945020 getPortStatus, 00945490 handleDiscoveryResponse, 00945090 init,
// 00944ef0 isRunning, 00945670 pump, 00945040 setupDiscoverySocket, 00945230 startDiscovery, 009451e0 startShutdown).
// RECONSTRUCTED: bdUPnP::pump is a jump table over the 8 UPnP states that the recomp's decompiler could not recover (PTR_LAB_00945b78);
// pump() below is written from the state names and the helpers (see upnp_device.hpp for the device level counterpart). The recomp's
// m_cachedDevice (kept as m_cachedDevice) holds the first device that is NOT the configured gateway until the discovery timeout.
// Keying/layout: the 32-bit class layout (m_device/m_cachedDevice inline, 0x2128 bytes each) is not kept; the devices are heap objects.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/inet_addr.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/net/upnp_config.hpp"
#include "bd/net/upnp_device.hpp"

#include <memory>

namespace online_demonware::bd
{
// bdUPnPState.
enum class UPnPState : int
{
    Uninitialised = 0,
    Initialised = 1,
    DiscoveringDevices = 2,
    DiscoveredDevice = 3,
    ConfiguringDevice = 4,
    ShuttingDown = 5,
    Finished = 6,
    Failed = 7,
};

class UPnP
{
public:
    UPnP();
    ~UPnP() = default;
    UPnP(const UPnP&) = delete;
    UPnP& operator=(const UPnP&) = delete;

    // `local_addrs` (not owned, must outlive the class) are the local interface addresses. A disabled config succeeds and stays
    // Uninitialised. False when already initialised or when no local address is given.
    bool init(ushort port, const Array<InetAddr>* local_addrs, const UPnPConfig& config);
    void pump();
    bool is_running() const;
    // Elegant: remove our port mapping first (pump until is_running() is false). Immediate: clean up now.
    // The default (Elegant) is what bdNet::stop passes first; pass Immediate to force the shutdown.
    void start_shutdown(UPnPDeviceShutdownType type = UPnPDeviceShutdownType::Elegant);
    void cleanup();

    // The gateway's external address with the game port; false while not known.
    bool get_external_addr(Addr* external_addr) const;
    // The device's port status once the device finished, Unknown before.
    UPnPPortStatus get_port_status() const;
    UPnPState get_state() const { return m_state; }

    // Test hooks: feed one SSDP response without a socket.
    bool handle_discovery_response_for_test(const char* response, UPnPDevice* device);

private:
    bool setup_discovery_socket();
    bool start_discovery();
    bool check_for_discovered_devices(UPnPDevice* discovered_device);
    bool handle_discovery_response(UPnPDevice* discovered_device);
    bool extract_device_info(Addr* device_addr, const char** fetch_loc, uint* fetch_len) const;

    UPnPState m_state;
    ushort m_gamePort;
    const Array<InetAddr>* m_localAddrs;
    UPnPConfig m_config;
    Socket m_discoverySocket;
    char m_readBuffer[1025];
    uint m_bytesReceived;
    std::unique_ptr<UPnPDevice> m_device;
    std::unique_ptr<UPnPDevice> m_cachedDevice;
    Stopwatch m_discoveryTimer;
    uint m_numDiscoveryAttempts;
    bool m_shutdownRequested;
};
} // namespace online_demonware::bd
