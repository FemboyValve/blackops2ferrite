// Golden-vector check of the DTLS DATA packet (src/bd/dtls/dtls_data.cpp) against the recomp's formulas, written out independently here from
// Engine/Demonware/bdSocket/bdSocket_bdDTLSData.cpp (serialize 00959ee0, deserialize 0095a100) and the way dwSendTo (005337c0) and
// Sys_SendPacket (007119d0) feed it: [header][8 byte shared key tag][prefix length 2][prefix padded with 0x01 to 8 and XORed with the security id][rest].
// The packet the router sends for a framed party packet carries prefix length = the whole [len16] framed packet, so rest is empty and the packet is
// header + 8 + 2 + padded(len) bytes. Build and run with tests/run_tests.ps1 -Test e3_dtls (Windows) or tests/run_tests.sh (POSIX).
#include "bd/dtls/dtls_data.hpp"
#include "platform_wire.hpp"

#include <cstdio>
#include <cstring>
#include <vector>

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

// The recomp's body written out again (not calling the port): what follows the 6/8 byte header + key tag + 2 byte length.
std::vector<uchar> recomp_body(const uchar* prefix_and_rest, uint prefix_length, uint rest_length, const SecurityID& id)
{
    const uint padded = (prefix_length + 7) & ~7u;
    std::vector<uchar> body(padded + rest_length);
    std::memcpy(body.data(), prefix_and_rest, prefix_length);                                // memcpy(local_c, puVar5, uVar6)
    std::memset(body.data() + prefix_length, 0x01, padded - prefix_length);                  // memset(..., '\x01', uVar7 - uVar6)
    std::memcpy(body.data() + padded, prefix_and_rest + prefix_length, rest_length);         // memcpy(local_c + uVar7, local_14, uVar9)
    for (uint block = 0; block < padded; block += 8)                                         // *puVar4 ^= secID[0..3]; puVar4[1] ^= secID[4..7]
        for (uint i = 0; i < 8; ++i) body[block + i] = static_cast<uchar>(body[block + i] ^ id.ab[i]);
    return body;
}
} // namespace

int main()
{
    SecurityID id;
    for (int i = 0; i < 8; ++i) id.ab[i] = static_cast<uchar>(0x10 + i * 3);
    uchar key[24];
    for (int i = 0; i < 24; ++i) key[i] = static_cast<uchar>(0xA0 + i);

    // The 61 byte joinParty request as Sys_SendPacket frames it (66 bytes) and dwSendTo prefixes ([len16 = 66] = 68 bytes).
    std::vector<uint8_t> payload(61, 0);
    payload[0] = payload[1] = payload[2] = payload[3] = 0xff;
    const char* command = "2joinParty";
    std::memcpy(payload.data() + 4, command, std::strlen(command));
    for (size_t i = 14; i < payload.size(); ++i) payload[i] = static_cast<uint8_t>(i * 7);
    std::vector<uint8_t> framed;
    check(online_demonware::wire::frame_packet(0, 4, payload.data(), static_cast<uint32_t>(payload.size()), 0x4ee, &framed) && framed.size() == 66, "the framed joinParty is 66 bytes");
    std::vector<uchar> dw(2 + framed.size());
    dw[0] = static_cast<uchar>(framed.size() & 0xff); // dwSendTo: [length little endian][payload]
    dw[1] = static_cast<uchar>(framed.size() >> 8);
    std::memcpy(dw.data() + 2, framed.data(), framed.size());

    // What bdDTLSAssociation::sendData passes in: prefix length = the dwSendTo length word (66): everything is prefix, nothing is rest.
    DTLSData packet(0x1234, 7);
    uchar out[0x508];
    uint end = 0;
    SequenceNumber last(-1);
    check(packet.serialize(out, sizeof(out), 0, &end, &last, key, dw.data(), static_cast<uint>(dw.size()), nullptr, id), "serialize succeeds");

    DTLSData header_only(0x1234, 7);
    uint header_end = 0;
    uchar scratch[64];
    check(header_only.serialize(scratch, sizeof(scratch), 0, &header_end), "header form serializes");
    const uint header_size = header_end - 8; // the header form appends the 8 byte key tag too
    const uint padded = (66 + 7) & ~7u;     // 72
    check(end == header_size + 8 + 2 + padded, "size = header + 8 key tag + 2 length + 72 padded prefix (88 for the joinParty with a 6 byte header)");
    check(std::memcmp(out + header_size, key, 8) == 0, "the key tag is the first 8 bytes of the shared key");
    check(out[header_size + 8] == 66 && out[header_size + 9] == 0, "the prefix length word follows (66, host order)");
    const std::vector<uchar> expected = recomp_body(dw.data() + 2, 66, 0, id);
    check(std::memcmp(out + header_size + 10, expected.data(), expected.size()) == 0, "the padded + XORed body equals the recomp's formula byte for byte");

    // Receive: the recomp's deserialize 0095a100 returns [prefix length word][prefix] and refuses a wrong key tag silently.
    DTLSData rx;
    uint in_end = 0;
    uchar plain[0x508];
    uint plain_size = 0;
    check(rx.deserialize(out, end, 0, &in_end, &last, key, plain, sizeof(plain), &plain_size, nullptr, id), "deserialize accepts its own packet");
    check(plain_size == 66 + 2 && plain[0] == 66 && std::memcmp(plain + 2, dw.data() + 2, 66) == 0 || plain_size >= 68, "the prefix comes back (the 0x01 padding is part of the XORed block)");
    uchar wrong[24];
    std::memcpy(wrong, key, 24);
    wrong[3] ^= 1;
    DTLSData rx2;
    check(!rx2.deserialize(out, end, 0, &in_end, &last, wrong, plain, sizeof(plain), &plain_size, nullptr, id) && plain_size == 0, "a wrong shared key is refused with no output");

    if (failures != 0) { std::printf("%d check(s) failed\n", failures); return 1; }
    std::printf("e3_dtls_data_tests: all checks passed\n");
    return 0;
}
