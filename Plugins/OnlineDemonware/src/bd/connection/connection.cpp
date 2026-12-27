// bdConnection (recomp bdConnection_bdConnection.cpp: 009c81b0 ctor, 009c80b0 dtor, 009c8020 close, 009c8000 connect, 009c8010 disconnect,
// 009c8030 getAddress, 009c8060 setAddressHandle). Needs the complete AddrHandle of chunk C3a (Reference<AddrHandle> member).
#include "bd/connection/connection.hpp"

#include "bd/socket/addr_handle.hpp"

namespace online_demonware::bd
{
Connection::Connection() : m_maxTransmissionRate(0), m_status(ConnectionStatus::NotConnected) {}

Connection::~Connection() = default;

bool Connection::connect()
{
    m_status = ConnectionStatus::Connecting;
    return true;
}

void Connection::disconnect() { m_status = ConnectionStatus::Disconnecting; }

void Connection::close() { m_status = ConnectionStatus::Disconnected; }

void Connection::set_address_handle(const Reference<AddrHandle>& addr)
{
    if (&addr != &m_addrHandle) m_addrHandle = addr;
}

void Connection::add_listener(ConnectionListener* listener) { m_listeners.push_back(listener); }

void Connection::remove_listener(ConnectionListener* listener)
{
    for (uint index = 0; index < m_listeners.size(); ++index)
    {
        if (m_listeners[index] == listener)
        {
            m_listeners.remove_at(index);
            return;
        }
    }
}
} // namespace online_demonware::bd
