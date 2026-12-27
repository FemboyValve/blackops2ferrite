// dwMatchMaking glue. Recomp: dw/dwMatchMaking.cpp. The tasks start in bdMatchMaking through the allowlist RemoteTaskDispatcher.
#include "bd/dw/dw_match_making.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
MatchMaking* get_match_making(uint controller_index)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    return lobby != nullptr ? lobby->get_service<MatchMaking>("bdLobbyService::getMatchMaking") : nullptr;
}
} // namespace

Reference<RemoteTask> dw_find_sessions(uint controller_index, const MatchMakingQuery& query, RetailMatchMakingInfo* results, uint max_results)
{
    MatchMaking* match_making = get_match_making(controller_index);
    if (match_making == nullptr) return Reference<RemoteTask>(); // retail returns and leaves the task record unstarted
    if (max_results > MatchMaking::kMaxSessionResults) max_results = MatchMaking::kMaxSessionResults;
    BD_LOG(LogType::Info, "info/", "matchmaking",
        "finding sessions with netcodeversion %i, mappacks %i, playlistversion %i, playlistNumber %i, teamsize %i, skill %f", query.m_PARAM_NETCODE_VERSION,
        query.m_PARAM_MAP_PACKS, query.m_PARAM_PLAYLIST_VERSION, query.m_PARAM_PLAYLIST_NUMBER, query.m_PARAM_TEAM_SIZE, static_cast<double>(query.m_PARAM_SKILL));
    return match_making->find_sessions(query, 0, max_results, results);
}

Reference<RemoteTask> dw_create_session(uint controller_index, MatchMakingInfo& session_info, const Reference<CommonAddr>& local_common_addr, SessionID* credentials)
{
    MatchMaking* match_making = get_match_making(controller_index);
    if (match_making == nullptr || local_common_addr.is_null()) return Reference<RemoteTask>(); // retail: no address, no task
    session_info.set_host_addr(local_common_addr);
    return match_making->create_session(session_info, credentials);
}

Reference<RemoteTask> dw_delete_session(uint controller_index, const SessionID& session_id)
{
    MatchMaking* match_making = get_match_making(controller_index);
    return match_making != nullptr ? match_making->delete_session(session_id) : Reference<RemoteTask>();
}

Reference<RemoteTask> dw_update_session(uint controller_index, const SessionID& session_id, MatchMakingInfo& session_info)
{
    MatchMaking* match_making = get_match_making(controller_index);
    if (match_making == nullptr || dw_get_local_common_addr().is_null()) return Reference<RemoteTask>();
    Reference<RemoteTask> task = match_making->update_session(session_id, session_info);
    if (task) session_info.clear_dirty(); // retail: m_dirty = 0 once the task exists
    return task;
}
} // namespace online_demonware::bd
