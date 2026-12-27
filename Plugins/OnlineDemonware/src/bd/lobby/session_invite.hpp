// bdSessionInvite (chunk C5b; recomp bdLobby/bdLobby_bdSessionInvite.cpp: 0093fe40 ctor, 0093fee0 deserialize). Header only.
//
// A session invitation (push message 6, see extra_push_handler). Wire (typed): u64 senderID, string senderName (0x40), blob sessionID (8 bytes),
// blob attachment (capacity 0x400 set before the read). The retail member is a bdSessionID (a wrapper of the 8 byte SecurityID of chunk C1);
// this class stores the SecurityID directly, which is what bdSessionID::m_sessionID is.
#pragma once

#include "bd/core/security_id.hpp"
#include "bd/lobby/task_result.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
class SessionInvite : public TaskResult
{
public:
    static constexpr uint kAttachmentCapacity = 0x400;

    SessionInvite() { m_senderName[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        bool ok = buffer->read_uint64(&m_senderID) && buffer->read_string(m_senderName, sizeof(m_senderName));
        uint session_size = sizeof(m_sessionID.ab);
        ok = ok && buffer->read_blob(m_sessionID.ab, &session_size);
        m_attachmentSize = kAttachmentCapacity;
        ok = ok && buffer->read_blob(m_attachment, &m_attachmentSize);
        if (!ok) BD_LOG(LogType::Error, "err/", "session invite", "Deserialization failed");
        return ok;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(SessionInvite)); }

    ulong64 m_senderID = 0;
    char m_senderName[64];
    SecurityID m_sessionID;
    uchar m_attachment[kAttachmentCapacity] = {};
    uint m_attachmentSize = 0;
};
} // namespace online_demonware::bd
