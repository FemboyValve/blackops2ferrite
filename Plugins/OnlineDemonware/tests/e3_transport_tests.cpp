// Standalone checks of the retail packet framing of the Demonware transport (src/platform_wire.*): Sys_Checksum, the Sys_SendPacket / Sys_GetPacket framing and the
// content split of CL_PacketEvent / SV_PacketEvent. No engine, no network.
// Build and run with tests/run_tests.ps1 -Test e3_transport (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed.
#include <algorithm>
#include "platform_wire.hpp"

#include <cstdio>
#include <cstring>
#include <vector>

using namespace online_demonware::wire;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

// A real retail dedicated host's reply, captured live 2026-12-03 (its connectionless 'disconnect' to a non-OOB probe): it must unframe,
// and re-framing its payload must give the same bytes (the checksum is stored little endian).
void test_retail_capture()
{
    const uint8_t captured[] = {0x57, 0x04, 0x04, 0xff, 0xff, 0xff, 0xff, 'd', 'i', 's', 'c', 'o', 'n', 'n', 'e', 'c', 't', 0xea, 0xe6};
    Unframed u;
    check(unframe_packet(captured, sizeof(captured), &u) && u.payload_length == 14 && u.target_netsrc == 0 && u.source_netsrc == 4, "retail capture: the host's disconnect reply unframes");
    std::vector<uint8_t> reframed;
    check(frame_packet(4, 0, captured + 3, 14, 0x500, &reframed) && reframed.size() == sizeof(captured) && std::equal(reframed.begin(), reframed.end(), captured),
        "retail capture: framing the same payload gives the host's exact bytes");
}

void test_checksum()
{
    // RFC 1071 section 3 example: words 0001 f203 f4f5 f6f7 sum to 2ddf0, folded ddf2, complement 220d.
    const uint8_t rfc[] = {0x00, 0x01, 0xf2, 0x03, 0xf4, 0xf5, 0xf6, 0xf7};
    check(sys_checksum(rfc, sizeof(rfc)) == 0x220d, "checksum: RFC 1071 example");
    // Odd length: the last byte is added as a plain low byte (retail: uVar6 + *src), not shifted.
    const uint8_t odd[] = {0x01, 0x02, 0x03};
    check(sys_checksum(odd, sizeof(odd)) == static_cast<uint16_t>(~0x0105u), "checksum: odd length adds the last byte unshifted");
    check(sys_checksum(nullptr, 0) == 0xffff, "checksum: empty = ~0");
    // Every length 1..40 equals the straightforward word sum (the retail loop works in 4 byte steps).
    std::vector<uint8_t> data(40);
    for (size_t i = 0; i < data.size(); ++i) data[i] = static_cast<uint8_t>(i * 37u + 11u);
    bool all = true;
    for (uint32_t length = 1; length <= data.size(); ++length)
    {
        uint32_t sum = 0;
        uint32_t i = 0;
        for (; i + 1 < length; i += 2) sum += (static_cast<uint32_t>(data[i]) << 8) | data[i + 1];
        if (i < length) sum += data[i];
        while (sum >> 16) sum = (sum & 0xffffu) + (sum >> 16);
        all &= sys_checksum(data.data(), length) == static_cast<uint16_t>(~sum);
    }
    check(all, "checksum: all lengths match the reference sum");
}

void test_frame_layout()
{
    const uint8_t payload[] = {0xff, 0xff, 0xff, 0xff, 'g', 'e', 't', 'c', 'h', 'a', 'l', 'l', 'e', 'n', 'g', 'e'};
    std::vector<uint8_t> framed;
    check(frame_packet(kNsClient1, kNsServer, payload, sizeof(payload), 0x4ee, &framed), "frame: builds");
    check(framed.size() == sizeof(payload) + kFrameOverhead, "frame: 3 header + payload + 2 checksum");
    check(framed[0] == 0x57 && framed[1] == 0x04, "frame: serverID 0x457 little endian");
    check(framed[2] == 0x40, "frame: byte = target 4 << 4 | source 0");
    check(std::memcmp(framed.data() + 3, payload, sizeof(payload)) == 0, "frame: payload follows the header");
    const uint16_t sum = sys_checksum(payload, sizeof(payload));
    check(framed[3 + sizeof(payload)] == (sum & 0xff) && framed[4 + sizeof(payload)] == (sum >> 8), "frame: checksum little endian after the payload (proven against a retail host)");

    Unframed u;
    check(unframe_packet(framed.data(), static_cast<uint32_t>(framed.size()), &u), "unframe: accepts its own frame");
    check(u.source_netsrc == kNsClient1 && u.target_netsrc == kNsServer, "unframe: nibbles");
    check(u.payload_offset == 3 && u.payload_length == sizeof(payload), "unframe: payload span");

    std::vector<uint8_t> server_frame;
    check(frame_packet(kNsServer, 0, payload, sizeof(payload), 0x4ee, &server_frame) && server_frame[2] == 0x04, "frame: server to client 0 nibbles");
}

void test_frame_limits_and_drops()
{
    std::vector<uint8_t> big(0x4ee - kFrameOverhead + 1, 0x55);
    std::vector<uint8_t> out;
    check(!frame_packet(0, 4, big.data(), static_cast<uint32_t>(big.size()), 0x4ee, &out), "frame: one byte over dwSendTo's limit is refused");
    big.pop_back();
    check(frame_packet(0, 4, big.data(), static_cast<uint32_t>(big.size()), 0x4ee, &out) && out.size() == 0x4ee, "frame: the largest payload is 1257 bytes");
    check(!frame_packet(5, 0, big.data(), 4, 0x4ee, &out) && !frame_packet(0, 9, big.data(), 4, 0x4ee, &out), "frame: nibbles above NS_SERVER are refused");

    const uint8_t payload[] = {1, 2, 3, 4, 5};
    std::vector<uint8_t> framed;
    frame_packet(0, 4, payload, sizeof(payload), 0x4ee, &framed);
    Unframed u;
    std::vector<uint8_t> bad = framed;
    bad[4] ^= 0x01;
    check(!unframe_packet(bad.data(), static_cast<uint32_t>(bad.size()), &u), "unframe: a flipped payload bit fails the checksum");
    bad = framed;
    bad.back() ^= 0x80;
    check(!unframe_packet(bad.data(), static_cast<uint32_t>(bad.size()), &u), "unframe: a flipped checksum bit fails");
    bad = framed;
    bad[2] = 0x50;
    check(!unframe_packet(bad.data(), static_cast<uint32_t>(bad.size()), &u), "unframe: a target nibble of 5 (NS_PACKET) is dropped");
    bad = framed;
    bad[2] = 0x45;
    check(!unframe_packet(bad.data(), static_cast<uint32_t>(bad.size()), &u), "unframe: a sender nibble above NS_MAXCLIENTS is dropped");
    check(!unframe_packet(framed.data(), 4, &u) && !unframe_packet(framed.data(), 0, &u), "unframe: shorter than header + checksum is dropped");
    std::vector<uint8_t> empty;
    frame_packet(0, 4, nullptr, 0, 0x4ee, &empty);
    check(empty.size() == kFrameOverhead && !unframe_packet(empty.data(), static_cast<uint32_t>(empty.size()), &u), "unframe: an empty payload is dropped (documented difference)");
    // The serverID is not checked (Sys_GetPacket overwrites it with 0x457).
    bad = framed;
    bad[0] = 0x12;
    bad[1] = 0x34;
    check(unframe_packet(bad.data(), static_cast<uint32_t>(bad.size()), &u), "unframe: any serverID is accepted");
}

void test_classify()
{
    const uint8_t party[] = {0xff, 0xff, 0xff, 0xff, '0', 'p', 'a', 'r', 't', 'y'};
    const uint8_t party1[] = {0xff, 0xff, 0xff, 0xff, '1', 'p', 'h'};
    const uint8_t party2[] = {0xff, 0xff, 0xff, 0xff, '2', 'x'};
    const uint8_t game[] = {0xff, 0xff, 0xff, 0xff, 'g', 'e', 't', 'c', 'h', 'a', 'l', 'l', 'e', 'n', 'g', 'e'};
    const uint8_t chan[] = {0x01, 0x00, 0x00, 0x00, '0', 0x00};
    const uint8_t marker_only[] = {0xff, 0xff, 0xff, 0xff};
    check(classify_purpose(party, sizeof(party)) == Purpose::Party, "classify: OOB '0...' is a party command");
    check(classify_purpose(party1, sizeof(party1)) == Purpose::Party && classify_purpose(party2, sizeof(party2)) == Purpose::Party, "classify: OOB '1...' and '2...'");
    check(classify_purpose(game, sizeof(game)) == Purpose::Game, "classify: an OOB game command (letter) is game");
    check(classify_purpose(chan, sizeof(chan)) == Purpose::Game, "classify: a netchan packet is game even when byte 4 is a digit");
    check(classify_purpose(marker_only, sizeof(marker_only)) == Purpose::Game && classify_purpose(nullptr, 0) == Purpose::Game, "classify: nothing after the marker is game");
    const uint8_t hex[] = {0x00, 0x0a, 0xff, 0x10};
    check(to_hex_lower(hex, 4) == "000aff10" && to_hex_lower(nullptr, 0).empty(), "to_hex_lower: lowercase, two digits per byte");
    check(redact_ipv4("sent INTRO REQ to 203.0.113.7:3074 ok") == "sent INTRO REQ to x.x.x.x:3074 ok", "redact: a dotted quad is hidden, the port stays");
    check(redact_ipv4("version 1.2.3 build 42") == "version 1.2.3 build 42" && redact_ipv4("ids 10.20.30.40.50")[0] == 'i', "redact: only four numeric groups are an address");
    Purpose p;
    check(purpose_from_name("party", &p) && p == Purpose::Party && purpose_from_name("game", &p) && p == Purpose::Game && !purpose_from_name("voice", &p), "purpose names");
}
} // namespace

int main()
{
    test_checksum();
    test_retail_capture();
    test_frame_layout();
    test_frame_limits_and_drops();
    test_classify();
    if (failures != 0)
    {
        std::printf("%d check(s) failed\n", failures);
        return 1;
    }
    std::printf("e3_transport_tests: all checks passed\n");
    return 0;
}
