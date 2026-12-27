// bdTencentAASRecord (chunk C5b; recomp bdLobby/bdLobby_bdTencentAASRecord.cpp: 0093f8f0 ctor, 0093f960 deserialize). Header only.
// Anti addiction record of the Tencent push message (type 0x24). Wire (typed): u8 version (must be 1), u64 userID, u8 ageStatus
// (bdRecordStatus: 1 no info, 2 minor, 3 adult), u32 gameplaySeconds, u32 recordAge. A version other than 1 fails without reading further.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
enum class RecordStatus : uint
{
    NoInfo = 1,
    Minor = 2,
    Adult = 3,
};

class TencentAASRecord : public TaskResult
{
public:
    static constexpr uchar kSupportedVersion = 1;

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        uchar version = 0;
        if (!buffer->read_ubyte8(&version) || version != kSupportedVersion) return false;
        uchar age_status = 0;
        if (!buffer->read_uint64(&m_userID) || !buffer->read_ubyte8(&age_status)) return false;
        m_ageStatus = static_cast<RecordStatus>(age_status);
        return buffer->read_uint32(&m_gameplaySeconds) && buffer->read_uint32(&m_recordAge);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(TencentAASRecord)); }

    ulong64 m_userID = 0;
    RecordStatus m_ageStatus = RecordStatus::NoInfo;
    uint m_gameplaySeconds = 0;
    uint m_recordAge = 0;
};
} // namespace online_demonware::bd
