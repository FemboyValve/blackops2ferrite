#include "remote_task_dispatcher.hpp"

#include <cstdio>

namespace online_demonware
{
namespace
{
using C = TaskClass;
using K = TaskKind;

// The rule tables are constexpr data: nothing can change them at run time. Each chunk edits only its own .inc file.
constexpr TaskRule kRulesLobbyCore[] = {
#include "rules_lobby_core.inc"
};
constexpr TaskRule kRulesLobbyServices[] = {
#include "rules_lobby_services.inc"
#include "rules_lobby_extra.inc" // chunk C5b rows (no sentinel; they follow the services rows inside the same array)
};
constexpr TaskSite kSitesLobbyCore[] = {
#include "emittable_lobby_core.inc"
};
constexpr TaskSite kSitesLobbyServices[] = {
#include "emittable_lobby_services.inc"
#include "emittable_lobby_extra.inc" // chunk C5b sites (no sentinel; they follow the services sites inside the same array)
};
// A zero-length array is not valid C++: the .inc files always start with a sentinel row that matches nothing.
} // namespace

std::span<const TaskRule> task_rules_core() { return kRulesLobbyCore; }
std::span<const TaskRule> task_rules_services() { return kRulesLobbyServices; }

const TaskRule* find_rule(uint16_t service, uint16_t task)
{
    for (const TaskRule& r : kRulesLobbyCore)
        if (r.cls != TaskClass::Unclassified && r.service == service && r.task == task) return &r;
    for (const TaskRule& r : kRulesLobbyServices)
        if (r.cls != TaskClass::Unclassified && r.service == service && r.task == task) return &r;
    return nullptr;
}

std::span<const TaskSite> emittable_sites_core() { return kSitesLobbyCore; }
std::span<const TaskSite> emittable_sites_services() { return kSitesLobbyServices; }

bool is_allowed_kind(TaskKind kind)
{
    switch (kind)
    {
    case TaskKind::Auth:
    case TaskKind::Read:
    case TaskKind::MatchmakingSearch:
    case TaskKind::ConsoleDetailsReport:
    case TaskKind::AntiCheatAnswer:
    case TaskKind::PresencePublish: return true; // setInfo only (rules_lobby_services.inc), the owner decision 2026-12-04
    default: return false;
    }
}

Verdict classify(uint16_t service, uint16_t task)
{
    Verdict v;
    const TaskRule* rule = find_rule(service, task);
    if (rule == nullptr)
    {
        v.reason = "pair is not classified";
        return v;
    }
    v.kind = rule->kind;
    v.name = rule->name;
    if (rule->cls != TaskClass::Allowed) { v.reason = "pair is refused by the allowlist"; return v; }
    if (!is_allowed_kind(rule->kind)) { v.reason = "pair is marked Allowed but its kind is never allowed"; return v; }
    v.allowed = true;
    return v;
}

int32_t RemoteTaskDispatcher::submit(uint16_t service, uint16_t task, const char* site, const SendFn& send)
{
    const Verdict v = classify(service, task);
    if (!v.allowed || !send)
    {
        ++refused_;
        if (log_ != nullptr)
        {
            char line[256];
            std::snprintf(line, sizeof(line), "OnlineDemonware: refused remote task service=0x%X task=%u (%s) from %s: %s",
                static_cast<unsigned>(service), static_cast<unsigned>(task), v.name, site != nullptr ? site : "?", v.reason);
            log_(log_user_, line);
        }
        return kSubmitRefused;
    }
    ++allowed_;
    return send();
}
} // namespace online_demonware
