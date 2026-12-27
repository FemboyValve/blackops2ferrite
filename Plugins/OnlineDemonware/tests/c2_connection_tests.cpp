// Standalone checks of chunk C2 (src/bd/connection, src/bd/dtls): chunks, packets, windows, DTLS packets and the recomp RECOVERY FIX list. No engine,
// no network. Build and run with tests/run_tests.ps1 -Test c2_connection (or run_tests.sh). Exit code 0 = all checks passed.
// The parts that need libtomcrypt (HMAC, ECDH, Tiger) report SKIP without it. The parts that need the socket router chunk (C3a: AddrHandle,
// AddressMap, SocketRouter, SecurityKeyMap) are compiled only with -DC2_FULL (run_tests defines it when those sources exist).
#include "bd/connection/chunk.hpp"
#include "bd/connection/connection_statistics.hpp"
#include "bd/connection/connection_store_config.hpp"
#include "bd/connection/cookie.hpp"
#include "bd/connection/cookie_ack_chunk.hpp"
#include "bd/connection/cookie_echo_chunk.hpp"
#include "bd/connection/data_chunk.hpp"
#include "bd/connection/heartbeat_ack_chunk.hpp"
#include "bd/connection/heartbeat_chunk.hpp"
#include "bd/connection/init_ack_chunk.hpp"
#include "bd/connection/init_chunk.hpp"
#include "bd/connection/message.hpp"
#include "bd/connection/packet.hpp"
#include "bd/connection/reliable_receive_window.hpp"
#include "bd/connection/reliable_send_window.hpp"
#include "bd/connection/s_ack_chunk.hpp"
#include "bd/connection/shutdown_ack_chunk.hpp"
#include "bd/connection/shutdown_chunk.hpp"
#include "bd/connection/shutdown_complete_chunk.hpp"
#include "bd/connection/unreliable_receive_window.hpp"
#include "bd/connection/unreliable_send_window.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/ecc_key.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/h_mac_sha1.hpp"
#include "bd/core/hash_tiger192.hpp"
#include "bd/dtls/dtls_cookie_ack.hpp"
#include "bd/dtls/dtls_cookie_echo.hpp"
#include "bd/dtls/dtls_data.hpp"
#include "bd/dtls/dtls_error.hpp"
#include "bd/dtls/dtls_header.hpp"
#include "bd/dtls/dtls_init.hpp"
#include "bd/dtls/dtls_init_ack.hpp"
#include "bd/dtls/dtls_shared_key.hpp"

#ifdef C2_FULL
#include "bd/connection/unicast_connection.hpp"
#endif

#include <cstdio>
#include <cstring>
#include <vector>

using namespace online_demonware::bd;

namespace
{
int failures = 0;
int skipped = 0;

void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

void skip(const char* label)
{
    ++skipped;
    std::printf("SKIP: %s (libtomcrypt not vendored)\n", label);
}

Reference<DataChunk> make_data(uchar type, const char* text, ushort seq, bool reliable = true, const char* unenc = nullptr)
{
    Reference<Message> message(new Message(type, true));
    message->get_payload()->write_bits(text, static_cast<uint>(std::strlen(text)) * 8);
    if (unenc != nullptr) message->set_unencrypted_payload(reinterpret_cast<const uchar*>(unenc), static_cast<uint>(std::strlen(unenc)));
    Reference<DataChunk> chunk(new DataChunk(message, reliable ? DataFlags::NoFlags : DataFlags::Unreliable));
    chunk->set_sequence_number(seq);
    return chunk;
}

std::vector<Reference<Chunk>> drain(Packet& packet)
{
    std::vector<Reference<Chunk>> chunks;
    Reference<Chunk> chunk;
    while (packet.get_next_chunk(&chunk)) chunks.push_back(chunk);
    return chunks;
}

Reference<SAckChunk> make_sack(ushort cumulative, std::vector<std::pair<uint, uint>> gaps)
{
    Reference<SAckChunk> sack(new SAckChunk(15000));
    sack->set_cumulative_ack(cumulative);
    for (const auto& gap : gaps)
    {
        GapAckBlock block;
        block.m_start = gap.first;
        block.m_end = gap.second;
        sack->add_gap(block);
    }
    return sack;
}

// ------------------------------------------------------------------------------------------------------------------------------- chunks

template <class ChunkT>
void check_flags_chunk(ChunkType type, const char* label)
{
    ChunkT chunk;
    uchar buffer[8] = {};
    const uint written = chunk.serialize(buffer, sizeof(buffer));
    check(written == 4 && buffer[0] == static_cast<uchar>(type) && buffer[1] == 0 && buffer[2] == 0 && buffer[3] == 0, label);
    check(chunk.serialize(nullptr, 0) == 4 && chunk.get_serialized_size() == 4, "flags chunk counting pass is 4 bytes");
    ChunkT back;
    uint offset = 0;
    check(back.deserialize(buffer, 4, &offset) && offset == 4 && back.get_type() == type, "flags chunk round trip");
    uint short_offset = 0;
    check(!ChunkT().deserialize(buffer, 3, &short_offset), "flags chunk short buffer is rejected");
}

void test_flag_chunks()
{
    check_flags_chunk<CookieAckChunk>(ChunkType::CookieAck, "cookie ack chunk wire");
    check_flags_chunk<HeartbeatChunk>(ChunkType::Heartbeat, "heartbeat chunk wire");
    check_flags_chunk<HeartbeatAckChunk>(ChunkType::HeartbeatAck, "heartbeat ack chunk wire");
    check_flags_chunk<ShutdownChunk>(ChunkType::Shutdown, "shutdown chunk wire");
    check_flags_chunk<ShutdownAckChunk>(ChunkType::ShutdownAck, "shutdown ack chunk wire");
    check_flags_chunk<ShutdownCompleteChunk>(ChunkType::ShutdownComplete, "shutdown complete chunk wire");
    const uchar type_byte = 6;
    check(Chunk::peek_type(&type_byte, 1) == ChunkType::Heartbeat && Chunk::peek_type(&type_byte, 0) == ChunkType::Invalid, "bdChunk::getType(data,size)");
}

void test_init_chunk()
{
    InitChunk init(0x11223344u, 15000);
    uchar buffer[16] = {};
    const uint written = init.serialize(buffer, sizeof(buffer));
    const uchar expected[8] = {3, 0, 0, 0, 0x44, 0x33, 0x22, 0x11};
    check(written == 8 && std::memcmp(buffer, expected, 8) == 0, "init chunk wire (type 3, flags, length 0, tag)");
    InitChunk back;
    uint offset = 0;
    check(back.deserialize(buffer, 8, &offset) && offset == 8 && back.get_init_tag() == 0x11223344u, "init chunk round trip");
    uint short_offset = 0;
    check(!InitChunk().deserialize(buffer, 7, &short_offset), "init chunk with a truncated tag is rejected");
}

void test_sack_chunk()
{
    SAckChunk sack(15000);
    sack.set_cumulative_ack(7);
    GapAckBlock a;
    a.m_start = 2;
    a.m_end = 3;
    GapAckBlock b;
    b.m_start = 6;
    b.m_end = 6;
    sack.add_gap(a);
    sack.add_gap(b);
    uchar buffer[64];
    std::memset(buffer, 0xaa, sizeof(buffer));
    const uint written = sack.serialize(buffer, sizeof(buffer));
    const uchar expected[23] = {5, 0, 0, 0, 0, 7, 0, 0x98, 0x3a, 0, 0, 2, 0, 0, 0, 2, 0, 3, 0, 6, 0, 6, 0};
    check(written == 23 && std::memcmp(buffer, expected, 23) == 0, "sack chunk wire (reserved bytes written as zero)");
    check(sack.get_serialized_size() == 23, "sack chunk counting pass");
    SAckChunk back;
    uint offset = 0;
    check(back.deserialize(buffer, written, &offset) && offset == written && back.get_cumulative_ack() == 7 && back.get_window_credit() == 15000 &&
              back.get_gap_list().size() == 2 && back.get_gap_list().front().m_start == 2 && back.get_gap_list().back().m_end == 6,
        "sack chunk round trip");
    uint truncated_offset = 0;
    check(!SAckChunk().deserialize(buffer, written - 2, &truncated_offset), "sack chunk with a truncated gap is rejected");
}

void test_cookie_and_cookie_chunks()
{
    Cookie cookie(0x01020304u, 0x05060708u, 0x090a0b0cu, 0x0d0e0f10u);
    uchar buffer[64] = {};
    const uint written = cookie.serialize(buffer, sizeof(buffer));
    check(written == Cookie::kSerializedSize && cookie.get_serialized_size() == 40, "cookie is 40 bytes (hmac 20 + 4 reserved + 4 tags)");
    uint reserved = 1;
    std::memcpy(&reserved, buffer + 20, 4);
    uint tags[4];
    std::memcpy(tags, buffer + 24, 16);
    check(reserved == 0 && tags[0] == 0x01020304u && tags[1] == 0x05060708u && tags[2] == 0x0d0e0f10u && tags[3] == 0x090a0b0cu,
        "cookie wire order localTag, peerTag, peerTieTag, localTieTag");
    Cookie back;
    uint offset = 0;
    check(back.deserialize(buffer, written, &offset) && offset == 40 && back.get_local_tag() == 0x01020304u && back.get_peer_tag() == 0x05060708u &&
              back.get_peer_tie_tag() == 0x0d0e0f10u && back.get_local_tie_tag() == 0x090a0b0cu,
        "cookie round trip");
    uint short_offset = 0;
    check(!Cookie().deserialize(buffer, 39, &short_offset), "cookie shorter than 40 bytes is rejected");
    if (crypto_available())
    {
        buffer[30] ^= 0x01;
        uint tampered = 0;
        check(!Cookie().deserialize(buffer, written, &tampered), "cookie with a modified tag fails the HMAC test");
    }
    else skip("cookie hmac tamper test");

    // INIT_ACK carries the cookie as opaque bytes; COOKIE_ECHO returns them.
    Reference<Cookie> shared(new Cookie(11, 22, 33, 44));
    InitAckChunk ack(0xabcdef01u, shared, 15000, 22);
    uchar ack_buffer[128] = {};
    const uint ack_written = ack.serialize(ack_buffer, sizeof(ack_buffer));
    check(ack_written == 8 + 40 && ack_buffer[0] == 4 && ack_buffer[2] == 40 && ack_buffer[3] == 0, "init ack chunk wire: type 4, flags, cookie length 40, tag, cookie");
    InitAckChunk ack_back;
    uint ack_offset = 0;
    Reference<ByteBuffer> cookie_bytes;
    check(ack_back.deserialize(ack_buffer, ack_written, &ack_offset) && ack_offset == ack_written && ack_back.get_init_tag() == 0xabcdef01u &&
              ack_back.get_cookie(&cookie_bytes) && cookie_bytes->get_buffer_size() == 40,
        "init ack chunk round trip keeps the raw cookie");
    CookieEchoChunk echo(cookie_bytes);
    uchar echo_buffer[128] = {};
    const uint echo_written = echo.serialize(echo_buffer, sizeof(echo_buffer));
    check(echo_written == 4 + 40 && echo_buffer[0] == 13 && echo_buffer[2] == 40, "cookie echo chunk wire: type 13, flags, length 40, cookie bytes");
    CookieEchoChunk echo_back;
    uint echo_offset = 0;
    Reference<Cookie> parsed;
    check(echo_back.deserialize(echo_buffer, echo_written, &echo_offset) && echo_offset == echo_written && echo_back.get_cookie(&parsed) &&
              parsed->get_local_tag() == 11 && parsed->get_peer_tag() == 22 && parsed->get_local_tie_tag() == 33 && parsed->get_peer_tie_tag() == 44,
        "cookie echo chunk round trip parses the cookie");
    if (crypto_available())
    {
        echo_buffer[10] ^= 0x40;
        uint bad_offset = 0;
        check(!CookieEchoChunk().deserialize(echo_buffer, echo_written, &bad_offset), "cookie echo with a forged cookie is rejected (RECOVERY deviation)");
    }
    else skip("forged cookie echo test");
}

void test_data_chunk_and_message()
{
    const Reference<DataChunk> chunk = make_data(0x21, "hello", 0x0102);
    check((chunk->get_flags() & static_cast<uchar>(DataFlags::EncData)) != 0 && (chunk->get_flags() & static_cast<uchar>(DataFlags::UnencData)) == 0,
        "data chunk flags: encrypted data only");
    check(chunk->get_serialized_size() == 12, "data chunk size: 5 header bytes + 1 length + 6 bit buffer bytes");
    uchar buffer[64] = {};
    const uint written = chunk->serialize(buffer, sizeof(buffer));
    check(written == 12 && buffer[0] == 2 && buffer[1] == 2 && buffer[2] == 0x21 && buffer[3] == 0x02 && buffer[4] == 0x01 && buffer[5] == 6,
        "data chunk wire: type 2, flags, message type, sequence, encoded length");
    DataChunk back;
    uint offset = 0;
    check(back.deserialize(buffer, written, &offset) && offset == 12 && back.get_sequence_number() == 0x0102 && back.get_message()->get_type() == 0x21, "data chunk round trip");
    const Reference<BitBuffer> sent = chunk->get_message()->get_payload();
    const Reference<BitBuffer> received = back.get_message()->get_payload();
    check(received->get_data_byte_size() == sent->get_data_byte_size() && std::memcmp(received->get_data(), sent->get_data(), sent->get_data_byte_size()) == 0 &&
              received->get_type_check(),
        "data chunk payload bytes survive");

    const Reference<DataChunk> both = make_data(0x22, "hello", 5, true, "xyz");
    check((both->get_flags() & 6) == 6 && both->get_serialized_size() == 12 + 1 + 3, "data chunk with unencrypted bytes: flag 4, +1 length byte, +3 section bytes");
    uchar unenc[8] = {};
    check(both->serialize_unencrypted(unenc, sizeof(unenc)) == 3 && std::memcmp(unenc, "xyz", 3) == 0, "serializeUnencrypted writes the raw bytes");
    uchar both_buffer[64] = {};
    const uint both_written = both->serialize(both_buffer, sizeof(both_buffer));
    DataChunk both_back;
    uint both_offset = 0;
    uint unenc_offset = 0;
    check(both_back.deserialize(both_buffer, both_written, &both_offset, unenc, 3, &unenc_offset) && unenc_offset == 3 &&
              both_back.get_message()->has_unencrypted_payload() && both_back.get_message()->get_unencrypted_payload()->get_data_size() == 3,
        "data chunk round trip with an unencrypted section");
    DataChunk missing_section;
    uint o1 = 0;
    uint o2 = 0;
    check(!missing_section.deserialize(both_buffer, both_written, &o1, unenc, 2, &o2), "data chunk rejects an unencrypted length beyond the section (deviation)");
    check(chunk->get_message()->get_payload()->get_max_write_position() > 1, "payload with data bits sets flag 2");
    const Reference<Message> empty(new Message(1, true));
    DataChunk empty_chunk(empty, DataFlags::NoFlags);
    check((empty_chunk.get_flags() & 6) == 0, "message without payload sets no data flags");
}

void test_packet()
{
    Packet packet(0xa1b2c3d4u, 1288);
    const Reference<DataChunk> first = make_data(1, "hello", 0);
    const Reference<DataChunk> second = make_data(2, "hello", 1, true, "xyz");
    check(packet.add_chunk(Reference<Chunk>(first.get())) && packet.add_chunk(Reference<Chunk>(new HeartbeatChunk())) &&
              packet.add_chunk(Reference<Chunk>(second.get())),
        "packet accepts chunks");
    uchar buffer[1288] = {};
    const uint written = packet.serialize(buffer, sizeof(buffer));
    const uint encrypted = 4 + 12 + 4 + 13;
    check(written == 2 + encrypted + 3, "packet size: length field + tag + chunks + unencrypted section");
    check(buffer[0] == encrypted && buffer[1] == 0 && std::memcmp(buffer + 2, "\xd4\xc3\xb2\xa1", 4) == 0 && std::memcmp(buffer + written - 3, "xyz", 3) == 0,
        "packet wire: encrypted length, tag, ..., unencrypted bytes at the end");
    Packet received;
    check(received.deserialize(buffer, written) && received.get_tag() == 0xa1b2c3d4u, "packet round trip");
    const std::vector<Reference<Chunk>> chunks = drain(received);
    check(chunks.size() == 3 && chunks[0]->get_type() == ChunkType::Data && chunks[1]->get_type() == ChunkType::Heartbeat && chunks[2]->get_type() == ChunkType::Data,
        "packet chunk order and types");
    check(chunks.size() == 3 && static_cast<DataChunk*>(chunks[2].get())->get_message()->get_unencrypted_payload()->get_data_size() == 3, "unencrypted section is re-attached");
    Packet truncated;
    check(!truncated.deserialize(buffer, written - 1), "packet missing part of the unencrypted section is rejected");

    // padding chunks are one byte; unknown chunk types fail the packet
    const uchar padded[] = {9, 0, 1, 2, 3, 4, 1, 6, 0, 0, 0};
    Packet padding;
    check(padding.deserialize(padded, sizeof(padded)) && drain(padding).size() == 1, "padding chunk is skipped");
    const uchar unknown[] = {8, 0, 1, 2, 3, 4, 99, 0, 0, 0};
    check(!Packet().deserialize(unknown, sizeof(unknown)), "unknown chunk type fails the packet");
    const uchar oversized[] = {200, 0, 1, 2, 3, 4, 6, 0, 0, 0};
    check(!Packet().deserialize(oversized, sizeof(oversized)), "encrypted length beyond the datagram is rejected (deviation)");
    check(!Packet().deserialize(padded, 6), "datagram below 7 bytes is rejected");

    // capacity: m_bufferSize = size - 6 and the header 6 are both reserved (retail)
    Packet tiny(1, 20);
    check(!tiny.add_chunk(Reference<Chunk>(make_data(1, "hello", 0).get())), "packet capacity reserves the 6 byte header twice");
    check(tiny.add_chunk(Reference<Chunk>(new HeartbeatChunk())), "a 4 byte chunk still fits");
}

// ------------------------------------------------------------------------------------------------------------------------------ windows

void test_sequence_number_recovery_fixes()
{
    // RECOVERY FIX (retail 00a8dfd0 / 00a8e010): operator+ / operator- return this +/- other through the hidden return slot.
    const SequenceNumber five(5);
    const SequenceNumber one(1);
    check((five + one).get_value() == 6 && (five - one).get_value() == 4 && (SequenceNumber(-1) + one).get_value() == 0, "SequenceNumber operator+ / operator- are real arithmetic");
    SequenceNumber counter(9);
    const SequenceNumber old = counter++;
    check(old.get_value() == 9 && counter.get_value() == 10, "SequenceNumber post-increment returns the old value");
}

void test_reliable_send_window()
{
    ReliableSendWindow window;
    uint chunk_size = 0;
    for (ushort index = 0; index < 4; ++index)
    {
        const Reference<DataChunk> chunk = make_data(1, "pkt", 0);
        chunk_size = chunk->get_serialized_size();
        check(window.add(chunk) && chunk->get_sequence_number() == index, "add() assigns the next sequence number");
    }
    check(window.get_next_free().get_value() == 4, "next free after 4 adds");
    Packet first(1, 1288);
    window.get_data_to_send(&first); // RECOVERY FIX 00a8921a / 00a89331: seq = lastAcked + 1
    const std::vector<Reference<Chunk>> sent = drain(first);
    check(sent.size() == 4, "getDataToSend scans from lastAcked + 1 and sends all four chunks (rule a)");
    check(window.get_flight_size() == static_cast<int>(4 * chunk_size), "flight size counts the sent chunks");

    float rtt = -1.0f;
    check(window.handle_ack(make_sack(0, {{2, 3}}), &rtt) && rtt >= 0.0f && window.get_last_acked().get_value() == 0,
        "ack 0 with gap 2-3 (RECOVERY FIX 00a89730: cumAck + gap offsets)");
    check(window.get_flight_size() == static_cast<int>(3 * chunk_size), "flight size is rebuilt from the chunks that stay in the window");
    check(window.handle_ack(make_sack(0, {{2, 3}}), &rtt), "second ack with the same gap (frame 1 reported missing again)");
    check(window.handle_ack(make_sack(0, {{2, 3}}), &rtt), "third ack with the same gap");
    Packet resend(1, 1288);
    window.get_data_to_send(&resend);
    const std::vector<Reference<Chunk>> retransmitted = drain(resend);
    check(retransmitted.size() == 1 && static_cast<DataChunk*>(retransmitted[0].get())->get_sequence_number() == 1,
        "3 missing reports trigger a fast retransmit of chunk 1 only");
    check(!window.handle_ack(make_sack(10, {}), &rtt), "acking an unsent chunk is refused (RECOVERY FIX: nextFree - 1)");
    check(!window.is_empty(), "window not empty while chunks 1-3 are unacked");
    check(window.handle_ack(make_sack(3, {}), &rtt) && window.get_last_acked().get_value() == 3 && window.is_empty(), "cumulative ack 3 empties the window");

    // congestion window arithmetic
    ReliableSendWindow congestion;
    check(congestion.get_congestion_window() == 0xa10 && congestion.get_slow_start_threshold() == 15000, "initial congestion window 0xa10, threshold 15000");
    congestion.decrease_congestion_window(CongestionWindowDecreaseReason::ResendTimerExpired);
    check(congestion.get_congestion_window() == 0x508 && congestion.get_slow_start_threshold() == 0xa10, "timer expiry: window = 1 MTU, threshold = max(window / 2, 0xa10)");
    congestion.decrease_congestion_window(CongestionWindowDecreaseReason::Inactive);
    check(congestion.get_congestion_window() == 0x1420, "inactive: window = max(window / 2, 0x1420)");
    check(congestion.get_timeout_period() > 0.29f && congestion.get_timeout_period() < 0.31f, "timeout period starts at 0.3 s");
}

void test_reliable_receive_window()
{
    ReliableReceiveWindow window;
    const Reference<DataChunk> chunk0 = make_data(1, "a", 0);
    const Reference<DataChunk> chunk1 = make_data(1, "b", 1);
    const Reference<DataChunk> chunk2 = make_data(1, "c", 2);
    const Reference<DataChunk> chunk3 = make_data(1, "d", 3);
    check(window.add(chunk0) && window.add(chunk2) && window.add(chunk3), "out of order adds succeed");
    const Reference<SAckChunk> sack = window.get_sack();
    check(sack.get() != nullptr && sack->get_cumulative_ack() == 0 && sack->get_gap_list().size() == 1 && sack->get_gap_list().front().m_start == 2 &&
              sack->get_gap_list().front().m_end == 3,
        "sack: cumAck 0, one gap {2,3} (RECOVERY FIX: start = seq - cumAck, end = (seq - 1) - cumAck)");
    check(window.add(chunk1) && window.get_sack()->get_cumulative_ack() == 3 && window.get_sack()->get_gap_list().size() == 0, "filling the hole moves the cumulative ack to 3");
    Packet packet(1, 1288);
    window.get_data_to_send(&packet);
    check(!packet.is_empty() && window.get_sack().get() == nullptr, "getDataToSend moves the pending sack into the packet");
    for (ushort expected = 0; expected < 4; ++expected)
    {
        const Reference<DataChunk> next = window.get_next_to_read(); // RECOVERY FIX 00a88910: next = lastDispatched + 1
        check(next.get() != nullptr && next->get_sequence_number() == expected, "getNextToRead returns the chunks in order");
    }
    check(window.get_next_to_read().get() == nullptr && window.get_used_credit() == 0, "nothing left and the credit is released");
    check(window.add(make_data(1, "dup", 2)), "an already dispatched sequence number is ignored but accepted");
    ReliableReceiveWindow far_window;
    check(!far_window.add(make_data(1, "far", 128)) && far_window.add(make_data(1, "near", 127)), "RECOVERY FIX 00a88ce0: the window ends at lastDispatched + 128");
}

void test_unreliable_windows()
{
    UnreliableSendWindow send;
    for (int index = 0; index < 3; ++index) send.add(make_data(1, "u", 0, false));
    Packet packet(1, 1288);
    send.get_data_to_send(&packet);
    const std::vector<Reference<Chunk>> chunks = drain(packet);
    check(chunks.size() == 3 && static_cast<DataChunk*>(chunks[0].get())->get_sequence_number() == 0 && static_cast<DataChunk*>(chunks[2].get())->get_sequence_number() == 2,
        "unreliable send window numbers the chunks 0, 1, 2");
    check(send.get_queued_count() == 0, "queue drained");

    UnreliableReceiveWindow receive;
    check(receive.add(make_data(1, "x", 0, false)) && receive.add(make_data(1, "y", 2, false)) && receive.add(make_data(1, "z", 1, false)), "adds always succeed");
    const Reference<DataChunk> a = receive.get_next_to_read();
    const Reference<DataChunk> b = receive.get_next_to_read();
    check(a.get() != nullptr && a->get_sequence_number() == 0 && b.get() != nullptr && b->get_sequence_number() == 2 && receive.get_next_to_read().get() == nullptr,
        "an older counter than the last accepted one is dropped");
}

void test_statistics_and_config()
{
    ConnectionStatistics stats;
    stats.add_packet_size_sent(100);
    stats.add_packet_size_sent(200);
    check(stats.get_min_packet_size_sent() == 100 && stats.get_max_packet_size_sent() == 200 && stats.get_avg_packet_sent_size() == 150, "packet size statistics (avg = (avg + n) >> 1)");
    stats.set_last_rtt(0.5f);
    stats.set_last_rtt(0.25f);
    check(stats.get_max_rtt() == 0.5f && stats.get_min_rtt() == 0.25f && stats.get_avg_rtt() == 0.25f, "rtt statistics");
    ConnectionStoreConfig config;
    check(config.m_maxShutdownDuration == 5.0f && config.m_maxReceiveIterations == 100 && config.m_maxFlushIterations == 5, "store config defaults");
}

// -------------------------------------------------------------------------------------------------------------------------------- DTLS

void test_dtls_packets()
{
    uchar buffer[512] = {};
    uint end = 0;
    const DTLSHeader header(DTLSPacketType::Data, 0x1234, 7);
    const uchar header_expected[6] = {6, 2, 0x34, 0x12, 7, 0};
    check(header.serialize(buffer, sizeof(buffer), 0, &end) && end == 6 && std::memcmp(buffer, header_expected, 6) == 0, "dtls header wire: type, version 2, vtag, counter");
    DTLSHeader header_back;
    check(header_back.deserialize(buffer, 6, 0, &end) && header_back.get_vtag() == 0x1234 && header_back.get_counter() == 7 && header_back.get_type() == 6, "dtls header round trip");
    check(!header_back.deserialize(buffer, 5, 0, &end), "dtls header short buffer");

    SecurityID sec_id;
    for (uint index = 0; index < 8; ++index) sec_id.ab[index] = static_cast<uchar>(0x10 + index);
    const DTLSInit init(0xbeef, sec_id);
    check(init.serialize(buffer, sizeof(buffer), 0, &end) && end == 16 && buffer[0] == 1, "dtls init is 16 bytes");
    DTLSInit init_back;
    check(init_back.deserialize(buffer, end, 0, &end) && init_back.get_init_tag() == 0xbeef && init_back.get_sec_id() == sec_id, "dtls init round trip");

    const DTLSError error(0x4321, DTLSErrorType::BadSecurityId, sec_id);
    check(error.serialize(buffer, sizeof(buffer), 0, &end) && end == 15 && buffer[0] == 5 && buffer[6] == 0, "dtls error is 15 bytes");
    DTLSError error_back;
    check(error_back.deserialize(buffer, end, 0, &end) && error_back.get_error_type() == DTLSErrorType::BadSecurityId && error_back.get_vtag() == 0x4321, "dtls error round trip");

    uchar key[ECCKey::kExportedSize];
    for (uint index = 0; index < sizeof(key); ++index) key[index] = static_cast<uchar>(index);
    const DTLSCookieAck cookie_ack(0x5555, key, sec_id);
    check(cookie_ack.serialize(buffer, sizeof(buffer), 0, &end) && end == 114 && buffer[0] == 4, "dtls cookie ack is 114 bytes");
    DTLSCookieAck cookie_ack_back;
    check(cookie_ack_back.deserialize(buffer, end, 0, &end) && std::memcmp(cookie_ack_back.get_ecc_key(), key, sizeof(key)) == 0 && cookie_ack_back.get_sec_id() == sec_id,
        "dtls cookie ack round trip");

    // INIT_ACK: wire, copy semantics (RECOVERY FIX 00a0c790 / 00a0eec0) and the signature
    const Addr peer("1.2.3.4:5000");
    const DTLSInitAck init_ack(0x1111, 0x2222, 0x2222, 0x1111, 0x3333, 0x4444, 123456, peer, sec_id);
    check(init_ack.serialize(buffer, sizeof(buffer), 0, &end) && end == DTLSInitAck::kSerializedSize && buffer[0] == 2, "dtls init ack is 38 bytes");
    DTLSInitAck init_ack_back;
    check(init_ack_back.deserialize(buffer, end, 0, &end) && init_ack_back.get_init_tag() == 0x2222 && init_ack_back.get_peer_tag() == 0x1111 && init_ack_back.get_local_tie_tag() == 0x3333 &&
              init_ack_back.get_peer_tie_tag() == 0x4444 && init_ack_back.get_timestamp() == 123456 && init_ack_back.get_peer_addr() == peer,
        "dtls init ack round trip");
    DTLSInitAck assigned;
    assigned = init_ack;
    check(assigned.get_vtag() == 0x1111 && assigned.get_type() == 2, "operator= keeps the header (retail copied the vtable word instead: every INIT_ACK was an invalid vtag)");
    const DTLSCookieEcho echo(0x7777, init_ack, Reference<CommonAddr>(new CommonAddr(peer)), nullptr);
    uchar echo_buffer[256] = {};
    check(echo.serialize(echo_buffer, sizeof(echo_buffer), 0, &end) && end == DTLSCookieEcho::kSerializedSize && end == 189, "dtls cookie echo is 189 bytes");
    check(echo_buffer[0] == 3 && echo_buffer[6] == 2, "the embedded cookie keeps its INIT_ACK serialization (retail serialized a bare 6 byte header)");
    DTLSCookieEcho echo_back;
    check(echo_back.deserialize(echo_buffer, end, 0, &end) && echo_back.get_cookie().get_vtag() == 0x1111 && echo_back.get_cookie().get_local_tie_tag() == 0x3333 &&
              std::memcmp(echo_back.get_sec_id(), sec_id.ab, 8) == 0,
        "dtls cookie echo round trip");
    check(std::memcmp(echo_back.get_ca() + 30, echo_buffer + 6 + 38 + 30, 7) == 0, "common address bytes follow the cookie");

    if (crypto_available())
    {
        const uchar cookie_key[16] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16};
        DTLSInitAck signed_ack = init_ack;
        HMacSHA1 hmac(cookie_key, 16);
        signed_ack.sign(hmac);
        check(signed_ack.get_signature() != 0, "sign fills the 4 byte signature");
        uchar signed_buffer[64] = {};
        uint signed_end = 0;
        signed_ack.serialize(signed_buffer, sizeof(signed_buffer), 0, &signed_end);
        DTLSInitAck verified;
        verified.deserialize(signed_buffer, signed_end, 0, &signed_end);
        HMacSHA1 verify_hmac(cookie_key, 16);
        check(verified.verify(verify_hmac), "a signed init ack verifies");
        signed_buffer[7] ^= 0x01; // timestamp byte
        DTLSInitAck forged;
        forged.deserialize(signed_buffer, signed_end, 0, &signed_end);
        HMacSHA1 forged_hmac(cookie_key, 16);
        check(!forged.verify(forged_hmac), "a modified init ack fails verification");
    }
    else skip("init ack sign / verify");
}

void test_dtls_data()
{
    SecurityID sec_id;
    for (uint index = 0; index < 8; ++index) sec_id.ab[index] = static_cast<uchar>(0xa0 + index);
    uchar shared_key[24];
    for (uint index = 0; index < 24; ++index) shared_key[index] = static_cast<uchar>(0x30 + index);
    uchar input[17];
    input[0] = 5;
    input[1] = 0;
    std::memcpy(input + 2, "ABCDE", 5);
    std::memcpy(input + 7, "0123456789", 10);
    DTLSData packet(7, 3);
    uchar out[256] = {};
    uint end = 0;
    check(packet.serialize(out, sizeof(out), 0, &end, nullptr, shared_key, input, sizeof(input), nullptr, sec_id) && end == 6 + 8 + 2 + 8 + 10, "dtls data size: header 6 + key tag 8 + length 2 + padded prefix 8 + rest 10");
    check(out[0] == 6 && std::memcmp(out + 6, shared_key, 8) == 0 && out[14] == 5 && out[15] == 0, "dtls data wire: header, key tag (first 8 key bytes), prefix length");
    bool prefix_ok = true;
    for (uint index = 0; index < 5; ++index) prefix_ok = prefix_ok && static_cast<uchar>(out[16 + index] ^ sec_id.ab[index]) == "ABCDE"[index];
    for (uint index = 5; index < 8; ++index) prefix_ok = prefix_ok && static_cast<uchar>(out[16 + index] ^ sec_id.ab[index]) == 0x01;
    check(prefix_ok && std::memcmp(out + 24, "0123456789", 10) == 0, "prefix is padded with 0x01 and XORed with the security id; the rest is clear");

    DTLSData received;
    uchar plain[256] = {};
    uint plain_size = 0;
    uint in_end = 0;
    check(received.deserialize(out, end, 0, &in_end, nullptr, shared_key, plain, sizeof(plain), &plain_size, nullptr, sec_id) && plain_size == sizeof(input) &&
              std::memcmp(plain, input, sizeof(input)) == 0 && received.get_vtag() == 7 && received.get_counter() == 3,
        "dtls data round trip");
    uchar wrong_key[24];
    std::memcpy(wrong_key, shared_key, 24);
    wrong_key[2] ^= 1;
    DTLSData wrong;
    check(!wrong.deserialize(out, end, 0, &in_end, nullptr, wrong_key, plain, sizeof(plain), &plain_size, nullptr, sec_id) && plain_size == 0, "a different key tag is rejected");
    DTLSData truncated;
    check(!truncated.deserialize(out, 20, 0, &in_end, nullptr, shared_key, plain, sizeof(plain), &plain_size, nullptr, sec_id), "truncated packet is rejected");
    DTLSData tight;
    check(!tight.deserialize(out, end, 0, &in_end, nullptr, shared_key, plain, 20, &plain_size, nullptr, sec_id), "destination without the 8 byte slack is rejected");
    DTLSData cramped;
    check(!cramped.serialize(out, 20, 0, &end, nullptr, shared_key, input, sizeof(input), nullptr, sec_id), "serialize into a too small buffer fails");
}

void test_dtls_shared_key()
{
    if (!crypto_available())
    {
        skip("dtls shared key derivation");
        return;
    }
    ECCKey alice;
    ECCKey bob;
    check(alice.init() && bob.init(), "ecc keys initialise");
    uchar alice_public[ECCKey::kExportedSize] = {};
    uchar bob_public[ECCKey::kExportedSize] = {};
    uint length = ECCKey::kExportedSize;
    alice.export_key(alice_public, &length);
    length = ECCKey::kExportedSize;
    bob.export_key(bob_public, &length);
    SecurityKey security_key;
    for (uint index = 0; index < 16; ++index) security_key.ab[index] = static_cast<uchar>(0x40 + index);
    uchar alice_key[kDtlsSharedKeySize] = {};
    uchar bob_key[kDtlsSharedKeySize] = {};
    check(derive_dtls_shared_key(alice, bob_public, ECCKey::kExportedSize, security_key, alice_key) &&
              derive_dtls_shared_key(bob, alice_public, ECCKey::kExportedSize, security_key, bob_key) && std::memcmp(alice_key, bob_key, kDtlsSharedKeySize) == 0,
        "both sides derive the same 24 byte association key");
    // RECOVERY FIX: Tiger-192 over ONE 0x2c byte block = 28 byte secret (zero padded buffer) followed by the 16 byte security key at offset 28
    uchar block[kDtlsSharedKeyBlockSize] = {};
    check(alice.generate_shared_secret(bob_public, ECCKey::kExportedSize, block, kDtlsSharedKeyBlockSize), "ecdh secret");
    bool padded_tail_zero = true;
    for (uint index = 0x1c; index < kDtlsSharedKeyBlockSize; ++index) padded_tail_zero = padded_tail_zero && block[index] == 0;
    check(padded_tail_zero, "the 28 byte secret is zero padded up to the 0x2c byte buffer");
    std::memcpy(block + 0x1c, security_key.ab, 16);
    uchar expected[kDtlsSharedKeySize] = {};
    uint expected_length = kDtlsSharedKeySize;
    HashTiger192 tiger;
    check(tiger.hash(block, kDtlsSharedKeyBlockSize, expected, &expected_length) && std::memcmp(expected, alice_key, kDtlsSharedKeySize) == 0, "key = Tiger192(secret28 | securityKey16)");
    SecurityKey other_key = security_key;
    other_key.ab[0] ^= 1;
    uchar other_derived[kDtlsSharedKeySize] = {};
    check(derive_dtls_shared_key(alice, bob_public, ECCKey::kExportedSize, other_key, other_derived) && std::memcmp(other_derived, alice_key, kDtlsSharedKeySize) != 0,
        "the security key is part of the hashed block");
}

void test_reference_invariant()
{
    // RECOVERY FIX (retail sub_A0C950): bdEndpoint::getCommonAddr() returns an owned reference that must be released after the null test.
    Reference<CommonAddr> address(new CommonAddr(Addr("1.2.3.4:5")));
    const Endpoint endpoint(address, SecurityID());
    const int before = address->get_reference_count();
    {
        const Reference<CommonAddr> temporary = endpoint.get_common_addr();
        check(temporary.get() != nullptr && address->get_reference_count() == before + 1, "getCommonAddr hands out one extra reference");
    }
    check(address->get_reference_count() == before, "the reference is released again (no leak, no stray decrement)");
}

#ifdef C2_FULL
void test_unicast_connection()
{
    UnicastConnection connection(nullptr);
    check(connection.get_state() == UnicastConnectionStatus::Closed && connection.get_status() == ConnectionStatus::Disconnected, "new unicast connection is closed");
    check(connection.connect() && connection.get_state() == UnicastConnectionStatus::CookieWait, "connect() sends INIT and waits for the cookie");
    uchar datagram[UnicastConnection::kMaxPacketSize] = {};
    const uint size = connection.get_data_to_send(datagram, sizeof(datagram));
    Packet packet;
    check(size > 0 && packet.deserialize(datagram, size), "the first datagram is a decodable packet");
    const std::vector<Reference<Chunk>> chunks = drain(packet);
    check(chunks.size() == 1 && chunks[0]->get_type() == ChunkType::Init && static_cast<InitChunk*>(chunks[0].get())->get_init_tag() == connection.get_local_tag() &&
              packet.get_tag() == 0,
        "INIT carries the local tag under verification tag 0");
    check(!connection.send(Reference<Message>(new Message(1, true)), true), "send() before the connection is established fails");
}
#endif
} // namespace

int main()
{
    test_flag_chunks();
    test_init_chunk();
    test_sack_chunk();
    test_cookie_and_cookie_chunks();
    test_data_chunk_and_message();
    test_packet();
    test_sequence_number_recovery_fixes();
    test_reliable_send_window();
    test_reliable_receive_window();
    test_unreliable_windows();
    test_statistics_and_config();
    test_dtls_packets();
    test_dtls_data();
    test_dtls_shared_key();
    test_reference_invariant();
#ifdef C2_FULL
    test_unicast_connection();
#endif
    if (failures == 0) std::printf("c2_connection: all checks passed (%d skipped)\n", skipped);
    else std::printf("c2_connection: %d checks FAILED\n", failures);
    return failures == 0 ? 0 : 1;
}
