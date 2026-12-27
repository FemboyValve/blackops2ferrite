// dwGroup glue. Recomp: Engine/src/Online/live_groups_dw.cpp (LiveGroups_GetCounts). The task starts in bdGroup through the allowlist RemoteTaskDispatcher.
#include "bd/dw/dw_group.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_get_group_counts(uint controller_index, const uint* group_ids, uint count, GroupCount* results)
{
    if (group_ids == nullptr || results == nullptr || count == 0) return Reference<RemoteTask>();
    LobbyService* lobby = dw_get_lobby(controller_index);
    Group* group = lobby != nullptr ? lobby->get_service<Group>("bdLobbyService::getGroup") : nullptr;
    if (group == nullptr) return Reference<RemoteTask>();
    Reference<RemoteTask> task = group->get_group_counts(group_ids, count, results, count);
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in LiveGroups_GetCounts.");
    return task;
}
} // namespace online_demonware::bd
