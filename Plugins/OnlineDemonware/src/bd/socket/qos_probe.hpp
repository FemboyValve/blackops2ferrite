// bdQoSProbe (chunk C3b): measures the latency to session hosts and reads their QoS payload.
//   probe(addr, id, key, listener) -> NAT traversal to the host (m_probesResolving, keyed by the host CommonAddr hash)
//   -> onNATAddrDiscovery(real address) moves the entries to m_probesProbing under fresh probe ids
//   -> pump() sends a type-0x28 request (retail: up to 4 times, 0.9 s apart, bandwidth arbitrated), the host answers type 0x29
//   -> handleReply() reports onQoSProbeSuccess(latency, data) to the listener; too many retries or a failed traversal report
//   onQoSProbeFail. The host side (listen/setData/handleRequest) answers requests whose shrunk security id was registered with listen().
//
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdQoSProbe.cpp (00950270 ctor, 00950340 dtor, 0094f510 acceptPacket, 00950090 cancelProbes,
// 0094d900 disableListener, 0094f060 handleReply, 0094dca0 handleRequest, 0094e340 init, 0094e800 listen, 0094fd90 onNATAddrDiscovery,
// 0094fed0 onNATAddrDiscoveryFailed, 0094f940 probe(5 args), 0094fd50 probe(bdQoSRemoteAddr), 0094eb60 pump, 00950410 quit,
// 0094d8f0 setData, 0094de90 shrinkSecId, 0094d9c0 bdQoSProbeEntryWrapper).
//
// RECOVERY FIXES kept (each has a test in tests/c3b_nat_qos_tests.cpp):
//  * probe(): the queued entry is ONE real QoSProbeEntryWrapper (Ghidra split it into separate locals, so the queued copy had garbage
//    retries and pump never sent a request).
//  * handleReply(): the reply id, data pointer and data size come from the reply packet itself (folded getters of other classes).
//  * acceptPacket(): requests/replies are only taken when the prober is Initialized, for types 0x28..0x31, with the exact packet size
//    (retail 00A07D20); Ghidra bound the reply call to bdAuthService::handleReply.
//  * pump(): the failed entries are copied whole before onQoSProbeFail (the listener pointer was NULL when the 0x38-byte entry was split).
//  * keying: m_probesResolving is keyed by the remote CommonAddr hash (the recomp keyed it by the bdCommonAddr POINTER).
// TODO(C3a): PacketInterceptor and ServiceBandwidthArbitrator come from src/bd/socket/{packet_interceptor,service_bandwidth_arbitrator}.hpp.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"
#include "bd/core/socket.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/socket/nat_trav_client.hpp"
#include "bd/socket/nat_trav_listener.hpp"
#include "bd/socket/packet_interceptor.hpp"
#include "bd/socket/qos_probe_listener.hpp"
#include "bd/socket/qos_reply_packet.hpp"
#include "bd/socket/qos_request_packet.hpp"

namespace online_demonware::bd
{
class ServiceBandwidthArbitrator;

// bdQoSListenerState.
enum class QoSListenerState : int
{
    Off = 0,
    Disabled = 1,
    Enabled = 2,
};

// bdQoSProbeStatus.
enum class QoSProbeStatus : int
{
    Uninitialized = 0,
    Initialized = 1,
    Running = 2,
};

// bdQoSProbe::bdQoSProbeEntryWrapper: one queued/outstanding probe.
struct QoSProbeEntryWrapper
{
    Reference<CommonAddr> m_addr;
    SecurityID m_id;
    SecurityKey m_key;
    QoSProbeListener* m_listener = nullptr;
    Addr m_realAddr;
    uint m_retries = 0;
    Stopwatch m_lastTry; // reset (not started) until the first request is sent
};

class QoSProbe : public NATTravListener, public PacketInterceptor
{
public:
    static constexpr uint kMaxBandwidth = 0x4000;
    static constexpr uint kMaxRequests = 4;       // a probe is dropped when its retries reach this
    // bdQoSProbe::g_NATTraversalTrottling: whether probe NAT traversals go through the bandwidth arbitrator (default on).
    static bool g_NATTraversalTrottling;

    QoSProbe();
    ~QoSProbe() override;

    bool init(Socket* socket, NATTravClient* nat_trav, ServiceBandwidthArbitrator* band_arb);
    bool quit();
    void pump();

    // Client side.
    bool probe(const Reference<CommonAddr>& addr, const SecurityID& id, const SecurityKey& key, QoSProbeListener* listener);
    bool probe(const QoSRemoteAddr& addr, QoSProbeListener* listener);
    void cancel_probes();

    // Host side: answer requests that carry the shrunk `secid` with `data` (the QoS payload).
    bool listen(const SecurityID& secid, const uchar* data, uint data_size);
    bool set_data(const uchar* data, uint data_size);
    void disable_listener();

    // NATTravListener.
    void on_nat_addr_discovery(Reference<CommonAddr> remote, const Addr& real_addr) override;
    void on_nat_addr_discovery_failed(Reference<CommonAddr> remote) override;

    // PacketInterceptor.
    bool accept_packet(Socket* socket, const Addr& addr, void* data, uint size, uchar type) override;

    // The first four bytes of a security id (little endian); the id is shrunk to this on the wire. 0 on a short buffer.
    static uint shrink_sec_id(const SecurityID& id);

    QoSProbeStatus get_status() const { return m_status; }
    QoSListenerState get_listen_state() const { return m_listenState; }
    uint get_num_resolving() const { return m_probesResolving.size(); }
    uint get_num_probing() const { return m_probesProbing.size(); }
    const QoSProbeEntryWrapper* find_probing(uint probe_id) const;
    QoSReplyPacket& get_reply_data() { return m_replyData; }

    // Public so the unit tests can feed packets without a socket.
    bool handle_request(QoSRequestPacket& packet, const Addr& addr);
    bool handle_reply(QoSReplyPacket& packet, const Addr& addr);

private:
    uint m_maxBandwidth;
    Socket* m_socket;
    NATTravClient* m_natTrav;
    ServiceBandwidthArbitrator* m_bandArb;
    uint m_lastProbeId;
    Stopwatch m_probingTimer;
    FastArray<uint> m_secids;
    QoSReplyPacket m_replyData;
    QoSListenerState m_listenState;
    QoSProbeStatus m_status;
    HashMap<uint, Array<QoSProbeEntryWrapper>> m_probesResolving; // key: remote CommonAddr hash
    HashMap<uint, QoSProbeEntryWrapper> m_probesProbing;           // key: probe id
};
} // namespace online_demonware::bd
