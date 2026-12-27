#include "bd/socket/nat_type_discovery_client.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/socket/nat_type_discovery_packet.hpp"

namespace online_demonware::bd
{
NATTypeDiscoveryClient::NATTypeDiscoveryClient()
    : m_socket(nullptr), m_NATType(NATType::Unknown), m_state(NATTypeDiscoveryClientState::Uninitialized), m_resends(0)
{
}

NATType NATTypeDiscoveryClient::get_nat_type() const
{
    if (m_state == NATTypeDiscoveryClientState::Fini) return m_NATType;
    BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Can only return a meaningful result once NAT type detection is complete");
    return NATType::Unknown;
}

bool NATTypeDiscoveryClient::is_running() const
{
    return m_state == NATTypeDiscoveryClientState::RunTest1 || m_state == NATTypeDiscoveryClientState::RunTest2 ||
        m_state == NATTypeDiscoveryClientState::RunTest3;
}

bool NATTypeDiscoveryClient::init(Socket* socket, const Addr& server_addr, NATTypeDiscoveryConfig config)
{
    bool result = false;
    if (m_state != NATTypeDiscoveryClientState::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Cannot initialize already initialized class.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Must initialize NAT Discovery Client with a valid socket");
    }
    else
    {
        m_socket = socket;
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "NAT discovery client initialized");
        m_serverAddr1 = server_addr;
        m_config = config;
        m_config.sanity_check_config();
        result = true; // retail returns true even when the first send fails (the state becomes Error)
        if (send_for_test1())
        {
            m_state = NATTypeDiscoveryClientState::RunTest1;
            m_timer.start();
            return true;
        }
    }
    m_state = NATTypeDiscoveryClientState::Error;
    return result;
}

bool NATTypeDiscoveryClient::quit()
{
    if (m_state != NATTypeDiscoveryClientState::Uninitialized)
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "NAT discovery client quit");
        m_socket = nullptr;
        m_state = NATTypeDiscoveryClientState::Uninitialized;
        return true;
    }
    BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Cannot quit uninitialized class.");
    return false;
}

void NATTypeDiscoveryClient::pump(const Addr& from_addr, const uchar* data, int data_size)
{
    if (is_running())
    {
        // RECOVERY FIX: the by-value copy of fromAddr IS the argument of receiveReplies.
        receive_replies(from_addr, data, data_size);
        pump_active_test();
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "This class does not need to be pumped unless NAT type detection is running");
    }
}

void NATTypeDiscoveryClient::receive_replies(const Addr& from_addr, const uchar* data, int data_size)
{
    if (data_size <= 0) return;
    NATTypeDiscoveryPacketReply reply;
    uint end_offset = 0;
    if (reply.deserialize(data, static_cast<uint>(data_size), 0, &end_offset) && reply.get_type() == 0x15)
    {
        handle_response(from_addr, reply);
    }
}

void NATTypeDiscoveryClient::handle_response(const Addr& addr, const NATTypeDiscoveryPacketReply& reply)
{
    switch (m_state)
    {
    case NATTypeDiscoveryClientState::RunTest1:
        // RECOVERY FIX (folded getters): secondary server = reply secondary address, mapped address = reply mapped address.
        m_serverAddr2 = reply.m_secAddr;
        m_mappedAddr = reply.m_mappedAddr;
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Reply for test 1. Start test 2.");
        if (!send_for_test2())
        {
            m_state = NATTypeDiscoveryClientState::Error;
            return;
        }
        m_state = NATTypeDiscoveryClientState::RunTest2;
        m_resends = 0;
        break;

    case NATTypeDiscoveryClientState::RunTest2:
    {
        const bool same_ip = addr.get_address() == m_serverAddr2.get_address();
        const ushort server_port = m_serverAddr2.get_port();
        const ushort from_port = addr.get_port();
        if (same_ip)
        {
            if (from_port != server_port)
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Reply for test 2. Open NAT (or no NAT).");
                m_state = NATTypeDiscoveryClientState::Fini;
                m_NATType = NATType::Open;
                return;
            }
        }
        else
        {
            char received[24];
            char expected[24];
            addr.to_string(received, 0x16);
            m_serverAddr2.to_string(expected, 0x16);
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat",
                "Received test 2 response from unexpected address \n received from : %s \n expected from :%s ", received, expected);
        }
        if (from_port == server_port)
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Received test 2 response from primary port");
            return;
        }
        break;
    }

    case NATTypeDiscoveryClientState::RunTest3:
        if (m_mappedAddr == reply.m_mappedAddr)
        {
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Reply for test 3. Moderate NAT.");
            m_state = NATTypeDiscoveryClientState::Fini;
            m_NATType = NATType::Moderate;
            return;
        }
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Reply for test 3. Strict NAT.");
        m_state = NATTypeDiscoveryClientState::Fini;
        m_NATType = NATType::Strict;
        return;

    default:
        break;
    }
}

void NATTypeDiscoveryClient::pump_active_test()
{
    switch (m_state)
    {
    case NATTypeDiscoveryClientState::Uninitialized:
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Code logic error in NTDC pump");
        break;

    case NATTypeDiscoveryClientState::RunTest1:
        if (m_config.m_NtdcsSendTimeout < m_timer.get_elapsed_time_in_seconds())
        {
            const uchar resends = m_resends++;
            if (m_config.m_NtdcsMaxResends <= static_cast<uint>(resends))
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Test 1 failed. Not online.");
                m_state = NATTypeDiscoveryClientState::Error;
                return;
            }
            m_timer.start();
            if (!send_for_test1()) m_state = NATTypeDiscoveryClientState::Error;
        }
        break;

    case NATTypeDiscoveryClientState::RunTest2:
        if (m_config.m_NtdcsSendTimeout < m_timer.get_elapsed_time_in_seconds())
        {
            const uchar resends = m_resends++;
            if (m_config.m_NtdcsMaxResends <= static_cast<uint>(resends))
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Test 2 failed.");
                m_resends = 0;
                m_state = NATTypeDiscoveryClientState::RunTest3;
                return;
            }
            m_timer.start();
            if (!send_for_test2()) m_state = NATTypeDiscoveryClientState::Error;
        }
        break;

    case NATTypeDiscoveryClientState::RunTest3:
        if (m_config.m_NtdcsSendTimeout < m_timer.get_elapsed_time_in_seconds())
        {
            const uchar resends = m_resends++;
            if (m_config.m_NtdcsMaxResends <= static_cast<uint>(resends))
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Test 3 failed. Strict NAT.");
                m_NATType = NATType::Strict;
                m_state = NATTypeDiscoveryClientState::Fini;
                return;
            }
            m_timer.start();
            if (!send_for_test3()) m_state = NATTypeDiscoveryClientState::Error;
        }
        break;

    default:
        break;
    }
}

bool NATTypeDiscoveryClient::send_for_test1()
{
    const bool sent = send_nat_type_discovery_packet(NATTypeDiscoveryPacketRequest::SameAddr, m_serverAddr1);
    if (sent) BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Sent packet for NTDC test 1");
    return sent;
}

bool NATTypeDiscoveryClient::send_for_test2()
{
    const bool sent = send_nat_type_discovery_packet(NATTypeDiscoveryPacketRequest::DiffPortIp, m_serverAddr1);
    if (sent) BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Sent packet for NTDC test 2");
    return sent;
}

bool NATTypeDiscoveryClient::send_for_test3()
{
    const bool sent = send_nat_type_discovery_packet(NATTypeDiscoveryPacketRequest::DiffIp, m_serverAddr2);
    if (sent) BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Sent packet for NTDC test 3");
    return sent;
}

bool NATTypeDiscoveryClient::send_nat_type_discovery_packet(NATTypeDiscoveryPacketRequest request, const Addr& server_addr)
{
    NATTypeDiscoveryPacket packet(request);
    uchar data[0x508];
    uint size = 0;
    if (!packet.serialize(data, sizeof(data), 0, &size))
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to serialize NTDC packet.");
        return false;
    }
    const int sent = m_socket->send_to(server_addr, data, size);
    if (sent < 1)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to send NTDC packet");
        return false;
    }
    if (static_cast<uint>(sent) != size)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Sent packet length does not match packet length !");
        return false;
    }
    return true;
}
} // namespace online_demonware::bd
