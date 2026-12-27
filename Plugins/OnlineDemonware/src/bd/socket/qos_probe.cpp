#include "bd/socket/qos_probe.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/common_addr_info.hpp"
#include "bd/platform/platform_log.hpp"
#include "bd/socket/service_bandwidth_arbitrator.hpp"

#include <vector>

namespace online_demonware::bd
{
namespace
{
constexpr uint kUdpOverhead = 0x1c;     // bytes added to every send for the bandwidth arbitrator
constexpr float kQuotaInterval = 0.2f;  // pump refills the slice quota every 0.2 s
constexpr float kRetryInterval = 0.9f;  // retail double 0x3fecccccc0000000 compared as float
constexpr uint kPacketBufferSize = 0x508;

uint slice_quota(uint max_bandwidth)
{
    return static_cast<uint>(static_cast<long long>(static_cast<double>(max_bandwidth >> 3) * 0.20000000298023224));
}
} // namespace

bool QoSProbe::g_NATTraversalTrottling = true;

QoSProbe::QoSProbe()
    : m_maxBandwidth(0), m_socket(nullptr), m_natTrav(nullptr), m_bandArb(nullptr), m_lastProbeId(0),
      m_listenState(QoSListenerState::Off), m_status(QoSProbeStatus::Uninitialized)
{
}

QoSProbe::~QoSProbe()
{
    m_bandArb = nullptr;
    m_natTrav = nullptr;
    m_socket = nullptr;
    m_probesProbing.clear();
    m_probesResolving.clear();
}

bool QoSProbe::init(Socket* socket, NATTravClient* nat_trav, ServiceBandwidthArbitrator* band_arb)
{
    if (m_status != QoSProbeStatus::Uninitialized)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/qos", "Cannot call init multiple times.");
        return false;
    }
    if (socket == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/qos", "A valid socket pointer is required by this class");
        return false;
    }
    if (nat_trav == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/qos", "A valid NAT trav pointer is required by this class");
        return false;
    }
    if (band_arb == nullptr)
    {
        BD_LOG(LogType::Error, "err/", "bdSocket/qos", "A valid service bandwidth arbitrator pointer is required by this class");
        return false;
    }
    m_maxBandwidth = kMaxBandwidth;
    m_socket = socket;
    m_natTrav = nat_trav;
    m_bandArb = band_arb;
    m_lastProbeId = 0;
    m_secids.clear();
    m_listenState = QoSListenerState::Off;
    m_probingTimer.start();
    m_bandArb->reset();
    m_bandArb->add_slice_quota(slice_quota(m_maxBandwidth));
    m_status = QoSProbeStatus::Initialized;
    return true;
}

bool QoSProbe::quit()
{
    const bool was_initialized = m_status != QoSProbeStatus::Uninitialized;
    if (was_initialized)
    {
        cancel_probes();
        m_status = QoSProbeStatus::Uninitialized;
        m_socket = nullptr;
        m_natTrav = nullptr;
        m_bandArb = nullptr;
    }
    return was_initialized;
}

void QoSProbe::cancel_probes()
{
    if (m_status == QoSProbeStatus::Initialized)
    {
        // Copy the references first: cancelling reports a failed traversal back into on_nat_addr_discovery_failed, which edits the map.
        std::vector<Reference<CommonAddr>> remotes;
        for (auto it = m_probesResolving.begin(); it != m_probesResolving.end(); ++it)
        {
            if (it->second.size() != 0) remotes.push_back(it->second[0].m_addr);
        }
        for (const Reference<CommonAddr>& remote : remotes) m_natTrav->cancel_connect(remote);
    }
    else
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Cannot cancel probes when class is uninitialized.");
    }
    m_probesProbing.clear();
    m_probesResolving.clear();
}

void QoSProbe::disable_listener()
{
    m_listenState = QoSListenerState::Disabled;
    m_replyData.set_enabled(false);
}

bool QoSProbe::set_data(const uchar* data, uint data_size)
{
    return m_replyData.set_data(data, data_size);
}

uint QoSProbe::shrink_sec_id(const SecurityID& id)
{
    uint offset = 0;
    uint shrunk = 0;
    if (!BytePacker::remove_buffer(id.ab, sizeof(id.ab), 0, &offset, &shrunk, 4)) return 0;
    return shrunk;
}

bool QoSProbe::listen(const SecurityID& secid, const uchar* data, uint data_size)
{
    if (!set_data(data, data_size)) return false;
    m_secids.push_back(shrink_sec_id(secid));
    m_listenState = QoSListenerState::Enabled;
    m_replyData.set_enabled(true);
    BD_LOG(LogType::Info, "info/", "bdSocket/qos", "Enabled QoS listener.");
    return true;
}

bool QoSProbe::probe(const Reference<CommonAddr>& addr, const SecurityID& id, const SecurityKey& key, QoSProbeListener* listener)
{
    if (m_status == QoSProbeStatus::Uninitialized) return false;

    // RECOVERY FIX: the queued entry is ONE entry object (retries 0, lastTry reset), not separate locals.
    QoSProbeEntryWrapper entry;
    entry.m_lastTry.reset();
    entry.m_addr = addr;
    entry.m_id = id;
    entry.m_key = key;
    entry.m_listener = listener;

    const uint key_hash = addr->get_hash();
    Array<QoSProbeEntryWrapper>* existing = m_probesResolving.find(key_hash);
    if (existing == nullptr)
    {
        Array<QoSProbeEntryWrapper> entries;
        entries.push_back(entry);
        m_probesResolving.put(key_hash, entries);
    }
    else
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/qos", "Got multiple probes for the same address.\n");
        existing->push_back(entry);
    }
    return m_natTrav->connect(addr, this, g_NATTraversalTrottling);
}

bool QoSProbe::probe(const QoSRemoteAddr& addr, QoSProbeListener* listener)
{
    // RECOVERY FIX: calls the 5-argument probe (the recomp bound this to a stub that returned false).
    return probe(addr.m_addr, addr.m_id, addr.m_key, listener);
}

void QoSProbe::on_nat_addr_discovery(Reference<CommonAddr> remote, const Addr& real_addr)
{
    Array<QoSProbeEntryWrapper> entries;
    if (!m_probesResolving.get(remote->get_hash(), &entries))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/qos", "Received NAT Traversal success for unrecognized address.");
        return;
    }
    for (uint i = 0; i < entries.size(); ++i)
    {
        entries[i].m_realAddr = real_addr;
        m_probesProbing.put(m_lastProbeId, entries[i]);
        ++m_lastProbeId;
    }
    m_probesResolving.remove(remote->get_hash());
}

void QoSProbe::on_nat_addr_discovery_failed(Reference<CommonAddr> remote)
{
    Array<QoSProbeEntryWrapper> entries;
    if (!m_probesResolving.get(remote->get_hash(), &entries))
    {
        BD_LOG(LogType::Info, "info/", "bdSocket/qos", "Received NAT Traversal failure for unrecognized address.");
        return;
    }
    char info[1024];
    CommonAddrInfo::get_brief_info(remote, info, sizeof(info));
    BD_LOG(LogType::Info, "info/", "bdSocket/qos", " NAT addr discovery failed to %s . QoS has therefore failed", info);
    // Remove first so a listener that re-probes does not see the stale entry list.
    m_probesResolving.remove(remote->get_hash());
    for (uint i = 0; i < entries.size(); ++i)
    {
        if (entries[i].m_listener != nullptr) entries[i].m_listener->on_qos_probe_fail(entries[i].m_addr);
    }
}

const QoSProbeEntryWrapper* QoSProbe::find_probing(uint probe_id) const
{
    return const_cast<HashMap<uint, QoSProbeEntryWrapper>&>(m_probesProbing).find(probe_id);
}

bool QoSProbe::accept_packet(Socket* /*socket*/, const Addr& addr, void* data, uint size, uchar type)
{
    // RECOVERY FIX (retail 00A07D20): only while Initialized, only types 0x28..0x31, only when the packet deserializes to exactly `size`.
    bool handled = false;
    if (m_status == QoSProbeStatus::Initialized && static_cast<uchar>(type - 0x28) <= 9)
    {
        uint used = 0;
        if (type == QoSRequestPacket::kType)
        {
            QoSRequestPacket request;
            if (request.deserialize(data, size, 0, &used) && used == size) handled = handle_request(request, addr);
        }
        else if (type == QoSReplyPacket::kType)
        {
            QoSReplyPacket reply;
            if (reply.deserialize(data, size, 0, &used) && used == size) handled = handle_reply(reply, addr);
        }
    }
    return handled;
}

bool QoSProbe::handle_request(QoSRequestPacket& packet, const Addr& addr)
{
    if (m_listenState == QoSListenerState::Off) return true;
    if (m_status == QoSProbeStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Cannot handle request when in uninitialized state");
        return false;
    }

    const uint secid = packet.get_secid(); // retail folded getter bdCookie::getPeerTieTag(packet)
    auto knows_secid = [&]() {
        for (uint i = 0; i < m_secids.size(); ++i)
            if (m_secids[i] == secid) return true;
        return false;
    };

    const char* message = nullptr;
    if (m_bandArb->allowed_send(kUdpOverhead) && knows_secid())
    {
        if (m_bandArb->allowed_send(m_replyData.get_serialized_size() + kUdpOverhead))
        {
            m_replyData.set_id(packet.get_id()); // retail folded setter: the reply echoes the request's probe id
            m_replyData.set_timestamp(packet.get_timestamp());
            uchar buffer[kPacketBufferSize];
            uint length = 0;
            if (m_replyData.serialize(buffer, sizeof(buffer), 0, &length))
            {
                if (!m_bandArb->allowed_send(length + kUdpOverhead)) return false;
                if (m_socket->send_to(addr, buffer, length) > 0)
                {
                    m_bandArb->send(length + kUdpOverhead);
                    return true;
                }
                message = "Failed to send reply.";
            }
            else
            {
                message = "Failed to put the reply packet into a buffer.";
            }
            BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "%s", message);
            return false;
        }
    }
    if (knows_secid()) return false; // known id but the bandwidth arbiter refused: drop silently
    BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received a packet with invalid security ID. Dropping.");
    return false;
}

bool QoSProbe::handle_reply(QoSReplyPacket& packet, const Addr& addr)
{
    if (m_status == QoSProbeStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Cannot handle request when in uninitialized state");
        return false;
    }
    // RECOVERY FIX: the probe id is the reply packet's own id (retail 0078FCD0 = this[1]; the recomp's folded getter read another class).
    const uint probe_id = packet.get_id();
    QoSProbeEntryWrapper entry;
    if (!m_probesProbing.get(probe_id, &entry))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received probe reply with invalid id.");
        return false;
    }
    if (!(entry.m_realAddr == addr))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received probe reply with spoofed id?");
        return false;
    }

    m_probesProbing.remove(probe_id);
    QoSProbeInfo info;
    info.m_realAddr = entry.m_realAddr;
    info.m_latency = packet.get_elapsed_time();
    info.m_addr = entry.m_addr;
    info.m_data = packet.get_data();           // RECOVERY FIX: retail 00A0F490 = this[5]
    info.m_dataSize = packet.get_data_size();  // RECOVERY FIX: retail 00A02050 = this[6]
    info.m_disabled = !packet.get_enabled();
    if (entry.m_listener != nullptr) entry.m_listener->on_qos_probe_success(info);
    return true;
}

void QoSProbe::pump()
{
    if (m_status != QoSProbeStatus::Initialized)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Cannot pump class before it has been initialized.");
        return;
    }
    if (m_probingTimer.get_elapsed_time_in_seconds() > kQuotaInterval)
    {
        m_bandArb->add_slice_quota(slice_quota(m_maxBandwidth));
        m_probingTimer.start();
    }
    if (m_probesProbing.size() == 0 || !m_bandArb->allowed_send(kUdpOverhead)) return;

    std::vector<uint> failed; // probe ids whose retries are exhausted
    bool stop = false;
    for (auto it = m_probesProbing.begin(); it != m_probesProbing.end(); ++it)
    {
        if (!m_bandArb->allowed_send(kUdpOverhead) || stop) break;
        const uint probe_id = it->first;
        QoSProbeEntryWrapper& entry = it->second;
        if (entry.m_retries != 0 && !(entry.m_lastTry.get_elapsed_time_in_seconds() > kRetryInterval)) continue;

        if (entry.m_retries < kMaxRequests)
        {
            QoSRequestPacket request(shrink_sec_id(entry.m_id), probe_id);
            uchar buffer[kPacketBufferSize];
            uint length = 0;
            if (request.serialize(buffer, sizeof(buffer), 0, &length))
            {
                if (m_bandArb->allowed_send(length + kUdpOverhead))
                {
                    char text[24];
                    entry.m_realAddr.to_string(text, 0x16);
                    BD_LOG(LogType::Info, "info/", "bdSocket/qos", " Sending QOS packet to %s", text);
                    if (m_socket->send_to(entry.m_realAddr, buffer, length) < 0)
                    {
                        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", " Failed to send QOS packet");
                    }
                    entry.m_retries += 1;
                    entry.m_lastTry.start();
                    m_bandArb->send(length + kUdpOverhead);
                }
                else
                {
                    stop = true;
                    BD_LOG(LogType::Info, "info/", "bdSocket/qos", " bandwidth arbitration prevents the sending of anymore data right now");
                }
            }
            else
            {
                BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Failed to put the probe packet into a buffer.");
                stop = true;
            }
        }
        else
        {
            char info[1024];
            CommonAddrInfo::get_brief_info(entry.m_addr, info, sizeof(info));
            BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", " QOS retries exceeded: QoS failed to %s ", info);
            failed.push_back(probe_id);
        }
    }

    for (const uint probe_id : failed)
    {
        // RECOVERY FIX: the whole entry is copied (address and listener) before the failure callback.
        QoSProbeEntryWrapper entry;
        if (m_probesProbing.get(probe_id, &entry) && entry.m_listener != nullptr) entry.m_listener->on_qos_probe_fail(entry.m_addr);
        m_probesProbing.remove(probe_id);
    }
}
} // namespace online_demonware::bd
