// bdIPDiscoveryClient (chunk C3b): asks the NAT traversal server for the client's public (mapped) address.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdIPDiscoveryClient.cpp (009507d0 ctor, 009505c0 dtor, 00950620 getPublicAddress,
// 00950850 init, 00950910 pump, 00950670 quit, 009506e0 sendIPDiscoveryPacket).
// RECOVERY FIX (kept): in pump the reply address is read from the deserialized reply's own m_addr member (retail 0095098f used a
// folded getter at reply + 4, which is the same field).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/socket/ip_discovery_config.hpp"

namespace online_demonware::bd
{
// bdIPDiscoveryClientStatus.
enum class IPDiscoveryClientStatus : int
{
    Uninitialized = 0,
    Running = 1,
    Success = 2,
    Fail = 3,
    Error = 4,
};

class IPDiscoveryClient
{
public:
    IPDiscoveryClient();
    ~IPDiscoveryClient();
    IPDiscoveryClient(const IPDiscoveryClient&) = delete;
    IPDiscoveryClient& operator=(const IPDiscoveryClient&) = delete;

    bool init(Socket* socket, const Addr& server, IPDiscoveryConfig config);
    // Feed every datagram received from `from_addr`; resends the request on timeout, gives up after the configured retries.
    void pump(const Addr& from_addr, const uchar* data, int data_size);
    void quit();

    IPDiscoveryClientStatus get_status() const { return m_status; }
    const Addr& get_public_address() const;

private:
    bool send_ip_discovery_packet();

    Socket* m_socket;
    Addr m_serverAddr;
    Addr m_publicAddr;
    Stopwatch m_timer;
    IPDiscoveryClientStatus m_status;
    IPDiscoveryConfig m_config;
    uint m_retries;
};
} // namespace online_demonware::bd
