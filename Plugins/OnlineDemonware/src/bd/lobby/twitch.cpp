// bdTwitch. Recomp: bdLobby/bdLobby_bdTwitch.cpp. Both tasks are refused by the allowlist RemoteTaskDispatcher (service 0x1f, writes).
#include "bd/lobby/twitch.hpp"

#include "bd/lobby/service_task.hpp"

#include <cstring>

namespace online_demonware::bd
{
Reference<RemoteTask> Twitch::link_account(const char* token)
{
    Reference<RemoteTask> remote_task;
    uint token_length = 0;
    if (token != nullptr)
    {
        const void* end = std::memchr(token, '\0', kMaxTokenSize);
        token_length = end == nullptr ? kMaxTokenSize : static_cast<uint>(static_cast<const char*>(end) - token);
    }
    Reference<TaskByteBuffer> buffer = make_service_buffer(token_length + 2 + 0x40, kServiceId, kTaskLinkAccount);
    if (buffer->write_string(token, kMaxTokenSize))
        start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskLinkAccount, "bdTwitch::linkAccount", "twitch", buffer);
    else
        BD_LOG(LogType::Warning, "warn/", "twitch", "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> Twitch::unlink_account()
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x40, kServiceId, kTaskUnlinkAccount);
    start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskUnlinkAccount, "bdTwitch::unlinkAccount", "twitch", buffer);
    return remote_task;
}
} // namespace online_demonware::bd
