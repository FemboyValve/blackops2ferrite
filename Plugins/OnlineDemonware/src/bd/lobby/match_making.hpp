// bdMatchMaking (chunk C5a; recomp bdLobby/bdLobby_bdMatchMaking.cpp: 00929240 createSession, 009294b0 deleteSession, 00929370 updateSessionPlayers)
// + the public SEARCH task findSessions + MatchMakingQuery. Service 0x15.
//
// SEARCH TASK (the open blocker of phase 0, resolved from evidence): the recomp's reconstructed client search path (Game/Client/src/PC/cl_party_pc/
// cl_session_search.cpp, written from the decrypted Steam t6mp: Session_FindSessions 008537B0 -> Session_SetupMatchMakingQuery 00850AE0 -> dwFindSessions
// 0059F120 -> bdMatchMaking::findSessions 009E5210 -> MatchMakingQuery::serialize 005A5AF0) sends   service 0x15, task 5   with the body
//     u32 queryId (2 = "public lobby search"), u32 offset (0), u32 maxResults (50), then the MatchMakingQuery for query id 2 (17 typed values, below).
// The reply rows are RetailMatchMakingInfo (match_making_info.hpp). The redacted real join trace shows the same call: "finding sessions with
// netcodeversion ..., mappacks ..., playlistversion ..., playlistNumber ..., teamsize ..., skill ..." followed by "Backend returned N results".
// (service 0x15, task 5) is classified MatchmakingSearch / Allowed in rules_lobby_services.inc. Hosting (createSession 1, deleteSession 3,
// updateSessionPlayers 12) is ported as code and classified Hosting / Refused: they never reach the wire.
//
// MatchMakingQuery wire for query id 2, in order (typed buffer; 0x7fffffff / 2^31f / 0xffffffff encode as the NaN "ignore" tag, see ByteBuffer):
//   i32 SHOW_IN_MATCHMAKING, NETCODE_VERSION, MAP_PACKS, PLAYLIST_VERSION, PLAYLIST_NUMBER, IS_EMPTY, TEAM_SIZE ; f32 SKILL, SKILL_WEIGHT ;
//   i32 GEO_1..GEO_4 ; f32 GEO_1_WEIGHT .. GEO_4_WEIGHT
// Capacity of the search buffer: 88 (retail sizeof(MatchMakingQuery)) + 80.
#pragma once

#include "bd/lobby/match_making_info.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/session_id.hpp"

namespace online_demonware::bd
{
// Retail MatchMakingQuery (ctor 005A5A70: every integer defaults to the ignore sentinel, weights to 0, skill to the float sentinel 2^31).
struct MatchMakingQuery
{
    static constexpr uint kQueryIdLobbySearch = 2;
    static constexpr int kIgnore = 0x7fffffff;
    static constexpr float kIgnoreFloat = 2147483648.0f;
    static constexpr uint kRetailSizeOf = 88;

    uint m_queryId = kQueryIdLobbySearch;
    ulong64 m_PARAM_GAME_SECURITY_ID = 0xffffffff7fffffffull;
    int m_PARAM_SHOW_IN_MATCHMAKING = kIgnore;
    int m_PARAM_NETCODE_VERSION = RetailMatchMakingInfo::kNetcodeVersionDefault;
    int m_PARAM_MAP_PACKS = kIgnore;
    int m_PARAM_PLAYLIST_VERSION = kIgnore;
    int m_PARAM_PLAYLIST_NUMBER = kIgnore;
    int m_PARAM_IS_EMPTY = kIgnore;
    int m_PARAM_TEAM_SIZE = kIgnore;
    float m_PARAM_SKILL = kIgnoreFloat;
    float m_PARAM_SKILL_WEIGHT = 0.0f;
    int m_PARAM_GEO_1 = kIgnore;
    int m_PARAM_GEO_2 = kIgnore;
    int m_PARAM_GEO_3 = kIgnore;
    int m_PARAM_GEO_4 = kIgnore;
    float m_PARAM_GEO_1_WEIGHT = 0.0f;
    float m_PARAM_GEO_2_WEIGHT = 0.0f;
    float m_PARAM_GEO_3_WEIGHT = 0.0f;
    float m_PARAM_GEO_4_WEIGHT = 0.0f;

    // MatchMakingQuery::serialize (005A5AF0), query id 2 only (the only form the client builds); false for any other id (logged).
    bool serialize(ByteBuffer* buffer) const;
};

class MatchMaking
{
public:
    static constexpr uchar kServiceId = 0x15;
    static constexpr uchar kTaskCreateSession = 1;
    static constexpr uchar kTaskUpdateSession = 2;
    static constexpr uchar kTaskDeleteSession = 3;
    static constexpr uchar kTaskFindSessions = 5;
    static constexpr uchar kTaskUpdateSessionPlayers = 12;
    static constexpr uint kMaxSessionResults = 50;

    explicit MatchMaking(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // The public session SEARCH (service 0x15 task 5, kind MatchmakingSearch). `results` points at an array of `max_results` RetailMatchMakingInfo
    // that must outlive the task; the reply rows are deserialised into it (RemoteTask::get_num_results() rows). Empty task when the dispatcher refused
    // or the buffer could not be written.
    Reference<RemoteTask> find_sessions(const MatchMakingQuery& query, uint offset, uint max_results, RetailMatchMakingInfo* results);

    // Hosting (Refused by the allowlist, ported for completeness): the task result `session_credentials` receives the server's session id.
    Reference<RemoteTask> create_session(const MatchMakingInfo& session_info, SessionID* session_credentials);
    Reference<RemoteTask> delete_session(const SessionID& session_id);
    // The PC client's update (Steam t6mp 009E5010): service 0x15 task 2, wire = session id then the info, no trailing count. Hosting: Refused.
    Reference<RemoteTask> update_session(const SessionID& session_id, const MatchMakingInfo& session_info);
    // The dedicated server's variant (task 12, trailing u32 player count), kept for completeness.
    Reference<RemoteTask> update_session_players(const SessionID& session_id, const MatchMakingInfo& session_info, uint num_players);

    RemoteTaskManager* get_remote_task_manager() const { return m_remoteTaskManager; }

private:
    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
