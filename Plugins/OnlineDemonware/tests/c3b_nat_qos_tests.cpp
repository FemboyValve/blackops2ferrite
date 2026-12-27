// Standalone checks of chunk C3b (NAT traversal, NAT type discovery, IP discovery, QoS probes, UPnP, dwQoS); no engine, no internet.
// The probe/traversal state machines run over UDP sockets on 127.0.0.1 (skipped when sockets cannot be created); the UPnP device is
// driven with canned gateway responses. Build and run with tests/run_tests.ps1 / run_tests.sh (target c3b_nat_qos). Exit code 0 = passed.
// Crypto dependent checks (HMAC of the NAT traversal packets, CommonAddr hashes) are reported as SKIP without libtomcrypt.
// Every RECOVERY FIX of the recomp classes of this chunk has a check here (named in the label).
#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/core.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/socket.hpp"
#include "bd/dw/dw_qos.hpp"
#include "bd/net/upnp.hpp"
#include "bd/net/upnp_config.hpp"
#include "bd/net/upnp_device.hpp"
#include "bd/platform/platform_timing_win32.hpp"
#include "bd/socket/ip_discovery_client.hpp"
#include "bd/socket/ip_discovery_packet.hpp"
#include "bd/socket/ip_discovery_packet_reply.hpp"
#include "bd/socket/nat_trav_client.hpp"
#include "bd/socket/nat_traversal_packet.hpp"
#include "bd/socket/nat_type_discovery_client.hpp"
#include "bd/socket/nat_type_discovery_packet.hpp"
#include "bd/socket/nat_type_discovery_packet_reply.hpp"
#include "bd/socket/qos_payload.hpp"
#include "bd/socket/qos_probe.hpp"
#include "bd/socket/qos_reply_packet.hpp"
#include "bd/socket/qos_request_packet.hpp"
#include "bd/socket/service_bandwidth_arbitrator.hpp"

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <initializer_list>
#include <string>

using namespace online_demonware::bd;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

bool bytes_equal(const uchar* actual, std::initializer_list<int> expected)
{
    uint i = 0;
    for (const int value : expected)
    {
        if (actual[i++] != static_cast<uchar>(value)) return false;
    }
    return true;
}

// ---- loopback helpers -------------------------------------------------------------------------------------------------------------

struct Loopback
{
    Socket socket;
    Addr addr;
    bool ok = false;
};

// Creates a non-blocking UDP socket bound to 127.0.0.1 on the first free port from `first_port`.
bool open_loopback(Loopback* loopback, ushort first_port)
{
    if (!loopback->socket.create(false, false)) return false;
    for (ushort port = first_port; port < first_port + 200; ++port)
    {
        const Addr candidate(InetAddr("127.0.0.1"), port);
        if (loopback->socket.bind(candidate) == SocketStatus::Success)
        {
            loopback->addr = candidate;
            loopback->ok = true;
            return true;
        }
    }
    return false;
}

// Waits (up to ~400 ms) for one datagram.
int receive_wait(Socket& socket, Addr* from, uchar* data, uint size)
{
    for (int i = 0; i < 400; ++i)
    {
        const int received = socket.receive_from(from, data, size);
        if (received > 0) return received;
        PlatformTiming::sleep(1);
    }
    return 0;
}

// ---- wire formats -----------------------------------------------------------------------------------------------------------------

void test_nat_type_discovery_packets()
{
    NATTypeDiscoveryPacket request(NATTypeDiscoveryPacketRequest::DiffPortIp);
    uchar buffer[16] = {};
    uint size = 0;
    check(request.serialize(buffer, sizeof(buffer), 0, &size) && size == 4 && bytes_equal(buffer, {0x14, 0x02, 0x00, 0x03}),
        "NAT type discovery request: type 0x14, version 2, request byte");

    // Version 2 reply: type, version, mapped (6), secondary (6).
    const Addr mapped(InetAddr("203.0.113.5"), 4000);
    const Addr secondary(InetAddr("198.51.100.7"), 3074);
    uchar reply_bytes[32] = {0x15, 0x02, 0x00};
    uint offset = 3;
    mapped.serialize(reply_bytes, sizeof(reply_bytes), offset, &offset);
    secondary.serialize(reply_bytes, sizeof(reply_bytes), offset, &offset);
    NATTypeDiscoveryPacketReply reply;
    uint end = 0;
    check(reply.deserialize(reply_bytes, offset, 0, &end) && end == 15 && reply.get_type() == 0x15 && reply.m_mappedAddr == mapped &&
            reply.m_secAddr == secondary,
        "NAT type discovery reply v2 deserializes both addresses");

    // Version 1 reply: one pad byte before the version, two bytes between the addresses.
    uchar v1[32] = {0x15, 0x00, 0x01, 0x00};
    offset = 4;
    mapped.serialize(v1, sizeof(v1), offset, &offset);
    v1[offset++] = 0;
    v1[offset++] = 0;
    secondary.serialize(v1, sizeof(v1), offset, &offset);
    NATTypeDiscoveryPacketReply old_reply;
    check(old_reply.deserialize(v1, offset, 0, &end) && old_reply.m_protocolVersion == 1 && old_reply.m_mappedAddr == mapped &&
            old_reply.m_secAddr == secondary,
        "NAT type discovery reply v1 layout");

    uchar bad_type[16] = {0x40, 0x02, 0x00};
    NATTypeDiscoveryPacketReply rejected;
    check(!rejected.deserialize(bad_type, sizeof(bad_type), 0, &end) && end == 0, "NAT type discovery reply rejects types outside 0x14..0x1d");
}

void test_ip_discovery_packets()
{
    IPDiscoveryPacket request;
    uchar buffer[8] = {};
    uint size = 0;
    check(request.serialize(buffer, sizeof(buffer), 0, &size) && size == 3 && bytes_equal(buffer, {0x1e, 0x02, 0x00}), "IP discovery request: 0x1e, version 2");

    const Addr pub(InetAddr("198.51.100.20"), 5555);
    uchar reply_bytes[16] = {0x1f, 0x02, 0x00};
    uint offset = 3;
    pub.serialize(reply_bytes, sizeof(reply_bytes), offset, &offset);
    IPDiscoveryPacketReply reply;
    uint end = 0;
    check(reply.deserialize(reply_bytes, offset, 0, &end) && reply.m_addr == pub && end == 9, "IP discovery reply v2");

    uchar v1[16] = {0x1f, 0x00, 0x01, 0x00};
    offset = 4;
    pub.serialize(v1, sizeof(v1), offset, &offset);
    v1[offset++] = 0;
    v1[offset++] = 0;
    IPDiscoveryPacketReply old_reply;
    check(old_reply.deserialize(v1, offset, 0, &end) && old_reply.m_addr == pub && old_reply.m_protocolVersion == 1 && end == offset, "IP discovery reply v1");
}

void test_nat_traversal_packet()
{
    const Addr src(InetAddr("10.0.0.1"), 3074);
    const Addr dest(InetAddr("10.0.0.2"), 3075);
    NATTraversalPacket packet(13, 0xA1B2C3D4u, src, dest);
    const uchar hmac[10] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10};
    packet.set_hmac(hmac, 10);
    uchar buffer[64] = {};
    uint size = 0;
    check(packet.serialize(buffer, sizeof(buffer), 0, &size) && size == 29 && packet.get_size() == 29, "NAT traversal packet is 29 bytes");
    check(bytes_equal(buffer, {13, 2, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 0xD4, 0xC3, 0xB2, 0xA1}), "NAT traversal packet: type, version, hmac, ident");
    NATTraversalPacket parsed;
    uint end = 0;
    check(parsed.deserialize(buffer, size, 0, &end) && end == size && parsed.get_type() == 13 && parsed.get_ident() == 0xA1B2C3D4u &&
            parsed.get_addr_src() == src && parsed.get_addr_dest() == dest && std::memcmp(parsed.get_hmac(), hmac, 10) == 0,
        "NAT traversal packet round trip");
    buffer[1] = 1; // version 1 packets are not accepted
    NATTraversalPacket old_version;
    check(!old_version.deserialize(buffer, size, 0, &end) && end == 0, "NAT traversal packet version < 2 rejected");
}

void test_qos_request_packet()
{
    // RECOVERY FIX (bdQoSRequestPacket serialize/deserialize): the 8-byte timestamp is one value on the wire.
    QoSRequestPacket request(0xA1B2C3D4u, 0x01020304u);
    request.m_timestamp = 0x1122334455667788ull;
    uchar buffer[32] = {};
    uint size = 0;
    check(request.serialize(buffer, sizeof(buffer), 0, &size) && size == 17 && size == QoSRequestPacket::kSerializedSize, "QoS request is 17 bytes");
    check(bytes_equal(buffer, {0x28, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x04, 0x03, 0x02, 0x01, 0xD4, 0xC3, 0xB2, 0xA1}),
        "QoS request layout: type, u64 timestamp, u32 id, u32 secid (RECOVERY FIX: 8-byte timestamp)");
    QoSRequestPacket parsed;
    uint end = 0;
    check(parsed.deserialize(buffer, size, 0, &end) && end == 17 && parsed.m_type == 0x28 && parsed.get_timestamp() == 0x1122334455667788ull &&
            parsed.get_id() == 0x01020304u && parsed.get_secid() == 0xA1B2C3D4u,
        "QoS request round trip keeps the full 64-bit timestamp");
    check(!parsed.deserialize(buffer, 16, 0, &end) && end == 0, "QoS request: short buffer fails");

    QoSRequestPacket stamped(1, 2);
    check(stamped.m_type == 0x28 && stamped.get_timestamp() != 0, "QoS request constructor stamps the hi-res clock");
}

void test_qos_reply_packet()
{
    // RECOVERY FIX (bdQoSReplyPacket serialize/deserialize): contiguous 8-byte timestamp.
    QoSReplyPacket reply;
    reply.set_id(0x01020304u);
    reply.set_timestamp(0x1122334455667788ull);
    const uchar payload[4] = {0xDE, 0xAD, 0xBE, 0xEF};
    check(reply.set_data(payload, 4), "QoS reply set_data");
    check(reply.get_header_size() == 18 && reply.get_serialized_size() == 22, "QoS reply: 18 byte header + data");
    uchar buffer[64] = {};
    uint size = 0;
    check(reply.serialize(buffer, sizeof(buffer), 0, &size) && size == 22, "QoS reply serializes");
    check(bytes_equal(buffer, {0x29, 0x04, 0x03, 0x02, 0x01, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x01, 0x04, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE, 0xEF}),
        "QoS reply layout: type, u32 id, u64 timestamp, u8 enabled, u32 size, data (RECOVERY FIX: 8-byte timestamp)");
    QoSReplyPacket parsed;
    uint end = 0;
    check(parsed.deserialize(buffer, size, 0, &end) && end == size && parsed.get_id() == 0x01020304u &&
            parsed.get_timestamp() == 0x1122334455667788ull && parsed.get_enabled() && parsed.get_data_size() == 4 &&
            std::memcmp(parsed.get_data(), payload, 4) == 0,
        "QoS reply round trip (echoed timestamp survives)");

    buffer[17] = 0x03; // data size field says 3, but 4 bytes follow
    QoSReplyPacket mismatched;
    check(!mismatched.deserialize(buffer, size, 0, &end) && end == 0, "QoS reply: data size must equal the remaining bytes");

    QoSReplyPacket empty;
    empty.set_enabled(false);
    uchar empty_bytes[32] = {};
    check(empty.serialize(empty_bytes, sizeof(empty_bytes), 0, &size) && size == 18 && empty_bytes[13] == 0, "QoS reply without data, disabled");
    QoSReplyPacket empty_parsed;
    check(empty_parsed.deserialize(empty_bytes, size, 0, &end) && !empty_parsed.get_enabled() && empty_parsed.get_data_size() == 0, "QoS reply without data round trip");

    std::string too_big(QoSReplyPacket::kMaxPacketSize, 'x');
    QoSReplyPacket limited;
    check(!limited.set_data(reinterpret_cast<const uchar*>(too_big.data()), static_cast<uint>(too_big.size())), "QoS reply refuses data larger than a packet");
    check(limited.set_data(reinterpret_cast<const uchar*>(too_big.data()), QoSReplyPacket::kMaxPacketSize - 18), "QoS reply accepts the largest payload");
}

void test_qos_payload()
{
    // Hand built bytes (LSB first): protocol 0x82B | isMP=1 | isMigrating=0 | slots=17 | maxLocal=4 | guests=1 | ending=0 | loading=1 | dedicated=1
    uchar bytes[16] = {0x2B, 0x08, 0x45, 0x6C};
    QoSPayload payload;
    check(get_qos_payload(bytes, 16, &payload), "QoS payload decodes");
    check(payload.protocol == 0x82B && payload.isMP == 1 && payload.isMigrating == 0 && payload.numAvailableSlots == 17 &&
            payload.maxLocalPlayersAllowed == 4 && payload.allowGuests == 1 && payload.isMatchEnding == 0 && payload.isLoading == 1 &&
            payload.isDedicated == 1 && payload.xuid == 0,
        "QoS payload bit layout: 16/1/1/6/3/1/1/1/1 bits then xuid");

    // RECOVERY FIX (GetQoSPayload): every field comes from the one message, including isMigrating/isMatchEnding/isLoading/isDedicated.
    QoSPayload all;
    all.protocol = QoSPayload::kProtocol;
    all.isMP = 1;
    all.isMigrating = 1;
    all.numAvailableSlots = 63;
    all.maxLocalPlayersAllowed = 7;
    all.allowGuests = 1;
    all.isMatchEnding = 1;
    all.isLoading = 1;
    all.isDedicated = 1;
    all.xuid = 0x0123456789ABCDEFull;
    uchar encoded[16];
    put_qos_payload(all, encoded);
    QoSPayload decoded;
    check(get_qos_payload(encoded, 16, &decoded) && decoded.isMigrating == 1 && decoded.isMatchEnding == 1 && decoded.isLoading == 1 &&
            decoded.isDedicated == 1 && decoded.numAvailableSlots == 63 && decoded.maxLocalPlayersAllowed == 7 && decoded.allowGuests == 1 &&
            decoded.xuid == 0x0123456789ABCDEFull,
        "QoS payload: all flags and the xuid read from the same message");

    // xuid = low 32 bits first, then the high 32 bits, starting at bit 31 of the message.
    QoSPayload low;
    low.protocol = QoSPayload::kProtocol;
    low.xuid = 1;
    uchar low_bytes[16];
    put_qos_payload(low, low_bytes);
    check((low_bytes[3] & 0x80) != 0 && low_bytes[7] == 0, "QoS payload xuid: bit 0 of the low word is message bit 31");
    QoSPayload high;
    high.protocol = QoSPayload::kProtocol;
    high.xuid = 0x100000000ull;
    uchar high_bytes[16];
    put_qos_payload(high, high_bytes);
    check((high_bytes[7] & 0x80) != 0 && (high_bytes[3] & 0x80) == 0, "QoS payload xuid: bit 0 of the high word is message bit 63");

    QoSPayload mismatch;
    uchar wrong_protocol[16] = {0x2A, 0x08, 0x01};
    check(!get_qos_payload(wrong_protocol, 16, &mismatch) && mismatch.protocol == 0x82A && mismatch.isMP == 1, "QoS payload: wrong protocol fails after isMP/isMigrating");
    check(!get_qos_payload(encoded, 12, &mismatch), "QoS payload: size other than 16 fails");
    check(!get_qos_payload(nullptr, 16, &mismatch), "QoS payload: null data fails");
}

// ---- NAT type / IP discovery over loopback ------------------------------------------------------------------------------------------

void test_ip_discovery_client()
{
    Loopback client;
    Loopback server;
    if (!open_loopback(&client, 47100) || !open_loopback(&server, 47300))
    {
        std::printf("SKIP: IP discovery client (no loopback sockets)\n");
        return;
    }
    IPDiscoveryClient discovery;
    check(discovery.init(&client.socket, server.addr, IPDiscoveryConfig()), "IP discovery init sends the request");
    uchar buffer[32];
    Addr from;
    check(receive_wait(server.socket, &from, buffer, sizeof(buffer)) == 3 && bytes_equal(buffer, {0x1e, 0x02, 0x00}), "IP discovery request reaches the server");
    check(discovery.get_status() == IPDiscoveryClientStatus::Running, "IP discovery running");

    const Addr pub(InetAddr("203.0.113.77"), 6000);
    uchar reply[16] = {0x1f, 0x02, 0x00};
    uint offset = 3;
    pub.serialize(reply, sizeof(reply), offset, &offset);
    discovery.pump(Addr(InetAddr("127.0.0.1"), 1), reply, static_cast<int>(offset)); // wrong sender: ignored
    check(discovery.get_status() == IPDiscoveryClientStatus::Running, "IP discovery ignores a reply from another address");
    discovery.pump(server.addr, reply, static_cast<int>(offset));
    check(discovery.get_status() == IPDiscoveryClientStatus::Success && discovery.get_public_address() == pub,
        "IP discovery learns the public address (RECOVERY FIX: reply address member)");
    check(!discovery.init(&client.socket, server.addr, IPDiscoveryConfig()), "IP discovery: init twice fails");
    discovery.quit();
    check(discovery.get_status() == IPDiscoveryClientStatus::Uninitialized, "IP discovery quit");
}

void test_nat_type_discovery_client()
{
    Loopback client;
    Loopback server;
    if (!open_loopback(&client, 47500) || !open_loopback(&server, 47700))
    {
        std::printf("SKIP: NAT type discovery client (no loopback sockets)\n");
        return;
    }
    const Addr mapped(InetAddr("203.0.113.5"), 4000);
    const Addr secondary(InetAddr("198.51.100.7"), 3074);
    auto make_reply = [&](const Addr& mapped_addr, uchar* out) {
        out[0] = 0x15;
        out[1] = 2;
        out[2] = 0;
        uint offset = 3;
        mapped_addr.serialize(out, 32, offset, &offset);
        secondary.serialize(out, 32, offset, &offset);
        return offset;
    };

    // Open NAT: test 1 reply, then a test 2 reply from the secondary IP on another port.
    {
        NATTypeDiscoveryClient ntdc;
        check(ntdc.init(&client.socket, server.addr, NATTypeDiscoveryConfig()) && ntdc.is_running(), "NAT type discovery starts");
        uchar buffer[32];
        Addr from;
        check(receive_wait(server.socket, &from, buffer, sizeof(buffer)) == 4 && bytes_equal(buffer, {0x14, 2, 0, 0}), "test 1 sends request SameAddr");
        uchar reply[32];
        const uint size = make_reply(mapped, reply);
        ntdc.pump(server.addr, reply, static_cast<int>(size));
        check(ntdc.get_state() == NATTypeDiscoveryClientState::RunTest2, "test 1 reply starts test 2");
        check(receive_wait(server.socket, &from, buffer, sizeof(buffer)) == 4 && bytes_equal(buffer, {0x14, 2, 0, 3}), "test 2 sends request DiffPortIp to server 1");
        // RECOVERY FIX (folded getters): the secondary server address is the reply's secondary address.
        ntdc.pump(Addr(secondary.get_address(), static_cast<ushort>(secondary.get_port() + 1)), reply, static_cast<int>(size));
        check(ntdc.get_state() == NATTypeDiscoveryClientState::Fini && ntdc.get_nat_type() == NATType::Open, "test 2 reply from another port = Open NAT");
        ntdc.quit();
    }

    // Moderate / Strict: test 2 never answers, test 3 compares the mapped address.
    for (int variant = 0; variant < 2; ++variant)
    {
        NATTypeDiscoveryClient ntdc;
        NATTypeDiscoveryConfig config;
        config.m_NtdcsMaxResends = 2;
        config.m_NtdcsSendTimeout = 0.0f;
        check(ntdc.init(&client.socket, server.addr, config), "NAT type discovery (fast timeouts) starts");
        uchar reply[32];
        uint size = make_reply(mapped, reply);
        ntdc.pump(server.addr, reply, static_cast<int>(size)); // test 1 answered
        for (int i = 0; i < 200 && ntdc.get_state() == NATTypeDiscoveryClientState::RunTest2; ++i)
        {
            PlatformTiming::sleep(1);
            ntdc.pump(server.addr, nullptr, 0);
        }
        check(ntdc.get_state() == NATTypeDiscoveryClientState::RunTest3, "test 2 timeouts fall through to test 3");
        size = make_reply(variant == 0 ? mapped : Addr(InetAddr("203.0.113.5"), 4001), reply);
        ntdc.pump(secondary, reply, static_cast<int>(size));
        const NATType expected = variant == 0 ? NATType::Moderate : NATType::Strict;
        check(ntdc.get_state() == NATTypeDiscoveryClientState::Fini && ntdc.get_nat_type() == expected,
            variant == 0 ? "test 3 same mapped address = Moderate NAT" : "test 3 other mapped address = Strict NAT");
        ntdc.quit();
    }
}

// ---- QoS probe ------------------------------------------------------------------------------------------------------------------------

struct RecordingListener : QoSProbeListener
{
    int successes = 0;
    int failures = 0;
    float latency = -1.0f;
    bool disabled = true;
    std::string data;
    Reference<CommonAddr> last_addr;
    void on_qos_probe_success(const QoSProbeInfo& info) override
    {
        ++successes;
        latency = info.m_latency;
        disabled = info.m_disabled;
        data.assign(reinterpret_cast<const char*>(info.m_data), info.m_dataSize);
        last_addr = info.m_addr;
    }
    void on_qos_probe_fail(Reference<CommonAddr> addr) override
    {
        ++failures;
        last_addr = addr;
    }
};

void test_qos_probe_client()
{
    Loopback local;
    Loopback host;
    if (!open_loopback(&local, 47900) || !open_loopback(&host, 48100))
    {
        std::printf("SKIP: QoS probe (no loopback sockets)\n");
        return;
    }
    NATTravClient::clear_cache();
    ServiceBandwidthArbitrator arbitrator;
    NATTravClient nat_trav; // never initialized: probe() queues its entry, then the traversal "fails to start" like retail
    QoSProbe probe;
    check(probe.init(&local.socket, &nat_trav, &arbitrator) && probe.get_status() == QoSProbeStatus::Initialized, "QoS probe init");
    check(!probe.init(&local.socket, &nat_trav, &arbitrator), "QoS probe: init twice fails");

    RecordingListener listener;
    SecurityID id;
    for (uint i = 0; i < 8; ++i) id.ab[i] = static_cast<uchar>(i + 1);
    check(QoSProbe::shrink_sec_id(id) == 0x04030201u, "shrink_sec_id = first four id bytes, little endian");

    const Reference<CommonAddr> remote = make_reference<CommonAddr>(host.addr);
    probe.probe(remote, id, SecurityKey(), &listener);
    check(probe.get_num_resolving() == 1, "probe queues one resolving entry");

    // RECOVERY FIX (probe): the queued entry is one real object: retries 0, listener and address set.
    probe.on_nat_addr_discovery(remote, host.addr);
    check(probe.get_num_resolving() == 0 && probe.get_num_probing() == 1, "traversal success moves the entry to probing");
    const QoSProbeEntryWrapper* entry = probe.find_probing(0);
    check(entry != nullptr && entry->m_retries == 0 && entry->m_listener == &listener && entry->m_addr == remote && entry->m_realAddr == host.addr,
        "queued entry keeps retries 0, listener, address and real address (RECOVERY FIX: entry is not split into locals)");

    probe.pump();
    uchar buffer[64];
    Addr from;
    const int request_size = receive_wait(host.socket, &from, buffer, sizeof(buffer));
    check(request_size == 17 && buffer[0] == 0x28, "pump sends a 17 byte QoS request");
    QoSRequestPacket request;
    uint end = 0;
    check(request.deserialize(buffer, static_cast<uint>(request_size), 0, &end) && request.get_id() == 0 && request.get_secid() == 0x04030201u,
        "request carries probe id and the shrunk security id");
    check(from == local.addr, "request comes from the prober's socket");
    check(probe.find_probing(0) != nullptr && probe.find_probing(0)->m_retries == 1, "retries counted after the send");
    probe.pump();
    check(receive_wait(host.socket, &from, buffer, sizeof(buffer)) == 0, "no second request within the retry interval");

    // The host answers; first a spoofed sender (ignored), then the real one.
    QoSReplyPacket reply;
    reply.set_id(request.get_id());
    reply.set_timestamp(request.get_timestamp());
    const uchar payload[4] = {9, 8, 7, 6};
    reply.set_data(payload, 4);
    uchar reply_bytes[64];
    uint reply_size = 0;
    reply.serialize(reply_bytes, sizeof(reply_bytes), 0, &reply_size);
    check(!probe.accept_packet(&local.socket, Addr(InetAddr("127.0.0.1"), 9), reply_bytes, reply_size, 0x29) && listener.successes == 0,
        "reply from another address is rejected (spoofed id)");
    // RECOVERY FIX (handleReply): id, data and size come from the reply packet.
    check(probe.accept_packet(&local.socket, host.addr, reply_bytes, reply_size, 0x29), "reply from the probed address is accepted");
    check(listener.successes == 1 && listener.data == std::string("\x09\x08\x07\x06", 4) && !listener.disabled && listener.latency >= 0.0f &&
            listener.last_addr == remote && probe.get_num_probing() == 0,
        "listener receives latency, payload and the host address; the probe is removed (RECOVERY FIX: reply id/data/size)");
    check(!probe.accept_packet(&local.socket, host.addr, reply_bytes, reply_size, 0x29), "a second reply with the same id is invalid");
    check(!probe.accept_packet(&local.socket, host.addr, reply_bytes, reply_size - 1, 0x29), "reply with a wrong total size is not taken");
    check(!probe.accept_packet(&local.socket, host.addr, reply_bytes, reply_size, 0x35), "types other than 0x28/0x29 are not taken");

    // Failed traversal reports onQoSProbeFail.
    RecordingListener failing;
    probe.probe(remote, id, SecurityKey(), &failing);
    probe.on_nat_addr_discovery_failed(remote);
    check(failing.failures == 1 && failing.last_addr == remote && probe.get_num_resolving() == 0, "failed traversal -> onQoSProbeFail");

    // cancel_probes drops everything.
    probe.probe(remote, id, SecurityKey(), &failing);
    probe.on_nat_addr_discovery(remote, host.addr);
    probe.cancel_probes();
    check(probe.get_num_probing() == 0 && probe.get_num_resolving() == 0, "cancel_probes clears both maps");
    check(probe.quit() && probe.get_status() == QoSProbeStatus::Uninitialized && !probe.quit(), "quit once");
    check(!probe.accept_packet(&local.socket, host.addr, reply_bytes, reply_size, 0x29), "uninitialized prober takes no packets");
}

void test_qos_probe_host()
{
    Loopback self;
    Loopback peer;
    if (!open_loopback(&self, 48300) || !open_loopback(&peer, 48500))
    {
        std::printf("SKIP: QoS host (no loopback sockets)\n");
        return;
    }
    ServiceBandwidthArbitrator arbitrator;
    NATTravClient nat_trav;
    QoSProbe host;
    check(host.init(&self.socket, &nat_trav, &arbitrator), "QoS host init");

    SecurityID id;
    for (uint i = 0; i < 8; ++i) id.ab[i] = static_cast<uchar>(0x10 + i);
    QoSPayload payload;
    payload.protocol = QoSPayload::kProtocol;
    payload.isMP = 1;
    payload.numAvailableSlots = 12;
    payload.xuid = 0xABCDEF0123456789ull;
    uchar payload_bytes[16];
    put_qos_payload(payload, payload_bytes);

    QoSRequestPacket request(QoSProbe::shrink_sec_id(id), 77);
    uchar request_bytes[32];
    uint request_size = 0;
    request.serialize(request_bytes, sizeof(request_bytes), 0, &request_size);

    check(host.get_listen_state() == QoSListenerState::Off && host.accept_packet(&self.socket, peer.addr, request_bytes, request_size, 0x28),
        "listener Off: requests are taken and ignored");
    uchar buffer[64];
    Addr from;
    check(receive_wait(peer.socket, &from, buffer, sizeof(buffer)) == 0, "listener Off sends nothing");

    check(host.listen(id, payload_bytes, 16) && host.get_listen_state() == QoSListenerState::Enabled, "listen() enables the listener");
    check(host.accept_packet(&self.socket, peer.addr, request_bytes, request_size, 0x28), "request with a registered security id is answered");
    const int reply_size = receive_wait(peer.socket, &from, buffer, sizeof(buffer));
    QoSReplyPacket reply;
    uint end = 0;
    check(reply_size == 34 && reply.deserialize(buffer, static_cast<uint>(reply_size), 0, &end) && reply.get_id() == 77 &&
            reply.get_timestamp() == request.get_timestamp() && reply.get_enabled() && reply.get_data_size() == 16 &&
            std::memcmp(reply.get_data(), payload_bytes, 16) == 0,
        "reply echoes id and timestamp and carries the payload");
    QoSPayload decoded;
    check(get_qos_payload(reply.get_data(), static_cast<int>(reply.get_data_size()), &decoded) && decoded.numAvailableSlots == 12 &&
            decoded.xuid == 0xABCDEF0123456789ull,
        "payload from the reply decodes");

    QoSRequestPacket unknown(0x55555555u, 78);
    uint unknown_size = 0;
    unknown.serialize(request_bytes, sizeof(request_bytes), 0, &unknown_size);
    check(!host.accept_packet(&self.socket, peer.addr, request_bytes, unknown_size, 0x28) && receive_wait(peer.socket, &from, buffer, sizeof(buffer)) == 0,
        "unknown security id is dropped without a reply");

    host.disable_listener();
    request.serialize(request_bytes, sizeof(request_bytes), 0, &request_size);
    check(host.accept_packet(&self.socket, peer.addr, request_bytes, request_size, 0x28), "disabled listener still answers");
    const int disabled_size = receive_wait(peer.socket, &from, buffer, sizeof(buffer));
    QoSReplyPacket disabled_reply;
    check(disabled_size > 0 && disabled_reply.deserialize(buffer, static_cast<uint>(disabled_size), 0, &end) && !disabled_reply.get_enabled(),
        "disabled listener replies with enabled = 0");
}

void test_qos_multi_probe_listener()
{
    NATTravClient::clear_cache();
    const Reference<CommonAddr> first = make_reference<CommonAddr>(Addr(InetAddr("10.1.1.1"), 3074));
    const Reference<CommonAddr> second = make_reference<CommonAddr>(Addr(InetAddr("10.1.1.2"), 3074));
    QoSMultiProbeListener listener;
    QoSRemoteAddr a;
    a.m_addr = first;
    a.m_id.ab[0] = 0x11;
    QoSRemoteAddr b;
    b.m_addr = second;
    b.m_id.ab[0] = 0x22;
    listener.add_probe(a);
    listener.add_probe(b);
    check(listener.get_num_probes() == 2, "add_probe stores the probes");
    check(first->get_reference_count() == 3, "add_probe takes its own reference (RECOVERY FIX: addProbe releases only its by-value copy)");

    uchar payload[16];
    for (int i = 0; i < 16; ++i) payload[i] = static_cast<uchar>(0xA0 + i);
    QoSProbeInfo info;
    info.m_addr = second;
    info.m_latency = 0.025f;
    info.m_data = payload;
    info.m_dataSize = 16;
    listener.on_qos_probe_success(info);
    check(listener.get_num_successes() == 1 && listener.did_probe_succeed(1) && !listener.did_probe_succeed(0), "success marks the matching probe");
    check(std::memcmp(listener.get_qos_data(1), payload, 12) == 0 && listener.get_success(0).m_data == listener.get_qos_data(1) &&
            listener.get_success_id(0).ab[0] == 0x22 && listener.get_success(0).m_latency == 0.025f,
        "success keeps 12 payload bytes in qos_data[entry] and the session id (RECOVERY FIX: onQoSProbeSuccess)");
    check(listener.get_full_payload_size(1) == 16 && std::memcmp(listener.get_full_payload(1), payload, 16) == 0 && listener.get_full_payload_size(0) == 0,
        "success also keeps the whole 16 byte payload for the adapter (qos_payload attribute)");
    listener.on_qos_probe_success(info);
    check(listener.get_num_successes() == 1, "a second success for the same probe is ignored");
    listener.on_qos_probe_fail(first);
    check(listener.get_num_failures() == 1 && listener.is_complete(), "failure counted; all probes accounted for");
    listener.clean();
    check(listener.get_num_probes() == 0 && listener.get_num_successes() == 0 && listener.get_num_failures() == 0 && first->get_reference_count() == 2,
        "clean releases everything");

    // start_qos_probes with a prober that cannot start traversals: every host is reported and skipped; no crash.
    Loopback local;
    if (!open_loopback(&local, 48700))
    {
        std::printf("SKIP: start_qos_probes (no loopback sockets)\n");
        return;
    }
    ServiceBandwidthArbitrator arbitrator;
    NATTravClient nat_trav;
    QoSProbe prober;
    prober.init(&local.socket, &nat_trav, &arbitrator);
    const Reference<CommonAddr> me = make_reference<CommonAddr>(Addr(InetAddr("10.1.1.9"), 3074));
    QoSHostInfo hosts[2];
    first->serialize(hosts[0].hostAddress);
    second->serialize(hosts[1].hostAddress);
    check(start_qos_probes(&listener, 2, hosts, &prober, me) == 0 && listener.get_num_probes() == 0, "start_qos_probes: no traversal available -> 0 started");
    check(start_qos_probes(&listener, 2, hosts, nullptr, me) == 0, "start_qos_probes without a prober does nothing");
    prober.quit();
}

// ---- NAT traversal --------------------------------------------------------------------------------------------------------------------

struct TraversalListener : NATTravListener
{
    int discovered = 0;
    int failed = 0;
    Addr real_addr;
    void on_nat_addr_discovery(Reference<CommonAddr>, const Addr& addr) override
    {
        ++discovered;
        real_addr = addr;
    }
    void on_nat_addr_discovery_failed(Reference<CommonAddr>) override { ++failed; }
};

void test_nat_trav_cache()
{
    NATTravClient::clear_cache();
    Addr found;
    check(!NATTravClient::get_from_cache(5, &found), "cache starts empty");
    for (uint i = 0; i < 60; ++i) NATTravClient::save_in_cache(1000 + i, Addr(InetAddr("10.0.0.1"), static_cast<ushort>(i)));
    check(!NATTravClient::get_from_cache(1000, &found) && !NATTravClient::get_from_cache(1009, &found), "50 entry ring: the 10 oldest were overwritten");
    check(NATTravClient::get_from_cache(1059, &found) && found.get_port() == 59 && NATTravClient::get_from_cache(1010, &found) && found.get_port() == 10,
        "newest 50 entries survive");
    NATTravClient::clear_cache();
}

void test_nat_trav_client()
{
    if (!crypto_available())
    {
        std::printf("SKIP: NAT traversal client (libtomcrypt not vendored: HMAC and CommonAddr hashes)\n");
        return;
    }
    Loopback a;
    Loopback b;
    if (!open_loopback(&a, 48900) || !open_loopback(&b, 49100))
    {
        std::printf("SKIP: NAT traversal client (no loopback sockets)\n");
        return;
    }
    NATTravClient::clear_cache();
    ServiceBandwidthArbitrator arbitrator;
    const Reference<CommonAddr> local = make_reference<CommonAddr>(Addr(InetAddr("10.9.9.1"), 3074));
    const Reference<CommonAddr> remote = make_reference<CommonAddr>(b.addr);
    NATTravClient client;
    check(client.init(&a.socket, &arbitrator, local) && client.get_status() == NATTravClientStatus::Initialized, "NAT trav init");
    check(!client.init(&a.socket, &arbitrator, local), "NAT trav: init twice fails");

    TraversalListener first;
    TraversalListener second;
    TraversalListener third;
    check(client.connect(remote, &first, false) && client.is_connect_in_progress(remote) && client.get_status() == NATTravClientStatus::Running,
        "connect starts a traversal");
    check(client.connect(remote, &second, false) && !client.connect(remote, &third, false), "second listener joins, third request is ignored");

    // Stage 1: probes (type 13) to every address of the remote (its local address and its public address), HMAC protected.
    uchar buffer[128];
    Addr from;
    const int probe_size = receive_wait(b.socket, &from, buffer, sizeof(buffer));
    check(receive_wait(b.socket, &from, buffer + 64, 64) == 29, "stage 1 probes the local and the public address (two packets)");
    check(probe_size == 29 && buffer[0] == 13, "stage 1 sends 29 byte type-13 probes");
    NATTraversalPacket probe;
    uint end = 0;
    check(probe.deserialize(buffer, static_cast<uint>(probe_size), 0, &end) && probe.get_ident() == remote->get_hash() && probe.get_addr_dest() == b.addr,
        "probe carries the remote hash as identifier");
    uchar expected_hmac[10];
    check(client.do_hmac(probe.get_ident(), probe.get_addr_src(), probe.get_addr_dest(), expected_hmac) &&
            std::memcmp(expected_hmac, probe.get_hmac(), 10) == 0,
        "probe HMAC verifies (4-byte identifier appended whole)");

    // A forged reply is discarded.
    NATTraversalPacket reply = probe;
    reply.set_type(12);
    uchar forged[64];
    uint forged_size = 0;
    const uchar bad_hmac[10] = {};
    NATTraversalPacket tampered = reply;
    tampered.set_hmac(bad_hmac, 10);
    tampered.serialize(forged, sizeof(forged), 0, &forged_size);
    check(client.accept_packet(&a.socket, b.addr, forged, forged_size, 12) && first.discovered == 0 && client.is_connect_in_progress(remote),
        "reply with a wrong HMAC is discarded");

    // The genuine reply completes the traversal for both listeners and fills the cache.
    reply.serialize(forged, sizeof(forged), 0, &forged_size);
    check(client.accept_packet(&a.socket, b.addr, forged, forged_size, 12), "reply is accepted");
    check(first.discovered == 1 && second.discovered == 1 && first.real_addr == b.addr && !client.is_connect_in_progress(remote), "both listeners told, traversal done");
    Addr cached;
    check(NATTravClient::get_from_cache(remote->get_hash(), &cached) && cached == b.addr, "success saved in the cache");
    TraversalListener cached_listener;
    check(client.connect(remote, &cached_listener, false) && cached_listener.discovered == 1, "cached traversal answers at once");

    // Packets of types outside 10..19 are not ours.
    uchar other[8] = {0x30};
    check(!client.accept_packet(&a.socket, b.addr, other, 8, 0x30), "other packet types are not taken");

    // Target side: a probe addressed to our hash is answered with a type-12 reply to the sender.
    NATTraversalPacket to_us(13, local->get_hash(), b.addr, a.addr);
    uchar to_us_bytes[64];
    uint to_us_size = 0;
    to_us.serialize(to_us_bytes, sizeof(to_us_bytes), 0, &to_us_size);
    check(client.accept_packet(&a.socket, b.addr, to_us_bytes, to_us_size, 13), "probe for our hash is accepted");
    const int answer_size = receive_wait(b.socket, &from, buffer, sizeof(buffer));
    check(answer_size == 29 && buffer[0] == 12, "answered with a type-12 reply");

    // cancel_connect reports failure.
    const Reference<CommonAddr> other_remote = make_reference<CommonAddr>(Addr(InetAddr("127.0.0.1"), static_cast<ushort>(b.addr.get_port() + 1)));
    TraversalListener cancelled;
    client.connect(other_remote, &cancelled, false);
    client.cancel_connect(other_remote);
    check(cancelled.failed == 1 && !client.is_connect_in_progress(other_remote), "cancel_connect reports failure");
    check(client.quit(), "NAT trav quit");
    NATTravClient::clear_cache();
}

// ---- UPnP -----------------------------------------------------------------------------------------------------------------------------

void test_upnp_config()
{
    UPnPConfig config;
    check(config.m_discoveryTimeout == 3.0f && config.m_responseTimeout == 10.0f && config.m_connectTimeout == 5.0f &&
            config.m_runMode == UPnPRunMode::DoPortMapping && config.m_discoveryRetries == 1 && !config.m_disabled && !config.m_gatewayAddr.is_valid() &&
            !config.m_onlyUseGateway,
        "UPnP config defaults");
}

void test_upnp_device()
{
    Array<InetAddr> locals;
    locals.push_back(InetAddr("192.168.1.50"));
    UPnPConfig config;
    UPnPDevice device;
    check(device.init(config, &locals, Addr(InetAddr("192.168.1.1"), 5000), "/rootDesc.xml", 13, 3074), "UPnP device init");
    check(!device.init(config, &locals, Addr(), "/x", 2, 1), "UPnP device: init twice fails");

    device.prepare_get_description_request();
    check(std::strcmp(device.get_request(), "GET /rootDesc.xml HTTP/1.1\r\nConnection: close\r\nHost: 192.168.1.1:5000\r\n\r\n") == 0,
        "description request");

    device.load_response("HTTP/1.1 200 OK\r\nCONTENT-TYPE: text/xml\r\n\r\n<root><URLBase>http://192.168.1.1:49152/</URLBase>"
                         "<serviceList><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>"
                         "<controlURL>/upnp/control/WANIPConn1</controlURL></service></serviceList></root>");
    check(device.parse_description_response(), "description parses");
    check(std::strcmp(device.get_control_url(), "/upnp/control/WANIPConn1") == 0 && device.is_ip_connection(),
        "control URL: base '/' + '/upnp/...' joined with one slash");
    check(device.get_device_addr() == Addr(InetAddr("192.168.1.1"), 49152), "URLBase changes the device address and port");

    device.load_response("HTTP/1.1 200 OK\r\n\r\n<root><serviceType>urn:schemas-upnp-org:service:WANPPPConnection:1</serviceType>"
                         "<controlURL>http://192.168.1.1:8080/ctl/ppp</controlURL></root>");
    check(device.parse_description_response() && !device.is_ip_connection() && std::strcmp(device.get_control_url(), "/ctl/ppp") == 0 &&
            device.get_device_addr() == Addr(InetAddr("192.168.1.1"), 8080),
        "WANPPPConnection with an absolute control URL");
    device.load_response("HTTP/1.1 404 Not Found\r\n\r\n");
    check(!device.parse_description_response(), "description needs 200 OK");

    device.load_response("HTTP/1.1 200 OK\r\n\r\n<s:Envelope><u:GetExternalIPAddressResponse><NewExternalIPAddress>203.0.113.9</NewExternalIPAddress>"
                         "</u:GetExternalIPAddressResponse></s:Envelope>");
    check(device.parse_get_external_ip_response() && device.get_external_addr() == Addr(InetAddr("203.0.113.9"), 3074), "external address with the game port");

    bool exists = false;
    bool mine = false;
    device.load_response("HTTP/1.1 200 OK\r\n\r\n<NewInternalClient>192.168.1.50</NewInternalClient>");
    check(device.parse_get_mappings_response(&exists, &mine) && exists && mine, "existing mapping owned by one of our addresses");
    device.load_response("HTTP/1.1 200 OK\r\n\r\n<NewInternalClient>192.168.1.77</NewInternalClient>");
    check(device.parse_get_mappings_response(&exists, &mine) && exists && !mine, "existing mapping owned by someone else = collision");
    device.load_response("HTTP/1.1 500 Internal Server Error\r\n\r\n");
    check(device.parse_get_mappings_response(&exists, &mine) && !exists && !mine, "no mapping on a non-200 answer");

    device.set_local_connected_addr_for_test(InetAddr("192.168.1.50"));
    device.prepare_create_port_mapping_request();
    const std::string request = device.get_request();
    const size_t body_at = request.find("\r\n\r\n");
    const size_t length_at = request.find("CONTENT-LENGTH: ");
    check(request.rfind("POST /ctl/ppp HTTP/1.1\r\nHOST: 192.168.1.1:8080\r\n", 0) == 0 && request.find("#AddPortMapping\"") != std::string::npos &&
            request.find("service:WANPPPConnection:1#") != std::string::npos && request.find("<NewExternalPort>3074</NewExternalPort>") != std::string::npos &&
            request.find("<NewInternalClient>192.168.1.50</NewInternalClient>") != std::string::npos &&
            request.find("<NewProtocol>UDP</NewProtocol>") != std::string::npos && body_at != std::string::npos && length_at != std::string::npos,
        "AddPortMapping SOAP request");
    check(body_at != std::string::npos && length_at != std::string::npos &&
            static_cast<size_t>(std::atoi(request.c_str() + length_at + 16)) == request.size() - (body_at + 4),
        "CONTENT-LENGTH equals the body size");
    device.prepare_port_unmapping_request();
    check(std::strstr(device.get_request(), "#DeletePortMapping\"") != nullptr, "DeletePortMapping request");
    device.prepare_get_mappings_request();
    check(std::strstr(device.get_request(), "#GetSpecificPortMappingEntry\"") != nullptr, "GetSpecificPortMappingEntry request");
    device.prepare_get_external_ip_request();
    check(std::strstr(device.get_request(), "#GetExternalIPAddress\"") != nullptr, "GetExternalIPAddress request");
}

void test_upnp_discovery_response()
{
    Array<InetAddr> locals;
    locals.push_back(InetAddr("192.168.1.50"));
    UPnPConfig config;
    UPnP upnp;
    check(upnp.init(3074, &locals, config) && upnp.is_running() && upnp.get_state() == UPnPState::Initialised, "UPnP init");
    check(!upnp.init(3074, &locals, config), "UPnP: init twice fails");

    UPnPDevice device;
    check(upnp.handle_discovery_response_for_test("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nLOCATION: http://192.168.1.1:5000/rootDesc.xml\r\n"
                                                  "ST: urn:schemas-upnp-org:service:WANIPConnection:1\r\n\r\n",
                                                  &device),
        "SSDP response yields a device");
    check(device.get_state() == UPnPDeviceState::Initialised && device.get_device_addr() == Addr(InetAddr("192.168.1.1"), 5000), "device address from LOCATION");
    device.prepare_get_description_request();
    check(std::strncmp(device.get_request(), "GET /rootDesc.xml HTTP/1.1", 26) == 0, "fetch location from LOCATION");

    UPnPDevice rejected;
    check(!upnp.handle_discovery_response_for_test("HTTP/1.1 200 OK\r\nST: x\r\n\r\n", &rejected), "response without http:// is rejected");
    check(!upnp.handle_discovery_response_for_test("HTTP/1.1 200 OK\r\nLOCATION: http://192.168.1.1:5000", &rejected), "response without a fetch path is rejected");

    UPnPConfig disabled;
    disabled.m_disabled = true;
    UPnP off;
    check(off.init(3074, nullptr, disabled) && !off.is_running(), "disabled UPnP succeeds and stays idle");
    UPnP no_addrs;
    Array<InetAddr> none;
    check(!no_addrs.init(3074, &none, config), "UPnP needs a local address");
    upnp.start_shutdown(UPnPDeviceShutdownType::Immediate);
    check(!upnp.is_running(), "immediate shutdown cleans up");
}

void run_case(const char* name, void (*test)())
{
    std::printf("== %s\n", name);
    test();
}
} // namespace

int main()
{
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    Core::init(true);
    run_case("nat_type_discovery_packets", test_nat_type_discovery_packets);
    run_case("ip_discovery_packets", test_ip_discovery_packets);
    run_case("nat_traversal_packet", test_nat_traversal_packet);
    run_case("qos_request_packet", test_qos_request_packet);
    run_case("qos_reply_packet", test_qos_reply_packet);
    run_case("qos_payload", test_qos_payload);
    run_case("ip_discovery_client", test_ip_discovery_client);
    run_case("nat_type_discovery_client", test_nat_type_discovery_client);
    run_case("qos_probe_client", test_qos_probe_client);
    run_case("qos_probe_host", test_qos_probe_host);
    run_case("qos_multi_probe_listener", test_qos_multi_probe_listener);
    run_case("nat_trav_cache", test_nat_trav_cache);
    run_case("nat_trav_client", test_nat_trav_client);
    run_case("upnp_config", test_upnp_config);
    run_case("upnp_device", test_upnp_device);
    run_case("upnp_discovery_response", test_upnp_discovery_response);
    if (failures == 0) std::printf("all C3b NAT/QoS/UPnP checks passed\n");
    return failures == 0 ? 0 : 1;
}
