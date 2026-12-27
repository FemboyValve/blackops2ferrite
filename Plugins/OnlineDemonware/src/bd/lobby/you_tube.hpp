// bdYouTube (chunk C5b; recomp bdLobby/bdLobby_bdYouTube.cpp: 00937520 startAccountRegistration, 00937640 unregister, 00937750 uploadVideo).
// Service 0x21 (YouTube account linking and video posting).
//   task 1 startAccountRegistration() -> one YouTubeAuthorizationCode,
//   task 3 unregister(),
//   task 4 uploadVideo(u64 fileID, bool isPrivate, u32 numTags, string tag (0x19) x numTags).
// All three change the player's accounts or post content: classified Refused / Social in rules_lobby_extra.inc. A call returns an empty task and logs
// the refusal. Ported for completeness (owner decision: the whole recomp stack).
#pragma once

#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/you_tube_authorization_code.hpp"

namespace online_demonware::bd
{
class YouTube
{
public:
    static constexpr uchar kServiceId = 0x21;
    static constexpr uchar kTaskStartAccountRegistration = 1;
    static constexpr uchar kTaskUnregister = 3;
    static constexpr uchar kTaskUploadVideo = 4;
    static constexpr uint kMaxDeveloperTagSize = 0x19;

    explicit YouTube(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    Reference<RemoteTask> start_account_registration(YouTubeAuthorizationCode* auth_code);
    Reference<RemoteTask> unregister();
    // `developer_tags` is an array of `num_developer_tags` C strings; a null entry fails the write (retail checked every pointer first).
    Reference<RemoteTask> upload_video(ulong64 file_id, bool is_private, uint num_developer_tags, const char* const* developer_tags);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
