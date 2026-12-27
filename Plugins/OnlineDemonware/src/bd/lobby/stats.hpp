// bdStats (chunk C5a; recomp bdLobby/bdLobby_bdStats.cpp: 0092e1e0 readStatsByRank, 0092e350 readStatsByLeaderboardIDsAndEntityIDs, 0092e090 writeStats).
// Service 4. Allowlist (rules_lobby_services.inc): task 4 readStatsByRank = Read / Allowed; task 11 readStatsByLeaderboardIDsAndEntityIDs = Read /
// Allowed; task 1 writeStats = StatsWrite / REFUSED, never allowed (EXE_BAD_STATS: the recomp's client does not yet apply the server's end of match
// stat updates, so an upload pairs old stats with the new server signed statsHash). writeStats is ported as code and refused by the dispatcher.
//
// RECOVERY FIX (all three): the recovered signatures put the hidden bdReference result slot in the first argument position and shifted every argument.
// The real signatures (checked against the mangled names in the recomp's exception handlers) are the ones declared here.
#pragma once

#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/stats_info.hpp"

namespace online_demonware::bd
{
class Stats
{
public:
    static constexpr uchar kServiceId = 4;
    static constexpr uchar kTaskWriteStats = 1;
    static constexpr uchar kTaskReadStatsByRank = 4;
    static constexpr uchar kTaskReadStatsByLeaderboardIDsAndEntityIDs = 11;

    explicit Stats(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // Reads `max_results` ranks of one leaderboard starting at `first_rank` into the array `stats` (wire: u32 leaderboard, u64 first rank, u32 max).
    Reference<RemoteTask> read_stats_by_rank(uint leaderboard_id, ulong64 first_rank, StatsInfo* stats, uint max_results);
    // Wire: u32 numEntityIDs, u64 entityID x n, u32 numLeaderboards, u32 leaderboardID x m. `results` is an array of num_leaderboards * num_entity_ids
    // StatsInfoEx pointers (each wrapping a caller owned StatsInfo of the same type); the task fills them.
    Reference<RemoteTask> read_stats_by_leaderboard_ids_and_entity_ids(
        const ulong64* entity_ids, const uint* leaderboard_ids, StatsInfoEx** results, uint num_leaderboards, uint num_entity_ids);
    // Refused by the allowlist (service 4 task 1).
    Reference<RemoteTask> write_stats(StatsInfo** stats, uint num_stats);

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
