// bdTitleUtilities (chunk C4; recomp bdLobby/bdLobby_bdTitleUtilities.cpp: 0092e5c0 ctor, 0092e5f0 getServerTime, 0092e5e0 setEventLog).
// Service 0x0c. getServerTime = task 6 (kind Read; the classification row lives in rules_lobby_services.inc, pre-filled in phase 0).
#pragma once

#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/time_stamp.hpp"

namespace online_demonware::bd
{
class EventLog; // bdEventLog: owned by chunk C5a (the title utilities only keep the pointer)

class TitleUtilities
{
public:
    static constexpr uchar kServiceId = 0x0c;
    static constexpr uchar kTaskGetServerTime = 6;

    explicit TitleUtilities(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager), m_eventLog(nullptr) {}

    // Asks the server for its time; `time_stamp` receives the result (it must outlive the task). Empty task on failure.
    Reference<RemoteTask> get_server_time(TimeStamp* time_stamp);
    void set_event_log(EventLog* event_log) { m_eventLog = event_log; }
    EventLog* get_event_log() const { return m_eventLog; }

private:
    RemoteTaskManager* m_remoteTaskManager;
    EventLog* m_eventLog;
};
} // namespace online_demonware::bd
