// bdLoopbackConnection (recomp bdConnection_bdLoopbackConnection.cpp: 009cb2e0 updateStatus).
// RECOVERY FIX (recomp comment, retail 0x9CB2E6-0x9CB374): updateStatus reads bdConnection's own fields (m_status, the listener array, the
// reference count) and passes a by-value bdReference<bdConnection> to onConnect (vtable +4) / onDisconnect (+0xc).
#include "bd/connection/loopback_connection.hpp"

namespace online_demonware::bd
{
void LoopbackConnection::update_status()
{
    if (m_status == ConnectionStatus::Connecting)
    {
        for (uint index = 0; index < m_listeners.size(); ++index) m_listeners[index]->on_connect(Reference<Connection>(this));
        m_status = ConnectionStatus::Connected;
    }
    else if (m_status == ConnectionStatus::Disconnecting)
    {
        for (uint index = 0; index < m_listeners.size(); ++index) m_listeners[index]->on_disconnect(Reference<Connection>(this));
        m_status = ConnectionStatus::Disconnected;
    }
}

bool LoopbackConnection::receive(const uchar* buffer, uint size)
{
    (void)buffer;
    (void)size;
    return false;
}

bool LoopbackConnection::send(const Reference<Message>& message, bool reliable)
{
    (void)reliable;
    if (m_status != ConnectionStatus::Connected) return false;
    m_queue.push_back(message);
    return true;
}

bool LoopbackConnection::get_message_to_dispatch(Reference<Message>* message)
{
    if (m_queue.size() == 0) return false;
    *message = m_queue.front();
    m_queue.remove_at(m_queue.begin());
    return true;
}

uint LoopbackConnection::get_data_to_send(uchar* buffer, uint size)
{
    (void)buffer;
    (void)size;
    return 0;
}
} // namespace online_demonware::bd
