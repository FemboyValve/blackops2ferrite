// bdDML (chunk C5a; recomp bdLobby/bdLobby_bdDML.cpp: 00936ee0 getUserHierarchicalData, 00936dc0 recordIP). Service 0x1b. Allowlist: task 3
// getUserHierarchicalData = Read / Allowed; task 1 recordIP = Telemetry / REFUSED (it tells the server our IP address).
// Wire: recordIP(1): u32 ipAddr ; getUserHierarchicalData(3): no parameters, one DMLHierarchicalInfo row.
#pragma once

#include "bd/lobby/dml_info.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class DML
{
public:
    static constexpr uchar kServiceId = 0x1b;
    static constexpr uchar kTaskRecordIP = 1;
    static constexpr uchar kTaskGetUserHierarchicalData = 3;

    explicit DML(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    Reference<RemoteTask> get_user_hierarchical_data(DMLHierarchicalInfo* info);
    // Refused by the allowlist (service 0x1b task 1).
    Reference<RemoteTask> record_ip(uint ip_addr);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
