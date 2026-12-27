// bdRichPresenceService (recomp bdLobby/bdLobby_bdLobbyService.cpp, commit 2cbd09a, retail dump 009e6130 bdLobbyService::getRichPresence / 009e8c40
// bdRichPresenceService::setInfo). Service 0x44. Allowlist: task 1 setInfo = PresencePublish / Allowed. It is the ONE Demonware write the plugin
// sends, an owner decision of 2026-12-04 ("we port it as faithfully as possible"): retail clients publish their presence context to the service
// and friends read it. It changes no stats, storage, party session, message or group membership. Every other write stays refused.
// Wire (retail 009e8c40): a 0x6a byte typed task buffer, initTaskBuffer(0x44, 1), writeUInt64(0) (the owner id: 0 = us), writeBlob(info, count),
// startTask. Retail logs nothing when a write fails.
#pragma once

#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class RichPresenceService
{
public:
    static constexpr uchar kServiceId = 0x44;
    static constexpr uchar kTaskSetInfo = 1;
    static constexpr uint kBufferCapacity = 0x6a; // retail 009e8c40: new bdTaskByteBuffer(0x6a, true)

    explicit RichPresenceService(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // bdRichPresenceService::setInfo: the presence bytes of a bdRichPresenceInfo (+5, m_count bytes). A null reference when a write failed.
    Reference<RemoteTask> set_info(const void* rich_presence, uint count);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
