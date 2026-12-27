// bdQoSProbeListener (chunk C3b): callback interface of the QoS prober (vtable slot 1 = onQoSProbeSuccess(info), slot 2 =
// onQoSProbeFail(addr); both do nothing in the base). Also holds the plain data classes bdQoSProbeInfo and bdQoSRemoteAddr
// (recomp dwQoS.cpp 00534740 ~bdQoSProbeInfo, 00534a00 bdQoSProbeInfo::operator=, 00534890 bdQoSRemoteAddr::operator=).
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdQoSProbeListener.cpp (00950470 ctor, 00950480 dtor).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/security_key.hpp"

namespace online_demonware::bd
{
// bdQoSProbeInfo: the result of one probe. `m_data` points into the reply packet and is only valid during the callback
// (copy it, as dwQoSMultiProbeListener does). `m_disabled` = the host's QoS listener answered "disabled".
struct QoSProbeInfo
{
    Reference<CommonAddr> m_addr;
    Addr m_realAddr;
    float m_latency = 0.0f;
    const uchar* m_data = nullptr;
    uint m_dataSize = 0;
    bool m_disabled = false;
    uint m_bandwidthDown = 0;
    uint m_bandwidthUp = 0;
};

// bdQoSRemoteAddr: a host to probe (common address + the session's security id and key).
struct QoSRemoteAddr
{
    Reference<CommonAddr> m_addr;
    SecurityID m_id;
    SecurityKey m_key;
};

class QoSProbeListener
{
public:
    virtual ~QoSProbeListener() = default;
    virtual void on_qos_probe_success(const QoSProbeInfo& /*info*/) {}
    virtual void on_qos_probe_fail(Reference<CommonAddr> /*addr*/) {}
};
} // namespace online_demonware::bd
