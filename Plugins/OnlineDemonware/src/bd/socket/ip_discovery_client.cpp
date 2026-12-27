#include "bd/socket/ip_discovery_client.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/socket/ip_discovery_packet.hpp"
#include "bd/socket/ip_discovery_packet_reply.hpp"

namespace online_demonware::bd
{
IPDiscoveryClient::IPDiscoveryClient() : m_socket(nullptr), m_status(IPDiscoveryClientStatus::Uninitialized), m_retries(0) {}

IPDiscoveryClient::~IPDiscoveryClient()
{
    m_status = IPDiscoveryClientStatus::Uninitialized;
    m_socket = nullptr;
}

const Addr& IPDiscoveryClient::get_public_address() const
{
    if (m_status != IPDiscoveryClientStatus::Success)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat",
            "bdIPDiscoveryClient::getPublicAddress() called, but ip discovery was not successful (or not yet finished).");
    }
    return m_publicAddr;
}

bool IPDiscoveryClient::init(Socket* socket, const Addr& server, IPDiscoveryConfig config)
{
    if (m_status != IPDiscoveryClientStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "init() called multiple times.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "A valid socket pointer is required by this class");
        return false;
    }
    m_socket = socket;
    m_serverAddr = server;
    m_retries = 0;
    config.sanity_check_config();
    m_config = config;
    m_status = IPDiscoveryClientStatus::Running;
    return send_ip_discovery_packet();
}

void IPDiscoveryClient::pump(const Addr& from_addr, const uchar* data, int data_size)
{
    if (m_status == IPDiscoveryClientStatus::Running && data_size > 0)
    {
        IPDiscoveryPacketReply reply;
        uint end_offset = 0;
        if (from_addr == m_serverAddr && reply.deserialize(data, static_cast<uint>(data_size), 0, &end_offset))
        {
            m_publicAddr = reply.m_addr;
            m_status = IPDiscoveryClientStatus::Success;
            char address[100];
            m_publicAddr.to_string(address, sizeof(address));
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Public IP discovered: %s", address);
        }
    }

    if (m_status == IPDiscoveryClientStatus::Running)
    {
        const uint max_retries = m_config.m_retries;
        // Evaluation order is the retail one: the timeout test first, the retry counter only increments when it elapsed.
        const bool retry = m_config.m_requestTimeout < m_timer.get_elapsed_time_in_seconds() && m_retries++ < max_retries;
        if (retry)
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "IP Discovery failed. Retrying. (%u/%u)", m_retries, max_retries);
            send_ip_discovery_packet();
        }
        else if (max_retries <= m_retries)
        {
            BD_LOG(LogType::Error, "err/", "bdSocket/nat", "IP Discovery failed with %u retries, giving up. ", max_retries);
            m_status = IPDiscoveryClientStatus::Fail;
        }
    }
}

void IPDiscoveryClient::quit()
{
    m_socket = nullptr;
    m_serverAddr = Addr();
    m_publicAddr = Addr();
    m_timer.reset();
    m_status = IPDiscoveryClientStatus::Uninitialized;
    m_retries = 0;
}

bool IPDiscoveryClient::send_ip_discovery_packet()
{
    if (m_status != IPDiscoveryClientStatus::Running) return false;

    m_timer.start();
    IPDiscoveryPacket packet;
    uchar data[0x508];
    uint size = 0;
    if (!packet.serialize(data, sizeof(data), 0, &size))
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to serialize IP Discovery packet.");
    }
    else
    {
        const int sent = m_socket->send_to(m_serverAddr, data, size);
        if (sent > 0 && static_cast<uint>(sent) == size) return true;
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to send IP discovery packet.");
    }
    m_status = IPDiscoveryClientStatus::Error;
    return false;
}
} // namespace online_demonware::bd
