// bdConnectionStore (chunk C2, recomp bdConnection_bdConnectionStore.cpp: 009c7510 ctor, 009c75b0 dtor, 009c7c90 dispatchAll, 009c65c0 flush,
// 009c7670 flushAll, 009c6510 init, 009c6bc0 receiveAll, 009c72a0 startShutdown; bdHashMap<bdAddrHandleRefWrapper, bdReference<bdConnection>, ...>
// instance 009c7480 .. 009c6a40; 009c8390 reference_cast<bdLoopbackConnection, bdConnection>).
//
// Owns every connection of the node, keyed by the address handle of the peer. The bdNet pump drives it: receiveAll (datagrams in from the socket
// router, new incoming connections), dispatchAll (messages to the interceptors), flushAll (datagrams out, closing of dead connections).
// Dependencies on chunk C3a (headers written there): SocketRouter (pump, connect, disconnect, getStatus, sendTo, receiveFrom, getAddressMap),
// AddressMap, AddrHandle and AddrHandleRefWrapper (the map key: hash and equality come from the handle's endpoint).
#pragma once

#include "bd/connection/connection.hpp"
#include "bd/connection/connection_store_config.hpp"
#include "bd/connection/dispatcher.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/socket/addr_handle_ref_wrapper.hpp"

namespace online_demonware::bd
{
class AddressMap;
class SocketRouter;

// bdConnectionStoreStatus
enum class ConnectionStoreStatus : int
{
    Uninitialized = 0,
    Initialized = 1,
    ShuttingDown = 2,
    Error = 3,
};

// bdConnectionStoreShutdownType
enum class ConnectionStoreShutdownType : int
{
    Elegant = 0,
    Immediate = 1,
};

class ConnectionStore
{
public:
    static constexpr uint kMaxPacketSize = 0x508; // the datagram buffer of receiveAll / flush

    ConnectionStore();
    ~ConnectionStore();
    ConnectionStore(const ConnectionStore&) = delete;
    ConnectionStore& operator=(const ConnectionStore&) = delete;

    bool init(SocketRouter* socket, const ConnectionStoreConfig& config);
    // Drains the router (at most m_maxReceiveIterations datagrams per call); unknown peers create connections statelessly (INIT / COOKIE_ECHO).
    bool receive_all();
    void dispatch_all();
    // Flushes every connection to the router and closes the ones the router reports idle / lost or that disconnected.
    bool flush_all();
    // One datagram of one connection; returns its size (0 = nothing to send).
    uint flush(Connection* connection);
    // Elegant: disconnect everything and wait; Immediate: close everything and become Uninitialized.
    bool start_shutdown(ConnectionStoreShutdownType type = ConnectionStoreShutdownType::Elegant);

    ConnectionStoreStatus get_status() const { return m_status; }
    Dispatcher& get_dispatcher() { return m_dispatcher; }
    uint get_connection_count() const { return m_connectionMap.size(); }

    // Not in the recomp (the callers inline them): starts an outgoing connection to the peer behind the handle, or returns the existing one.
    bool connect(const Reference<AddrHandle>& addr_handle, Reference<Connection>* connection);
    Reference<Connection> get_connection(const Reference<AddrHandle>& addr_handle);

private:
    SocketRouter* m_socket;
    HashMap<AddrHandleRefWrapper, Reference<Connection>, AddrHandleRefWrapper> m_connectionMap;
    ConnectionStoreStatus m_status;
    Dispatcher m_dispatcher;
    Stopwatch m_shutdownTimer;
    AddressMap* m_addrMap;
    ConnectionStoreConfig m_config;
};
} // namespace online_demonware::bd
