// bdEventLog (chunk C5a; recomp bdLobby/bdLobby_bdEventLog.cpp: 0092dd20 recordEventsMixed). Service 0x43, task 5 recordEventsMixed = Telemetry / REFUSED
// (the client's event log goes to the server; this client sends no telemetry). Ported as code; the dispatcher refuses it.
// Wire: u32 count, then each EventInfo (counting pass first: the buffer is measured, 0x40 bytes of slack are added, then written for real).
#pragma once

#include "bd/lobby/event_info.hpp"
#include "bd/lobby/event_log_id.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class EventLog
{
public:
    static constexpr uchar kServiceId = 0x43;
    static constexpr uchar kTaskRecordEventsMixed = 5;

    explicit EventLog(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // `event_log_ids` (optional) is an array of `count` result rows.
    Reference<RemoteTask> record_events_mixed(const EventInfo* event_infos, uint count, EventLogID* event_log_ids);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
