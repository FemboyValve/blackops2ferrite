// Every (service, task) pair a lobby-core class (chunk C4) can emit. Included inside `constexpr TaskSite kSitesLobbyCore[]`.
// Row: { service, task, "Class::function" }. The sentinel row is ignored by the test. Add a row when you port the emit site;
// the dispatcher test fails if its pair has no rule in rules_lobby_core.inc / rules_lobby_services.inc.
{ 0, 0, "sentinel" },
{ kAuthService, 1, "bdAuthService::startTask" },
{ 0x26, 2, "bdAntiCheat::answerChallenges" },
{ 0x26, 4, "ClientAntiCheat_ReportConsoleDetails" },
// bdTitleUtilities::getServerTime: classified (Allowed, Read) in rules_lobby_services.inc.
{ 0x0c, 6, "bdTitleUtilities::getServerTime" },
