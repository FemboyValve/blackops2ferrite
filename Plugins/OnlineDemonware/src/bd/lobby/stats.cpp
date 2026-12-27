// bdStats. Recomp: bdLobby/bdLobby_bdStats.cpp. Every task start goes through the allowlist RemoteTaskDispatcher (service 4: tasks 4 and 11 Read /
// Allowed; task 1 writeStats StatsWrite / Refused, no exceptions).
#include "bd/lobby/stats.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> Stats::read_stats_by_rank(uint leaderboard_id, ulong64 first_rank, StatsInfo* stats, uint max_results)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x53, kServiceId, kTaskReadStatsByRank);
    if (buffer->write_uint32(leaderboard_id) && buffer->write_uint64(first_rank) && buffer->write_uint32(max_results))
    {
        if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskReadStatsByRank, "bdStats::readStatsByRank", "stats", buffer) ==
                LobbyErrorCode::NoError &&
            task)
            task->set_task_result(stats, max_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", "stats", "Failed to write param into buffer");
    return task;
}

Reference<RemoteTask> Stats::read_stats_by_leaderboard_ids_and_entity_ids(
    const ulong64* entity_ids, const uint* leaderboard_ids, StatsInfoEx** results, uint num_leaderboards, uint num_entity_ids)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_leaderboards * 5 + 0x40 + num_entity_ids * 9, kServiceId, kTaskReadStatsByLeaderboardIDsAndEntityIDs);
    bool ok = buffer->write_uint32(num_entity_ids);
    for (uint i = 0; i < num_entity_ids && ok; ++i) ok = buffer->write_uint64(entity_ids[i]);
    ok = ok && buffer->write_uint32(num_leaderboards);
    bool types_match = true;
    uint first_size = 0;
    for (uint i = 0; i < num_leaderboards && ok && types_match; ++i)
    {
        // Retail: every wrapped StatsInfo must have the same size (the rows of one task are one type); a mismatch aborts without a message from the task.
        const uint size = results[i]->m_statsInfo != nullptr ? results[i]->m_statsInfo->size_of() : 0;
        if (first_size == 0 || size == first_size)
        {
            ok = buffer->write_uint32(leaderboard_ids[i]);
            first_size = size;
        }
        else
        {
            types_match = false;
            BD_LOG(LogType::Error, "err/", "stats", "Error: StatsInfo objects do not match.");
        }
    }
    if (!ok)
        BD_LOG(LogType::Warning, "warn/", "stats", "Failed to write param into buffer");
    else if (types_match)
    {
        if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskReadStatsByLeaderboardIDsAndEntityIDs,
                "bdStats::readStatsByLeaderboardIDsAndEntityIDs", "stats", buffer) == LobbyErrorCode::NoError &&
            task)
            task->set_task_result_list(reinterpret_cast<TaskResult**>(results), num_leaderboards * num_entity_ids);
    }
    return task;
}

Reference<RemoteTask> Stats::write_stats(StatsInfo** stats, uint num_stats)
{
    Reference<RemoteTask> task;
    // Counting pass, 0x40 bytes of slack, real storage, then the real writes (the recomp's rewritten body, retail 00a30910).
    Reference<TaskByteBuffer> buffer = make_reference<TaskByteBuffer>(0u, true);
    for (uint i = 0; i < num_stats; ++i) stats[i]->serialize(buffer.get());
    buffer->write(nullptr, 0x40);
    buffer->allocate_buffer();
    RemoteTaskManager::init_task_buffer(buffer, kServiceId, kTaskWriteStats);
    for (uint i = 0; i < num_stats; ++i) stats[i]->serialize(buffer.get());
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskWriteStats, "bdStats::writeStats", "stats", buffer);
    return task;
}
} // namespace online_demonware::bd
