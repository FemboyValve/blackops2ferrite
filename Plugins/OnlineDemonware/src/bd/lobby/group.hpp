// bdGroup (chunk C5a; recomp bdLobby/bdLobby_bdGroup.cpp: 0093a020 getGroupCounts, 00939e60 setGroups). Service 0x1c. Allowlist: task 4 getGroupCounts
// = Read / Allowed; task 1 setGroups = Social / REFUSED (it changes the player's group membership on the server).
// Wire: both send a typed array of u32 (array start type 8, element size 4) of group ids. RECOVERY FIX (recomp): the recovered signatures put the
// hidden result slot first and shifted the arguments; the real order is declared here.
#pragma once

#include "bd/lobby/group_count.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class Group
{
public:
    static constexpr uchar kServiceId = 0x1c;
    static constexpr uchar kTaskSetGroups = 1;
    static constexpr uchar kTaskGetGroupCounts = 4;

    explicit Group(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    Reference<RemoteTask> get_group_counts(const uint* group_ids, uint num_group_ids, GroupCount* results, uint num_entries);
    // Refused by the allowlist (service 0x1c task 1).
    Reference<RemoteTask> set_groups(const uint* group_ids, uint num_entries);

private:
    Reference<RemoteTask> start_group_task(uchar task_id, const char* site, const uint* group_ids, uint count, GroupCount* results, uint num_entries);

    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
