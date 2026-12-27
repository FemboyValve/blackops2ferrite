// bdRatingInfo + bdCategorizedRatingInfo (chunk C5b; recomp bdLobby/bdLobby_bdRatingInfo.cpp: 009372f0 bdRatingInfo ctor, 00937320 serialize,
// 009373f0 deserialize (a no-op that returns true), 00937350 bdCategorizedRatingInfo ctor, 00937380 serialize, 00937450 deserialize). Header only.
//
// A vote submitted by bdVoteRank (a refused write). Retail vtable: 0 dtor, 1 deserialize, 2 sizeOf, 3 serialize; bdVoteRank sums sizeOf() into the
// task buffer size and calls serialize() for every rating, so serialize / size_of are virtual here.
//   RatingInfo wire (typed): u64 entityID, u8 rating.   CategorizedRatingInfo: the same plus u16 category.
// RatingInfo::deserialize reads nothing and returns true (retail). CategorizedRatingInfo::deserialize reads u64 entityID, u8 rating, u16 category
// and logs "Deserialization failed" on a short buffer.
#pragma once

#include "bd/lobby/task_result.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
class RatingInfo : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        (void)buffer;
        return true;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(RatingInfo)); }
    virtual bool serialize(ByteBuffer* buffer) const { return buffer->write_uint64(m_entityID) && buffer->write_ubyte8(m_rating); }

    ulong64 m_entityID = 0;
    uchar m_rating = 0;
};

class CategorizedRatingInfo : public RatingInfo
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        if (buffer->read_uint64(&m_entityID) && buffer->read_ubyte8(&m_rating) && buffer->read_uint16(&m_category)) return true;
        BD_LOG(LogType::Error, "err/", "rating info", "Deserialization failed");
        return false;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(CategorizedRatingInfo)); }
    bool serialize(ByteBuffer* buffer) const override { return RatingInfo::serialize(buffer) && buffer->write_uint16(m_category); }

    ushort m_category = 0;
};
} // namespace online_demonware::bd
