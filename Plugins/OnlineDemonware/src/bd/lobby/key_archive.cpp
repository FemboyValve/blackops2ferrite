// bdKeyArchive. Recomp: bdLobby/bdLobby_bdKeyArchive.cpp. The task start goes through the allowlist RemoteTaskDispatcher (service 0x0f task 2: Read / Allowed).
#include "bd/lobby/key_archive.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> KeyArchive::read(ulong64 entity_id, ushort category, bool read_dedicated, KeyValuePair* key_value_pairs, uint num_values)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_values * 3 + 0x4e, kServiceId, kTaskRead);
    bool ok = buffer->write_uint64(entity_id) && buffer->write_uint16(category) && buffer->write_bool(read_dedicated);
    for (uint i = 0; i < num_values; ++i) ok = ok && buffer->write_uint16(key_value_pairs[i].m_index);
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "key archive", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskRead, "bdKeyArchive::read", "key archive", buffer) == LobbyErrorCode::NoError && task)
        task->set_task_result(key_value_pairs, num_values);
    return task;
}
} // namespace online_demonware::bd
