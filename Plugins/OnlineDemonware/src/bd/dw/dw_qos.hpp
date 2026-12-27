// dwQoS (chunk C3b): the title-side glue of the QoS prober: dwQoSMultiProbeListener collects the results of up to 50 simultaneous
// probes and dwStartQoSProbes starts them for the session hosts of a find-sessions result.
// Recomp: Engine/Demonware/dw/dwQoS.cpp (00534b90 dwStartQoSProbes, 00534740 ~bdQoSProbeInfo, 00534a00 bdQoSProbeInfo::operator=,
// 00534890 bdQoSRemoteAddr::operator=, 00534690 dwQoSMultiProbeListener ctor, 00534780 dtor, 00534820 addProbe, 00534aa0 clean,
// 00534a70 onQoSProbeFail, 005348f0 onQoSProbeSuccess).
// RECOVERY FIXES kept (tests/c3b_nat_qos_tests.cpp): addProbe releases the by-value argument's own reference (not the first bytes of its
// id); onQoSProbeSuccess matches the probed address against the reply's, records the reply, keeps the first 12 data bytes of the payload
// in qos_data[entry] and the entry's session id; dwStartQoSProbes deserializes each host address against our local common address.
// Left out: recomp-only diagnostics ([qosdiag]); the SecID/Key console prints print no key.
// Dependencies on the net singleton (bdNetImpl -> socket router -> QoS prober, dwGetLocalCommonAddr) are explicit parameters here:
// the ABI adapter (C5a) passes SocketRouter::get_qos_prober() and the router's local common address.
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"
#include "bd/socket/qos_probe.hpp"
#include "bd/socket/qos_probe_listener.hpp"

namespace online_demonware::bd
{
// The fields of the title's XSESSION_INFO that dwStartQoSProbes reads: the session id, the key exchange key and the serialized
// host common address (CommonAddr::kSerializedSize bytes).
struct QoSHostInfo
{
    SecurityID sessionID;
    SecurityKey keyExchangeKey;
    uchar hostAddress[CommonAddr::kSerializedSize] = {};
};

class QoSMultiProbeListener : public QoSProbeListener
{
public:
    static constexpr uint kMaxProbes = 50;
    static constexpr uint kPayloadCopySize = 12;

    QoSMultiProbeListener();
    ~QoSMultiProbeListener() override = default;

    // Drops every probe, success and the stored payloads; counters back to 0.
    void clean();
    void add_probe(const QoSRemoteAddr& addr);

    void on_qos_probe_success(const QoSProbeInfo& info) override;
    void on_qos_probe_fail(Reference<CommonAddr> addr) override;

    uint get_num_probes() const { return m_numProbes; }
    uint get_num_successes() const { return m_numSuccesses; }
    uint get_num_failures() const { return m_numFailures; }
    // True when every started probe has either succeeded or failed.
    bool is_complete() const { return m_numProbes != 0 && m_numSuccesses + m_numFailures >= m_numProbes; }
    const QoSRemoteAddr& get_probe_addr(uint index) const { return m_probeAddrs[index]; }
    bool did_probe_succeed(uint index) const { return m_probeSucceeded[index]; }
    const QoSProbeInfo& get_success(uint index) const { return m_successes[index]; }
    const SecurityID& get_success_id(uint index) const { return m_successIDs[index]; }
    // The first 12 payload bytes stored for probe `index` (retail global qos_data[index]).
    const uchar* get_qos_data(uint index) const { return m_qosData[index]; }
    // NOT RETAIL (platform adapter): the whole 16 byte payload of the probe (retail keeps 12; Live_ParseQoSPayload 00850f30 reads all 16). Size 0 = none stored.
    const uchar* get_full_payload(uint index) const { return m_fullPayload[index]; }
    uint get_full_payload_size(uint index) const { return m_fullPayloadSize[index]; }

private:
    QoSRemoteAddr m_probeAddrs[kMaxProbes];
    bool m_probeSucceeded[kMaxProbes];
    QoSProbeInfo m_successes[kMaxProbes];
    SecurityID m_successIDs[kMaxProbes];
    uchar m_qosData[kMaxProbes][kPayloadCopySize];
    uchar m_fullPayload[kMaxProbes][16];
    uint m_fullPayloadSize[kMaxProbes];
    uint m_numProbes;
    uint m_numSuccesses;
    uint m_numFailures;
};

// Starts a probe for each of `num_probes` hosts (the listener is cleaned first); hosts whose probe cannot start are logged and skipped.
// Returns the number of probes started. Does nothing (0) without a prober, a local address or a listener.
uint start_qos_probes(QoSMultiProbeListener* listener, uint num_probes, const QoSHostInfo* hosts, QoSProbe* prober,
    const Reference<CommonAddr>& local_common_addr);
} // namespace online_demonware::bd
