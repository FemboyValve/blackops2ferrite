// bdTitleUtilities. Recomp: bdLobby/bdLobby_bdTitleUtilities.cpp (0092e5f0 getServerTime). The task start goes through the allowlist
// RemoteTaskDispatcher (service 0x0c task 6) via RemoteTaskManager::submit_task.
#include "bd/lobby/title_utilities.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> TitleUtilities::get_server_time(TimeStamp* time_stamp)
{
    Reference<RemoteTask> task;
    if (m_remoteTaskManager == nullptr) return task;
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(0x40u, true);
    RemoteTaskManager::init_task_buffer(buffer, kServiceId, kTaskGetServerTime);
    const LobbyErrorCode error = RemoteTaskManager::submit_task(kServiceId, kTaskGetServerTime, "bdTitleUtilities::getServerTime",
        [&] { return m_remoteTaskManager->start_task(&task, &buffer); });
    if (error == LobbyErrorCode::NoError)
        task->set_task_result(time_stamp, 1);
    else
        BD_LOG(LogType::Warning, "warn/", "title utilities", "Failed to start task: Error %i", static_cast<int>(error));
    return task;
}
} // namespace online_demonware::bd
