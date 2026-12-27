// bdFeatureBanInfo (chunk C5b; recomp bdLobby/bdLobby_bdFeatureBanInfo.cpp: 0093fa90 ctor, 0093faf0 deserialize). Header only.
// One entry of the feature ban push message (type 0x21). Wire (typed): u64 category, u32 secondsRemaining.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class FeatureBanInfo : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_category) && buffer->read_uint32(&m_secondsRemaining); }
    uint size_of() const override { return static_cast<uint>(sizeof(FeatureBanInfo)); }

    ulong64 m_category = 0;
    uint m_secondsRemaining = 0;
};
} // namespace online_demonware::bd
