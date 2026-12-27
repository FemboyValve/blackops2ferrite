#include "bd/socket/nat_trav_client.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/common_addr_info.hpp"
#include "bd/core/h_mac_sha1.hpp"
#include "bd/core/mutex.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/socket/service_bandwidth_arbitrator.hpp"

#include <cstring>
#include <vector>

namespace online_demonware::bd
{
namespace
{
// bdNATTravClient::m_cachedTraversals / m_nextCachedTraversal / m_cacheFull / m_cacheLock (statics of the recomp class).
struct CachedTraversal
{
    uint m_remoteAddressHash = 0;
    Addr m_realAddress;
};

Mutex& cache_lock()
{
    static Mutex lock;
    return lock;
}

CachedTraversal g_cachedTraversals[NATTravClient::kCacheSize];
uint g_nextCachedTraversal = 0;
bool g_cacheFull = false;

constexpr float kKeepAliveInterval = 15.0f;   // seconds between keep alives to the introducers (retail double 15.0)
constexpr float kThrottledMaxAge = 20.0f;     // a throttled request pending longer than this fails
constexpr float kResendInterval = 0.9f;       // retail double 0x3fecccccc0000000 compared as float
constexpr uint kUdpOverhead = 0x1c;           // bytes added to every throttled send for the bandwidth arbitrator
constexpr uint kPacketBufferSize = 0x508;
} // namespace

NATTravClient::NATTravClient()
    : m_socket(nullptr), m_bandArb(nullptr), m_secretKey{}, m_status(NATTravClientStatus::Uninitialized), m_simulateNAT(false)
{
}

NATTravClient::~NATTravClient()
{
    // Every traversal still pending fails (listeners are told), then the map is dropped.
    std::vector<NATTravClientData> pending;
    for (auto it = m_callbacks.begin(); it != m_callbacks.end(); ++it) pending.push_back(it->second);
    for (NATTravClientData& data : pending)
    {
        char info[1024];
        CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "NAT traversal to %s failed.", info);
        data.call_on_nat_addr_discovery_failed(data.m_remote);
    }
    m_callbacks.clear();
}

bool NATTravClient::init(Socket* socket, ServiceBandwidthArbitrator* band_arb, const Reference<CommonAddr>& local_common_addr)
{
    if (m_status != NATTravClientStatus::Uninitialized)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Cannot call init multiple times.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "A valid socket pointer is required by this class");
        return false;
    }
    if (band_arb == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "A valid service bandwidth arbitrator pointer is required by this class");
        return false;
    }
    if (local_common_addr.is_null())
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/nat", "A valid local common addr ref is required by this class");
        return false;
    }
    m_bandArb = band_arb;
    m_socket = socket;
    m_localCommonAddr = local_common_addr;
    const bool result = send_keep_alive();
    TrulyRandomImpl::get_instance().get_random_ubyte8(m_secretKey, kSecretKeySize);
    m_status = NATTravClientStatus::Initialized;
    return result;
}

bool NATTravClient::quit()
{
    if (m_status == NATTravClientStatus::Initialized)
    {
        m_socket = nullptr;
        m_bandArb = nullptr;
        m_status = NATTravClientStatus::Uninitialized;
        m_introducers.clear();
        return true;
    }
    if (m_status != NATTravClientStatus::Running) return false;

    // Pending traversals are only logged here; their listeners are told when the client is destroyed.
    for (auto it = m_callbacks.begin(); it != m_callbacks.end(); ++it)
    {
        char info[1024];
        CommonAddrInfo::get_brief_info(it->second.m_remote, info, sizeof(info));
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "NAT traversal to %s failed.", info);
    }
    m_introducers.clear();
    m_socket = nullptr;
    m_bandArb = nullptr;
    m_status = NATTravClientStatus::Uninitialized;
    return true;
}

bool NATTravClient::setup_introducers(const Array<Addr>& introducers)
{
    if (m_status == NATTravClientStatus::Uninitialized) return false;
    if (m_introducers.size() != 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Overwriting existing introducer entries.");
    }
    m_introducers = introducers;
    return true;
}

bool NATTravClient::take_callback(uint key, NATTravClientData* out)
{
    if (!m_callbacks.get(key, out)) return false;
    m_callbacks.remove(key);
    return true;
}

bool NATTravClient::connect(const Reference<CommonAddr>& remote, NATTravListener* listener, bool throttle)
{
    Addr cached;
    if (get_from_cache(remote->get_hash(), &cached))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Cached Nat traversal - skipping 2nd attempt (1st attempt worked)");
        // RECOVERY FIX: the listener receives the remote address and the cached real address.
        listener->on_nat_addr_discovery(remote, cached);
        return true;
    }
    if (m_status == NATTravClientStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Cannot call connect until this class has been initialized.");
        return false;
    }

    const uint key = remote->get_hash();
    NATTravClientData* existing = m_callbacks.find(key);
    if (existing == nullptr)
    {
        NATTravClientData data(m_localCommonAddr, remote, listener);
        data.m_throttled = throttle;
        data.m_age.start();
        char info[1024];
        CommonAddrInfo::get_info(remote, info, sizeof(info));
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Starting NAT trav to %s", info);
        if (!send_stage1(data))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Initial stage 1 send failed. Continuing anyway");
        }
        if (m_callbacks.contains(key))
        {
            BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to put address in map.");
            CommonAddrInfo::get_brief_info(remote, info, sizeof(info));
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
            return false;
        }
        m_callbacks.put(key, data);
        m_status = NATTravClientStatus::Running;
        return true;
    }
    if (existing->m_secondaryListener == nullptr)
    {
        existing->m_secondaryListener = listener;
        return true;
    }
    char info[1024];
    CommonAddrInfo::get_brief_info(remote, info, sizeof(info));
    BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Third connect request to %s. Ignoring.", info);
    return false;
}

void NATTravClient::cancel_connect(const Reference<CommonAddr>& remote)
{
    if (remote.is_null())
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Connect canceled to null common addr ref.");
        return;
    }
    NATTravClientData data;
    if (take_callback(remote->get_hash(), &data))
    {
        data.call_on_nat_addr_discovery_failed(remote);
        return;
    }
    char info[1024];
    CommonAddrInfo::get_brief_info(remote, info, sizeof(info));
    BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Connect canceled to unknown remote host %s. Ignoring.", info);
}

bool NATTravClient::is_connect_in_progress(const Reference<CommonAddr>& remote) const
{
    return m_callbacks.contains(remote->get_hash());
}

bool NATTravClient::connection_allowed(const Reference<CommonAddr>& local, const Reference<CommonAddr>& remote) const
{
    BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Using NAT simulation to determine connectivity.");
    // Retail calls bdConnectionStore::getStatus on both common addrs: a folded getter that reads the NAT type
    // (numerically Open = 1 = "initialized", Moderate = 2 = "shutting down"). Connectivity: either side open, or both moderate.
    const NATType local_type = local->get_nat_type();
    const NATType remote_type = remote->get_nat_type();
    return local_type == NATType::Open || remote_type == NATType::Open ||
        (local_type == NATType::Moderate && remote_type == NATType::Moderate);
}

bool NATTravClient::do_hmac(uint identifier, const Addr& src, const Addr& dest, uchar* data) const
{
    uchar identifier_bytes[4];
    uint offset = 0;
    if (!BytePacker::append_buffer(identifier_bytes, sizeof(identifier_bytes), 0, &offset, &identifier, sizeof(identifier))) return false;

    HMacSHA1 hmac(m_secretKey, kSecretKeySize);
    if (!hmac.process(identifier_bytes, sizeof(identifier_bytes))) return false;

    uchar address_bytes[8];
    offset = 0;
    if (!src.serialize(address_bytes, sizeof(address_bytes), 0, &offset) || !hmac.process(address_bytes, offset)) return false;
    offset = 0;
    if (!dest.serialize(address_bytes, sizeof(address_bytes), 0, &offset) || !hmac.process(address_bytes, offset)) return false;

    uint length = NATTraversalPacket::kHmacSize;
    return hmac.get_data(data, &length);
}

bool NATTravClient::get_from_cache(uint remote_hash, Addr* real_addr)
{
    MutexGuard guard(cache_lock());
    const uint count = g_cacheFull ? kCacheSize : g_nextCachedTraversal;
    for (uint i = 0; i < count; ++i)
    {
        if (g_cachedTraversals[i].m_remoteAddressHash == remote_hash)
        {
            if (real_addr != nullptr) *real_addr = g_cachedTraversals[i].m_realAddress;
            return true;
        }
    }
    return false;
}

void NATTravClient::save_in_cache(uint remote_hash, const Addr& real_addr)
{
    MutexGuard guard(cache_lock());
    g_cachedTraversals[g_nextCachedTraversal].m_remoteAddressHash = remote_hash;
    g_cachedTraversals[g_nextCachedTraversal].m_realAddress = real_addr;
    g_nextCachedTraversal = (g_nextCachedTraversal + 1) % kCacheSize;
    if (g_nextCachedTraversal == 0) g_cacheFull = true;
}

void NATTravClient::clear_cache()
{
    MutexGuard guard(cache_lock());
    for (CachedTraversal& entry : g_cachedTraversals) entry = CachedTraversal();
    g_nextCachedTraversal = 0;
    g_cacheFull = false;
}

bool NATTravClient::send_packet(const Addr& destination, const void* data, uint size)
{
    const int sent = m_socket->send_to(destination, data, size);
    return sent >= 0 && static_cast<uint>(sent) == size;
}

bool NATTravClient::accept_packet(Socket* /*socket*/, const Addr& addr, void* data, uint size, uchar type)
{
    bool accepted = false;
    if (m_status != NATTravClientStatus::Uninitialized && static_cast<uchar>(type - 10) < 10)
    {
        NATTraversalPacket packet;
        uint end_offset = 0;
        if (packet.deserialize(data, size, 0, &end_offset) && packet.get_type() > 9 && packet.get_type() < 0x14)
        {
            receive_from(addr, packet);
            accepted = true;
        }
    }
    return accepted;
}

void NATTravClient::receive_from(const Addr& addr, NATTraversalPacket& packet)
{
    uchar buffer[kPacketBufferSize];
    uint size = 0;
    char text[24];

    switch (packet.get_type())
    {
    case nat_trav_packet_type::kIntroRequest:
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Received server packet in client code.");
        break;

    case nat_trav_packet_type::kIntro:
    {
        // We are the target: answer the requester (packet source address) with a type-12 reply echoing the packet.
        const Addr requester = packet.m_addrSrc;
        packet.set_type(nat_trav_packet_type::kReply);
        if (!packet.serialize(buffer, sizeof(buffer), 0, &size))
        {
            BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Cannot serialize the packet.");
            break;
        }
        const int sent = m_socket->send_to(requester, buffer, size);
        requester.to_string(text, 0x16);
        if (sent < 1)
            BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to send INTRO REPLY to %s. Socket error %i", text, sent);
        else
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "sent INTRO REPLY to %s", text);
        break;
    }

    case nat_trav_packet_type::kReply:
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Received NAT Trav reply.");
        const uint identifier = packet.get_ident();
        uchar expected[NATTraversalPacket::kHmacSize];
        // Retail passes (packet source, packet destination): the same pair the sender hashed.
        if (do_hmac(identifier, packet.get_addr_src(), packet.get_addr_dest(), expected) &&
            std::memcmp(expected, packet.get_hmac(), NATTraversalPacket::kHmacSize) == 0)
        {
            char destination_text[24];
            addr.to_string(text, 0x16);
            packet.get_addr_dest().to_string(destination_text, 0x16);
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "discovered addr for %s: %s", text, destination_text);
            NATTravClientData data;
            if (take_callback(identifier, &data))
            {
                data.call_on_nat_addr_discovery(data.m_remote, addr);
                save_in_cache(data.m_remote->get_hash(), addr);
                return;
            }
            BD_LOG(LogType::Info, "info/", "bdSocket/nat",
                "Failed to find identifier in callback table. This is ok if we have already received a reply for this search.");
            return;
        }
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Packet was tampered with, discarding.");
        break;
    }

    case nat_trav_packet_type::kProbe:
    {
        const uint local_hash = m_localCommonAddr.is_null() ? 0u : m_localCommonAddr->get_hash();
        if (packet.get_ident() == local_hash)
        {
            // A direct probe addressed to us: answer the sender address.
            packet.set_type(nat_trav_packet_type::kReply);
            if (!packet.serialize(buffer, sizeof(buffer), 0, &size))
            {
                BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Cannot serialze the packet.");
                break;
            }
            const int sent = m_socket->send_to(addr, buffer, size);
            addr.to_string(text, 0x16);
            if (sent < 1)
                BD_LOG(LogType::Error, "err/", "bdSocket/nat", "Failed to send INTRO REPLY to %s. Socket error %i", text, sent);
            else
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "sent INTRO REPLY to %s", text);
        }
        else
        {
            addr.to_string(text, 0x16);
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "ignored request from %s", text);
        }
        break;
    }

    default:
        break;
    }
}

bool NATTravClient::send_keep_alive()
{
    bool ok = true;
    m_keepAliveTimer.start();
    if (m_introducers.size() == 0) return ok;

    NATTraversalPacket packet(nat_trav_packet_type::kKeepAlive, 0, Addr(), Addr());
    uchar buffer[kPacketBufferSize];
    uint size = 0;
    if (!packet.serialize(buffer, sizeof(buffer), 0, &size)) return false;
    for (uint i = 0; i < m_introducers.size(); ++i)
    {
        if (!send_packet(m_introducers[i], buffer, size))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Failed to send. Invalid socket?");
            ok = false;
        }
    }
    return ok;
}

bool NATTravClient::send_stage1(NATTravClientData& data)
{
    bool ok = true;
    data.m_lastSent.start();
    if (data.m_throttled && !m_bandArb->allowed_send(kUdpOverhead)) return false;

    data.m_tries += 1;
    const Reference<CommonAddr> local = data.m_local;
    const Reference<CommonAddr> remote = data.m_remote;
    const uint identifier = remote->get_hash();
    const Addr source = local->get_local_addrs().size() != 0 ? local->get_local_addr_by_index(0) : Addr();

    // Every local address of the remote, then its public address when valid.
    Array<Addr> targets = remote->get_local_addrs();
    if (remote->get_public_addr().get_address().is_valid()) targets.push_back(remote->get_public_addr());

    for (uint i = 0; i < targets.size(); ++i)
    {
        const Addr target = targets[i];
        NATTraversalPacket packet(nat_trav_packet_type::kProbe, identifier, source, target);
        uchar hmac[NATTraversalPacket::kHmacSize];
        if (!do_hmac(identifier, packet.get_addr_src(), packet.get_addr_dest(), hmac))
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Failed to do hmac.");
            continue;
        }
        packet.set_hmac(hmac, NATTraversalPacket::kHmacSize);
        uchar buffer[kPacketBufferSize];
        uint size = 0;
        packet.serialize(buffer, sizeof(buffer), 0, &size);
        if (data.m_throttled) m_bandArb->send(packet.get_size() + kUdpOverhead);

        if (m_simulateNAT && !connection_allowed(local, remote))
        {
            char text[24];
            target.to_string(text, 0x16);
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "SIMULATED set INTRO REQ to %s", text);
            ok = true;
            continue;
        }
        if (send_packet(target, buffer, size))
        {
            char text[24];
            target.to_string(text, 0x16);
            BD_LOG(LogType::Info, "info/", "bdSocket/nat", "sent INTRO REQ to %s", text);
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Failed to send. Invalid socket?");
            ok = false;
        }
    }
    return ok;
}

bool NATTravClient::send_stage2(NATTravClientData& data)
{
    if (data.m_throttled && !m_bandArb->allowed_send(kUdpOverhead)) return false;
    data.m_lastSent.start();
    data.m_tries += 1;

    bool ok = true;
    const Reference<CommonAddr> local = data.m_local;
    const Reference<CommonAddr> remote = data.m_remote;
    const uint identifier = remote->get_hash();
    NATTraversalPacket packet(nat_trav_packet_type::kIntroRequest, identifier, local->get_public_addr(), remote->get_public_addr());
    uchar hmac[NATTraversalPacket::kHmacSize];
    if (!do_hmac(identifier, packet.get_addr_src(), packet.get_addr_dest(), hmac)) return false;
    packet.set_hmac(hmac, NATTraversalPacket::kHmacSize);

    uchar buffer[kPacketBufferSize];
    uint size = 0;
    packet.serialize(buffer, sizeof(buffer), 0, &size);
    if (data.m_throttled) m_bandArb->send(packet.get_size() + kUdpOverhead);

    char introducer_text[24];
    char destination_text[24];
    char source_text[24];
    const Addr introducer = m_introducers.size() != 0 ? m_introducers[0] : Addr();
    introducer.to_string(introducer_text, 0x16);
    packet.get_addr_dest().to_string(destination_text, 0x16);
    packet.get_addr_src().to_string(source_text, 0x16);

    if (m_simulateNAT && !connection_allowed(local, remote))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "SIMULATED sent INTRO NAT req to %s for %s from %s", introducer_text,
            destination_text, source_text);
        return true;
    }
    if (m_introducers.size() != 0 && send_packet(introducer, buffer, size))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "sent INTRO NAT req to %s for %s from %s", introducer_text, destination_text,
            source_text);
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Failed to send. Invalid socket?");
        ok = false;
    }
    return ok;
}

bool NATTravClient::send_stage3(NATTravClientData& data)
{
    return send_stage1(data); // retail 009539c0: stage 3 repeats stage 1
}

void NATTravClient::pump()
{
    if (m_status == NATTravClientStatus::Uninitialized) return;

    if (m_keepAliveTimer.get_elapsed_time_in_seconds() > kKeepAliveInterval) send_keep_alive();

    std::vector<uint> finished; // keys of traversals that failed this pump
    for (auto it = m_callbacks.begin(); it != m_callbacks.end(); ++it)
    {
        const uint key = it->first;
        NATTravClientData& data = it->second;
        if (data.m_throttled && data.m_age.get_elapsed_time_in_seconds() > kThrottledMaxAge)
        {
            char text[100];
            data.m_remote->get_public_addr().to_string(text, sizeof(text));
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat",
                "Request to %s has been pending for too long (%f seconds). Allocated bandwidth inconsistent with request rate.", text,
                static_cast<double>(data.m_age.get_elapsed_time_in_seconds()));
            data.call_on_nat_addr_discovery_failed(data.m_remote);
            finished.push_back(key);
            continue;
        }
        if (!(data.m_lastSent.get_elapsed_time_in_seconds() > kResendInterval)) continue;

        BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%f seconds since last send, retrying..",
            static_cast<double>(data.m_lastSent.get_elapsed_time_in_seconds()));
        char info[1024];
        switch (data.m_state)
        {
        case NATTravClientDataState::Stage1:
            if (data.m_tries < 4)
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Request timed out. Retrying. (stage 1)");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                send_stage1(data);
            }
            else if (data.m_remote->get_public_addr().get_address().is_valid() && m_introducers.size() != 0)
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Stage 1 failed. Starting stage 2.");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                data.m_tries = 0;
                data.m_state = NATTravClientDataState::Stage2;
                send_stage2(data);
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", "bdSocket/nat",
                    "Address lookup failed. (Stage 1 failed. No public address so finished.)");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                data.call_on_nat_addr_discovery_failed(data.m_remote);
                finished.push_back(key);
            }
            break;

        case NATTravClientDataState::Stage2:
        {
            const uint tries = data.m_tries++;
            if (tries < 5)
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Request timed out. Retrying. (stage 2)");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                send_stage2(data);
            }
            else
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Stage 2 failed. Starting stage 3.");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                data.m_tries = 0;
                data.m_state = NATTravClientDataState::Stage3;
                send_stage3(data);
            }
            break;
        }

        case NATTravClientDataState::Stage3:
            if (data.m_tries < 4)
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "Request timed out. Retrying. (stage 3)");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                send_stage3(data);
            }
            else
            {
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "NAT traversal failed. (Stage 3 failed)");
                CommonAddrInfo::get_brief_info(data.m_remote, info, sizeof(info));
                BD_LOG(LogType::Info, "info/", "bdSocket/nat", "%s", info);
                data.call_on_nat_addr_discovery_failed(data.m_remote);
                finished.push_back(key);
            }
            break;

        default:
            BD_LOG(LogType::Warning, "warn/", "bdSocket/nat", "Invalid state.");
            break;
        }
    }
    for (const uint key : finished) m_callbacks.remove(key);

    // Deviation (kept inside the initialized check; the Ghidra output placed it after the block): back to Initialized once idle.
    if (m_callbacks.size() == 0) m_status = NATTravClientStatus::Initialized;
}
} // namespace online_demonware::bd
