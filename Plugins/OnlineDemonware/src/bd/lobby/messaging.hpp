// bdMessaging (chunk C5a; recomp bdLobby/bdLobby_bdMessaging.cpp: 0092d900 sendGlobalInstantMessages). Service 6, task 0x12 sendGlobalInstantMessages =
// Messaging / REFUSED (this client sends no messages). Ported as code; the dispatcher refuses it.
// Wire: blob message (at most 0x1000 bytes, longer messages are truncated with an error), then u64 recipient x n.
// RECOVERY FIX (recomp): the recovered signature put the hidden result slot first and shifted the arguments; the real order is declared here.
#pragma once

#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class Messaging
{
public:
    static constexpr uchar kServiceId = 6;
    static constexpr uchar kTaskSendGlobalInstantMessages = 0x12;
    static constexpr uint kMaxGlobalMessageSize = 0x1000;

    explicit Messaging(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    Reference<RemoteTask> send_global_instant_messages(const ulong64* recipient_uids, uint num_recipients, const void* message, uint msg_size);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
