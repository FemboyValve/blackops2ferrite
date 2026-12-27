// bdDML. Recomp: bdLobby/bdLobby_bdDML.cpp. Every task start goes through the allowlist RemoteTaskDispatcher (service 0x1b: task 3 Read / Allowed,
// task 1 recordIP Telemetry / Refused).
#include "bd/lobby/dml.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> DML::get_user_hierarchical_data(DMLHierarchicalInfo* info)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x40, kServiceId, kTaskGetUserHierarchicalData);
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskGetUserHierarchicalData, "bdDML::getUserHierarchicalData", "dml", buffer) ==
            LobbyErrorCode::NoError &&
        task)
        task->set_task_result(info, 1);
    return task;
}

Reference<RemoteTask> DML::record_ip(uint ip_addr)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x45, kServiceId, kTaskRecordIP);
    if (!buffer->write_uint32(ip_addr))
    {
        BD_LOG(LogType::Warning, "warn/", "dml", "Failed to write ip addr %u into buffer", ip_addr);
        return task;
    }
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskRecordIP, "bdDML::recordIP", "dml", buffer);
    return task;
}
} // namespace online_demonware::bd
