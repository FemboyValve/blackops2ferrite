// bdConnectionStore (recomp bdConnection_bdConnectionStore.cpp; addresses in connection_store.hpp).
//
// Recovered from the Ghidra output (provenance doc):
//  * the lost argument of startShutdown at its flushAll call site is IMMEDIATE (the elegant call from the shutting down state only logs
//    "Already shutting down; Shutdown call ignored.");
//  * receiveAll's result is the value of the LAST iteration (error cases clear it, -5 and -2 set it again), exactly like retail;
//  * `flush`: bdSocketRouter vtable +0x28 is sendTo(handle, data, length), +0x2c receiveFrom(&handle, data, size), +0x24 getStatus(handle),
//    +0x1c disconnect(handle), +0x10 pump().
// Non-recomp additions: connect(), get_connection() (the SDK's store API; the retail client reaches them through inlined callers).
#include "bd/connection/connection_store.hpp"

#include "bd/connection/loopback_connection.hpp"
#include "bd/connection/unicast_connection.hpp"
#include "bd/dtls/dtls_association.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/socket/addr_handle.hpp"
#include "bd/socket/address_map.hpp"
#include "bd/socket/socket_router.hpp"

namespace online_demonware::bd
{
ConnectionStore::ConnectionStore() : m_socket(nullptr), m_status(ConnectionStoreStatus::Uninitialized), m_addrMap(nullptr) {}

ConnectionStore::~ConnectionStore()
{
    m_connectionMap.clear();
    m_dispatcher.reset();
}

bool ConnectionStore::init(SocketRouter* socket, const ConnectionStoreConfig& config)
{
    if (m_status != ConnectionStoreStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "init() called multiple times.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdConnection/connectionstore", "A valid socket router pointer is required by this class");
        return false;
    }
    m_socket = socket;
    m_addrMap = socket->get_address_map();
    m_config.m_maxReceiveIterations = config.m_maxReceiveIterations;
    m_config.m_maxShutdownDuration = config.m_maxShutdownDuration;
    m_config.m_maxFlushIterations = config.m_maxFlushIterations;
    m_status = ConnectionStoreStatus::Initialized;
    return true;
}

void ConnectionStore::dispatch_all()
{
    // snapshot first: an interceptor may add or remove connections
    std::vector<Reference<Connection>> snapshot;
    for (auto& entry : m_connectionMap) snapshot.push_back(entry.second);
    for (const Reference<Connection>& connection : snapshot) m_dispatcher.process(connection);
}

uint ConnectionStore::flush(Connection* connection)
{
    uchar buffer[kMaxPacketSize];
    const uint size = connection->get_data_to_send(buffer, kMaxPacketSize);
    if (size == 0) return 0;
    const Reference<AddrHandle> handle = connection->get_address_handle();
    const int status = m_socket->send_to(handle, buffer, size);
    if (status < 0)
    {
        switch (status)
        {
        case static_cast<int>(SocketStatus::AddressInvalid):
            BD_LOG(LogType::Info, "info/", "bdConnection/connectionstore", "Invalid address. Closing connection.");
            connection->close();
            break;
        case static_cast<int>(SocketStatus::SubsystemError): BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "net subsystem error!"); break;
        case static_cast<int>(SocketStatus::WouldBlock): BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "would block."); break;
        case static_cast<int>(SocketStatus::Error): BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "unknown error."); break;
        default: break;
        }
    }
    return size;
}

bool ConnectionStore::flush_all()
{
    if (m_status != ConnectionStoreStatus::Initialized && m_status != ConnectionStoreStatus::ShuttingDown)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Cannot call flushAll unless class is initialized.");
        return false;
    }
    bool result = true;
    LinkedList<Reference<Connection>> to_disconnect;
    m_socket->pump();
    for (auto& entry : m_connectionMap)
    {
        const Reference<Connection> connection = entry.second;
        char text[0x16];
        const Reference<CommonAddr> address = connection->get_address();
        if (address.get() != nullptr && address->is_loopback())
        {
            if (LoopbackConnection* loopback = dynamic_cast<LoopbackConnection*>(connection.get())) loopback->update_status();
            if (connection->get_status() == ConnectionStatus::Disconnected) to_disconnect.push_back(connection);
        }
        else
        {
            const DTLSAssociationStatus router_status = m_socket->get_status(connection->get_address_handle());
            if (router_status == DTLSAssociationStatus::Idle)
            {
                AddressMap::addr_to_string(connection->get_address_handle(), text, sizeof(text));
                BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Socket router reports socket idle. Disconnecting %s.", text);
                to_disconnect.push_back(connection);
            }
            else if (router_status == DTLSAssociationStatus::Connected)
            {
                uint iterations = 0;
                if (m_config.m_maxFlushIterations != 0)
                {
                    do
                    {
                        if (flush(connection.get()) == 0) break;
                        ++iterations;
                    } while (iterations < m_config.m_maxFlushIterations);
                }
                if (connection->get_status() == ConnectionStatus::Disconnected)
                {
                    AddressMap::addr_to_string(connection->get_address_handle(), text, sizeof(text));
                    BD_LOG(LogType::Info, "info/", "bdConnection/connectionstore", "Connection state disconnected. Disconnecting %s.", text);
                    to_disconnect.push_back(connection);
                }
            }
            else if (router_status == DTLSAssociationStatus::Lost)
            {
                AddressMap::addr_to_string(connection->get_address_handle(), text, sizeof(text));
                BD_LOG(LogType::Info, "info/", "bdConnection/connectionstore", "Socket router reports socket lost. Disconnecting %s.", text);
                to_disconnect.push_back(connection);
            }
        }
    }
    while (to_disconnect.size() != 0)
    {
        const Reference<Connection> connection = to_disconnect.front();
        const Reference<AddrHandle> handle = connection->get_address_handle();
        char text[0x16];
        connection->close();
        const AddrHandleRefWrapper key(handle);
        if (!m_connectionMap.remove(key))
        {
            AddressMap::addr_to_string(handle, text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Failed to remove addr %s from connection map.", text);
            result = false;
        }
        if (!m_socket->disconnect(handle))
        {
            AddressMap::addr_to_string(handle, text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Failed to disconnect secure association for addr %s .", text);
            result = false;
        }
        to_disconnect.remove_at(to_disconnect.begin());
    }
    if (m_status == ConnectionStoreStatus::ShuttingDown &&
        (m_connectionMap.size() == 0 || m_config.m_maxShutdownDuration < m_shutdownTimer.get_elapsed_time_in_seconds()))
    {
        result = start_shutdown(ConnectionStoreShutdownType::Immediate);
    }
    return result;
}

bool ConnectionStore::receive_all()
{
    if (m_status != ConnectionStoreStatus::Initialized && m_status != ConnectionStoreStatus::ShuttingDown)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Cannot call receiveAll unless class is initialized.");
        return false;
    }
    bool result = true;
    uint iteration = 0;
    uchar buffer[kMaxPacketSize];
    bool more = false;
    do
    {
        Reference<AddrHandle> handle;
        const int size = m_socket->receive_from(&handle, buffer, kMaxPacketSize);
        more = size > 0;
        if (size < 0)
        {
            more = false;
            switch (size)
            {
            case -13:
            case -12:
            case -11:
            case -10:
            case -9:
            case -8:
            case -7:
            case -6:
            case -4:
            case -3:
            case -1:
                BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "Encountered error: %i while receiving from the socket router ", size);
                result = false;
                break;
            case -5: // connection reset by the remote: keep draining
                result = true;
                more = true;
                break;
            case -2: result = true; break; // would block: nothing left
            default: break;
            }
        }
        else if (handle.get() == nullptr)
        {
            BD_LOG(LogType::Error, "err/", "bdConnection/connectionstore",
                "Data & null addr handle ref received from socket route receiveFrom, ignoring.");
        }
        else
        {
            const AddrHandleRefWrapper key(handle);
            Reference<Connection> connection;
            bool handled = m_connectionMap.get(key, &connection) && connection.get() != nullptr && connection->receive(buffer, static_cast<uint>(size));
            if (handled)
            {
                // a connection whose handle never got a real address adopts the one the datagram came from
                const Reference<AddrHandle>& current = connection->get_address_handle();
                if (current.get() == nullptr || !current->get_real_addr().get_address().is_valid()) connection->set_address_handle(handle);
            }
            else if (m_status != ConnectionStoreStatus::ShuttingDown)
            {
                // Unknown peer (or a connection that refused the packet): process the datagram with a throw away connection first, so INIT does
                // not allocate state (the INIT_ACK carries the cookie) and only a valid COOKIE_ECHO creates the real connection.
                Reference<UnicastConnection> probe(new UnicastConnection(m_addrMap));
                probe->set_address_handle(handle);
                if (probe->receive(buffer, static_cast<uint>(size)))
                {
                    if (probe->get_status() == ConnectionStatus::Connected)
                    {
                        Reference<UnicastConnection> created(new UnicastConnection(m_addrMap));
                        created->set_address_handle(handle);
                        if (created->receive(buffer, static_cast<uint>(size)) && created->get_status() == ConnectionStatus::Connected)
                        {
                            if (m_connectionMap.put(key, Reference<Connection>(created.get())))
                            {
                                BD_LOG(LogType::Info, "info/", "bdConnection/connectionstore", "New incoming connection created.");
                            }
                        }
                    }
                    else
                    {
                        flush(probe.get());
                    }
                }
                else
                {
                    result = false;
                }
            }
        }
    } while (more && iteration++ < m_config.m_maxReceiveIterations);
    return result;
}

bool ConnectionStore::start_shutdown(ConnectionStoreShutdownType type)
{
    const char* message = nullptr;
    if (m_status == ConnectionStoreStatus::Uninitialized)
    {
        message = "Class is uninitialized, nothing for shutdown to do.";
    }
    else
    {
        if (type != ConnectionStoreShutdownType::Elegant)
        {
            if (type != ConnectionStoreShutdownType::Immediate) return false;
            std::vector<Reference<Connection>> connections;
            for (auto& entry : m_connectionMap) connections.push_back(entry.second);
            for (const Reference<Connection>& connection : connections)
            {
                connection->disconnect();
                connection->close();
            }
            m_connectionMap.clear();
            m_dispatcher.reset();
            m_socket = nullptr;
            m_status = ConnectionStoreStatus::Uninitialized;
            m_shutdownTimer.reset();
            m_addrMap = nullptr;
            m_config.reset();
            return true;
        }
        if (m_status == ConnectionStoreStatus::Initialized || m_status == ConnectionStoreStatus::Error)
        {
            std::vector<Reference<Connection>> connections;
            for (auto& entry : m_connectionMap) connections.push_back(entry.second);
            for (const Reference<Connection>& connection : connections) connection->disconnect();
            m_status = ConnectionStoreStatus::ShuttingDown;
            m_shutdownTimer.start();
            return true;
        }
        if (m_status != ConnectionStoreStatus::ShuttingDown) return false;
        message = "Already shutting down; Shutdown call ignored.";
    }
    BD_LOG(LogType::Warning, "warn/", "bdConnection/connectionstore", "%s", message);
    return false;
}

bool ConnectionStore::connect(const Reference<AddrHandle>& addr_handle, Reference<Connection>* connection)
{
    if (m_status != ConnectionStoreStatus::Initialized || addr_handle.get() == nullptr) return false;
    const AddrHandleRefWrapper key(addr_handle);
    Reference<Connection> existing;
    if (m_connectionMap.get(key, &existing) && existing.get() != nullptr)
    {
        if (connection != nullptr) *connection = existing;
        return true;
    }
    Reference<UnicastConnection> created(new UnicastConnection(m_addrMap));
    created->set_address_handle(addr_handle);
    created->set_address(addr_handle->get_endpoint().get_common_addr());
    if (!m_socket->connect(addr_handle) || !created->connect()) return false;
    m_connectionMap.put(key, Reference<Connection>(created.get()));
    if (connection != nullptr) *connection = Reference<Connection>(created.get());
    return true;
}

Reference<Connection> ConnectionStore::get_connection(const Reference<AddrHandle>& addr_handle)
{
    Reference<Connection> connection;
    const AddrHandleRefWrapper key(addr_handle);
    m_connectionMap.get(key, &connection);
    return connection;
}
} // namespace online_demonware::bd
