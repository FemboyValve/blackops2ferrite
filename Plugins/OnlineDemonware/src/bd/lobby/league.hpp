// bdLeague (chunk C5b; recomp bdLobby/bdLobby_bdLeague.cpp: 00938b90 getTeamID, 00939070 getTeamIDsForUser, 00938d30 getTeamInfos, 00938ed0
// getTeamMemberInfos, 00939230 getSubdivisionInfos, 009393d0 getTeamSubdivisionHistory, 00939590 readStatsByRank, 00939730 readStatsByPivot).
//
// The league service. Two Demonware services: 0x51 (team / subdivision queries) and 0x52 (league leaderboards). EVERY method is a READ query:
//   service 0x51: task 1 getTeamID, 2 getTeamIDsForUser, 6 getTeamInfos, 8 getTeamMemberInfos, 0x14 getSubdivisionInfos, 0x15 getTeamSubdivisionHistory
//   service 0x52: task 3 readStatsByRank, 4 readStatsByPivot
// All are classified Allowed / Read in rules_lobby_extra.inc. The recomp has NO league write task (league stats are uploaded through the stats service,
// bdStats::writeStats, which stays refused). Every start passes through the allowlist dispatcher (RemoteTaskManager::submit_task).
//
// Parameter order is the retail one; the recomp decompile shifted the arguments by the hidden result slot, the wire layouts below were re-derived from
// the write order of the buffer (see Docs/DemonwareProvenance.md).
#pragma once

#include "bd/lobby/generic_league_id.hpp"
#include "bd/lobby/league_stats_info.hpp"
#include "bd/lobby/league_subdivision_history_result.hpp"
#include "bd/lobby/league_subdivision_info.hpp"
#include "bd/lobby/league_team_info.hpp"
#include "bd/lobby/league_team_member_info.hpp"
#include "bd/lobby/league_user_team_result.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class League
{
public:
    static constexpr uchar kServiceId = 0x51;
    static constexpr uchar kStatsServiceId = 0x52;
    static constexpr uchar kTaskGetTeamID = 1;
    static constexpr uchar kTaskGetTeamIDsForUser = 2;
    static constexpr uchar kTaskGetTeamInfos = 6;
    static constexpr uchar kTaskGetTeamMemberInfos = 8;
    static constexpr uchar kTaskGetSubdivisionInfos = 0x14;
    static constexpr uchar kTaskGetTeamSubdivisionHistory = 0x15;
    static constexpr uchar kTaskReadStatsByRank = 3;   // service 0x52
    static constexpr uchar kTaskReadStatsByPivot = 4;  // service 0x52

    explicit League(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // Wire: array(u64) of user ids. Result: one GenericLeagueID.
    Reference<RemoteTask> get_team_id(const ulong64* user_ids, uint num_user_ids, GenericLeagueID* team_id);
    // Wire: u64 userID, u8 order, u32 offset, u32 maxResults. Result: up to max_results LeagueUserTeamResult.
    Reference<RemoteTask> get_team_ids_for_user(ulong64 user_id, uchar order, LeagueUserTeamResult* results, uint offset, uint max_results);
    // Wire: array(u64) of team ids. Result: `count` LeagueTeamInfo.
    Reference<RemoteTask> get_team_infos(const ulong64* team_ids, LeagueTeamInfo* team_infos, uint count);
    // Wire: array(u64) of team ids. Result: `count` LeagueTeamMemberInfo.
    Reference<RemoteTask> get_team_member_infos(const ulong64* team_ids, LeagueTeamMemberInfo* team_member_infos, uint count);
    // Wire: array(u64) of subdivision ids. Result: `count` LeagueSubdivisionInfo.
    Reference<RemoteTask> get_subdivision_infos(const ulong64* subdivision_ids, LeagueSubdivisionInfo* subdivision_infos, uint count);
    // Wire: u64 teamID, u64 leagueID, array(u64) of season ids. Result: `count` LeagueSubdivisionHistoryResult.
    Reference<RemoteTask> get_team_subdivision_history(ulong64 team_id, ulong64 league_id, const ulong64* season_ids,
        LeagueSubdivisionHistoryResult* histories, uint count);
    // Service 0x52. Wire: u64 subdivisionID, u32 firstRank, u32 maxResults. Result: up to max_results LeagueStatsInfo.
    Reference<RemoteTask> read_stats_by_rank(ulong64 subdivision_id, uint first_rank, LeagueStatsInfo* stats_infos, uint max_results);
    // Service 0x52. Wire: u64 teamID, u64 subdivisionID, u32 maxResults. Result: up to max_results LeagueStatsInfo.
    Reference<RemoteTask> read_stats_by_pivot(ulong64 team_id, ulong64 subdivision_id, LeagueStatsInfo* stats_infos, uint max_results);

private:
    // The three methods that write an id array share this body: buffer, array of u64, start, result list.
    Reference<RemoteTask> start_id_array_task(uchar service, uchar task, const char* site, const ulong64* ids, uint count, TaskResult* results);

    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
