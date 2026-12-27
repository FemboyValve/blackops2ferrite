// DEMONWARE platform adapter, part 3: Connections for game traffic over dwNet (the socket router: NAT traversal, DTLS, datagrams).
//
// Retail has ONE socket and no connection or purpose concept above it (recomp PacketEventPump, Engine/Src/Core/PacketEventPump.cpp:55-92: Sys_GetPacket -> CL_PacketEvent /
// SV_PacketEvent, which split by packet CONTENT). The engine ABI has logical connections of one purpose each. This adapter maps them like this:
//   * One dwNet association (a pseudo netadr of the endpoint table, dw_net.hpp) can carry several logical connections, one per purpose ("party", "game").
//   * Every packet leaves framed like Sys_SendPacket (007119d0) frames it and arrives unframed like Sys_GetPacket (00711680): platform_wire.hpp.
//   * An inbound packet is routed by wire::classify_purpose to the connection of that purpose on the sender's association. When there is none and the purpose is
//     listened on (listen), an INCOMING connection is created (the engine's accept policy decides: accept / reject); when it is not listened on the packet goes to
//     the only connection of the association, if any (retail has no demux boundary), else it is dropped.
//   * Retail has no accept step either: a peer's association exists when its security id was registered (dwRegisterSecIDAndKey) and its DTLS hello arrived. The
//     accept policy here is the engine's, applied after the router already authenticated the security id.
// connect()      registers the peer's security id / key (the join token carried by the endpoint id, see platform_internal.hpp), turns its common
//                address into a pseudo address (DwNet::common_addr_to_netadr) and completes when the router's connection task is Complete.
//                A 45 byte peer id (security id + common address, the id of an INCOMING peer) reuses the key registered by the session join.
// send_batch()   frames (platform_wire.hpp) and DwNet::send_to (unreliable datagrams; retail has no reliable lane either: the netchan resends).
// receive_any()  DwNet::recv_from, unframe, route (above).
// Not provided (NotSupported): lanes, reliable messages, ping estimation, local_location.
#include "platform_internal.hpp"

#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstring>

#if defined(_WIN32)
#include <winsock2.h>
#include <ws2tcpip.h>
#else
#include <netinet/in.h>
#include <sys/socket.h>
#endif

namespace online_demonware
{
namespace detail
{
namespace
{
constexpr uint64_t kRejectSilenceUs = 5ull * 1000ull * 1000ull;

PlatformState& st(DemonwarePlatform& p) { return p.state(); }

// What a payload is, for the packet logs: the command word of a connectionless packet (letters, digits and a few symbols only, at most 16 characters) or "netchan".
// Never an address.
std::string describe_payload(const uint8_t* data, uint32_t size)
{
    if (size > 4 && data[0] == 0xff && data[1] == 0xff && data[2] == 0xff && data[3] == 0xff)
    {
        std::string word;
        for (uint32_t i = 4; i < size && word.size() < 16; ++i)
        {
            const char c = static_cast<char>(data[i]);
            if (c == ' ' || c == 0 || c == '\n') break;
            word.push_back((c >= 0x21 && c < 0x7f) ? c : '?');
        }
        return "oob '" + word + "'";
    }
    return "netchan";
}

// The local common address we advertise (it travels in every DTLS cookie echo; the host maps our packets to it, dwNetadrToCommonAddr 00533f20) next to the port the game socket
// really uses. A public port that differs from the bound port is normal behind a NAT (the discovery server reports the mapped one); a local port that differs is a bug.
// Ports and the NAT type only, never an address.
void log_local_identity(PlatformState& s)
{
    bd::NetImpl& net = bd::NetImpl::get_instance();
    const bd::Reference<bd::CommonAddr> local = net.get_local_common_addr();
    int bound_port = -1;
    if (net.get_params().m_socket != nullptr)
    {
        sockaddr_in name{};
#if defined(_WIN32)
        int length = static_cast<int>(sizeof(name));
#else
        socklen_t length = sizeof(name);
#endif
        if (::getsockname(static_cast<decltype(::socket(0, 0, 0))>(net.get_params().m_socket->get_handle()), reinterpret_cast<sockaddr*>(&name), &length) == 0) bound_port = ntohs(name.sin_port);
    }
    std::string text = "local identity: socket bound port " + std::to_string(bound_port) + ", game port " + std::to_string(net.get_params().m_gamePort);
    if (local)
    {
        text += ", advertised nat type " + std::to_string(static_cast<int>(local->get_nat_type())) + ", public address " +
            (local->get_public_addr().get_address().is_valid() ? "present port " + std::to_string(local->get_public_addr().get_port()) : std::string("ABSENT")) + ", local ports";
        const auto& locals = local->get_local_addrs();
        for (bd::uint i = 0; i < locals.size(); ++i) text += " " + std::to_string(locals[i].get_port());
    }
    else
    {
        text += ", NO local common address";
    }
    s.log(FERRITE_ONLINE_LOG_INFO, text);
}

const char* task_text(bd::DwTaskResult status)
{
    return status == bd::DwTaskResult::Complete ? "connected" : status == bd::DwTaskResult::Error ? "failed or lost" : "pending";
}

ConnectionEntry* find_entry(PlatformState& s, FerriteOnlineConnection handle)
{
    for (ConnectionEntry& e : s.connections)
        if (e.handle == handle) return &e;
    return nullptr;
}

// The entry of the association `adr` that serves `purpose` (a live one: not Closed).
ConnectionEntry* find_entry_by_adr_purpose(PlatformState& s, const bd::DwNetAdr& adr, wire::Purpose purpose)
{
    for (ConnectionEntry& e : s.connections)
        if (e.state != ConnState::Closed && e.adr.m_inaddr == adr.m_inaddr && e.purpose == purpose) return &e;
    return nullptr;
}

ConnectionEntry* find_any_entry_by_adr(PlatformState& s, const bd::DwNetAdr& adr)
{
    for (ConnectionEntry& e : s.connections)
        if (e.state != ConnState::Closed && e.adr.m_inaddr == adr.m_inaddr) return &e;
    return nullptr;
}

// True when a live entry other than `handle` uses the same dwNet association: the association must stay open for it.
bool association_shared(PlatformState& s, const ConnectionEntry& entry)
{
    for (const ConnectionEntry& e : s.connections)
        if (e.handle != entry.handle && e.state != ConnState::Closed && e.adr.m_inaddr == entry.adr.m_inaddr) return true;
    return false;
}

void drop_entry(PlatformState& s, FerriteOnlineConnection handle, bool close_in_net)
{
    for (size_t i = 0; i < s.connections.size(); ++i)
        if (s.connections[i].handle == handle)
        {
            if (close_in_net && s.net_started && !association_shared(s, s.connections[i])) bd::DwNet::get_instance().close_connection(s.connections[i].adr);
            s.connections.erase(s.connections.begin() + static_cast<std::ptrdiff_t>(i));
            return;
        }
}

PayloadBuilder connection_payload(const ConnectionEntry& e, uint32_t close_reason, const char* close_text)
{
    PayloadBuilder b;
    const uint32_t at = b.reserve_struct<FerriteOnlineConnectionPayload>();
    FerriteOnlineConnectionPayload payload{};
    payload.connection = e.handle;
    payload.endpoint = b.add_bytes(&e.endpoint, sizeof(e.endpoint));
    payload.close_reason = close_reason;
    if (close_text != nullptr) payload.close_text = b.add_string(close_text);
    b.write(at, payload);
    return b;
}

// True when another entry of the same association already sent the probe (one probe per association).
bool association_shared_probed(PlatformState& s, const ConnectionEntry& entry)
{
    for (const ConnectionEntry& e : s.connections)
        if (e.handle != entry.handle && e.probed && e.adr.m_inaddr == entry.adr.m_inaddr) return true;
    return false;
}

void move_pending_to_received(PlatformState& s, ConnectionEntry& e)
{
    for (std::vector<uint8_t>& data : e.pending)
    {
        ReceivedMessage message;
        message.connection = e.handle;
        message.receive_group = e.receive_group;
        message.data = std::move(data);
        s.received.push_back(std::move(message));
    }
    e.pending.clear();
}

bool recently_rejected(PlatformState& s, uint32_t in_addr, wire::Purpose purpose)
{
    for (size_t i = 0; i < s.rejected_peers.size();)
    {
        if (s.rejected_peers[i].until_us <= s.now_us) { s.rejected_peers.erase(s.rejected_peers.begin() + static_cast<std::ptrdiff_t>(i)); continue; }
        if (s.rejected_peers[i].in_addr == in_addr && s.rejected_peers[i].purpose == purpose) return true;
        ++i;
    }
    return false;
}

// The endpoint of an inbound peer: a PLATFORM_PEER whose id is [security id 8][serialized common address 37] (the key is never part of an identity).
bool make_incoming_endpoint(PlatformState& s, const bd::DwNetAdr& adr, wire::Purpose purpose, FerriteOnlineEndpoint* endpoint, bd::SecurityID* sec_id)
{
    uint8_t common_addr[bd::CommonAddr::kSerializedSize] = {};
    bd::SecurityID id;
    if (!bd::DwNet::get_instance().netadr_to_common_addr(adr, common_addr, &id)) return false; // dwNetadrToCommonAddr 00533f20
    std::vector<uint8_t> bytes(kPeerIdSize);
    std::memcpy(bytes.data(), id.ab, 8);
    std::memcpy(bytes.data() + 8, common_addr, bd::CommonAddr::kSerializedSize);
    std::memset(endpoint, 0, sizeof(*endpoint));
    endpoint->struct_size = sizeof(*endpoint);
    endpoint->kind = FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER;
    endpoint->id = make_peer_id(s.platform_index, bytes);
    std::strncpy(endpoint->purpose, wire::purpose_name(purpose), sizeof(endpoint->purpose) - 1);
    *sec_id = id;
    return true;
}

// One unframed payload of the association `adr`: routes it to a connection (see the file banner).
void route_inbound(PlatformState& s, const bd::DwNetAdr& adr, int sender_netsrc, std::vector<uint8_t>&& payload)
{
    const wire::Purpose purpose = wire::classify_purpose(payload.data(), static_cast<uint32_t>(payload.size()));
    for (ConnectionEntry& e : s.connections)
        if (e.state != ConnState::Closed && e.adr.m_inaddr == adr.m_inaddr) e.peer_netsrc = sender_netsrc;
    ConnectionEntry* target = find_entry_by_adr_purpose(s, adr, purpose);
    // Reports an inbound association as a connection of `as_purpose` (a purpose listened on) to the engine's accept policy. False when it cannot be reported (the peer was
    // rejected a moment ago, or its address is unknown to dwNet).
    const auto open_incoming = [&](wire::Purpose as_purpose, uint32_t group) -> bool
    {
        if (recently_rejected(s, adr.m_inaddr, as_purpose)) return false;
        ConnectionEntry entry;
        if (!make_incoming_endpoint(s, adr, as_purpose, &entry.endpoint, &entry.sec_id)) return false;
        entry.handle = s.next_connection++;
        entry.adr = adr;
        entry.state = ConnState::Incoming;
        entry.incoming = true;
        entry.purpose = as_purpose;
        entry.receive_group = group;
        entry.peer_netsrc = sender_netsrc;
        entry.started_us = s.now_us;
        entry.pending.push_back(std::move(payload));
        s.connections.push_back(std::move(entry));
        const PayloadBuilder b = connection_payload(s.connections.back(), 0, nullptr);
        s.queue_event(FERRITE_ONLINE_EVENT_CONNECTION_INCOMING, &b);
        s.log(FERRITE_ONLINE_LOG_INFO, std::string("an inbound ") + wire::purpose_name(as_purpose) + " association was reported to the engine's accept policy");
        return true;
    };
    if (target == nullptr)
    {
        const auto listener = s.listeners.find(wire::purpose_name(purpose));
        if (listener != s.listeners.end() && open_incoming(purpose, listener->second)) return;
        target = find_any_entry_by_adr(s, adr); // single socket: no demux boundary, the one connection of the association takes the packet
        if (target == nullptr)
        {
            // Retail has one packet handler for everything (Sys_GetPacket -> CL_PacketEvent), and the other members of a party lobby open associations to us with the lobby's
            // session security id (members dial each other with the session's id and key: cl_voice.cpp:175 and the party rebuild of the secure connection
            // source_part02.cpp:2519, dwCommonAddrToNetadr(member xnaddr, &session.sessionID)); their packets are voice ('vt') and party traffic. A purpose nobody listens
            // for therefore goes to the other listened purpose (the party channel): the handler there ignores what it does not know, like retail.
            const wire::Purpose other = purpose == wire::Purpose::Party ? wire::Purpose::Game : wire::Purpose::Party;
            const auto fallback = s.listeners.find(wire::purpose_name(other));
            if (fallback != s.listeners.end() && open_incoming(other, fallback->second)) return;
            s.log(FERRITE_ONLINE_LOG_INFO, std::string("recv: a ") + wire::purpose_name(purpose) + " packet of an association nobody connected to or listens for was dropped");
            return;
        }
    }
    if (target->state == ConnState::Connected)
    {
        ReceivedMessage message;
        message.connection = target->handle;
        message.receive_group = target->receive_group;
        message.data = std::move(payload);
        s.received.push_back(std::move(message));
    }
    else if (target->pending.size() < kMaxPendingInbound)
    {
        target->pending.push_back(std::move(payload)); // Incoming (not accepted yet) or Connecting: delivered when it is Connected
    }
}

// Sys_GetPacket over dwRecvFrom (005338f0): every datagram of the router, unframed and routed. At most 256 per call (the pump runs every frame).
void drain_inbound(PlatformState& s)
{
    if (!s.net_started) return;
    bd::DwNet& net = bd::DwNet::get_instance();
    std::vector<uint8_t> buffer(0x500);
    for (uint32_t drained = 0; drained < 256; ++drained)
    {
        bd::DwNetAdr adr;
        const int size = net.recv_from(&adr, buffer.data(), static_cast<bd::uint>(buffer.size()));
        if (size <= 0) break;
        wire::Unframed frame;
        if (!wire::unframe_packet(buffer.data(), static_cast<uint32_t>(size), &frame)) // retail: Sys_GetPacket returns no packet (bad nibbles / checksum)
        {
            std::string why = "too short";
            if (size >= static_cast<int>(wire::kHeaderSize + wire::kChecksumSize))
            {
                const uint32_t payload_length = static_cast<uint32_t>(size) - wire::kHeaderSize - wire::kChecksumSize;
                const uint16_t expected = wire::sys_checksum(buffer.data() + wire::kHeaderSize, payload_length);
                why = "nibbles 0x" + wire::to_hex_lower(buffer.data() + 2, 1) + ", checksum computed " + std::to_string(expected) + ", stored bytes " +
                    wire::to_hex_lower(buffer.data() + wire::kHeaderSize + payload_length, 2);
            }
            s.log(FERRITE_ONLINE_LOG_INFO, "recv: a " + std::to_string(size) + " byte datagram was DROPPED by the Sys_GetPacket checks (" + why + "; bytes " +
                wire::to_hex_lower(buffer.data(), static_cast<uint32_t>(std::min(size, 64))) + ")");
            continue;
        }
        s.log(FERRITE_ONLINE_LOG_INFO, "recv: " + describe_payload(buffer.data() + frame.payload_offset, frame.payload_length) + ", payload " + std::to_string(frame.payload_length) + " bytes, nibbles target " +
            std::to_string(frame.target_netsrc) + " source " + std::to_string(frame.source_netsrc));
        route_inbound(s, adr, frame.source_netsrc,
            std::vector<uint8_t>(buffer.begin() + frame.payload_offset, buffer.begin() + frame.payload_offset + frame.payload_length));
    }
}
} // namespace

uint32_t connections_listen(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineStr purpose, uint32_t receive_group)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0 || purpose.data == nullptr || purpose.size == 0 || purpose.size > 32) return FERRITE_ONLINE_INVALID_ARGUMENT;
    s.listeners[to_string(purpose)] = receive_group;
    return FERRITE_ONLINE_OK;
}

uint32_t connections_stop_listening(DemonwarePlatform& p, FerriteOnlineContext context, FerriteOnlineStr purpose)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return s.listeners.erase(to_string(purpose)) != 0 ? FERRITE_ONLINE_OK : FERRITE_ONLINE_NOT_FOUND;
}

// local_location: the opaque location of this machine on the transport = the serialized local common address (37 bytes: local addresses, the NAT mapped public address and the NAT
// type), exactly as retail's dwGetLocalCommonAddr + bdCommonAddr::serialize put it into an XNADDR (Xenon_GetXNAddr 00712980). A game publishes it to the peers that must dial it
// (the party member list); the bytes are the address a peer's cookie echo carries. Not available (SERVICE_UNAVAILABLE) before the network layer finished starting online.
uint32_t connections_local_location(DemonwarePlatform& p, FerriteOnlineContext context, uint8_t* buffer, uint32_t capacity, uint32_t* needed)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (needed != nullptr) *needed = bd::CommonAddr::kSerializedSize;
    if (!s.net_started) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    const bd::Reference<bd::CommonAddr> local = bd::DwNet::get_instance().get_local_common_addr();
    if (!local) return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    if (buffer == nullptr || capacity < bd::CommonAddr::kSerializedSize) return FERRITE_ONLINE_INVALID_ARGUMENT;
    local->serialize(buffer);
    return FERRITE_ONLINE_OK;
}

uint32_t connections_accept(DemonwarePlatform& p, FerriteOnlineConnection connection)
{
    PlatformState& s = st(p);
    ConnectionEntry* entry = find_entry(s, connection);
    if (entry == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (entry->state != ConnState::Incoming) return FERRITE_ONLINE_INVALID_ARGUMENT;
    entry->state = ConnState::Connected;
    move_pending_to_received(s, *entry);
    const PayloadBuilder b = connection_payload(*entry, 0, nullptr);
    s.queue_event(FERRITE_ONLINE_EVENT_CONNECTION_CONNECTED, &b);
    return FERRITE_ONLINE_OK;
}

uint32_t connections_reject(DemonwarePlatform& p, FerriteOnlineConnection connection, uint32_t)
{
    PlatformState& s = st(p);
    ConnectionEntry* entry = find_entry(s, connection);
    if (entry == nullptr) return FERRITE_ONLINE_NOT_FOUND;
    if (entry->state != ConnState::Incoming) return FERRITE_ONLINE_INVALID_ARGUMENT;
    RejectedPeer rejected;
    rejected.in_addr = entry->adr.m_inaddr;
    rejected.purpose = entry->purpose;
    rejected.until_us = s.now_us + kRejectSilenceUs;
    s.rejected_peers.push_back(rejected); // the peer keeps sending until its own timeout: do not report it to the engine again for a while
    drop_entry(s, connection, true);
    return FERRITE_ONLINE_OK;
}

uint32_t connections_connect(DemonwarePlatform& p, FerriteOnlineRequestId request, FerriteOnlineContext context, FerriteOnlineLocalUser user, const FerriteOnlineEndpoint* remote,
    uint32_t receive_group)
{
    PlatformState& s = st(p);
    if (context != s.context || s.context == 0 || remote == nullptr || remote->struct_size < sizeof(FerriteOnlineEndpoint)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (user != kLocalUserHandle || s.sign_in_state != FERRITE_ONLINE_SIGNED_IN) return FERRITE_ONLINE_NOT_SIGNED_IN;
    if (s.settings.dry_run) { s.log(FERRITE_ONLINE_LOG_INFO, "dry run: the connection is refused (set DryRun to false to allow it)"); return FERRITE_ONLINE_ACCESS_DENIED; }
    if (remote->kind != FERRITE_ONLINE_ENDPOINT_PLATFORM_PEER && remote->kind != FERRITE_ONLINE_ENDPOINT_PLATFORM_SERVER) return FERRITE_ONLINE_NOT_SUPPORTED; // no raw IP endpoints
    if (remote->id.platform != s.platform_index) return FERRITE_ONLINE_INVALID_ARGUMENT;
    JoinToken token;
    bool register_key = true;
    if (remote->id.size == kPeerIdSize)
    {
        // A peer id (a found session's game host, or an inbound peer: make_incoming_endpoint): no key travels with it. The key of a found session was remembered by the
        // search (PlatformState::session_keys); an inbound peer's security id was registered by the session join.
        std::memcpy(token.id.ab, remote->id.bytes, 8);
        std::memcpy(token.common_addr, remote->id.bytes + 8, bd::CommonAddr::kSerializedSize);
        const auto key = s.session_keys.find(std::string(reinterpret_cast<const char*>(token.id.ab), 8));
        if (key != s.session_keys.end()) std::memcpy(token.key.ab, key->second.data(), 16);
        else register_key = false;
    }
    else if (!unpack_join_token(remote->id.bytes, remote->id.size, &token))
    {
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    }
    if (!s.net_started)
    {
        s.log(FERRITE_ONLINE_LOG_WARNING, "connect refused: the network layer is not started (the sign-in has not reached the lobby)");
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    bd::DwNet& net = bd::DwNet::get_instance();
    // Xenon_RegisterRemoteXenon 00712a00. A pair the session join (or an earlier connect) registered already is fine; only a different key for a known id fails.
    if (register_key && !net.ensure_sec_id_and_key(token.id, token.key))
    {
        s.log(FERRITE_ONLINE_LOG_WARNING, "connect refused: the security id is registered with another key");
        return FERRITE_ONLINE_SERVICE_UNAVAILABLE;
    }
    ConnectionEntry entry;
    if (!net.common_addr_to_netadr(&entry.adr, token.common_addr, token.id)) return FERRITE_ONLINE_NETWORK_ERROR;
    wire::Purpose purpose = wire::Purpose::Game;
    (void)wire::purpose_from_name(remote->purpose, &purpose); // other purposes ride the game class (the retail wire has two)
    if (find_entry_by_adr_purpose(s, entry.adr, purpose) != nullptr) return FERRITE_ONLINE_BUSY; // one logical connection per (peer, purpose)
    entry.handle = s.next_connection++;
    entry.request = request;
    entry.sec_id = token.id;
    entry.receive_group = receive_group;
    entry.endpoint = *remote;
    entry.purpose = purpose;
    entry.started_us = s.now_us;
    static bool identity_logged = false;
    if (!identity_logged) { identity_logged = true; log_local_identity(s); }
    s.log(FERRITE_ONLINE_LOG_INFO, "connect conn " + std::to_string(entry.handle) + " " + wire::purpose_name(purpose) + ": association started (key " + (register_key ? "registered" : "not registered") + "), group " + std::to_string(receive_group));
    s.connections.push_back(entry);
    return FERRITE_ONLINE_PENDING;
}

void connections_close(DemonwarePlatform& p, FerriteOnlineConnection connection, uint32_t reason, FerriteOnlineStr text)
{
    PlatformState& s = st(p);
    if (const ConnectionEntry* entry = find_entry(s, connection))
        s.log(FERRITE_ONLINE_LOG_INFO, "close conn " + std::to_string(connection) + " " + wire::purpose_name(entry->purpose) + " BY THE ENGINE (reason " + std::to_string(reason) + ", '" + to_string(text) + "') after " +
            std::to_string((s.now_us - entry->started_us) / 1000ull) + " ms");
    drop_entry(s, connection, true);
}

uint32_t connections_remote_identity(DemonwarePlatform&, FerriteOnlineConnection, FerriteOnlineUserId*)
{
    return 0; // the transport authenticates the security id / key pair, not a user identity (no TRANSPORT_IDENTITY capability)
}

void connections_send_batch(DemonwarePlatform& p, FerriteOnlineContext, const FerriteOnlineOutgoingMessage* messages, uint32_t count, uint32_t* out_results)
{
    PlatformState& s = st(p);
    bd::DwNet& net = bd::DwNet::get_instance();
    for (uint32_t i = 0; i < count; ++i)
    {
        uint32_t result = FERRITE_ONLINE_OK;
        ConnectionEntry* entry = find_entry(s, messages[i].connection);
        if (entry == nullptr) result = FERRITE_ONLINE_NOT_FOUND;
        else if (entry->state != ConnState::Connected) result = FERRITE_ONLINE_BUSY;
        else if ((messages[i].flags & FERRITE_ONLINE_SEND_RELIABLE) != 0) result = FERRITE_ONLINE_NOT_SUPPORTED; // no reliable lane over dwNet (nor in retail)
        else
        {
            // Sys_SendPacket (007119d0, win_net.cpp:659) frames [target << 4 | sock]. sock: the client half of a process sends with NS_CLIENT1 + controller (the join request, 0057 97e0:
            // Com_ControllerIndex_GetNetworkID), the host half with NS_MAXCLIENTS (partyhost.cpp: every reply is NET_OutOfBandPrint(NS_MAXCLIENTS, ...)); so NS_SERVER on a connection
            // the peer opened, else NS_CLIENT1. target: the localNetID of the peer's netadr; PartyProber_Connect (0050daf0, source_part92.cpp:880) sets NS_MAXCLIENTS (4) for a host we
            // dial, and later packets carry the netsrc the peer sent from.
            const uint8_t source = entry->incoming ? wire::kNsServer : wire::kNsClient1;
            const uint8_t fallback_target = entry->incoming ? wire::kNsClient1 : wire::kNsServer;
            const uint8_t target = entry->peer_netsrc >= 0 ? static_cast<uint8_t>(entry->peer_netsrc) : fallback_target;
            std::vector<uint8_t> framed;
            if (!wire::frame_packet(source, target, messages[i].data, messages[i].size, bd::kDwMaxSendPayload, &framed))
            {
                result = FERRITE_ONLINE_INVALID_ARGUMENT;
            }
            else
            {
                const int sent = net.send_to(static_cast<bd::uint>(framed.size()), framed.data(), entry->adr);
                s.log(FERRITE_ONLINE_LOG_INFO, "send conn " + std::to_string(entry->handle) + " " + wire::purpose_name(entry->purpose) + ": " + describe_payload(messages[i].data, messages[i].size) + ", payload " +
                    std::to_string(messages[i].size) + " bytes, framed " + std::to_string(framed.size()) + ", nibbles target " + std::to_string(target) + " source " + std::to_string(source) + ", dwSendTo -> " + std::to_string(sent));
                if (sent > 0) result = FERRITE_ONLINE_OK;
                else if (sent == 0) result = FERRITE_ONLINE_BUSY; // connection still pending, nothing sent
                else result = FERRITE_ONLINE_NETWORK_ERROR;       // -10 connection lost (the pump reports the close), other negative: not ready / unknown address
            }
        }
        if (out_results != nullptr) out_results[i] = result;
    }
}

uint32_t connections_receive_any(DemonwarePlatform& p, FerriteOnlineContext, uint32_t receive_group, FerriteOnlineIncomingMessage* out, uint32_t capacity)
{
    PlatformState& s = st(p);
    drain_inbound(s);
    uint32_t written = 0;
    for (auto it = s.received.begin(); it != s.received.end() && written < capacity;)
    {
        if (it->receive_group != receive_group) { ++it; continue; }
        const uint64_t handle = s.next_message_handle++;
        std::vector<uint8_t>& storage = s.outstanding[handle];
        storage = std::move(it->data);
        FerriteOnlineIncomingMessage& m = out[written++];
        std::memset(&m, 0, sizeof(m));
        m.connection = it->connection;
        m.data = storage.data();
        m.size = static_cast<uint32_t>(storage.size());
        m.platform_handle = handle;
        it = s.received.erase(it);
    }
    return written;
}

void connections_release(DemonwarePlatform& p, const FerriteOnlineIncomingMessage* messages, uint32_t count)
{
    PlatformState& s = st(p);
    for (uint32_t i = 0; i < count; ++i) s.outstanding.erase(messages[i].platform_handle);
}

void connections_flush(DemonwarePlatform&, FerriteOnlineConnection) {} // dwNet sends immediately

uint32_t connections_status(DemonwarePlatform& p, FerriteOnlineConnection connection, FerriteOnlineConnectionStatus* out)
{
    PlatformState& s = st(p);
    ConnectionEntry* entry = find_entry(s, connection);
    // ABI: status returns 1 when it filled `out` and 0 for an unknown connection (the engine maps 0 to "no status", OnlineServices::connection_status, online_data_plane.cpp:840-851).
    // It returned FERRITE_ONLINE_OK (0) on success, so the engine reported NO status for every connection: the party channel treats "unreported" as usable, but the game
    // channel (T6PlatformDatagram.Service) waits for a Connected state and never saw one.
    if (entry == nullptr || out == nullptr) return 0;
    std::memset(out, 0, sizeof(*out));
    out->struct_size = sizeof(*out);
    out->state = entry->state == ConnState::Incoming ? static_cast<uint32_t>(FERRITE_ONLINE_CONNECTION_CONNECTING) : static_cast<uint32_t>(entry->state);
    out->quality = entry->state == ConnState::Connected ? 1.0f : 0.0f;
    return 1;
}

void connections_pump(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (!s.net_started) return;
    drain_inbound(s); // reports inbound associations as INCOMING events even when nobody polls receive_any
    bd::DwNet& net = bd::DwNet::get_instance();
    for (size_t i = 0; i < s.connections.size();)
    {
        ConnectionEntry& e = s.connections[i];
        const bd::DwTaskResult status = net.get_connection_task_status(e.adr);
        if (static_cast<int>(status) != e.last_task_status)
        {
            e.last_task_status = static_cast<int>(status);
            s.log(FERRITE_ONLINE_LOG_INFO, "association of conn " + std::to_string(e.handle) + " " + wire::purpose_name(e.purpose) + (e.incoming ? " (inbound)" : "") + ": " + task_text(status) + " after " +
                std::to_string((s.now_us - e.started_us) / 1000ull) + " ms");
        }
        if (e.state == ConnState::Connecting)
        {
            if (status == bd::DwTaskResult::Complete)
            {
                e.state = ConnState::Connected;
                const FerriteOnlineRequestId request = e.request;
                if (s.settings.probe_after_association && !e.probed && !association_shared_probed(s, e))
                {
                    e.probed = true;
                    const uint8_t zeros[6] = {0, 0, 0, 0, 0, 0}; // not 0xFFFFFFFF: the host answers a non-connectionless packet from an unknown address with "disconnect"
                    std::vector<uint8_t> framed;
                    if (wire::frame_packet(wire::kNsClient1, wire::kNsServer, zeros, sizeof(zeros), bd::kDwMaxSendPayload, &framed))
                    {
                        const int sent = net.send_to(static_cast<bd::uint>(framed.size()), framed.data(), e.adr);
                        s.log(FERRITE_ONLINE_LOG_INFO, "transport probe: 6 zero bytes sent over the association of conn " + std::to_string(e.handle) + " (framed " + std::to_string(framed.size()) + ", dwSendTo -> " + std::to_string(sent) +
                            "); a connectionless 'disconnect' reply proves DTLS DATA and the Sys framing, silence means the host drops our DATA");
                    }
                }
                e.request = 0;
                move_pending_to_received(s, e);
                const PayloadBuilder b = connection_payload(e, 0, nullptr);
                s.queue_completion(request, make_result(FERRITE_ONLINE_OK), &b);
            }
            else if (status == bd::DwTaskResult::Error || (s.now_us - e.started_us) / 1000ull > 30000ull)
            {
                const bool timeout = status != bd::DwTaskResult::Error;
                s.queue_completion(e.request, make_result(timeout ? FERRITE_ONLINE_TIMEOUT : FERRITE_ONLINE_NETWORK_ERROR, "the peer connection could not be established", 0, true));
                const FerriteOnlineConnection handle = e.handle;
                drop_entry(s, handle, true);
                continue; // the vector shrank: do not advance
            }
        }
        else if ((e.state == ConnState::Connected || e.state == ConnState::Incoming) && status == bd::DwTaskResult::Error)
        {
            e.state = ConnState::Closed;
            e.pending.clear();
            PayloadBuilder b = connection_payload(e, 0, "connection lost");
            s.queue_event(FERRITE_ONLINE_EVENT_CONNECTION_CLOSED, &b);
        }
        ++i;
    }
}

void connections_cancel(DemonwarePlatform& p, FerriteOnlineRequestId request)
{
    PlatformState& s = st(p);
    for (const ConnectionEntry& e : s.connections)
        if (e.request == request && request != 0)
        {
            drop_entry(s, e.handle, true); // the engine already completed the request as Cancelled
            return;
        }
}

void connections_shutdown(DemonwarePlatform& p)
{
    PlatformState& s = st(p);
    if (s.net_started)
        for (const ConnectionEntry& e : s.connections) bd::DwNet::get_instance().close_connection(e.adr);
    s.connections.clear();
    s.received.clear();
    s.outstanding.clear();
    s.listeners.clear();
    s.rejected_peers.clear();
}
} // namespace detail
} // namespace online_demonware
