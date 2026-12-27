// bdYouTube. Recomp: bdLobby/bdLobby_bdYouTube.cpp. All three tasks are refused by the allowlist RemoteTaskDispatcher (service 0x21, writes).
#include "bd/lobby/you_tube.hpp"

#include "bd/lobby/service_task.hpp"

#include <cstring>

namespace online_demonware::bd
{
Reference<RemoteTask> YouTube::start_account_registration(YouTubeAuthorizationCode* auth_code)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x40, kServiceId, kTaskStartAccountRegistration);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskStartAccountRegistration, "bdYouTube::startAccountRegistration",
            "youtube", buffer) == LobbyErrorCode::NoError)
        remote_task->set_task_result(auth_code, 1);
    return remote_task;
}

Reference<RemoteTask> YouTube::unregister()
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x40, kServiceId, kTaskUnregister);
    start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskUnregister, "bdYouTube::unregister", "youtube", buffer);
    return remote_task;
}

Reference<RemoteTask> YouTube::upload_video(ulong64 file_id, bool is_private, uint num_developer_tags, const char* const* developer_tags)
{
    Reference<RemoteTask> remote_task;
    bool tags_valid = true;
    uint size = 0x50;
    for (uint i = 0; i < num_developer_tags; ++i)
    {
        const char* tag = developer_tags != nullptr ? developer_tags[i] : nullptr;
        if (tag == nullptr)
        {
            tags_valid = false;
            continue;
        }
        const void* end = std::memchr(tag, '\0', kMaxDeveloperTagSize);
        size += (end == nullptr ? kMaxDeveloperTagSize : static_cast<uint>(static_cast<const char*>(end) - tag)) + 2;
    }
    Reference<TaskByteBuffer> buffer = make_service_buffer(size, kServiceId, kTaskUploadVideo);
    bool ok = false;
    if (tags_valid)
    {
        ok = buffer->write_uint64(file_id) && buffer->write_bool(is_private) && buffer->write_uint32(num_developer_tags);
        for (uint i = 0; i < num_developer_tags; ++i) ok = ok && buffer->write_string(developer_tags[i], kMaxDeveloperTagSize);
    }
    if (ok)
        start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskUploadVideo, "bdYouTube::uploadVideo", "youtube", buffer);
    else
        BD_LOG(LogType::Warning, "warn/", "youtube", "Failed to write param into buffer");
    return remote_task;
}
} // namespace online_demonware::bd
