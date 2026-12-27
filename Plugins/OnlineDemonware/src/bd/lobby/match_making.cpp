// bdMatchMaking + findSessions. Recomp: bdLobby/bdLobby_bdMatchMaking.cpp (createSession / deleteSession / updateSessionPlayers); the search body is
// the reconstructed client path Game/Client/src/PC/cl_party_pc/cl_session_search.cpp (StartFindSessions, retail 009E5210). Every task start goes
// through the allowlist RemoteTaskDispatcher (service 0x15: task 5 MatchmakingSearch Allowed; tasks 1, 3, 12 Hosting Refused).
//
// RECOVERY FIX (createSession, 00929240): the recovered body took the hidden result slot as sessionInfo and read the session id from an undeclared stack
// slot; the declared arguments are used here. The recomp's deleteSession / updateSessionPlayers had the same shifted-argument defect: the real order is
// deleteSession(sessionID) -> sessionID.serialize ; updateSessionPlayers(sessionID, info, numPlayers) -> sessionID.serialize, u32 numPlayers, info.serialize.
#include "bd/lobby/match_making.hpp"

#include "bd/lobby/service_task.hpp"

namespace online_demonware::bd
{
bool MatchMakingQuery::serialize(ByteBuffer* buffer) const
{
    if (m_queryId != kQueryIdLobbySearch)
    {
        BD_LOG(LogType::Warning, "warn/", "matchmaking", "MatchMakingQuery::serialize: query id %u is not built by this client", m_queryId);
        return false;
    }
    return buffer->write_int32(m_PARAM_SHOW_IN_MATCHMAKING) && buffer->write_int32(m_PARAM_NETCODE_VERSION) && buffer->write_int32(m_PARAM_MAP_PACKS) &&
           buffer->write_int32(m_PARAM_PLAYLIST_VERSION) && buffer->write_int32(m_PARAM_PLAYLIST_NUMBER) && buffer->write_int32(m_PARAM_IS_EMPTY) &&
           buffer->write_int32(m_PARAM_TEAM_SIZE) && buffer->write_float32(m_PARAM_SKILL) && buffer->write_float32(m_PARAM_SKILL_WEIGHT) &&
           buffer->write_int32(m_PARAM_GEO_1) && buffer->write_int32(m_PARAM_GEO_2) && buffer->write_int32(m_PARAM_GEO_3) &&
           buffer->write_int32(m_PARAM_GEO_4) && buffer->write_float32(m_PARAM_GEO_1_WEIGHT) && buffer->write_float32(m_PARAM_GEO_2_WEIGHT) &&
           buffer->write_float32(m_PARAM_GEO_3_WEIGHT) && buffer->write_float32(m_PARAM_GEO_4_WEIGHT);
}

Reference<RemoteTask> MatchMaking::find_sessions(const MatchMakingQuery& query, uint offset, uint max_results, RetailMatchMakingInfo* results)
{
    Reference<RemoteTask> task;
    if (m_remoteTaskManager == nullptr || results == nullptr) return task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(MatchMakingQuery::kRetailSizeOf + 80, kServiceId, kTaskFindSessions);
    const bool written = buffer->write_uint32(query.m_queryId) && buffer->write_uint32(offset) && buffer->write_uint32(max_results);
    // Retail serialises the parameters even when the header writes failed, but only starts the task when they succeeded.
    const bool serialized = query.serialize(buffer.get());
    if (!written || !serialized)
    {
        BD_LOG(LogType::Warning, "warn/", "matchmaking", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskFindSessions, "bdMatchMaking::findSessions", "matchmaking", buffer) ==
            LobbyErrorCode::NoError &&
        task)
        task->set_task_result(results, max_results);
    return task;
}

Reference<RemoteTask> MatchMaking::create_session(const MatchMakingInfo& session_info, SessionID* session_credentials)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(session_info.serialized_capacity() + 0x41, kServiceId, kTaskCreateSession);
    session_info.serialize(buffer.get());
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskCreateSession, "bdMatchMaking::createSession", "matchmaking", buffer) ==
            LobbyErrorCode::NoError &&
        task && session_credentials != nullptr)
        task->set_task_result(session_credentials, 1);
    return task;
}

Reference<RemoteTask> MatchMaking::delete_session(const SessionID& session_id)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4d, kServiceId, kTaskDeleteSession);
    session_id.serialize(buffer.get());
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskDeleteSession, "bdMatchMaking::deleteSession", "matchmaking", buffer);
    return task;
}

Reference<RemoteTask> MatchMaking::update_session(const SessionID& session_id, const MatchMakingInfo& session_info)
{
    // Steam t6mp 009E5010: size = info.sizeOf() + 78; initTaskBuffer(21, 2); sessionID.serialize; info.serialize; the retail ignores the start error (no log;
    // here the shared helper logs a warning, which is harmless).
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(session_info.serialized_capacity() + 78, kServiceId, kTaskUpdateSession);
    session_id.serialize(buffer.get());
    session_info.serialize(buffer.get());
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskUpdateSession, "bdMatchMaking::updateSession", "matchmaking", buffer);
    return task;
}

Reference<RemoteTask> MatchMaking::update_session_players(const SessionID& session_id, const MatchMakingInfo& session_info, uint num_players)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(session_info.serialized_capacity() + 0x53, kServiceId, kTaskUpdateSessionPlayers);
    session_id.serialize(buffer.get());
    buffer->write_uint32(num_players);
    session_info.serialize(buffer.get());
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskUpdateSessionPlayers, "bdMatchMaking::updateSessionPlayers", "matchmaking", buffer);
    return task;
}
} // namespace online_demonware::bd
