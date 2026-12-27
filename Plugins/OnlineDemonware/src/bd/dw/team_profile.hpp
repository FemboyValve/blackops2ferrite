// PublicTeamProfile / PrivateTeamProfile (chunk C5b; recomp Misc/TeamProfile.cpp: 0053c480 PublicTeamProfile ctor, 0053c4b0 serialize, 0053c500
// deserialize, 0053c650 sizeOf (0x4040), 0053c5d0 PrivateTeamProfile::serialize, 0053c5f0 deserialize, 0053c660 sizeOf (0x78)). Header only.
// The title's team profile records stored with a team (derived from bdTeamProfile, lobby/team_profile.hpp).
//   Public : read u64 memberTeamID, blob emblem (capacity 0x4000), i32 motto background, string clan tag (5), string motto (0x18).
//            write: blob emblem (0x4000), i32 background, string clan tag (5), string motto (0x18)  (the team id is NOT written).
//   Private: read u64 memberTeamID, string message of the day (0x5f).    write: string motd (0x5f).
#pragma once

#include "bd/lobby/team_profile.hpp"

namespace online_demonware::bd
{
class PublicTeamProfile : public TeamProfile
{
public:
    static constexpr uint kEmblemCapacity = 0x4000;

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        uint emblem_size = kEmblemCapacity;
        return buffer->read_uint64(&m_teamID) && buffer->read_blob(m_memberemblem, &emblem_size) && buffer->read_int32(&m_membermotto_bg) &&
               buffer->read_string(m_memberclantag, sizeof(m_memberclantag) - 1) && buffer->read_string(m_membermotto, sizeof(m_membermotto) - 1);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(PublicTeamProfile)); }
    void serialize(ByteBuffer* buffer) const override
    {
        buffer->write_blob(m_memberemblem, kEmblemCapacity);
        buffer->write_int32(m_membermotto_bg);
        buffer->write_string(m_memberclantag, sizeof(m_memberclantag) - 1);
        buffer->write_string(m_membermotto, sizeof(m_membermotto) - 1);
    }

    uchar m_memberemblem[kEmblemCapacity + 1] = {};
    int m_membermotto_bg = 0;
    char m_memberclantag[6] = {};
    char m_membermotto[25] = {};
};

class PrivateTeamProfile : public TeamProfile
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_uint64(&m_teamID) && buffer->read_string(m_membermotd, 0x5f);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(PrivateTeamProfile)); }
    void serialize(ByteBuffer* buffer) const override { buffer->write_string(m_membermotd, 0x5f); }

    char m_membermotd[96] = {};
};
} // namespace online_demonware::bd
