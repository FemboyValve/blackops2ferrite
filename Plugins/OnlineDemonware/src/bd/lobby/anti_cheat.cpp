// bdAntiCheat. Recomp: bdLobby/bdLobby_bdAntiCheat.cpp (0093a8d0).
//
// answerChallenges (retail flow kept): a counting task buffer (size 0, type checked) measures the serialised responses, 0x40 bytes of
// slack are added for the service/task header, the storage is allocated, the header (service 0x26, task 2) and the responses are written
// for real, and the task is started through the dispatcher (RemoteTaskDispatcher, service 0x26 task 2).
#include "bd/lobby/anti_cheat.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> AntiCheat::answer_challenges(const AntiCheatResponses& responses)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(0u, true);
    // Counting pass (no storage yet): the byte count of the responses plus 0x40 bytes of slack for the task header.
    if (responses.serialize(buffer.get()) && buffer->write(nullptr, 0x40))
    {
        buffer->allocate_buffer();
        RemoteTaskManager::init_task_buffer(buffer, kServiceId, kTaskAnswerChallenges);
        if (responses.serialize(buffer.get()))
        {
            if (m_remoteTaskManager == nullptr)
            {
                BD_LOG(LogType::Warning, "warn/", "anticheat", "Failed to start task: no remote task manager");
                return task;
            }
            const LobbyErrorCode error = RemoteTaskManager::submit_task(kServiceId, kTaskAnswerChallenges, "bdAntiCheat::answerChallenges",
                [&] { return m_remoteTaskManager->start_task(&task, &buffer); });
            if (error != LobbyErrorCode::NoError)
                BD_LOG(LogType::Warning, "warn/", "anticheat", "Failed to start task: Error %i", static_cast<int>(error));
            return task;
        }
    }
    BD_LOG(LogType::Warning, "warn/", "anticheat", "Failed to write param into buffer");
    return task;
}
} // namespace online_demonware::bd
