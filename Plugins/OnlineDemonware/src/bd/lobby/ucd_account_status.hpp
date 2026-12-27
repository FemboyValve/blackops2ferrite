// bdUCDAccountStatus (chunk C5b; recomp bdLobby/bdLobby_bdUCDAccountStatus.cpp: 0093b4c0 ctor, 0093b520 deserialize). Header only.
// Wire (typed): bool hasUCDAccount, bool marketingOptIn, bool emailVerified, bool isEliteMember, bool isEliteFounder, i32 isElitePaid.
// Logs "Deserialization failed" (error) on a short buffer.
#pragma once

#include "bd/lobby/task_result.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
class UCDAccountStatus : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        if (buffer->read_bool(&m_hasUCDAccount) && buffer->read_bool(&m_marketingOptIn) && buffer->read_bool(&m_emailVerified) &&
            buffer->read_bool(&m_isEliteMember) && buffer->read_bool(&m_isEliteFounder) && buffer->read_int32(&m_isElitePaid))
            return true;
        BD_LOG(LogType::Error, "err/", "bdUCDAccountStatus", "Deserialization failed");
        return false;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(UCDAccountStatus)); }

    bool m_hasUCDAccount = false;
    bool m_marketingOptIn = false;
    bool m_emailVerified = false;
    bool m_isEliteMember = false;
    bool m_isEliteFounder = false;
    int m_isElitePaid = 0;
};
} // namespace online_demonware::bd
