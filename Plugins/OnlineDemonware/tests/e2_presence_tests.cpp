// Standalone checks of the DEMONWARE presence publish path (src/presence_publisher.cpp over bdRichPresenceService::setInfo 0x44/1, the ONE allowlisted write) against a
// fake lobby link. No engine, no network: the ABI glue (src/platform_presence.cpp) is built by the main session. The other writes must stay refused.
// Build and run with tests/run_tests.ps1 -Test e2_presence. Exit code 0 = all checks passed.
#include "bd/core/byte_buffer.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/lobby/group.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/messaging.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/rich_presence.hpp"
#include "bd/lobby/stats.hpp"
#include "bd/lobby/storage.hpp"
#include "presence_publisher.hpp"

#include <algorithm>
#include <cstdio>
#include <cstring>
#include <vector>

using namespace online_demonware;
using namespace online_demonware::bd;

namespace
{
int failures = 0;

void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

struct FakeLink
{
    Reference<LobbyConnection> connection;
    size_t consumed = 0;
    FakeLink()
    {
        connection = make_reference<LobbyConnection>(make_reference<CommonAddr>(Addr("127.0.0.1:1")), static_cast<LobbyConnectionListener*>(nullptr));
        connection->set_status_for_tests(LobbyConnectionStatus::Connecting);
    }
    std::vector<uchar> take()
    {
        std::vector<uchar> all;
        connection->get_queued_bytes(&all);
        std::vector<uchar> frame = all.size() >= consumed ? std::vector<uchar>(all.begin() + static_cast<std::ptrdiff_t>(consumed), all.end()) : all;
        consumed = all.size();
        return frame;
    }
};

template <class F>
Reference<ByteBuffer> make_typed_buffer(F fill)
{
    ByteBuffer counter(0u, true);
    fill(counter);
    Reference<ByteBuffer> real = make_reference<ByteBuffer>(counter.get_buffer_size(), true);
    real->allocate_buffer();
    fill(*real);
    return real;
}

bool has_header(const std::vector<uchar>& frame, uchar service, uchar task)
{
    return frame.size() > 8 && frame[4] == 0 && frame[5] == service && frame[6] == static_cast<uchar>(BitBufferDataType::UnsignedChar8) && frame[7] == task;
}

bool contains(const std::vector<uchar>& frame, const uchar* bytes, size_t size)
{
    return std::search(frame.begin(), frame.end(), bytes, bytes + size) != frame.end();
}

Reference<ByteBuffer> ok_reply()
{
    return make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(0x1000);
            b.write_uint32(0);
            b.write_ubyte8(1);
            b.write_uint32(0);
        });
}

Reference<ByteBuffer> error_reply(uint code)
{
    return make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(0x1001);
            b.write_uint32(code);
        });
}

struct Rig
{
    FakeLink link;
    RemoteTaskManager manager{link.connection, false};
    RichPresenceService service{&manager};
    PresencePublisher publisher;
    explicit Rig(uint32_t timeout_ms = 1000)
        : publisher([this](const uint8_t* data, uint32_t size) { return service.set_info(data, size); }, timeout_ms)
    {
    }
    std::vector<PresencePublishResult> pump(uint64_t now_us)
    {
        std::vector<PresencePublishResult> done;
        publisher.pump(now_us, done);
        return done;
    }
};

// The 20 byte context table of retail 02E7C9E0 (dword 0 = the protocol hash, bytes 1..15 contexts), distinctive bytes.
const uint8_t kContext[20] = {0x78, 0x56, 0x34, 0x12, 1, 0, 0, 0, 7, 3, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0};

void test_allowlist()
{
    const Verdict v = classify(0x44, 1);
    check(v.allowed && v.kind == TaskKind::PresencePublish, "service 0x44 task 1 (bdRichPresenceService::setInfo) is allowed as PresencePublish");
    check(!classify(0x44, 2).allowed && !classify(0x44, 0).allowed, "no other task of service 0x44 is allowed");
    check(is_allowed_kind(TaskKind::PresencePublish), "PresencePublish is an allowed kind");
    // Every other write stays refused.
    check(!classify(4, 1).allowed, "bdStats::writeStats stays refused");
    check(!classify(0x0a, 1).allowed, "bdStorage::uploadFile stays refused");
    check(!classify(0x3a, 5).allowed && !classify(0x3a, 6).allowed, "pooled storage uploads stay refused");
    check(!classify(0x15, 1).allowed && !classify(0x15, 2).allowed && !classify(0x15, 3).allowed && !classify(0x15, 12).allowed, "party session writes stay refused");
    check(!classify(6, 0x12).allowed, "instant messages stay refused");
    check(!classify(0x1c, 1).allowed, "group membership (setGroups) stays refused");
    check(!classify(0x1b, 1).allowed && !classify(0x43, 5).allowed, "telemetry writes stay refused");
    // Exactly one Allowed pair of a write-like kind: the presence publish.
    int presence_rules = 0;
    for (auto rules : {task_rules_core(), task_rules_services()})
        for (const TaskRule& r : rules)
            if (r.cls == TaskClass::Allowed && r.kind == TaskKind::PresencePublish) ++presence_rules;
    check(presence_rules == 1, "exactly one rule is a PresencePublish");
}

void test_wire()
{
    Rig r;
    check(r.publisher.publish(7, kContext, 20, 0), "a presence publish starts");
    const std::vector<uchar> frame = r.link.take();
    check(has_header(frame, 0x44, 1), "the task is service 0x44 task 1");
    check(contains(frame, kContext, 20), "the frame carries the 20 context bytes as the blob");
    check(r.pump(0).empty() && r.publisher.pending() == 1, "pending until the reply");
    r.manager.handle_lsg_task_reply(ok_reply());
    const auto done = r.pump(1);
    check(done.size() == 1 && done[0].request == 7 && done[0].outcome == PresencePublishOutcome::Ok, "the reply completes the publish");
    check(r.publisher.pending() == 0, "nothing pending afterwards");
}

void test_limits_and_failures()
{
    {
        Rig r;
        check(!r.publisher.publish(1, nullptr, 20, 0) && !r.publisher.publish(2, kContext, 0, 0), "no bytes is refused");
        std::vector<uint8_t> big(PresencePublisher::kMaxBytes + 1, 1);
        check(!r.publisher.publish(3, big.data(), static_cast<uint32_t>(big.size()), 0), "more than the maximum is refused");
    }
    {
        Rig r;
        check(r.publisher.publish(1, kContext, 20, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(error_reply(1000));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == PresencePublishOutcome::Failed && done[0].platform_code == 1000, "a lobby error fails with its code");
    }
    {
        Rig r(10);
        check(r.publisher.publish(2, kContext, 20, 0), "start");
        r.link.take();
        check(r.pump(5000).empty(), "inside the timeout nothing finishes");
        const auto done = r.pump(20000);
        check(done.size() == 1 && done[0].outcome == PresencePublishOutcome::Timeout, "no reply in time times out");
    }
    {
        Rig r;
        check(r.publisher.publish(9, kContext, 20, 0), "start");
        r.link.take();
        r.publisher.cancel(9);
        check(r.publisher.pending() == 0, "a cancelled publish is dropped");
    }
}

void test_other_writes_stay_refused()
{
    Rig r;
    const uint32_t ids[2] = {1, 2};
    Group group{&r.manager};
    check(!group.set_groups(ids, 2), "bdGroup::setGroups is refused by the allowlist");
    Messaging messaging{&r.manager};
    const ulong64 uid = 1;
    check(!messaging.send_global_instant_messages(&uid, 1, "hi", 2), "instant messages are refused by the allowlist");
    check(r.link.take().empty(), "nothing is sent for the refused writes");
}
} // namespace

int main()
{
    test_allowlist();
    test_wire();
    test_limits_and_failures();
    test_other_writes_stay_refused();
    if (failures == 0) std::printf("e2_presence_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
