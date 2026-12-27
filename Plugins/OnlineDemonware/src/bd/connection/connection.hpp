// bdConnection + bdConnectionListener (chunk C2, recomp bdConnection_bdConnection.cpp: 009c81b0 ctor, 009c80b0 dtor, 009c8020 close,
// 009c8000 connect, 009c8010 disconnect, 009c8030 getAddress, 009c8060 setAddressHandle).
//
// The abstract connection of the connection store. Vtable of the retail class (kept as the virtual interface): +0 dtor, +4 receive(buffer, size),
// +8 send(message, reliable), +0xc getMessageToDispatch(&message), +0x10 getStatus, +0x14 connect, +0x18 disconnect, +0x1c close,
// +0x20 getDataToSend(buffer, size). The base class implements connect/disconnect/close as pure state changes.
#pragma once

#include "bd/connection/message.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class AddrHandle; // C3a (src/bd/socket/addr_handle.hpp)
class Connection;

// bdConnection::Status (the recomp calls the enum `Status`).
enum class ConnectionStatus : int
{
    NotConnected = 0,
    Connecting = 1,
    Connected = 2,
    Disconnecting = 3,
    Disconnected = 4,
};

// bdConnectionListener (vtable +4 onConnect, +8 onConnectFailed, +0xc onDisconnect, +0x10 onReconnect).
class ConnectionListener
{
public:
    virtual ~ConnectionListener() = default;
    virtual void on_connect(const Reference<Connection>& connection) { (void)connection; }
    virtual void on_connect_failed(const Reference<Connection>& connection) { (void)connection; }
    virtual void on_disconnect(const Reference<Connection>& connection) { (void)connection; }
    virtual void on_reconnect(const Reference<Connection>& connection) { (void)connection; }
};

class Connection : public Referencable
{
public:
    Connection();
    ~Connection() override;
    Connection(const Connection&) = delete;
    Connection& operator=(const Connection&) = delete;

    // Datagram in (a packet after the DTLS layer). True when it was processed.
    virtual bool receive(const uchar* buffer, uint size) = 0;
    virtual bool send(const Reference<Message>& message, bool reliable) = 0;
    // Pops the next message that arrived in order; false when none is pending.
    virtual bool get_message_to_dispatch(Reference<Message>* message) = 0;
    virtual ConnectionStatus get_status() const { return m_status; }
    virtual bool connect();
    virtual void disconnect();
    virtual void close();
    // Builds the next datagram to send into buffer; returns its size (0 = nothing to send).
    virtual uint get_data_to_send(uchar* buffer, uint size) = 0;

    Reference<CommonAddr> get_address() const { return m_addr; }
    // Not in the recomp (it assigns m_addr through bdAddressMap::addrToCommonAddr inside the handlers): lets the store seed an outgoing connection.
    void set_address(const Reference<CommonAddr>& addr) { m_addr = addr; }
    const Reference<AddrHandle>& get_address_handle() const { return m_addrHandle; }
    void set_address_handle(const Reference<AddrHandle>& addr);
    // Not in the recomp (listener registration is inlined in its callers): the array behind m_listeners.
    void add_listener(ConnectionListener* listener);
    void remove_listener(ConnectionListener* listener);
    uint get_max_transmission_rate() const { return m_maxTransmissionRate; }

protected:
    Reference<CommonAddr> m_addr;
    Reference<AddrHandle> m_addrHandle;
    FastArray<ConnectionListener*> m_listeners;
    uint m_maxTransmissionRate;
    ConnectionStatus m_status;
};
} // namespace online_demonware::bd
