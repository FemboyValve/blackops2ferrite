// bdMessaging. Recomp: bdLobby/bdLobby_bdMessaging.cpp. The task start goes through the allowlist RemoteTaskDispatcher (service 6 task 0x12: Messaging / Refused).
#include "bd/lobby/messaging.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> Messaging::send_global_instant_messages(const ulong64* recipient_uids, uint num_recipients, const void* message, uint msg_size)
{
    Reference<RemoteTask> task;
    uint length = msg_size;
    if (length > kMaxGlobalMessageSize)
    {
        length = kMaxGlobalMessageSize;
        BD_LOG(LogType::Error, "err/", "messaging", "Exceeded maximum global instant message size, data will be truncated.");
    }
    Reference<TaskByteBuffer> buffer = make_service_buffer(length + 0x2d + num_recipients * 9, kServiceId, kTaskSendGlobalInstantMessages);
    bool ok = buffer->write_blob(message, length);
    for (uint i = 0; i < num_recipients && ok; ++i) ok = buffer->write_uint64(recipient_uids[i]);
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "messaging", "Failed to write param into buffer");
        return task;
    }
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskSendGlobalInstantMessages, "bdMessaging::sendGlobalInstantMessages", "messaging", buffer);
    return task;
}
} // namespace online_demonware::bd
