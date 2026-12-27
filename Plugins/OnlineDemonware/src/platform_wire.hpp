// The retail packet framing of the Demonware path (chunk E3, transport port). Pure functions (no engine, no socket), so tests/e3_transport_tests.cpp links them alone.
//
// Retail layers, outside in (recomp /i/github/BlackOps2, retail t6mp addresses):
//   NET_SendPacket -> Sys_SendPacket (007119d0, Engine/src/Platform/win_net.cpp:659-766) -> dwSendTo (005337c0, dw_net.cpp) -> bdSocketRouter DTLS DATA
//   Sys_SendPacket (non-Xbox client): the payload gets a 16 bit internet checksum appended (Sys_ChecksumCopy 00678a80 + _BigShort, which on PC leaves it as is: stored little endian, proven live against a retail dedicated host 2026-12-03), then a msg_t is
//   built with  [short serverID = 0x457 little endian][byte (targetLocalNetID << 4) | (sock & 0xf)][payload + checksum]  and handed to dwSendTo, which prefixes
//   [uint16 length little endian] (DwNet::send_to). Every packet of the title travels this way: the connectionless (0xFFFFFFFF) ones and the netchan ones.
//   Sys_GetPacket (00711680, win_net.cpp:442-640): dwRecvFrom -> msg: readcount 0, MSG_ReadShort (serverID, overwritten with 0x457), MSG_ReadByte: low nibble = the
//   SENDER's netsrc_t (net_from->localNetID), high nibble = the target netsrc_t (msg->targetLocalNetID, must be 0..4); the sender nibble must be <= 4
//   (NS_MAXCLIENTS); then Sys_VerifyPacketChecksum (00678b60, net_chan.cpp:292) over the rest (needs > 1 byte; compares BigShort(Sys_Checksum(payload, len-2)) with the
//   trailing short) and the packet is the payload without the checksum. Any failure returns "no packet" (the packet is dropped).
//   There is ONE socket and no purpose: PacketEventPump (Engine/src/Core/PacketEventPump.cpp:55-92) hands every packet to CL_PacketEvent / SV_PacketEvent, which
//   split by content (0xFFFFFFFF + command text -> party or game connectionless handlers; else the netchan). classify_purpose() is that split.
#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace online_demonware::wire
{
// netsrc_t (recomp Engine/Include/ghidra_types.h:20352): NS_CLIENT1 0 .. NS_CLIENT4 3, NS_SERVER 4, NS_PACKET 5.
inline constexpr uint8_t kNsClient1 = 0;
inline constexpr uint8_t kNsServer = 4;
inline constexpr uint8_t kNsMaxLocal = 4;       // the largest valid netsrc of a sender / target (NS_MAXCLIENTS == NS_SERVER)
inline constexpr uint16_t kServerId = 0x457;    // the value Sys_SendPacket writes (c = 0x457 off Xenon) and Sys_GetPacket substitutes
inline constexpr uint32_t kHeaderSize = 3;      // [short serverID][byte netsrc nibbles]
inline constexpr uint32_t kChecksumSize = 2;
inline constexpr uint32_t kFrameOverhead = kHeaderSize + kChecksumSize;

// Sys_Checksum 006789d0 (recomp source_part127.cpp:1131): the sum of the big endian 16 bit words (an odd last byte is added as a plain low byte), carries
// folded back, then complemented.
uint16_t sys_checksum(const uint8_t* data, uint32_t length);

// Sys_SendPacket: [0x457 LE][target << 4 | source][payload][checksum, little endian]. False when the framed packet would not fit `max_framed` bytes (dwSendTo's limit)
// or a nibble is out of range; `out` is then untouched.
bool frame_packet(uint8_t source_netsrc, uint8_t target_netsrc, const uint8_t* payload, uint32_t length, uint32_t max_framed, std::vector<uint8_t>* out);

struct Unframed
{
    uint8_t source_netsrc = 0; // net_from->localNetID
    uint8_t target_netsrc = 0; // net_message->targetLocalNetID
    uint32_t payload_offset = 0;
    uint32_t payload_length = 0;
};

// Sys_GetPacket: false for a packet retail drops (too short, bad target / sender nibble, checksum mismatch, empty payload). The empty payload is the one
// difference: retail would deliver a zero length message, which no handler can use.
bool unframe_packet(const uint8_t* data, uint32_t length, Unframed* out);

// The content split of CL_PacketEvent / SV_PacketEvent. A connectionless packet (4 bytes 0xFF) whose command text starts with a party id digit ('0' lobby, '1'
// party, '2' either: Party_HandlePacket 004f7300 reads c[0] - '0') goes to the party handlers; everything else (the game's connectionless commands, which
// start with a letter, and the netchan packets) to the game.
enum class Purpose
{
    Party,
    Game,
};
Purpose classify_purpose(const uint8_t* payload, uint32_t length);
inline constexpr const char* kPurposeParty = "party";
inline constexpr const char* kPurposeGame = "game";
// Lowercase hex of `length` bytes (the "qos_payload" result attribute).
// A dotted quad (a.b.c.d) becomes x.x.x.x, a port after it stays: logs never carry a peer address.
std::string redact_ipv4(const char* line);
std::string to_hex_lower(const uint8_t* data, uint32_t length);
const char* purpose_name(Purpose purpose);
bool purpose_from_name(const char* name, Purpose* out);
} // namespace online_demonware::wire
