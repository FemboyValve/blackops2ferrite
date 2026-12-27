// The ONE dispatcher every Demonware remote task goes through (owner decision 2 of the port, Docs/DemonwarePort.md).
//
//  * Every (service, task) pair the plugin can emit is declared in an emittable_*.inc file and classified in a rules_*.inc file.
//  * Only Allowed pairs of an allowed kind are sent: auth, read tasks, matchmaking search, reportConsoleDetails and the
//    anticheat challenge answers. Everything else (unknown pairs, Refused pairs, Allowed pairs of a write/host kind) is
//    refused and logged. There is NO runtime override: no setter, no environment variable, no setting, no command line.
//  * The ONE allowed write is bdRichPresenceService::setInfo (0x44, 1; kind PresencePublish), owner decision 2026-12-04.
//  * Statistics and storage writes stay refused (a client that does not apply the server's end-of-match stat updates would
//    pair old stats with the new server-signed statsHash: EXE_BAD_STATS). No exceptions.
//  * No bd class may start a task any other way: the remote task manager's start function is reachable only from
//    RemoteTaskDispatcher::submit. tests/remote_task_dispatcher_tests.cpp enforces this with a source scan.
#pragma once

#include <cstddef>
#include <cstdint>
#include <functional>
#include <span>

namespace online_demonware
{
enum class TaskClass : uint8_t { Unclassified = 0, Allowed = 1, Refused = 2 };

enum class TaskKind : uint8_t
{
    Auth = 1,                 // allowed kinds (is_allowed_kind) ...
    Read,                     // read-only query: stats read, file read/list, server time, key archive read ...
    MatchmakingSearch,
    ConsoleDetailsReport,     // bdAntiCheat reportConsoleDetails (service 0x26 task 4)
    AntiCheatAnswer,          // bdAntiCheat answerChallenges (service 0x26 task 2)
    PresencePublish,          // bdRichPresenceService setInfo (service 0x44 task 1): the ONE allowed write, owner decision 2026-12-04
    StatsWrite,               // ... refused kinds
    StorageWrite,
    Hosting,                  // create / update / delete session, host registration
    Messaging,
    Telemetry,                // event log, IP recording
    Social,                   // groups, twitch, youtube, leagues writes
    Other,
};

// Pseudo service id the authentication request flows under (bdAuthService is not a remote task; it still passes the dispatcher).
constexpr uint16_t kAuthService = 0xFFF0;
constexpr int32_t kSubmitRefused = -1; // submit() result when the pair was refused (the chunk maps it to its error code)

struct TaskRule
{
    uint16_t service;
    uint16_t task;
    TaskClass cls;
    TaskKind kind;
    const char* name;       // "bdStats::readStatsByRank"
    const char* note;       // why; recomp provenance row id (Docs/DemonwareProvenance.md)
};

// One emit site: a bd class that can start this pair. Declared in the emittable_*.inc files; the test requires every one to be
// classified (not Unclassified).
struct TaskSite
{
    uint16_t service;
    uint16_t task;
    const char* site;       // "bdStats::writeStats"
};

// Two tables per kind so two port chunks never edit the same file: *_core (chunk C4: rules_lobby_core.inc /
// emittable_lobby_core.inc) and *_services (chunk C5: rules_lobby_services.inc / emittable_lobby_services.inc).
// Each .inc starts with a sentinel row (Unclassified / service 0) that matches nothing; real rows follow it.
std::span<const TaskRule> task_rules_core();
std::span<const TaskRule> task_rules_services();
std::span<const TaskSite> emittable_sites_core();
std::span<const TaskSite> emittable_sites_services();
const TaskRule* find_rule(uint16_t service, uint16_t task);
bool is_allowed_kind(TaskKind kind);

struct Verdict
{
    bool allowed = false;
    TaskKind kind = TaskKind::Other;
    const char* name = "unclassified";
    const char* reason = "";
};
Verdict classify(uint16_t service, uint16_t task);

class RemoteTaskDispatcher
{
public:
    using SendFn = std::function<int32_t()>;
    using LogFn = void (*)(void* user, const char* line);

    // The log sink of refusals (a host log); may be null (refusals are still counted). Not a policy knob.
    void set_log(LogFn fn, void* user) { log_ = fn; log_user_ = user; }

    // Runs `send` only when (service, task) is Allowed and of an allowed kind; otherwise logs and returns kSubmitRefused.
    int32_t submit(uint16_t service, uint16_t task, const char* site, const SendFn& send);

    uint64_t allowed_count() const { return allowed_; }
    uint64_t refused_count() const { return refused_; }

private:
    LogFn log_ = nullptr;
    void* log_user_ = nullptr;
    uint64_t allowed_ = 0;
    uint64_t refused_ = 0;
};
} // namespace online_demonware
