// Classification rows of the completeness services (chunk C5b owns this file): leagues, content streaming (service 0x32), Twitch, YouTube, vote rank.
// Included by remote_task_dispatcher.cpp INSIDE `constexpr TaskRule kRulesLobbyServices[] = { ... };` right behind rules_lobby_services.inc (same row
// format, `using C = TaskClass; using K = TaskKind;` in scope). There is NO sentinel row here: the sentinel of rules_lobby_services.inc starts the array.
// Row: { service, task, C::Allowed|C::Refused, K::<kind>, "Class::function", "provenance row id / note" }.
// A (service, task) pair is classified exactly once across rules_lobby_core.inc, rules_lobby_services.inc and this file (the dispatcher test enforces it).
// Policy (owner decision): reads Allowed; EVERY write Refused (content upload / delete / copy, vote submit, account linking, video posting, telemetry).
//
// ---- service 0x51 / 0x52: leagues (bdLeague). Provenance: bdLeague (recomp bdLobby/bdLobby_bdLeague.cpp), exe check: no (see DemonwareProvenance.md). ----
{ 0x51, 1, C::Allowed, K::Read, "bdLeague::getTeamID", "bdLeague 00938b90" },
{ 0x51, 2, C::Allowed, K::Read, "bdLeague::getTeamIDsForUser", "bdLeague 00939070" },
{ 0x51, 6, C::Allowed, K::Read, "bdLeague::getTeamInfos", "bdLeague 00938d30" },
{ 0x51, 8, C::Allowed, K::Read, "bdLeague::getTeamMemberInfos", "bdLeague 00938ed0" },
{ 0x51, 0x14, C::Allowed, K::Read, "bdLeague::getSubdivisionInfos", "bdLeague 00939230" },
{ 0x51, 0x15, C::Allowed, K::Read, "bdLeague::getTeamSubdivisionHistory", "bdLeague 009393d0" },
{ 0x52, 3, C::Allowed, K::Read, "bdLeague::readStatsByRank", "bdLeague 00939590" },
{ 0x52, 4, C::Allowed, K::Read, "bdLeague::readStatsByPivot", "bdLeague 00939730" },
// ---- service 0x32: content streaming (bdContentStreaming). The pre-download tasks only answer the download URL: reads. Everything that creates, replaces,
// deletes or copies a file on the content servers (upload / delete / copy, summary upload) is a write: Refused. ----
{ 0x32, 1, C::Allowed, K::Read, "bdContentStreaming::getFileMetaDataByID", "bdContentStreaming 0092e780" },
{ 0x32, 3, C::Allowed, K::Read, "bdContentStreaming::listAllPublisherFiles", "bdContentStreaming 0092ea40" },
{ 0x32, 5, C::Refused, K::StorageWrite, "bdContentStreaming::_preUpload", "bdContentStreaming 0092eba0: upload of a file (theater, screenshots): never allowed" },
{ 0x32, 6, C::Refused, K::StorageWrite, "bdContentStreaming::_postUploadFile", "bdContentStreaming 0092ef10: confirms an upload: never allowed" },
{ 0x32, 8, C::Refused, K::StorageWrite, "bdContentStreaming::_preDeleteFile", "bdContentStreaming 0092f990: deletes a file: never allowed" },
{ 0x32, 9, C::Allowed, K::Read, "bdContentStreaming::_preDownloadByFileID", "bdContentStreaming 0092f660" },
{ 0x32, 0x0a, C::Allowed, K::Read, "bdContentStreaming::_preDownloadPublisherFile", "bdContentStreaming 0092f770" },
{ 0x32, 0x0e, C::Allowed, K::Read, "bdContentStreaming::listFilesByOwners", "bdContentStreaming 0092e8a0" },
{ 0x32, 0x0f, C::Refused, K::StorageWrite, "bdContentStreaming::_preCopy (pooled storage)", "bdContentStreaming 00930140: copies a pooled file into the user's storage: never allowed" },
{ 0x32, 0x10, C::Refused, K::StorageWrite, "bdContentStreaming::_postCopy", "bdContentStreaming 0092f3d0: confirms a copy: never allowed" },
{ 0x32, 0x11, C::Refused, K::StorageWrite, "bdContentStreaming::_preUploadSummary", "bdContentStreaming 0092ed60: uploads a file summary: never allowed" },
{ 0x32, 0x12, C::Refused, K::StorageWrite, "bdContentStreaming::_postUploadSummary", "bdContentStreaming 0092f1b0: confirms a summary upload: never allowed" },
{ 0x32, 0x13, C::Allowed, K::Read, "bdContentStreaming::_preDownloadSummary", "bdContentStreaming 0092f880" },
{ 0x32, 0x14, C::Refused, K::StorageWrite, "bdContentStreaming::_preCopy (user storage)", "bdContentStreaming 00930330: copies a user file: never allowed" },
// ---- service 0x1f: Twitch account linking (bdTwitch): writes to the player's account ----
{ 0x1f, 1, C::Refused, K::Social, "bdTwitch::linkAccount", "bdTwitch 00933df0: links a Twitch account" },
{ 0x1f, 2, C::Refused, K::Social, "bdTwitch::unlinkAccount", "bdTwitch 00933f60: unlinks a Twitch account" },
// ---- service 0x21: YouTube account linking and video posting (bdYouTube): writes ----
{ 0x21, 1, C::Refused, K::Social, "bdYouTube::startAccountRegistration", "bdYouTube 00937520: starts a YouTube registration" },
{ 0x21, 3, C::Refused, K::Social, "bdYouTube::unregister", "bdYouTube 00937640: removes the YouTube registration" },
{ 0x21, 4, C::Refused, K::Social, "bdYouTube::uploadVideo", "bdYouTube 00937750: posts a video to YouTube" },
// ---- service 0x37: file vote ranking (bdVoteRank): vote submission is a write ----
{ 0x37, 1, C::Refused, K::Social, "bdVoteRank::submitRating", "bdVoteRank 00937090: submits votes" },
{ 0x37, 2, C::Refused, K::Social, "bdVoteRank::submitCategorizedRating", "bdVoteRank 009371c0: submits categorized votes" },
