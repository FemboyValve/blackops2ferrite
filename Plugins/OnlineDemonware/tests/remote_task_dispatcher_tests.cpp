// Standalone check of the remote task dispatcher allowlist (src/bd/dispatch); no engine, no network.
// Run from the plugin folder (Plugins/OnlineDemonware):
//   Windows: cl /nologo /std:c++20 /EHsc /I src /I src\bd\dispatch tests\remote_task_dispatcher_tests.cpp src\bd\dispatch\remote_task_dispatcher.cpp && remote_task_dispatcher_tests.exe
//   POSIX:   c++ -std=c++20 -I src -I src/bd/dispatch tests/remote_task_dispatcher_tests.cpp src/bd/dispatch/remote_task_dispatcher.cpp -o /tmp/dw_dispatch_tests && /tmp/dw_dispatch_tests
// Exit code 0 = all checks passed.
#include "remote_task_dispatcher.hpp"

#include <cstdio>
#include <filesystem>
#include <fstream>
#include <set>
#include <sstream>
#include <string>
#include <utility>

using namespace online_demonware;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

std::string g_last_log;
void capture_log(void*, const char* line) { g_last_log = line; }

void test_every_emittable_site_is_classified()
{
    auto verify = [](std::span<const TaskSite> sites)
    {
        for (const TaskSite& s : sites)
        {
            if (s.service == 0 && s.task == 0) continue; // sentinel
            const TaskRule* rule = find_rule(s.service, s.task);
            if (rule == nullptr)
            {
                ++failures;
                std::printf("FAIL: emittable task 0x%X/%u (%s) is unclassified\n", static_cast<unsigned>(s.service), static_cast<unsigned>(s.task), s.site);
            }
        }
    };
    verify(emittable_sites_core());
    verify(emittable_sites_services());
}

void test_rule_tables_are_sane()
{
    std::set<std::pair<unsigned, unsigned>> seen;
    auto verify = [&](std::span<const TaskRule> rules)
    {
        for (const TaskRule& r : rules)
        {
            if (r.service == 0 && r.task == 0) { check(r.cls == TaskClass::Unclassified, "sentinel stays Unclassified"); continue; }
            check(r.cls != TaskClass::Unclassified, "a real rule is Allowed or Refused");
            check(r.name != nullptr && r.name[0] != '\0', "a rule has a name");
            check(seen.insert({r.service, r.task}).second, "a (service, task) pair is classified once");
            if (r.cls == TaskClass::Allowed) check(is_allowed_kind(r.kind), "an Allowed rule has an allowed kind (no write/host/telemetry)");
            if (r.kind == TaskKind::StatsWrite || r.kind == TaskKind::StorageWrite)
                check(r.cls == TaskClass::Refused, "stats and storage writes are always Refused");
        }
    };
    verify(task_rules_core());
    verify(task_rules_services());
}

void test_verdicts()
{
    check(classify(0x26, 4).allowed, "reportConsoleDetails is allowed");
    check(classify(0x26, 2).allowed, "anticheat challenge answers are allowed");
    check(classify(kAuthService, 1).allowed, "auth is allowed");
    check(!classify(4, 1).allowed, "stats write is refused");
    check(!classify(0x0a, 1).allowed, "storage upload is refused");
    check(!classify(0x15, 1).allowed, "createSession (hosting) is refused");
    check(classify(0x44, 1).allowed && classify(0x44, 1).kind == TaskKind::PresencePublish, "rich presence setInfo is the one allowed write (owner decision 2026-12-04)");
    check(!classify(0x44, 2).allowed, "no other task of the rich presence service is allowed");
    check(!classify(0x1c, 1).allowed && !classify(6, 0x12).allowed, "group membership and instant messages stay refused");
    check(!classify(0x7f, 0x7f).allowed, "an unknown pair is refused");
}

void test_submit()
{
    RemoteTaskDispatcher d;
    d.set_log(&capture_log, nullptr);
    bool sent = false;
    check(d.submit(0x26, 4, "test", [&] { sent = true; return 0; }) == 0 && sent, "an allowed task is sent");
    sent = false;
    g_last_log.clear();
    check(d.submit(4, 1, "bdStats::writeStats", [&] { sent = true; return 0; }) == kSubmitRefused && !sent, "a refused task is not sent");
    check(g_last_log.find("refused") != std::string::npos, "a refusal is logged");
    check(d.submit(0x7f, 0x7f, "x", [&] { sent = true; return 0; }) == kSubmitRefused && !sent, "an unclassified task is not sent");
    check(d.allowed_count() == 1 && d.refused_count() == 2, "counters");
}

// Source scan: every file outside the dispatcher and the remote task manager that calls start_task( must go through the
// dispatcher (mention RemoteTaskDispatcher or dispatcher_). Skipped when src/bd/lobby does not exist yet.
void test_no_task_started_around_the_dispatcher()
{
    namespace fs = std::filesystem;
    const fs::path root = "src";
    if (!fs::exists(root)) { std::printf("note: run from the plugin folder; source scan skipped\n"); return; }
    for (const auto& entry : fs::recursive_directory_iterator(root))
    {
        if (!entry.is_regular_file()) continue;
        const std::string ext = entry.path().extension().string();
        if (ext != ".cpp" && ext != ".hpp" && ext != ".h") continue;
        const std::string path = entry.path().generic_string();
        if (path.find("src/bd/dispatch/") != std::string::npos) continue;
        if (path.find("src/bd/lobby/remote_task_manager.") != std::string::npos) continue;
        std::ifstream in(entry.path());
        std::stringstream ss;
        ss << in.rdbuf();
        const std::string text = ss.str();
        if (text.find("start_task(") == std::string::npos && text.find("startTask(") == std::string::npos) continue;
        if (text.find("RemoteTaskDispatcher") == std::string::npos && text.find("dispatcher_") == std::string::npos)
        {
            ++failures;
            std::printf("FAIL: %s starts a remote task without the dispatcher\n", path.c_str());
        }
    }
}
}

int main()
{
    test_every_emittable_site_is_classified();
    test_rule_tables_are_sane();
    test_verdicts();
    test_submit();
    test_no_task_started_around_the_dispatcher();
    if (failures == 0) std::printf("remote_task_dispatcher_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
