// bdKeyArchive (chunk C5a; recomp bdLobby/bdLobby_bdKeyArchive.cpp: 00930bc0 read). Service 0x0f, task 2 read = Read / Allowed (rules_lobby_services.inc).
// Wire: u64 entityID, u16 category, bool readDedicated, u16 index x numValues. The reply rows are KeyValuePair (C4 header): u16 index, i64 value.
// RECOVERY FIX (recomp): the recovered signature put the hidden result slot first and shifted every argument (entityID was read from the result
// slot); the real arguments are (entityID, category, readDedicated, keyValuePairs, numValues). The writing side of the key archive (task 1) has no
// recomp function and is not emitted.
#pragma once

#include "bd/lobby/key_value_pair.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class KeyArchive
{
public:
    static constexpr uchar kServiceId = 0x0f;
    static constexpr uchar kTaskRead = 2;

    explicit KeyArchive(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // `key_value_pairs` holds num_values entries whose m_index selects the keys to read; the task fills m_value of each (the array must outlive the task).
    Reference<RemoteTask> read(ulong64 entity_id, ushort category, bool read_dedicated, KeyValuePair* key_value_pairs, uint num_values);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
