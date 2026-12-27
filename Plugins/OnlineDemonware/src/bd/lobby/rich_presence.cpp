// bdRichPresenceService. Recomp: bdLobby/bdLobby_bdLobbyService.cpp (bdRichPresenceService__setInfo). The task start goes through the allowlist
// RemoteTaskDispatcher (service 0x44 task 1: PresencePublish / Allowed).
#include "bd/lobby/rich_presence.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> RichPresenceService::set_info(const void* rich_presence, uint count)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(kBufferCapacity, kServiceId, kTaskSetInfo);
    if (buffer->write_uint64(0) && buffer->write_blob(rich_presence, count))
        start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskSetInfo, "bdRichPresenceService::setInfo", "richpresence", buffer);
    return task;
}
} // namespace online_demonware::bd
