// dwMatchMaking (chunk C5a; recomp dw/dwMatchMaking.cpp: 00531e70 dwCreateSession, 005320b0 dwDeleteSession, 00531fb0 dwUpdateSession) + the client's
// dwFindSessions (retail 0059F120, from the recomp's reconstructed Game/Client/src/PC/cl_party_pc/cl_session_search.cpp). Glue between the title and
// bdMatchMaking over the per controller lobby service (dwGetLobby).
//
// Differences from the recomp: the TaskManager2 records / dwConnectionErrorHandler are the game's task glue and are not ported; every function returns the
// remote task (empty when the lobby is not connected or the dispatcher refused the pair) and the caller (the ABI adapter) tracks it.
// RECOVERY FIX kept (dwCreateSession): dwGetLocalCommonAddr's owned reference is applied to the session info by value and released on every path
// (the recovered body read an uninitialised local); the host address is the local common address.
// Allowlist: find_sessions = (0x15, 5) MatchmakingSearch / Allowed; create / delete / update = Hosting / Refused (hosting comes later).
#pragma once

#include "bd/core/common_addr.hpp"
#include "bd/lobby/match_making.hpp"

namespace online_demonware::bd
{
// dwFindSessions: searches public sessions (query id 2), up to `max_results` (<= MatchMaking::kMaxSessionResults) rows into `results`.
Reference<RemoteTask> dw_find_sessions(uint controller_index, const MatchMakingQuery& query, RetailMatchMakingInfo* results, uint max_results);
// dwCreateSession: `local_common_addr` becomes the host address of `session_info`. Refused by the allowlist.
Reference<RemoteTask> dw_create_session(uint controller_index, MatchMakingInfo& session_info, const Reference<CommonAddr>& local_common_addr, SessionID* credentials);
// dwDeleteSession / dwUpdateSession (refused by the allowlist). RECOVERY FIX (Steam t6mp dwUpdateSession 0059F020): the PC client calls bdMatchMaking::updateSession
// (task 0x15/2, no player count) only when the local common address is known, and clears the info's dirty flag after a successful start.
Reference<RemoteTask> dw_delete_session(uint controller_index, const SessionID& session_id);
Reference<RemoteTask> dw_update_session(uint controller_index, const SessionID& session_id, MatchMakingInfo& session_info);
} // namespace online_demonware::bd
