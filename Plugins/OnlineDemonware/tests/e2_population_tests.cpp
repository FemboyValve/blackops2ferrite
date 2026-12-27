// Standalone checks of the DEMONWARE Population read path (src/population_reader.cpp over bdGroup::getGroupCounts 0x1c/4) against a fake lobby link. No engine, no network:
// the ABI glue (src/platform_population.cpp) is built by the main session. The membership upload (0x1c/1) must stay refused.
// Build and run with tests/run_tests.ps1 -Test e2_population. Exit code 0 = all checks passed.
#include "bd/core/byte_buffer.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/lobby/group.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "population_reader.hpp"

#include <cstdio>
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

// A reply with `count` rows of (group id, group count).
Reference<ByteBuffer> counts_reply(const std::vector<std::pair<uint32_t, uint32_t>>& rows)
{
    return make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(0x1000);
            b.write_uint32(0);
            b.write_ubyte8(1);
            b.write_uint32(static_cast<uint32_t>(rows.size()));
            if (!rows.empty())
            {
                b.write_uint32(static_cast<uint32_t>(rows.size()));
                for (const auto& row : rows)
                {
                    b.write_uint32(row.first);
                    b.write_uint32(row.second);
                }
            }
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
    Group group{&manager};
    PopulationReader reader;
    explicit Rig(uint32_t timeout_ms = 1000)
        : reader([this](const uint32_t* ids, uint32_t count, GroupCount* destination) { return group.get_group_counts(ids, count, destination, count); }, timeout_ms)
    {
    }
    std::vector<PopulationResult> pump(uint64_t now_us)
    {
        std::vector<PopulationResult> done;
        reader.pump(now_us, done);
        return done;
    }
};

void test_counts()
{
    Rig r;
    const uint32_t ids[4] = {0, 1, 2, 301};
    check(r.reader.query(7, ids, 4, 0), "a population query starts");
    const std::vector<uchar> frame = r.link.take();
    check(has_header(frame, 0x1c, 4), "a population query is bdGroup::getGroupCounts (0x1c, 4)");
    check(r.pump(0).empty() && r.reader.pending() == 1, "pending until the reply");
    r.manager.handle_lsg_task_reply(counts_reply({{0, 120}, {2, 30}, {301, 5}}));
    const std::vector<PopulationResult> done = r.pump(1);
    check(done.size() == 1 && done[0].request == 7 && done[0].outcome == PopulationOutcome::Ok && done[0].rows.size() == 3, "the reply rows arrive");
    check(done[0].rows.size() == 3 && done[0].rows[0].id == 0 && done[0].rows[0].count == 120 && done[0].rows[1].id == 2 && done[0].rows[1].count == 30 &&
              done[0].rows[2].id == 301 && done[0].rows[2].count == 5,
        "rows keep the server's order and values");
    check(r.reader.pending() == 0, "nothing pending afterwards");
}

void test_empty_and_limits()
{
    Rig r;
    const uint32_t ids[1] = {0};
    check(!r.reader.query(1, nullptr, 1, 0), "no ids is refused");
    check(!r.reader.query(2, ids, 0, 0), "zero ids is refused");
    check(!r.reader.query(3, ids, PopulationReader::kMaxIds + 1, 0), "more than the maximum is refused");
    check(r.reader.query(4, ids, 1, 0), "one id starts");
    r.link.take();
    r.manager.handle_lsg_task_reply(counts_reply({}));
    const auto done = r.pump(1);
    check(done.size() == 1 && done[0].outcome == PopulationOutcome::Ok && done[0].rows.empty(), "a reply without rows is a successful empty answer");
}

void test_failures()
{
    {
        Rig r;
        const uint32_t ids[1] = {0};
        check(r.reader.query(1, ids, 1, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(error_reply(1000));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == PopulationOutcome::Failed && done[0].platform_code == 1000, "a lobby error fails with its code");
    }
    {
        Rig r(10);
        const uint32_t ids[1] = {0};
        check(r.reader.query(2, ids, 1, 0), "start");
        r.link.take();
        check(r.pump(5000).empty(), "inside the timeout nothing finishes");
        const auto done = r.pump(20000);
        check(done.size() == 1 && done[0].outcome == PopulationOutcome::Timeout, "no reply in time times out");
    }
}

void test_cancel()
{
    Rig r;
    const uint32_t ids[1] = {0};
    check(r.reader.query(9, ids, 1, 0), "start");
    r.link.take();
    r.reader.cancel(9);
    check(r.reader.pending() == 0 && r.reader.orphans() == 1, "a cancelled query keeps its buffers until the task ends");
}

void test_writes_stay_refused()
{
    Rig r;
    const uint32_t ids[2] = {1, 2};
    check(!r.group.set_groups(ids, 2), "bdGroup::setGroups (the membership upload, 0x1c/1) is refused by the allowlist");
    check(r.link.take().empty(), "nothing is sent for a refused upload");
}
} // namespace

int main()
{
    test_counts();
    test_empty_and_limits();
    test_failures();
    test_cancel();
    test_writes_stay_refused();
    if (failures == 0) std::printf("e2_population_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
