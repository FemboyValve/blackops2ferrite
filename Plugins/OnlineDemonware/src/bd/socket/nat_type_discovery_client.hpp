// bdNATTypeDiscoveryClient (chunk C3b): the three-step NAT type test against the NAT traversal server.
//   test 1: request SameAddr to server 1; the reply carries our mapped address and the secondary server address.
//   test 2: request DiffPortIp to server 1; a reply from the secondary IP on a different port than the secondary port = Open.
//   test 3: request DiffIp to the secondary server; the same mapped address as in test 1 = Moderate, otherwise Strict
//           (no reply to test 2 falls through to test 3; no reply to test 3 = Strict).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTypeDiscoveryClient.cpp (00950d40 ctor, 00950ab0 dtor, 00950bb0 getNATType,
// 00950e80 handleResponse, 00951390 init, 00950b90 isRunning, 00951480 pump, 009511c0 pumpActiveTest, 00950b20 quit,
// 00951110 receiveReplies, 00950dc0/00950e00/00950e40 sendForTest1/2/3, 00950bf0 sendNATTypeDiscoveryPacket).
// RECOVERY FIX (kept): pump passes the by-value fromAddr copy on to receiveReplies. In handleResponse, Ghidra's folded getters
// (bdConnection::getAddressHandle / bdSequenceNumberStore::getLastSequenceNumber applied to the reply) are the reply's secondary
// address (+0x0c) and mapped address (+0x04) in the 32-bit layout.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/core/types.hpp"
#include "bd/socket/nat_type_discovery_config.hpp"
#include "bd/socket/nat_type_discovery_packet.hpp"
#include "bd/socket/nat_type_discovery_packet_reply.hpp"

namespace online_demonware::bd
{
// bdNATTypeDiscoveryClientState.
enum class NATTypeDiscoveryClientState : int
{
    Uninitialized = 0,
    RunTest1 = 1,
    RunTest2 = 2,
    RunTest3 = 3,
    Fini = 4,
    Error = 5,
};

class NATTypeDiscoveryClient
{
public:
    NATTypeDiscoveryClient();
    ~NATTypeDiscoveryClient() = default;
    NATTypeDiscoveryClient(const NATTypeDiscoveryClient&) = delete;
    NATTypeDiscoveryClient& operator=(const NATTypeDiscoveryClient&) = delete;

    bool init(Socket* socket, const Addr& server_addr, NATTypeDiscoveryConfig config);
    bool quit();
    // Only meaningful once get_state() is Fini (otherwise logs a warning and returns Unknown).
    NATType get_nat_type() const;
    bool is_running() const;
    NATTypeDiscoveryClientState get_state() const { return m_state; }
    void pump(const Addr& from_addr, const uchar* data, int data_size);

private:
    void receive_replies(const Addr& from_addr, const uchar* data, int data_size);
    void handle_response(const Addr& addr, const NATTypeDiscoveryPacketReply& reply);
    void pump_active_test();
    bool send_for_test1();
    bool send_for_test2();
    bool send_for_test3();
    bool send_nat_type_discovery_packet(NATTypeDiscoveryPacketRequest request, const Addr& server_addr);

    Socket* m_socket;
    Addr m_serverAddr1;
    Addr m_serverAddr2;
    Addr m_mappedAddr;
    NATType m_NATType;
    NATTypeDiscoveryClientState m_state;
    uchar m_resends;
    Stopwatch m_timer;
    NATTypeDiscoveryConfig m_config;
};
} // namespace online_demonware::bd
