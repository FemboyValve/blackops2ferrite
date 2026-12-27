// bdEventLog. Recomp: bdLobby/bdLobby_bdEventLog.cpp. The task start goes through the allowlist RemoteTaskDispatcher (service 0x43 task 5: Telemetry / Refused).
#include "bd/lobby/event_log.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> EventLog::record_events_mixed(const EventInfo* event_infos, uint count, EventLogID* event_log_ids)
{
    Reference<RemoteTask> task;
    // Counting pass (no storage), 0x40 bytes of slack for the header, real storage, then the writes for real.
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(0u, true);
    buffer->write_uint32(count);
    for (uint i = 0; i < count; ++i) event_infos[i].serialize(buffer.get());
    buffer->write(nullptr, 0x40);
    buffer->allocate_buffer();
    RemoteTaskManager::init_task_buffer(buffer, kServiceId, kTaskRecordEventsMixed);
    bool ok = buffer->write_uint32(count);
    for (uint i = 0; i < count; ++i) event_infos[i].serialize(buffer.get());
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "record event", "Failed to write param(s) into buffer");
        return task;
    }
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskRecordEventsMixed, "bdEventLog::recordEventsMixed", "record event", buffer);
    if (task && event_log_ids != nullptr) task->set_task_result(event_log_ids, count);
    return task;
}
} // namespace online_demonware::bd
