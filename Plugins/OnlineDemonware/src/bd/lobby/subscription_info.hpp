// bdSubscriptionInfo (chunk C5b; recomp bdLobby/bdLobby_bdSubscriptionInfo.cpp: 0093b170 ctor, 0093b1e0 deserialize). Header only.
// Wire (typed): u64 userID, u32 subscriptionType, u32 subscriptionLevel, i32 daysToExpiry, bool canExpire.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class SubscriptionInfo : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint64(&m_userID) && buffer->read_uint32(&m_subscriptionType) && buffer->read_uint32(&m_subscriptionLevel) &&
               buffer->read_int32(&m_daysToExpiry) && buffer->read_bool(&m_canExpire);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(SubscriptionInfo)); }

    ulong64 m_userID = 0;
    uint m_subscriptionType = 0;
    uint m_subscriptionLevel = 0;
    int m_daysToExpiry = 0;
    bool m_canExpire = false;
};
} // namespace online_demonware::bd
