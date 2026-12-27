// Classification rows of the lobby services (chunk C5a owns this file; chunk C5b classifies its own services in rules_lobby_extra.inc). Same row format as
// rules_lobby_core.inc. Included inside `constexpr TaskRule kRulesLobbyServices[] = { ... };` with `using C = TaskClass; using K = TaskKind;` in scope.
// Row: { service, task, C::Allowed|C::Refused, K::<kind>, "Class::function", "provenance / note" }. The first row is a sentinel that matches nothing.
//
// Policy (owner decisions, Docs/DemonwarePort.md section 1 and 6): reads and the public matchmaking SEARCH are Allowed; every write (stats, storage,
// matchmaking create / update / delete, messaging, IP recording, group set, event log) is Refused. Stats and storage writes never become Allowed
// (EXE_BAD_STATS). The kind of an Allowed row must be an allowed kind (Read / MatchmakingSearch), the dispatcher test enforces it.
// Evidence: the (service, task) ids come from the recomp's initTaskBuffer call sites (Engine/Demonware/bdLobby/*.cpp) and, for the search, from the
// reconstructed client path Game/Client/src/PC/cl_party_pc/cl_session_search.cpp (retail 009E5210); the installed .text is SteamStub encrypted, so
// no id could be checked inside t6mp.exe / t6zm.exe (provenance rows say so).
{ 0, 0, C::Unclassified, K::Other, "sentinel", "" },
// service 4: stats
{ 4, 1, C::Refused, K::StatsWrite, "bdStats::writeStats", "EXE_BAD_STATS: old stats + new server-signed statsHash; never allowed" },
{ 4, 4, C::Allowed, K::Read, "bdStats::readStatsByRank", "bdStats 0092e1e0" },
{ 4, 11, C::Allowed, K::Read, "bdStats::readStatsByLeaderboardIDsAndEntityIDs", "bdStats 0092e350" },
// service 6: messaging, 0x0c: title utilities (emitted by C4, classified here), 0x0f: key archive
{ 6, 0x12, C::Refused, K::Messaging, "bdMessaging::sendGlobalInstantMessages", "bdMessaging 0092d900; no messages are sent" },
{ 0x0c, 6, C::Allowed, K::Read, "bdTitleUtilities::getServerTime", "bdTitleUtilities 0092e5f0 (emitted by chunk C4)" },
{ 0x0f, 2, C::Allowed, K::Read, "bdKeyArchive::read", "bdKeyArchive 00930bc0" },
// service 0x0a: storage (reads allowed, the upload is refused, no exceptions)
{ 0x0a, 1, C::Refused, K::StorageWrite, "bdStorage::uploadFile", "bdStorage 00930d80; storage writes never allowed" },
{ 0x0a, 3, C::Allowed, K::Read, "bdStorage::getFile", "bdStorage 00930f70" },
{ 0x0a, 5, C::Allowed, K::Read, "bdStorage::listFilesByOwner", "bdStorage 00931110" },
{ 0x0a, 6, C::Allowed, K::Read, "bdStorage::listAllPublisherFiles", "bdStorage 009312f0" },
{ 0x0a, 7, C::Allowed, K::Read, "bdStorage::getPublisherFile", "bdStorage 009314c0" },
// service 0x12: bandwidth test (the finalize report; the request task of a test has no recomp function and is not emitted)
{ 0x12, 1, C::Refused, K::Telemetry, "bdBandwidthTestClient::finalizeTest", "bdBandwidthTest 0093cb00; reports measurements, no telemetry" },
// service 0x15: matchmaking. SEARCH = task 5 (cl_session_search.cpp, retail 009E5210); hosting is refused until the host phase.
{ 0x15, 1, C::Refused, K::Hosting, "bdMatchMaking::createSession", "bdMatchMaking 00929240; join first, no hosting" },
{ 0x15, 2, C::Refused, K::Hosting, "bdMatchMaking::updateSession", "Steam t6mp 009E5010 (PC client dwUpdateSession 0059F020); join first, no hosting" },
{ 0x15, 3, C::Refused, K::Hosting, "bdMatchMaking::deleteSession", "bdMatchMaking 009294b0; join first, no hosting" },
{ 0x15, 5, C::Allowed, K::MatchmakingSearch, "bdMatchMaking::findSessions", "retail 009E5210 (cl_session_search.cpp); public match session search, query id 2" },
{ 0x15, 12, C::Refused, K::Hosting, "bdMatchMaking::updateSessionPlayers", "bdMatchMaking 00929370; join first, no hosting" },
// service 0x1b DML, 0x1c groups, 0x43 event log
{ 0x1b, 1, C::Refused, K::Telemetry, "bdDML::recordIP", "bdDML 00936dc0; tells the server our IP" },
{ 0x1b, 3, C::Allowed, K::Read, "bdDML::getUserHierarchicalData", "bdDML 00936ee0" },
{ 0x1c, 1, C::Refused, K::Social, "bdGroup::setGroups", "bdGroup 00939e60; changes group membership" },
{ 0x1c, 4, C::Allowed, K::Read, "bdGroup::getGroupCounts", "bdGroup 0093a020" },
// service 0x44: rich presence. The ONE write the plugin sends: owner decision 2026-12-04 ("we port it as faithfully as possible"), recomp commit 2cbd09a. It
// publishes only the client presence context (20 bytes: protocol hash, presence state, gametype, map, joinable); no stats, storage, session or group data.
{ 0x44, 1, C::Allowed, K::PresencePublish, "bdRichPresenceService::setInfo", "retail 009e8c40 (recomp 2cbd09a); owner decision 2026-12-04: the one allowed Demonware write" },
{ 0x43, 5, C::Refused, K::Telemetry, "bdEventLog::recordEventsMixed", "bdEventLog 0092dd20; no telemetry" },
// service 0x3a: pooled storage (metadata / download URL lookups allowed, every upload step refused)
{ 0x3a, 1, C::Allowed, K::Read, "bdPooledStorage::getPooledMetaDataByID", "bdPooledStorage 00932d30" },
{ 0x3a, 5, C::Refused, K::StorageWrite, "bdPooledStorage::_preUpload", "bdPooledStorage 00932e60; storage writes never allowed" },
{ 0x3a, 6, C::Refused, K::StorageWrite, "bdPooledStorage::_postUploadFile", "bdPooledStorage 00933050; storage writes never allowed" },
{ 0x3a, 9, C::Allowed, K::Read, "bdPooledStorage::_preDownload", "bdPooledStorage 009332d0" },
{ 0x3a, 0x11, C::Refused, K::StorageWrite, "bdPooledStorage::_preUploadSummary", "bdPooledStorage 009333e0; storage writes never allowed" },
{ 0x3a, 0x12, C::Refused, K::StorageWrite, "bdPooledStorage::_postUploadSummary", "bdPooledStorage 009331d0; storage writes never allowed" },
{ 0x3a, 0x13, C::Allowed, K::Read, "bdPooledStorage::_preDownloadSummary", "bdPooledStorage 00933590" },
