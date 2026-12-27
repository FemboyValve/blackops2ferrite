// bdTwitch (chunk C5b; recomp bdLobby/bdLobby_bdTwitch.cpp: 00933df0 linkAccount, 00933f60 unlinkAccount). Service 0x1f (Twitch account linking).
//   task 1 linkAccount(string token (0x400)), task 2 unlinkAccount().
// Both change the player's account (a write on the account service): classified Refused / Social in rules_lobby_extra.inc, so a call returns an empty
// task and logs the refusal. Ported for completeness (owner decision: the whole recomp stack).
#pragma once

#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class Twitch
{
public:
    static constexpr uchar kServiceId = 0x1f;
    static constexpr uchar kTaskLinkAccount = 1;
    static constexpr uchar kTaskUnlinkAccount = 2;
    static constexpr uint kMaxTokenSize = 0x400;

    explicit Twitch(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    Reference<RemoteTask> link_account(const char* token);
    Reference<RemoteTask> unlink_account();

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
