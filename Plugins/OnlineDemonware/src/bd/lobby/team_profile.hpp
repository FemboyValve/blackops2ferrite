// bdTeamProfile (chunk C5b; recomp bdLobby/bdLobby_bdTeamProfile.cpp: 00937d20 ctor, 00937d40 dtor). Header only.
// Abstract base of a team profile record stored with a team (the public / private profiles are in dw/team_profile.hpp: the recomp's Misc/TeamProfile).
// Retail vtable: 0 dtor, 1 deserialize, 2 sizeOf, 3 serialize; the base has no bodies.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class TeamProfile : public TaskResult
{
public:
    virtual void serialize(ByteBuffer* buffer) const = 0;

    ulong64 m_teamID = 0;
};
} // namespace online_demonware::bd
