// bdLeague. Recomp: bdLobby/bdLobby_bdLeague.cpp. Every task start passes through the allowlist RemoteTaskDispatcher (RemoteTaskManager::submit_task
// inside start_service_task); the (service, task) pairs are classified Allowed / Read in rules_lobby_extra.inc.
#include "bd/lobby/league.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "league";
}

Reference<RemoteTask> League::start_id_array_task(uchar service, uchar task, const char* site, const ulong64* ids, uint count, TaskResult* results)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(count * 8 + 0x4b, service, task);
    bool ok = buffer->write_array_start(10, count, 8);
    for (uint i = 0; i < count; ++i) ok = ok && buffer->write_uint64(ids[i]);
    buffer->write_array_end();
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, service, task, site, kChannel, buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(results, count);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> League::get_team_id(const ulong64* user_ids, uint num_user_ids, GenericLeagueID* team_id)
{
    // The retail result count is 1 (the task fills one id), not num_user_ids.
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_user_ids * 8 + 0x4b, kServiceId, kTaskGetTeamID);
    bool ok = buffer->write_array_start(10, num_user_ids, 8);
    for (uint i = 0; i < num_user_ids; ++i) ok = ok && buffer->write_uint64(user_ids[i]);
    buffer->write_array_end();
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskGetTeamID, "bdLeague::getTeamID", kChannel, buffer) ==
            LobbyErrorCode::NoError)
            remote_task->set_task_result(team_id, 1);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> League::get_team_ids_for_user(ulong64 user_id, uchar order, LeagueUserTeamResult* results, uint offset, uint max_results)
{
    Reference<RemoteTask> remote_task;
    const uint capacity = 0x51 + (offset != 0 ? 1u : 0u) + (max_results != 0 ? 1u : 0u) + (user_id != 0 ? 1u : 0u) + (order != 0 ? 1u : 0u);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, kTaskGetTeamIDsForUser);
    if (buffer->write_uint64(user_id) && buffer->write_ubyte8(order) && buffer->write_uint32(offset) && buffer->write_uint32(max_results))
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskGetTeamIDsForUser, "bdLeague::getTeamIDsForUser", kChannel,
                buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(results, max_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> League::get_team_infos(const ulong64* team_ids, LeagueTeamInfo* team_infos, uint count)
{
    return start_id_array_task(kServiceId, kTaskGetTeamInfos, "bdLeague::getTeamInfos", team_ids, count, team_infos);
}

Reference<RemoteTask> League::get_team_member_infos(const ulong64* team_ids, LeagueTeamMemberInfo* team_member_infos, uint count)
{
    return start_id_array_task(kServiceId, kTaskGetTeamMemberInfos, "bdLeague::getTeamMemberInfos", team_ids, count, team_member_infos);
}

Reference<RemoteTask> League::get_subdivision_infos(const ulong64* subdivision_ids, LeagueSubdivisionInfo* subdivision_infos, uint count)
{
    return start_id_array_task(kServiceId, kTaskGetSubdivisionInfos, "bdLeague::getSubdivisionInfos", subdivision_ids, count, subdivision_infos);
}

Reference<RemoteTask> League::get_team_subdivision_history(ulong64 team_id, ulong64 league_id, const ulong64* season_ids,
    LeagueSubdivisionHistoryResult* histories, uint count)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(count * 8 + 0x5d, kServiceId, kTaskGetTeamSubdivisionHistory);
    // Retail ignores the result of the first two writes (only the array writes feed the success flag); kept.
    buffer->write_uint64(team_id);
    buffer->write_uint64(league_id);
    bool ok = buffer->write_array_start(10, count, 8);
    for (uint i = 0; i < count; ++i) ok = ok && buffer->write_uint64(season_ids[i]);
    buffer->write_array_end();
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskGetTeamSubdivisionHistory, "bdLeague::getTeamSubdivisionHistory",
                kChannel, buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(histories, count);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> League::read_stats_by_rank(ulong64 subdivision_id, uint first_rank, LeagueStatsInfo* stats_infos, uint max_results)
{
    Reference<RemoteTask> remote_task;
    const uint capacity = 0x50 + (max_results != 0 ? 1u : 0u) + (stats_infos != nullptr ? 1u : 0u) + (subdivision_id != 0 || first_rank != 0 ? 1u : 0u);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kStatsServiceId, kTaskReadStatsByRank);
    if (buffer->write_uint64(subdivision_id) && buffer->write_uint32(first_rank) && buffer->write_uint32(max_results))
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kStatsServiceId, kTaskReadStatsByRank, "bdLeague::readStatsByRank", kChannel,
                buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(stats_infos, max_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> League::read_stats_by_pivot(ulong64 team_id, ulong64 subdivision_id, LeagueStatsInfo* stats_infos, uint max_results)
{
    Reference<RemoteTask> remote_task;
    const uint capacity = 0x54 + (max_results != 0 ? 1u : 0u) + (subdivision_id != 0 || stats_infos != nullptr ? 1u : 0u) + (team_id != 0 ? 1u : 0u);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kStatsServiceId, kTaskReadStatsByPivot);
    if (buffer->write_uint64(team_id) && buffer->write_uint64(subdivision_id) && buffer->write_uint32(max_results))
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kStatsServiceId, kTaskReadStatsByPivot, "bdLeague::readStatsByPivot", kChannel,
                buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(stats_infos, max_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}
} // namespace online_demonware::bd
