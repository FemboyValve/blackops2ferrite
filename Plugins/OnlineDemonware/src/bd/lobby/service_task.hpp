// Shared start helper of the chunk C5a lobby services (not a recomp class: it folds the identical tail every retail service method repeats:
// "startTask(...) != BD_NO_ERROR -> bdLogMessage(BD_LOG_WARNING, ..., "Failed to start task: Error %i")").
//
// EVERY task start of the service classes passes through the allowlist RemoteTaskDispatcher (Docs/DemonwarePort.md section 6) via
// RemoteTaskManager::submit_task; a refused (service, task) pair never reaches the wire and yields StartTaskFailed. The pair must be classified in
// src/bd/dispatch/rules_lobby_services.inc and listed in emittable_lobby_services.inc (tests/remote_task_dispatcher_tests.cpp).
#pragma once

#include "bd/lobby/remote_task_manager.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
// Starts `buffer` as (service, task_id) through the dispatcher. `*task` is set by the manager (it may be non-null even on failure, like retail: a
// task that failed to send reports Failed). Returns the error; on != NoError the warning of the retail methods is logged on `channel`.
inline LobbyErrorCode start_service_task(Reference<RemoteTask>* task, RemoteTaskManager* manager, uchar service, uchar task_id, const char* site,
    const char* channel, Reference<TaskByteBuffer>& buffer)
{
    if (manager == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", channel, "Failed to start task: no remote task manager (%s)", site);
        return LobbyErrorCode::StartTaskFailed;
    }
    const LobbyErrorCode error = RemoteTaskManager::submit_task(service, task_id, site, [&] { return manager->start_task(task, &buffer); });
    if (error != LobbyErrorCode::NoError) BD_LOG(LogType::Warning, "warn/", channel, "Failed to start task: Error %i", static_cast<int>(error));
    return error;
}

// A typed task buffer of `capacity` payload bytes with the (service, task) header written (retail: new bdTaskByteBuffer(capacity, true) +
// initTaskBuffer).
inline Reference<TaskByteBuffer> make_service_buffer(uint capacity, uchar service, uchar task_id)
{
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(capacity, true);
    RemoteTaskManager::init_task_buffer(buffer, service, task_id);
    return buffer;
}
} // namespace online_demonware::bd
