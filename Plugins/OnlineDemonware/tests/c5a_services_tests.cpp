// Standalone checks of chunk C5a (matchmaking search, stats read, storage + pooled storage, key archive, DML, group, event log, messaging, bandwidth test and
// the dw glue): src/bd/lobby (C5a classes) and src/bd/dw/dw_{match_making,stats,storage,messaging,record_event}.cpp.
// Build and run with tests/run_tests.ps1 -Test c5a_services (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed. No engine, no network.
// The platform adapter (src/platform_*.cpp) needs the engine's ABI / plugin headers and is not part of this target (the main session builds it).
// Every RECOVERY FIX listed in Docs/DemonwareProvenance.md for C5a has a test here:
//   * the service methods take the real (shifted back) arguments, wire layouts      (test_wire_*)
//   * dwCreateSession keeps the owned local address / hosting is refused             (test_dw_glue, test_refused_tasks)
//   * the allowlist: every allowed pair is sent, every write / hosting pair is not   (test_allowed_tasks, test_refused_tasks)
//   * findSessions (0x15, 5) wire and the retail MatchMakingInfo byte layout         (test_search_wire, test_match_making_info)
//   * hardening: oversized host address / tag count                                  (test_match_making_info, test_file_meta_data)
#include "bd/core/byte_buffer.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/dw/dw_match_making.hpp"
#include "bd/dw/dw_messaging.hpp"
#include "bd/dw/dw_record_event.hpp"
#include "bd/dw/dw_stats.hpp"
#include "bd/dw/dw_storage.hpp"
#include "bd/dw/dw_utils.hpp"
#include "bd/lobby/bandwidth_test.hpp"
#include "bd/lobby/dml.hpp"
#include "bd/lobby/event_log.hpp"
#include "bd/lobby/file_meta_data.hpp"
#include "bd/lobby/group.hpp"
#include "bd/lobby/key_archive.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/match_making.hpp"
#include "bd/lobby/messaging.hpp"
#include "bd/lobby/pooled_storage.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/stats.hpp"
#include "bd/lobby/storage.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

using namespace online_demonware;
using namespace online_demonware::bd;

namespace
{
int failures = 0;
std::vector<uchar> g_last_frame; // the bytes of the most recent FakeLink::take(), printed with every failure
std::string hex_prefix(const std::vector<uchar>& bytes, size_t count = 28);

void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s [last frame %s]\n", label, hex_prefix(g_last_frame).c_str());
}

// Equality check that prints the actual and expected values.
void check_eq(unsigned long long actual, unsigned long long expected, const char* label)
{
    if (actual == expected) return;
    ++failures;
    std::printf("FAIL: %s (actual %llu = 0x%llx, expected %llu = 0x%llx)\n", label, actual, actual, expected, expected);
}

std::string hex_prefix(const std::vector<uchar>& bytes, size_t count)
{ // (default argument is on the declaration above)
    std::string text = "size " + std::to_string(bytes.size()) + ":";
    char part[8];
    for (size_t i = 0; i < bytes.size() && i < count; ++i)
    {
        std::snprintf(part, sizeof(part), " %02x", bytes[i]);
        text += part;
    }
    return text;
}

// Like check, with the first bytes of the frame in the message.
void check_frame(bool condition, const char* label, const std::vector<uchar>& frame)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s [%s]\n", label, hex_prefix(frame).c_str());
}

struct FakeLink
{
    Reference<LobbyConnection> connection;
    FakeLink()
    {
        connection = make_reference<LobbyConnection>(make_reference<CommonAddr>(Addr("127.0.0.1:1")), static_cast<LobbyConnectionListener*>(nullptr));
        arm();
    }
    void arm() { connection->set_status_for_tests(LobbyConnectionStatus::Connecting); }
    // get_queued_bytes concatenates every frame still queued on the never connected link; only the bytes appended since the last take() are returned.
    std::vector<uchar> take()
    {
        std::vector<uchar> all;
        connection->get_queued_bytes(&all);
        std::vector<uchar> frame = all.size() >= consumed_ ? std::vector<uchar>(all.begin() + static_cast<std::ptrdiff_t>(consumed_), all.end()) : all;
        consumed_ = all.size();
        g_last_frame = frame;
        return frame;
    }
    size_t consumed_ = 0;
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

template <class F>
Reference<ByteBuffer> make_raw_buffer(F fill)
{
    ByteBuffer counter(0u, false);
    fill(counter);
    Reference<ByteBuffer> real = make_reference<ByteBuffer>(counter.get_buffer_size(), false);
    real->allocate_buffer();
    fill(*real);
    return real;
}

// The frame of an unencrypted task: [u32 length][u8 0][service][typed uchar tag 3][task]...
bool has_header(const std::vector<uchar>& frame, uchar service, uchar task)
{
    return frame.size() > 8 && frame[4] == 0 && frame[5] == service && frame[6] == static_cast<uchar>(BitBufferDataType::UnsignedChar8) && frame[7] == task;
}

uchar tag(BitBufferDataType t) { return static_cast<uchar>(t); }

bool u32_at(const std::vector<uchar>& frame, size_t at, uint value)
{
    return frame.size() >= at + 5 && frame[at] == tag(BitBufferDataType::UnsignedInteger32) && std::memcmp(frame.data() + at + 1, &value, 4) == 0;
}

// ---- helpers for the allowlist matrix ---------------------------------------------------------------------------------------------------------
struct Counters
{
    uint64_t allowed, refused;
};
Counters counters() { return {remote_task_dispatcher().allowed_count(), remote_task_dispatcher().refused_count()}; }

void expect_sent(FakeLink& link, const Counters& before, const Reference<RemoteTask>& task, uchar service, uchar task_id, const char* label)
{
    const std::vector<uchar> frame = link.take();
    const Counters after = counters();
    check(task && task->get_status() == TaskStatus::Pending, label);
    check(has_header(frame, service, task_id), label);
    check(after.allowed == before.allowed + 1 && after.refused == before.refused, label);
}

void expect_refused(FakeLink& link, const Counters& before, const Reference<RemoteTask>& task, const char* label)
{
    const std::vector<uchar> frame = link.take();
    const Counters after = counters();
    check(!task, label);                       // a refused pair yields no task
    check(frame.empty(), label);               // and nothing reaches the wire
    check(after.refused == before.refused + 1 && after.allowed == before.allowed, label);
}

std::vector<uchar> make_host_addr()
{
    Reference<CommonAddr> addr = make_reference<CommonAddr>(Addr("1.2.3.4:5000"));
    std::vector<uchar> bytes(CommonAddr::kSerializedSize);
    addr->serialize(bytes.data());
    return bytes;
}

// One search result row, in the order RetailMatchMakingInfo::deserialize reads it.
void write_search_row(ByteBuffer& b, const std::vector<uchar>& host, ulong64 security_id, int playlist, uint num_players)
{
    b.write_blob(host.data(), static_cast<uint>(host.size()));
    const uchar session_id[8] = {9, 8, 7, 6, 5, 4, 3, 2};
    b.write_blob(session_id, 8);
    b.write_uint32(1);   // gameType
    b.write_uint32(18);  // maxPlayers
    b.write_uint32(num_players);
    b.write_uint64(security_id);
    uchar key[16];
    for (int i = 0; i < 16; ++i) key[i] = static_cast<uchar>(0xa0 + i);
    b.write_blob(key, 16);
    b.write_int32(2000);  // SERVER_TYPE
    b.write_int32(1);     // SHOW_IN_MATCHMAKING
    b.write_int32(2091);  // NETCODE_VERSION
    b.write_int32(246);   // MAP_PACKS
    b.write_int32(1736);  // PLAYLIST_VERSION
    b.write_int32(playlist);
    b.write_int32(0);     // IS_EMPTY
    b.write_int32(11);    // TEAM_SIZE_MAX
    b.write_float32(-0.25f);
    b.write_int32(1);
    b.write_int32(2);
    b.write_int32(3);
    b.write_int32(4);
}

// ---- MatchMakingInfo / search -----------------------------------------------------------------------------------------------------------------
void test_match_making_info()
{
    const std::vector<uchar> host = make_host_addr();
    RetailMatchMakingInfo row;
    Reference<ByteBuffer> value = make_typed_buffer([&](ByteBuffer& b) { write_search_row(b, host, 0x1122334455667788ull, 9000, 5); });
    check(row.deserialize(value), "RetailMatchMakingInfo reads a search row");
    check(row.m_hostAddrSize == 37 && std::memcmp(row.m_hostAddr, host.data(), 37) == 0, "host address blob (37 bytes)");
    check(row.m_sessionID.ab[0] == 9 && row.m_sessionID.ab[7] == 2, "session id blob");
    check(row.m_gameType == 1 && row.m_maxPlayers == 18 && row.m_numPlayers == 5, "gameType / maxPlayers / numPlayers");
    check(row.m_GAME_SECURITY_ID == 0x1122334455667788ull && row.m_GAME_SECURITY_KEY[0] == 0xa0 && row.m_GAME_SECURITY_KEY[15] == 0xaf, "game security id and key");
    check(row.m_SERVER_TYPE == 2000 && row.m_NETCODE_VERSION == 2091 && row.m_MAP_PACKS == 246 && row.m_PLAYLIST_VERSION == 1736 && row.m_PLAYLIST_NUMBER == 9000 &&
              row.m_TEAM_SIZE_MAX == 11 && row.m_SKILL == -0.25f && row.m_GEO_1 == 1 && row.m_GEO_4 == 4,
        "matchmaking attributes");
    Reference<CommonAddr> local = make_reference<CommonAddr>(Addr("9.9.9.9:1"));
    Reference<CommonAddr> parsed = row.get_host_addr_as_common_addr(local);
    check(parsed && parsed->get_public_addr() == Addr("1.2.3.4:5000") && !parsed->is_loopback(), "host address parses as a CommonAddr");
    row.m_hostAddrSize = 36;
    check(!row.get_host_addr_as_common_addr(local), "a host address that is not 37 bytes is rejected");

    // A short row fails (and logs), it never reads past the buffer.
    RetailMatchMakingInfo truncated;
    check(!truncated.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_blob(host.data(), 37); })), "a truncated row fails");

    // serialize: base (blob, gameType, maxPlayers) + retail extension; byte exact size and order.
    RetailMatchMakingInfo out;
    out.set_host_addr(make_reference<CommonAddr>(Addr("1.2.3.4:5000")));
    out.m_gameType = 1;
    out.m_maxPlayers = 18;
    out.m_GAME_SECURITY_ID = 0x0102030405060708ull;
    ByteBuffer wire(256u, true);
    wire.allocate_buffer();
    out.serialize(&wire);
    // typed blob = tag + u32 length + data: 43 (blob) + 5 + 5 + 9 (u64) + 22 (blob 16) + 8*5 (i32) + 5 (f32) + 4*5 (i32) = 149
    check_eq(wire.get_data_size(), 149, "retail MatchMakingInfo serialises to 149 typed bytes");
    // blob 0..42, gameType 43..47, maxPlayers 48..52, then the u64: tag at 53, little endian value at 54..61
    check_eq(wire.get_buffer()[0], static_cast<unsigned>(tag(BitBufferDataType::Blob)), "blob tag at offset 0");
    check_eq(wire.get_buffer()[53], static_cast<unsigned>(tag(BitBufferDataType::UnsignedInteger64)), "game security id tag at offset 53");
    check_eq(wire.get_buffer()[54], 0x08, "game security id low byte at offset 54");
    check_eq(wire.get_buffer()[61], 0x01, "game security id high byte at offset 61");
    check(RetailMatchMakingInfo::kRetailSizeOf == 0x180 && out.serialized_capacity() == 0x180 && MatchMakingInfo().serialized_capacity() == 0x11c, "retail sizeOf values");

    // HARDENING: a wire size larger than the 255 byte field is never written back.
    MatchMakingInfo oversized;
    oversized.m_hostAddrSize = 300;
    ByteBuffer big(512u, true);
    big.allocate_buffer();
    oversized.serialize(&big);
    check_eq(big.get_data_size(), (1 + 5 + 255) + 5 + 5, "serialize clamps the host address size to the field (blob = tag + u32 length + 255)");
}

void test_search_wire()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    MatchMaking match_making(&manager);
    MatchMakingQuery query;
    query.m_PARAM_SHOW_IN_MATCHMAKING = 1;
    query.m_PARAM_MAP_PACKS = 246;
    query.m_PARAM_PLAYLIST_VERSION = 1736;
    query.m_PARAM_PLAYLIST_NUMBER = 9000;
    query.m_PARAM_IS_EMPTY = 1;
    query.m_PARAM_TEAM_SIZE = 1;
    query.m_PARAM_SKILL = -0.137f;
    std::vector<RetailMatchMakingInfo> rows(MatchMaking::kMaxSessionResults);
    const Counters before = counters();
    Reference<RemoteTask> task = match_making.find_sessions(query, 0, 50, rows.data());
    std::vector<uchar> frame = link.take();
    check(task && task->get_status() == TaskStatus::Pending, "findSessions starts a task");
    check(has_header(frame, 0x15, 5), "findSessions is service 0x15 task 5");
    check(counters().allowed == before.allowed + 1, "the search goes through the dispatcher (allowed)");
    // body: u32 queryId 2, u32 offset 0, u32 max 50, then SHOW=1 (typed i32), NETCODE=0x82b, MAP_PACKS, ...
    check(u32_at(frame, 8, 2) && u32_at(frame, 13, 0) && u32_at(frame, 18, 50), "query id 2, offset 0, max 50");
    check(frame[23] == tag(BitBufferDataType::SignedInteger32) && frame[24] == 1, "SHOW_IN_MATCHMAKING = 1");
    check(frame[28] == tag(BitBufferDataType::SignedInteger32) && frame[29] == 0x2b && frame[30] == 0x08, "NETCODE_VERSION defaults to 0x82b");
    int nan_tags = 0;
    for (size_t i = 8; i < frame.size(); ++i) nan_tags += frame[i] == tag(BitBufferDataType::NaN) ? 1 : 0;
    check(nan_tags >= 4, "the ignored fields (the four geo values) use the NaN tag");
    check(frame.back() == tag(BitBufferDataType::NoType), "the frame ends with the no-type tag");

    // the reply: two rows
    const std::vector<uchar> host = make_host_addr();
    manager.handle_lsg_task_reply(make_typed_buffer(
        [&](ByteBuffer& b)
        {
            b.write_uint64(0x2222);
            b.write_uint32(0);
            b.write_ubyte8(1);
            b.write_uint32(2);
            b.write_uint32(2);
            write_search_row(b, host, 0xaabbccddull, 9000, 3);
            write_search_row(b, host, 0xddccbbaaull, 9000, 7);
        }));
    check(task->get_status() == TaskStatus::Done && task->get_num_results() == 2, "two result rows");
    check(rows[0].m_GAME_SECURITY_ID == 0xaabbccddull && rows[1].m_numPlayers == 7 && rows[1].m_PLAYLIST_NUMBER == 9000, "rows are deserialised into the caller's array");

    // another query id is not built by this client
    ByteBuffer scratch(64u, true);
    scratch.allocate_buffer();
    MatchMakingQuery other;
    other.m_queryId = 7;
    check(!other.serialize(&scratch), "only query id 2 serialises");

    // no manager / no results array: no task
    MatchMaking detached(nullptr);
    check(!detached.find_sessions(query, 0, 50, rows.data()), "no remote task manager: no task");
    check(!match_making.find_sessions(query, 0, 50, nullptr), "no results array: no task");
}

// ---- the allowlist matrix ------------------------------------------------------------------------------------------------------------------------
void test_allowed_tasks()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    {
        Stats stats(&manager);
        StatsInfo infos[3];
        link.arm();
        Counters before = counters();
        Reference<RemoteTask> t = stats.read_stats_by_rank(7, 100, infos, 3);
        std::vector<uchar> frame = link.take();
        check(has_header(frame, 4, 4) && u32_at(frame, 8, 7) && frame[13] == tag(BitBufferDataType::UnsignedInteger64) && frame[14] == 100 && u32_at(frame, 22, 3), "readStatsByRank wire");
        link.arm();
        before = counters();
        t = stats.read_stats_by_rank(7, 100, infos, 3);
        expect_sent(link, before, t, 4, 4, "readStatsByRank (4,4) allowed");

        StatsInfo a, b;
        StatsInfoEx ex_a(&a), ex_b(&b);
        StatsInfoEx* results[2] = {&ex_a, &ex_b};
        const ulong64 entities[1] = {0x1234};
        const uint boards[2] = {10, 11};
        link.arm();
        before = counters();
        t = stats.read_stats_by_leaderboard_ids_and_entity_ids(entities, boards, results, 2, 1);
        frame = link.take();
        // u32 numEntityIDs, u64 entity, u32 numLeaderboards, u32 id x 2
        check(has_header(frame, 4, 11) && u32_at(frame, 8, 1) && frame[13] == tag(BitBufferDataType::UnsignedInteger64) && u32_at(frame, 22, 2) && u32_at(frame, 27, 10) &&
                  u32_at(frame, 32, 11),
            "readStatsByLeaderboardIDsAndEntityIDs wire (entity ids first, then leaderboard ids)");
        check(counters().allowed == before.allowed + 1 && t && t->get_status() == TaskStatus::Pending, "readStatsByLeaderboardIDsAndEntityIDs (4,11) allowed");

        // mismatching StatsInfo types are rejected before anything is sent (retail "StatsInfo objects do not match")
        struct BigStats : StatsInfo
        {
            uint size_of() const override { return StatsInfo::size_of() + 8; }
        } big;
        StatsInfoEx ex_big(&big);
        StatsInfoEx* mixed[2] = {&ex_a, &ex_big};
        link.arm();
        before = counters();
        t = stats.read_stats_by_leaderboard_ids_and_entity_ids(entities, boards, mixed, 2, 1);
        check(!t && link.take().empty() && counters().allowed == before.allowed, "mismatching StatsInfo types: no task");
    }
    {
        Storage storage(&manager);
        char data[16];
        FileData file(data, sizeof(data));
        link.arm();
        Counters before = counters();
        Reference<RemoteTask> t = storage.get_file("stats.dat", &file, 0x55);
        std::vector<uchar> frame = link.take();
        check(has_header(frame, 0x0a, 3) && frame[8] == tag(BitBufferDataType::SignedChar8String) && std::memcmp(frame.data() + 9, "stats.dat", 10) == 0 &&
                  frame[19] == tag(BitBufferDataType::UnsignedInteger64) && frame[20] == 0x55,
            "getFile wire: name then owner");
        check(t && counters().allowed == before.allowed + 1, "getFile (0x0a,3) allowed");
        link.arm();
        before = counters();
        t = storage.get_publisher_file("pub.dat", &file);
        expect_sent(link, before, t, 0x0a, 7, "getPublisherFile (0x0a,7) allowed");
        FileInfo infos[4];
        link.arm();
        before = counters();
        t = storage.list_files_by_owner(0x55, 0, infos, 4, 0, "x");
        expect_sent(link, before, t, 0x0a, 5, "listFilesByOwner (0x0a,5) allowed");
        link.arm();
        before = counters();
        t = storage.list_all_publisher_files(0, infos, 4, 0, nullptr);
        expect_sent(link, before, t, 0x0a, 6, "listAllPublisherFiles (0x0a,6) allowed");
    }
    {
        KeyArchive archive(&manager);
        KeyValuePair pairs[2];
        pairs[0].m_index = 3;
        pairs[1].m_index = 9;
        link.arm();
        Counters before = counters();
        Reference<RemoteTask> t = archive.read(0x77, 4, true, pairs, 2);
        std::vector<uchar> frame = link.take();
        check(has_header(frame, 0x0f, 2) && frame[8] == tag(BitBufferDataType::UnsignedInteger64) && frame[9] == 0x77 && frame[17] == tag(BitBufferDataType::UnsignedInteger16) &&
                  frame[18] == 4 && frame[20] == tag(BitBufferDataType::Bool) && frame[21] == 1 && frame[22] == tag(BitBufferDataType::UnsignedInteger16) && frame[23] == 3 &&
                  frame[26] == 9,
            "key archive read wire: entity, category, dedicated flag, indices");
        check(t && counters().allowed == before.allowed + 1, "bdKeyArchive::read (0x0f,2) allowed");
    }
    {
        DML dml(&manager);
        DMLHierarchicalInfo info;
        link.arm();
        const Counters before = counters();
        expect_sent(link, before, dml.get_user_hierarchical_data(&info), 0x1b, 3, "getUserHierarchicalData (0x1b,3) allowed");
    }
    {
        Group group(&manager);
        GroupCount counts[2];
        const uint ids[2] = {1, 2};
        link.arm();
        Counters before = counters();
        Reference<RemoteTask> t = group.get_group_counts(ids, 2, counts, 2);
        std::vector<uchar> frame = link.take();
        const uchar expected[] = {108, tag(BitBufferDataType::UnsignedInteger32), 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0};
        check(has_header(frame, 0x1c, 4) && frame.size() > 8 + sizeof(expected) && std::memcmp(frame.data() + 8, expected, sizeof(expected)) == 0,
            "getGroupCounts wire: u32 array (type 8 + 100, total size, count, raw elements)");
        check(t && counters().allowed == before.allowed + 1, "getGroupCounts (0x1c,4) allowed");
    }
    {
        PooledStorage pooled(&manager);
        FileMetaData meta;
        const ulong64 ids[2] = {5, 6};
        link.arm();
        Counters before = counters();
        expect_sent(link, before, pooled.get_pooled_meta_data_by_id(2, ids, &meta), 0x3a, 1, "getPooledMetaDataByID (0x3a,1) allowed");
        // get_queued_bytes concatenates every frame still queued on the (never connected) fake link, so each further call gets its own link / manager.
        FakeLink link_download;
        RemoteTaskManager manager_download(link_download.connection, false);
        PooledStorage pooled_download(&manager_download);
        before = counters();
        expect_sent(link_download, before, pooled_download.pre_download(5, &meta), 0x3a, 9, "pooled _preDownload (0x3a,9) allowed");
        FakeLink link_summary;
        RemoteTaskManager manager_summary(link_summary.connection, false);
        PooledStorage pooled_summary(&manager_summary);
        before = counters();
        expect_sent(link_summary, before, pooled_summary.pre_download_summary(5, &meta), 0x3a, 0x13, "pooled _preDownloadSummary (0x3a,0x13) allowed");
        check(pooled.get_file_id() == 0 && !pooled.is_file_id_ready(), "the pooled file id is not ready before the pre upload completed");
        pooled.handle_pre_http_complete(77);
        check(pooled.is_file_id_ready() && pooled.get_file_id() == 77 && pooled.get_max_meta_data_size() == 0x200, "pooled file id after handlePreHTTPComplete");
    }
}

void test_refused_tasks()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    {
        Stats stats(&manager);
        StatsInfo info;
        StatsInfo* list[1] = {&info};
        link.arm();
        Counters before = counters();
        expect_refused(link, before, stats.write_stats(list, 1), "writeStats (4,1) refused: EXE_BAD_STATS, never allowed");
    }
    {
        Storage storage(&manager);
        const char payload[4] = {1, 2, 3, 4};
        FileInfo info;
        link.arm();
        Counters before = counters();
        expect_refused(link, before, storage.upload_file("stats.dat", payload, 4, Visibility::Public, 0, &info), "uploadFile (0x0a,1) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, storage.upload_file("stats.dat", payload, 4, Visibility::Private, 9, &info), "uploadFile with an owner (0x0a,1) refused");
    }
    {
        MatchMaking match_making(&manager);
        MatchMakingInfo info;
        SessionID session;
        link.arm();
        Counters before = counters();
        expect_refused(link, before, match_making.create_session(info, &session), "createSession (0x15,1) refused: no hosting");
        link.arm();
        before = counters();
        expect_refused(link, before, match_making.delete_session(session), "deleteSession (0x15,3) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, match_making.update_session_players(session, info, 4), "updateSessionPlayers (0x15,12) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, match_making.update_session(session, info), "updateSession (0x15,2) refused: no hosting");
        // The wire the refused task would carry: u8 service, typed task id, session id blob (1 + 5 + 8), then the info; NO trailing u32 player count.
        ByteBuffer expected(512u, true);
        expected.allocate_buffer();
        session.serialize(&expected);
        info.serialize(&expected);
        ByteBuffer players(512u, true);
        players.allocate_buffer();
        session.serialize(&players);
        players.write_uint32(4);
        info.serialize(&players);
        check_eq(expected.get_data_size() + 5, players.get_data_size(), "updateSession carries sessionID + info only (updateSessionPlayers adds one typed u32)");
        check_eq(expected.get_data_size(), (1 + 5 + 8) + (1 + 5 + 0) + 5 + 5, "updateSession body size: session id blob + empty host address blob + gameType + maxPlayers");
        check(classify(0x15, 2).kind == TaskKind::Hosting && !classify(0x15, 2).allowed, "(0x15,2) is Hosting / Refused");    }
    {
        DML dml(&manager);
        link.arm();
        Counters before = counters();
        expect_refused(link, before, dml.record_ip(0x01020304), "recordIP (0x1b,1) refused");
        Group group(&manager);
        const uint ids[1] = {3};
        link.arm();
        before = counters();
        expect_refused(link, before, group.set_groups(ids, 1), "setGroups (0x1c,1) refused");
        EventLog log(&manager);
        EventInfo event;
        uchar text[8] = {'e', 'v', 'e', 'n', 't', 0, 0, 0};
        event.m_eventDesc = text;
        event.m_length = 6;
        link.arm();
        before = counters();
        expect_refused(link, before, log.record_events_mixed(&event, 1, nullptr), "recordEventsMixed (0x43,5) refused");
        Messaging messaging(&manager);
        const ulong64 recipients[1] = {5};
        link.arm();
        before = counters();
        expect_refused(link, before, messaging.send_global_instant_messages(recipients, 1, "hi", 2), "sendGlobalInstantMessages (6,0x12) refused");
    }
    {
        PooledStorage pooled(&manager);
        const Tag tags[1] = {Tag(1, 2)};
        link.arm();
        Counters before = counters();
        expect_refused(link, before, pooled.pre_upload("f.bin", 3, 1, tags, "en", nullptr, 0), "pooled _preUpload (0x3a,5) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, pooled.post_upload_file(5, 3, "f.bin", 10, nullptr), "pooled _postUploadFile (0x3a,6) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, pooled.pre_upload_summary(5, 10, "meta", 4, 1, tags, nullptr, nullptr, 0), "pooled _preUploadSummary (0x3a,0x11) refused");
        link.arm();
        before = counters();
        expect_refused(link, before, pooled.post_upload_summary(5, 10), "pooled _postUploadSummary (0x3a,0x12) refused");
    }
    // The classification itself (rules_lobby_services.inc).
    check(!classify(0x12, 1).allowed && classify(0x12, 1).kind == TaskKind::Telemetry, "bandwidth finalize (0x12,1) is Telemetry / Refused");
    check(classify(0x15, 5).allowed && classify(0x15, 5).kind == TaskKind::MatchmakingSearch, "(0x15,5) is MatchmakingSearch / Allowed");
    check(!classify(4, 1).allowed && classify(4, 1).kind == TaskKind::StatsWrite, "(4,1) stays StatsWrite / Refused");
}

// ---- result classes -------------------------------------------------------------------------------------------------------------------------------
void test_result_classes()
{
    {
        StatsInfo stats;
        Reference<ByteBuffer> value = make_typed_buffer(
            [](ByteBuffer& b)
            {
                b.write_uint64(0xabcd);
                b.write_int64(-12);
                b.write_uint64(3);
                b.write_string("name", 0x40);
                b.write_uint32(99);
            });
        check(stats.deserialize(value) && stats.m_entityID == 0xabcd && stats.m_rating == -12 && stats.m_rank == 3 && std::strcmp(stats.m_entityName, "name") == 0 &&
                  stats.m_secondsSinceUpdate == 99,
            "bdStatsInfo reads entity, rating, rank, name, age");
        ByteBuffer wire(64u, true);
        wire.allocate_buffer();
        stats.m_leaderboardID = 5;
        stats.serialize(&wire);
        check(wire.get_data_size() == 5 + 9 + 2 + 9 && wire.get_buffer()[14] == tag(BitBufferDataType::UnsignedChar8) && wire.get_buffer()[15] == 1, "bdStatsInfo serialises leaderboard, entity, writeType (add), rating");

        StatsInfo inner;
        StatsInfoEx ex(&inner);
        Reference<ByteBuffer> ok_row = make_typed_buffer(
            [](ByteBuffer& b)
            {
                b.write_uint32(10);
                b.write_uint32(0);
                b.write_uint64(1);
                b.write_int64(2);
                b.write_uint64(3);
                b.write_string("n", 0x40);
                b.write_uint32(4);
            });
        check(ex.deserialize(ok_row) && ex.m_leaderboardID == 10 && inner.m_leaderboardID == 10 && ex.m_entityID == 1, "bdStatsInfoEx with error 0 reads the wrapped row");
        StatsInfoEx failing(&inner);
        check(failing.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(11); b.write_uint32(407); b.write_uint64(0x99); })) && failing.m_error == 407 && failing.m_entityID == 0x99,
            "bdStatsInfoEx with an error reads only the entity id");
        StatsInfoEx unbound;
        check(!unbound.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(1); b.write_uint32(0); })), "bdStatsInfoEx without a StatsInfo fails");
    }
    {
        FileInfo info;
        check(info.m_visibility == Visibility::Max, "bdFileInfo starts with the invalid visibility");
        Reference<ByteBuffer> value = make_typed_buffer(
            [](ByteBuffer& b)
            {
                b.write_uint32(1000);
                b.write_uint64(7);
                b.write_uint32(1);
                b.write_uint32(2);
                b.write_bool(true);
                b.write_uint64(8);
                b.write_string("a.txt", 0x80);
            });
        check(info.deserialize(value) && info.m_fileSize == 1000 && info.m_fileID == 7 && info.m_visibility == Visibility::Private && info.m_ownerID == 8 && std::strcmp(info.m_fileName, "a.txt") == 0,
            "bdFileInfo reads size, id, times, visibility, owner, name");
        char target[4];
        FileData data(target, sizeof(target));
        const uchar blob[6] = {1, 2, 3, 4, 5, 6};
        check(data.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_blob(blob, 6); })) && data.m_fileSize == 6 && target[3] == 4, "bdFileData truncates a blob to the buffer and reports the wire size");
        FileID id;
        check(id.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x55); })) && id.m_fileID == 0x55, "bdFileID");
    }
    {
        DMLHierarchicalInfo info;
        check(info.deserialize(make_typed_buffer(
                  [](ByteBuffer& b)
                  {
                      b.write_string("DE", 3);
                      b.write_string("Germany", 0x41);
                      b.write_string("Hesse", 0x41);
                      b.write_string("Berlin", 0x81);
                      b.write_float32(52.5f);
                      b.write_float32(13.4f);
                      b.write_uint32(1);
                      b.write_uint32(2);
                      b.write_uint32(3);
                      b.write_uint32(4);
                  })) &&
                  std::strcmp(info.m_countryCode, "DE") == 0 && std::strcmp(info.m_city, "Berlin") == 0 && info.m_latitude == 52.5f && info.m_tier3 == 4,
            "bdDMLHierarchicalInfo reads the geo record and four tiers");
        GroupCount count;
        check(count.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(3); b.write_uint32(40); })) && count.m_groupID == 3 && count.m_groupCount == 40, "bdGroupCount");
        SessionID session;
        const uchar id[8] = {1, 2, 3, 4, 5, 6, 7, 8};
        check(session.deserialize(make_typed_buffer([&](ByteBuffer& b) { b.write_blob(id, 8); })) && session.m_sessionID.ab[7] == 8, "bdSessionID reads an 8 byte blob");
        check(SessionID().m_sessionID.ab[0] == 0, "bdSessionID starts zeroed (retail)");
        EventLogID log_id;
        check(log_id.deserialize(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x1234); })) && log_id.m_eventLogID == 0x1234, "bdEventLogID reads one u64");
    }
}

void test_file_meta_data()
{
    auto write_meta = [](ByteBuffer& b, uint tags)
    {
        b.write_uint64(0x1111);
        b.write_uint32(1);
        b.write_uint32(2);
        b.write_uint32(300);
        b.write_uint64(0x2222);
        b.write_string("owner", 0x40);
        b.write_uint16(4);
        b.write_string("file.bin", 0x80);
        b.write_string("http://x/y", 0x180);
        b.write_uint16(7);
        const uchar meta[3] = {9, 8, 7};
        b.write_blob(meta, 3);
        b.write_uint32(55);
        b.write_array_start(static_cast<uchar>(BitBufferDataType::UnsignedInteger64), tags * 2, 8);
        for (uint i = 0; i < tags; ++i)
        {
            b.write_uint64(100 + i);
            b.write_uint64(200 + i);
        }
        b.write_array_end();
        b.write_uint32(6);
        b.write_uint64(0x3333);
    };
    FileMetaData meta;
    Reference<ByteBuffer> value = make_typed_buffer([&](ByteBuffer& b) { write_meta(b, 2); });
    check(meta.deserialize(value), "bdFileMetaData reads a record with two tags");
    check(meta.m_fileID == 0x1111 && meta.m_fileSize == 300 && meta.m_ownerID == 0x2222 && meta.m_fileSlot == 4 && std::strcmp(meta.m_fileName, "file.bin") == 0 &&
              std::strcmp(meta.m_url, "http://x/y") == 0 && meta.m_category == 7 && meta.m_metaDataSize == 3 && meta.m_metaData[2] == 7 && meta.m_summaryFileSize == 55,
        "bdFileMetaData scalar fields");
    check(meta.m_numTags == 2 && meta.m_tags[1].m_priTag == 101 && meta.m_tags[1].m_secTag == 201 && meta.m_numCopiesMade == 6 && meta.m_originID == 0x3333,
        "bdFileMetaData halves the u64 count into tags and reads the tail after the array");
    // HARDENING: more tags than the 60 slot array fail the read (retail wrote past it).
    FileMetaData too_many;
    check(!too_many.deserialize(make_typed_buffer([&](ByteBuffer& b) { write_meta(b, 61); })), "61 tags fail the read");
    meta.reset();
    check(meta.m_fileID == 0 && meta.m_fileName[0] == 0 && meta.m_numTags == 0, "reset clears the record");
}

// ---- bandwidth test -------------------------------------------------------------------------------------------------------------------------------
void test_bandwidth()
{
    BandwidthTestResults results;
    check(results.m_receivePeriodMs == 1 && results.m_bytesReceived == 0, "results start with a 1 ms period");
    results.m_bytesReceived = 125000;
    results.m_receivePeriodMs = 1000;
    results.m_avgSeqNumber = 5;
    results.m_minSeqNumber = 1;
    results.m_maxSeqNumber = 9;
    check(std::fabs(results.get_bandwidth() - 976.5625f) < 0.01f, "bandwidth = bytes * 8 / seconds / 1024 (kbit/s)");
    uchar wire[20] = {};
    check(results.serialize(wire, 20), "results serialise into 20 bytes");
    uint first = 0;
    std::memcpy(&first, wire, 4);
    check(first == 125000 && !results.serialize(wire, 19), "raw little endian layout, a short buffer fails");
    BandwidthTestResults parsed;
    check(parsed.deserialize(make_raw_buffer([&](ByteBuffer& b) { b.write(wire, 20); })) && parsed.m_maxSeqNumber == 9 && parsed.m_receivePeriodMs == 1000, "results round trip");

    BandwidthTestClient client;
    check(client.get_status() == BandwidthTestStatus::Idle && client.get_error_code() == LobbyErrorCode::NoError, "a new client is idle");
    // A rejected request reply: status 1 + u16 error.
    client.handle_request_reply(make_raw_buffer([](ByteBuffer& b) { const uchar status = 1; const ushort code = 1810; b.write(&status, 1); b.write(&code, 2); }));
    check(static_cast<uint>(client.get_error_code()) == 1810, "a rejected request reply keeps its error code");
    // An accepted request reply starts the upload test (waiting for the sender's initial wait).
    client.handle_request_reply(make_raw_buffer(
        [](ByteBuffer& b)
        {
            const uchar status = 0;
            const uint values[7] = {512, 20, 100, 1000, 100, 1000, 500};
            const ushort port = 3074;
            const uint address = 0x0100007f;
            const uchar cookie[8] = {1, 2, 3, 4, 5, 6, 7, 8};
            b.write(&status, 1);
            b.write(values, sizeof(values));
            b.write(&port, 2);
            b.write(&address, 4);
            b.write(cookie, 8);
        }));
    check(client.get_status() == BandwidthTestStatus::UploadWaiting && client.m_packetSize == 512 && client.m_numPackets == 20 && client.m_lsgPort == 3074 && client.m_cookie[7] == 8,
        "an accepted request reply starts the upload test");
    client.handle_request_reply(make_raw_buffer([](ByteBuffer& b) { const uchar status = 0; b.write(&status, 1); }));
    check(client.get_error_code() != LobbyErrorCode::NoError, "a truncated request reply fails");
    client.stop();
    check(client.get_status() == BandwidthTestStatus::Idle, "stop returns to idle");
    // The finalize reply: status 0 + the upload results.
    client.handle_finalize_reply(make_raw_buffer([&](ByteBuffer& b) { const uchar status = 0; b.write(&status, 1); b.write(wire, 20); }));
    check(client.get_status() == BandwidthTestStatus::Done && client.get_upload_results().m_bytesReceived == 125000, "a finalize reply completes the test");
}

// ---- dw glue --------------------------------------------------------------------------------------------------------------------------------------
void test_dw_glue()
{
    // No connected lobby service: every glue function answers with an empty task and starts nothing.
    const Counters before = counters();
    MatchMakingQuery query;
    std::vector<RetailMatchMakingInfo> rows(2);
    check(!dw_find_sessions(0, query, rows.data(), 2), "dwFindSessions without a lobby: no task");
    check(!dw_find_sessions(99, query, rows.data(), 2), "dwFindSessions of an invalid controller: no task");
    StatsInfo info;
    StatsInfo* list[1] = {&info};
    check(!dw_write_stats(0, list, 1), "dwWriteStats without a lobby: no task");
    check(!dw_read_stats_by_rank(0, 1, 0, &info, 1), "dwReadStatsByRank without a lobby: no task");
    FileInfo file;
    check(!dw_write_file(0, "a", "x", 1, &file), "dwWriteFile without a lobby: no task");
    check(!dw_get_file_metadata(0, "a", false, 0, &file), "dwGetFileMetadata without a lobby: no task");
    check(!dw_instant_send_message(0, 5, 't', "x", 1), "dwInstantSendMessage without a lobby: no task");
    check(!dw_instant_send_message(0, 5, 't', "x", kDwMaxInstantMessage + 1), "dwInstantSendMessage rejects an oversized message");
    check(!dw_record_event_string(0, 1, "hello") && !dw_record_event_format(0, 1, "%d", 5), "dwRecordEvent without a lobby: no task");
    MatchMakingInfo session_info;
    SessionID credentials;
    check(!dw_create_session(0, session_info, Reference<CommonAddr>(), &credentials), "dwCreateSession without an address: no task (the owned reference is released)");
    RetailMatchMakingInfo dirty_info;
    dirty_info.m_dirty = 1;
    check(!dw_update_session(0, credentials, dirty_info) && dirty_info.m_dirty == 1, "dwUpdateSession without a lobby / local address: no task, the dirty flag stays");
    dirty_info.clear_dirty();
    check_eq(dirty_info.m_dirty, 0, "RetailMatchMakingInfo::clear_dirty clears m_dirty");    const Counters after = counters();
    check(after.allowed == before.allowed && after.refused == before.refused, "nothing reached the dispatcher");
}

// ---- the dispatcher knows every pair the C5a classes emit ---------------------------------------------------------------------------------------
void test_every_c5a_site_is_classified()
{
    const uchar expected_sites[][2] = {{4, 1}, {4, 4}, {4, 11}, {6, 0x12}, {0x0f, 2}, {0x0a, 1}, {0x0a, 3}, {0x0a, 5}, {0x0a, 6}, {0x0a, 7}, {0x12, 1}, {0x15, 1}, {0x15, 2}, {0x15, 3},
        {0x15, 5}, {0x15, 12}, {0x1b, 1}, {0x1b, 3}, {0x1c, 1}, {0x1c, 4}, {0x43, 5}, {0x3a, 1}, {0x3a, 5}, {0x3a, 6}, {0x3a, 9}, {0x3a, 0x11}, {0x3a, 0x12}, {0x3a, 0x13}};
    for (const auto& pair : expected_sites)
    {
        bool listed = false;
        for (const TaskSite& site : emittable_sites_services()) listed = listed || (site.service == pair[0] && site.task == pair[1]);
        char label[96];
        std::snprintf(label, sizeof(label), "emittable site 0x%x/%u is listed", pair[0], pair[1]);
        check(listed, label);
        check(find_rule(pair[0], pair[1]) != nullptr, label);
    }
    // Writes of every kind are never Allowed.
    for (const TaskRule& rule : task_rules_services())
        if (rule.kind == TaskKind::StatsWrite || rule.kind == TaskKind::StorageWrite || rule.kind == TaskKind::Hosting || rule.kind == TaskKind::Messaging || rule.kind == TaskKind::Telemetry ||
            rule.kind == TaskKind::Social)
            check(rule.cls == TaskClass::Refused, "a write / hosting / messaging / telemetry rule is Refused");
}
} // namespace

int main()
{
    test_match_making_info();
    test_search_wire();
    test_allowed_tasks();
    test_refused_tasks();
    test_result_classes();
    test_file_meta_data();
    test_bandwidth();
    test_dw_glue();
    test_every_c5a_site_is_classified();
    if (failures == 0) std::printf("c5a_services_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
