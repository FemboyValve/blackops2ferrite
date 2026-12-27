#include "bd/dw/dw_qos.hpp"

#include "bd/core/security_info.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <cstring>

namespace online_demonware::bd
{
QoSMultiProbeListener::QoSMultiProbeListener() : m_probeSucceeded{}, m_qosData{}, m_fullPayload{}, m_fullPayloadSize{}, m_numProbes(0), m_numSuccesses(0), m_numFailures(0) {}

void QoSMultiProbeListener::clean()
{
    m_numProbes = 0;
    m_numSuccesses = 0;
    m_numFailures = 0;
    for (uint i = 0; i < kMaxProbes; ++i)
    {
        m_probeAddrs[i] = QoSRemoteAddr();
        m_successes[i] = QoSProbeInfo();
        m_successIDs[i] = SecurityID();
        m_probeSucceeded[i] = false;
    }
    std::memset(m_qosData, 0, sizeof(m_qosData));
    std::memset(m_fullPayload, 0, sizeof(m_fullPayload));
    std::memset(m_fullPayloadSize, 0, sizeof(m_fullPayloadSize));
}

void QoSMultiProbeListener::add_probe(const QoSRemoteAddr& addr)
{
    // RECOVERY FIX: the by-value argument's destructor releases addr.m_addr; here the copy into the slot takes its own reference.
    if (m_numProbes < kMaxProbes)
    {
        m_probeAddrs[m_numProbes] = addr;
        m_probeSucceeded[m_numProbes] = false;
        ++m_numProbes;
    }
}

void QoSMultiProbeListener::on_qos_probe_fail(Reference<CommonAddr> /*addr*/)
{
    ++m_numFailures;
}

void QoSMultiProbeListener::on_qos_probe_success(const QoSProbeInfo& info)
{
    // RECOVERY FIX (retail 005348f0): find the probed address equal to the reply's (scanning the 50 entries, stopping at the first equal
    // one); when that probe has not succeeded yet and the reply carries data, mark it, record the reply, keep its first 12 data bytes in
    // qos_data[entry] and the entry's session id.
    for (uint i = 0; i < kMaxProbes; ++i)
    {
        const QoSRemoteAddr& probe = m_probeAddrs[i];
        if (probe.m_addr.is_null() || info.m_addr.is_null() || !(*probe.m_addr == *info.m_addr)) continue;

        if (!m_probeSucceeded[i] && info.m_data != nullptr && m_numSuccesses < kMaxProbes)
        {
            m_probeSucceeded[i] = true;
            const uint n = m_numSuccesses;
            m_successes[n] = info;
            std::memset(m_qosData[i], 0, kPayloadCopySize);
            std::memcpy(m_qosData[i], info.m_data, std::min(info.m_dataSize, kPayloadCopySize));
            m_fullPayloadSize[i] = std::min<uint>(info.m_dataSize, 16u);
            std::memset(m_fullPayload[i], 0, 16);
            std::memcpy(m_fullPayload[i], info.m_data, m_fullPayloadSize[i]);
            m_successes[n].m_data = m_qosData[i];
            m_successIDs[n] = probe.m_id;
            m_numSuccesses = n + 1;
        }
        return;
    }
}

uint start_qos_probes(QoSMultiProbeListener* listener, uint num_probes, const QoSHostInfo* hosts, QoSProbe* prober,
    const Reference<CommonAddr>& local_common_addr)
{
    if (prober == nullptr || local_common_addr.is_null() || listener == nullptr) return 0;

    listener->clean();
    uint started = 0;
    for (uint i = 0; i < num_probes; ++i)
    {
        const QoSHostInfo& info = hosts[i];
        Reference<CommonAddr> address = make_reference<CommonAddr>();
        address->deserialize(local_common_addr, info.hostAddress);

        char text[40];
        SecurityInfo::to_string(info.sessionID, text, 0x24);
        BD_LOG(LogType::Info, "info/", "dw/qos", "SecID: %s", text);

        QoSRemoteAddr remote;
        remote.m_addr = address;
        remote.m_id = info.sessionID;
        remote.m_key = info.keyExchangeKey;
        if (prober->probe(remote, listener))
        {
            listener->add_probe(remote);
            ++started;
        }
        else
        {
            BD_LOG(LogType::Warning, "warn/", "dw/qos", "Failed to start QoS probe.");
        }
    }
    return started;
}
} // namespace online_demonware::bd
