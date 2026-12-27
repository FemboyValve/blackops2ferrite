// bdLoopbackConnection (chunk C2, recomp bdConnection_bdLoopbackConnection.cpp: 009cb2e0 updateStatus; every other member of the retail
// class was folded away by the compiler, so the queue behaviour below is reconstructed, not transliterated).
//
// The connection to the local node: send() queues the message for get_message_to_dispatch(); nothing goes on the wire. The connection
// store pumps update_status() in flushAll for connections whose common address is a loopback address.
#pragma once

#include "bd/connection/connection.hpp"

namespace online_demonware::bd
{
class LoopbackConnection : public Connection
{
public:
    LoopbackConnection() = default;
    explicit LoopbackConnection(const Reference<CommonAddr>& local_addr) { m_addr = local_addr; }
    ~LoopbackConnection() override = default;

    // Connecting -> listeners.onConnect, status Connected; Disconnecting -> listeners.onDisconnect, status Disconnected (009cb2e0).
    void update_status();

    bool receive(const uchar* buffer, uint size) override;
    bool send(const Reference<Message>& message, bool reliable) override;
    bool get_message_to_dispatch(Reference<Message>* message) override;
    uint get_data_to_send(uchar* buffer, uint size) override;

private:
    LinkedList<Reference<Message>> m_queue;
};
} // namespace online_demonware::bd
