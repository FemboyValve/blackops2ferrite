// bdTwitterAccount (chunk C5b; recomp bdLobby/bdLobby_bdTwitterAccount.cpp: 0093c410 ctor, 0093c440 sizeOf, 0093c480 deserialize). Header only.
// Wire (typed): u64 accountID, string accountName (0x80).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TwitterAccount : public TaskResult
{
public:
    TwitterAccount() { m_accountName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_accountID) && buffer->read_string(m_accountName, sizeof(m_accountName)); }
    uint size_of() const override { return static_cast<uint>(sizeof(TwitterAccount)); }

    ulong64 m_accountID = 0;
    char m_accountName[128];
};
} // namespace online_demonware::bd
