// bdSocketRouter (recomp Engine/Demonware/bdSocket/bdSocket_bdSocketRouter.cpp; function addresses in socket_router.hpp).
//
// The recomp file is the most heavily reconstructed one of the socket layer: Ghidra lost the hidden-return reference temporaries and the
// by-value argument slots of nearly every function. The bodies below follow the recomp's RECOVERY FIX reconstructions (cacheSendTo,
// connect, getStatus, onNATAddrDiscovery(+Failed), processPacket, sendTo, tryDecryptPacket, tryToFindConnection); the reconstructed
// behaviour is covered by the structure comments next to each function. Unit tests for the parts that need no association are in
// tests/c3a_router_tests.cpp (the router itself needs the C2 association and the C3b clients to link).
#include "bd/socket/socket_router.hpp"

#include "bd/core/common_addr_info.hpp"
#include "bd/core/security_info.hpp"
#include "bd/dtls/dtls_cookie_ack.hpp"
#include "bd/dtls/dtls_cookie_echo.hpp"
#include "bd/dtls/dtls_error.hpp"
#include "bd/dtls/dtls_init.hpp"
#include "bd/dtls/dtls_init_ack.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <concepts>
#include <cstring>
#include <memory>
#include <vector>

namespace online_demonware::bd
{
namespace
{
// DTLS packet types (first byte of a datagram). Everything else goes to the interceptors.
constexpr uchar kDtlsInit = 1;
constexpr uchar kDtlsInitAck = 2;
constexpr uchar kDtlsCookieEcho = 3;
constexpr uchar kDtlsCookieAck = 4;
constexpr uchar kDtlsError = 5;
constexpr uchar kDtlsData = 6;

constexpr int kResultWouldBlock = -2; // bdSocketStatusCode::BD_NET_WOULD_BLOCK, also the "nothing received" value of receive_from

// The DTLS message classes of chunk C2 read the security id out differently (copy into an argument, or return a pointer / reference).
// This adapter takes whichever accessor the class provides.
template <class Message>
SecurityID read_security_id(Message& message)
{
    SecurityID id;
    if constexpr (requires { message.get_sec_id(&id); })
    {
        message.get_sec_id(&id);
    }
    else if constexpr (requires { message.get_sec_id(id); })
    {
        message.get_sec_id(id);
    }
    else if constexpr (requires { { message.get_sec_id() } -> std::convertible_to<const SecurityID&>; })
    {
        id = message.get_sec_id();
    }
    else
    {
        const uchar* bytes = message.get_sec_id();
        std::memcpy(id.ab, bytes, sizeof(id.ab));
    }
    return id;
}

template <class Message>
bool deserialize_message(Message& message, const void* data, uint size)
{
    uint offset = 0;
    return message.deserialize(data, size, 0, &offset);
}
} // namespace

SocketRouter::SocketRouter()
    : m_socket(nullptr), m_status(SocketRouterStatus::Uninitialized), m_sendtoBuffer(nullptr)
{
}

SocketRouter::~SocketRouter()
{
    // Retail order: ~bdSecurityKeyMap (clear: tells the listener about every key), then every association is deleted.
    m_keyStore.clear();
    delete_all_associations();
    m_endpointToAddrMap.clear();
}

void SocketRouter::delete_all_associations()
{
    // Retail: the deleting destructor of every association in the map, then the map is cleared.
    for (auto& entry : m_dtls) delete entry.second;
    m_dtls.clear();
}

bool SocketRouter::init(Socket* socket, const Reference<CommonAddr>& local_common_addr, const SocketRouterConfig& config)
{
    if (m_status != SocketRouterStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "init() called multiple times.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "A valid socket pointer is required by this class");
        return false;
    }
    if (local_common_addr.get() == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "A valid local common addr ref is required by this class");
        return false;
    }
    m_socket = socket;
    m_localCommonAddr = local_common_addr;
    bool ok = m_ECCKey.is_initialized() || m_ECCKey.init();
    if (ok) ok = m_natTrav.init(socket, &m_qosBandwidth, m_localCommonAddr);
    if (ok) ok = m_qosProber.init(socket, &m_natTrav, &m_qosBandwidth);
    if (!ok)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "Socket Router initialization failed.");
        m_status = SocketRouterStatus::Error;
        return false;
    }
    m_status = SocketRouterStatus::Initialized;
    register_interceptor(static_cast<PacketInterceptor*>(&m_natTrav));
    register_interceptor(static_cast<PacketInterceptor*>(&m_qosProber));
    // Retail 0094a7c8: the secondary listener subobject (onSecurityKeyRemove) is the key map's listener.
    m_keyStore.set_listener(this);
    if (config.m_simulateNAT)
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter",
            "Using NAT simulation. This will affect connectivity between clients, and should be used for testing purposes only!");
    m_config = config;
    m_config.sanity_check_config();
    return true;
}

bool SocketRouter::quit()
{
    if (m_status == SocketRouterStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "quit() called multiple times.");
        return false;
    }
    m_keyStore.clear(); // tells the listener (this router) about every key: associations created from them are dropped
    delete_all_associations();
    if (m_sendtoBuffer != nullptr) m_sendtoBuffer->clear_all();
    m_socket = nullptr;
    const bool nat_ok = m_natTrav.quit();
    const bool qos_ok = m_qosProber.quit();
    unregister_interceptor(static_cast<PacketInterceptor*>(&m_natTrav));
    unregister_interceptor(static_cast<PacketInterceptor*>(&m_qosProber));
    m_interceptors.clear();
    m_endpointToAddrMap.clear();
    m_keyStore.clear();
    m_config.reset();
    m_status = SocketRouterStatus::Uninitialized;
    return nat_ok && qos_ok;
}

void SocketRouter::pump()
{
    m_natTrav.pump();
    m_qosProber.pump();

    std::vector<Endpoint> lost;
    for (auto& entry : m_dtls)
    {
        DTLSAssociation* association = entry.second;
        association->pump();
        const DTLSAssociationStatus status = association->get_status();
        if (status == DTLSAssociationStatus::Idle)
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Invalid state!");
        }
        else if (status == DTLSAssociationStatus::Lost)
        {
            const Reference<AddrHandle> handle = association->get_addr_handle();
            char addr_text[0x16] = {};
            char sec_text[0x12] = {};
            if (handle.get() != nullptr) handle->get_real_addr().to_string(addr_text, sizeof(addr_text)); // RECOVERY FIX: a real Addr is formatted
            SecurityInfo::to_string(entry.first.get_security_id(), sec_text, sizeof(sec_text));
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "DTLS closed. Removing address %s on security ID %s.", addr_text, sec_text);
            lost.push_back(entry.first);
            if (handle.get() != nullptr)
            {
                handle->set_status(AddrHandleStatus::Unresolved);
                m_addrMap.unregister_addr(handle);
            }
            if (m_sendtoBuffer != nullptr) m_sendtoBuffer->clear_buffer(entry.first.get_hash());
        }
    }
    for (const Endpoint& endpoint : lost)
    {
        DTLSAssociation* association = nullptr;
        if (!m_dtls.get(endpoint, &association))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Couldn't find dlts connection in map.");
            break;
        }
        delete association; // retail: deleting destructor, then the map entry is removed
        m_dtls.remove(endpoint);
    }
}

bool SocketRouter::connect(const Reference<AddrHandle>& addr_handle)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot connect before class has been initialized");
        return false;
    }
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot connect using null addr handle ref");
        return false;
    }
    // RECOVERY FIX (retail): getCommonAddr's AddRef'd reference is kept for the whole function and released at the end.
    const Reference<CommonAddr> ca = addr_handle->get_common_addr();
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "\tConnecting to address.");
    char info[1024] = {};
    CommonAddrInfo::get_info(ca, info, sizeof(info));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "%s", info);
    char sec_text[0x12] = {};
    SecurityInfo::to_string(addr_handle->get_security_id(), sec_text, sizeof(sec_text));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Using security ID: %s", sec_text);
    if (!m_keyStore.contains(addr_handle->get_security_id()))
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Security ID is not registered. ");

    bool result = false;
    switch (addr_handle->get_status())
    {
    case AddrHandleStatus::NotConstructed:
    case AddrHandleStatus::NotResolved:
    case AddrHandleStatus::Error:
    case AddrHandleStatus::Unresolved:
    {
        const AddrHandleStatus status = addr_handle->get_status();
        if (status == AddrHandleStatus::Error)
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address resolution failed. Trying again.");
        else if (status == AddrHandleStatus::Unresolved)
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address has been unregistered. Starting again.");
        else
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address not resolved. Sending to NAT Trav.");

        const Endpoint endpoint(ca, addr_handle->get_security_id());
        // Retail bdHashMap::put fails when the key exists; the std map replaces, so the test is explicit.
        if (m_endpointToAddrMap.contains(endpoint))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Remote addr already exists in map");
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Cancelling existing NAT Trav if any....");
            m_natTrav.cancel_connect(ca);
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Removing addr from map .... and re-adding");
            m_endpointToAddrMap.remove(endpoint);
        }
        m_endpointToAddrMap.put(endpoint, addr_handle);
        result = m_natTrav.connect(ca, this, false);
        break;
    }
    case AddrHandleStatus::Resolved:
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address already resolved. Nothing to do.");
        break;
    }
    return result;
}

bool SocketRouter::disconnect(const Reference<AddrHandle>& addr_handle)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot disconnect unless class is initialized");
        return false;
    }
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot disconnect using null addr handle ref");
        return false;
    }
    std::vector<Endpoint> matching;
    for (auto& entry : m_dtls)
    {
        const Reference<AddrHandle> handle = entry.second->get_addr_handle();
        if (handle.get() != nullptr && *handle == *addr_handle) matching.push_back(entry.first);
    }
    for (const Endpoint& endpoint : matching)
    {
        DTLSAssociation* association = nullptr;
        if (m_dtls.get(endpoint, &association)) delete association;
        m_dtls.remove(endpoint);
    }
    if (matching.size() > 1)
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "More than one DTLS connection found for an addrHandle");
    if (m_sendtoBuffer != nullptr) m_sendtoBuffer->clear_buffer(addr_handle->get_endpoint().get_hash());
    return m_addrMap.unregister_addr(addr_handle);
}

DTLSAssociationStatus SocketRouter::get_status(const Reference<AddrHandle>& addr_handle)
{
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot get status of null addr handle ref");
        return DTLSAssociationStatus::Lost;
    }
    char text[0x16] = {};
    AddressMap::addr_to_string(addr_handle, text, sizeof(text));
    switch (addr_handle->get_status())
    {
    case AddrHandleStatus::NotConstructed:
        return DTLSAssociationStatus::Idle;
    case AddrHandleStatus::NotResolved:
        // RECOVERY FIX (retail 0x9495a0): the common address was dropped by the decompile, so isConnectInProgress was always false and
        // every pending connect read as Lost.
        return m_natTrav.is_connect_in_progress(addr_handle->get_common_addr()) ? DTLSAssociationStatus::Pending : DTLSAssociationStatus::Lost;
    case AddrHandleStatus::Error:
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address handle error. Socket lost. %s", text);
        return DTLSAssociationStatus::Lost;
    case AddrHandleStatus::Resolved:
    {
        // RECOVERY FIX (retail 0x9495a0): the endpoint is the handle's own (common address, security id).
        DTLSAssociation* association = nullptr;
        if (!m_dtls.get(addr_handle->get_endpoint(), &association))
        {
            BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "DTLS not found for %s", text);
            return DTLSAssociationStatus::Lost;
        }
        if (association == nullptr)
        {
            BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "Invalid state! %s", text);
            return DTLSAssociationStatus::Lost;
        }
        return association->get_status();
    }
    case AddrHandleStatus::Unresolved:
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address handle unresolved. Socket lost. %s", text);
        return DTLSAssociationStatus::Lost;
    }
    return DTLSAssociationStatus::Idle;
}

bool SocketRouter::cache_send_to(const Reference<AddrHandle>& addr_handle, const void* data, uint length)
{
    // RECOVERY FIX (retail 0x9497d0, reconstruction): no association yet -> buffer the packet while a NAT connect to the address is in
    // progress; association CONNECTED -> flush the buffered packets through it (the current packet is NOT cached: the caller sends it);
    // association PENDING -> buffer; anything else -> drop the buffer of the key. Without a buffer (retail default) nothing is cached.
    if (addr_handle.get() == nullptr) return false;
    DTLSAssociation* association = nullptr;
    m_dtls.get(addr_handle->get_endpoint(), &association);
    const uint key = addr_handle->get_endpoint().get_hash();
    bool cached = false;
    if (association == nullptr)
    {
        if (m_natTrav.is_connect_in_progress(addr_handle->get_common_addr()) && m_sendtoBuffer != nullptr)
            cached = m_sendtoBuffer->buffer_packet(key, data, length);
    }
    else if (m_sendtoBuffer != nullptr)
    {
        const DTLSAssociationStatus status = association->get_status();
        if (status == DTLSAssociationStatus::Connected)
            m_sendtoBuffer->flush_buffer(addr_handle->get_endpoint(), association, addr_handle->get_real_addr());
        else if (status == DTLSAssociationStatus::Pending)
            cached = m_sendtoBuffer->buffer_packet(key, data, length);
        else
            m_sendtoBuffer->clear_buffer(key);
    }
    return cached;
}

int SocketRouter::send_to(const Reference<AddrHandle>& addr_handle, const void* data, uint length)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot send data before class has been initialized");
        return -1;
    }
    if (addr_handle.get() == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot send data to null addr handle ref");
        return -1;
    }
    // RECOVERY FIX (retail 0x94ae80, reconstruction): the association is looked up by the handle's endpoint and sent to with the handle's
    // real address and security id (Ghidra dropped the hidden results and the arguments of the association call).
    const Addr real_addr = addr_handle->get_real_addr();
    const SecurityID sec_id = addr_handle->get_security_id();
    DTLSAssociation* association = nullptr;
    m_dtls.get(addr_handle->get_endpoint(), &association);
    if (cache_send_to(addr_handle, data, length)) return static_cast<int>(length);
    if (association == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "Not established! Call connect() first.");
        char info[1024] = {};
        CommonAddrInfo::get_brief_info(addr_handle->get_common_addr(), info, sizeof(info));
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "%s", info);
        return -1;
    }
    return association->send_to(real_addr, data, length, sec_id);
}

int SocketRouter::receive_from(Reference<AddrHandle>* addr_handle, void* data, uint size)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot receive data before class has been initialized");
        return kResultWouldBlock;
    }
    int bytes = kResultWouldBlock;
    bool receiving = true;
    Addr real_addr;
    uint reset_count = 0;
    do
    {
        bytes = m_socket->receive_from(&real_addr, data, size);
        if (bytes < 1)
        {
            if (bytes >= 0)
            {
                BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "socket receiveFrom returned 0 ");
                break;
            }
            process_error(real_addr, bytes, &reset_count, &receiving);
        }
        else
        {
            bytes = process_packet(addr_handle, real_addr, data, size, static_cast<uint>(bytes), &receiving);
        }
    } while (receiving);
    return bytes;
}

void SocketRouter::process_error(const Addr& real_addr, int value, uint* reset_count, bool* receiving)
{
    *receiving = false;
    switch (value)
    {
    case 0:
    case 1:
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "These cannot occur");
        return;
    case -13:
    case -12:
    case -11:
    case -10:
    case -9:
    case -8:
    case -7:
    case -4:
    case -3:
    case -1:
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Encountered error: %i while receiving from the socket router ", value);
        return;
    case -6:
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Couldn't receive message. Buffer too small?");
        return;
    case -5:
    {
        char text[100] = {};
        real_addr.to_string(text, sizeof(text));
        if (!m_config.m_ignoreConnectionReset)
            m_addrMap.unregister_real_addr(real_addr); // RECOVERY FIX: the by-value copy of the address is the argument
        else
            BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Connection reset packet received for %s. Ignoring.", text);
        const uint count = *reset_count;
        *reset_count = count + 1;
        if (count < m_config.m_maxConnectionResets)
        {
            *receiving = true;
            return;
        }
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Exiting receiveAll loop after receiving %u connection resets.", *reset_count);
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Last reset was received for addr %s ", text);
        return;
    }
    default: // -2 would block: the socket is drained
        return;
    }
}

DTLSAssociation* SocketRouter::create_association(const Addr& real_addr, const Reference<AddrHandle>& addr_handle)
{
    // RECOVERY FIX (retail 0x949950): the by-value reference arguments (local common address, address handle) are built here, not read
    // from unnamed outgoing stack slots.
    return new DTLSAssociation(m_socket, &m_keyStore, &m_ECCKey, real_addr, addr_handle, m_localCommonAddr, &m_addrMap,
        m_config.m_DTLSAssociationReceiveTimeout);
}

int SocketRouter::process_packet(Reference<AddrHandle>* addr_handle, const Addr& real_addr, void* data, uint size, uint bytes_transferred, bool* receiving)
{
    int value = static_cast<int>(bytes_transferred);
    const uchar type = *static_cast<const uchar*>(data);
    // Raw per-datagram log (the recomp's [dtlsrx]): the DTLS type and size of every packet the router processes, never the source address. A COOKIE_ACK is counted: a host that
    // answers the cookie echo from its persistent association sends a second one.
    static const char* const kTypeNames[] = {"?", "INIT", "INIT_ACK", "COOKIE_ECHO", "COOKIE_ACK", "ERROR", "DATA"};
    static uint s_cookieAcks = 0;
    if (type == kDtlsCookieAck) ++s_cookieAcks;
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "dtlsrx: %s (type %u), %u bytes, %u association(s)%s", type <= 6 ? kTypeNames[type] : "other", static_cast<unsigned>(type),
        static_cast<unsigned>(bytes_transferred), static_cast<unsigned>(m_dtls.size()), type == kDtlsCookieAck ? (s_cookieAcks == 1 ? ", cookie ack #1 since start" : ", another cookie ack (a persistent host association answers too)") : "");

    // Cases 1 (Init), 3 (CookieEcho) and 5 (Error): look for an existing association first; otherwise a temporary one processes the packet
    // and, if that leaves it connected, a persistent association is created, registered under its handle's endpoint and fed the packet again.
    const auto handle_new_connection = [&](const SecurityID& sec_id)
    {
        bool connected = false;
        if (!try_to_find_connection(data, &size, sec_id, real_addr, addr_handle, &value, true))
        {
            const std::unique_ptr<DTLSAssociation> temporary(create_association(real_addr, *addr_handle));
            value = temporary->receive_from(real_addr, data, static_cast<uint>(value), addr_handle, data, size);
            connected = temporary->get_status() == DTLSAssociationStatus::Connected;
        }
        if (!connected) return;
        DTLSAssociation* association = create_association(real_addr, *addr_handle);
        value = association->receive_from(real_addr, data, bytes_transferred, addr_handle, data, size);
        char text[0x16] = {};
        real_addr.to_string(text, sizeof(text));
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "New incoming DTLS connection from %s.", text);
        // RECOVERY FIX: the new association's endpoint is its address handle's endpoint (the decompile took the security id from a
        // stale register and dropped the common address).
        const Reference<AddrHandle> handle = association->get_addr_handle();
        const Endpoint endpoint = handle.get() != nullptr ? handle->get_endpoint() : Endpoint();
        // Retail bdHashMap::put fails when the key exists (the std map would replace).
        if (m_dtls.contains(endpoint))
        {
            char info[1024] = {};
            CommonAddrInfo::get_info(endpoint.get_common_addr(), info, sizeof(info));
            char sec_text[0x12] = {};
            SecurityInfo::to_string(endpoint.get_security_id(), sec_text, sizeof(sec_text));
            BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "New DTLS with secID %s NOT added to the list.", sec_text);
            BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "addrString %s", info);
            delete association;
        }
        else
        {
            m_dtls.put(endpoint, association);
        }
        if (value >= 0) *receiving = false;
    };

    switch (type)
    {
    case kDtlsInit:
    {
        DTLSInit message;
        if (deserialize_message(message, data, bytes_transferred)) handle_new_connection(read_security_id(message));
        break;
    }
    case kDtlsInitAck:
    {
        DTLSInitAck message;
        if (deserialize_message(message, data, bytes_transferred))
            try_decrypt_packet(data, &size, read_security_id(message), real_addr, addr_handle, &value, true);
        break;
    }
    case kDtlsCookieEcho:
    {
        DTLSCookieEcho message;
        if (deserialize_message(message, data, bytes_transferred)) handle_new_connection(read_security_id(message));
        break;
    }
    case kDtlsCookieAck:
    {
        DTLSCookieAck message;
        if (deserialize_message(message, data, bytes_transferred))
            try_decrypt_packet(data, &size, read_security_id(message), real_addr, addr_handle, &value, true);
        break;
    }
    case kDtlsError:
    {
        DTLSError message;
        if (deserialize_message(message, data, bytes_transferred)) handle_new_connection(read_security_id(message));
        break;
    }
    case kDtlsData:
    {
        const SecurityID unused; // retail passes a default security id; it is not compared (checkSecID = false)
        const bool decrypted = try_decrypt_packet(data, &size, unused, real_addr, addr_handle, &value, false);
        *receiving = !decrypted;
        break;
    }
    default:
        for (PacketInterceptor* interceptor : m_interceptors)
            if (interceptor->accept_packet(m_socket, real_addr, data, bytes_transferred, type)) break;
        break;
    }
    return value;
}

bool SocketRouter::try_decrypt_packet(void* data, uint* size, const SecurityID& sec_id, const Addr& real_addr, Reference<AddrHandle>* addr_handle,
    int* value, bool check_sec_id)
{
    bool address_matched = false;
    for (auto& entry : m_dtls)
    {
        DTLSAssociation* association = entry.second;
        if (association == nullptr) continue;
        const Reference<AddrHandle> handle = association->get_addr_handle(); // RECOVERY FIX: the AddRef'd temporary is held and released
        if (handle.get() == nullptr) continue;
        // RECOVERY FIX: the returned bdAddr is compared by value (the decompile dereferenced its IP word as a pointer).
        if (!(handle->get_real_addr() == real_addr)) continue;
        if (check_sec_id && !(entry.first.get_security_id() == sec_id)) continue;
        address_matched = true;
        const int result = association->receive_from(real_addr, data, static_cast<uint>(*value), addr_handle, data, *size);
        if (result < 0) continue;
        *value = result;
        return true;
    }
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "dtlsrx: no decrypted data came out of this packet (%s)", address_matched ? "an association with that address consumed it: a handshake packet (normal), or DATA that failed the key / vtag / sequence checks (see the warnings above)" : "no association has that real address");
    return false;
}

bool SocketRouter::try_to_find_connection(void* data, uint* size, const SecurityID& sec_id, const Addr& real_addr,
    Reference<AddrHandle>* addr_handle, int* value, bool check_sec_id)
{
    for (auto& entry : m_dtls)
    {
        DTLSAssociation* association = entry.second;
        if (association == nullptr) continue;
        const Reference<AddrHandle> handle = association->get_addr_handle();
        if (handle.get() == nullptr) continue;
        if (!(handle->get_real_addr() == real_addr)) continue;
        if (check_sec_id && !(entry.first.get_security_id() == sec_id)) continue;
        const int result = association->receive_from(real_addr, data, static_cast<uint>(*value), addr_handle, data, *size);
        // Unlike tryDecryptPacket a "would block" (-2) answer also counts as found: the association owns the handshake and consumed the packet.
        if (result >= 0 || result == kResultWouldBlock)
        {
            *value = result;
            return true;
        }
    }
    return false;
}

void SocketRouter::on_nat_addr_discovery(Reference<CommonAddr> remote, const Addr& real_addr)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "Cannot react to NAT addr discovery event before class has been initialized");
        return;
    }
    // RECOVERY FIX (retail 0x94b700, reconstruction): walk m_endpointToAddrMap; for every entry whose common address equals `remote`,
    // remove it, set the real address on its handle and open a DTLS association to it unless one already exists.
    std::vector<Endpoint> matching;
    for (auto& entry : m_endpointToAddrMap)
    {
        const Reference<CommonAddr> ca = entry.first.get_common_addr();
        if (ca.get() != nullptr && remote.get() != nullptr && *ca == *remote && entry.second.get() != nullptr) matching.push_back(entry.first);
    }
    bool found = false;
    for (const Endpoint& key : matching)
    {
        Reference<AddrHandle> handle;
        if (!m_endpointToAddrMap.get(key, &handle) || handle.get() == nullptr) continue;
        found = true;
        m_endpointToAddrMap.remove(key);
        handle->set_real_addr(real_addr);
        const Endpoint endpoint(handle->get_common_addr(), handle->get_security_id());
        if (m_dtls.contains(endpoint))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/bdSocketRouter", "already connected.");
            continue;
        }
        char text[0x16] = {};
        real_addr.to_string(text, sizeof(text));
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address lookup succeeded. Creating DTLS conn to %s.", text);
        DTLSAssociation* association = create_association(real_addr, handle);
        association->connect();
        m_dtls.put(endpoint, association);
    }
    if (!found)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "address lookup failed.");
        char info[1024] = {};
        CommonAddrInfo::get_brief_info(remote, info, sizeof(info));
        BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "%s", info);
    }
}

void SocketRouter::on_nat_addr_discovery_failed(Reference<CommonAddr> remote)
{
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "Address lookup failed from");
    char info[1024] = {};
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "NAT Discovery Failed - Local addr:");
    CommonAddrInfo::get_info(m_localCommonAddr, info, sizeof(info));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "%s", info);
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "NAT Discovery Failed - Remote addr:");
    CommonAddrInfo::get_info(remote, info, sizeof(info));
    BD_LOG(LogType::Info, "info/", "bdSocket/bdSocketRouter", "%s", info);

    std::vector<Endpoint> matching;
    for (auto& entry : m_endpointToAddrMap)
    {
        const Reference<CommonAddr> ca = entry.first.get_common_addr();
        if (ca.get() != nullptr && remote.get() != nullptr && *ca == *remote) matching.push_back(entry.first);
    }
    for (const Endpoint& key : matching)
    {
        Reference<AddrHandle> handle;
        m_endpointToAddrMap.get(key, &handle);
        if (m_sendtoBuffer != nullptr) m_sendtoBuffer->clear_buffer(key.get_hash());
        m_endpointToAddrMap.remove(key);
        if (handle.get() != nullptr && handle->get_status() == AddrHandleStatus::NotResolved) handle->set_status(AddrHandleStatus::Error);
    }
    if (matching.empty()) BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "address lookup failed.");
}

void SocketRouter::on_security_key_remove(const SecurityID& id)
{
    std::vector<Endpoint> matching;
    for (auto& entry : m_dtls)
        if (entry.second->get_local_security_id() == id) matching.push_back(entry.first);
    for (const Endpoint& endpoint : matching)
    {
        DTLSAssociation* association = nullptr;
        if (!m_dtls.get(endpoint, &association)) continue;
        const Reference<AddrHandle> handle = association->get_addr_handle();
        if (handle.get() != nullptr) handle->set_status(AddrHandleStatus::Unresolved);
        delete association;
        m_dtls.remove(endpoint);
        if (handle.get() != nullptr)
        {
            m_addrMap.unregister_addr(handle);
            if (m_sendtoBuffer != nullptr) m_sendtoBuffer->clear_buffer(handle->get_endpoint().get_hash());
        }
    }
}

void SocketRouter::register_interceptor(PacketInterceptor* interceptor)
{
    if (m_status != SocketRouterStatus::Initialized)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/bdSocketRouter", "Cannot register interceptors until this class is initialized");
        return;
    }
    m_interceptors.push_back(interceptor);
}

void SocketRouter::unregister_interceptor(PacketInterceptor* interceptor)
{
    // bdFastArray::removeAllKeepOrder: every entry equal to the interceptor is removed, the order of the others is kept.
    m_interceptors.erase(std::remove(m_interceptors.begin(), m_interceptors.end(), interceptor), m_interceptors.end());
}

bool SocketRouter::setup_introducers(const Array<Addr>& introducers)
{
    if (m_status != SocketRouterStatus::Initialized) return false;
    return m_natTrav.setup_introducers(introducers);
}
} // namespace online_demonware::bd
