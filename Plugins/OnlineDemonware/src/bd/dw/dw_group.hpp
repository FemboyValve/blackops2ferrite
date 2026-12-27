// dwGroup glue (the group count request of recomp Engine/src/Online/live_groups_dw.cpp:51 LiveGroups_GetCounts, t6zm 0084D400): bdLobbyService::getGroup over the
// per controller lobby service. READ only: bdGroup::getGroupCounts (0x1c, 4) is Allowed; bdGroup::setGroups (0x1c, 1, the membership upload) is not reachable from here.
#pragma once

#include "bd/lobby/group.hpp"

namespace online_demonware::bd
{
// Requests the player count of the `count` group ids into results[0 .. count); a null reference when the lobby is not connected (retail: no group, returns).
Reference<RemoteTask> dw_get_group_counts(uint controller_index, const uint* group_ids, uint count, GroupCount* results);
} // namespace online_demonware::bd
