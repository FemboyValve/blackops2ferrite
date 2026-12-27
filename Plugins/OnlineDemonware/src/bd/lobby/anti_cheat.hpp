// bdAntiCheat (chunk C4; recomp bdLobby/bdLobby_bdAntiCheat.cpp: 0093a8d0 answerChallenges; the constructor is the bdSequenceNumber(int)
// COMDAT at 00925f00 that Ghidra picked: it stores the remote task manager). Service 0x26.
//
// Allowlist (rules_lobby_core.inc): task 2 answerChallenges = AntiCheatAnswer, task 4 reportConsoleDetails (client_anticheat_report) =
// ConsoleDetailsReport, both Allowed (owner decision: ported fully even though Demonware sends no challenges today).
#pragma once

#include "bd/lobby/anti_cheat_responses.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class AntiCheat
{
public:
    static constexpr uchar kServiceId = 0x26;
    static constexpr uchar kTaskAnswerChallenges = 2;
    static constexpr uchar kTaskReportConsoleDetails = 4;

    explicit AntiCheat(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // Sends the answers (service 0x26 task 2). The returned task is empty when the buffer could not be written, the dispatcher refused or the
    // start failed (the failure is logged).
    Reference<RemoteTask> answer_challenges(const AntiCheatResponses& responses);

    RemoteTaskManager* get_remote_task_manager() const { return m_remoteTaskManager; }

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
