// dwStats glue. Recomp: dw/dwStats.cpp. The tasks start in bdStats through the allowlist RemoteTaskDispatcher.
#include "bd/dw/dw_stats.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
Stats* get_stats(uint controller_index)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    return lobby != nullptr ? lobby->get_service<Stats>("bdLobbyService::getStats") : nullptr;
}
} // namespace

Reference<RemoteTask> dw_read_stats_by_rank(uint controller_index, uint leaderboard_id, uint top_rank, StatsInfo* stats_info, uint max_results)
{
    Stats* stats = get_stats(controller_index);
    if (stats == nullptr) return Reference<RemoteTask>();
    Reference<RemoteTask> task = stats->read_stats_by_rank(leaderboard_id, top_rank, stats_info, max_results);
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in dwReadStatsByRank.");
    return task;
}

Reference<RemoteTask> dw_read_stats_for_users_from_lbs(uint controller_index, const uint* leaderboard_ids, uint num_leaderboards, const ulong64* entity_ids,
    uint num_entity_ids, StatsInfoEx** stats_info)
{
    Stats* stats = get_stats(controller_index);
    if (stats == nullptr) return Reference<RemoteTask>();
    Reference<RemoteTask> task = stats->read_stats_by_leaderboard_ids_and_entity_ids(entity_ids, leaderboard_ids, stats_info, num_leaderboards, num_entity_ids);
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in dwReadStatsForUsers.");
    return task;
}

Reference<RemoteTask> dw_write_stats(uint controller_index, StatsInfo** stats_info, uint num_stats)
{
    Stats* stats = get_stats(controller_index);
    if (stats == nullptr) return Reference<RemoteTask>();
    return stats->write_stats(stats_info, num_stats);
}
} // namespace online_demonware::bd
