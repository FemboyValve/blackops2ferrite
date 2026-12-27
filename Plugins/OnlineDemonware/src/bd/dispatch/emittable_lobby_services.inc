// Every (service, task) pair a lobby-service class of chunk C5a can emit. Same format as emittable_lobby_core.inc. Included inside
// `constexpr TaskSite kSitesLobbyServices[] = { ... };`. Row: { service, task, "Class::function" }. The sentinel row is ignored by the test.
// Chunk C5b adds its own pairs to emittable_lobby_extra.inc.
{ 0, 0, "sentinel" },
// bdStats (service 4)
{ 4, 1, "bdStats::writeStats" },
{ 4, 4, "bdStats::readStatsByRank" },
{ 4, 11, "bdStats::readStatsByLeaderboardIDsAndEntityIDs" },
// bdMessaging (service 6)
{ 6, 0x12, "bdMessaging::sendGlobalInstantMessages" },
// bdKeyArchive (service 0x0f)
{ 0x0f, 2, "bdKeyArchive::read" },
// bdStorage (service 0x0a)
{ 0x0a, 1, "bdStorage::uploadFile" },
{ 0x0a, 3, "bdStorage::getFile" },
{ 0x0a, 5, "bdStorage::listFilesByOwner" },
{ 0x0a, 6, "bdStorage::listAllPublisherFiles" },
{ 0x0a, 7, "bdStorage::getPublisherFile" },
// bdBandwidthTestClient (service 0x12, started with start_lsg_task)
{ 0x12, 1, "bdBandwidthTestClient::finalizeTest" },
// bdMatchMaking (service 0x15)
{ 0x15, 1, "bdMatchMaking::createSession" },
{ 0x15, 2, "bdMatchMaking::updateSession" },
{ 0x15, 3, "bdMatchMaking::deleteSession" },
{ 0x15, 5, "bdMatchMaking::findSessions" },
{ 0x15, 12, "bdMatchMaking::updateSessionPlayers" },
// bdDML (service 0x1b), bdGroup (0x1c), bdEventLog (0x43)
{ 0x1b, 1, "bdDML::recordIP" },
{ 0x1b, 3, "bdDML::getUserHierarchicalData" },
{ 0x1c, 1, "bdGroup::setGroups" },
{ 0x1c, 4, "bdGroup::getGroupCounts" },
{ 0x43, 5, "bdEventLog::recordEventsMixed" },
// bdRichPresenceService (service 0x44)
{ 0x44, 1, "bdRichPresenceService::setInfo" },
// bdPooledStorage (service 0x3a)
{ 0x3a, 1, "bdPooledStorage::getPooledMetaDataByID" },
{ 0x3a, 5, "bdPooledStorage::_preUpload" },
{ 0x3a, 6, "bdPooledStorage::_postUploadFile" },
{ 0x3a, 9, "bdPooledStorage::_preDownload" },
{ 0x3a, 0x11, "bdPooledStorage::_preUploadSummary" },
{ 0x3a, 0x12, "bdPooledStorage::_postUploadSummary" },
{ 0x3a, 0x13, "bdPooledStorage::_preDownloadSummary" },
