// dwStats (chunk C5a; recomp dw/dwStats.cpp: 00534fe0 dwReadStatsByRank, 005350c0 dwReadStatsForUsersFromLbs, 00534f20 dwWriteStats). Glue between the
// title and bdStats over the per controller lobby service. The TaskManager2 records are not ported (the remote task is returned).
// Allowlist: the two reads = (4, 4) / (4, 11) Read / Allowed; dwWriteStats = (4, 1) StatsWrite / REFUSED, never allowed. The recomp's integrity scanner
// call before the write (BO2_NOT_RETAIL, 004eba8c) is not ported.
// dwReadStatsByRank: the recomp's wrapper has no result count (the recovered call lost it); it is an explicit argument here.
#pragma once

#include "bd/lobby/stats.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_read_stats_by_rank(uint controller_index, uint leaderboard_id, uint top_rank, StatsInfo* stats_info, uint max_results);
Reference<RemoteTask> dw_read_stats_for_users_from_lbs(uint controller_index, const uint* leaderboard_ids, uint num_leaderboards, const ulong64* entity_ids,
    uint num_entity_ids, StatsInfoEx** stats_info);
// Refused by the allowlist.
Reference<RemoteTask> dw_write_stats(uint controller_index, StatsInfo** stats_info, uint num_stats);
} // namespace online_demonware::bd
