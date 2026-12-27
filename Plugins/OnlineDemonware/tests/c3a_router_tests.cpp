// Standalone checks of the C3a classes that need neither a DTLS association nor the NAT clients: ServiceBandwidthArbitrator,
// SocketRouterConfig, AddrHandle(+RefWrapper), AddressMap, SecurityKeyMap, PacketBuffer (with a fake sender), PacketInterceptor and
// the dwNet endpoint table. The router, bdNet and dwNet themselves need the C2 association and the C3b clients and are exercised by the
// plugin build (see tests/run_tests.ps1 target c3a_router).
// Build and run with tests/run_tests.ps1 -Test c3a_router (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed.
// Note: without the vendored libtomcrypt every CommonAddr hash is 0, so endpoints are told apart by their security ids here.
#include "bd/core/common_addr.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/dw/dw_common_addr_table.hpp"
#include "bd/socket/addr_handle_ref_wrapper.hpp"
#include "bd/socket/address_map.hpp"
#include "bd/socket/packet_buffer.hpp"
#include "bd/socket/packet_interceptor.hpp"
#include "bd/socket/security_key_map.hpp"
#include "bd/socket/service_bandwidth_arbitrator.hpp"
#include "bd/socket/socket_router_config.hpp"

#include <cstdio>
#include <cstring>
#include <vector>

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

SecurityID make_id(uchar seed)
{
    SecurityID id;
    for (int index = 0; index < 8; ++index) id.ab[index] = static_cast<uchar>(seed + index);
    return id;
}

Reference<CommonAddr> make_ca(const char* ip, ushort port = 3074)
{
    return Reference<CommonAddr>(new CommonAddr(Addr(InetAddr(ip), port)));
}

void test_bandwidth_arbitrator()
{
    ServiceBandwidthArbitrator arbitrator;
    check(!arbitrator.allowed_send(10), "arbitrator: nothing allowed before the first slice");
    arbitrator.add_slice_quota(100);
    check(arbitrator.allowed_send(10) && arbitrator.get_allowed_send() == 100, "arbitrator: the first slice grants its quota");
    // A positive balance that was not used in the last slice does not grow again (retail: balance > 0 and !sentThisSlice).
    arbitrator.add_slice_quota(100);
    check(arbitrator.get_allowed_send() == 100, "arbitrator: an unused positive balance does not grow");
    arbitrator.send(30);
    arbitrator.add_slice_quota(100);
    check(arbitrator.get_allowed_send() == 170, "arbitrator: a used slice grows the balance");
    // Two or more slices banked: the quota stops growing.
    arbitrator.send(1);
    arbitrator.add_slice_quota(50);
    check(arbitrator.get_allowed_send() == 169, "arbitrator: a balance of >= 2 slices does not grow");
    arbitrator.send(1000);
    check(!arbitrator.allowed_send(1) && arbitrator.get_allowed_send() == -831, "arbitrator: overdraw makes sending disallowed");
    arbitrator.reset();
    check(arbitrator.get_allowed_send() == 0 && !arbitrator.allowed_send(1), "arbitrator: reset");
}

void test_router_config()
{
    SocketRouterConfig config;
    check(config.m_ignoreConnectionReset && config.m_DTLSAssociationReceiveTimeout == 120.0f && config.m_maxConnectionResets == 10 &&
            !config.m_simulateNAT,
        "router config: defaults (reset ignored, 120 s, 10 resets, no NAT simulation)");
    config.m_ignoreConnectionReset = false;
    config.m_DTLSAssociationReceiveTimeout = 5.0f;
    config.m_maxConnectionResets = 3;
    config.m_simulateNAT = true;
    config.sanity_check_config(); // only logs
    config.reset();
    check(config.m_ignoreConnectionReset && config.m_DTLSAssociationReceiveTimeout == 120.0f && config.m_maxConnectionResets == 10 &&
            !config.m_simulateNAT,
        "router config: reset restores the defaults");
}

void test_addr_handle()
{
    const Reference<CommonAddr> ca = make_ca("10.0.0.1");
    const SecurityID id = make_id(1);
    const Reference<AddrHandle> a(new AddrHandle(ca, id));
    const Reference<AddrHandle> b(new AddrHandle(ca, id));
    const Reference<AddrHandle> c(new AddrHandle(ca, make_id(2)));
    check(a->get_status() == AddrHandleStatus::NotResolved, "addr handle: starts NotResolved");
    check(*a == *b && !(*a == *c), "addr handle: identity is the endpoint (common address + security id)");
    a->set_real_addr(Addr(InetAddr("1.2.3.4"), 99));
    check(a->get_status() == AddrHandleStatus::Resolved && a->get_real_addr() == Addr(InetAddr("1.2.3.4"), 99),
        "addr handle: set_real_addr stores the address and marks it Resolved");
    check(*a == *b, "addr handle: the real address and status are not part of the identity");
    a->set_status(AddrHandleStatus::Error);
    check(a->get_status() == AddrHandleStatus::Error, "addr handle: set_status");

    const AddrHandleRefWrapper wa(a);
    const AddrHandleRefWrapper wb(b);
    const AddrHandleRefWrapper wc(c);
    const AddrHandleRefWrapper wnull;
    check(wa == wb && !(wa == wc), "ref wrapper: equal handles compare equal");
    check(wa.get_hash() == wb.get_hash() && AddrHandleRefWrapper::get_hash(wa) == wa.get_hash(), "ref wrapper: hash is the endpoint hash");
    check(!(wnull == wa) && !(wa == wnull) && wnull.get_hash() == 0, "ref wrapper: a null handle never compares equal (logged)");
}

void test_address_map()
{
    AddressMap map;
    const Reference<CommonAddr> ca1 = make_ca("10.0.0.1");
    const Reference<CommonAddr> ca2 = make_ca("10.0.0.2");
    const SecurityID id1 = make_id(1);
    const SecurityID id2 = make_id(9);

    Reference<AddrHandle> h1;
    Reference<AddrHandle> h1_again;
    Reference<AddrHandle> h2;
    check(!map.find_addr_handle(ca1, id1, &h1), "address map: nothing found in an empty map");
    check(map.get_addr_handle(ca1, id1, &h1) && h1.get() != nullptr && map.get_num_handles() == 1, "address map: get creates the handle");
    check(map.get_addr_handle(ca1, id1, &h1_again) && h1_again.get() == h1.get() && map.get_num_handles() == 1,
        "address map: get returns the existing handle for the same endpoint");
    check(map.get_addr_handle(ca2, id2, &h2) && h2.get() != h1.get() && map.get_num_handles() == 2, "address map: a different endpoint gets its own handle");
    Reference<AddrHandle> unused;
    check(!map.find_addr_handle(Reference<CommonAddr>(), id1, &unused), "address map: a null common address is rejected");

    Reference<CommonAddr> ca_out;
    SecurityID id_out;
    check(map.addr_to_common_addr(h1, &ca_out, &id_out) && ca_out.get() == ca1.get() && id_out == id1, "address map: addr_to_common_addr");
    check(!map.addr_to_common_addr(Reference<AddrHandle>(), &ca_out, &id_out), "address map: addr_to_common_addr rejects a null handle");

    // addr_to_string (RECOVERY FIX: the resolved address is formatted by value, port included).
    char text[0x30] = {};
    check(AddressMap::addr_to_string(Reference<AddrHandle>(), text, sizeof(text)) == 0x14 && std::strcmp(text, "Null addr handle ref") == 0,
        "address map: null handle text");
    check(AddressMap::addr_to_string(h1, text, sizeof(text)) == 12 && std::strcmp(text, "not resolved") == 0, "address map: unresolved text");
    h1->set_real_addr(Addr(InetAddr("1.2.3.4"), 99));
    const uint resolved_length = AddressMap::addr_to_string(h1, text, sizeof(text));
    check(std::strcmp(text, "1.2.3.4:99") == 0 && resolved_length == 10, "address map: resolved handles print the real address and port");
    char small[6] = {};
    AddressMap::addr_to_string(Reference<AddrHandle>(), small, sizeof(small));
    check(std::strcmp(small, "Null ") == 0, "address map: the text is truncated to the buffer");

    // unregister_real_addr marks every handle with that real address Unresolved but keeps them in the list.
    check(map.unregister_real_addr(Addr(InetAddr("1.2.3.4"), 99)) && h1->get_status() == AddrHandleStatus::Unresolved &&
            map.get_num_handles() == 2,
        "address map: unregister_real_addr marks the matching handles Unresolved");
    check(!map.unregister_real_addr(Addr(InetAddr("9.9.9.9"), 1)), "address map: unregister_real_addr reports no match");

    // unregister_addr removes the handle and marks it Unresolved; the last element moves into the hole (retail removeAt).
    const Reference<CommonAddr> ca3 = make_ca("10.0.0.3");
    Reference<AddrHandle> h3;
    map.get_addr_handle(ca3, make_id(20), &h3);
    h2->set_status(AddrHandleStatus::Resolved);
    check(map.unregister_addr(h1) && map.get_num_handles() == 2 && h1->get_status() == AddrHandleStatus::Unresolved,
        "address map: unregister_addr removes the handle");
    Reference<AddrHandle> found;
    check(!map.find_addr_handle(ca1, id1, &found), "address map: the unregistered handle is gone");
    check(map.find_addr_handle(ca2, id2, &found) && found.get() == h2.get() && map.find_addr_handle(ca3, make_id(20), &found) && found.get() == h3.get(),
        "address map: the other handles survive the swap-removal");
    check(!map.unregister_addr(h1) && h1->get_status() == AddrHandleStatus::Unresolved, "address map: unregistering twice fails but still marks the handle");
    check(!map.unregister_addr(Reference<AddrHandle>()), "address map: unregister_addr rejects a null handle");
    map.clear();
    check(map.get_num_handles() == 0, "address map: clear");
}

struct RecordingListener : SecurityKeyMapListener
{
    std::vector<SecurityID> removed;
    void on_security_key_remove(const SecurityID& id) override { removed.push_back(id); }
};

void test_security_key_map()
{
    SecurityKeyMap keys;
    RecordingListener listener;
    keys.set_listener(&listener);
    SecurityID id = make_id(3);
    SecurityKey key;
    for (int index = 0; index < 16; ++index) key.ab[index] = static_cast<uchar>(0x40 + index);
    SecurityKey other_key;

    check(!keys.contains(id) && !keys.get(id, &other_key), "key map: empty at the start");
    check(keys.register_key(id, key) && keys.contains(id) && keys.size() == 1, "key map: register_key");
    check(!keys.register_key(id, other_key) && keys.size() == 1, "key map: a duplicate id is refused");
    SecurityKey fetched;
    check(keys.get(id, &fetched) && fetched == key, "key map: the first key survives a refused duplicate");

    // The retail hash expression of 0094d240.
    SecurityID hash_id;
    for (int index = 0; index < 8; ++index) hash_id.ab[index] = static_cast<uchar>(index + 1);
    const uint expected = ((((((2u * 0x1f + 3u) * 0x1f + 4u) * 0x1f + 5u) * 0x1f + 6u) * 0x1f + 7u) * 0x1f) + 1u * 0x67e12cdfu + 8u;
    check(SecurityIDHashingClass::get_hash(hash_id) == expected, "key map: security id hash matches the retail expression");

    check(!keys.unregister_key(make_id(77)) && listener.removed.empty(), "key map: unregistering an absent id does not notify");
    check(keys.unregister_key(id) && listener.removed.size() == 1 && listener.removed[0] == id && !keys.contains(id),
        "key map: unregister_key notifies the listener, then removes");

    keys.register_key(make_id(10), key);
    keys.register_key(make_id(20), key);
    keys.register_key(make_id(30), key);
    listener.removed.clear();
    keys.clear();
    check(listener.removed.size() == 3 && keys.size() == 0, "key map: clear notifies once per entry and empties the map");
    keys.clear();
    check(listener.removed.size() == 3, "key map: clearing an empty map notifies nobody");

    SecurityID random_id1;
    SecurityID random_id2;
    SecurityKey random_key1;
    SecurityKey random_key2;
    check(SecurityKeyMap::init_key(&random_id1, &random_key1) && SecurityKeyMap::init_key(&random_id2, &random_key2) &&
            !(random_id1 == random_id2) && !(random_key1 == random_key2),
        "key map: init_key fills fresh random values");
}

// A stand-in for DTLSAssociation: records what flush_buffer sends.
struct FakeSender
{
    struct Sent
    {
        Addr m_addr;
        std::vector<uchar> m_bytes;
        SecurityID m_id;
    };
    std::vector<Sent> m_sent;
    int m_failAfter = -1; // fail the send with this index and every later one
    int send_to(const Addr& addr, const void* data, uint length, const SecurityID& id)
    {
        if (m_failAfter >= 0 && static_cast<int>(m_sent.size()) >= m_failAfter) return -5;
        Sent sent;
        sent.m_addr = addr;
        sent.m_bytes.assign(static_cast<const uchar*>(data), static_cast<const uchar*>(data) + length);
        sent.m_id = id;
        m_sent.push_back(sent);
        return static_cast<int>(length);
    }
};

void test_packet_buffer()
{
    const Reference<CommonAddr> ca = make_ca("10.0.0.1");
    const Endpoint endpoint(ca, make_id(5));
    const uint key = endpoint.get_hash() == 0 ? 0x1234u : endpoint.get_hash(); // key 0 marks an empty slot (see packet_buffer.hpp)
    PacketBuffer buffer;
    const uchar a[] = {1, 2, 3};
    const uchar b[] = {9, 8, 7, 6, 5};
    check(buffer.get_num_active_buffers() == 0, "packet buffer: starts empty");
    check(buffer.buffer_packet(key, a, sizeof(a)) && buffer.buffer_packet(key, b, sizeof(b)) && buffer.get_num_active_buffers() == 1,
        "packet buffer: packets of one key share a buffer");

    // flush_buffer needs the endpoint's hash as the key; build a buffer for that.
    PacketBuffer flushable;
    if (endpoint.get_hash() != 0)
    {
        flushable.buffer_packet(endpoint.get_hash(), a, sizeof(a));
        flushable.buffer_packet(endpoint.get_hash(), b, sizeof(b));
        FakeSender sender;
        const Addr real(InetAddr("1.2.3.4"), 7);
        const int sent = flushable.flush_buffer(endpoint, &sender, real);
        check(sent == 8 && sender.m_sent.size() == 2 && sender.m_sent[0].m_bytes == std::vector<uchar>(a, a + 3) &&
                sender.m_sent[1].m_bytes == std::vector<uchar>(b, b + 5),
            "packet buffer: flush sends every buffered packet in order and returns the byte count");
        check(sender.m_sent[0].m_addr == real && sender.m_sent[0].m_id == endpoint.get_security_id(),
            "packet buffer: flush uses the real address and the endpoint's own security id");
        check(flushable.get_num_active_buffers() == 0, "packet buffer: flush frees the buffer");
        check(flushable.flush_buffer(endpoint, &sender, real) == 0, "packet buffer: flushing an empty buffer sends nothing");
    }
    else
    {
        // Without libtomcrypt every hash is 0 (empty-slot marker): drive the internal buffer directly.
        PacketBufferInternal internal;
        internal.set_key(1);
        internal.buffer_packet(a, sizeof(a));
        internal.buffer_packet(b, sizeof(b));
        FakeSender sender;
        const Addr real(InetAddr("1.2.3.4"), 7);
        const int sent = internal.flush_buffer(&sender, real, endpoint.get_security_id());
        check(sent == 8 && sender.m_sent.size() == 2 && sender.m_sent[1].m_bytes == std::vector<uchar>(b, b + 5) &&
                sender.m_sent[0].m_id == endpoint.get_security_id() && internal.get_key() == 0 && internal.get_offset() == 0,
            "packet buffer (no hash): the internal flush sends in order and clears the buffer");
    }

    // A failing send stops the flush, drops the rest and still clears the buffer.
    {
        PacketBufferInternal internal;
        internal.set_key(1);
        internal.buffer_packet(a, sizeof(a));
        internal.buffer_packet(b, sizeof(b));
        internal.buffer_packet(a, sizeof(a));
        FakeSender sender;
        sender.m_failAfter = 1;
        const int sent = internal.flush_buffer(&sender, Addr(InetAddr("1.2.3.4"), 7), SecurityID());
        check(sent == 3 && sender.m_sent.size() == 1 && internal.get_offset() == 0, "packet buffer: a failed send stops the flush and clears the buffer");
    }

    // Capacity: offset + 4 + length < 0x400.
    {
        PacketBufferInternal internal;
        std::vector<uchar> blob(0x3fb, 0xAB);
        check(!internal.buffer_packet(blob.data(), 0x3fc), "packet buffer: 0x3fc bytes do not fit (0 + 4 + 0x3fc is not < 0x400)");
        check(internal.buffer_packet(blob.data(), 0x3fb), "packet buffer: 0x3fb bytes fit");
        check(!internal.buffer_packet(blob.data(), 1), "packet buffer: a full buffer refuses more");
    }

    // At most 10 distinct keys; clear_buffer frees one.
    {
        PacketBuffer many;
        bool all = true;
        for (uint index = 1; index <= PacketBuffer::kMaxBuffers; ++index) all = all && many.buffer_packet(index, a, sizeof(a));
        check(all && many.get_num_active_buffers() == 10, "packet buffer: ten keys fit");
        check(!many.buffer_packet(99, a, sizeof(a)), "packet buffer: the eleventh key is refused");
        many.clear_buffer(3);
        check(many.get_num_active_buffers() == 9 && many.buffer_packet(99, a, sizeof(a)), "packet buffer: clear_buffer frees a slot for a new key");
        many.clear_buffer(1234); // no such key: no-op
        check(many.get_num_active_buffers() == 10, "packet buffer: clearing an unknown key is a no-op");
        many.clear_all();
        check(many.get_num_active_buffers() == 0, "packet buffer: clear_all");
    }
}

struct TypeInterceptor : PacketInterceptor
{
    uchar m_first;
    uchar m_last;
    TypeInterceptor(uchar first, uchar last) : m_first(first), m_last(last) {}
    bool accept_packet(Socket*, const Addr&, void*, uint, uchar type) override { return type >= m_first && type <= m_last; }
};

void test_packet_interceptor()
{
    // The router offers non-DTLS packets to the interceptors in order until one accepts (NAT traversal 10..19, QoS 40..49).
    TypeInterceptor nat(10, 19);
    TypeInterceptor qos(40, 49);
    PacketInterceptor* interceptors[] = {&nat, &qos};
    const Addr from;
    auto offered = [&](uchar type) {
        for (PacketInterceptor* interceptor : interceptors)
            if (interceptor->accept_packet(nullptr, from, nullptr, 0, type)) return true;
        return false;
    };
    check(offered(10) && offered(19) && offered(40) && offered(49), "interceptor: the NAT (10..19) and QoS (40..49) ranges are accepted");
    check(!offered(9) && !offered(20) && !offered(39) && !offered(50) && !offered(1) && !offered(6), "interceptor: other types are not accepted");
}

void test_common_addr_table()
{
    DwCommonAddrTable table;
    const SecurityID id1 = make_id(1);
    const SecurityID id2 = make_id(50);

    check(table.find_group(id1) < 0, "table: no group before registration");
    const Endpoint endpoint(make_ca("10.0.0.1"), id1);
    const char* error = nullptr;
    check(table.register_endpoint(endpoint, &error) == 0 && error != nullptr, "table: an endpoint of an unregistered security id is refused");
    check(table.register_group(id1) == nullptr && table.find_group(id1) >= 0, "table: register_group");
    check(table.register_group(id1) == nullptr, "table: registering a group twice is only a warning");
    check(table.find_group(id1) == static_cast<int>(DwCommonAddrTable::kMaxGroups) - 1, "table: the highest free group is used first (retail scan)");
    table.register_group(id2);
    check(table.find_group(id2) == static_cast<int>(DwCommonAddrTable::kMaxGroups) - 2, "table: the next group is the next lower index");

    error = nullptr;
    const uint address = table.register_endpoint(endpoint, &error);
    check(address != 0 && error == nullptr, "table: register_endpoint returns a pseudo address");
    check(((address & 0xff) != 0) && ((address >> 24) != 0), "table: the pseudo address never has a zero first or last octet");
    uint group_index = 0;
    uint slot_index = 0;
    check(table.from_in_addr(address, &group_index, &slot_index) && static_cast<int>(group_index) == table.find_group(id1) &&
            table.get_slot(slot_index).m_addr.get() == endpoint.get_common_addr().get(),
        "table: the pseudo address resolves back to the group and the common address (RECOVERY FIX: slot index from the table)");
    check(table.register_endpoint(endpoint, &error) == address, "table: registering the same endpoint again returns the same address");
    check(table.to_in_addr(group_index, slot_index) == address, "table: to_in_addr is deterministic");

    // A second peer in the same group gets a different slot / address.
    const Endpoint other(make_ca("10.0.0.2"), id1);
    const uint other_address = table.register_endpoint(other, &error);
    check(other_address != 0 && other_address != address, "table: a second peer gets its own address");

    // Same peer under another security id: another group.
    const Endpoint other_group(make_ca("10.0.0.1"), id2);
    const uint other_group_address = table.register_endpoint(other_group, &error);
    uint g2 = 0;
    uint s2 = 0;
    check(other_group_address != 0 && table.from_in_addr(other_group_address, &g2, &s2) && g2 != group_index,
        "table: the same common address under another security id lives in another group");

    // Garbage and stale addresses do not resolve.
    check(!table.from_in_addr(0, &group_index, &slot_index) && !table.from_in_addr(0x7f000001u, &group_index, &slot_index),
        "table: unregistered addresses do not resolve");

    // deregister_endpoint frees the slot; the old address stops resolving once the slot is reused (use count).
    check(table.deregister_endpoint(other) == nullptr && !table.from_in_addr(other_address, &group_index, &slot_index),
        "table: deregister_endpoint frees the slot");
    check(table.deregister_endpoint(other) != nullptr, "table: deregistering twice reports an error");
    const uint reused = table.register_endpoint(other, &error);
    check(reused != 0 && reused != other_address && !table.from_in_addr(other_address, &group_index, &slot_index) &&
            table.from_in_addr(reused, &group_index, &slot_index),
        "table: a re-registered slot gets a new use count, the old address stays invalid");

    // unregister_group drops the group's slots and invalidates its addresses (the group use count advances).
    check(table.unregister_group(id1) == nullptr && table.find_group(id1) < 0 && !table.from_in_addr(address, &group_index, &slot_index) &&
            !table.from_in_addr(reused, &group_index, &slot_index),
        "table: unregister_group frees the group and invalidates its addresses");
    check(table.from_in_addr(other_group_address, &group_index, &slot_index), "table: the other group is unaffected");
    check(table.deregister_endpoint(endpoint) != nullptr, "table: deregistering from an unregistered group reports an error");

    // check_connections frees the slots nobody else references.
    {
        DwCommonAddrTable checked;
        checked.register_group(id1);
        Reference<CommonAddr> held = make_ca("10.1.1.1");
        checked.register_endpoint(Endpoint(held, id1), &error);
        checked.register_endpoint(Endpoint(make_ca("10.1.1.2"), id1), &error); // only the table references this address
        check(checked.check_connections() == 1, "table: check_connections frees the slot nobody else references and keeps the held one");
        held.reset();
        check(checked.check_connections() == 0, "table: the slot is freed once the last outside reference is gone");
    }

    // clear_slots frees everything but leaves the groups.
    {
        DwCommonAddrTable cleared;
        cleared.register_group(id1);
        const Reference<CommonAddr> held = make_ca("10.2.2.2");
        const uint cleared_address = cleared.register_endpoint(Endpoint(held, id1), &error);
        cleared.clear_slots();
        check(!cleared.from_in_addr(cleared_address, &group_index, &slot_index) && cleared.find_group(id1) >= 0 &&
                cleared.get_active_group_ids().size() == 1,
            "table: clear_slots frees the slots, the group stays");
    }

    // 64 groups, then the table is full.
    {
        DwCommonAddrTable full;
        bool all = true;
        for (uint index = 0; index < DwCommonAddrTable::kMaxGroups; ++index) all = all && full.register_group(make_id(static_cast<uchar>(index * 3))) == nullptr;
        check(all && full.get_active_group_ids().size() == 64, "table: 64 groups can be registered");
        check(full.register_group(make_id(200)) != nullptr, "table: the 65th group is refused with an error text");
    }
}
} // namespace

int main()
{
    test_bandwidth_arbitrator();
    test_router_config();
    test_addr_handle();
    test_address_map();
    test_security_key_map();
    test_packet_buffer();
    test_packet_interceptor();
    test_common_addr_table();
    if (failures == 0) std::printf("c3a router tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
