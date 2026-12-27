// bdNATTravClient (chunk C3b): NAT traversal. Stage 1 sends a type-13 probe straight to every known address of the remote
// (its local addresses and its public address); stage 2 asks the first introducer (the NAT traversal server) to relay a type-10
// request that the target answers (types 10/11/12); stage 3 repeats stage 1. A reply (type 12) carrying a valid 10-byte
// HMAC-SHA1 truncation proves the sender saw our packet, and its source address is the traversed address.
// Packet types: 10 intro request (client -> server), 11 intro (server -> target), 12 reply, 13 direct probe, 14 keep alive.
//
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdNATTravClient.cpp (00953a40 ctor, 00953ad0 dtor, 00953410 acceptPacket,
// 00952d10 cancelConnect, 00953ee0 connect, 00951b40 connectionAllowed, 009519a0 doHMac, 009516e0 getFromCache, 00953d70 init,
// 00952930 isConnectInProgress, 009542a0 pump, 00952710 quit, 00952eb0 receiveFrom, 00951740 saveInCache, 00951df0 sendKeepAlive,
// 009534f0 sendStage1, 00951fa0 sendStage2, 009539c0 sendStage3, 009539d0 setupIntroducers).
//
// Keying (Docs/DemonwarePort.md section 7): the callback map is keyed by the remote CommonAddr hash (the recomp's folded getter
// `bdConnection::getStatus(remote)` is CommonAddr::m_hash), the traversal cache by the same hash.
// TODO(C3a): PacketInterceptor and ServiceBandwidthArbitrator come from src/bd/socket/{packet_interceptor,service_bandwidth_arbitrator}.hpp.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/socket/nat_trav_client_data.hpp"
#include "bd/socket/nat_trav_listener.hpp"
#include "bd/socket/nat_traversal_packet.hpp"
#include "bd/socket/packet_interceptor.hpp"

namespace online_demonware::bd
{
class ServiceBandwidthArbitrator;

// bdNATTravClientStatus.
enum class NATTravClientStatus : int
{
    Uninitialized = 0,
    Initialized = 1,
    Running = 2,
};

// NAT traversal packet types (first byte of the serialized bdNATTraversalPacket).
namespace nat_trav_packet_type
{
constexpr uchar kIntroRequest = 10;
constexpr uchar kIntro = 11;
constexpr uchar kReply = 12;
constexpr uchar kProbe = 13;
constexpr uchar kKeepAlive = 14;
} // namespace nat_trav_packet_type

class NATTravClient : public PacketInterceptor
{
public:
    static constexpr uint kSecretKeySize = 28;
    static constexpr uint kCacheSize = 50; // bdNATTravClient::m_cachedTraversals

    NATTravClient();
    // Reports a failed traversal to every pending listener (retail destructor).
    ~NATTravClient() override;

    bool init(Socket* socket, ServiceBandwidthArbitrator* band_arb, const Reference<CommonAddr>& local_common_addr);
    bool quit();
    bool setup_introducers(const Array<Addr>& introducers);

    // Starts (or joins) a traversal to `remote`. A cached success answers the listener at once. A second listener on a pending
    // traversal becomes the secondary listener; a third request is ignored (false).
    bool connect(const Reference<CommonAddr>& remote, NATTravListener* listener, bool throttle);
    void cancel_connect(const Reference<CommonAddr>& remote);
    bool is_connect_in_progress(const Reference<CommonAddr>& remote) const;

    // Resends timed-out stages, fails stalled traversals, sends the keep alive.
    void pump();

    // PacketInterceptor: packets of types 10..19 that deserialize as NATTraversalPacket of type 10..19.
    bool accept_packet(Socket* socket, const Addr& addr, void* data, uint size, uchar type) override;

    NATTravClientStatus get_status() const { return m_status; }
    void set_simulate_nat(bool simulate) { m_simulateNAT = simulate; }
    uint get_num_pending() const { return m_callbacks.size(); }

    // HMAC-SHA1 over (u32 identifier, serialized src, serialized dest) keyed by the 28 random bytes of this client; the first
    // 10 bytes go to `data`. RECOVERY FIX family of the recomp: the identifier is a 4-byte value appended as a whole.
    bool do_hmac(uint identifier, const Addr& src, const Addr& dest, uchar* data) const;

    // The 50 entry process wide ring buffer of successful traversals (remote hash -> real address), guarded by a mutex.
    static bool get_from_cache(uint remote_hash, Addr* real_addr);
    static void save_in_cache(uint remote_hash, const Addr& real_addr);
    static void clear_cache();

private:
    void receive_from(const Addr& addr, NATTraversalPacket& packet);
    bool send_keep_alive();
    bool send_stage1(NATTravClientData& data);
    bool send_stage2(NATTravClientData& data);
    bool send_stage3(NATTravClientData& data);
    bool connection_allowed(const Reference<CommonAddr>& local, const Reference<CommonAddr>& remote) const;
    bool send_packet(const Addr& destination, const void* data, uint size);
    bool take_callback(uint key, NATTravClientData* out);

    Socket* m_socket;
    ServiceBandwidthArbitrator* m_bandArb;
    Array<Addr> m_introducers;
    HashMap<uint, NATTravClientData> m_callbacks;
    Stopwatch m_keepAliveTimer;
    uchar m_secretKey[kSecretKeySize];
    NATTravClientStatus m_status;
    Reference<CommonAddr> m_localCommonAddr;
    bool m_simulateNAT;
};
} // namespace online_demonware::bd
