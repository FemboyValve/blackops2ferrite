// Classification rows of the lobby core (chunk C4 owns this file). Included by remote_task_dispatcher.cpp inside
// `constexpr TaskRule kRulesLobbyCore[] = { ... };` with `using C = TaskClass; using K = TaskKind;` in scope.
// Row: { service, task, C::Allowed|C::Refused, K::<kind>, "Class::function", "provenance row id / note" }.
// The first row is a sentinel that matches nothing; keep it.
// Every pair a C4 class can emit is listed in emittable_lobby_core.inc; getServerTime (0x0c/6) is classified in rules_lobby_services.inc
// (pre-filled in phase 0, a pair is classified exactly once across the two files).
{ 0, 0, C::Unclassified, K::Other, "sentinel", "" },
// Authentication flows through the dispatcher under the pseudo service kAuthService (bdAuthService is not a remote task). Steam encrypted
// app ticket path (request type 28); the same pair covers every exchange bdAuthService::startTask can start.
{ kAuthService, 1, C::Allowed, K::Auth, "bdAuthService::startTask", "bdAuthService (Steam ticket request type 28, reply type 29); recomp bdLobby_bdAuthService.cpp 00934530" },
// bdAntiCheat (service 0x26): owner decision, answered even though Demonware sends no challenges today.
{ 0x26, 2, C::Allowed, K::AntiCheatAnswer, "bdAntiCheat::answerChallenges", "bdAntiCheat; recomp bdLobby_bdAntiCheat.cpp 0093a8d0" },
{ 0x26, 4, C::Allowed, K::ConsoleDetailsReport, "ClientAntiCheat_ReportConsoleDetails", "client_anticheat_report; recomp bdLobby_client_anticheat_report.cpp; MP 00916d70 / ZM 00914ef0 (submit), MP 00a42de0 (SDK)" },
