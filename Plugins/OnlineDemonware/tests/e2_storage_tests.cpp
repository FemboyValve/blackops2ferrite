// Standalone checks of the DEMONWARE Storage read path (src/storage_reader.cpp over bdStorage getPublisherFile 0x0a/7, getFile 0x0a/3,
// listAllPublisherFiles 0x0a/6) against a fake lobby link. No engine, no network: the ABI glue (src/platform_storage.cpp) is built by the main session.
// Build and run with tests/run_tests.ps1 -Test e2_storage. Exit code 0 = all checks passed.
#include "bd/core/byte_buffer.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/storage.hpp"
#include "storage_reader.hpp"
#include "storage_gate.hpp"

#include <cstdio>
#include <cstring>
#include <string>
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

// A reply with `count` results written by `rows`.
template <class F>
Reference<ByteBuffer> ok_reply(uint count, F rows)
{
    return make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(0x1000);
            b.write_uint32(0);
            b.write_ubyte8(1);
            b.write_uint32(count);
            if (count != 0)
            {
                b.write_uint32(count);
                rows(b);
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
    Storage storage{&manager};
    StorageReader reader;
    explicit Rig(uint32_t max_bytes = 64, uint32_t timeout_ms = 1000)
        : reader(
              [this](const std::string& name, bool user_file, uint64_t owner, FileData* destination)
              { return user_file ? storage.get_file(name.c_str(), destination, owner) : storage.get_publisher_file(name.c_str(), destination); },
              [this](const std::string& prefix, FileInfo* destination, uint16_t max)
              { return storage.list_all_publisher_files(0, destination, max, 0, prefix.empty() ? nullptr : prefix.c_str()); },
              max_bytes, timeout_ms)
    {
    }
    std::vector<StorageResult> pump(uint64_t now_us)
    {
        std::vector<StorageResult> done;
        reader.pump(now_us, done);
        return done;
    }
};

void write_info(ByteBuffer& b, const char* name, uint size, uint modified)
{
    b.write_uint32(size);
    b.write_uint64(7);
    b.write_uint32(100);
    b.write_uint32(modified);
    b.write_bool(false);
    b.write_uint64(0);
    b.write_string(name, 0x80);
}

void test_title_file()
{
    Rig r;
    check(r.reader.read(11, "ffotd_version", false, 0, 0), "a title file read starts");
    const std::vector<uchar> frame = r.link.take();
    check(has_header(frame, 0x0a, 7), "a title file is bdStorage::getPublisherFile (0x0a, 7)");
    check(r.pump(0).empty() && r.reader.pending() == 1, "pending until the reply");
    const uchar data[5] = {'h', 'e', 'l', 'l', 'o'};
    r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(data, 5); }));
    const std::vector<StorageResult> done = r.pump(1);
    check(done.size() == 1 && done[0].request == 11 && done[0].outcome == StorageOutcome::Ok && !done[0].is_list &&
              done[0].data == std::vector<uint8_t>({'h', 'e', 'l', 'l', 'o'}) && done[0].file_size == 5,
        "the reply bytes arrive");
    check(r.reader.pending() == 0, "nothing pending afterwards");
}

void test_user_file()
{
    Rig r;
    check(r.reader.read(12, "mpstatsCompressed", true, 0, 0), "a user file read starts");
    const std::vector<uchar> frame = r.link.take();
    check(has_header(frame, 0x0a, 3), "a user file is bdStorage::getFile (0x0a, 3)");
    // name (typed string) then the owner id 0 (typed u64): the account's own file, as the retail stats read sends it
    check(frame.size() > 30 && frame[8] == static_cast<uchar>(BitBufferDataType::SignedChar8String) && std::memcmp(frame.data() + 9, "mpstatsCompressed", 17) == 0,
        "the file name is on the wire");
    const uchar data[3] = {1, 2, 3};
    r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(data, 3); }));
    const std::vector<StorageResult> done = r.pump(1);
    check(done.size() == 1 && done[0].outcome == StorageOutcome::Ok && done[0].data.size() == 3 && done[0].data[2] == 3, "the stats image arrives");

    Rig other;
    check(other.reader.read(13, "x", true, 0x55, 0), "another user's file read starts");
    const std::vector<uchar> other_frame = other.link.take();
    check(has_header(other_frame, 0x0a, 3), "another user's file is getFile too");
}

void test_failures()
{
    {
        Rig r;
        check(r.reader.read(1, "gone", false, 0, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(error_reply(1000)); // BD_NO_FILE
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::NotFound && done[0].platform_code == 1000, "BD_NO_FILE is NotFound");
    }
    {
        Rig r;
        check(r.reader.read(2, "empty", false, 0, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(ok_reply(0, [](ByteBuffer&) {}));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Failed && done[0].platform_code == -1 && !done[0].file_received && done[0].num_results == 0,
            "a completed reply without file data is not BD_NO_FILE (Failed, code -1, nothing received)");
    }
    {
        // retail dwReadFileSuccess: the result row count is not consulted, the file data decides
        Rig r;
        check(r.reader.read(20, "multi", true, 0, 0), "start");
        r.link.take();
        const uchar data[4] = {9, 8, 7, 6};
        r.manager.handle_lsg_task_reply(ok_reply(2, [&](ByteBuffer& b) { b.write_blob(data, 4); b.write_blob(data, 4); }));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Ok && done[0].data.size() == 4 && done[0].data[0] == 9 && done[0].num_results == 2 && done[0].file_received &&
                  done[0].task_error == 0 && done[0].task_status == static_cast<int>(TaskStatus::Done),
            "a reply with two result rows still delivers the file, and the raw reply facts are reported");
    }
    {
        Rig r;
        check(r.reader.read(21, "zero", true, 0, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(nullptr, 0); }));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Failed && done[0].file_received && done[0].file_size == 0, "an empty file is a failure (retail), not NotFound");
    }
    {
        Rig r;
        check(r.reader.read(3, "boom", false, 0, 0), "start");
        r.link.take();
        r.manager.handle_lsg_task_reply(error_reply(4));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Failed && done[0].platform_code == 4 && !done[0].message.empty(), "another lobby error is Failed with its code");
    }
    {
        // too big: the limit is 8 bytes, the file has 16; nothing is delivered
        Rig r(8);
        check(r.reader.read(4, "big", false, 0, 0), "start");
        r.link.take();
        const uchar data[16] = {};
        r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(data, 16); }));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::TooLarge && done[0].data.empty() && done[0].file_size == 16, "a file above the limit is TooLarge");
    }
    {
        // exactly at the limit is delivered
        Rig r(8);
        check(r.reader.read(5, "fits", false, 0, 0), "start");
        r.link.take();
        const uchar data[8] = {1, 2, 3, 4, 5, 6, 7, 8};
        r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(data, 8); }));
        const auto done = r.pump(1);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Ok && done[0].data.size() == 8, "a file at the limit is delivered");
    }
    {
        // timeout: no reply within timeout_ms; the buffers stay alive as an orphan until the task ends
        Rig r(8, 1000);
        check(r.reader.read(6, "slow", false, 0, 0), "start");
        r.link.take();
        check(r.pump(500'000).empty(), "still waiting before the timeout");
        const auto done = r.pump(2'000'000);
        check(done.size() == 1 && done[0].outcome == StorageOutcome::Timeout && r.reader.pending() == 0 && r.reader.orphans() == 1, "a silent task times out and is kept as an orphan");
        r.reader.shutdown();
        check(r.reader.orphans() == 0, "shutdown drops the orphans");
    }
    {
        // the task cannot start (no lobby): the caller answers ServiceUnavailable
        StorageReader reader([](const std::string&, bool, uint64_t, FileData*) { return Reference<RemoteTask>(); },
            [](const std::string&, FileInfo*, uint16_t) { return Reference<RemoteTask>(); }, 8, 1000);
        check(!reader.read(7, "x", false, 0, 0) && !reader.list(8, "", 0) && reader.pending() == 0, "no task: read and list report that they did not start");
    }
    {
        // cancel
        Rig r;
        check(r.reader.read(9, "x", false, 0, 0), "start");
        r.link.take();
        r.reader.cancel(9);
        check(r.reader.pending() == 0 && r.reader.orphans() == 1 && r.pump(1).empty(), "a cancelled request never completes");
    }
}

void test_listing()
{
    Rig r;
    check(r.reader.list(20, "dir/", 0), "a listing starts");
    const std::vector<uchar> frame = r.link.take();
    check(has_header(frame, 0x0a, 6), "a title listing is bdStorage::listAllPublisherFiles (0x0a, 6)");
    r.manager.handle_lsg_task_reply(ok_reply(3,
        [](ByteBuffer& b)
        {
            write_info(b, "dir/a.bin", 10, 1700000000);
            write_info(b, "other/b.bin", 20, 1);
            write_info(b, "dir/sub/c.bin", 30, 2);
        }));
    const auto done = r.pump(1);
    check(done.size() == 1 && done[0].outcome == StorageOutcome::Ok && done[0].is_list && done[0].entries.size() == 2, "the prefix is applied to the rows");
    check(done[0].entries.size() == 2 && done[0].entries[0].name == "dir/a.bin" && done[0].entries[0].size == 10 && done[0].entries[0].modified_unix_time == 1700000000 &&
              done[0].entries[1].name == "dir/sub/c.bin" && !done[0].truncated,
        "names, sizes and times of the listing");
}

void test_two_reads_in_order()
{
    Rig r;
    check(r.reader.read(30, "a", false, 0, 0) && r.reader.read(31, "b", false, 0, 0), "two reads start");
    r.link.take();
    const uchar a[1] = {'A'};
    const uchar b2[2] = {'B', 'B'};
    r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(a, 1); }));
    r.manager.handle_lsg_task_reply(ok_reply(1, [&](ByteBuffer& b) { b.write_blob(b2, 2); }));
    const auto done = r.pump(1);
    check(done.size() == 2 && done[0].request == 30 && done[0].data.size() == 1 && done[1].request == 31 && done[1].data.size() == 2, "replies go to the reads in start order");
}

// A storage call made before the routed sign-in completed (or after the lobby dropped) is refused at once with NOT_SIGNED_IN, never left pending.
void test_gate_while_disconnected()
{
    const uint64_t user = 1;
    check(storage_gate(7, 7, user, user, FERRITE_ONLINE_SIGNED_IN, true) == FERRITE_ONLINE_OK, "gate: signed in and connected is allowed");
    check(storage_gate(7, 7, user, user, FERRITE_ONLINE_SIGNED_IN, false) == FERRITE_ONLINE_NOT_SIGNED_IN, "gate: the lobby is not connected yet: NOT_SIGNED_IN");
    check(storage_gate(7, 7, user, user, FERRITE_ONLINE_SIGNED_OUT, true) == FERRITE_ONLINE_NOT_SIGNED_IN, "gate: signed out: NOT_SIGNED_IN");
    check(storage_gate(7, 7, user, user, FERRITE_ONLINE_SIGNED_IN_OFFLINE, true) == FERRITE_ONLINE_NOT_SIGNED_IN, "gate: signed in offline: NOT_SIGNED_IN");
    check(storage_gate(7, 7, 99, user, FERRITE_ONLINE_SIGNED_IN, true) == FERRITE_ONLINE_NOT_SIGNED_IN, "gate: a foreign user handle (the identity platform's, before the routed mapping): NOT_SIGNED_IN");
    check(storage_gate(7, 7, 0, user, FERRITE_ONLINE_SIGNED_IN, true) == FERRITE_ONLINE_OK, "gate: user 0 means the platform's primary user");
    check(storage_gate(8, 7, user, user, FERRITE_ONLINE_SIGNED_IN, true) == FERRITE_ONLINE_INVALID_ARGUMENT, "gate: another context is refused");
    check(storage_gate(0, 0, user, user, FERRITE_ONLINE_SIGNED_IN, true) == FERRITE_ONLINE_INVALID_ARGUMENT, "gate: no context is refused");
}
} // namespace

// The message type the pump routes to the decoding handler: a getFile reply built exactly like the server's (message type, transaction id, error 0, one
// result set, numResults 1, totalNumResults 1, typed blob) must arrive in the caller's buffer. RECOVERY FIX: type 1 -> handleLSGTaskReply (decode), type 5 -> handleTaskReply (raw).
void test_server_reply_routing()
{
    for (const LobbyMessageType type : {LobbyMessageType::TaskReply, LobbyMessageType::LsgTaskReply})
    {
        Rig r;
        LobbyService lobby;
        lobby.attach_task_manager_for_tests(r.link.connection);
        // read through the lobby's own task manager so the reply is routed by LobbyService
        Storage storage(lobby.get_task_manager());
        std::vector<uchar> bytes(64, 0);
        FileData file(bytes.data(), 64);
        Reference<RemoteTask> task = storage.get_file("mpstatsCompressed", &file, 0);
        r.link.take();
        check(task && task->get_status() == TaskStatus::Pending, "the getFile task is pending");
        uchar data[40];
        for (int i = 0; i < 40; ++i) data[i] = static_cast<uchar>(i + 1);
        lobby.route_task_reply(type, ok_reply(1, [&](ByteBuffer& b) { b.write_blob(data, 40); }));
        if (type == LobbyMessageType::TaskReply)
        {
            check(task->get_status() == TaskStatus::Done && task->get_num_results() == 1 && file.m_received && file.m_fileSize == 40 && bytes[0] == 1 && bytes[39] == 40,
                "message type 1 decodes the reply: 40 bytes arrive, the wire size replaces the capacity");
        }
        else
        {
            check(task->get_status() == TaskStatus::Done && task->get_num_results() == 0 && !file.m_received && task->get_byte_results(),
                "message type 5 only stores the raw reply (retail handleTaskReply)");
        }
    }
}

int main()
{
    test_title_file();
    test_server_reply_routing();
    test_user_file();
    test_failures();
    test_listing();
    test_two_reads_in_order();
    test_gate_while_disconnected();
    if (failures == 0) std::printf("e2_storage_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
