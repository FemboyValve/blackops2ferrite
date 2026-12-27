// bdGroup. Recomp: bdLobby/bdLobby_bdGroup.cpp. Every task start goes through the allowlist RemoteTaskDispatcher (service 0x1c: task 4 Read / Allowed,
// task 1 setGroups Social / Refused).
#include "bd/lobby/group.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> Group::start_group_task(uchar task_id, const char* site, const uint* group_ids, uint count, GroupCount* results, uint num_entries)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(count * 4 + 0x4b, kServiceId, task_id);
    bool ok = buffer->write_array_start(static_cast<uchar>(BitBufferDataType::UnsignedInteger32), count, 4);
    for (uint i = 0; i < count; ++i) ok = ok && buffer->write_uint32(group_ids[i]);
    buffer->write_array_end();
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "groups", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, task_id, site, "groups", buffer) == LobbyErrorCode::NoError && task && results != nullptr)
        task->set_task_result(results, num_entries);
    return task;
}

Reference<RemoteTask> Group::get_group_counts(const uint* group_ids, uint num_group_ids, GroupCount* results, uint num_entries)
{
    return start_group_task(kTaskGetGroupCounts, "bdGroup::getGroupCounts", group_ids, num_group_ids, results, num_entries);
}

Reference<RemoteTask> Group::set_groups(const uint* group_ids, uint num_entries)
{
    return start_group_task(kTaskSetGroups, "bdGroup::setGroups", group_ids, num_entries, nullptr, 0);
}
} // namespace online_demonware::bd
