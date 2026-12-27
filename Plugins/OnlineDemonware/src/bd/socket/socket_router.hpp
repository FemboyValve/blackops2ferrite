// bdSocketRouter (chunk C3a): the layer between the UDP socket and the connection layer. It owns one DTLS association per peer, routes
// every received datagram to the association it belongs to (or lets the NAT traversal / QoS interceptors consume it), resolves peers
// through the NAT traversal client and keeps the security keys the associations need.
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdSocketRouter.cpp (0094c000 ctor, 0094b410 dtor, 009497d0 cacheSendTo, 0094a830 connect,
// 0094aca0 disconnect, 00948600 getAddressMap, 00948630 getLocalCommonAddr, 009485d0 getQoSProber, 009495a0 getStatus, 0094a600 init,
// 0094b700 onNATAddrDiscovery, 0094bc50 onNATAddrDiscoveryFailed, 0094b260 onSecurityKeyRemove, 009483e0 processError,
// 00949950 processPacket, 0094c140 pump, 0094b5d0 quit, 0094b120 receiveFrom, 0094a260 registerInterceptor, 0094ae80 sendTo,
// 009485e0 setupIntroducers, 00948a50 tryDecryptPacket, 00948c80 tryToFindConnection, 0094b250 unregisterInterceptor).
//
// Layout decisions of the x64 port:
//  * The recomp's two vtable subobjects (bdNATTravListener at +0, bdSecurityKeyMapListener at +4) are two C++ base classes.
//  * The recomp's pointer-hashed maps are keyed by value: m_dtls and m_endpointToAddrMap use Endpoint::get_hash / Endpoint::operator==
//    (Docs/DemonwarePort.md section 7). Unlike retail's bdHashMap::put, the std-backed HashMap::put replaces; the router checks
//    contains() where retail relied on the "already present" result.
//  * The DTLS associations in m_dtls are owned raw pointers (retail calls the deleting destructor at every removal).
//  * The router stays a transliteration: no locking. The owner (dwNet) serializes calls under its lock.
//
// Interfaces used from other chunks (C2: bd/dtls/dtls_association.hpp; C3b: bd/socket/nat_trav_client.hpp, qos_probe.hpp):
//   DTLSAssociation(Socket*, SecurityKeyMap*, ECCKey*, const Addr& real_addr, const Reference<AddrHandle>&, const Reference<CommonAddr>& local,
//                   AddressMap*, float receive_timeout); connect(); pump(); get_status() -> DTLSAssociationStatus; get_addr_handle();
//                   get_local_security_id() -> const SecurityID&; send_to(const Addr&, const void*, uint, const SecurityID&) -> int;
//                   receive_from(const Addr&, void* data, uint bytes, Reference<AddrHandle>* handle, void* buffer, uint buffer_size) -> int.
//   NATTravClient (a PacketInterceptor): init(Socket*, ServiceBandwidthArbitrator*, Reference<CommonAddr>), pump(), quit(),
//                   connect(Reference<CommonAddr>, NATTravListener*, bool throttle), cancel_connect(Reference<CommonAddr>),
//                   is_connect_in_progress(Reference<CommonAddr>), setup_introducers(const Array<Addr>&).
//   QoSProbe (a PacketInterceptor): init(Socket*, NATTravClient*, ServiceBandwidthArbitrator*), pump(), quit().
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/ecc_key.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/types.hpp"
#include "bd/dtls/dtls_association.hpp"
#include "bd/socket/addr_handle.hpp"
#include "bd/socket/address_map.hpp"
#include "bd/socket/nat_trav_client.hpp"
#include "bd/socket/nat_trav_listener.hpp"
#include "bd/socket/packet_buffer.hpp"
#include "bd/socket/packet_interceptor.hpp"
#include "bd/socket/qos_probe.hpp"
#include "bd/socket/security_key_map.hpp"
#include "bd/socket/service_bandwidth_arbitrator.hpp"
#include "bd/socket/socket_router_config.hpp"

#include <vector>

namespace online_demonware::bd
{
// bdSocketRouterStatus.
enum class SocketRouterStatus : int
{
    Uninitialized = 0,
    Initialized = 1,
    Error = 2,
};

class SocketRouter : public NATTravListener, public SecurityKeyMapListener
{
public:
    SocketRouter();
    ~SocketRouter() override;
    SocketRouter(const SocketRouter&) = delete;
    SocketRouter& operator=(const SocketRouter&) = delete;

    // Needs a socket and a local common address; initializes the ECC key (once), the NAT traversal client and the QoS prober and registers
    // both as interceptors. False (status Error) when a step fails; false and a warning when called twice.
    bool init(Socket* socket, const Reference<CommonAddr>& local_common_addr, const SocketRouterConfig& config);
    // Drives the NAT traversal client, the QoS prober and every DTLS association; associations that reached Lost are removed.
    void pump();
    // Tears everything down and returns to Uninitialized. False when quit was called while Uninitialized or a sub client failed to quit.
    bool quit();

    // Starts resolving the handle's peer (NAT traversal) unless it is already resolved. True when a NAT traversal connect was started.
    bool connect(const Reference<AddrHandle>& addr_handle);
    // Drops the association of the handle and unregisters it from the address map.
    bool disconnect(const Reference<AddrHandle>& addr_handle);
    // The router's own status (retail vtable slot 8, called by dwRecvFrom).
    SocketRouterStatus get_router_status() const { return m_status; }
    // Status of the connection to the handle's peer (Idle for a handle that was never resolved, Lost for a null handle).
    DTLSAssociationStatus get_status(const Reference<AddrHandle>& addr_handle);
    // Encrypts and sends `length` bytes through the association of the handle. Returns the byte count, or a negative value on failure
    // (-1 = not initialized / null handle / no association, otherwise the association's result).
    int send_to(const Reference<AddrHandle>& addr_handle, const void* data, uint length);
    // Receives until one packet of application data was decrypted (returns its length, *addr_handle = the sender's handle) or the socket
    // has nothing more to read (-2 = would block; other negative values are socket errors; -2 as well when not initialized).
    int receive_from(Reference<AddrHandle>* addr_handle, void* data, uint size);

    void register_interceptor(PacketInterceptor* interceptor);
    void unregister_interceptor(PacketInterceptor* interceptor);
    bool setup_introducers(const Array<Addr>& introducers);

    AddressMap* get_address_map() { return &m_addrMap; }
    // The key store the DTLS associations look their keys up in (retail: a folded getter misnamed bdDTLSCookieEcho::getCa).
    SecurityKeyMap* get_security_key_map() { return &m_keyStore; }
    QoSProbe* get_qos_prober() { return &m_qosProber; }
    Reference<CommonAddr> get_local_common_addr() const { return m_localCommonAddr; }
    // Non-retail: installs the (not owned) buffer for packets sent before the DTLS association is connected. Retail never sets one.
    void set_send_to_buffer(PacketBuffer* buffer) { m_sendtoBuffer = buffer; }

    // bdNATTravListener.
    void on_nat_addr_discovery(Reference<CommonAddr> remote, const Addr& real_addr) override;
    void on_nat_addr_discovery_failed(Reference<CommonAddr> remote) override;
    // bdSecurityKeyMapListener: drops every association that was created with this local security id.
    void on_security_key_remove(const SecurityID& id) override;

    uint get_num_dtls_associations() const { return m_dtls.size(); }

private:
    using DTLSMap = HashMap<Endpoint, DTLSAssociation*, EndpointHashingClass>;
    using EndpointToAddrMap = HashMap<Endpoint, Reference<AddrHandle>, EndpointHashingClass>;

    bool cache_send_to(const Reference<AddrHandle>& addr_handle, const void* data, uint length);
    // Handles one received datagram; `*receiving` is cleared when the caller's receive loop should stop.
    int process_packet(Reference<AddrHandle>* addr_handle, const Addr& real_addr, void* data, uint size, uint bytes_transferred, bool* receiving);
    void process_error(const Addr& real_addr, int value, uint* reset_count, bool* receiving);
    bool try_decrypt_packet(void* data, uint* size, const SecurityID& sec_id, const Addr& real_addr, Reference<AddrHandle>* addr_handle, int* value,
        bool check_sec_id);
    bool try_to_find_connection(void* data, uint* size, const SecurityID& sec_id, const Addr& real_addr, Reference<AddrHandle>* addr_handle, int* value,
        bool check_sec_id);
    // Creates the temporary association the first packet of a handshake is processed with.
    DTLSAssociation* create_association(const Addr& real_addr, const Reference<AddrHandle>& addr_handle);
    void delete_all_associations();

    Socket* m_socket;
    std::vector<PacketInterceptor*> m_interceptors;
    SocketRouterStatus m_status;
    SocketRouterConfig m_config;
    Reference<CommonAddr> m_localCommonAddr;
    AddressMap m_addrMap;
    SecurityKeyMap m_keyStore;
    QoSProbe m_qosProber;
    NATTravClient m_natTrav;
    ECCKey m_ECCKey;
    ServiceBandwidthArbitrator m_qosBandwidth;
    DTLSMap m_dtls;
    PacketBuffer* m_sendtoBuffer;
    EndpointToAddrMap m_endpointToAddrMap;
};
} // namespace online_demonware::bd
